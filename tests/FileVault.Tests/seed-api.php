<?php

// Prepares a throwaway SQLite database for the end-to-end tests. Refuses to touch anything else.
[, $api, $publicKey] = $argv;
require "$api/vendor/autoload.php";
$app = require "$api/bootstrap/app.php";
$app->make(Illuminate\Contracts\Console\Kernel::class)->bootstrap();
if (config('database.default') !== 'sqlite' || ! str_contains(config('database.connections.sqlite.database'), '_Tests')) {
    fwrite(STDERR, "Refused: this is not a test database.\n");
    exit(1);
}
Illuminate\Support\Facades\Artisan::call('migrate', ['--force' => true]);
App\Models\User::create(['name' => 'Test Admin', 'email' => 'admin@test.local', 'password' => 'password12', 'role_id' => App\Models\Role::admin()->id, 'password_changed_at' => now()]);
App\Models\Department::create(['code' => 'TAX', 'name' => 'Tax'])->types()->createMany(array_map(fn ($name) => ['code' => $name, 'name' => $name], ['Reply', 'Notice', 'Working', 'Proof']));
echo 'ready';
