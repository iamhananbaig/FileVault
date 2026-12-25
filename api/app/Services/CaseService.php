<?php

namespace App\Services;

use App\Exceptions\BusinessRuleException;
use App\Models\Annex;
use App\Models\CaseFile;
use App\Models\CaseOrder;
use App\Models\CaseRecord;
use App\Models\CaseRound;
use App\Models\Document;
use App\Models\DueDate;
use App\Models\Hearing;
use App\Models\OpenSession;
use App\Models\Version;
use App\Support\Audit;
use App\Support\VaultName;
use Closure;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;

/** Every change locks the case first, so round numbers and annex letters cannot clash. */
class CaseService
{
    /** @param  array<string, mixed>  $data */
    public function create(array $data, int $userId): CaseRecord
    {
        $code = VaultName::clean($data['short_code']);
        if ($code === '') {
            throw new BusinessRuleException('Enter a short code with letters or numbers.', ['short_code' => ['Enter a short code with letters or numbers.']]);
        }
        if (CaseRecord::whereRaw('lower(short_code) = ?', [mb_strtolower($code)])->exists()) {
            throw new BusinessRuleException("The short code {$code} is already used.", ['short_code' => ["The short code {$code} is already used."]]);
        }
        $case = CaseRecord::create(['short_code' => $code, 'owner_id' => $data['owner_id'] ?? $userId, 'created_by' => $userId]
            + array_intersect_key($data, array_flip(['title', 'authority', 'tax_type', 'tax_period', 'reference_no'])));
        Audit::log('case.created', "Opened case {$code}", $case);

        return $case;
    }

    /**
     * Finds or makes the case and round a new document belongs to. Runs inside the filing transaction.
     *
     * @param  array<string, mixed>  $link
     * @return array{0: CaseRecord, 1: CaseRound|Hearing|null}
     */
    public function resolve(array $link, int $userId): array
    {
        $case = isset($link['new_case']) ? $this->create($link['new_case'], $userId) : $this->lock($link['case_id']);
        if (isset($link['new_round'])) {
            return [$case, $this->addRound($case, $link['new_round'])];
        }
        if (isset($link['hearing_id'])) {
            return [$case, $this->open($case->hearings()->whereKey($link['hearing_id'])->first())];
        }
        $round = isset($link['round_id']) ? $case->rounds()->whereKey($link['round_id'])->first() : null;
        // The proof often arrives after the round was submitted.
        if (isset($link['round_id']) && ! ($round?->submitted_on && ($link['label'] ?? null) === 'proof' && ! isset($link['annex_of']))) {
            $this->open($round);
        }

        return [$case, $round];
    }

    /** A notice starts a round, and a new notice reopens a closed case (T2, T8). */
    public function startRound(CaseRecord $case, Document $notice, array $data): CaseRound
    {
        return DB::transaction(function () use ($case, $notice, $data) {
            $case = $this->lock($case->id);
            $round = $this->addRound($case, $data);
            $this->attach($case, $round, $notice, 'notice');

            return $round;
        }, 3);
    }

    public function attach(CaseRecord $case, CaseRound|Hearing|null $place, Document $file, string $label): CaseFile
    {
        $link = CaseFile::firstOrNew(['case_id' => $case->id, 'file_id' => $file->id]);
        if ($link->exists) {
            throw new BusinessRuleException(basename($file->relative_path).' is already in this case.');
        }
        $link->fill(['round_id' => $place instanceof CaseRound ? $place->id : null, 'hearing_id' => $place instanceof Hearing ? $place->id : null, 'label' => $label])->save();
        Audit::log('case.file-added', "Added {$file->relative_path} to {$case->short_code}".($place ? " {$place->name()}" : ''), $case);

        return $link;
    }

