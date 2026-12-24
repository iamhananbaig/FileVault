<?php

namespace App\Http\Controllers\Api;

use App\Auth\ClientInfo;
use App\Auth\IssuedTokens;
use App\Auth\TokenService;
use App\Http\Controllers\Controller;
use App\Models\Device;
use App\Models\User;
use App\Support\Audit;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Hash;
use Illuminate\Validation\Rules\Password;
use Illuminate\Validation\ValidationException;

class AuthController extends Controller
{
    public function __construct(private readonly TokenService $tokens) {}

    public function login(Request $request): JsonResponse
    {
        $data = $request->validate([
            'email' => ['required', 'email', 'max:191'],
            'password' => ['required', 'string', 'max:255'],
            'device_id' => ['required', 'uuid'],
            'device_name' => ['required', 'string', 'max:100'],
            'app_version' => ['nullable', 'string', 'max:20'],
        ]);
        $email = strtolower(trim($data['email']));
        $user = User::where('email', $email)->first();

        if (! $user || ! Hash::check($data['password'], $user->password)) {
            Audit::log('auth.failed', "Failed sign-in for {$email}");
            throw ValidationException::withMessages(['email' => 'The email or password is not correct.']);
        }
        if (! $user->is_active) {
            return response()->json(['message' => 'Your account has been switched off.', 'code' => 'user_disabled'], 403);
        }
        $device = Device::firstOrNew(['uuid' => strtolower($data['device_id'])]);
        if (! $device->is_active) {
            return response()->json(['message' => 'This PC has been blocked. Ask an admin.', 'code' => 'device_blocked'], 403);
        }

        $tokens = DB::transaction(function () use ($request, $data, $user, $device) {
            $device->fill([
                'name' => $data['device_name'],
                'app_version' => $data['app_version'] ?? $device->app_version,
                'last_user_id' => $user->id,
                'last_seen_at' => now(),
                'last_ip' => $request->ip(),
            ])->save();
            $user->forceFill(['last_login_at' => now()])->save();
            $request->attributes->set('device', $device);
            Audit::log('auth.login', "{$user->name} signed in on {$device->name}", $device, userId: $user->id);

            return $this->tokens->startSession($user, new ClientInfo($device, $request->userAgent(), $request->ip()));
        });

        return $this->tokenResponse($tokens, $user, $device);
    }

    /** The refresh token changes each time. Using an old one again signs the whole session out. */
    public function refresh(Request $request): JsonResponse
    {
        $data = $request->validate(['refresh_token' => ['required', 'string', 'max:255']]);

        return $this->tokenResponse($this->tokens->rotate($data['refresh_token'], $request->userAgent(), $request->ip()));
    }

    public function logout(Request $request): JsonResponse
    {
        if ($session = $request->attributes->get('session_id')) {
            $this->tokens->revokeFamily($session);
        }
        Audit::log('auth.logout', "{$request->user()->name} signed out");

        return response()->json(null, 204);
    }

    public function me(Request $request): array
    {
        return $request->user()->summary();
    }

    /** Signs out every session. This one gets new tokens. */
    public function changePassword(Request $request): JsonResponse
    {
        $data = $request->validate([
            'current_password' => ['required', 'string'],
            'password' => ['required', 'string', 'max:255', 'confirmed', 'different:current_password', Password::min(10)->letters()->numbers()],
        ]);
        $user = $request->user();
        if (! Hash::check($data['current_password'], $user->password)) {
            throw ValidationException::withMessages(['current_password' => 'The current password is not correct.']);
        }

        $device = $request->attributes->get('device');
        $tokens = DB::transaction(function () use ($request, $user, $device, $data) {
            $user->update(['password' => $data['password'], 'password_changed_at' => now()]);
            $user->signOutEverywhere();
            Audit::log('auth.password-changed', "{$user->name} changed their password", $user);

            return $this->tokens->startSession($user->refresh(), new ClientInfo($device, $request->userAgent(), $request->ip()));
        });

        return $this->tokenResponse($tokens, $user, $device);
    }

    private function tokenResponse(IssuedTokens $tokens, ?User $user = null, ?Device $device = null): JsonResponse
    {
        return response()->json([
            'access_token' => $tokens->accessToken,
            'token_type' => 'Bearer',
            'expires_in' => $tokens->expiresIn,
            'refresh_token' => $tokens->refreshToken,
            'refresh_expires_at' => $tokens->refreshExpiresAt->toIso8601String(),
            ...($user ? ['user' => $user->summary()] : []),
            ...($device ? ['device_id' => $device->id] : []),
        ]);
    }
}
