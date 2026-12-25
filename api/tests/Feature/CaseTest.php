<?php

namespace Tests\Feature;

use App\Models\Annex;
use App\Models\AuditLog;
use App\Models\Document;
use App\Models\DocumentType;
use Illuminate\Support\Facades\Cache;
use Illuminate\Support\Str;
use Tests\TestCase;

class CaseTest extends TestCase
{
    private array $types = [];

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
    private function filed(string $type, ?array $case = null, string $subject = '', string $content = 'x'): int
    {
        $file = $this->reserve(['document_type_id' => $this->types[$type], 'subject' => $subject ?: ($case ? null : $type), 'case' => $case])->assertCreated();
        $this->confirm($file->json('version.id'), $content)->assertOk();

        return $file->json('file.id');
    }

    private function change(int $file, string $content, array $extra = []): void
    {
        $version = $this->as()->postJson("/api/v1/files/{$file}/versions", $extra + ['request_key' => (string) Str::uuid(), 'sha256' => hash('sha256', $content)])->assertCreated();
        $this->confirm($version->json('id'), $content)->assertOk();
    }

    private function newCase(string $due = '2026-12-20', string $code = 'PRA Nov26'): array
    {
        $this->filed('Notice', [
            'label' => 'notice',
            'new_case' => ['title' => 'Sales tax November', 'short_code' => $code, 'authority' => 'PRA', 'tax_type' => 'Sales tax', 'tax_period' => 'Nov 2026', 'reference_no' => 'REF/77'],
            'new_round' => ['notice_no' => 'N-1', 'received_on' => '2026-12-01', 'due_on' => $due],
        ]);

        return $this->as()->getJson('/api/v1/cases')->json('0');
    }

    private function show(int $id): array
    {
        return $this->as()->getJson("/api/v1/cases/{$id}")->assertOk()->json();
    }

    private function submit(int $round, int $reply, array $extra = [])
    {
        return $this->as()->postJson("/api/v1/rounds/{$round}/submit", $extra + ['submitted_on' => '2026-12-10', 'reply_file_id' => $reply]);
    }

    public function test_two_notices_make_two_rounds_and_the_first_reply_is_unchanged(): void
    {
        $case = $this->newCase();
        $this->assertSame(['PRA-Nov26', 'Reply due', '2026-12-20'], [$case['short_code'], $case['status'], $case['next_due_on']]);
        $one = $case['rounds'][0]['id'];
        $reply = $this->filed('Reply', ['label' => 'reply', 'case_id' => $case['id'], 'round_id' => $one]);
        $this->submit($one, $reply)->assertUnprocessable()->assertJsonValidationErrors('proof');
        $this->filed('Proof', ['label' => 'proof', 'case_id' => $case['id'], 'round_id' => $one]);
        $this->submit($one, $reply)->assertNoContent();
        $this->assertSame('Waiting for authority', $this->show($case['id'])['status']);
        $this->assertNull($this->show($case['id'])['next_due_on']);

        $this->filed('Notice', ['label' => 'notice', 'case_id' => $case['id'], 'new_round' => ['received_on' => '2027-01-05', 'due_on' => '2027-01-14']]);
        $shown = $this->show($case['id']);
        $this->assertSame(['Reply due', '2027-01-14'], [$shown['status'], $shown['next_due_on']]);
        $this->assertSame([2, 1], array_column($shown['round_details'], 'round_no'));
        $second = $this->filed('Reply', ['label' => 'reply', 'case_id' => $case['id'], 'round_id' => $shown['round_details'][0]['id']]);
        $this->assertNotSame($reply, $second);

        $names = collect($this->show($case['id'])['round_details'])->flatMap(fn ($r) => array_column(array_column($r['files'], 'file'), 'relative_path'))->map(basename(...))->all();
        $this->assertContains('2026-12-23_TAX_Reply_PRA-Nov26-R1.xlsx', $names);
        $this->assertContains('2026-12-23_TAX_Reply_PRA-Nov26-R2.xlsx', $names);
        $this->assertSame(1, $this->show($case['id'])['round_details'][1]['reply_version']['version_no']);
        $this->reserve(['document_type_id' => $this->types['Working'], 'case' => ['label' => 'working', 'case_id' => $case['id'], 'round_id' => $one]])->assertUnprocessable();
    }

