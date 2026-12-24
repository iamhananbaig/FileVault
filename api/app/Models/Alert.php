<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

/** A message for one user, shown until they have seen it. */
class Alert extends Model
{
    public const UPDATED_AT = null;

    protected $guarded = ['id'];
}
