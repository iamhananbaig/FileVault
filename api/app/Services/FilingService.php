<?php

namespace App\Services;

use App\Exceptions\BusinessRuleException;
use App\Models\Department;
use App\Models\Document;
use App\Models\DocumentType;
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
                return $this->own($existing, $userId);
            }
            if (! $department->is_active || ! $type->is_active) {
                throw new BusinessRuleException('This department or type is switched off.');
            }
            $subject = VaultName::clean($data['subject']);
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
                'subject' => trim($data['subject']),
                'doc_date' => $data['doc_date'],
                'relative_path' => $path,
                'created_by' => $userId,
            ]);
            $this->addVersion($file, 1, $data['request_key'], $userId, 'First version');
            Audit::log('file.reserved', "Reserved {$path}", $file);

            return $file;
        }, 3);
    }

    public function reserveVersion(Document $file, string $requestKey, int $userId): Version
    {
        return DB::transaction(function () use ($file, $requestKey, $userId) {
            $file = Document::whereKey($file->id)->lockForUpdate()->firstOrFail();
            if ($existing = Version::where('request_key', $requestKey)->first()) {
                if ($existing->file_id !== $file->id) {
                    throw new BusinessRuleException('This request key was already used for another file.');
                }

                return $this->own($existing, $userId);
            }
            if ($file->current_version === 0) {
                throw new BusinessRuleException('Version 1 of this file is not stored yet.');
            }

            // Expired reservations still count, so a number is never given out twice.
            return $this->addVersion($file, (int) $file->versions()->max('version_no') + 1, $requestKey, $userId);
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

            $version->update(['status' => Version::STORED, 'sha256' => $sha256, 'size' => $size, 'stored_at' => now()]);
            $file->update([
                'status' => in_array($file->status, [Document::RESERVED, Document::EXPIRED], true) ? Document::ACTIVE : $file->status,
                'current_version' => max($file->current_version, $version->version_no),
            ]);
            Audit::log('version.stored', "Stored version {$version->version_no} of {$file->relative_path}", $file);

            return $version;
        }, 3);
    }

    private function addVersion(Document $file, int $number, string $requestKey, int $userId, ?string $changelog = null): Version
    {
        return $file->versions()->create([
            'request_key' => $requestKey,
            'version_no' => $number,
            'relative_path' => VaultName::version($file->relative_path, $number),
            'changelog' => $changelog,
            'created_by' => $userId,
        ]);
    }

    /**
     * @template T of Document|Version
     *
     * @param  T  $row
     * @return T
     */
    private function own(Document|Version $row, int $userId): Document|Version
    {
        if ($row->created_by !== $userId) {
            throw new BusinessRuleException('This request key belongs to another user.');
        }

        return $row;
    }
}
