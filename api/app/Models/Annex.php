<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;

class Annex extends Model
{
    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['position' => 'integer', 'round_id' => 'integer', 'hearing_id' => 'integer', 'parent_file_id' => 'integer', 'file_id' => 'integer'];
    }

    public function file(): BelongsTo
    {
        return $this->belongsTo(Document::class, 'file_id');
    }

    public function submittedVersion(): BelongsTo
    {
        return $this->belongsTo(Version::class, 'submitted_version_id');
    }

    /** 1 is A, 26 is Z, 27 is AA. */
    public static function letter(int $position): string
    {
        for ($letters = ''; $position > 0; $position = intdiv($position - 1, 26)) {
            $letters = chr(65 + ($position - 1) % 26).$letters;
        }

        return $letters;
    }
}
