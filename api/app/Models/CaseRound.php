<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;
use Illuminate\Database\Eloquent\Relations\HasMany;

/** One notice and everything done to answer it. Locked once submitted. */
class CaseRound extends Model
{
    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['round_no' => 'integer', 'case_id' => 'integer', 'reply_file_id' => 'integer'];
    }

    public function case(): BelongsTo
    {
        return $this->belongsTo(CaseRecord::class, 'case_id');
    }

    public function name(): string
    {
        return "Round {$this->round_no}";
    }

    public function annexes(): HasMany
    {
        return $this->hasMany(Annex::class, 'round_id')->orderBy('position');
    }

    public function replyVersion(): BelongsTo
    {
        return $this->belongsTo(Version::class, 'reply_version_id');
    }
}
