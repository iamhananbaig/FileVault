<?php

namespace App\Models;

use Carbon\CarbonImmutable;
use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;
use LogicException;

/** Rows are only ever added. Written by App\Support\Audit. */
class AuditLog extends Model
{
    public const UPDATED_AT = null;

    protected $table = 'audit_log';

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['details' => 'array'];
    }

    protected static function booted(): void
    {
        static::updating(fn () => throw new LogicException('The audit log cannot be changed.'));
        static::deleting(fn () => throw new LogicException('The audit log cannot be changed.'));
    }

    public function user(): BelongsTo
    {
        return $this->belongsTo(User::class);
    }

    public function device(): BelongsTo
    {
        return $this->belongsTo(Device::class);
    }

    /**
     * @param  array<int, string>  $names  of users, by id
     * @return array<string, mixed>
     */
    public function summary(array $names): array
    {
        return [
            'id' => $this->id,
            'at' => $this->created_at->format('Y-m-d\TH:i:s'),
            'user_name' => $this->user?->name,
            'device_name' => $this->device?->name,
            'action' => $this->action,
            'description' => $this->description,
            'changes' => $this->changes($names),
        ];
    }

    /**
     * What changed, in words. Numbers of other rows mean nothing to a reader, so only people are named.
     *
     * @param  array<int, string>  $names
     * @return list<array{field: string, from: ?string, to: ?string}>
     */
    private function changes(array $names): array
    {
        $details = $this->details ?? [];
        // Settings are logged as two lists, and everything else field by field.
        if (is_array($details['from'] ?? null) && is_array($details['to'] ?? null)) {
            $details = collect($details['to'])->map(fn ($to, $field) => ['from' => $details['from'][$field] ?? null, 'to' => $to])->all();
        }
        $people = ['assigned_to', 'owner_id', 'final_by', 'changelog_by', 'created_by', 'to'];
        $text = function (string $field, mixed $value) use ($names, $people): ?string {
            if ($value === null || $value === '' || $value === []) {
                return null;
            }
            if (is_int($value) && in_array($field, $people, true)) {
                return $names[$value] ?? (string) $value;
            }
            if (is_bool($value)) {
                return $value ? 'yes' : 'no';
            }
            if (is_array($value)) {
                return implode(', ', array_map(fn ($v) => is_scalar($v) ? (string) $v : json_encode($v), $value));
            }

            // Times are logged in UTC, and everyone reads them in local time.
            if (is_string($value) && preg_match('/^\d{4}-\d\d-\d\dT[\d:.]+Z$/', $value)) {
                $value = CarbonImmutable::parse($value)->setTimezone(config('app.timezone'))->format('Y-m-d H:i:s');
            }

            return preg_replace(['/^(\d{4}-\d\d-\d\d)[T ]00:00:00.*$/', '/^(\d{4}-\d\d-\d\d)[T ](\d\d:\d\d).*$/'], ['$1', '$1 $2'], (string) $value);
        };
        $changes = [];
        foreach ($details as $field => $value) {
            if (in_array($field, ['id', 'created_at', 'updated_at', 'request_key'], true) || (str_ends_with($field, '_id') && $field !== 'owner_id')) {
                continue;
            }
            $isChange = is_array($value) && array_key_exists('from', $value) && array_key_exists('to', $value);
            [$from, $to] = $isChange ? [$text($field, $value['from']), $text($field, $value['to'])] : [null, $text($field, $value)];
            // Two people can have the same name, and handing over between them is still a change.
            $isHandover = $isChange && in_array($field, $people, true) && $value['from'] !== $value['to'];
            if ($from !== $to || $isHandover) {
                $changes[] = ['field' => ucfirst(str_replace('_', ' ', preg_replace('/_(id|by)$/', '', $field))), 'from' => $from, 'to' => $to];
            }
        }

        return $changes;
    }
}
