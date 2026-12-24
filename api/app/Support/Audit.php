<?php

namespace App\Support;

use App\Models\AuditLog;
use Illuminate\Database\Eloquent\Model;

/** Adds rows to the audit log. Inside a transaction, the row is kept or undone with the change. */
final class Audit
{
    /** @param  array<string, mixed>  $details */
    public static function log(string $action, string $description, ?Model $subject = null, array $details = [], ?int $userId = null): void
    {
        $request = request();
        AuditLog::create([
            'user_id' => $userId ?? auth()->id(),
            'device_id' => $request->attributes->get('device')?->id,
            'action' => $action,
            'subject_type' => $subject ? class_basename($subject) : null,
            'subject_id' => $subject?->getKey(),
            'description' => mb_substr($description, 0, 255),
            'details' => $details ?: null,
            'ip' => $request->ip(),
        ]);
    }

    /** Saves the model and logs only what changed. */
    public static function update(Model $model, array $data, string $action, string $description): void
    {
        $model->fill($data);
        $details = [];
        foreach (array_keys($model->getDirty()) as $field) {
            if (! in_array($field, $model->getHidden(), true)) {
                $details[$field] = ['from' => $model->getOriginal($field), 'to' => $model->getAttribute($field)];
            }
        }
        if ($model->isDirty()) {
            $model->save();
            self::log($action, $description, $model, $details);
        }
    }
}
