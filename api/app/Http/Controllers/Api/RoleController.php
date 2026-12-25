<?php

namespace App\Http\Controllers\Api;

use App\Exceptions\BusinessRuleException;
use App\Http\Controllers\Controller;
use App\Models\Role;
use App\Support\Access;
use App\Support\Audit;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\Rule;

class RoleController extends Controller
{
    /** Also carries every permission there is, so the app needs no list of its own. */
    public function index(): array
    {
        return [
            'roles' => Role::orderByDesc('is_admin')->orderBy('name')->get()->map->summary(),
            'permissions' => collect(Role::PERMISSIONS)->map(fn (string $name, string $key) => compact('key', 'name'))->values(),
        ];
    }

    public function store(Request $request): JsonResponse
    {
        $data = $this->validated($request);
        $role = DB::transaction(function () use ($request, $data) {
            Access::lock($request->user())->mustHold($data['permissions']);
            $role = Role::create($data);
            Audit::log('role.created', "Added the role {$role->name}", $role, ['permissions' => $data['permissions']]);

            return $role;
        });

        return response()->json($role->refresh()->summary(), 201);
    }

    public function update(Request $request, Role $role): array
    {
        $data = $this->validated($request, $role);
        DB::transaction(function () use ($request, $role, $data) {
            $access = Access::lock($request->user());
            $role->refresh();
            $this->notAdmin($role);
            if ($role->id === $access->user->role_id) {
                throw new BusinessRuleException('You cannot change your own role.');
            }
            $access->mustHold([...$role->granted(), ...$data['permissions']]);
            Audit::update($role, $data, 'role.updated', "Changed the role {$role->name}");
        });

        return $role->summary();
    }

    public function destroy(Request $request, Role $role): JsonResponse
    {
        DB::transaction(function () use ($request, $role) {
            $access = Access::lock($request->user());
            $this->notAdmin($role);
            if ($role->users()->exists()) {
                throw new BusinessRuleException('People still have this role. Give them another one first.');
            }
            $access->mustHold($role->granted());
            Audit::log('role.deleted', "Deleted the role {$role->name}", $role, ['permissions' => $role->permissions]);
            $role->delete();
        });

        return response()->json(null, 204);
    }

    private function notAdmin(Role $role): void
    {
        if ($role->is_admin) {
            throw new BusinessRuleException('The Admin role always has every permission and cannot be changed.');
        }
    }

    /** @return array{name: string, permissions: list<string>} */
    private function validated(Request $request, ?Role $role = null): array
    {
        return $request->validate([
            'name' => ['required', 'string', 'max:60', Rule::unique('roles')->ignore($role)],
            'permissions' => ['present', 'array'],
            'permissions.*' => ['string', 'distinct', Rule::in(array_keys(Role::PERMISSIONS))],
        ]);
    }
}
