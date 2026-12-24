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
        return ['size' => 'integer', 'stored_at' => 'datetime'];
    }

    public function fileName(): string
    {
        return substr((string) $this->backup_date, 0, 10).'_vault-db.sql.gz.enc';
    }

    public function localPath(): string
    {
        return storage_path('app/backups/'.$this->fileName());
    }

    /** @return array<string, mixed> */
    public function summary(): array
    {
        return [
            'id' => $this->id,
            'backup_date' => substr((string) $this->backup_date, 0, 10),
            'file_name' => $this->fileName(),
            'sha256' => $this->sha256,
            'size' => $this->size,
            'status' => $this->status,
            'stored_at' => $this->stored_at?->toIso8601String(),
        ];
    }
}
