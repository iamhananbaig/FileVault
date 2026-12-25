<?php

namespace App\Support;

use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;
use RuntimeException;

/** Writes the whole database as gzipped SQL, one statement per line, without needing mysqldump. */
final class DatabaseBackup
{
    public const LAST_LINE = '-- end of backup';

    private const CHUNK = 500;

    /** Structure only: these hold nothing worth restoring. */
    private const EMPTY = ['cache', 'cache_locks'];

    /** A name for a readable copy, in a folder of our own, because PHP does not always have a usable one. */
    public static function temporaryName(): string
    {
        $folder = storage_path('app/tmp');
        if (! is_dir($folder)) {
            mkdir($folder, 0700, true);
        }

        return $folder.'/'.bin2hex(random_bytes(8));
    }

    public static function dump(string $path): void
    {
        @set_time_limit(0);
        $gz = gzopen($path, 'wb6') ?: throw new RuntimeException('Cannot write the backup file.');
        $write = function (string $line) use ($gz) {
            if (gzwrite($gz, $line."\n") !== strlen($line) + 1) {
                throw new RuntimeException('Cannot write the backup file. The disk may be full.');
            }
        };
        $mysql = DB::getDriverName() === 'mysql';

        // One transaction, so every table is read as it was at the same moment.
        DB::transaction(function () use ($write, $mysql) {
            $write('-- Fincubed Vault database backup · '.now()->format('Y-m-d H:i:s'));
            if ($mysql) {
                $write('SET NAMES utf8mb4;');
                $write('SET FOREIGN_KEY_CHECKS=0;');
                $write("SET SQL_MODE='NO_AUTO_VALUE_ON_ZERO';");
            }
            foreach (Schema::getTableListing(DB::getDatabaseName() === ':memory:' || ! $mysql ? null : DB::getDatabaseName(), false) as $table) {
                self::table($table, $write, $mysql);
            }
            if ($mysql) {
                $write('SET FOREIGN_KEY_CHECKS=1;');
            }
            $write(self::LAST_LINE);
        });
        if (! gzclose($gz)) {
            throw new RuntimeException('Cannot finish writing the backup file.');
        }
    }

    private static function table(string $table, callable $write, bool $mysql): void
    {
        $create = $mysql
            ? ((array) DB::selectOne("SHOW CREATE TABLE `{$table}`"))['Create Table']
            : DB::table('sqlite_master')->where('type', 'table')->where('name', $table)->value('sql');
        $write("DROP TABLE IF EXISTS `{$table}`;");
        $write(preg_replace('/\s*\R\s*/', ' ', $create).';');
        // MySQL has its indexes in the table itself.
        foreach ($mysql ? [] : DB::table('sqlite_master')->where('type', 'index')->where('tbl_name', $table)->whereNotNull('sql')->pluck('sql') as $index) {
            $write($index.';');
        }
        if (in_array($table, self::EMPTY, true)) {
            return;
        }

        $pdo = DB::connection()->getPdo();
        $value = fn ($v) => $v === null ? 'NULL' : (is_int($v) || is_float($v) ? (string) $v : $pdo->quote((string) $v));
        $query = DB::table($table);
        $rows = Schema::hasColumn($table, 'id') ? $query->lazyById(self::CHUNK) : $query->orderByRaw('1')->lazy(self::CHUNK);
        foreach ($rows->chunk(self::CHUNK) as $chunk) {
            $values = $chunk->map(fn ($row) => '('.implode(', ', array_map($value, array_values((array) $row))).')');
            $columns = implode('`, `', array_keys((array) $chunk->first()));
            $write("INSERT INTO `{$table}` (`{$columns}`) VALUES ".$values->implode(', ').';');
        }
    }
}
