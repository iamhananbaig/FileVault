<?php

namespace App\Services;

use App\Exceptions\BusinessRuleException;
use App\Exceptions\StoredElsewhereException;
use App\Models\Alert;
use App\Models\CaseRound;
use App\Models\Department;
use App\Models\Device;
use App\Models\Document;
use App\Models\DocumentType;
use App\Models\Draft;
use App\Models\Hearing;
use App\Models\User;
use App\Models\Version;
use App\Support\Audit;
use App\Support\VaultName;
use Illuminate\Support\Facades\DB;

/**
 * Gives out names and version numbers. Rows are locked first, so two PCs asking together never
 * get the same one. Every request has a key, so asking again returns the first answer.
 */
class FilingService
{
    public function __construct(private readonly CaseService $cases, private readonly HearingService $hearings) {}

    /** @param  array{request_key: string, document_type_id: int, doc_date: string, subject: string, extension: string}  $data */
    public function reserveFile(array $data, int $userId): Document
    {
        $departmentId = DocumentType::findOrFail($data['document_type_id'])->department_id;

        return DB::transaction(function () use ($data, $userId, $departmentId) {
            // The lock must come first: MySQL fixes what this transaction can see at its first plain read.
            $department = Department::whereKey($departmentId)->lockForUpdate()->firstOrFail();
            $type = DocumentType::findOrFail($data['document_type_id']);

            // Checked after the lock, so a retry that overlaps the first request sees its result.
            if ($existing = Document::where('request_key', $data['request_key'])->first()) {
                return $existing; // Even for someone else who signed in on that PC since. Only that PC knows the key.
            }
            if (! $department->is_active || ! $type->is_active) {
                throw new BusinessRuleException('This department or type is switched off.');
            }
            // The file, its case and its round are saved together or not at all.
            [$case, $round] = isset($data['case']) ? $this->cases->resolve($data['case'], $userId) : [null, null];
            $subject = VaultName::clean((string) ($data['subject'] ?? ''));
            if ($case) {
                $subject = implode('-', array_filter([$case->short_code, match (true) {
                    $round instanceof CaseRound => "R{$round->round_no}",
                    $round instanceof Hearing => "H{$round->hearing_no}",
                    default => null,
                }, $subject ?: null]));
            }
            if ($subject === '') {
                throw new BusinessRuleException('Enter a subject with letters or numbers.', ['subject' => ['Enter a subject with letters or numbers.']]);
            }

            $folder = VaultName::folder($department->code, $type->code, $data['doc_date']);
            $copy = 1;
            do {
                $path = $folder.'/'.VaultName::file($department->code, $type->code, $data['doc_date'], $subject, $data['extension'], $copy++);
            } while (Document::whereRaw('lower(relative_path) = ?', [mb_strtolower($path)])->exists());

            $file = Document::create([
                'request_key' => $data['request_key'],
                'document_type_id' => $type->id,
                'subject' => trim((string) ($data['subject'] ?? '')) ?: $subject,
                'doc_date' => $data['doc_date'],
                'relative_path' => $path,
                'created_by' => $userId,
            ]);
            $this->addVersion($file, 1, $data['request_key'], $userId, ['changelog' => 'First version']);
            if ($round && isset($data['case']['annex_of'])) {
                $this->cases->addAnnexes($round, $data['case']['annex_of'], collect([$file]));
            } elseif ($case && isset($data['case']['order_id'])) {
                $this->hearings->linkOrderFile($case, $case->orders()->findOrFail($data['case']['order_id']), $file);
            } elseif ($case) {
                $this->cases->attach($case, $round, $file, $data['case']['label']);
            }
            Audit::log('file.reserved', "Reserved {$path}", $file);

            return $file;
        }, 3);
    }

    /**
     * Reserves the next number for changed content, or for a finished draft.
     *
     * @param  array{request_key: string, sha256: string, draft_id?: ?int, edited_here?: bool}  $data
     */
    public function reserveVersion(Document $file, array $data, int $userId, Device $device): Version
    {
        return DB::transaction(function () use ($file, $data, $userId, $device) {
            $file = $this->lock($file);
            if ($existing = $this->reservation($file, $data['request_key'], $userId)) {
                if ($existing->status !== Version::STORED) {
                    $existing->update(['expected_sha256' => $data['sha256']]);
                }

                return $existing;
            }

            $extra = ['expected_sha256' => $data['sha256'], 'device_id' => $device->id, 'edited_here' => $data['edited_here'] ?? true];
            if ($draftId = $data['draft_id'] ?? null) {
                $draft = $file->drafts()->whereKey($draftId)->where('status', Draft::OPEN)->first()
                    ?? throw new BusinessRuleException('This draft is no longer open.');
                $extra += ['draft_id' => $draft->id, 'based_on' => $draft->based_on];
            } else {
                $latest = $file->versions()->where('status', Version::STORED)->orderByDesc('version_no')->first();
                $elsewhere = $file->versions()->where('status', Version::RESERVED)->where('expected_sha256', $data['sha256'])
                    ->where('device_id', '!=', $device->id)->where('created_at', '>', now()->subMinutes(10))->exists();
                if ($latest?->sha256 === $data['sha256'] || $elsewhere) {
                    throw new StoredElsewhereException;
                }
            }

            return $this->addVersion($file, $this->nextNumber($file), $data['request_key'], $userId, $extra);
        }, 3);
    }

