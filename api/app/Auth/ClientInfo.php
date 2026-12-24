<?php

namespace App\Auth;

use App\Models\Device;

/** The PC asking for tokens. */
final readonly class ClientInfo
{
    public function __construct(
        public Device $device,
        public ?string $userAgent,
        public ?string $ip,
    ) {}
}
