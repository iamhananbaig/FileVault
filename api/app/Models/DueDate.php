<?php

namespace App\Models;

use Carbon\CarbonImmutable;
use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;

/** The user enters every date. Fincubed Vault never works out a legal deadline. */
class DueDate extends Model
{
    /** These end by recording the result or the next step, not by hand. */
    public const FOLLOWED = ['hearing', 'next step'];

    private const DAYS_BEFORE = [7, 3, 1];

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['done_at' => 'datetime', 'assigned_to' => 'integer'];
    }

    public function case(): BelongsTo
    {
        return $this->belongsTo(CaseRecord::class, 'case_id');
    }

    public function file(): BelongsTo
    {
        return $this->belongsTo(Document::class, 'file_id');
    }

    public function hearing(): BelongsTo
    {
        return $this->belongsTo(Hearing::class);
    }

    public function person(): BelongsTo
    {
        return $this->belongsTo(User::class, 'assigned_to');
    }

    /**
     * The latest reminder that should have been shown by today: 7, 3 and 1 days before, on the day, then
     * daily (C5). One missed while the PC was off is therefore shown at the next start.
     */
    public function reminderFor(CarbonImmutable $today): ?string
    {
        $due = CarbonImmutable::parse(substr((string) $this->due_on, 0, 10));
        if ($today->gte($due)) {
            return $today->toDateString();
        }
        foreach (array_reverse(self::DAYS_BEFORE) as $days) {
            if ($today->gte($due->subDays($days))) {
                return $due->subDays($days)->toDateString();
            }
        }

        return null;
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return $this->only(['id', 'case_id', 'round_id', 'file_id', 'kind', 'change_reason', 'extension_file_id', 'assigned_to']) + [
            // From the day after a hearing, the reminder asks what happened (H2).
            'title' => $this->kind === 'hearing' && substr((string) $this->due_on, 0, 10) < CarbonImmutable::today()->toDateString()
                ? "Record the result of {$this->title}" : $this->title,
            'original_due_on' => substr((string) $this->original_due_on, 0, 10),
            'due_on' => substr((string) $this->due_on, 0, 10),
            'assigned_name' => $this->person->name,
            'is_done' => $this->done_at !== null,
            'about' => $this->case ? $this->case->short_code : ($this->file ? basename($this->file->relative_path) : null),
        ];
    }
}
