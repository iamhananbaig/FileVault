<?php

namespace Tests\Feature;

use App\Models\AuditLog;
use Tests\TestCase;

class CalendarAndHistoryTest extends TestCase
{
    use WorksOnCases;

    public function test_the_calendar_shows_a_period_for_everyone_or_one_person(): void
    {
        $case = $this->newCase('2026-12-20')['id'];
        $this->as()->postJson("/api/v1/cases/{$case}/hearings", ['starts_at' => '2026-12-31 10:30'])->assertCreated();
        $other = $this->makeUser('two@test.local');
        $this->as()->postJson('/api/v1/due-dates', ['case_id' => $case, 'title' => 'Pay fee', 'due_on' => '2027-01-01', 'assigned_to' => $other->id])->assertCreated();
        $month = fn (string $more = '', string $from = '2026-12-01', string $to = '2026-12-31') => $this->as()->getJson("/api/v1/due-dates/calendar?from={$from}&to={$to}{$more}");

        $rows = $month()->assertOk()->json();
        $this->assertSame([['2026-12-20', null], ['2026-12-31', '2026-12-31T10:30:00']], array_map(fn ($r) => [$r['due_on'], $r['starts_at']], $rows));
        $this->assertSame(['Pay fee'], array_column($month(from: '2027-01-01', to: '2027-01-31')->json(), 'title'));
        $this->assertCount(1, $month("&assigned_to={$other->id}", to: '2027-01-31')->json());
        $month(to: '2028-01-01')->assertUnprocessable();
        $this->as()->getJson('/api/v1/due-dates/calendar')->assertUnprocessable();

        // Of a closed case, only what was done stays.
        $this->as()->patchJson("/api/v1/due-dates/{$rows[0]['id']}", ['done' => true])->assertOk();
        $this->as()->patchJson("/api/v1/cases/{$case}", ['closed' => true])->assertOk();
        $this->assertSame([true], array_column($month(to: '2027-01-31')->json(), 'is_done'));
    }

    public function test_the_history_says_who_changed_what_and_can_be_searched(): void
    {
        $case = $this->newCase('2026-12-20')['id'];
        $due = $this->show($case)['due_dates'][0]['id'];
        $other = $this->makeUser('two@test.local');
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['due_on' => '2026-12-28', 'change_reason' => 'Granted', 'assigned_to' => $other->id])->assertOk();
        $this->as()->patchJson('/api/v1/settings', ['backup_time' => '01:00'])->assertOk();
        $this->as()->patchJson("/api/v1/users/{$other->id}", ['password' => 'another-secret-1'])->assertOk();
        $find = fn (string $query) => $this->as()->getJson("/api/v1/audit?{$query}")->assertOk()->json('rows');

        $row = $find('search=changed+due')[0];
        $this->assertSame(['Test', 'PC'], [$row['user_name'], $row['device_name']]);
        $changes = array_column($row['changes'], null, 'field');
        $this->assertSame(['2026-12-20', '2026-12-28'], [$changes['Due on']['from'], $changes['Due on']['to']]);
        $this->assertSame([null, 'Granted'], [$changes['Change reason']['from'], $changes['Change reason']['to']]);
        $this->assertSame('Test', $changes['Assigned to']['to']); // A name, not a number.
        $this->as()->patchJson("/api/v1/due-dates/{$due}", ['done' => true])->assertOk();
        $done = array_column($find('search=changed+due')[0]['changes'], null, 'field')['Done at'];
        $this->assertSame([null, now()->format('Y-m-d H:i')], [$done['from'], $done['to']]); // Local time, not UTC.
        $this->assertSame([['field' => 'Backup time', 'from' => '22:00', 'to' => '01:00']], $find('area=settings')[0]['changes']);
        $this->assertStringNotContainsString('another-secret', json_encode($find('area=people')));
        foreach ($find('area=cases') as $row) {
            $this->assertMatchesRegularExpression('/^(case|round|annexes|hearing|order|due-date)\./', $row['action']);
        }
        $this->assertSame([], $find('from=2027-01-01'));
        $this->assertSame([], $find("user_id={$other->id}"));
        $this->assertNotSame([], $find('from=2026-12-01&to=2026-12-01'));
    }

    public function test_the_history_comes_in_pages_that_do_not_shift(): void
    {
        foreach (range(1, 60) as $n) {
            AuditLog::create(['action' => 'file.test', 'description' => "Row {$n}"]);
        }
        $first = $this->as()->getJson('/api/v1/audit?area=files')->assertOk();
        $this->assertCount(50, $first->json('rows'));
        $this->assertTrue($first->json('has_more'));
        AuditLog::create(['action' => 'file.test', 'description' => 'New meanwhile']);
        $second = $this->as()->getJson('/api/v1/audit?area=files&before='.$first->json('rows.49.id'))->assertOk();
        $this->assertSame([10, false, 'Row 10'], [count($second->json('rows')), $second->json('has_more'), $second->json('rows.0.description')]);
    }
}
