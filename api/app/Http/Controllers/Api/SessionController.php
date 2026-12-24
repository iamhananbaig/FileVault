<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\Document;
use App\Models\OpenSession;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;

class SessionController extends Controller
{
    /**
     * The full list of files open in Excel on this PC. The app sends it on every change and every few
     * minutes, so a lost message corrects itself.
     */
    public function update(Request $request): JsonResponse
    {
        $data = $request->validate(['paths' => ['present', 'array', 'max:200'], 'paths.*' => ['string', 'max:400']]);
        $device = $request->attributes->get('device');
        $paths = array_map(mb_strtolower(...), $data['paths']);
        $open = $paths === [] ? collect() : Document::whereRaw('lower(relative_path) in ('.implode(',', array_fill(0, count($paths), '?')).')', $paths)->pluck('id');

        DB::transaction(function () use ($request, $device, $open) {
            $current = OpenSession::where('device_id', $device->id)->whereNull('closed_at')->lockForUpdate()->get()->keyBy('file_id');
            foreach ($current as $fileId => $session) {
                $session->update($open->contains($fileId) ? ['last_seen_at' => now()] : ['closed_at' => now()]);
            }
            foreach ($open->diff($current->keys()) as $fileId) {
                OpenSession::create(['file_id' => $fileId, 'user_id' => $request->user()->id, 'device_id' => $device->id, 'opened_at' => now(), 'last_seen_at' => now()]);
            }
        });

        return response()->json(null, 204);
    }
}