    /** Reserves a version that will hold the content of an older one (V6). */
    public function reserveRestore(Document $file, string $requestKey, int $from, int $userId, Device $device): Version
    {
        return DB::transaction(function () use ($file, $requestKey, $from, $userId, $device) {
            $file = $this->lock($file);
            if ($existing = $this->reservation($file, $requestKey, $userId)) {
                return $existing;
            }
            $source = $this->stored($file, $from);
            $version = $this->addVersion($file, $this->nextNumber($file), $requestKey, $userId, [
                'expected_sha256' => $source->sha256,
                'device_id' => $device->id,
                'restored_from' => $from,
                'changelog' => "Restored from {$from}",
            ]);
            Audit::log('file.restore', "Restoring version {$from} of {$file->relative_path}", $file);

            return $version;
        }, 3);
    }

    /** One open draft per file (V10). */
    public function startDraft(Document $file, string $requestKey, int $basedOn, int $userId, Device $device): Draft
    {
        return DB::transaction(function () use ($file, $requestKey, $basedOn, $userId, $device) {
            $file = $this->lock($file);
            if ($existing = Draft::where('request_key', $requestKey)->first()) {
                return $this->own($existing, $existing->user_id, $userId);
            }
            if ($open = $file->drafts()->with('user', 'device')->where('status', Draft::OPEN)->first()) {
                throw new BusinessRuleException("{$open->user->name} already has a draft of this file, on {$open->device->name}.");
            }
            $this->stored($file, $basedOn);
            $draft = $file->drafts()->create([
                'request_key' => $requestKey, 'based_on' => $basedOn, 'latest_version' => $file->current_version,
                'relative_path' => '', 'user_id' => $userId, 'device_id' => $device->id,
            ]);
            $draft->update(['relative_path' => VaultName::draft($file->relative_path, $basedOn, $draft->id)]);
            Audit::log('draft.started', "Started a draft of {$file->relative_path} from version {$basedOn}", $file);

            return $draft;
        }, 3);
    }

    /** The app has checked the copies on Samba. An expired reservation can still be confirmed. */
    public function confirm(Version $version, string $sha256, int $size): Version
    {
        return DB::transaction(function () use ($version, $sha256, $size) {
            $file = Document::whereKey($version->file_id)->lockForUpdate()->firstOrFail();
            $version = Version::whereKey($version->id)->lockForUpdate()->firstOrFail();
            if ($version->status === Version::STORED) {
                if ($version->sha256 !== $sha256 || $version->size !== $size) {
                    throw new BusinessRuleException('This version is already stored with different content.');
                }

                return $version;
            }
            if ($version->restored_from && $version->expected_sha256 !== $sha256) {
                throw new BusinessRuleException("This copy does not match version {$version->restored_from}.");
            }

            $version->update(['status' => Version::STORED, 'sha256' => $sha256, 'size' => $size, 'stored_at' => now()]);
            $file->update([
                'status' => in_array($file->status, [Document::RESERVED, Document::EXPIRED, Document::MISSING], true) ? Document::ACTIVE : $file->status,
                'current_version' => max($file->current_version, $version->version_no),
            ]);
            if ($file->final_version !== null && $version->version_no > $file->final_version) {
                $this->alertFinalChanged($file, $version);
            }
            if ($version->draft_id) {
                Draft::whereKey($version->draft_id)->update(['status' => Draft::FINISHED]);
            }
            Audit::log('version.stored', "Stored version {$version->version_no} of {$file->relative_path}", $file);

            return $version;
        }, 3);
    }

    /** Tells everyone, including whoever changed it (C2). */
    private function alertFinalChanged(Document $file, Version $version): void
    {
        $who = $version->edited_here ? "by {$version->creator->name}" : 'outside Fincubed Vault, so who did it is not known';
        $message = basename($file->relative_path)." is Final, but was changed {$who}. Version {$file->final_version} was the Final one. The change is version {$version->version_no}.";
        foreach (User::where('is_active', true)->pluck('id') as $userId) {
            Alert::create(['user_id' => $userId, 'file_id' => $file->id, 'message' => $message]);
        }
    }

    private function lock(Document $file): Document
    {
        $file = Document::whereKey($file->id)->lockForUpdate()->firstOrFail();
        if ($file->current_version === 0) {
            throw new BusinessRuleException('Version 1 of this file is not stored yet.');
        }

        return $file;
    }

    private function reservation(Document $file, string $requestKey, int $userId): ?Version
    {
        $existing = Version::where('request_key', $requestKey)->first();
        if ($existing && $existing->file_id !== $file->id) {
            throw new BusinessRuleException('This request key was already used for another file.');
        }

        return $existing ? $this->own($existing, $existing->created_by, $userId) : null;
    }

    private function stored(Document $file, int $number): Version
    {
        return $file->versions()->where('version_no', $number)->where('status', Version::STORED)->first()
            ?? throw new BusinessRuleException("Version {$number} is not stored.");
    }

    /** Expired reservations still count, so a number is never given out twice. */
    private function nextNumber(Document $file): int
    {
        return (int) $file->versions()->max('version_no') + 1;
    }

    private function addVersion(Document $file, int $number, string $requestKey, int $userId, array $extra = []): Version
    {
        return $file->versions()->create($extra + [
            'request_key' => $requestKey,
            'version_no' => $number,
            'relative_path' => VaultName::version($file->relative_path, $number),
            'created_by' => $userId,
        ]);
    }

    /**
     * @template T
     *
     * @param  T  $row
     * @return T
     */
    private function own(mixed $row, int $ownerId, int $userId): mixed
    {
        if ($ownerId !== $userId) {
            throw new BusinessRuleException('This request key belongs to another user.');
        }

        return $row;
    }
}
