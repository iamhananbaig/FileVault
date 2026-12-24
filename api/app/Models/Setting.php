<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

class Setting extends Model
{
    public const DEFAULTS = ['backup_device_id' => null, 'backup_time' => '22:00'];

    protected $primaryKey = 'key';

    protected $keyType = 'string';

    public $incrementing = false;

    protected $guarded = [];

    protected function casts(): array
    {
        return ['value' => 'json'];
    }

    /** @return array{backup_device_id: ?int, backup_time: string} */
    public static function values(): array
    {
        return array_merge(self::DEFAULTS, self::all()->pluck('value', 'key')->intersectByKeys(self::DEFAULTS)->all());
    }
}
