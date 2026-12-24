<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\Backup;
use App\Models\Setting;
use App\Support\Audit;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;

class SettingController extends Controller
{
    /** Also carries the last good backup, so every admin's PC can warn when one was missed. */
    public function index(): array
    {
        return [
            ...Setting::values(),
            'last_backup_at' => Backup::where('status', Backup::STORED)->latest('stored_at')->first()?->stored_at?->toIso8601String(),
        ];
    }

    public function update(Request $request): array
    {
        $data = $request->validate([
            'backup_device_id' => ['sometimes', 'nullable', 'integer', 'exists:devices,id'],
            'backup_time' => ['sometimes', 'required', 'date_format:H:i'],
        ]);
        DB::transaction(function () use ($data) {
            $before = Setting::values();
            foreach ($data as $key => $value) {
                Setting::updateOrCreate(['key' => $key], ['value' => $value]);
            }
            Audit::log('settings.updated', 'Changed the backup settings', details: ['from' => array_intersect_key($before, $data), 'to' => $data]);
        });

        return $this->index();
    }
}
