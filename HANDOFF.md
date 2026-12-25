# Hand-off

**Status: DONE** (phases 1 to 5, roles, new screens, MySQL on this PC)

On 2026-12-25 the user went to sleep and said: keep working, don't wait for input, watch token usage, write a hand-off before running out, and continue after the limit resets.

## Done

- Phase 1 `197aceb`, phase 2 `809e8a9`, phase 3 `c3109fb`. 
- Phase 4, daily use: committed after phase 3. Every test passed. Outlook drag was tested with stand-in data only, never with real Outlook.

- Phase 5, cases, with roles and permissions, and the new screens with light and dark mode. The UI UX and superpowers skills are installed.
- MySQL 8.0 on this PC: databases `filevault` and `filevault_test`, settings in `api/.env` (git-ignored). Every API test passed on it.

- Checked on MySQL: 240 requests from four servers at once gave no repeated name, file or round number.
- The real app was run against the real API on MySQL: sign-in, forced new password, department and types, filing a workbook, and version 2 after an edit in Excel.

- Phase 7, hearings, orders, appeals and stays, and annexes in batch. The spec's three phase 7 tests are in `HearingTest.php`, and `ScreenTests` goes through them on the screens.

## Review of 2026-12-25

All 12 findings are fixed, each with a test except the speed test switch and the time that Quit takes. Rules to keep:

- An edit closed while the server is away is copied to `Queue\Held` and becomes a version later (`Versioner.SendHeldAsync`).
- News in a closed case reopens it (`CaseService::happened`). Lock a case only through `CaseService::lock`, which also locks the cases it came from.
- Someone with cases or due dates cannot be switched off without naming who takes over.
- The speed tests run only with `--speed-test`.

## Run it on this PC

1. In `api/`: `php artisan serve` (needs the MySQL80 service).
2. In the main folder: `dotnet run --project src/FileVault`.
3. The server address is localhost, port 8000. To add or reset an admin: `php artisan app:create-admin <email>` in `api/`.

## Next

The user tries it out, then follows `PILOT.md` (phase 6). Folders and starting with Windows are chosen in Settings.

## Known gaps

- This PC's records were copied from `D:\samba\_TestPC` and `D:\samba\_Trial` to `%LOCALAPPDATA%\FileVault` on 2026-12-25. The old copies are no longer used, and were left for the user to delete.
- Real Outlook was never tried. Drag was tested with stand-in data.
- `api/.env` signs in to MySQL as root. Use a separate MySQL user with fewer rights on the real server.
- The user has set a backup key on this PC. The server on Linux needs the same public key.
- Version 1.0.0 is published on GitHub. It looks for updates through GitHub's API, which refuses when 60 requests an hour from one internet address are used up. Version 1.0.1 uses the download links instead.
- Updating was tested for real with portable copies, also from the GitHub release. Not tested yet: the Setup program itself.
- Restoring from the app was tested on SQLite through the app, and on MySQL through the API tests. Never on the real database.

## Limits

- Write only in this repository and under `D:\samba`. Do not touch the real Downloads, Desktop or Outlook data.
- Do not push, change Windows settings, or commit secrets.
- Git has no identity set here. Use `git -c user.name="iamhananbaig" -c user.email="iamhananbaig@users.noreply.github.com"` and leave the settings alone.

## How to test

- `bash tools/test.sh` builds, then runs every test in parallel groups in about a minute.
- After changing a screen, look at the pictures in the newest `D:\samba\_Tests\*\Screens`.

## Waiting for the user

- Docker tests on Linux, and the phase 1 trial on the real Samba share. Both come before any real use.
- They use classic Outlook. Drag from it was never tried for real.
