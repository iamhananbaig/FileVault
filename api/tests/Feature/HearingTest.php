<?php

namespace Tests\Feature;

use App\Models\CaseRecord;
use App\Models\Document;
use App\Models\Role;
use Tests\TestCase;

class HearingTest extends TestCase
{
    use WorksOnCases;

    private function hearing(int $case, string $at = '2026-12-10 10:30', array $extra = []): int
    {
        return $this->as()->postJson("/api/v1/cases/{$case}/hearings", $extra + ['starts_at' => $at, 'place' => 'PRA office', 'officer' => 'Mr Khan', 'attendees' => 'Sana'])->assertCreated()->json('id');
    }

    private function order(int $case, array $data = []): int
    {
        return $this->as()->postJson("/api/v1/cases/{$case}/orders", $data + ['order_no' => 'O-15', 'order_date' => '2026-12-01', 'received_on' => '2026-12-03', 'result' => 'against us', 'amount' => 125000.5])->assertCreated()->json('id');
    }

    private function appeal(int $order, array $data = []): int
    {
        return $this->as()->postJson("/api/v1/orders/{$order}/appeal", $data + ['title' => 'Appeal, sales tax', 'short_code' => 'PRA-Nov26-A', 'forum' => 'Commissioner Appeals', 'reference_no' => 'STA/9', 'due_on' => '2027-01-02'])->assertCreated()->json('id');
    }

    /** What the signed-in user is reminded of on a day. */
    private function reminders(string $day): array
    {
        $this->travelTo("{$day} 09:00");
        $this->token = $this->login('admin@test.local')->json('access_token');

        return array_column(array_column($this->as()->getJson('/api/v1/notices')->assertOk()->json('reminders'), 'due_date'), 'title');
    }

    public function test_adjourning_twice_keeps_all_three_dates_and_reminds_only_of_the_latest(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $first = $this->hearing($case);
        $this->assertSame('Hearing fixed', $this->show($case)['status']);
        $adjourn = fn (int $id, ?string $next) => $this->as()->postJson("/api/v1/hearings/{$id}/result", ['result' => 'adjourned', 'notes' => 'Officer on leave', 'next_starts_at' => $next]);
        $adjourn($first, null)->assertJsonValidationErrors('next_starts_at');
        $adjourn($first, '2026-12-09 10:00')->assertUnprocessable();
        $adjourn($first, '2026-12-20 11:00')->assertNoContent();
        $adjourn($first, '2026-12-22 11:00')->assertUnprocessable(); // Already recorded.
        $adjourn($this->show($case)['hearings'][0]['id'], '2027-01-15 12:00')->assertNoContent();

        $hearings = $this->show($case)['hearings'];
        $this->assertSame(['2027-01-15T12:00:00', '2026-12-20T11:00:00', '2026-12-10T10:30:00'], array_column($hearings, 'starts_at'));
        $this->assertSame([null, 'adjourned', 'adjourned'], array_column($hearings, 'result'));
        $this->assertSame('2026-12-20T11:00:00', $hearings[2]['next_starts_at']);
        $this->assertSame(['PRA office', 'Mr Khan', 'Sana'], [$hearings[0]['place'], $hearings[0]['officer'], $hearings[0]['attendees']]);
        $this->assertSame([], $this->reminders('2026-12-10'));
        $this->assertSame([], $this->reminders('2026-12-20'));
        $this->assertSame(['Hearing 3'], $this->reminders('2027-01-08'));
    }

