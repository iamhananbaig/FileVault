<?php

namespace App\Services;

use App\Exceptions\BusinessRuleException;
use App\Models\CaseFile;
use App\Models\CaseOrder;
use App\Models\CaseRecord;
use App\Models\Document;
use App\Models\DueDate;
use App\Models\Hearing;
use App\Support\Audit;
use Carbon\CarbonImmutable;
use Illuminate\Support\Facades\DB;

/** Hearings, orders and appeals (H1 to H10). Every date comes from the user: no legal deadline is ever worked out. */
class HearingService
{
    public function __construct(private readonly CaseService $cases) {}

    /** @param  array<string, mixed>  $data */
    public function fix(CaseRecord $case, array $data): Hearing
    {
        return DB::transaction(function () use ($case, $data) {
            $case = $this->cases->lock($case->id);
            $this->notClosed($case);
            if (isset($data['round_id']) && ! $case->rounds()->whereKey($data['round_id'])->exists()) {
                throw new BusinessRuleException('That round is not in this case.');
            }

            return $this->addHearing($case, $data);
        }, 3);
    }

    /** Corrects the details. The date moves only by an adjournment, so that earlier dates stay visible. */
    public function correct(Hearing $hearing, array $data): Hearing
    {
        return DB::transaction(function () use ($hearing, $data) {
            $case = $this->cases->lock($hearing->case_id);
            $hearing->refresh();
            Audit::update($hearing, $data, 'hearing.updated', "Changed {$case->short_code} {$hearing->name()}");

            return $hearing;
        }, 3);
    }

    /** @param  array{result: string, notes?: ?string, next_starts_at?: ?string, documents_due_on?: ?string}  $data */
    public function recordResult(Hearing $hearing, array $data): Hearing
    {
        return DB::transaction(function () use ($hearing, $data) {
            $case = $this->cases->lock($hearing->case_id);
            $hearing->refresh();
            if ($hearing->result !== null) {
                throw new BusinessRuleException('The result of this hearing is already recorded.');
            }
            $next = null;
            if ($data['result'] === 'adjourned') {
                if (CarbonImmutable::parse($data['next_starts_at'])->lte($hearing->starts_at)) {
                    throw new BusinessRuleException('The next hearing must be after this one.', ['next_starts_at' => ['The next hearing must be after this one.']]);
                }
                $next = $this->addHearing($case, ['starts_at' => $data['next_starts_at']] + $hearing->only(['round_id', 'place', 'officer', 'attendees']));
            }
            Audit::update($hearing, ['result' => $data['result'], 'notes' => $data['notes'] ?? null, 'next_hearing_id' => $next?->id],
                'hearing.result', "Recorded the result of {$case->short_code} {$hearing->name()}: {$data['result']}");
            $this->finish($case, 'hearing', 'hearing_id', $hearing->id);
            if ($data['result'] === 'documents') {
                $this->due($case, 'other', "Documents asked for at {$hearing->name()}", $data['documents_due_on'], ['hearing_id' => $hearing->id]);
                $case->update(['last_event' => CaseRecord::REPLY_DUE]);
            } elseif ($data['result'] === 'awaited') {
                $case->update(['last_event' => CaseRecord::WAITING]);
            }

            return $hearing;
        }, 3);
    }

    /** Records the exact version of every paper and annex, and locks them (H4). */
    public function submitPapers(Hearing $hearing, string $submittedOn): Hearing
    {
        return DB::transaction(function () use ($hearing, $submittedOn) {
            $case = $this->cases->lock($hearing->case_id);
            $hearing = $this->cases->open(Hearing::findOrFail($hearing->id));
            $papers = CaseFile::where('hearing_id', $hearing->id)->get();
            if ($papers->isEmpty()) {
                throw new BusinessRuleException('Add the papers first.');
            }
            $annexes = $hearing->annexes()->get();
            $versions = $this->cases->currentVersions($papers->pluck('file_id')->concat($annexes->pluck('file_id')));
            foreach ($papers->concat($annexes) as $row) {
                $row->update(['submitted_version_id' => $versions[$row->file_id]]);
            }
            $hearing->update(['submitted_on' => $submittedOn]);
            Audit::log('hearing.submitted', "Submitted the papers of {$case->short_code} {$hearing->name()}", $case);

            return $hearing;
        }, 3);
    }

    /**
     * An order against an appeal that sends the matter back starts a new round in the original case (H9).
     *
     * @param  array<string, mixed>  $data
     */
    public function recordOrder(CaseRecord $case, array $data): CaseOrder
    {
        return DB::transaction(function () use ($case, $data) {
            // Both cases, always in id order.
            CaseRecord::whereIn('id', array_filter([$case->parent_case_id, $case->id]))->orderBy('id')->lockForUpdate()->get();
            $case->refresh();
            $sentBack = $data['result'] === 'sent back' && $case->parent_case_id;
            if ($sentBack && empty($data['round_due_on'])) {
                throw new BusinessRuleException('Enter the reply due date for the new round in the original case.', ['round_due_on' => ['Enter the reply due date for the new round in the original case.']]);
            }
            $order = CaseOrder::create(['case_id' => $case->id] + array_intersect_key($data, array_flip(['order_no', 'order_date', 'received_on', 'result', 'amount', 'file_id'])));
            if ($order->file_id) {
                $this->linkOrderFile($case, $order, Document::findOrFail($order->file_id));
            }
            $case->update(['last_event' => 'Order received']);
            Audit::log('order.recorded', "Recorded order {$order->order_no} in {$case->short_code}: {$order->result}", $case);

            if ($sentBack) {
                $original = CaseRecord::findOrFail($case->parent_case_id);
                $round = $this->cases->addRound($original, ['received_on' => $data['received_on'], 'due_on' => $data['round_due_on']], 'sent back', $order);
                if ($order->file_id) {
                    CaseFile::firstOrCreate(['case_id' => $original->id, 'file_id' => $order->file_id], ['round_id' => $round->id, 'label' => 'order']);
                }
            } else {
                // Late from the first day, so it reminds daily until the next step is entered (H6).
                $this->due($case, 'next step', "Decide the next step for order {$order->order_no}", $data['received_on'], ['order_id' => $order->id]);
            }

            return $order;
        }, 3);
    }

