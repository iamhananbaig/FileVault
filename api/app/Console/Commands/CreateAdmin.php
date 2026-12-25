<?php

namespace App\Console\Commands;

use App\Models\Role;
use App\Models\User;
use App\Support\Audit;
use Illuminate\Console\Command;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Validator;
use Illuminate\Validation\Rules\Password;

/** The first admin on a new server, or a way back in when locked out. The password is typed at the prompt. */
class CreateAdmin extends Command
{
    protected $signature = 'app:create-admin {email} {--name=}';

    protected $description = 'Add an admin, or reset an existing account to an active admin';

    public function handle(): int
    {
        $email = strtolower(trim((string) $this->argument('email')));
        $password = (string) $this->secret('Password (at least 10 characters, with letters and numbers)');
        $validator = Validator::make(compact('email', 'password'), [
            'email' => ['required', 'email', 'max:191'],
            'password' => ['required', 'max:255', Password::min(10)->letters()->numbers()],
        ]);
        if ($validator->fails()) {
            array_map($this->error(...), $validator->errors()->all());

            return self::FAILURE;
        }

        DB::transaction(function () use ($email, $password) {
            $user = User::firstOrNew(['email' => $email]);
            $existed = $user->exists;
            $user->fill([
                'name' => $this->option('name') ?: ($user->name ?: $email),
                'password' => $password,
                'password_changed_at' => now(),
                'role_id' => Role::admin()->id,
                'is_active' => true,
            ])->save();
            if ($existed) {
                $user->signOutEverywhere();
            }
            Audit::log('user.admin-set', ($existed ? 'Reset' : 'Added')." admin {$email} from the server console", $user);
        });
        $this->info("{$email} is an active admin.");

        return self::SUCCESS;
    }
}
