<?php

namespace Tests\Feature;

use App\Support\BackupCrypt;
use App\Support\DatabaseBackup;
use Illuminate\Http\UploadedFile;
use Illuminate\Support\Facades\DB;
use PDO;
use RuntimeException;
use Tests\TestCase;

class BackupTest extends TestCase
{
    private array $keys;

    private string $dir;

    protected function setUp(): void
    {
        parent::setUp();
        $this->keys = BackupCrypt::newKeys();
        config(['vault.backup_public_key' => $this->keys['public']]);
        $this->dir = sys_get_temp_dir().'/vault-test-'.bin2hex(random_bytes(6));
        mkdir($this->dir);
        mkdir($this->dir.'/framework');
        mkdir($this->dir.'/app');
        $this->app->useStoragePath($this->dir);
    }

    private function choosePc(string $device = self::PC1): void
    {
        $id = DB::table('devices')->where('uuid', $device)->value('id');
        $this->as()->patchJson('/api/v1/settings', ['backup_device_id' => $id])->assertOk()->assertJsonPath('backup_time', '22:00');
    }

    private function make()
    {
        return $this->as()->postJson('/api/v1/backups', ['backup_date' => now()->toDateString()]);
    }

    public function test_a_backup_can_be_made_carried_opened_and_loaded(): void
    {
        $this->choosePc();
        $this->reserve(['subject' => "It's a \"test\"\nنوٹس"])->assertCreated();
        $backup = $this->make()->assertCreated();
        $this->assertMatchesRegularExpression('/^'.now()->toDateString().'_\d{6}_vault-db\.sql\.gz\.enc$/', $backup->json('file_name'));

        $id = $backup->json('id');
        $encrypted = "{$this->dir}/copy.enc";
        file_put_contents($encrypted, $this->as()->get("/api/v1/backups/{$id}/file")->assertOk()->streamedContent());
        $this->assertSame($backup->json('sha256'), hash_file('sha256', $encrypted));
        $this->assertStringNotContainsString('admin@test.local', file_get_contents($encrypted));

        $this->as()->postJson("/api/v1/backups/{$id}/confirm", ['sha256' => str_repeat('0', 64)])->assertUnprocessable();
        $this->as()->getJson('/api/v1/settings')->assertJsonPath('last_backup_at', null);
        $this->as()->postJson("/api/v1/backups/{$id}/confirm", ['sha256' => $backup->json('sha256')])->assertOk();
        $this->assertNotNull($this->as()->getJson('/api/v1/settings')->json('last_backup_at'));

        BackupCrypt::decrypt($encrypted, "{$this->dir}/copy.sql.gz", $this->keys['secret']);
        $sql = gzdecode(file_get_contents("{$this->dir}/copy.sql.gz"));
        $this->assertStringEndsWith(DatabaseBackup::LAST_LINE."\n", $sql);
        if (DB::getDriverName() === 'sqlite') {
            $copy = new PDO('sqlite::memory:');
            $copy->exec($sql);
            $this->assertSame("It's a \"test\"\nنوٹس", $copy->query('select subject from files')->fetchColumn());
        }
    }

    /** Makes a manual backup and returns the downloaded file. */
    private function manual(): string
    {
        $backup = $this->as()->postJson('/api/v1/backups', ['manual' => true])->assertCreated();
        $path = "{$this->dir}/{$backup->json('file_name')}";
        file_put_contents($path, $this->as()->get("/api/v1/backups/{$backup->json('id')}/file")->assertOk()->streamedContent());
        $this->as()->postJson("/api/v1/backups/{$backup->json('id')}/confirm", ['sha256' => $backup->json('sha256')])->assertOk();

        return $path;
    }

    private function restore(string $path, array $data = [], ?string $token = null)
    {
        return $this->as($token)->post('/api/v1/backups/restore', $data + [
            'backup' => new UploadedFile($path, basename($path), null, null, true), 'secret_key' => $this->keys['secret'], 'password' => 'password12',
        ], ['Accept' => 'application/json']);
    }

    public function test_any_pc_can_make_manual_backups_when_the_role_allows_it(): void
    {
        $this->manual();
        $this->manual(); // In the same second.
        $this->assertDatabaseCount('backups', 2);
        $this->choosePc();
        $this->make()->assertCreated(); // The nightly one is still made.
        $this->makeUser('s@test.local');
        $staff = $this->login('s@test.local', self::PC2)->json('access_token');
        $this->as($staff)->postJson('/api/v1/backups', ['manual' => true])->assertForbidden();
        $this->restore($this->manualAgain(), token: $staff)->assertForbidden();
    }

    private function manualAgain(): string
    {
        $this->travel(1)->minutes();

        return $this->manual();
    }

