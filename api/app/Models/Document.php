<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\BelongsTo;
use Illuminate\Database\Eloquent\Relations\BelongsToMany;
use Illuminate\Database\Eloquent\Relations\HasMany;

/** A filed document (the `files` table). Paths are relative to the vault folder, with forward slashes. */
class Document extends Model
{
    public const RESERVED = 'reserved';

    public const ACTIVE = 'active';

    public const EXPIRED = 'expired';

    public const MISSING = 'missing';

    protected $table = 'files';

    protected $guarded = ['id'];

    protected $attributes = ['status' => self::RESERVED, 'current_version' => 0];

    protected function casts(): array
    {
        return ['current_version' => 'integer', 'created_by' => 'integer', 'final_version' => 'integer', 'document_type_id' => 'integer', 'final_at' => 'datetime'];
    }

    public function type(): BelongsTo
    {
        return $this->belongsTo(DocumentType::class, 'document_type_id');
    }

    public function versions(): HasMany
    {
        return $this->hasMany(Version::class, 'file_id');
    }

    public function cases(): BelongsToMany
    {
        return $this->belongsToMany(CaseRecord::class, 'case_file', 'file_id', 'case_id');
    }

    public function openSessions(): HasMany
    {
        return $this->hasMany(OpenSession::class, 'file_id');
    }

    public function favouritedBy(): BelongsToMany
    {
        return $this->belongsToMany(User::class, 'favourites', 'file_id', 'user_id');
    }

    public function drafts(): HasMany
    {
        return $this->hasMany(Draft::class, 'file_id');
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return [
            'id' => $this->id,
            'document_type_id' => $this->document_type_id,
            'subject' => $this->subject,
            'doc_date' => substr((string) $this->doc_date, 0, 10),
            'relative_path' => $this->relative_path,
            'status' => $this->status,
            'current_version' => $this->current_version,
            'final_version' => $this->final_version,
        ];
    }
}
