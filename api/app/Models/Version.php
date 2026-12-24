<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;

class Version extends Model
{
    public const RESERVED = 'reserved';

    public const STORED = 'stored';

    public const EXPIRED = 'expired';

    protected $guarded = ['id'];

    protected $attributes = ['status' => self::RESERVED];

    protected function casts(): array
    {
        return [
            'version_no' => 'integer', 'size' => 'integer', 'file_id' => 'integer', 'created_by' => 'integer', 'device_id' => 'integer',
            'restored_from' => 'integer', 'based_on' => 'integer', 'draft_id' => 'integer',
            'edited_here' => 'boolean', 'stored_at' => 'datetime', 'changelog_at' => 'datetime',
        ];
    }

    public function creator(): BelongsTo
    {
        return $this->belongsTo(User::class, 'created_by');
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return $this->only(['id', 'file_id', 'version_no', 'relative_path', 'status', 'sha256', 'size', 'restored_from', 'based_on', 'changelog'])
            + ['stored_at' => $this->stored_at?->toIso8601String(), 'user_name' => $this->creator?->name];
    }
}
