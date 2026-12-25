<?php

namespace App\Support;

use App\Exceptions\BusinessRuleException;
use App\Models\Role;
use App\Models\User;

/** Nobody can hand out, or take away, a permission they do not hold themselves. */
final class Access
{
    private function __construct(public readonly User $user) {}

    /** One change to users or roles at a time, checked against who the user is now and not when the request began. */
    public static function lock(User $user): self
    {
        Role::where('is_admin', true)->lockForUpdate()->firstOrFail();
        $user = User::with('role')->findOrFail($user->id);
        abort_unless($user->is_active && $user->allows('users.manage'), 403, 'Your role does not allow this. Ask an admin.');

        return new self($user);
    }

    /** @param  list<string>  $permissions */
    public function mustHold(array $permissions): void
    {
        if (array_diff($permissions, $this->user->role->granted())) {
            throw new BusinessRuleException('This includes permissions that you do not have yourself.');
        }
    }

    /** Only an admin can give or change the Admin role, even for someone who holds every permission. */
    public function mustOutrank(Role $role): void
    {
        if ($role->is_admin && ! $this->user->isAdmin()) {
            throw new BusinessRuleException('Only an admin can do this.');
        }
        $this->mustHold($role->granted());
    }
}
