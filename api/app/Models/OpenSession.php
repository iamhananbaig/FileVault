<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Builder;
use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;

/** A file open in Excel on one PC. */
class OpenSession extends Model
{
    public $timestamps = false;

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['opened_at' => 'datetime', 'last_seen_at' => 'datetime', 'closed_at' => 'datetime'];
    }

    public function user(): BelongsTo
    {
        return $this->belongsTo(User::class);
    }

    /** The app reports every few minutes. Silence means the PC went off without saying so. */
    public function scopeActive(Builder $query): void
    {
        $query->whereNull('closed_at')->where('last_seen_at', '>', now()->subMinutes(10));
    }
}