    /** Called when the order's own file was filed after the order was recorded. */
    public function linkOrderFile(CaseRecord $case, CaseOrder $order, Document $file): void
    {
        $order->update(['file_id' => $file->id]);
        CaseFile::firstOrCreate(['case_id' => $case->id, 'file_id' => $file->id], ['label' => 'order']);
    }

    public function chooseStep(CaseOrder $order, string $step, ?string $dueOn): CaseOrder
    {
        return DB::transaction(function () use ($order, $step, $dueOn) {
            $case = $this->cases->lock($order->case_id);
            $order->refresh();
            if ($order->appeal()->exists()) {
                throw new BusinessRuleException('This order was already appealed.');
            }
            Audit::update($order, ['next_step' => $step], 'order.next-step', "Next step for order {$order->order_no}: {$step}");
            DueDate::where('order_id', $order->id)->whereNull('done_at')->update(['done_at' => now()]);
            if ($step === 'close') {
                Audit::update($case, ['closed_at' => $case->closed_at ?? now()], 'case.updated', "Closed case {$case->short_code}");
            } else {
                $this->due($case, $step === 'pay' ? 'payment' : 'appeal', $step === 'pay' ? "Pay order {$order->order_no}" : "Appeal order {$order->order_no}", $dueOn, ['order_id' => $order->id]);
            }

            return $order;
        }, 3);
    }

    /**
     * An appeal is a case of its own, linked to the order. Its first round holds the appeal papers (H7).
     *
     * @param  array<string, mixed>  $data
     */
    public function appeal(CaseOrder $order, array $data, int $userId): CaseRecord
    {
        return DB::transaction(function () use ($order, $data, $userId) {
            $case = $this->cases->lock($order->case_id);
            $order->refresh();
            if ($order->appeal()->exists()) {
                throw new BusinessRuleException('This order was already appealed.');
            }
            $appeal = $this->cases->create($data + $case->only(['authority', 'tax_type', 'tax_period', 'owner_id']), $userId);
            $appeal->update(['forum' => $data['forum'], 'parent_case_id' => $case->id, 'appealed_order_id' => $order->id]);
            $this->cases->addRound($appeal, ['received_on' => $order->received_on, 'due_on' => $data['due_on']], 'appeal', $order);
            foreach (Document::findMany(array_unique(array_filter([$order->file_id, ...$data['file_ids'] ?? []]))) as $file) {
                $this->cases->attach($appeal, null, $file, $file->id === $order->file_id ? 'order' : 'other');
            }
            // The last date to appeal is now followed in the appeal itself.
            DueDate::where('order_id', $order->id)->whereNull('done_at')->update(['done_at' => now()]);
            $order->update(['next_step' => 'appeal']);
            $case->update(['last_event' => 'Under appeal']);
            Audit::log('case.appealed', "Appealed order {$order->order_no} of {$case->short_code} as {$appeal->short_code}", $case);

            return $appeal;
        }, 3);
    }

    private function addHearing(CaseRecord $case, array $data): Hearing
    {
        $hearing = Hearing::create(['case_id' => $case->id, 'hearing_no' => (int) Hearing::where('case_id', $case->id)->max('hearing_no') + 1]
            + array_intersect_key($data, array_flip(['round_id', 'starts_at', 'place', 'officer', 'attendees'])));
        $this->due($case, 'hearing', $hearing->name(), $hearing->starts_at->toDateString(), ['hearing_id' => $hearing->id]);
        $case->update(['last_event' => 'Hearing fixed']);
        Audit::log('hearing.fixed', "Fixed {$case->short_code} {$hearing->name()} for {$hearing->starts_at->format('j M Y, H:i')}", $case);

        return $hearing;
    }

    private function due(CaseRecord $case, string $kind, string $title, string $dueOn, array $about): void
    {
        DueDate::create($about + ['case_id' => $case->id, 'kind' => $kind, 'title' => $title, 'original_due_on' => $dueOn, 'due_on' => $dueOn, 'assigned_to' => $case->owner_id]);
    }

    private function finish(CaseRecord $case, string $kind, string $column, int $id): void
    {
        DueDate::where('case_id', $case->id)->where('kind', $kind)->where($column, $id)->whereNull('done_at')->update(['done_at' => now()]);
    }

    private function notClosed(CaseRecord $case): void
    {
        if ($case->closed_at) {
            throw new BusinessRuleException('This case is closed. Reopen it first.');
        }
    }
}