    public function test_a_retry_does_not_make_a_second_case_and_a_failure_leaves_nothing(): void
    {
        $data = ['request_key' => (string) Str::uuid(), 'document_type_id' => $this->types['Notice'], 'subject' => null, 'case' => [
            'label' => 'notice', 'new_case' => ['title' => 'A', 'short_code' => 'A1'], 'new_round' => ['received_on' => '2026-12-01', 'due_on' => '2026-12-09'],
        ]];
        $first = $this->reserve($data)->assertCreated()->json('file.id');
        $this->assertSame($first, $this->reserve($data)->assertOk()->json('file.id'));
        $this->reserve(['request_key' => (string) Str::uuid()] + $data)->assertUnprocessable()->assertJsonValidationErrors('short_code');
        $this->assertDatabaseCount('cases', 1);
        $this->assertDatabaseCount('files', 1);
        $this->reserve(['subject' => null])->assertJsonValidationErrors('subject');
        $this->reserve(['case' => ['label' => 'reply']])->assertJsonValidationErrors('case.case_id');
    }

    public function test_any_detail_finds_the_case_and_its_files(): void
    {
        $this->newCase();
        $this->newCase(code: 'FBR-1');
        foreach (['PRA-Nov26' => 1, 'sales tax' => 2, 'nov 2026' => 2, 'ref/77' => 2, 'n-1' => 2, 'nothing' => 0] as $text => $count) {
            $this->as()->getJson('/api/v1/cases?search='.urlencode($text))->assertJsonCount($count);
        }
        $this->as()->getJson('/api/v1/files?search='.urlencode('ref/77'))->assertJsonCount(2, 'data');
    }

    public function test_annexes_are_lettered_linked_reordered_and_locked_with_their_version(): void
    {
        $case = $this->newCase();
        $round = $case['rounds'][0]['id'];
        $reply = $this->filed('Reply', ['label' => 'reply', 'case_id' => $case['id'], 'round_id' => $round]);
        [$a, $b, $c] = [$this->filed('Bill', subject: 'Bills', content: 'a'), $this->filed('Bill', subject: 'Ledger', content: 'b'), $this->filed('Bill', subject: 'Bank', content: 'c')];
        $url = "/api/v1/rounds/{$round}/annexes";
        $this->as()->postJson($url, ['parent_file_id' => $a, 'file_ids' => [$b]])->assertUnprocessable();
        $this->as()->postJson($url, ['parent_file_id' => $reply, 'file_ids' => [$b, $a, $c]])->assertNoContent();
        $this->as()->postJson($url, ['parent_file_id' => $reply, 'file_ids' => [$b]])->assertUnprocessable();

        $list = fn (int $index = 0) => collect($this->show($case['id'])['round_details'][$index]['annexes']);
        $this->assertSame(['A' => 'Ledger', 'B' => 'Bills', 'C' => 'Bank'], $list()->pluck('title', 'letter')->all());
        $ids = $list()->pluck('id')->all();
        $this->as()->putJson($url, ['parent_file_id' => $reply, 'order' => [$ids[1], $ids[0]]])->assertUnprocessable();
        $this->as()->putJson($url, ['parent_file_id' => $reply, 'order' => [$ids[1], $ids[0], $ids[2]]])->assertNoContent();
        $this->as()->patchJson("/api/v1/annexes/{$ids[1]}", ['title' => 'Purchase bills'])->assertNoContent();
        $this->assertSame(['A' => 'Purchase bills', 'B' => 'Ledger', 'C' => 'Bank'], $list()->pluck('title', 'letter')->all());
        $this->as()->deleteJson("/api/v1/annexes/{$ids[1]}")->assertNoContent();
        $this->assertSame(['A' => 'Ledger', 'B' => 'Bank'], $list()->pluck('title', 'letter')->all());

        $this->submit($round, $reply, ['without_proof' => true])->assertNoContent();
        $this->as()->deleteJson("/api/v1/annexes/{$ids[0]}")->assertUnprocessable();
        $this->as()->postJson($url, ['parent_file_id' => $reply, 'file_ids' => [$a]])->assertUnprocessable();

        // Edited later: the round still opens what was sent.
        $this->change($c, 'c edited');
        $sent = $list()->firstWhere('letter', 'B');
        $this->assertSame([1, 2], [$sent['submitted_version']['version_no'], $sent['file']['current_version']]);
        $folder = $this->as()->getJson("/api/v1/rounds/{$round}/submission")->assertOk()->json();
        $this->assertSame(['Reply', 'Annex-A', 'Annex-B'], array_column($folder, 'name'));
        $this->assertSame(hash('sha256', 'c'), $folder[2]['version']['sha256']);

        // The same file under another letter in the next round.
        $this->filed('Notice', ['label' => 'notice', 'case_id' => $case['id'], 'new_round' => ['received_on' => '2027-01-05', 'due_on' => '2027-01-14']]);
        $two = $this->show($case['id'])['round_details'][0]['id'];
        $next = $this->filed('Reply', ['label' => 'reply', 'case_id' => $case['id'], 'round_id' => $two]);
        $this->as()->postJson("/api/v1/rounds/{$two}/annexes", ['parent_file_id' => $next, 'file_ids' => [$c]])->assertNoContent();
        $this->assertSame('A', $list(0)->firstWhere('file.id', $c)['letter']);
        $this->assertSame('B', $list(1)->firstWhere('file.id', $c)['letter']);
    }

