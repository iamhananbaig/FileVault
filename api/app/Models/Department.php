<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\HasMany;
use Illuminate\Database\Eloquent\Relations\HasManyThrough;

/** The code is part of folder names, so it is fixed once a file uses it. */
class Department extends Model
{
    protected $fillable = ['code', 'name', 'is_active'];

    protected $attributes = ['is_active' => true];

    protected function casts(): array
    {
        return ['is_active' => 'boolean'];
    }

    public function types(): HasMany
    {
        return $this->hasMany(DocumentType::class);
    }

    public function files(): HasManyThrough
    {
        return $this->hasManyThrough(Document::class, DocumentType::class);
    }
}
