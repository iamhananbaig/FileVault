<?php

namespace App\Auth;

use App\Models\RefreshToken;
use App\Models\User;
use App\Support\Audit;
use Carbon\CarbonInterface;
use Firebase\JWT\JWT;
use Illuminate\Auth\AuthenticationException;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Str;

/**
 * Issues access tokens (JWT, short-lived) and refresh tokens (opaque, rotated).
 *
 * A session is a refresh-token *family*. Each refresh revokes the presented token and
 * issues the next one in the same family. If a token that was already rotated is
 * presented again, someone copied it: the whole family is revoked. The one exception is a reply
 * that got lost on the way, so that a bad connection does not sign people out.
 */
class TokenService
{
    /** New session for a user who just proved who they are. */
    public function startSession(User $user, ClientInfo $client): IssuedTokens
    {
        return $this->issue(
            $user,
            $client,
            (string) Str::uuid(),
            now(),
            now()->addDays(config('jwt.refresh_max_days')),
        )[0];
    }

    /** @throws AuthenticationException when the token is unknown, expired, revoked or reused */
    public function rotate(string $rawToken, ?string $userAgent, ?string $ip): IssuedTokens
    {
        $result = DB::transaction(function () use ($rawToken, $userAgent, $ip) {
            $current = RefreshToken::where('token_hash', hash('sha256', $rawToken))->lockForUpdate()->first();
            if (! $current) {
                return null;
            }
            $lost = $this->lostReply($current);
            if ($current->revoked_at && ! $lost) {
                if ($current->replaced_by_id) {
                    $this->revokeFamily($current->family_id);
                    Audit::log('auth.refresh-reuse', 'A refresh token was reused; the session was signed out', userId: $current->user_id);
                }

                return null;
            }
            if ($current->expires_at->isPast() || $current->family_expires_at->isPast()
                || ! $current->user->is_active || ! $current->device->is_active) {
                return null;
            }

            [$tokens, $next] = $this->issue(
                $current->user,
                new ClientInfo($current->device, $userAgent, $ip),
                $current->family_id,
                $current->session_started_at,
                $current->family_expires_at,
                $lost !== null,
            );
            $lost?->update(['revoked_at' => now(), 'replaced_by_id' => $next->id]);
            $current->update(['revoked_at' => now(), 'last_used_at' => now(), 'replaced_by_id' => $next->id]);

            return $tokens;
        });

        return $result ?? throw new AuthenticationException('Your session has expired. Please sign in again.');
    }

    /**
     * The token that replaced this one, if its reply seems to have been lost: it was given out in the last
     * 10 minutes and was never used. Allowed once an hour, so a copied token is still noticed.
     */
    private function lostReply(RefreshToken $current): ?RefreshToken
    {
        if (! $current->replaced_by_id || $current->revoked_at?->lt(now()->subMinutes(10))
            || RefreshToken::where('family_id', $current->family_id)->where('is_retry', true)->where('created_at', '>', now()->subHour())->exists()) {
            return null;
        }

        return RefreshToken::whereKey($current->replaced_by_id)->whereNull('revoked_at')->lockForUpdate()->first();
    }

    public function revokeFamily(string $familyId): void
    {
        RefreshToken::where('family_id', $familyId)->whereNull('revoked_at')->update(['revoked_at' => now()]);
    }

    /** @return array{0: IssuedTokens, 1: RefreshToken} */
    private function issue(User $user, ClientInfo $client, string $familyId, CarbonInterface $startedAt, CarbonInterface $familyExpiresAt, bool $isRetry = false): array
    {
        $refreshToken = rtrim(strtr(base64_encode(random_bytes(32)), '+/', '-_'), '=');
        $sliding = now()->addDays(config('jwt.refresh_ttl_days'));
        $expiresAt = $sliding->lt($familyExpiresAt) ? $sliding : $familyExpiresAt;

        $row = RefreshToken::create([
            'user_id' => $user->id,
            'device_id' => $client->device->id,
            'family_id' => $familyId,
            'token_hash' => hash('sha256', $refreshToken),
            'user_agent' => $client->userAgent ? mb_substr($client->userAgent, 0, 255) : null,
            'ip' => $client->ip,
            'session_started_at' => $startedAt,
            'last_used_at' => now(),
            'expires_at' => $expiresAt,
            'family_expires_at' => $familyExpiresAt,
            'is_retry' => $isRetry,
        ]);

        $ttl = config('jwt.access_ttl');
        $accessToken = JWT::encode([
            'sub' => $user->id,
            'tv' => $user->token_version,
            'sid' => $familyId,
            'did' => $client->device->id,
            'iat' => time(),
            'exp' => time() + $ttl,
        ], config('jwt.secret'), 'HS256');

        return [new IssuedTokens($accessToken, $ttl, $refreshToken, $expiresAt, $familyId), $row];
    }
}
