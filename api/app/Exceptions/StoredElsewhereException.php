<?php

namespace App\Exceptions;

use Exception;
use Illuminate\Http\JsonResponse;

/** Another PC has stored this same content, or is storing it now. The app tries again shortly and then finds it. */
class StoredElsewhereException extends Exception
{
    public function render(): JsonResponse
    {
        return response()->json(['message' => 'Another PC is storing this version.', 'code' => 'stored_elsewhere'], 409);
    }
}
