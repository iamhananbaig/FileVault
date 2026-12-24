<?php

namespace App\Http\Middleware;

use Closure;
use Illuminate\Http\Request;
use Symfony\Component\HttpFoundation\Response;

/** A user with a temporary password can only set their own. */
class RequirePasswordChange
{
    public function handle(Request $request, Closure $next): Response
    {
        if ($request->user()->password_changed_at === null) {
            return response()->json(['message' => 'Set a new password before continuing.', 'code' => 'password_change_required'], 403);
        }

        return $next($request);
    }
}
