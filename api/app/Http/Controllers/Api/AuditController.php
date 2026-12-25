<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\AuditLog;
use App\Models\User;
use Illuminate\Http\Request;
use Illuminate\Validation\Rule;

/** Who did what, and when. Only for reading: rows are never changed. */
class AuditController extends Controller
{
    private const PAGE = 50;

    /** Actions start with one of these. */
    private const AREAS = [
        'cases' => ['case.', 'round.', 'annexes.', 'hearing.', 'order.', 'due-date.'],
        'files' => ['file.', 'version.', 'draft.'],
        'people' => ['user.', 'role.', 'auth.'],
        'settings' => ['settings.', 'device.', 'department.', 'document-type.', 'type.', 'backup.'],
    ];

    /** Newest first. `before` is the last id of the page above, so that new rows never shift the pages. */
    public function index(Request $request): array
    {
        $data = $request->validate([
            'search' => ['nullable', 'string', 'max:100'],
            'area' => ['nullable', Rule::in(array_keys(self::AREAS))],
            'user_id' => ['nullable', 'integer'],
            'from' => ['nullable', 'date_format:Y-m-d'],
            'to' => ['nullable', 'date_format:Y-m-d'],
            'before' => ['nullable', 'integer'],
        ]);
        $rows = AuditLog::with('user', 'device')
            ->when($data['area'] ?? null, fn ($q, $area) => $q->where(function ($q) use ($area) {
                foreach (self::AREAS[$area] as $start) {
                    $q->orWhere('action', 'like', $start.'%');
                }
            }))
            ->when($data['user_id'] ?? null, fn ($q, $id) => $q->where('user_id', $id))
            ->when($data['from'] ?? null, fn ($q, $day) => $q->where('created_at', '>=', $day.' 00:00:00'))
            ->when($data['to'] ?? null, fn ($q, $day) => $q->where('created_at', '<=', $day.' 23:59:59'))
            ->when($data['before'] ?? null, fn ($q, $id) => $q->where('id', '<', $id))
            ->when($data['search'] ?? null, function ($q, $text) {
                foreach (preg_split('/\s+/', trim($text)) as $word) {
                    $q->whereRaw("description like ? escape '!'", ['%'.str_replace(['!', '%', '_'], ['!!', '!%', '!_'], $word).'%']);
                }
            })
            ->orderByDesc('id')->limit(self::PAGE + 1)->get();
        $names = User::pluck('name', 'id')->all();

        return ['rows' => $rows->take(self::PAGE)->map->summary($names)->values(), 'has_more' => $rows->count() > self::PAGE];
    }
}
