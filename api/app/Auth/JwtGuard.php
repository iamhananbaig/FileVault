<?php

namespace App\Auth;

use App\Models\Device;
use App\Models\User;
use Firebase\JWT\JWT;
use Firebase\JWT\Key;
use Illuminate\Http\Request;
use Throwable;

/**
 * The `jwt` guard (registered in AppServiceProvider with Auth::viaRequest).
 *
 * The user and device are reloaded on every request, and a token whose `tv` no longer matches
 * users.token_version is rejected. Disabling a user or device therefore works at once, without
 * waiting for the access token to expire.
 */
class JwtGuard
{
    public function __invoke(Request $request): ?User
    {
        $token = $request->bearerToken();
        if (! $token) {
            return null;
        }

        try {
            $claims = JWT::decode($token, new Key(config('jwt.secret'), 'HS256'));
        } catch (Throwable) {
            return null;
        }

        $user = User::find($claims->sub ?? 0);
        if (! $user || ! $user->is_active || $user->token_version !== ($claims->tv ?? -1)) {
            return null;
        }
        $device = Device::find($claims->did ?? 0);
        if (! $device || ! $device->is_active) {
            return null;
        }
        if (! $device->last_seen_at || $device->last_seen_at->lt(now()->subMinute())) {
            $device->forceFill(['last_seen_at' => now(), 'last_ip' => $request->ip()])->saveQuietly();
        }

        $request->attributes->set('session_id', $claims->sid ?? null);
        $request->attributes->set('device', $device);

        return $user;
    }
}
