<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use LogicException;

/** Rows are only ever added. Written by App\Support\Audit. */
class AuditLog extends Model
{
    public const UPDATED_AT = null;

    protected $table = 'audit_log';

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['details' => 'array'];
    }

    protected static function booted(): void
    {
        static::updating(fn () => throw new LogicException('The audit log cannot be changed.'));
        static::deleting(fn () => throw new LogicException('The audit log cannot be changed.'));
    }
}
