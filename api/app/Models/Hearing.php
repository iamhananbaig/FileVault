<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\HasMany;

/** Papers handed in at a hearing are locked once submitted, like a reply (H4). */
class Hearing extends Model
{
    public const RESULTS = ['adjourned', 'documents', 'awaited'];

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['starts_at' => 'datetime', 'result_at' => 'datetime', 'hearing_no' => 'integer', 'case_id' => 'integer', 'round_id' => 'integer', 'next_hearing_id' => 'integer'];
    }

    public function annexes(): HasMany
    {
        return $this->hasMany(Annex::class)->orderBy('position');
    }

    public function name(): string
    {
        return "Hearing {$this->hearing_no}";
    }
}
