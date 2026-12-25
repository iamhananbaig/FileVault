<?php

namespace Tests\Feature;

use App\Models\Role;
use Illuminate\Support\Str;
use Tests\TestCase;

class RoleTest extends TestCase
{
    /** A user whose role holds just these permissions, signed in. */
    private function having(array $permissions, string $email = 'some@test.local'): string
    {
        Role::create(['name' => $email, 'permissions' => $permissions]);
        $this->makeUser($email, $email);

        return $this->login($email, self::PC2)->json('access_token');
    }

    public function test_each_permission_opens_only_its_own_routes(): void
    {
        $file = $this->reserve()->assertCreated();
        $this->confirm($file->json('version.id'));
        $id = $file->json('file.id');
        $routes = [
            'files.create' => ['post', '/files'],
            'files.restore' => ['post', "/files/{$id}/restore"],
            'files.final' => ['put', "/files/{$id}/final"],
            'cases.manage' => ['post', '/cases'],
            'departments.manage' => ['post', '/departments'],
            'users.manage' => ['get', '/users'],
            'settings.manage' => ['patch', '/settings'],
            'audit.view' => ['get', '/audit'],
        ];
        foreach (array_keys($routes) as $held) {
            $token = $this->having([$held], "{$held}@test.local");
            foreach ($routes as $needed => [$method, $path]) {
                $status = $this->as($token)->json($method, "/api/v1{$path}")->status();
                $this->assertSame($held === $needed, $status !== 403, "{$held} on {$path} gave {$status}");
            }
        }
        $this->assertSame([], array_diff(array_keys(Role::PERMISSIONS), array_keys($routes), ['cases.submit']));
    }

    public function test_someone_with_no_permissions_can_still_save_their_work(): void
    {
        $file = $this->reserve()->assertCreated();
        $this->confirm($file->json('version.id'));
        $token = $this->having([]);
        $this->as($token)->getJson('/api/v1/files')->assertOk()->assertJsonCount(1, 'data');
        $this->as($token)->postJson("/api/v1/files/{$file->json('file.id')}/versions", ['request_key' => (string) Str::uuid(), 'sha256' => hash('sha256', 'new')])->assertCreated();
    }

    public function test_filing_into_a_case_needs_the_case_permission(): void
    {
        $token = $this->having(['files.create']);
        $case = ['label' => 'notice', 'new_case' => ['title' => 'A', 'short_code' => 'A']];
        $this->reserve(['case' => $case], $token)->assertForbidden();
        $this->reserve([], $token)->assertCreated();
        $this->assertDatabaseCount('cases', 0);
    }

    public function test_an_admin_adds_changes_and_deletes_roles(): void
    {
        $this->as()->getJson('/api/v1/roles')->assertJsonCount(9, 'permissions')->assertJsonPath('roles.0.name', 'Admin')->assertJsonCount(9, 'roles.0.permissions');
        $id = $this->as()->postJson('/api/v1/roles', ['name' => 'Reader', 'permissions' => []])->assertCreated()->json('id');
        $this->as()->postJson('/api/v1/roles', ['name' => 'Reader', 'permissions' => []])->assertJsonValidationErrors('name');
        $this->as()->postJson('/api/v1/roles', ['name' => 'X', 'permissions' => ['made.up']])->assertUnprocessable();
        $user = $this->makeUser('r@test.local', 'Reader');
        $token = $this->login('r@test.local', self::PC2)->json('access_token');
        $this->reserve([], $token)->assertForbidden();
        // A change works at once, without signing in again.
        $this->as()->patchJson("/api/v1/roles/{$id}", ['name' => 'Filer', 'permissions' => ['files.create']])->assertOk()->assertJsonPath('users_count', 1);
        $this->reserve([], $token)->assertCreated();
        $this->as()->deleteJson("/api/v1/roles/{$id}")->assertUnprocessable();
        $this->as()->patchJson("/api/v1/users/{$user->id}", ['role_id' => Role::where('name', 'Staff')->value('id')])->assertOk();
        $this->as()->deleteJson("/api/v1/roles/{$id}")->assertNoContent();
        $admin = Role::admin()->id;
        $this->as()->patchJson("/api/v1/roles/{$admin}", ['name' => 'Boss', 'permissions' => []])->assertUnprocessable();
        $this->as()->deleteJson("/api/v1/roles/{$admin}")->assertUnprocessable();
    }

    public function test_nobody_can_give_more_than_they_have(): void
    {
        $token = $this->having(['users.manage', 'files.create'], 'manager@test.local');
        $new = fn (int $role) => $this->as($token)->postJson('/api/v1/users', ['name' => 'N', 'email' => Str::random(8).'@test.local', 'role_id' => $role, 'password' => 'temporary1']);
        $new(Role::admin()->id)->assertUnprocessable();
        $new(Role::where('name', 'Staff')->value('id'))->assertUnprocessable();
        $this->as($token)->postJson('/api/v1/roles', ['name' => 'Big', 'permissions' => ['settings.manage']])->assertUnprocessable();
        $small = $this->as($token)->postJson('/api/v1/roles', ['name' => 'Small', 'permissions' => ['files.create']])->assertCreated()->json('id');
        $made = $new($small)->assertCreated()->json('id');

        // Nor reset an admin's password, nor raise their own role or someone else's.
        $this->as($token)->patchJson("/api/v1/users/{$this->admin->id}", ['password' => 'taken-over-1'])->assertUnprocessable();
        $this->as($token)->patchJson("/api/v1/users/{$made}", ['role_id' => Role::admin()->id])->assertUnprocessable();
        $own = Role::where('name', 'manager@test.local')->value('id');
        $this->as($token)->patchJson("/api/v1/roles/{$own}", ['name' => 'Me', 'permissions' => ['users.manage']])->assertUnprocessable();
        $this->as($token)->patchJson("/api/v1/roles/{$small}", ['name' => 'Small', 'permissions' => ['files.final']])->assertUnprocessable();

        // Holding every permission is still not being an admin.
        $all = $this->having(array_keys(Role::PERMISSIONS), 'all@test.local');
        $this->as($all)->patchJson("/api/v1/users/{$this->admin->id}", ['is_active' => false])->assertUnprocessable();
    }
}
