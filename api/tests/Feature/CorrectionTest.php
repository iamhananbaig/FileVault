<?php

namespace Tests\Feature;

use App\Models\Role;
use App\Models\User;
use Illuminate\Support\Str;
use Tests\TestCase;

/** Mistakes that can be put right, and dates that must never remind nobody. */
class CorrectionTest extends TestCase
{
    use WorksOnCases;

    private const ORDER = ['order_no' => 'O-1', 'order_date' => '2026-12-01', 'received_on' => '2026-12-02', 'result' => 'against us'];

    private function reminders(string $day): array
    {
        $this->travelTo("{$day} 09:00");
        $this->token = $this->login('admin@test.local')->json('access_token');

        return array_column(array_column($this->as()->getJson('/api/v1/notices')->assertOk()->json('reminders'), 'due_date'), 'title');
    }

    private function hearing(int $case, string $at): int
    {
        return $this->as()->postJson("/api/v1/cases/{$case}/hearings", ['starts_at' => $at])->assertCreated()->json('id');
    }

    private function order(int $case, array $data = []): int
    {
        return $this->as()->postJson("/api/v1/cases/{$case}/orders", $data + self::ORDER)->assertCreated()->json('id');
    }

    private function appealCase(int $order, string $code = 'A-1'): int
    {
        return $this->as()->postJson("/api/v1/orders/{$order}/appeal", ['title' => 'Appeal', 'short_code' => $code, 'forum' => 'CIR', 'due_on' => '2027-01-02'])->assertCreated()->json('id');
    }

    private function close(int $case, bool $closed = true): void
    {
        $this->as()->patchJson("/api/v1/cases/{$case}", ['closed' => $closed])->assertOk();
    }

    public function test_news_in_a_closed_case_reopens_it_so_its_dates_remind(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $first = $this->hearing($case, '2026-12-10 10:00');
        $this->close($case);
        $this->as()->postJson('/api/v1/due-dates', ['case_id' => $case, 'title' => 'x', 'due_on' => '2026-12-10', 'assigned_to' => $this->admin->id])->assertUnprocessable();
        $this->as()->postJson("/api/v1/hearings/{$first}/result", ['result' => 'adjourned', 'next_starts_at' => '2026-12-20 10:00'])->assertNoContent();
        $this->assertSame('Hearing fixed', $this->show($case)['status']);
        $this->assertSame(['Hearing 2'], $this->reminders('2026-12-20'));

        $this->close($case);
        $order = $this->order($case);
        $this->assertSame('Order received', $this->show($case)['status']);
        $this->as()->postJson("/api/v1/orders/{$order}/next-step", ['next_step' => 'close'])->assertNoContent();
        $this->assertSame('Closed', $this->show($case)['status']);
        $this->as()->postJson("/api/v1/orders/{$order}/next-step", ['next_step' => 'pay', 'due_on' => '2026-12-28'])->assertNoContent();
        $this->assertContains('Pay order O-1', $this->reminders('2026-12-28'));
    }

    public function test_switching_someone_off_hands_over_their_cases_and_dates(): void
    {
        Role::create(['name' => 'Cases', 'permissions' => ['cases.manage', 'files.create']]);
        $gone = $this->makeUser('gone@test.local', 'Cases');
        $case = $this->newCase('2026-12-20')['id'];
        $this->as()->patchJson("/api/v1/cases/{$case}", ['owner_id' => $gone->id])->assertOk()->assertJsonPath('owner_id', $gone->id);
        $this->assertSame($gone->id, $this->show($case)['due_dates'][0]['assigned_to']); // The dates went along.

        $off = fn (array $more = []) => $this->as()->patchJson("/api/v1/users/{$gone->id}", ['is_active' => false] + $more);
        $off()->assertJsonValidationErrors('hand_over_to');
        $this->assertTrue($gone->refresh()->is_active);
        $off(['hand_over_to' => $gone->id])->assertJsonValidationErrors('hand_over_to');
        $off(['hand_over_to' => $this->admin->id])->assertOk();
        $this->assertSame([$this->admin->id, $this->admin->id], [$this->show($case)['owner_id'], $this->show($case)['due_dates'][0]['assigned_to']]);
        $this->assertSame(['Reply to notice, round 1'], $this->reminders('2026-12-20'));
        $this->as()->patchJson("/api/v1/cases/{$case}", ['owner_id' => $gone->id])->assertJsonValidationErrors('owner_id');

        // Someone switched off before this rule existed: the admins are reminded.
        User::whereKey($gone->id)->update(['is_active' => true]);
        $this->as()->patchJson("/api/v1/due-dates/{$this->show($case)['due_dates'][0]['id']}", ['assigned_to' => $gone->id])->assertOk();
        User::whereKey($gone->id)->update(['is_active' => false]);
        $this->assertSame(['Reply to notice, round 1'], $this->reminders('2026-12-21'));
    }

