<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Relations\BelongsToMany;
use Illuminate\Database\Eloquent\Relations\HasMany;
use Illuminate\Foundation\Auth\User as Authenticatable;

class User extends Authenticatable
{
    public const ADMIN = 'admin';

    public const STAFF = 'staff';

    protected $fillable = ['name', 'email', 'password', 'role', 'is_active', 'password_changed_at'];

    protected $hidden = ['password'];

    protected $attributes = ['role' => self::STAFF, 'is_active' => true, 'token_version' => 0];

    protected function casts(): array
    {
        return [
            'password' => 'hashed',
            'is_active' => 'boolean',
            'token_version' => 'integer',
            'password_changed_at' => 'datetime',
            'last_login_at' => 'datetime',
        ];
    }

    /** Each user has their own list (S1). */
    public function favourites(): BelongsToMany
    {
        return $this->belongsToMany(Document::class, 'favourites', 'user_id', 'file_id');
    }

    public function refreshTokens(): HasMany
    {
        return $this->hasMany(RefreshToken::class);
    }

    public function isAdmin(): bool
    {
        return $this->role === self::ADMIN;
    }

    /** Invalidates every access token at once and revokes all refresh tokens. */
    public function signOutEverywhere(): void
    {
        $this->increment('token_version');
        $this->refreshTokens()->whereNull('revoked_at')->update(['revoked_at' => now()]);
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return [
            'id' => $this->id,
            'name' => $this->name,
            'email' => $this->email,
            'role' => $this->role,
            'is_active' => $this->is_active,
            // The app then shows only the "set a new password" screen.
            'must_change_password' => $this->password_changed_at === null,
        ];
    }
}
