<?php

namespace Tests\Feature;

use App\Support\BackupCrypt;
use App\Support\DatabaseBackup;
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
        $this->assertSame(now()->toDateString().'_vault-db.sql.gz.enc', $backup->json('file_name'));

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
