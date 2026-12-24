<?php

use App\Models\Backup;
use App\Models\Document;
use App\Models\RefreshToken;
use App\Models\Version;
use App\Support\BackupCrypt;
use Illuminate\Support\Facades\Artisan;
use Illuminate\Support\Facades\Schedule;

Artisan::command('auth:prune-tokens', function () {
    // Kept a week after they stop working, to notice reuse.
    $week = now()->subWeek();
    $deleted = RefreshToken::where('expires_at', '<', $week)->orWhere('revoked_at', '<', $week)->delete();
    $this->info("Deleted {$deleted} old refresh tokens.");
})->purpose('Delete refresh tokens that stopped working over a week ago');

Artisan::command('vault:expire-reservations', function () {
    // Only marked: the number or name is never given out again, and the app can still confirm it.
    $before = now()->subDays(config('vault.reservation_days'));
    $files = Document::where('status', Document::RESERVED)->where('created_at', '<', $before)->update(['status' => Document::EXPIRED]);
    $versions = Version::where('status', Version::RESERVED)->where('created_at', '<', $before)->update(['status' => Version::EXPIRED]);
    $this->info("Expired {$files} files and {$versions} versions.");
})->purpose('Mark names and version numbers that were never confirmed');

Artisan::command('backup:prune-local', function () {
    // Backups are kept for ever on Samba. This server only needs the ones not carried there yet.
    foreach (Backup::where('status', Backup::STORED)->where('stored_at', '<', now()->subWeek())->get() as $backup) {
        if (is_file($backup->localPath())) {
            unlink($backup->localPath());
        }
    }
})->purpose('Remove this server\'s copy of backups stored on Samba over a week ago');

Artisan::command('backup:keygen', function () {
    $keys = BackupCrypt::newKeys();
    $this->line("BACKUP_PUBLIC_KEY={$keys['public']}");
    $this->warn('Put the line above in the server\'s .env. Keep the secret key below off this server and off Samba,');
    $this->warn('where both admins can reach it. Without it, no backup can be opened.');
    $this->line("Secret key: {$keys['secret']}");
})->purpose('Make a new key pair for database backups');

Artisan::command('backup:decrypt {from} {to}', function (string $from, string $to) {
    BackupCrypt::decrypt($from, $to, trim((string) $this->secret('Secret key')));
    $this->info("Wrote {$to}. Load it with: gunzip -c {$to} | mysql <database>");
})->purpose('Open an encrypted backup with the secret key');

Schedule::command('auth:prune-tokens')->dailyAt('03:30');
Schedule::command('vault:expire-reservations')->dailyAt('03:40');
Schedule::command('backup:prune-local')->dailyAt('03:50');
