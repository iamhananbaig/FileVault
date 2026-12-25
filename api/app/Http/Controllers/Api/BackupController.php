<?php

namespace App\Http\Controllers\Api;

use App\Exceptions\BusinessRuleException;
use App\Http\Controllers\Controller;
use App\Models\Backup;
use App\Models\Setting;
use App\Support\Audit;
use App\Support\BackupCrypt;
use App\Support\DatabaseBackup;
use App\Support\DatabaseRestore;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Cache;
use Illuminate\Support\Facades\Hash;
use Illuminate\Validation\ValidationException;
use Symfony\Component\HttpFoundation\BinaryFileResponse;

/** Laravel cannot reach Samba, so a PC downloads each backup and stores it there: the chosen one at night, any PC by hand. */
class BackupController extends Controller
{
    /** Makes the backup for a night, or a manual one. Asking again for a night returns the same one, unless its file has gone. */
    public function store(Request $request): JsonResponse
    {
        $isManual = $request->boolean('manual');
        $isManual ? $this->onlyManagers($request) : $this->onlyBackupPc($request);
        $data = $isManual ? ['backup_date' => now()->toDateString()]
            : $request->validate(['backup_date' => ['required', 'date_format:Y-m-d', 'before_or_equal:today']]);
        $publicKey = config('vault.backup_public_key')
            ?: throw new BusinessRuleException('Backups are not set up. Set BACKUP_PUBLIC_KEY on the server.');

        return Cache::lock('backup', 900)->get(function () use ($data, $publicKey, $isManual) {
            $backup = ($isManual ? null : Backup::whereDate('backup_date', $data['backup_date'])->where('is_manual', false)->first())
                ?? new Backup(['backup_date' => $data['backup_date'], 'is_manual' => $isManual, 'file_name' => Backup::newName($isManual)]);
            if ($backup->status === Backup::STORED || ($backup->exists && is_file($backup->localPath()))) {
                return response()->json($backup->summary());
            }

            $path = $backup->localPath();
            if (! is_dir(dirname($path))) {
                mkdir(dirname($path), 0750, true);
            }
            // The readable copy exists only while it is being encrypted.
            $plain = DatabaseBackup::temporaryName();
            try {
                DatabaseBackup::dump($plain);
                BackupCrypt::encrypt($plain, $path.'.part', $publicKey);
                rename($path.'.part', $path);
            } finally {
                @unlink($plain);
            }
            $backup->fill(['sha256' => hash_file('sha256', $path), 'size' => filesize($path), 'status' => Backup::CREATED])->save();
            Audit::log('backup.created', "Made backup {$backup->file_name}", $backup);

            return response()->json($backup->summary(), 201);
        }) ?: response()->json(['message' => 'A backup is already being made. Try again shortly.'], 409);
    }

    public function file(Request $request, Backup $backup): BinaryFileResponse
    {
        $backup->is_manual ? $this->onlyManagers($request) : $this->onlyBackupPc($request);
        abort_unless(is_file($backup->localPath()), 404);

        return response()->download($backup->localPath(), $backup->file_name);
    }

    public function confirm(Request $request, Backup $backup): array
    {
        $backup->is_manual ? $this->onlyManagers($request) : $this->onlyBackupPc($request);
        $data = $request->validate(['sha256' => ['required', 'string', 'size:64']]);
        if (! hash_equals($backup->sha256, strtolower($data['sha256']))) {
            throw new BusinessRuleException('The stored copy does not match this backup.');
        }
        if ($backup->status !== Backup::STORED) {
            $backup->update(['status' => Backup::STORED, 'stored_by' => $request->user()->id, 'stored_at' => now()]);
            Audit::log('backup.stored', "Stored backup {$backup->file_name} on Samba", $backup);
        }

        return $backup->summary();
    }

    /** Replaces everything in the database, and signs everyone out. Asks for the password again, because it cannot be undone from here. */
    public function restore(Request $request): JsonResponse
    {
        abort_unless($request->user()->isAdmin(), 403, 'Only an admin can restore the database.');
        $data = $request->validate([
            'backup' => ['required', 'file'],
            'secret_key' => ['required', 'string', 'max:200'],
            'password' => ['required', 'string', 'max:255'],
            'check_only' => ['sometimes', 'boolean'],
        ]);
        if (! Hash::check($data['password'], $request->user()->password)) {
            throw ValidationException::withMessages(['password' => 'Your password is not correct.']);
        }
        DatabaseRestore::run($data['backup']->getRealPath(), $data['secret_key'], $request->user()->name, $data['backup']->getClientOriginalName(), $request->boolean('check_only'));

        return response()->json(null, 204);
    }

    private function onlyManagers(Request $request): void
    {
        abort_unless($request->user()->allows('settings.manage'), 403, 'Your role does not allow this. Ask an admin.');
    }

    private function onlyBackupPc(Request $request): void
    {
        abort_unless(Setting::values()['backup_device_id'] === $request->attributes->get('device')->id, 403, 'This PC is not the backup PC.');
    }
}
