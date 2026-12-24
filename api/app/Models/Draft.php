<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;

class Draft extends Model
{
    public const OPEN = 'open';

    public const FINISHED = 'finished';

    public const DISCARDED = 'discarded';

    protected $guarded = ['id'];

    protected $attributes = ['status' => self::OPEN];

    protected function casts(): array
    {
        return ['based_on' => 'integer', 'latest_version' => 'integer', 'file_id' => 'integer', 'user_id' => 'integer', 'device_id' => 'integer'];
    }

    public function user(): BelongsTo
    {
        return $this->belongsTo(User::class);
    }

    public function device(): BelongsTo
    {
        return $this->belongsTo(Device::class);
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return $this->only(['id', 'file_id', 'based_on', 'latest_version', 'relative_path', 'status']);
    }
}