    public function test_the_result_is_asked_for_from_the_next_day_and_cannot_be_ticked_away(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $id = $this->hearing($case);
        $this->assertSame(['Hearing 1'], $this->reminders('2026-12-10'));
        $this->assertSame(['Record the result of Hearing 1'], $this->reminders('2026-12-11'));
        $due = collect($this->show($case)['due_dates'])->firstWhere('kind', 'hearing')['id'];
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['done' => true])->assertUnprocessable();
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['due_on' => '2027-01-01', 'change_reason' => 'x'])->assertUnprocessable();
        $this->as()->postJson("/api/v1/hearings/{$id}/result", ['result' => 'awaited'])->assertNoContent();
        $this->assertSame([], $this->reminders('2026-12-12'));
        $this->assertSame('Waiting for authority', $this->show($case)['status']);

        $next = $this->hearing($case, '2026-12-13 10:00');
        $this->as()->postJson("/api/v1/hearings/{$next}/result", ['result' => 'documents'])->assertJsonValidationErrors('documents_due_on');
        $this->as()->postJson("/api/v1/hearings/{$next}/result", ['result' => 'documents', 'documents_due_on' => '2026-12-14'])->assertNoContent();
        $this->assertSame(['Documents asked for at Hearing 2'], $this->reminders('2026-12-14'));
        $this->assertSame('Reply due', $this->show($case)['status']);
    }

    public function test_hearing_papers_have_annexes_and_are_locked_with_their_versions(): void
    {
        $case = $this->newCase()['id'];
        $id = $this->hearing($case);
        $this->as()->postJson("/api/v1/hearings/{$id}/submit", ['submitted_on' => '2026-12-10'])->assertUnprocessable();
        $paper = $this->filed('Reply', ['label' => 'hearing paper', 'case_id' => $case, 'hearing_id' => $id], 'Arguments');
        $annex = $this->filed('Bill', ['label' => 'other', 'case_id' => $case, 'hearing_id' => $id, 'annex_of' => $paper], 'Ledger', 'a');
        $letter = $this->filed('Bill', subject: 'Authority letter');
        $this->as()->postJson("/api/v1/cases/{$case}/files", ['file_ids' => [$letter], 'hearing_id' => $id, 'label' => 'hearing paper'])->assertNoContent();
        $extra = $this->filed('Bill', subject: 'Bank');
        $this->as()->postJson("/api/v1/hearings/{$id}/annexes", ['parent_file_id' => $paper, 'file_ids' => [$extra]])->assertNoContent();

        $shown = $this->show($case)['hearings'][0];
        $this->assertStringContainsString('PRA-Nov26-H1-Arguments', $shown['files'][0]['file']['relative_path']);
        $this->assertSame(['A' => 'Ledger', 'B' => 'Bank'], array_column($shown['annexes'], 'title', 'letter'));
        $ids = array_column($shown['annexes'], 'id');
        $this->as()->putJson("/api/v1/hearings/{$id}/annexes", ['parent_file_id' => $paper, 'order' => array_reverse($ids)])->assertNoContent();
        $this->as()->postJson("/api/v1/hearings/{$id}/submit", ['submitted_on' => '2026-12-10'])->assertNoContent();

        $this->change($annex, 'edited later');
        $shown = $this->show($case)['hearings'][0];
        $sent = collect($shown['annexes'])->firstWhere('letter', 'B');
        $this->assertSame([1, 2], [$sent['submitted_version']['version_no'], $sent['file']['current_version']]);
        $this->assertSame([1, 1], array_column(array_column($shown['files'], 'submitted_version'), 'version_no'));
        $this->as()->deleteJson("/api/v1/annexes/{$ids[0]}")->assertUnprocessable();
        $this->as()->deleteJson("/api/v1/case-files/{$shown['files'][1]['link_id']}")->assertUnprocessable();
        $this->as()->patchJson("/api/v1/case-files/{$shown['files'][1]['link_id']}", ['round_id' => null, 'label' => 'other'])->assertUnprocessable();
        $this->reserve(['subject' => 'Late', 'case' => ['label' => 'hearing paper', 'case_id' => $case, 'hearing_id' => $id]])->assertUnprocessable();
    }

    public function test_an_order_warns_daily_until_the_next_step_and_its_date_are_entered(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $file = $this->filed('Bill', subject: 'Order');
        $id = $this->order($case, ['file_id' => $file]);
        $shown = $this->show($case);
        $this->assertSame('Order received', $shown['status']);
        $this->assertSame(['O-15', 125000.5, true, $file], [$shown['orders'][0]['order_no'], $shown['orders'][0]['amount'], $shown['orders'][0]['needs_next_step'], $shown['orders'][0]['file_id']]);
        $this->assertContains('order', array_column($shown['files'], 'label'));
        foreach (['2026-12-04', '2026-12-05', '2026-12-20'] as $day) {
            $this->assertSame(['Decide the next step for order O-15'], $this->reminders($day));
        }
        $due = collect($this->show($case)['due_dates'])->firstWhere('kind', 'next step')['id'];
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['done' => true])->assertUnprocessable();

        $step = fn (array $data) => $this->as()->postJson("/api/v1/orders/{$id}/next-step", $data);
        $step(['next_step' => 'pay'])->assertJsonValidationErrors('due_on');
        $this->assertNotSame([], $this->reminders('2026-12-21'));
        $step(['next_step' => 'pay', 'due_on' => '2026-12-28'])->assertNoContent();
        $this->assertFalse($this->show($case)['orders'][0]['needs_next_step']);
        $this->assertSame(['Pay order O-15'], $this->reminders('2026-12-22'));
        $step(['next_step' => 'close'])->assertNoContent();
        $this->assertSame('Closed', $this->show($case)['status']);
        $this->assertSame([], $this->reminders('2027-06-01')); // Even the reply to the notice, because the case is closed.
        $this->as()->patchJson("/api/v1/cases/{$case}", ['closed' => false])->assertJsonPath('status', 'Order received');
    }

    public function test_an_appeal_sent_back_opens_a_new_round_in_the_original_and_the_chain_shows_both(): void
    {
        $case = $this->newCase()['id'];
        $orderFile = $this->filed('Bill', subject: 'Order');
        $working = $this->filed('Working', subject: 'Ledger');
        $order = $this->order($case, ['file_id' => $orderFile]);
        $appeal = $this->appeal($order, ['file_ids' => [$working]]);
        $this->as()->postJson("/api/v1/orders/{$order}/appeal", ['title' => 'x', 'short_code' => 'y', 'forum' => 'z', 'due_on' => '2027-01-02'])->assertUnprocessable();
        $this->assertSame('Under appeal', $this->show($case)['status']);
        $this->assertFalse($this->show($case)['orders'][0]['needs_next_step']);
        $this->assertSame($appeal, $this->show($case)['orders'][0]['appeal_case_id']);

        $shown = $this->show($appeal);
        $this->assertSame(['Appeal due', 'Commissioner Appeals', '2027-01-02', 'PRA'], [$shown['status'], $shown['forum'], $shown['next_due_on'], $shown['authority']]);
        $this->assertEqualsCanonicalizing(['order' => $orderFile, 'other' => $working], array_combine(array_column($shown['files'], 'label'), array_column(array_column($shown['files'], 'file'), 'id')));
        $this->assertSame(1, Document::where('id', $working)->count()); // Linked, not copied.

        // The appeal has its own annexes, submission, hearing and order.
        $round = $shown['round_details'][0]['id'];
        $paper = $this->filed('Reply', ['label' => 'appeal', 'case_id' => $appeal, 'round_id' => $round]);
        $this->as()->postJson("/api/v1/rounds/{$round}/annexes", ['parent_file_id' => $paper, 'file_ids' => [$working]])->assertNoContent();
        $this->submit($round, $paper, ['without_proof' => true])->assertNoContent();
        $this->assertSame(['Appeal', 'Annex-A'], array_column($this->as()->getJson("/api/v1/rounds/{$round}/submission")->json(), 'name'));
        $this->hearing($appeal, '2027-01-20 10:00');
        $this->assertSame(['Under appeal', 'Hearing fixed'], array_column($this->show($case)['chain'], 'status'));

        $decision = $this->filed('Bill', subject: 'Appeal order');
        $data = ['order_no' => 'A-2', 'order_date' => '2027-02-01', 'received_on' => '2027-02-03', 'result' => 'sent back', 'file_id' => $decision];
        $this->as()->patchJson("/api/v1/cases/{$case}", ['closed' => true])->assertOk();
        $this->as()->postJson("/api/v1/cases/{$appeal}/orders", $data)->assertJsonValidationErrors('round_due_on');
        $this->assertCount(0, $this->show($appeal)['orders']);
        $this->as()->postJson("/api/v1/cases/{$appeal}/orders", $data + ['round_due_on' => '2027-02-20'])->assertCreated();

        $original = $this->show($case);
        $this->assertSame(['Reply due', 2, 'sent back'], [$original['status'], $original['round_details'][0]['round_no'], $original['round_details'][0]['kind']]);
        $this->assertContains($decision, array_column(array_column($original['round_details'][0]['files'], 'file'), 'id'));
        $this->assertFalse($this->show($appeal)['orders'][0]['needs_next_step']);
        foreach ([$case, $appeal] as $id) {
            $this->assertSame([[$case, 0], [$appeal, 1]], array_map(fn ($c) => [$c['id'], $c['depth']], $this->show($id)['chain']));
        }
    }

    public function test_a_stay_reminds_before_it_ends(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $this->as()->postJson('/api/v1/due-dates', ['case_id' => $case, 'kind' => 'stay', 'title' => 'Stay of recovery ends', 'due_on' => '2026-12-30', 'assigned_to' => $this->admin->id])->assertCreated()->assertJsonPath('kind', 'stay');
        $this->as()->postJson('/api/v1/due-dates', ['case_id' => $case, 'kind' => 'hearing', 'title' => 'x', 'due_on' => '2026-12-30', 'assigned_to' => $this->admin->id])->assertUnprocessable();
        $this->assertSame([], $this->reminders('2026-12-22'));
        $this->assertSame(['Stay of recovery ends'], $this->reminders('2026-12-23'));
    }

    public function test_an_order_file_filed_afterwards_belongs_to_the_order(): void
    {
        $case = $this->newCase()['id'];
        $order = $this->order($case);
        $file = $this->filed('Bill', ['label' => 'order', 'case_id' => $case, 'order_id' => $order]);
        $this->assertSame($file, $this->show($case)['orders'][0]['file_id']);
        $other = CaseRecord::create(['title' => 'B', 'short_code' => 'B', 'owner_id' => $this->admin->id, 'created_by' => $this->admin->id]);
        $this->reserve(['subject' => 'x', 'case' => ['label' => 'order', 'case_id' => $other->id, 'order_id' => $order]])->assertNotFound();
        $this->as()->getJson('/api/v1/cases?search=O-15')->assertJsonCount(1);
    }

    public function test_roles_cover_hearings_and_orders(): void
    {
        $case = $this->newCase()['id'];
        $id = $this->hearing($case);
        Role::create(['name' => 'Reader', 'permissions' => []]);
        $this->makeUser('r@test.local', 'Reader');
        $token = $this->login('r@test.local', self::PC2)->json('access_token');
        foreach (["cases/{$case}/hearings", "hearings/{$id}/result", "hearings/{$id}/submit", "cases/{$case}/orders"] as $path) {
            $this->as($token)->postJson("/api/v1/{$path}")->assertForbidden();
        }
        $this->as($token)->getJson("/api/v1/cases/{$case}")->assertOk()->assertJsonCount(1, 'hearings');
    }
}