    public function test_new_files_can_be_filed_straight_in_as_annexes(): void
    {
        $case = $this->newCase();
        $round = $case['rounds'][0]['id'];
        $reply = $this->filed('Reply', ['label' => 'reply', 'case_id' => $case['id'], 'round_id' => $round]);
        $annex = fn (string $title, array $extra = []) => ['document_type_id' => $this->types['Bill'], 'subject' => $title, 'case' => $extra + ['label' => 'other', 'case_id' => $case['id'], 'round_id' => $round, 'annex_of' => $reply]];
        $key = (string) Str::uuid();
        foreach (['Sales ledger', 'Bank'] as $title) {
            $this->reserve($annex($title) + ['request_key' => $title === 'Bank' ? $key : (string) Str::uuid()])->assertCreated();
        }
        $this->reserve($annex('Bank') + ['request_key' => $key])->assertOk(); // A retry adds nothing.
        $shown = $this->show($case['id'])['round_details'][0];
        $this->assertSame(['A' => 'Sales ledger', 'B' => 'Bank'], array_column($shown['annexes'], 'title', 'letter'));
        $this->assertStringContainsString('PRA-Nov26-R1-Sales-ledger', $shown['annexes'][0]['file']['relative_path']);
        $this->assertCount(2, $shown['files']); // The notice and reply. Annexes show only under their reply.

        $files = Document::count();
        $this->reserve($annex('X', ['annex_of' => 9999]))->assertUnprocessable();
        $this->reserve($annex('X', ['round_id' => null]))->assertUnprocessable();
        foreach (Document::all() as $file) {
            $file->current_version || $this->confirm($file->versions()->first()->id);
        }
        $this->submit($round, $reply, ['without_proof' => true])->assertNoContent();
        $this->reserve($annex('Too late'))->assertUnprocessable();
        $this->assertSame($files, Document::count());
    }

    public function test_letters_go_past_z(): void
    {
        $this->assertSame(['A', 'Z', 'AA', 'AZ', 'BA'], array_map(Annex::letter(...), [1, 26, 27, 52, 53]));
    }

    public function test_cannot_submit_while_a_file_is_open(): void
    {
        $case = $this->newCase();
        $round = $case['rounds'][0]['id'];
        $reply = $this->filed('Reply', ['label' => 'reply', 'case_id' => $case['id'], 'round_id' => $round]);
        $path = $this->show($case['id'])['round_details'][0]['files'][1]['file']['relative_path'];
        $this->as()->putJson('/api/v1/sessions', ['paths' => [$path]]);
        $this->submit($round, $reply, ['without_proof' => true])->assertUnprocessable();
        $this->as()->putJson('/api/v1/sessions', ['paths' => []]);
        $this->submit($round, $reply, ['without_proof' => true])->assertNoContent();
    }

    public function test_changing_a_final_file_alerts_both_users_once_each(): void
    {
        $this->makeUser('s@test.local');
        $staff = $this->login('s@test.local', self::PC2)->json('access_token');
        $file = $this->filed('Bill');
        $this->as()->putJson("/api/v1/files/{$file}/final", ['final' => true])->assertOk()->assertJsonPath('final_version', 1);
        $this->change($file, 'edited', ['edited_here' => false]);
        foreach ([$this->token, $staff] as $token) {
            $alerts = $this->as($token)->getJson('/api/v1/notices')->assertJsonCount(1, 'alerts')->json('alerts');
            $this->assertStringContainsString('outside File Vault', $alerts[0]['message']);
            $this->as($token)->postJson('/api/v1/notices/seen', ['reminders' => [], 'alerts' => [$alerts[0]['id']]])->assertNoContent();
            $this->as($token)->getJson('/api/v1/notices')->assertJsonCount(0, 'alerts');
        }
        $this->as()->putJson("/api/v1/files/{$file}/final", ['final' => false])->assertOk();
        $this->change($file, 'edited again');
        $this->as()->getJson('/api/v1/notices')->assertJsonCount(0, 'alerts');
    }