    public function test_a_wrong_hearing_can_be_corrected_or_removed(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $first = $this->hearing($case, '2026-12-10 10:00');
        $this->as()->postJson("/api/v1/cases/{$case}/hearings", ['starts_at' => '2026-12-10 10:00'])->assertUnprocessable(); // Saved twice.
        $this->as()->patchJson("/api/v1/hearings/{$first}", ['starts_at' => '2026-12-11 11:00', 'place' => 'PRA'])->assertNoContent();
        $this->assertSame(['PRA', '2026-12-11T11:00:00'], array_values(array_intersect_key($this->show($case)['hearings'][0], ['starts_at' => 1, 'place' => 1])));
        $this->assertSame(['Hearing 1'], $this->reminders('2026-12-11'));

        $this->as()->postJson("/api/v1/hearings/{$first}/result", ['result' => 'adjourned', 'next_starts_at' => '2026-12-20 10:00'])->assertNoContent();
        $second = $this->show($case)['hearings'][0]['id'];
        $this->as()->patchJson("/api/v1/hearings/{$first}", ['starts_at' => '2026-12-12 10:00'])->assertUnprocessable();
        $this->as()->patchJson("/api/v1/hearings/{$second}", ['starts_at' => '2026-12-05 10:00'])->assertUnprocessable();
        $this->as()->deleteJson("/api/v1/hearings/{$first}")->assertUnprocessable();
        $this->as()->deleteJson("/api/v1/hearings/{$second}")->assertNoContent();
        $shown = $this->show($case)['hearings'];
        $this->assertSame([1, null, null], [count($shown), $shown[0]['result'], $shown[0]['next_starts_at']]);
        $this->assertSame(['Record the result of Hearing 1'], $this->reminders('2026-12-13'));

        $this->filed('Bill', ['label' => 'hearing paper', 'case_id' => $case, 'hearing_id' => $first], 'Letter');
        $this->as()->deleteJson("/api/v1/hearings/{$first}")->assertUnprocessable();
        $this->as()->deleteJson("/api/v1/case-files/{$this->show($case)['hearings'][0]['files'][0]['link_id']}")->assertNoContent();
        $this->as()->deleteJson("/api/v1/hearings/{$first}")->assertNoContent();
        $this->assertSame(['Reply due', []], [$this->show($case)['status'], $this->show($case)['hearings']]);
    }

    public function test_a_wrong_order_can_be_corrected_or_removed(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $order = $this->order($case);
        $this->as()->postJson("/api/v1/cases/{$case}/orders", ['order_no' => 'o-1'] + self::ORDER)->assertUnprocessable(); // Saved twice.
        $this->as()->patchJson("/api/v1/orders/{$order}", ['order_no' => 'O-2', 'received_on' => '2026-12-04', 'amount' => 500] + self::ORDER)->assertNoContent();
        $this->assertSame(['O-2', 500], [$this->show($case)['orders'][0]['order_no'], (int) $this->show($case)['orders'][0]['amount']]);
        $this->assertSame(['Decide the next step for order O-2'], $this->reminders('2026-12-04'));
        $this->as()->deleteJson("/api/v1/orders/{$order}")->assertNoContent();
        $this->assertSame(['Reply due', []], [$this->show($case)['status'], $this->show($case)['orders']]);
        $this->assertSame([], $this->reminders('2026-12-06'));
    }

    public function test_removing_an_appeal_order_that_sent_back_also_removes_its_empty_round(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $first = $this->order($case);
        $appeal = $this->appealCase($first);
        $this->as()->deleteJson("/api/v1/orders/{$first}")->assertUnprocessable();
        $back = $this->order($appeal, ['order_no' => 'A-2', 'result' => 'sent back', 'round_due_on' => '2027-02-01', 'file_id' => $this->filed('Bill', subject: 'Decision')]);
        $this->assertSame('Reply due', $this->show($case)['status']);
        $this->as()->patchJson("/api/v1/orders/{$back}", ['order_no' => 'A-2'] + self::ORDER)->assertUnprocessable();
        $this->as()->deleteJson("/api/v1/orders/{$back}")->assertNoContent();
        $this->assertCount(1, $this->show($case)['round_details']);
        $this->assertSame(['Under appeal', 'Appeal due'], array_column($this->show($case)['chain'], 'status'));

        $again = $this->order($appeal, ['order_no' => 'A-3', 'result' => 'sent back', 'round_due_on' => '2027-02-01']);
        $this->filed('Reply', ['label' => 'reply', 'case_id' => $case, 'round_id' => $this->show($case)['round_details'][0]['id']]);
        $this->as()->deleteJson("/api/v1/orders/{$again}")->assertUnprocessable();
    }

