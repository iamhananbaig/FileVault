<?php

namespace Tests\Unit;

use App\Support\VaultName;
use PHPUnit\Framework\Attributes\DataProvider;
use PHPUnit\Framework\TestCase;

class VaultNameTest extends TestCase
{
    #[DataProvider('subjects')]
    public function test_cleans_subjects(string $from, string $to): void
    {
        $this->assertSame($to, VaultName::clean($from));
    }

    public static function subjects(): array
    {
        return [
            ['PRA Notice', 'PRA-Notice'],
            ['  a   b_c -- d ', 'a-b-c-d'],
            ['Q1/Q2: "draft" <v2>?*|\\', 'Q1Q2-draft-v2'],
            ['..\\..\\evil', 'evil'],
            ['ends with dot.', 'ends-with-dot'],
            ["tab\there\0", 'tab-here'],
            ['نوٹس ٹیکس', 'نوٹس-ٹیکس'],
            ['???', ''],
            [str_repeat('a', 79).' b', str_repeat('a', 79)],
        ];
    }

    public function test_history_sits_beside_the_main_file(): void
    {
        $this->assertSame('TAX/Reply/2026/_History/a.xlsx/v0002.xlsx', VaultName::version('TAX/Reply/2026/a.xlsx', 2));
    }
}