    public function test_reminders_come_7_3_and_1_days_before_on_the_day_then_daily(): void
    {
        $case = $this->newCase('2026-12-20');
        $this->makeUser('s@test.local');
        $shown = [];
        $check = function (string $date) use (&$shown) {
            $this->travelTo("{$date} 10:00");
            $this->token = $this->login('admin@test.local')->json('access_token');
            foreach ($this->as()->getJson('/api/v1/notices')->json('reminders') as $r) {
                $shown[] = $date;
                $this->as()->postJson('/api/v1/notices/seen', ['reminders' => [['due_date_id' => $r['due_date']['id'], 'scheduled_for' => $r['scheduled_for']]], 'alerts' => []])->assertNoContent();
            }
        };
        foreach (range(10, 23) as $day) {
            $check("2026-12-{$day}");
            $check("2026-12-{$day}");
        }
        $this->assertSame(['2026-12-13', '2026-12-17', '2026-12-19', '2026-12-20', '2026-12-21', '2026-12-22', '2026-12-23'], $shown);
        $staff = $this->login('s@test.local', self::PC2)->json('access_token');
        $this->as($staff)->getJson('/api/v1/notices')->assertJsonCount(0, 'reminders');

        // Extended: the original stays, and reminders follow the new date.
        $due = $this->show($case['id'])['due_dates'][0]['id'];
        $letter = $this->filed('Bill');
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['due_on' => '2027-01-10'])->assertJsonValidationErrors('change_reason');
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['due_on' => '2027-01-10', 'change_reason' => 'Extension granted', 'extension_file_id' => $letter])
            ->assertOk()->assertJsonPath('original_due_on', '2026-12-20');
        $this->assertContains('extension', array_column($this->show($case['id'])['round_details'][0]['files'], 'label'));
        $this->assertTrue(AuditLog::where('action', 'due-date.updated')->exists());
        $shown = [];
        $check('2026-12-24');
        $check('2027-01-05'); // The PC was off on the 3rd, so that one shows now.
        $check('2027-01-06');
        $this->assertSame(['2027-01-05'], $shown);
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['done' => true])->assertOk();
        $check('2027-01-12');
        $this->assertSame(['2027-01-05'], $shown);
    }

    public function test_a_file_can_move_between_rounds_and_sit_in_several_cases(): void
    {
        $case = $this->newCase();
        $other = $this->as()->postJson('/api/v1/cases', ['title' => 'Bank', 'short_code' => 'Bank'])->assertCreated()->assertJsonPath('status', 'Open')->json('id');
        $working = $this->filed('Working', ['label' => 'working', 'case_id' => $case['id'], 'round_id' => $case['rounds'][0]['id']]);
        $this->as()->postJson("/api/v1/cases/{$other}/files", ['file_ids' => [$working], 'label' => 'other'])->assertNoContent();
        $this->as()->postJson("/api/v1/cases/{$other}/files", ['file_ids' => [$working], 'label' => 'other'])->assertUnprocessable();

        $notice = $this->filed('Notice');
        $two = $this->as()->postJson("/api/v1/cases/{$case['id']}/rounds", ['notice_file_id' => $notice, 'received_on' => '2026-12-05', 'due_on' => '2026-12-30'])->assertCreated()->json('id');
        $link = collect($this->show($case['id'])['round_details'][1]['files'])->firstWhere('label', 'working')['link_id'];
        $this->as()->patchJson("/api/v1/case-files/{$link}", ['round_id' => $two, 'label' => 'working'])->assertNoContent();
        $this->assertContains($link, array_column($this->show($case['id'])['round_details'][0]['files'], 'link_id'));
        $this->as()->deleteJson("/api/v1/case-files/{$link}")->assertNoContent();
        $this->as()->getJson("/api/v1/files/{$working}/versions")->assertJsonCount(1);
    }

    public function test_a_case_can_be_closed_and_a_new_notice_reopens_it(): void
    {
        $case = $this->newCase();
        $this->as()->patchJson("/api/v1/cases/{$case['id']}", ['closed' => true])->assertJsonPath('status', 'Closed');
        $this->as()->getJson('/api/v1/cases?open=1')->assertJsonCount(0);
        $this->filed('Notice', ['label' => 'notice', 'case_id' => $case['id'], 'new_round' => ['received_on' => '2027-01-05', 'due_on' => '2027-01-14']]);
        $this->assertSame('Reply due', $this->show($case['id'])['status']);
        $this->as()->patchJson("/api/v1/cases/{$case['id']}", ['title' => 'New title', 'short_code' => 'Changed'])->assertJsonPath('title', 'New title')->assertJsonPath('short_code', 'PRA-Nov26');
    }
}
