<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

class Backup extends Model
{
    public const CREATED = 'created';

    public const STORED = 'stored';

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['size' => 'integer', 'is_manual' => 'boolean', 'stored_at' => 'datetime'];
    }

    /** The time keeps names apart, also from backups that a restored database no longer knows. */
    public static function newName(bool $isManual): string
    {
        $at = now();
        do {
            $name = $at->format('Y-m-d_His').($isManual ? '_manual' : '').'_vault-db.sql.gz.enc';
            $at = $at->addSecond(); // Two can be made within one second.
        } while (self::where('file_name', $name)->exists());

        return $name;
    }

    public function localPath(): string
    {
        return storage_path('app/backups/'.$this->file_name);
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return [
            'id' => $this->id,
            'is_manual' => $this->is_manual,
            'backup_date' => substr((string) $this->backup_date, 0, 10),
            'file_name' => $this->file_name,
            'sha256' => $this->sha256,
            'size' => $this->size,
            'status' => $this->status,
            'stored_at' => $this->stored_at?->toIso8601String(),
        ];
    }
}
