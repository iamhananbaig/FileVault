<?php

namespace App\Http\Controllers\Api;

use App\Exceptions\BusinessRuleException;
use App\Http\Controllers\Controller;
use App\Models\Role;
use App\Models\User;
use App\Support\Access;
use App\Support\Audit;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\Rules\Password;

class UserController extends Controller
{
    public function index(): Collection
    {
        return User::with('role')->orderBy('name')->get()->map->summary();
    }

    /** The password is temporary: the user must set their own at the first sign-in. */
    public function store(Request $request): JsonResponse
    {
        $request->merge(['email' => strtolower(trim((string) $request->input('email')))]);
        $data = $request->validate([
            'name' => ['required', 'string', 'max:255'],
            'email' => ['required', 'email', 'max:191', 'unique:users'],
            'role_id' => ['required', 'integer', 'exists:roles,id'],
            'password' => ['required', 'string', 'max:255', Password::min(10)->letters()->numbers()],
        ]);
        $user = DB::transaction(function () use ($request, $data) {
            Access::lock($request->user())->mustOutrank(Role::findOrFail($data['role_id']));
            $user = User::create($data);
            Audit::log('user.created', "Added {$user->email} as {$user->role->name}", $user);

            return $user;
        });

        return response()->json($user->summary(), 201);
    }

    public function update(Request $request, User $user): array
    {
        $data = $request->validate([
            'name' => ['sometimes', 'required', 'string', 'max:255'],
            'role_id' => ['sometimes', 'integer', 'exists:roles,id'],
            'is_active' => ['sometimes', 'boolean'],
            'password' => ['sometimes', 'string', 'max:255', Password::min(10)->letters()->numbers()],
        ]);

        DB::transaction(function () use ($request, $user, $data) {
            $access = Access::lock($request->user());
            $user->refresh();
            $self = $user->is($access->user);
            if ($self && (($data['role_id'] ?? $user->role_id) !== $user->role_id || ! ($data['is_active'] ?? true))) {
                throw new BusinessRuleException('You cannot switch off your own account or change your own role.');
            }
            if (! $self) {
                $access->mustOutrank($user->role);
            }
            if (isset($data['role_id'])) {
                $access->mustOutrank(Role::findOrFail($data['role_id']));
            }
            if (isset($data['password'])) {
                $data['password_changed_at'] = $self ? now() : null;
            }
            Audit::update($user, $data, 'user.updated', isset($data['password']) ? "Reset the password of {$user->email}" : "Changed {$user->email}");
            if (isset($data['password']) || ! $user->is_active) {
                $user->signOutEverywhere();
            }
        });

        return $user->refresh()->summary();
    }
}