    /** Moves a file to another round or changes what it is (T5). Its annexes go with it. */
    public function move(CaseFile $link, ?int $roundId, string $label): CaseFile
    {
        return DB::transaction(function () use ($link, $roundId, $label) {
            $case = $this->lock($link->case_id);
            $link->refresh();
            $from = $this->place($link);
            $to = $roundId ? $case->rounds()->whereKey($roundId)->first() : null;
            if ($roundId && ! ($to?->submitted_on && $label === 'proof')) {
                $this->open($to);
            }
            $annexes = $from ? $from->annexes()->where('parent_file_id', $link->file_id) : null;
            if ($from?->submitted_on && ($from instanceof Hearing || $from->reply_file_id === $link->file_id || $annexes->exists())) {
                throw new BusinessRuleException('This was submitted, so it cannot be moved.');
            }
            if ($from && ! $from->is($to) && $annexes->exists()) {
                if (! $to) {
                    throw new BusinessRuleException('Remove its annexes first, or choose a round.');
                }
                $annexes->update(['round_id' => $to->id, 'hearing_id' => null]);
            }
            Audit::update($link, ['round_id' => $to?->id, 'hearing_id' => null, 'label' => $label], 'case.file-moved', "Moved a file in {$case->short_code}");

            return $link;
        }, 3);
    }

    /** Takes a file out of the case. The file itself is not touched. */
    public function detach(CaseFile $link): void
    {
        DB::transaction(function () use ($link) {
            $case = $this->lock($link->case_id);
            $round = $this->place($link);
            if ($round && ($round->submitted_on || $round->annexes()->where('parent_file_id', $link->file_id)->exists())) {
                throw new BusinessRuleException($round->submitted_on ? 'This was submitted, so its files stay in it.' : 'Remove its annexes first.');
            }
            Audit::log('case.file-removed', "Took {$link->file->relative_path} out of {$case->short_code}", $case);
            $link->delete();
        }, 3);
    }

    /** @param  Collection<int, Document>  $files */
    public function addAnnexes(CaseRound|Hearing $round, int $parentFileId, Collection $files): void
    {
        $this->changeAnnexes($round, function (CaseRound|Hearing $round) use ($parentFileId, $files) {
            if (! CaseFile::where($round->annexes()->getForeignKeyName(), $round->id)->where('file_id', $parentFileId)->exists()) {
                throw new BusinessRuleException('Annexes belong to a paper in the same round or hearing.');
            }
            $existing = $round->annexes()->where('parent_file_id', $parentFileId)->get();
            $position = (int) $existing->max('position');
            foreach ($files as $file) {
                if ($file->id === $parentFileId || $existing->contains('file_id', $file->id)) {
                    throw new BusinessRuleException(basename($file->relative_path).' is already there.');
                }
                $round->annexes()->create(['parent_file_id' => $parentFileId, 'file_id' => $file->id, 'position' => ++$position, 'title' => $file->subject]);
            }
        });
    }

    /** @param  list<int>  $order  every annex of the parent, in the new order */
    public function orderAnnexes(CaseRound|Hearing $round, int $parentFileId, array $order): void
    {
        $this->changeAnnexes($round, function (CaseRound|Hearing $round) use ($parentFileId, $order) {
            $annexes = $round->annexes()->where('parent_file_id', $parentFileId)->get()->keyBy('id');
            if ($annexes->keys()->sort()->values()->all() !== collect($order)->sort()->values()->all()) {
                throw new BusinessRuleException('The annexes changed meanwhile. Try again.');
            }
            foreach ($order as $index => $id) {
                $annexes[$id]->update(['position' => $index + 1]);
            }
        });
    }

    public function renameAnnex(Annex $annex, string $title): void
    {
        $this->changeAnnexes($this->place($annex), fn () => $annex->update(['title' => $title]));
    }

    public function removeAnnex(Annex $annex): void
    {
        $this->changeAnnexes($this->place($annex), function (CaseRound|Hearing $round) use ($annex) {
            $annex->delete();
            foreach ($round->annexes()->where('parent_file_id', $annex->parent_file_id)->get() as $index => $left) {
                $left->update(['position' => $index + 1]);
            }
        });
    }

