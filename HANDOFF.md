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

## Run it on this PC

1. In `api/`: `php artisan serve` (needs the MySQL80 service).
2. In the main folder: `dotnet run --project src/FileVault`.
3. The server address is localhost, port 8000. To add or reset an admin: `php artisan app:create-admin <email>` in `api/`.

## Next

The user tries it out, then follows `PILOT.md` (phase 6). Folders and starting with Windows are chosen in Settings.

## Known gaps

- This PC's records were copied from `D:\samba\_TestPC` and `D:\samba\_Trial` to `%LOCALAPPDATA%\FileVault` on 2026-12-25. The old copies are no longer used, and were left for the user to delete.
- A new annex must first be filed, then added to the reply from the vault.
- Real Outlook was never tried. Drag was tested with stand-in data.
- `api/.env` signs in to MySQL as root. Use a separate MySQL user with fewer rights on the real server.
- No backup key is set, so the nightly backup cannot run yet: `php artisan backup:keygen`.

## Limits

- Stop after phase 5. Phase 6 is the users' pilot, and phase 7 depends on what it shows.
- Write only in this repository and under `D:\samba`. Do not touch the real Downloads, Desktop or Outlook data.
- Do not push, change Windows settings, or commit secrets.
- Git has no identity set here. Use `git -c user.name="iamhananbaig" -c user.email="iamhananbaig@users.noreply.github.com"` and leave the settings alone.

## How to test

- `bash tools/test.sh` builds, then runs every test in parallel groups in about a minute.
- After changing a screen, look at the pictures in the newest `D:\samba\_Tests\*\Screens`.

## Waiting for the user

- Docker tests on Linux, and the phase 1 trial on the real Samba share. Both come before any real use.
- Classic or new Outlook?
