<?php

namespace Tests\Feature;

use App\Models\AuditLog;
use Illuminate\Support\Str;
use Tests\TestCase;

class VersionTest extends TestCase
{
    private int $file;

    private string $path;

    protected function setUp(): void
    {
        parent::setUp();
        $reserved = $this->reserve();
        $this->file = $reserved->json('file.id');
        $this->path = $reserved->json('file.relative_path');
        $this->confirm($reserved->json('version.id'), 'one')->assertOk();
    }

    private function next(string $content, array $extra = [], ?string $token = null)
    {
        return $this->as($token)->postJson("/api/v1/files/{$this->file}/versions", $extra + ['request_key' => (string) Str::uuid(), 'sha256' => hash('sha256', $content)]);
    }

    private function store(string $content): int
    {
        $id = $this->next($content)->assertCreated()->json('id');
        $this->confirm($id, $content)->assertOk();

        return $id;
    }

    private function restoreFrom(int $number, ?string $key = null)
    {
        return $this->as()->postJson("/api/v1/files/{$this->file}/restore", ['request_key' => $key ?? (string) Str::uuid(), 'version_no' => $number]);
    }

    private function draft(int $from, ?string $token = null)
    {
        return $this->as($token)->postJson("/api/v1/files/{$this->file}/drafts", ['request_key' => (string) Str::uuid(), 'based_on' => $from]);
    }

    private function history(): array
    {
        return $this->as()->getJson("/api/v1/files/{$this->file}/versions")->json();
    }

    public function test_restoring_2_when_3_is_latest_makes_4_and_keeps_3(): void
    {
        $this->store('two');
        $this->store('three');
        $key = (string) Str::uuid();
        $four = $this->restoreFrom(2, $key)->assertCreated()->assertJsonPath('version_no', 4);
        $this->restoreFrom(2, $key)->assertOk()->assertJsonPath('version_no', 4);
        $this->confirm($four->json('id'), 'wrong content')->assertUnprocessable();
        $this->confirm($four->json('id'), 'two')->assertOk();

        $history = $this->history();
        $this->assertSame([4, 3, 2, 1], array_column($history, 'version_no'));
        $this->assertSame([2, 'Restored from 2', 'Test'], [$history[0]['restored_from'], $history[0]['changelog'], $history[0]['user_name']]);
        $this->restoreFrom(9)->assertUnprocessable();
    }

    public function test_a_finished_draft_from_3_of_5_is_6_based_on_3(): void
    {
        foreach (['two', 'three', 'four', 'five'] as $content) {
            $this->store($content);
        }
        $draft = $this->draft(3)->assertCreated()->assertJsonPath('latest_version', 5);
        $this->assertStringContainsString('/_Drafts/2026-12-23_TAX_Reply_PRA-Notice_from-v3_draft-', $draft->json('relative_path'));
        $this->draft(2)->assertUnprocessable();

        $six = $this->next('edited', ['draft_id' => $draft->json('id')])->assertCreated()->assertJsonPath('version_no', 6)->assertJsonPath('based_on', 3);
        $this->confirm($six->json('id'), 'edited')->assertOk();
        $this->assertNull($this->history()[0]['changelog']);
        $this->next('again', ['draft_id' => $draft->json('id')])->assertUnprocessable();
        $this->draft(6)->assertCreated();
    }

    public function test_a_discarded_draft_frees_the_file_and_only_its_owner_or_an_admin_can_discard_it(): void
    {
        $id = $this->draft(1)->json('id');
        $this->makeUser('s@test.local');
        $staff = $this->login('s@test.local', self::PC2)->json('access_token');
        $this->as($staff)->patchJson("/api/v1/drafts/{$id}", ['status' => 'discarded'])->assertForbidden();
        $this->as()->patchJson("/api/v1/drafts/{$id}", ['status' => 'finished'])->assertUnprocessable();
        $this->as()->patchJson("/api/v1/drafts/{$id}", ['status' => 'discarded'])->assertOk();
        $this->draft(1, $staff)->assertCreated();
    }

    public function test_two_pcs_do_not_store_the_same_content_twice(): void
    {
        $other = $this->login('admin@test.local', self::PC2)->json('access_token');
        $first = $this->next('two')->assertCreated();
        $this->next('two', token: $other)->assertConflict()->assertJsonPath('code', 'stored_elsewhere');
        $this->next('different', token: $other)->assertCreated()->assertJsonPath('version_no', 3);
        $this->confirm($first->json('id'), 'two')->assertOk();
        $this->next('two', token: $other)->assertConflict();
    }

    public function test_changelogs_can_be_added_corrected_and_searched(): void
    {
        $id = $this->store('two');
        $change = fn (string $text) => $this->as()->patchJson("/api/v1/versions/{$id}", ['changelog' => $text]);
        $change('Corrected 100% input tax')->assertOk()->assertJsonPath('changelog', 'Corrected 100% input tax');
        $change('Corrected 5% output tax')->assertOk();
        $change('')->assertUnprocessable();
        $this->assertEquals(['from' => 'Corrected 100% input tax', 'to' => 'Corrected 5% output tax'], AuditLog::latest('id')->firstWhere('action', 'version.changelog')->details);

        $this->reserve(['subject' => 'Other']);
        foreach (['output' => 1, '5%' => 1, 'pra corrected' => 1, '100%' => 0, 'pra_notice' => 0, 'notice' => 1] as $text => $count) {
            $this->as()->getJson('/api/v1/files?search='.urlencode((string) $text))->assertOk()->assertJsonCount($count, 'data');
        }
    }

    public function test_shows_who_has_a_file_open(): void
    {
        $put = fn (array $paths) => $this->as()->putJson('/api/v1/sessions', ['paths' => $paths])->assertNoContent();
        $openBy = fn () => $this->as()->getJson('/api/v1/files')->json('data.0.open_by');
        $put([strtoupper($this->path), 'not/filed.xlsx']);
        $put([$this->path]);
        $this->assertSame(['Test'], $openBy());
        $this->assertDatabaseCount('open_sessions', 1);
        $put([]);
        $this->assertSame([], $openBy());

        $put([$this->path]);
        $this->travel(11)->minutes();
        $this->assertSame([], $openBy());
    }

    public function test_a_missing_file_is_marked_and_restoring_brings_it_back(): void
    {
        $mark = fn (bool $missing) => $this->as()->postJson('/api/v1/files/presence', ['path' => $this->path, 'missing' => $missing])->assertNoContent();
        $mark(true);
        $this->as()->getJson('/api/v1/files?status=missing')->assertJsonCount(1, 'data');
        $mark(false);
        $this->as()->getJson('/api/v1/files?status=missing')->assertJsonCount(0, 'data');
        $mark(true);
        $this->confirm($this->restoreFrom(1)->json('id'), 'one')->assertOk();
        $this->as()->getJson('/api/v1/files')->assertJsonPath('data.0.status', 'active');
    }
}