    /** Records exactly what was sent, marks the reply Final and stops the reminders (T7, T12). */
    public function submit(CaseRound $round, string $submittedOn, int $replyFileId, bool $withoutProof, int $userId): CaseRound
    {
        return DB::transaction(function () use ($round, $submittedOn, $replyFileId, $withoutProof, $userId) {
            $case = $this->lock($round->case_id);
            $round = $this->open($case->rounds()->whereKey($round->id)->first());
            $links = CaseFile::where('round_id', $round->id)->get();
            if (! $links->contains(fn (CaseFile $l) => $l->file_id === $replyFileId && in_array($l->label, CaseFile::REPLIES, true))) {
                throw new BusinessRuleException('Choose the reply that was submitted.');
            }
            if (! $withoutProof && ! $links->contains('label', 'proof')) {
                throw new BusinessRuleException('There is no proof of submission in this round.', ['proof' => ['There is no proof of submission in this round.']]);
            }

            $annexes = $round->annexes()->get();
            $versions = $this->currentVersions($annexes->pluck('file_id')->push($replyFileId));
            foreach ($annexes as $annex) {
                $annex->update(['submitted_version_id' => $versions[$annex->file_id]]);
            }
            $round->update(['submitted_on' => $submittedOn, 'reply_file_id' => $replyFileId, 'reply_version_id' => $versions[$replyFileId]]);
            $this->setFinal(Document::findOrFail($replyFileId), true, $userId);
            $case->update(['last_event' => CaseRecord::WAITING]);
            $this->tellOriginal($case);
            DueDate::where('round_id', $round->id)->whereNull('done_at')->update(['done_at' => now()]);
            Audit::log('round.submitted', "Submitted {$case->short_code} round {$round->round_no}".($withoutProof ? ' without proof' : ''), $case);

            return $round;
        }, 3);
    }

    /**
     * Locks the files and returns the id of each one's latest version, to record exactly what is sent (T12).
     *
     * @param  Collection<int, int>  $fileIds
     * @return array<int, int>
     */
    public function currentVersions(Collection $fileIds): array
    {
        // In id order, the same as everywhere else that locks files.
        $files = Document::whereIn('id', $fileIds->unique())->orderBy('id')->lockForUpdate()->get();
        $versions = [];
        foreach ($files as $file) {
            if ($file->current_version === 0) {
                throw new BusinessRuleException(basename($file->relative_path).' is not stored yet. Wait until it shows as Filed.');
            }
            if (OpenSession::active()->where('file_id', $file->id)->exists()) {
                throw new BusinessRuleException(basename($file->relative_path).' is open in Excel. Close it first, so the right version is recorded.');
            }
            $versions[$file->id] = Version::where('file_id', $file->id)->where('version_no', $file->current_version)->value('id');
        }

        return $versions;
    }

    /** Must run in a transaction that holds the file's lock. */
    public function setFinal(Document $file, bool $final, int $userId): void
    {
        Audit::update($file, $final
            ? ['final_version' => $file->current_version, 'final_by' => $userId, 'final_at' => now()]
            : ['final_version' => null, 'final_by' => null, 'final_at' => null],
            $final ? 'file.final' : 'file.not-final', ($final ? "Marked version {$file->current_version} as Final: " : 'No longer Final: ').$file->relative_path);
    }

    /**
     * Must run in a transaction that holds the case's lock.
     *
     * @param  array{notice_no?: ?string, received_on: string, due_on: string, assigned_to?: ?int}  $data
     */
    public function addRound(CaseRecord $case, array $data, string $kind = 'notice', ?CaseOrder $from = null): CaseRound
    {
        $round = CaseRound::create([
            'case_id' => $case->id,
            'round_no' => (int) CaseRound::where('case_id', $case->id)->max('round_no') + 1,
            'notice_no' => $data['notice_no'] ?? null,
            'received_on' => $data['received_on'],
            'kind' => $kind,
            'from_order_id' => $from?->id,
        ]);
        DueDate::create([
            'case_id' => $case->id, 'round_id' => $round->id, 'kind' => $kind === 'appeal' ? 'appeal' : 'reply',
            'title' => match ($kind) {
                'appeal' => 'File the appeal',
                'sent back' => "Reply after the matter was sent back, round {$round->round_no}",
                default => "Reply to notice, round {$round->round_no}",
            },
            'original_due_on' => $data['due_on'], 'due_on' => $data['due_on'], 'assigned_to' => $data['assigned_to'] ?? $case->owner_id,
        ]);
        $this->happened($case, $kind === 'appeal' ? 'Appeal due' : CaseRecord::REPLY_DUE);
        Audit::log('round.started', "Started {$case->short_code} round {$round->round_no}", $case);

        return $round;
    }

    /** The round or hearing that a file or annex is in. */
    private function place(CaseFile|Annex $row): CaseRound|Hearing|null
    {
        return $row->hearing_id ? Hearing::findOrFail($row->hearing_id) : ($row->round_id ? CaseRound::findOrFail($row->round_id) : null);
    }

