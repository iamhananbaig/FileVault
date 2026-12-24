<?php

namespace Tests\Feature;

use App\Models\Department;
use Tests\TestCase;

class FindingTest extends TestCase
{
    /** Files a document and returns its id and path. */
    private function filed(array $data): array
    {
        $file = $this->reserve($data)->assertCreated();
        $this->confirm($file->json('version.id'), json_encode($data))->assertOk();

        return [$file->json('file.id'), $file->json('file.relative_path')];
    }

    private function subjects(string $query, ?string $token = null): array
    {
        return array_column($this->as($token)->getJson("/api/v1/files?{$query}")->assertOk()->json('data'), 'subject');
    }

    public function test_filters_by_department_type_and_date(): void
    {
        $memo = Department::create(['code' => 'HR', 'name' => 'People'])->types()->create(['code' => 'Memo', 'name' => 'Memo']);
        $this->filed(['subject' => 'A', 'doc_date' => '2026-01-10']);
        $this->filed(['subject' => 'B', 'doc_date' => '2026-02-10']);
        $this->filed(['subject' => 'C', 'doc_date' => '2026-02-20', 'document_type_id' => $memo->id]);

        $this->assertSame(['C'], $this->subjects("department_id={$memo->department_id}"));
        $this->assertSame(['B', 'A'], $this->subjects("document_type_id={$this->reply->id}"));
        $this->assertSame(['C', 'B'], $this->subjects('from=2026-02-10'));
        $this->assertSame(['B'], $this->subjects('from=2026-02-10&to=2026-02-10'));
        $this->assertSame([], $this->subjects('to=2026-02-15&search=C'));
    }

    public function test_each_user_has_their_own_favourites_and_recent_files(): void
    {
        [$a, $pathA] = $this->filed(['subject' => 'A']);
        $this->travel(1)->minutes();
        $this->filed(['subject' => 'B']);
        $this->makeUser('s@test.local');
        $staff = $this->login('s@test.local', self::PC2)->json('access_token');

        $this->as()->putJson("/api/v1/files/{$a}/favourite", ['favourite' => true])->assertNoContent();
        $this->as()->putJson("/api/v1/files/{$a}/favourite", ['favourite' => true])->assertNoContent();
        $this->assertSame(['A'], $this->subjects('list=favourites'));
        $this->assertSame([], $this->subjects('list=favourites', $staff));
        $this->as()->getJson('/api/v1/files?path='.urlencode($pathA))->assertJsonPath('data.0.is_favourite', true);

        $this->assertSame(['B', 'A'], $this->subjects('list=recent'));
        $this->assertSame([], $this->subjects('list=recent', $staff));
        $this->travel(1)->minutes();
        $this->as()->putJson('/api/v1/sessions', ['paths' => [$pathA]])->assertNoContent();
        $this->assertSame(['A', 'B'], $this->subjects('list=recent'));
        $this->as($staff)->putJson('/api/v1/sessions', ['paths' => [$pathA]])->assertNoContent();
        $this->assertSame(['A'], $this->subjects('list=recent', $staff));

        $this->as()->putJson("/api/v1/files/{$a}/favourite", ['favourite' => false])->assertNoContent();
        $this->assertSame([], $this->subjects('list=favourites'));
    }
}
