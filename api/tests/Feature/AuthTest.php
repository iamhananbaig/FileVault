<?php

namespace Tests\Feature;

use App\Models\AuditLog;
use App\Models\Role;
use Tests\TestCase;

class AuthTest extends TestCase
{
    private function refreshWith(string $token)
    {
        return $this->postJson('/api/v1/auth/refresh', ['refresh_token' => $token]);
    }

    public function test_needs_a_valid_token(): void
    {
        $this->getJson('/api/v1/auth/me')->assertUnauthorized();
        $this->as('rubbish')->getJson('/api/v1/auth/me')->assertUnauthorized();
        $this->as()->getJson('/api/v1/auth/me')->assertOk()->assertJsonPath('is_admin', true);
    }

    public function test_an_expired_access_token_is_refused_and_can_be_refreshed(): void
    {
        config(['jwt.access_ttl' => -10]);
        $login = $this->login('admin@test.local');
        $this->as($login->json('access_token'))->getJson('/api/v1/auth/me')->assertUnauthorized();
        config(['jwt.access_ttl' => 900]);
        $this->as($this->refreshWith($login->json('refresh_token'))->assertOk()->json('access_token'))->getJson('/api/v1/auth/me')->assertOk();
    }

    public function test_reusing_a_refresh_token_ends_the_session(): void
    {
        $first = $this->login('admin@test.local')->json('refresh_token');
        $second = $this->refreshWith($first)->assertOk()->json('refresh_token');
        $this->assertNotSame($first, $second);
        $this->travel(11)->minutes();
        $this->refreshWith($first)->assertUnauthorized();
        $this->refreshWith($second)->assertUnauthorized();
        $this->assertTrue(AuditLog::where('action', 'auth.refresh-reuse')->exists());
    }

    public function test_a_lost_reply_does_not_sign_out_but_only_once_an_hour(): void
    {
        $first = $this->login('admin@test.local')->json('refresh_token');
        $lost = $this->refreshWith($first)->assertOk()->json('refresh_token');
        $again = $this->refreshWith($first)->assertOk()->json('refresh_token');
        $next = $this->refreshWith($again)->assertOk()->json('refresh_token');
        // The token from the lost reply turning up means that someone copied one.
        $this->refreshWith($lost)->assertUnauthorized();
        $this->refreshWith($next)->assertUnauthorized();
    }

    public function test_a_token_whose_replacement_was_used_is_never_accepted_again(): void
    {
        $first = $this->login('admin@test.local')->json('refresh_token');
        $second = $this->refreshWith($first)->json('refresh_token');
        $third = $this->refreshWith($second)->json('refresh_token');
        $this->refreshWith($first)->assertUnauthorized();
        $this->refreshWith($third)->assertUnauthorized();
    }

    public function test_a_wrong_password_is_refused_logged_and_limited(): void
    {
        $try = fn () => $this->postJson('/api/v1/auth/login', ['email' => 'admin@test.local', 'password' => 'no', 'device_id' => self::PC1, 'device_name' => 'PC']);
        $try()->assertUnprocessable();
        $this->assertTrue(AuditLog::where('action', 'auth.failed')->exists());
        for ($i = 0; $i < 10; $i++) {
            $last = $try();
        }
        $last->assertTooManyRequests();
    }

    public function test_disabling_a_user_works_at_once(): void
    {
        $staff = $this->makeUser('s@test.local');
        $login = $this->login('s@test.local', self::PC2);
        $this->as()->patchJson("/api/v1/users/{$staff->id}", ['is_active' => false])->assertOk();
        $this->as($login->json('access_token'))->getJson('/api/v1/auth/me')->assertUnauthorized();
        $this->refreshWith($login->json('refresh_token'))->assertUnauthorized();
    }

    public function test_blocking_a_pc_works_at_once_and_keeps_it_out(): void
    {
        $login = $this->login('admin@test.local', self::PC2);
        $this->as()->patchJson('/api/v1/devices/'.$login->json('device_id'), ['is_active' => false])->assertOk();
        $this->as($login->json('access_token'))->getJson('/api/v1/auth/me')->assertUnauthorized();
        $this->refreshWith($login->json('refresh_token'))->assertUnauthorized();
        $this->postJson('/api/v1/auth/login', ['email' => 'admin@test.local', 'password' => 'password12', 'device_id' => self::PC2, 'device_name' => 'PC'])
            ->assertForbidden()->assertJsonPath('code', 'device_blocked');
        $this->as()->getJson('/api/v1/auth/me')->assertOk();
    }

    public function test_signing_out_ends_the_refresh_token(): void
    {
        $login = $this->login('admin@test.local');
        $this->as($login->json('access_token'))->postJson('/api/v1/auth/logout')->assertNoContent();
        $this->refreshWith($login->json('refresh_token'))->assertUnauthorized();
    }

    public function test_a_new_user_must_set_their_own_password(): void
    {
        $this->as()->postJson('/api/v1/users', ['name' => 'New', 'email' => 'New@Test.local', 'role_id' => $this->staff(), 'password' => 'temporary1'])->assertCreated();
        $login = $this->login('new@test.local', password: 'temporary1');
        $token = $login->json('access_token');
        $this->as($token)->getJson('/api/v1/departments')->assertForbidden()->assertJsonPath('code', 'password_change_required');
        $change = ['current_password' => 'temporary1', 'password' => 'mine-only-22', 'password_confirmation' => 'mine-only-22'];
        $new = $this->as($token)->putJson('/api/v1/auth/password', $change)->assertOk()->json('access_token');
        $this->as($token)->getJson('/api/v1/auth/me')->assertUnauthorized();
        $this->as($new)->getJson('/api/v1/departments')->assertOk();
    }

    public function test_staff_cannot_use_admin_routes(): void
    {
        $this->makeUser('s@test.local');
        $token = $this->login('s@test.local')->json('access_token');
        foreach (['users', 'devices'] as $uri) {
            $this->as($token)->getJson("/api/v1/{$uri}")->assertForbidden();
        }
        foreach (['users', 'departments', 'document-types', 'backups'] as $uri) {
            $this->as($token)->postJson("/api/v1/{$uri}")->assertForbidden();
        }
        $this->as($token)->getJson('/api/v1/departments')->assertOk();
    }

    public function test_an_admin_cannot_lock_themselves_out(): void
    {
        $this->as()->patchJson("/api/v1/users/{$this->admin->id}", ['is_active' => false])->assertUnprocessable();
        $this->as()->patchJson("/api/v1/users/{$this->admin->id}", ['role_id' => $this->staff()])->assertUnprocessable();
    }

    public function test_the_console_adds_the_first_admin(): void
    {
        $this->artisan('app:create-admin', ['email' => 'boss@test.local', '--name' => 'Boss'])
            ->expectsQuestion('Password (at least 10 characters, with letters and numbers)', 'long-enough-1')->assertSuccessful();
        $this->login('boss@test.local', password: 'long-enough-1')->assertJsonPath('user.is_admin', true);
    }

    private function staff(): int
    {
        return Role::where('name', 'Staff')->value('id');
    }
}
