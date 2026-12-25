<?php

namespace Tests\Feature;

use App\Models\DocumentType;
use Illuminate\Support\Facades\Cache;
use Illuminate\Support\Str;

/** An admin on 1 December 2026, the types a case needs, and short ways to file and look. */
trait WorksOnCases
{
    protected array $types = [];

    protected function setUp(): void
    {
        parent::setUp();
        $this->travelTo('2026-12-01 09:00');
        Cache::flush(); // Sign-in limits counted at today's real date would never run out in the past.
        $this->token = $this->login('admin@test.local')->json('access_token');
        foreach (['Notice', 'Working', 'Proof', 'Bill'] as $name) {
            $this->types[$name] = DocumentType::create(['department_id' => $this->reply->department_id, 'code' => $name, 'name' => $name])->id;
        }
        $this->types['Reply'] = $this->reply->id;
    }

    /** Files and stores a document, and returns its id. */
    protected function filed(string $type, ?array $case = null, string $subject = '', string $content = 'x'): int
    {
        $file = $this->reserve(['document_type_id' => $this->types[$type], 'subject' => $subject ?: ($case ? null : $type), 'case' => $case])->assertCreated();
        $this->confirm($file->json('version.id'), $content)->assertOk();

        return $file->json('file.id');
    }

    protected function change(int $file, string $content, array $extra = []): void
    {
        $version = $this->as()->postJson("/api/v1/files/{$file}/versions", $extra + ['request_key' => (string) Str::uuid(), 'sha256' => hash('sha256', $content)])->assertCreated();
        $this->confirm($version->json('id'), $content)->assertOk();
    }

    protected function newCase(string $due = '2026-12-20', string $code = 'PRA Nov26'): array
    {
        $this->filed('Notice', [
            'label' => 'notice',
            'new_case' => ['title' => 'Sales tax November', 'short_code' => $code, 'authority' => 'PRA', 'tax_type' => 'Sales tax', 'tax_period' => 'Nov 2026', 'reference_no' => 'REF/77'],
            'new_round' => ['notice_no' => 'N-1', 'received_on' => '2026-12-01', 'due_on' => $due],
        ]);

        return $this->as()->getJson('/api/v1/cases')->json('0');
    }

    protected function show(int $id): array
    {
        return $this->as()->getJson("/api/v1/cases/{$id}")->assertOk()->json();
    }

    protected function submit(int $round, int $reply, array $extra = [])
    {
        return $this->as()->postJson("/api/v1/rounds/{$round}/submit", $extra + ['submitted_on' => '2026-12-10', 'reply_file_id' => $reply]);
    }
}