    public function test_the_original_is_under_appeal_only_until_the_appeal_is_decided(): void
    {
        $case = $this->newCase('2027-06-01')['id'];
        $appeal = $this->appealCase($this->order($case));
        $statuses = fn () => array_column($this->show($case)['chain'], 'status');
        $this->assertSame(['Under appeal', 'Appeal due'], $statuses());
        $second = $this->order($appeal, ['order_no' => 'A-2']);
        $this->assertSame(['Order received', 'Order received'], $statuses());
        $tribunal = $this->appealCase($second, 'A-2');
        $this->assertSame(['Under appeal', 'Under appeal', 'Appeal due'], $statuses());
        $this->close($tribunal); // Withdrawn.
        $this->assertSame(['Order received', 'Order received', 'Closed'], $statuses());
        $this->close($tribunal, false);
        $this->assertSame(['Under appeal', 'Under appeal', 'Appeal due'], $statuses());
        $last = $this->order($tribunal, ['order_no' => 'A-3', 'result' => 'for us']);
        $this->as()->postJson("/api/v1/orders/{$last}/next-step", ['next_step' => 'close'])->assertNoContent();
        $this->assertSame(['Order received', 'Order received', 'Closed'], $statuses());
    }

    public function test_only_proof_can_be_added_after_submission(): void
    {
        $case = $this->newCase();
        $round = $case['rounds'][0]['id'];
        $reply = $this->filed('Reply', ['label' => 'reply', 'case_id' => $case['id'], 'round_id' => $round]);
        $this->submit($round, $reply, ['without_proof' => true])->assertNoContent();
        $into = ['case_id' => $case['id'], 'round_id' => $round];
        $new = $this->filed('Proof', ['label' => 'proof'] + $into);
        $old = $this->filed('Bill', subject: 'Courier receipt');
        $this->as()->postJson("/api/v1/cases/{$case['id']}/files", ['file_ids' => [$old], 'round_id' => $round, 'label' => 'proof'])->assertNoContent();
        $this->assertEqualsCanonicalizing([1 => $reply, 2 => $new, 3 => $old, 0 => $this->show($case['id'])['round_details'][0]['files'][0]['file']['id']], array_column(array_column($this->show($case['id'])['round_details'][0]['files'], 'file'), 'id'));

        $other = $this->filed('Bill', subject: 'Other');
        $this->as()->postJson("/api/v1/cases/{$case['id']}/files", ['file_ids' => [$other], 'round_id' => $round, 'label' => 'working'])->assertUnprocessable();
        $this->reserve(['subject' => 'x', 'case' => ['label' => 'proof', 'annex_of' => $reply] + $into])->assertUnprocessable();
    }

    public function test_a_file_queued_by_one_person_is_finished_under_the_next_sign_in(): void
    {
        $key = (string) Str::uuid();
        $first = $this->reserve(['request_key' => $key])->assertCreated();
        Role::create(['name' => 'Files', 'permissions' => ['files.create']]);
        $this->makeUser('two@test.local', 'Files');
        $token = $this->login('two@test.local')->json('access_token');
        $this->reserve(['request_key' => $key], $token)->assertOk()->assertJsonPath('file.id', $first->json('file.id'));
    }

    public function test_the_backup_pc_makes_backups_whoever_is_signed_in(): void
    {
        Role::create(['name' => 'Reader', 'permissions' => []]);
        $this->makeUser('r@test.local', 'Reader');
        $login = $this->login('r@test.local', self::PC2);
        $reader = $login->json('access_token');
        $this->as($reader)->getJson('/api/v1/settings')->assertOk();
        $this->as($reader)->patchJson('/api/v1/settings', ['backup_time' => '01:00'])->assertForbidden();
        $backup = fn () => $this->as($reader)->postJson('/api/v1/backups', ['backup_date' => now()->toDateString()]);
        $backup()->assertForbidden();
        $this->as()->patchJson('/api/v1/settings', ['backup_device_id' => $login->json('device_id')])->assertOk();
        config(['vault.backup_public_key' => null]);
        $backup()->assertUnprocessable(); // Allowed now, and stopped only by the missing key.
    }
}
