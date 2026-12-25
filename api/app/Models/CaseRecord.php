<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;
use Illuminate\Database\Eloquent\Relations\HasMany;

/** One matter, from the first notice to closing (the `cases` table; "case" is a reserved word in PHP). */
class CaseRecord extends Model
{
    public const REPLY_DUE = 'Reply due';

    public const WAITING = 'Waiting for authority';

    public const ORDER = 'Order received';

    public const APPEALED = 'Under appeal';

    protected $table = 'cases';

    protected $guarded = ['id'];

    protected $attributes = ['last_event' => 'Open'];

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

    /** Newest first. */
    public function hearings(): HasMany
    {
        return $this->hasMany(Hearing::class, 'case_id')->orderByDesc('starts_at');
    }

    /** Newest first. */
    public function orders(): HasMany
    {
        return $this->hasMany(CaseOrder::class, 'case_id')->orderByDesc('received_on')->orderByDesc('id');
    }

    /** The latest event (T8). Reopening a closed case brings back the status it had. */
    public function status(): string
    {
        return $this->closed_at !== null ? 'Closed' : $this->last_event;
    }

    /**
     * Every case from the first notice to the latest appeal, in that order (H8).
     *
     * @return list<array<string, mixed>>
     */
    public function chain(): array
    {
        $first = $this;
        while ($first->parent_case_id) {
            $first = self::findOrFail($first->parent_case_id);
        }
        $chain = [];
        $add = function (self $case, int $depth) use (&$add, &$chain): void {
            $chain[] = $case->only(['id', 'title', 'short_code', 'forum']) + ['status' => $case->status(), 'depth' => $depth];
            foreach (self::where('parent_case_id', $case->id)->orderBy('id')->get() as $appeal) {
                $add($appeal, $depth + 1);
            }
        };
        $add($first, 0);

        return $chain;
    }

    /** @return array<string, mixed> Needs rounds, dueDates and owner loaded. */
    public function summary(): array
    {
        $due = $this->dueDates->firstWhere('done_at', null);

        return $this->only(['id', 'title', 'short_code', 'authority', 'tax_type', 'tax_period', 'reference_no', 'forum', 'parent_case_id', 'owner_id']) + [
            'owner_name' => $this->owner->name,
            'status' => $this->status(),
            'next_due_on' => $due ? substr((string) $due->due_on, 0, 10) : null,
            'rounds' => $this->rounds->map(fn (CaseRound $r) => ['id' => $r->id, 'round_no' => $r->round_no, 'is_submitted' => $r->submitted_on !== null])->values(),
        ];
    }
}
