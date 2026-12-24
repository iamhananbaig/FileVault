<?php

namespace App\Providers;

use App\Auth\JwtGuard;
use Illuminate\Cache\RateLimiting\Limit;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\Auth;
use Illuminate\Support\Facades\RateLimiter;
use Illuminate\Support\ServiceProvider;

class AppServiceProvider extends ServiceProvider
{
    public function boot(): void
    {
        // Bearer JWT access tokens (config/auth.php → guards.api).
        Auth::viaRequest('jwt', new JwtGuard);

        // By email as well as address, because both users share the office's address.
        RateLimiter::for('login', fn (Request $request) => [
            Limit::perMinute(10)->by('email:'.strtolower((string) $request->input('email')).'|'.$request->ip()),
            Limit::perMinute(30)->by('ip:'.$request->ip()),
        ]);
        RateLimiter::for('refresh', fn (Request $request) => Limit::perMinute(60)->by($request->ip()));
    }
}
