<?php

namespace App\Services;

use App\Exceptions\BusinessRuleException;
use App\Models\CaseFile;
use App\Models\CaseOrder;
use App\Models\CaseRecord;
use App\Models\CaseRound;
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
            if (isset($data['round_id']) && ! $case->rounds()->whereKey($data['round_id'])->exists()) {
                throw new BusinessRuleException('That round is not in this case.');
            }

            return $this->addHearing($case, $data);
        }, 3);
    }

    /** Corrects a mistake. A date that was really moved is an adjournment, so that both dates stay visible (H3). */
    public function correct(Hearing $hearing, array $data): Hearing
    {
        return DB::transaction(function () use ($hearing, $data) {
            $case = $this->cases->lock($hearing->case_id);
            $hearing->refresh();
            if (isset($data['starts_at']) && ! $hearing->starts_at->equalTo($data['starts_at'])) {
                if ($hearing->result !== null) {
                    throw new BusinessRuleException('The result of this hearing is recorded, so its date cannot change.');
                }
                $before = Hearing::where('next_hearing_id', $hearing->id)->first();
                if ($before && CarbonImmutable::parse($data['starts_at'])->lte($before->starts_at)) {
                    throw new BusinessRuleException("This must be after {$before->name()}.");
                }
                $this->notTwice($case, $data['starts_at']);
                $day = substr($data['starts_at'], 0, 10);
                DueDate::where('hearing_id', $hearing->id)->where('kind', 'hearing')->update(['original_due_on' => $day, 'due_on' => $day]);
            }
            Audit::update($hearing, $data, 'hearing.updated', "Changed {$case->short_code} {$hearing->name()}");

            return $hearing;
        }, 3);
    }

    /** For one added by mistake. Taking away an adjourned date asks for the result of the earlier hearing again. */
    public function remove(Hearing $hearing): void
    {
        DB::transaction(function () use ($hearing) {
            $case = $this->cases->lock($hearing->case_id);
            $hearing->refresh();
            if ($hearing->next_hearing_id) {
                throw new BusinessRuleException('This hearing was adjourned. Remove the later hearing first.');
            }
            if (CaseFile::where('hearing_id', $hearing->id)->exists() || $hearing->annexes()->exists()) {
                throw new BusinessRuleException('This hearing has papers. Take them out of the case first.');
            }
            if ($before = Hearing::where('next_hearing_id', $hearing->id)->first()) {
                $before->update(['result' => null, 'result_at' => null, 'next_hearing_id' => null]);
                DueDate::where('hearing_id', $before->id)->where('kind', 'hearing')->update(['done_at' => null]);
            }
            Audit::log('hearing.removed', "Removed {$case->short_code} {$hearing->name()} of {$hearing->starts_at->format('j M Y, H:i')}", $case, $hearing->getAttributes());
            DueDate::where('hearing_id', $hearing->id)->delete();
            $hearing->delete();
            $this->cases->recountStatus($case);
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
            Audit::update($hearing, ['result' => $data['result'], 'result_at' => now(), 'notes' => $data['notes'] ?? null, 'next_hearing_id' => $next?->id],
                'hearing.result', "Recorded the result of {$case->short_code} {$hearing->name()}: {$data['result']}");
            $this->finish($case, 'hearing', 'hearing_id', $hearing->id);
            if ($data['result'] === 'documents') {
                $this->due($case, 'other', "Documents asked for at {$hearing->name()}", $data['documents_due_on'], ['hearing_id' => $hearing->id]);
                $this->cases->happened($case, CaseRecord::REPLY_DUE);
            } elseif ($data['result'] === 'awaited') {
                $this->cases->happened($case, CaseRecord::WAITING);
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
            $case = $this->cases->lock($case->id);
            $this->numberIsFree($case, $data['order_no']);
            $sentBack = $data['result'] === 'sent back' && $case->parent_case_id;
            if ($sentBack && empty($data['round_due_on'])) {
                throw new BusinessRuleException('Enter the reply due date for the new round in the original case.', ['round_due_on' => ['Enter the reply due date for the new round in the original case.']]);
            }
            $order = CaseOrder::create(['case_id' => $case->id] + array_intersect_key($data, array_flip(['order_no', 'order_date', 'received_on', 'result', 'amount', 'file_id'])));
            if ($order->file_id) {
                $this->linkOrderFile($case, $order, Document::findOrFail($order->file_id));
            }
            $this->cases->happened($case, CaseRecord::ORDER);
            Audit::log('order.recorded', "Recorded order {$order->order_no} in {$case->short_code}: {$order->result}", $case);

            if ($sentBack) {
                $original = CaseRecord::findOrFail($case->parent_case_id);
                $round = $this->cases->addRound($original, ['received_on' => $data['received_on'], 'due_on' => $data['round_due_on']], 'sent back', $order);
                if ($order->file_id) {
                    CaseFile::firstOrCreate(['case_id' => $original->id, 'file_id' => $order->file_id], ['round_id' => $round->id, 'label' => 'order']);
                }
            } else {
                // Late from the first day, so it reminds daily until the next step is entered (H6).
                $this->due($case, 'next step', self::title('next step', $order->order_no), $data['received_on'], ['order_id' => $order->id]);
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

    /**
     * Corrects a mistake, and the reminders that name the order.
     *
     * @param  array<string, mixed>  $data
     */
    public function correctOrder(CaseOrder $order, array $data): CaseOrder
    {
        return DB::transaction(function () use ($order, $data) {
            $case = $this->cases->lock($order->case_id);
            $order->refresh();
            if ($case->parent_case_id && $data['result'] !== $order->result && in_array('sent back', [$data['result'], $order->result], true)) {
                throw new BusinessRuleException('Sending the matter back also changed the original case. Remove this order and record it again.');
            }
            $this->numberIsFree($case, $data['order_no'], $order->id);
            Audit::update($order, $data, 'order.updated', "Changed order {$order->order_no} in {$case->short_code}");
            foreach (DueDate::where('order_id', $order->id)->get() as $due) {
                $due->update(['title' => self::title($due->kind, $order->order_no)]
                    + ($due->kind === 'next step' ? ['original_due_on' => $data['received_on'], 'due_on' => $data['received_on']] : []));
            }

            return $order;
        }, 3);
    }

    /** For one recorded by mistake. Its file stays in the case, and in the vault. */
    public function removeOrder(CaseOrder $order): void
    {
        DB::transaction(function () use ($order) {
            $case = $this->cases->lock($order->case_id);
            $order->refresh();
            if ($order->appeal()->exists()) {
                throw new BusinessRuleException('This order was appealed, so it cannot be removed.');
            }
            // The round that this order started in the original case goes too, unless work was done in it.
            if ($round = CaseRound::where('from_order_id', $order->id)->first()) {
                $files = CaseFile::where('round_id', $round->id);
                if ($round->submitted_on || $round->annexes()->exists() || Hearing::where('round_id', $round->id)->exists()
                    || (clone $files)->where('file_id', '!=', $order->file_id ?? 0)->exists()) {
                    throw new BusinessRuleException("{$round->name()} of the original case already has papers, so this order cannot be removed.");
                }
                $files->delete();
                DueDate::where('round_id', $round->id)->delete();
                $round->delete();
                $this->cases->recountStatus(CaseRecord::findOrFail($round->case_id));
            }
            Audit::log('order.removed', "Removed order {$order->order_no} from {$case->short_code}", $case, $order->getAttributes());
            DueDate::where('order_id', $order->id)->delete();
            $order->delete();
            $this->cases->recountStatus($case);
        }, 3);
    }

    /** Also stops a second copy when the first answer was lost and the user presses Save again. */
    private function numberIsFree(CaseRecord $case, string $number, int $except = 0): void
    {
        if ($case->orders()->whereRaw('lower(order_no) = ?', [mb_strtolower($number)])->whereKeyNot($except)->exists()) {
            throw new BusinessRuleException("Order {$number} is already recorded in this case.");
        }
    }

    private function notTwice(CaseRecord $case, string $startsAt): void
    {
        if ($case->hearings()->where('starts_at', CarbonImmutable::parse($startsAt))->exists()) {
            throw new BusinessRuleException('This case already has a hearing at that time.');
        }
    }

    private static function title(string $kind, string $orderNo): string
    {
        return match ($kind) {
            'payment' => 'Pay order ',
            'appeal' => 'Appeal order ',
            default => 'Decide the next step for order ',
        }.$orderNo;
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
                $this->cases->tellOriginal($case);
            } else {
                $this->cases->reopen($case);
                $this->due($case, $step === 'pay' ? 'payment' : 'appeal', self::title($step === 'pay' ? 'payment' : 'appeal', $order->order_no), $dueOn, ['order_id' => $order->id]);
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
            $this->cases->happened($case, CaseRecord::APPEALED);
            Audit::log('case.appealed', "Appealed order {$order->order_no} of {$case->short_code} as {$appeal->short_code}", $case);

            return $appeal;
        }, 3);
    }

    private function addHearing(CaseRecord $case, array $data): Hearing
    {
        $this->notTwice($case, $data['starts_at']);
        $hearing = Hearing::create(['case_id' => $case->id, 'hearing_no' => (int) Hearing::where('case_id', $case->id)->max('hearing_no') + 1]
            + array_intersect_key($data, array_flip(['round_id', 'starts_at', 'place', 'officer', 'attendees'])));
        $this->due($case, 'hearing', $hearing->name(), $hearing->starts_at->toDateString(), ['hearing_id' => $hearing->id]);
        $this->cases->happened($case, 'Hearing fixed');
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
}
