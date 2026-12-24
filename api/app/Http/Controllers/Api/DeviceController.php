<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\Device;
use App\Support\Audit;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;

class DeviceController extends Controller
{
    public function index(): Collection
    {
        return Device::orderBy('name')->get()->map($this->row(...));
    }

    /** Blocking a PC signs it out at once and keeps it out. */
    public function update(Request $request, Device $device): array
    {
        $data = $request->validate(['is_active' => ['required', 'boolean']]);
        DB::transaction(function () use ($device, $data) {
            Audit::update($device, $data, $data['is_active'] ? 'device.unblocked' : 'device.blocked', ($data['is_active'] ? 'Unblocked ' : 'Blocked ').$device->name);
            if (! $device->is_active) {
                $device->refreshTokens()->whereNull('revoked_at')->update(['revoked_at' => now()]);
            }
        });

        return $this->row($device);
    }

    private function row(Device $device): array
    {
        return $device->only(['id', 'name', 'app_version', 'is_active', 'last_ip'])
            + ['last_seen_at' => $device->last_seen_at?->toIso8601String()];
    }
}
