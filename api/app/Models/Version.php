<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

class Version extends Model
{
    public const RESERVED = 'reserved';

    public const STORED = 'stored';

    public const EXPIRED = 'expired';

    protected $guarded = ['id'];

    protected $attributes = ['status' => self::RESERVED];

    protected function casts(): array
    {
        return ['version_no' => 'integer', 'size' => 'integer', 'file_id' => 'integer', 'created_by' => 'integer', 'stored_at' => 'datetime'];
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return $this->only(['id', 'file_id', 'version_no', 'relative_path', 'status', 'sha256', 'size', 'changelog'])
            + ['stored_at' => $this->stored_at?->toIso8601String()];
    }
}
