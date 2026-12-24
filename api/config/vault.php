<?php

return [
    /** File types that can be filed (F1). */
    'extensions' => ['xlsx', 'xls', 'xlsm', 'docx', 'pdf'],

    /** Days before an unconfirmed name or version number is marked expired. Its number is never given out again. */
    'reservation_days' => (int) env('RESERVATION_DAYS', 7),

    /**
     * Public half of the backup key (base64). The secret half must never be on this server or on Samba.
     * Make a pair with: php artisan backup:keygen
     */
    'backup_public_key' => env('BACKUP_PUBLIC_KEY'),
];
