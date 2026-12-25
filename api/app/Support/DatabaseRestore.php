<?php

namespace App\Support;

use App\Exceptions\BusinessRuleException;
use App\Models\AuditLog;
use Closure;
use Illuminate\Support\Facades\Artisan;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Log;
use Illuminate\Support\Facades\Schema;
use RuntimeException;
use Throwable;

/**
 * Replaces the whole database with an encrypted backup. The backup is opened and checked before anything
 * changes. MySQL cannot undo dropped tables, so a copy of the current data is made first and loaded again
 * if anything goes wrong. The secret key is used in memory only, and never saved.
 */
final class DatabaseRestore
{
    /**
     * @param  string  $by  who did it, as text, because the restored data may not have this user
     * @param  bool  $checkOnly  stops before anything changes
     */
    public static function run(string $encrypted, string $secretKey, string $by, string $name, bool $checkOnly = false): void
    {
        @set_time_limit(0);
        ignore_user_abort(true); // Once started it must finish, even when the app stops waiting.
        $lock = fopen(storage_path('app/restore.lock'), 'c');
        if (! $lock || ! flock($lock, LOCK_EX | LOCK_NB)) {
            throw new BusinessRuleException('The database is already being restored.');
        }
        $plain = DatabaseBackup::temporaryName();
        $before = DatabaseBackup::temporaryName();
        $isSafe = true;
        try {
            try {
                BackupCrypt::decrypt($encrypted, $plain, trim($secretKey));
            } catch (RuntimeException $error) {
                throw new BusinessRuleException($error->getMessage());
            }
            self::check($plain);
            if ($checkOnly) {
                return;
            }

            app()->maintenanceMode()->activate(['status' => 503, 'retry' => 30]); // Nobody else can write meanwhile.
            DatabaseBackup::dump($before);
            try {
                self::load($plain);
                Artisan::call('migrate', ['--force' => true]); // The backup may be from an older version.
                self::signEveryoneOut();
                AuditLog::create(['action' => 'backup.restored', 'description' => mb_substr("{$by} restored the database from {$name}", 0, 255), 'ip' => request()->ip()]);
            } catch (Throwable $error) {
                report($error);
                $isSafe = false;
                self::load($before);
                $isSafe = true;
                throw new BusinessRuleException('The backup could not be loaded. The database was put back as it was, and nothing changed.');
            }
        } finally {
            @unlink($plain);
            if ($isSafe) {
                @unlink($before);
                app()->maintenanceMode()->deactivate();
            } else {
                Log::critical("Restoring failed, and so did putting the data back. The data from before is in {$before} (gzipped SQL). Load it by hand, then run: php artisan up");
            }
            flock($lock, LOCK_UN);
            fclose($lock);
        }
    }

    /** Refuses anything that could not work, while the current data is still untouched. */
    private static function check(string $path): void
    {
        [$last, $isMysql, $migrations] = ['', false, []];
        self::lines($path, function (string $line) use (&$last, &$isMysql, &$migrations) {
            $last = $line;
            $isMysql = $isMysql || str_starts_with($line, 'SET NAMES');
            if (str_starts_with($line, 'INSERT INTO `migrations`')) {
                preg_match_all("/'(\d{4}_\d{2}_\d{2}_\d{6}_\w+)'/", $line, $found);
                $migrations = [...$migrations, ...$found[1]];
            }
        });
        if ($last !== DatabaseBackup::LAST_LINE || $migrations === []) {
            throw new BusinessRuleException('This is not a complete Fincubed Vault database backup.');
        }
        if ($isMysql !== (DB::getDriverName() === 'mysql')) {
            throw new BusinessRuleException('This backup is from another kind of database.');
        }
        $known = array_map(fn (string $file) => basename($file, '.php'), glob(database_path('migrations/*.php')));
        if (array_diff($migrations, $known)) {
            throw new BusinessRuleException('This backup is from a newer version of the server. Update the server first.');
        }
    }

    private static function load(string $path): void
    {
        $mysql = DB::getDriverName() === 'mysql';
        Schema::disableForeignKeyConstraints();
        // Only this database, because one MySQL server can hold those of other projects.
        foreach (Schema::getTableListing($mysql ? DB::getDatabaseName() : null, false) as $table) {
            DB::statement("DROP TABLE `{$table}`");
        }
        $statement = '';
        self::lines($path, function (string $line) use (&$statement, $mysql) {
            if ($statement === '' && ($line === '' || str_starts_with($line, '--'))) {
                return;
            }
            $statement .= ($statement === '' ? '' : "\n").$line;
            // MySQL's own quoting never leaves a line break inside a value. SQLite's does.
            if ($mysql || (str_ends_with($line, ';') && substr_count($statement, "'") % 2 === 0)) {
                DB::unprepared($statement);
                $statement = '';
            }
        });
        if ($mysql) {
            DB::purge(); // The backup changes settings of the connection.
        } else {
            Schema::enableForeignKeyConstraints();
        }
    }

    /** Tokens given out since the backup must not work with accounts from before it. */
    private static function signEveryoneOut(): void
    {
        DB::table('refresh_tokens')->delete();
        DB::table('users')->update(['token_version' => DB::raw('token_version + '.random_int(1000, 1_000_000))]);
        DB::table('open_sessions')->whereNull('closed_at')->update(['closed_at' => now()]);
    }

    /** @param  Closure(string): void  $each */
    private static function lines(string $path, Closure $each): void
    {
        $gz = gzopen($path, 'rb') ?: throw new RuntimeException('Cannot read the backup.');
        try {
            while (($line = gzgets($gz)) !== false) {
                $each(rtrim($line, "\r\n"));
            }
        } finally {
            gzclose($gz);
        }
    }
}
