<?php

namespace App\Support;

use RuntimeException;

/**
 * Encrypts a file so that only the holder of the secret key can open it. This server has just the
 * public key, so it cannot read its own backups.
 *
 * Layout: magic · file key sealed to the public key · stream header · encrypted chunks.
 */
final class BackupCrypt
{
    private const MAGIC = 'FVBACK01';

    private const CHUNK = 65536;

    private const SEALED = SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_KEYBYTES + SODIUM_CRYPTO_BOX_SEALBYTES;

    /** @return array{public: string, secret: string} base64 */
    public static function newKeys(): array
    {
        $pair = sodium_crypto_box_keypair();

        return ['public' => base64_encode(sodium_crypto_box_publickey($pair)), 'secret' => base64_encode(sodium_crypto_box_secretkey($pair))];
    }

    public static function encrypt(string $from, string $to, string $publicKey): void
    {
        $key = sodium_crypto_secretstream_xchacha20poly1305_keygen();
        [$state, $header] = sodium_crypto_secretstream_xchacha20poly1305_init_push($key);
        $in = self::open($from, 'rb');
        $out = self::open($to, 'wb');
        self::write($out, self::MAGIC.sodium_crypto_box_seal($key, self::key($publicKey)).$header);
        $chunk = (string) fread($in, self::CHUNK);
        do {
            $next = (string) fread($in, self::CHUNK);
            $tag = $next === '' ? SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_TAG_FINAL : SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_TAG_MESSAGE;
            self::write($out, sodium_crypto_secretstream_xchacha20poly1305_push($state, $chunk, '', $tag));
            $chunk = $next;
        } while ($chunk !== '');
        fclose($in);
        if (! fclose($out)) {
            throw new RuntimeException("Cannot finish writing {$to}.");
        }
    }

    /** Throws if the key is wrong, or the file was changed or cut short. */
    public static function decrypt(string $from, string $to, string $secretKey): void
    {
        $secret = self::key($secretKey);
        $pair = sodium_crypto_box_keypair_from_secretkey_and_publickey($secret, sodium_crypto_box_publickey_from_secretkey($secret));
        $in = self::open($from, 'rb');
        if (fread($in, strlen(self::MAGIC)) !== self::MAGIC) {
            throw new RuntimeException('This is not a Fincubed Vault backup.');
        }
        $key = sodium_crypto_box_seal_open((string) fread($in, self::SEALED), $pair);
        if ($key === false) {
            throw new RuntimeException('This key does not open this backup.');
        }
        $state = sodium_crypto_secretstream_xchacha20poly1305_init_pull((string) fread($in, SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_HEADERBYTES), $key);
        $out = self::open($to, 'xb');
        $final = false;
        while (! $final) {
            $part = sodium_crypto_secretstream_xchacha20poly1305_pull($state, (string) fread($in, self::CHUNK + SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_ABYTES));
            if ($part === false) {
                throw new RuntimeException('The backup is damaged or incomplete.');
            }
            self::write($out, $part[0]);
            $final = $part[1] === SODIUM_CRYPTO_SECRETSTREAM_XCHACHA20POLY1305_TAG_FINAL;
        }
        fclose($in);
        fclose($out);
    }

    private static function key(string $base64): string
    {
        $key = base64_decode($base64, true);
        if ($key === false || strlen($key) !== SODIUM_CRYPTO_BOX_PUBLICKEYBYTES) {
            throw new RuntimeException('The backup key is not valid.');
        }

        return $key;
    }

    /** @return resource */
    private static function open(string $path, string $mode)
    {
        return @fopen($path, $mode) ?: throw new RuntimeException("Cannot open {$path}.");
    }

    /** @param  resource  $file */
    private static function write($file, string $data): void
    {
        if (fwrite($file, $data) !== strlen($data)) {
            throw new RuntimeException('Cannot write the file. The disk may be full.');
        }
    }
}