    private function changeAnnexes(CaseRound|Hearing $round, Closure $change): void
    {
        DB::transaction(function () use ($round, $change) {
            $case = $this->lock($round->case_id);
            $round = $this->open($round->fresh());
            $change($round);
            Audit::log('annexes.changed', "Changed the annexes of {$case->short_code} {$round->name()}", $case);
        }, 3);
    }

    /**
     * @template T of CaseRound|Hearing
     *
     * @param  ?T  $place
     * @return T
     */
    public function open(CaseRound|Hearing|null $place): CaseRound|Hearing
    {
        if (! $place) {
            throw new BusinessRuleException('That round or hearing is not in this case.');
        }
        if ($place->submitted_on) {
            throw new BusinessRuleException("{$place->name()} was submitted, so it is locked.");
        }

        return $place;
    }

    /**
     * Something new in the matter sets the status (T8). It also reopens a closed case, because a closed
     * case gives no reminders.
     */
    public function happened(CaseRecord $case, string $event): void
    {
        $this->reopen($case);
        $case->update(['last_event' => $event]);
        $this->tellOriginal($case);
    }

    public function reopen(CaseRecord $case): void
    {
        if ($case->closed_at) {
            Audit::update($case, ['closed_at' => null], 'case.reopened', "Something new reopened {$case->short_code}");
        }
    }

    /** The case an appeal came from is Under appeal only until that appeal has an order, or is closed. */
    public function tellOriginal(CaseRecord $appeal): void
    {
        while ($appeal->parent_case_id) {
            $original = CaseRecord::findOrFail($appeal->parent_case_id);
            $latest = (int) CaseRecord::where('parent_case_id', $original->id)->max('id');
            if ($latest !== $appeal->id || ! in_array($original->last_event, [CaseRecord::ORDER, CaseRecord::APPEALED], true)) {
                return;
            }
            $original->update(['last_event' => $appeal->closed_at || $appeal->last_event === CaseRecord::ORDER ? CaseRecord::ORDER : CaseRecord::APPEALED]);
            $appeal = $original;
        }
    }

    /** Works out the status again, after a hearing or order that should not be there was removed. */
    public function recountStatus(CaseRecord $case): void
    {
        $events = collect([[0, 0, 'Open']]);
        foreach ($case->rounds()->get() as $round) {
            $events->push([$round->created_at->timestamp, 1, $round->kind === 'appeal' ? 'Appeal due' : CaseRecord::REPLY_DUE]);
            if ($round->submitted_on) {
                $events->push([$round->updated_at->timestamp, 2, CaseRecord::WAITING]);
            }
        }
        foreach ($case->hearings()->get() as $hearing) {
            $events->push([$hearing->created_at->timestamp, 3, 'Hearing fixed']);
            if (in_array($hearing->result, ['documents', 'awaited'], true)) {
                $events->push([$hearing->result_at->timestamp, 4, $hearing->result === 'documents' ? CaseRecord::REPLY_DUE : CaseRecord::WAITING]);
            }
        }
        foreach ($case->orders()->with('appeal')->get() as $order) {
            $events->push([$order->created_at->timestamp, 5, CaseRecord::ORDER]);
            if ($order->appeal) {
                $events->push([$order->appeal->created_at->timestamp, 6, CaseRecord::APPEALED]);
            }
        }
        $case->update(['last_event' => $events->sort()->last()[2]]);
        $this->tellOriginal(CaseRecord::where('parent_case_id', $case->id)->latest('id')->first() ?? $case);
    }

    /** Someone else takes the case, with the dates the last owner still had in it. */
    public function giveTo(CaseRecord $case, int $userId): void
    {
        DueDate::where('case_id', $case->id)->where('assigned_to', $case->owner_id)->whereNull('done_at')->update(['assigned_to' => $userId]);
        Audit::update($case, ['owner_id' => $userId], 'case.given', "Gave {$case->short_code} to someone else");
    }

    /**
     * Also locks the cases it came from, because an appeal can change them. Always from the appeal upwards,
     * and before any plain read.
     */
    public function lock(int $caseId): CaseRecord
    {
        $case = CaseRecord::whereKey($caseId)->lockForUpdate()->firstOrFail();
        for ($parent = $case->parent_case_id; $parent;) {
            $parent = CaseRecord::whereKey($parent)->lockForUpdate()->value('parent_case_id');
        }

        return $case;
    }
}
