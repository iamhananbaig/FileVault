<?php

use App\Models\User;

return [
    'defaults' => ['guard' => 'api', 'passwords' => 'users'],

    'guards' => [
        // Bearer JWT access tokens — see App\Auth\JwtGuard (registered in AppServiceProvider).
        'api' => ['driver' => 'jwt', 'provider' => 'users'],
    ],

    'providers' => [
        'users' => ['driver' => 'eloquent', 'model' => User::class],
    ],
];
