<?php

namespace Tests;

use App\Models\Department;
use App\Models\DocumentType;
use App\Models\Role;
use App\Models\User;
use Illuminate\Foundation\Testing\RefreshDatabase;
use Illuminate\Foundation\Testing\TestCase as BaseTestCase;
use Illuminate\Support\Str;
use Illuminate\Testing\TestResponse;

/** Each test starts with an admin signed in on one PC, and the department TAX with the type Reply. */
abstract class TestCase extends BaseTestCase
{
    use RefreshDatabase;

    protected const PC1 = '11111111-1111-4111-8111-111111111111';

    protected const PC2 = '22222222-2222-4222-8222-222222222222';

    protected User $admin;

    protected string $token;

    protected DocumentType $reply;

    protected function setUp(): void
    {
        parent::setUp();
        $this->admin = $this->makeUser('admin@test.local', 'Admin');
        $this->reply = Department::create(['code' => 'TAX', 'name' => 'Tax'])->types()->create(['code' => 'Reply', 'name' => 'Reply']);
        $this->token = $this->login('admin@test.local')->json('access_token');
    }

    /** Guards remember the user; every request must sign in afresh, like production. */
    public function call($method, $uri, $parameters = [], $cookies = [], $files = [], $server = [], $content = null)
    {
        $this->app['auth']->forgetGuards();

        return parent::call($method, $uri, $parameters, $cookies, $files, $server, $content);
    }

    protected function makeUser(string $email, string $role = 'Staff'): User
    {
        return User::create(['name' => 'Test', 'email' => $email, 'password' => 'password12', 'role_id' => Role::where('name', $role)->value('id'), 'password_changed_at' => now()]);
    }

    protected function login(string $email, string $device = self::PC1, string $password = 'password12'): TestResponse
    {
        return $this->postJson('/api/v1/auth/login', [
            'email' => $email, 'password' => $password, 'device_id' => $device, 'device_name' => 'PC',
        ])->assertOk();
    }

    protected function as(?string $token = null): static
    {
        return $this->withToken($token ?? $this->token);
    }

    protected function reserve(array $data = [], ?string $token = null): TestResponse
    {
        return $this->as($token)->postJson('/api/v1/files', $data + [
            'request_key' => (string) Str::uuid(),
            'document_type_id' => $this->reply->id,
            'doc_date' => '2026-12-23',
            'subject' => 'PRA Notice',
            'extension' => 'xlsx',
        ]);
    }

    protected function confirm(int $versionId, string $content = 'x'): TestResponse
    {
        return $this->as()->postJson("/api/v1/versions/{$versionId}/confirm", ['sha256' => hash('sha256', $content), 'size' => strlen($content)]);
    }
}
