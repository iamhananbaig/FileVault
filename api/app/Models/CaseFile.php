<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;

/** A file's place in a case. The file itself stays in its own folder. */
class CaseFile extends Model
{
    public const LABELS = ['notice', 'working', 'reply', 'proof', 'extension', 'hearing paper', 'order', 'stay', 'appeal', 'other'];

    /** What a round can submit, and what can have annexes. */
    public const REPLIES = ['reply', 'appeal'];

    protected $table = 'case_file';

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['case_id' => 'integer', 'round_id' => 'integer', 'file_id' => 'integer', 'hearing_id' => 'integer'];
    }

    public function submittedVersion(): BelongsTo
    {
        return $this->belongsTo(Version::class, 'submitted_version_id');
    }

    public function file(): BelongsTo
    {
        return $this->belongsTo(Document::class, 'file_id');
    }
}
