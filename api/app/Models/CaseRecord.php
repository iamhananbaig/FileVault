<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;
use Illuminate\Database\Eloquent\Relations\HasMany;

/** One matter, from the first notice to closing (the `cases` table; "case" is a reserved word in PHP). */
class CaseRecord extends Model
{
    protected $table = 'cases';

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['closed_at' => 'datetime'];
    }

    public function owner(): BelongsTo
    {
        return $this->belongsTo(User::class, 'owner_id');
    }

    /** Newest first. */
    public function rounds(): HasMany
    {
        return $this->hasMany(CaseRound::class, 'case_id')->orderByDesc('round_no');
    }

    public function links(): HasMany
    {
        return $this->hasMany(CaseFile::class, 'case_id');
    }

    public function dueDates(): HasMany
    {
        return $this->hasMany(DueDate::class, 'case_id')->orderBy('due_on');
    }

    /** Worked out from the latest event, so it can never disagree with the rounds (T8). */
    public function status(): string
    {
        $latest = $this->rounds->first();

        return match (true) {
            $this->closed_at !== null => 'Closed',
            $latest === null => 'Open',
            $latest->submitted_on === null => 'Reply due',
            default => 'Waiting for authority',
        };
    }

    /** @return array<string, mixed> Needs rounds, dueDates and owner loaded. */
    public function summary(): array
    {
        $due = $this->dueDates->firstWhere('done_at', null);

        return $this->only(['id', 'title', 'short_code', 'authority', 'tax_type', 'tax_period', 'reference_no', 'owner_id']) + [
            'owner_name' => $this->owner->name,
            'status' => $this->status(),
            'next_due_on' => $due ? substr((string) $due->due_on, 0, 10) : null,
            'rounds' => $this->rounds->map(fn (CaseRound $r) => ['id' => $r->id, 'round_no' => $r->round_no, 'is_submitted' => $r->submitted_on !== null])->values(),
        ];
    }
}
