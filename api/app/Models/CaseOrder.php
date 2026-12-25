<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;
use Illuminate\Database\Eloquent\Relations\HasOne;

/** An authority's order (the `orders` table). */
class CaseOrder extends Model
{
    public const RESULTS = ['for us', 'partly', 'against us', 'sent back'];

    public const STEPS = ['pay', 'appeal', 'close'];

    protected $table = 'orders';

    protected $guarded = ['id'];

    protected function casts(): array
    {
        return ['case_id' => 'integer', 'file_id' => 'integer', 'amount' => 'float'];
    }

    public function appeal(): HasOne
    {
        return $this->hasOne(CaseRecord::class, 'appealed_order_id');
    }
}
