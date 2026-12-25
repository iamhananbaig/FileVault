<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\HasMany;

class Role extends Model
{
    /**
     * Saving versions, changelogs and drafts needs no permission, because refusing it could lose someone's work.
     */
    public const PERMISSIONS = [
        'files.create' => 'File new documents',
        'files.restore' => 'Restore older versions',
        'files.final' => 'Mark files as Final',
        'cases.manage' => 'Manage cases and due dates',
        'cases.submit' => 'Record submissions, which locks the round',
        'departments.manage' => 'Manage departments and types',
        'users.manage' => 'Manage users and roles',
        'settings.manage' => 'Manage backup settings and PCs',
        'audit.view' => 'See the activity history of everyone',
    ];

    protected $guarded = ['id', 'is_admin'];

    protected function casts(): array
    {
        return ['is_admin' => 'boolean', 'permissions' => 'array'];
    }

    public static function admin(): self
    {
        return self::where('is_admin', true)->firstOrFail();
    }

    public function users(): HasMany
    {
        return $this->hasMany(User::class);
    }

    /** @return list<string> */
    public function granted(): array
    {
        return $this->is_admin ? array_keys(self::PERMISSIONS) : array_values(array_intersect(array_keys(self::PERMISSIONS), $this->permissions));
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return $this->only(['id', 'name', 'is_admin']) + ['permissions' => $this->granted(), 'users_count' => $this->users()->count()];
    }
}