    public function test_restoring_brings_everything_back_and_signs_everyone_out(): void
    {
        $this->reserve(['subject' => "It's a \"test\"; \\ 100%\nنوٹس"])->assertCreated();
        $path = $this->manual();
        $this->reserve(['subject' => 'Added later'])->assertCreated();
        $this->makeUser('later@test.local');
        $old = $this->token;
        $refresh = $this->login('admin@test.local')->json('refresh_token');
        DB::commit(); // As in real use: dropping tables cannot be part of a transaction.

        $this->restore($path)->assertNoContent();
        $this->assertSame(["It's a \"test\"; \\ 100%\nنوٹس"], DB::table('files')->pluck('subject')->all());
        $this->assertSame(['admin@test.local'], DB::table('users')->pluck('email')->all());
        $this->assertStringContainsString(basename($path), DB::table('audit_log')->where('action', 'backup.restored')->value('description'));
        $this->as($old)->getJson('/api/v1/auth/me')->assertUnauthorized();
        $this->postJson('/api/v1/auth/refresh', ['refresh_token' => $refresh])->assertUnauthorized();
        $this->token = $this->login('admin@test.local')->json('access_token');
        $this->reserve(['subject' => 'Works again'])->assertCreated();
        $this->assertFalse(app()->isDownForMaintenance());
    }

    public function test_a_restore_that_cannot_work_changes_nothing(): void
    {
        $this->reserve(['subject' => 'Keep me'])->assertCreated();
        $path = $this->manual();
        $this->reserve(['subject' => 'And me'])->assertCreated();
        $this->restore($path, ['check_only' => '1'])->assertNoContent();
        $this->assertDatabaseHas('files', ['subject' => 'And me']);
        $this->restore($path, ['password' => 'wrong'])->assertJsonValidationErrors('password');
        $this->restore($path, ['secret_key' => BackupCrypt::newKeys()['secret']])->assertUnprocessable();
        $this->restore($path, ['secret_key' => 'nonsense'])->assertUnprocessable();

        // Opens with the key, but was cut short, is from a newer server, or breaks half way through.
        BackupCrypt::decrypt($path, "{$this->dir}/good", $this->keys['secret']);
        $sql = gzdecode(file_get_contents("{$this->dir}/good"));
        $bad = [
            'not a complete' => str_replace(DatabaseBackup::LAST_LINE, '', $sql),
            'newer version' => str_replace('_create_vault_tables', '_from_the_future', $sql),
            'put back' => str_replace(DatabaseBackup::LAST_LINE, "THIS IS NOT SQL;\n".DatabaseBackup::LAST_LINE, $sql),
        ];
        DB::commit();
        $this->travel(2)->minutes(); // Past the limit on tries.
        foreach ($bad as $why => $text) {
            file_put_contents("{$this->dir}/bad", gzencode($text));
            BackupCrypt::encrypt("{$this->dir}/bad", "{$this->dir}/bad.enc", $this->keys['public']);
            $this->assertStringContainsString($why, $this->restore("{$this->dir}/bad.enc")->assertUnprocessable()->json('message'));
            $this->assertSame(['Keep me', 'And me'], DB::table('files')->orderBy('id')->pluck('subject')->all());
            $this->as()->getJson('/api/v1/auth/me')->assertOk(); // Still signed in.
        }
        $this->assertSame([], glob($this->dir.'/app/tmp/*'));
    }

    public function test_only_the_chosen_pc_can_make_a_backup(): void
    {
        $this->make()->assertForbidden();
        $this->login('admin@test.local', self::PC2);
        $this->choosePc(self::PC2);
        $this->make()->assertForbidden();
        $this->choosePc();
        $this->make()->assertCreated();
    }

    public function test_asking_again_returns_the_same_backup(): void
    {
        $this->choosePc();
        $first = $this->make()->assertCreated();
        $this->make()->assertOk()->assertJsonPath('sha256', $first->json('sha256'));
    }

    public function test_refuses_without_a_key(): void
    {
        config(['vault.backup_public_key' => null]);
        $this->choosePc();
        $this->make()->assertUnprocessable();
    }

    public function test_a_damaged_cut_or_wrongly_opened_backup_is_refused(): void
    {
        $plain = random_bytes(200_000);
        file_put_contents("{$this->dir}/plain", $plain);
        BackupCrypt::encrypt("{$this->dir}/plain", "{$this->dir}/enc", $this->keys['public']);
        BackupCrypt::decrypt("{$this->dir}/enc", "{$this->dir}/out", $this->keys['secret']);
        $this->assertSame($plain, file_get_contents("{$this->dir}/out"));

        $good = file_get_contents("{$this->dir}/enc");
        $damaged = $good;
        $damaged[100_000] = chr(ord($damaged[100_000]) ^ 1);
        $cases = ['damaged' => [$damaged, $this->keys['secret']], 'cut' => [substr($good, 0, 65536 * 2), $this->keys['secret']], 'wrong key' => [$good, BackupCrypt::newKeys()['secret']]];
        foreach ($cases as $name => [$content, $key]) {
            file_put_contents("{$this->dir}/bad", $content);
            try {
                BackupCrypt::decrypt("{$this->dir}/bad", "{$this->dir}/{$name}", $key);
                $this->fail("Opened a {$name} backup.");
            } catch (RuntimeException $e) {
                $this->assertNotSame('', $e->getMessage());
            }
        }
    }
}
