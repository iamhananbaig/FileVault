<?php

namespace Tests\Feature;

use App\Models\AuditLog;
use Illuminate\Support\Str;
use LogicException;
use Tests\TestCase;

class FilingTest extends TestCase
{
    public function test_follows_the_naming_rule(): void
    {
        $this->reserve()->assertCreated()
            ->assertJsonPath('file.relative_path', 'TAX/Reply/2026/2026-12-23_TAX_Reply_PRA-Notice.xlsx')
            ->assertJsonPath('version.relative_path', 'TAX/Reply/2026/_History/2026-12-23_TAX_Reply_PRA-Notice.xlsx/v0001.xlsx');
    }

    public function test_never_repeats_a_name_even_in_other_letter_case(): void
    {
        $this->reserve();
        $this->assertStringEndsWith('_PRA-Notice-2.xlsx', $this->reserve()->json('file.relative_path'));
        $this->assertStringEndsWith('_pra-notice-3.xlsx', $this->reserve(['subject' => 'pra notice'])->json('file.relative_path'));
        $this->assertStringEndsWith('_PRA-Notice.pdf', $this->reserve(['extension' => '.PDF'])->json('file.relative_path'));
    }

    public function test_a_retry_returns_the_same_file_and_version(): void
    {
        $key = (string) Str::uuid();
        $first = $this->reserve(['request_key' => $key])->assertCreated();
        $this->reserve(['request_key' => $key])->assertOk()->assertJsonPath('file.id', $first->json('file.id'))->assertJsonPath('version.id', $first->json('version.id'));

        $this->confirm($first->json('version.id'))->assertOk();
        $next = fn () => $this->as()->postJson("/api/v1/files/{$first->json('file.id')}/versions", ['request_key' => '33333333-3333-4333-8333-333333333333', 'sha256' => hash('sha256', 'new')]);
        $this->assertSame(2, $next()->assertCreated()->json('version_no'));
        $this->assertSame(2, $next()->assertOk()->json('version_no'));
    }

    public function test_a_key_gives_the_same_file_whoever_asks(): void
    {
        $key = (string) Str::uuid();
        $this->reserve(['request_key' => $key]);
        $this->makeUser('s@test.local');
        $this->reserve(['request_key' => $key], $this->login('s@test.local')->json('access_token'))->assertOk();
        $this->assertDatabaseCount('files', 1);
    }

    public function test_a_file_appears_only_after_it_is_confirmed(): void
    {
        $file = $this->reserve();
        $id = $file->json('file.id');
        $this->as()->getJson('/api/v1/files')->assertJsonCount(0, 'data');
        $this->as()->postJson("/api/v1/files/{$id}/versions", ['request_key' => (string) Str::uuid(), 'sha256' => hash('sha256', Str::random())])->assertUnprocessable();

        $this->confirm($file->json('version.id'))->assertOk()->assertJsonPath('status', 'stored');
        $this->confirm($file->json('version.id'))->assertOk();
        $this->confirm($file->json('version.id'), 'other')->assertUnprocessable();
        $this->as()->getJson('/api/v1/files?path='.urlencode(strtolower($file->json('file.relative_path'))))
            ->assertJsonCount(1, 'data')->assertJsonPath('data.0.current_version', 1);
        $this->as()->getJson("/api/v1/files/{$id}/versions")->assertJsonCount(1)->assertJsonPath('0.changelog', 'First version');
    }

    public function test_an_expired_number_is_not_reused_and_can_still_be_confirmed(): void
    {
        $file = $this->reserve();
        $id = $file->json('file.id');
        $this->confirm($file->json('version.id'));
        $reserve = fn () => $this->as()->postJson("/api/v1/files/{$id}/versions", ['request_key' => (string) Str::uuid(), 'sha256' => hash('sha256', Str::random())]);
        $two = $reserve();
        $this->travel(8)->days();
        $this->token = $this->login('admin@test.local')->json('access_token');
        $this->artisan('vault:expire-reservations')->assertSuccessful();

        $three = $reserve()->assertJsonPath('version_no', 3);
        $this->confirm($three->json('id'), 'three')->assertOk();
        $this->confirm($two->json('id'), 'two')->assertOk();
        $this->as()->getJson('/api/v1/files')->assertJsonPath('data.0.current_version', 3);
    }

    public function test_refuses_bad_input(): void
    {
        $this->reserve(['extension' => 'exe'])->assertJsonValidationErrors('extension');
        $this->reserve(['doc_date' => '23/12/2026'])->assertJsonValidationErrors('doc_date');
        $this->reserve(['subject' => '???'])->assertJsonValidationErrors('subject');
        $this->reply->update(['is_active' => false]);
        $this->reserve()->assertUnprocessable();
    }

    public function test_a_used_department_code_is_fixed_but_names_can_change(): void
    {
        $url = "/api/v1/departments/{$this->reply->department_id}";
        $this->as()->patchJson($url, ['code' => 'taxes'])->assertOk()->assertJsonPath('code', 'TAXES');
        $this->reserve();
        $this->as()->patchJson($url, ['code' => 'TAX'])->assertJsonValidationErrors('code');
        $this->as()->patchJson($url, ['name' => 'Taxation', 'is_active' => false])->assertOk();
        $this->as()->patchJson("/api/v1/document-types/{$this->reply->id}", ['name' => 'Answer'])
            ->assertJsonPath('name', 'Answer')->assertJsonPath('code', 'Reply');
        $this->as()->deleteJson($url)->assertMethodNotAllowed();
    }

    public function test_adds_departments_and_types(): void
    {
        $id = $this->as()->postJson('/api/v1/departments', ['code' => 'hr', 'name' => 'People'])->assertCreated()->assertJsonPath('code', 'HR')->json('id');
        $type = ['department_id' => $id, 'name' => 'Offer letter'];
        $this->as()->postJson('/api/v1/document-types', $type)->assertCreated()->assertJsonPath('code', 'Offer-letter');
        $this->as()->postJson('/api/v1/document-types', ['name' => 'offer LETTER'] + $type)->assertJsonValidationErrors('name');
        $this->as()->postJson('/api/v1/departments', ['code' => 'A/B', 'name' => 'x'])->assertJsonValidationErrors('code');
        $this->as()->getJson('/api/v1/departments')->assertJsonCount(2)->assertJsonPath('0.types.0.name', 'Offer letter');
    }

    public function test_the_audit_log_cannot_be_changed(): void
    {
        $this->expectException(LogicException::class);
        AuditLog::first()->update(['description' => 'x']);
    }
}
