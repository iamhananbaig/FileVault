<?php

namespace App\Http\Controllers\Api;

use App\Exceptions\BusinessRuleException;
use App\Http\Controllers\Controller;
use App\Models\Backup;
use App\Models\Setting;
use App\Support\Audit;
use App\Support\BackupCrypt;
use App\Support\DatabaseBackup;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Cache;
use Symfony\Component\HttpFoundation\BinaryFileResponse;

/** Laravel cannot reach Samba, so the PC chosen in settings downloads each backup and stores it there. */
class BackupController extends Controller
{
    /** Makes the backup for a night. Asking again returns the same one, unless its file has gone. */
    public function store(Request $request): JsonResponse
    {
        $this->onlyBackupPc($request);
        $data = $request->validate(['backup_date' => ['required', 'date_format:Y-m-d', 'before_or_equal:today']]);
        $publicKey = config('vault.backup_public_key')
            ?: throw new BusinessRuleException('Backups are not set up. Set BACKUP_PUBLIC_KEY on the server.');

        return Cache::lock('backup', 900)->get(function () use ($data, $publicKey) {
            $backup = Backup::whereDate('backup_date', $data['backup_date'])->first() ?? new Backup(['backup_date' => $data['backup_date']]);
            if ($backup->status === Backup::STORED || ($backup->exists && is_file($backup->localPath()))) {
                return response()->json($backup->summary());
            }

            $path = $backup->localPath();
            if (! is_dir(dirname($path))) {
                mkdir(dirname($path), 0750, true);
            }
            // The readable copy exists only while it is being encrypted.
            $plain = tempnam(sys_get_temp_dir(), 'vault');
            try {
                DatabaseBackup::dump($plain);
                BackupCrypt::encrypt($plain, $path.'.part', $publicKey);
                rename($path.'.part', $path);
            } finally {
                @unlink($plain);
            }
            $backup->fill(['sha256' => hash_file('sha256', $path), 'size' => filesize($path), 'status' => Backup::CREATED])->save();
            Audit::log('backup.created', "Made backup {$backup->fileName()}", $backup);

            return response()->json($backup->summary(), 201);
        }) ?: response()->json(['message' => 'A backup is already being made. Try again shortly.'], 409);
    }

    public function file(Request $request, Backup $backup): BinaryFileResponse
    {
        $this->onlyBackupPc($request);
        abort_unless(is_file($backup->localPath()), 404);

        return response()->download($backup->localPath(), $backup->fileName());
    }

    public function confirm(Request $request, Backup $backup): array
    {
        $this->onlyBackupPc($request);
        $data = $request->validate(['sha256' => ['required', 'string', 'size:64']]);
        if (! hash_equals($backup->sha256, strtolower($data['sha256']))) {
            throw new BusinessRuleException('The stored copy does not match this backup.');
        }
        if ($backup->status !== Backup::STORED) {
            $backup->update(['status' => Backup::STORED, 'stored_by' => $request->user()->id, 'stored_at' => now()]);
            Audit::log('backup.stored', "Stored backup {$backup->fileName()} on Samba", $backup);
        }

        return $backup->summary();
    }

    private function onlyBackupPc(Request $request): void
    {
        abort_unless(Setting::values()['backup_device_id'] === $request->attributes->get('device')->id, 403, 'This PC is not the backup PC.');
    }
}
