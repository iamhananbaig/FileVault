<?php

namespace App\Support;

use Normalizer;

/** The naming rule: YYYY-MM-DD_DEPT_Type_Subject.ext in DEPT/Type/YYYY. */
final class VaultName
{
    private const MAX_PART = 80;

    /** Spaces and underscores become hyphens, and characters Windows forbids are removed. May return ''. */
    public static function clean(string $text): string
    {
        $text = Normalizer::normalize($text, Normalizer::FORM_C) ?: '';
        $text = preg_replace('/[\s_]+/u', '-', $text);
        $text = preg_replace('/[\p{C}<>:"\/\\\\|?*]+/u', '', $text);
        $text = preg_replace('/-{2,}/', '-', $text);

        return trim(mb_substr(trim($text, '-. '), 0, self::MAX_PART), '-. ');
    }

    public static function folder(string $departmentCode, string $typeCode, string $date): string
    {
        return "{$departmentCode}/{$typeCode}/".substr($date, 0, 4);
    }

    /** $copy is 1 for the first file with this name, then 2, 3… */
    public static function file(string $departmentCode, string $typeCode, string $date, string $subject, string $extension, int $copy = 1): string
    {
        return "{$date}_{$departmentCode}_{$typeCode}_{$subject}".($copy > 1 ? "-{$copy}" : '').".{$extension}";
    }

    /** Drafts sit in their own folder beside the main file, so nobody takes one for the real document. */
    public static function draft(string $relativePath, int $basedOn, int $draftId): string
    {
        $extension = pathinfo($relativePath, PATHINFO_EXTENSION);

        return sprintf('%s/_Drafts/%s_from-v%d_draft-%d.%s', dirname($relativePath), basename($relativePath, '.'.$extension), $basedOn, $draftId, $extension);
    }

    /** Same layout as the Windows app: _History/<file name with extension>/v0002.xlsx beside the main file. */
    public static function version(string $relativePath, int $number): string
    {
        return sprintf('%s/_History/%s/v%04d.%s', dirname($relativePath), basename($relativePath), $number, pathinfo($relativePath, PATHINFO_EXTENSION));
    }
}
