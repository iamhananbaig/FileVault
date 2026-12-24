<?php

namespace App\Services;

use App\Exceptions\BusinessRuleException;
use App\Models\Annex;
use App\Models\CaseFile;
use App\Models\CaseRecord;
use App\Models\CaseRound;
use App\Models\Document;
use App\Models\DueDate;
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
     * @return array{0: CaseRecord, 1: ?CaseRound}
     */
    public function resolve(array $link, int $userId): array
    {
        $case = isset($link['new_case']) ? $this->create($link['new_case'], $userId) : $this->lock($link['case_id']);
        if (isset($link['new_round'])) {
            return [$case, $this->addRound($case, $link['new_round'], $userId)];
        }
        $round = isset($link['round_id']) ? $case->rounds()->whereKey($link['round_id'])->first() : null;
        if (isset($link['round_id'])) {
            $this->open($round);
        }

        return [$case, $round];
    }

    /** A notice starts a round, and a new notice reopens a closed case (T2, T8). */
    public function startRound(CaseRecord $case, Document $notice, array $data, int $userId): CaseRound
    {
        return DB::transaction(function () use ($case, $notice, $data, $userId) {
            $case = $this->lock($case->id);
            $round = $this->addRound($case, $data, $userId);
            $this->attach($case, $round, $notice, 'notice');

            return $round;
        }, 3);
    }

    public function attach(CaseRecord $case, ?CaseRound $round, Document $file, string $label): CaseFile
    {
        $link = CaseFile::firstOrNew(['case_id' => $case->id, 'file_id' => $file->id]);
        if ($link->exists) {
            throw new BusinessRuleException(basename($file->relative_path).' is already in this case.');
        }
        $link->fill(['round_id' => $round?->id, 'label' => $label])->save();
        Audit::log('case.file-added', "Added {$file->relative_path} to {$case->short_code}".($round ? " round {$round->round_no}" : ''), $case);

        return $link;
    }

    /** Moves a file to another round or changes what it is (T5). Its annexes go with it. */
    public function move(CaseFile $link, ?int $roundId, string $label): CaseFile
    {
        return DB::transaction(function () use ($link, $roundId, $label) {
            $case = $this->lock($link->case_id);
            $link->refresh();
            $from = $link->round_id ? CaseRound::findOrFail($link->round_id) : null;
            $to = $roundId ? $this->open($case->rounds()->whereKey($roundId)->first()) : null;
            $annexes = $from ? $from->annexes()->where('parent_file_id', $link->file_id) : null;
            if ($from?->submitted_on && ($from->reply_file_id === $link->file_id || $annexes->exists())) {
                throw new BusinessRuleException('This was submitted with its round, so it cannot be moved.');
            }
            if ($from && $from->id !== $to?->id && $annexes->exists()) {
                if (! $to) {
                    throw new BusinessRuleException('Remove its annexes first, or choose a round.');
                }
                $annexes->update(['round_id' => $to->id]);
            }
            Audit::update($link, ['round_id' => $to?->id, 'label' => $label], 'case.file-moved', "Moved a file in {$case->short_code}");

            return $link;
        }, 3);
    }

    /** Takes a file out of the case. The file itself is not touched. */
    public function detach(CaseFile $link): void
    {
        DB::transaction(function () use ($link) {
            $case = $this->lock($link->case_id);
            $round = $link->round_id ? CaseRound::findOrFail($link->round_id) : null;
            if ($round && ($round->submitted_on || $round->annexes()->where('parent_file_id', $link->file_id)->exists())) {
                throw new BusinessRuleException($round->submitted_on ? 'This round was submitted, so its files stay in it.' : 'Remove its annexes first.');
            }
            Audit::log('case.file-removed', "Took {$link->file->relative_path} out of {$case->short_code}", $case);
            $link->delete();
        }, 3);
    }

    /** @param  Collection<int, Document>  $files */
    public function addAnnexes(CaseRound $round, int $parentFileId, Collection $files): void
    {
        $this->changeAnnexes($round, function (CaseRound $round) use ($parentFileId, $files) {
            if (! CaseFile::where('round_id', $round->id)->where('file_id', $parentFileId)->exists()) {
                throw new BusinessRuleException('Annexes belong to a reply or notice in this round.');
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
    public function orderAnnexes(CaseRound $round, int $parentFileId, array $order): void
    {
        $this->changeAnnexes($round, function (CaseRound $round) use ($parentFileId, $order) {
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
        $this->changeAnnexes(CaseRound::findOrFail($annex->round_id), fn () => $annex->update(['title' => $title]));
    }

    public function removeAnnex(Annex $annex): void
    {
        $this->changeAnnexes(CaseRound::findOrFail($annex->round_id), function (CaseRound $round) use ($annex) {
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
            if (! $links->contains(fn (CaseFile $l) => $l->file_id === $replyFileId && $l->label === 'reply')) {
                throw new BusinessRuleException('Choose the reply that was submitted.');
            }
            if (! $withoutProof && ! $links->contains('label', 'proof')) {
                throw new BusinessRuleException('There is no proof of submission in this round.', ['proof' => ['There is no proof of submission in this round.']]);
            }

            $annexes = $round->annexes()->get();
            // In id order, the same as everywhere else that locks files.
            $files = Document::whereIn('id', $annexes->pluck('file_id')->push($replyFileId)->unique())->orderBy('id')->lockForUpdate()->get()->keyBy('id');
            foreach ($files as $file) {
                if ($file->current_version === 0) {
                    throw new BusinessRuleException(basename($file->relative_path).' is not stored yet. Wait until it shows as Filed.');
                }
                if (OpenSession::active()->where('file_id', $file->id)->exists()) {
                    throw new BusinessRuleException(basename($file->relative_path).' is open in Excel. Close it first, so the right version is recorded.');
                }
            }
            $version = fn (int $fileId) => Version::where('file_id', $fileId)->where('version_no', $files[$fileId]->current_version)->value('id');
            foreach ($annexes as $annex) {
                $annex->update(['submitted_version_id' => $version($annex->file_id)]);
            }
            $round->update(['submitted_on' => $submittedOn, 'reply_file_id' => $replyFileId, 'reply_version_id' => $version($replyFileId)]);
            $this->setFinal($files[$replyFileId], true, $userId);
            DueDate::where('round_id', $round->id)->whereNull('done_at')->update(['done_at' => now()]);
            Audit::log('round.submitted', "Submitted {$case->short_code} round {$round->round_no}".($withoutProof ? ' without proof' : ''), $case);

            return $round;
        }, 3);
    }

    /** Must run in a transaction that holds the file's lock. */
    public function setFinal(Document $file, bool $final, int $userId): void
    {
        Audit::update($file, $final
            ? ['final_version' => $file->current_version, 'final_by' => $userId, 'final_at' => now()]
            : ['final_version' => null, 'final_by' => null, 'final_at' => null],
            $final ? 'file.final' : 'file.not-final', ($final ? "Marked version {$file->current_version} as Final: " : 'No longer Final: ').$file->relative_path);
    }

    /** @param  array{notice_no?: ?string, received_on: string, due_on: string, assigned_to?: ?int}  $data */
    private function addRound(CaseRecord $case, array $data, int $userId): CaseRound
    {
        $round = CaseRound::create([
            'case_id' => $case->id,
            'round_no' => (int) CaseRound::where('case_id', $case->id)->max('round_no') + 1,
            'notice_no' => $data['notice_no'] ?? null,
            'received_on' => $data['received_on'],
        ]);
        DueDate::create([
            'case_id' => $case->id, 'round_id' => $round->id, 'kind' => 'reply', 'title' => "Reply to notice, round {$round->round_no}",
            'original_due_on' => $data['due_on'], 'due_on' => $data['due_on'], 'assigned_to' => $data['assigned_to'] ?? $case->owner_id,
        ]);
        if ($case->closed_at) {
            Audit::update($case, ['closed_at' => null], 'case.reopened', "A new notice reopened {$case->short_code}");
        }
        Audit::log('round.started', "Started {$case->short_code} round {$round->round_no}", $case);

        return $round;
    }

    private function changeAnnexes(CaseRound $round, Closure $change): void
    {
        DB::transaction(function () use ($round, $change) {
            $case = $this->lock($round->case_id);
            $round = $this->open(CaseRound::findOrFail($round->id));
            $change($round);
            Audit::log('annexes.changed', "Changed the annexes of {$case->short_code} round {$round->round_no}", $case);
        }, 3);
    }

    private function open(?CaseRound $round): CaseRound
    {
        if (! $round) {
            throw new BusinessRuleException('That round is not in this case.');
        }
        if ($round->submitted_on) {
            throw new BusinessRuleException("Round {$round->round_no} was submitted, so it is locked.");
        }

        return $round;
    }

    private function lock(int $caseId): CaseRecord
    {
        return CaseRecord::whereKey($caseId)->lockForUpdate()->firstOrFail();
    }
}
