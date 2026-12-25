# Hand-off

**Status: IN PROGRESS** (change to DONE when the Next list is finished)

On 2026-12-25 the user went to sleep and said: keep working, don't wait for input, watch token usage, write a hand-off before running out, and continue after the limit resets.

## Done

- Phase 1 `197aceb`, phase 2 `809e8a9`, phase 3 `c3109fb`. 
- Phase 4, daily use: committed after phase 3. Every test passed. Outlook drag was tested with stand-in data only, never with real Outlook.

- Phase 5, cases, with roles and permissions, and the new screens with light and dark mode. The UI UX and superpowers skills are installed.
- MySQL 8.0 on this PC: databases `filevault` and `filevault_test`, settings in `api/.env` (git-ignored). Every API test passed on it.

## Next

1. Check on MySQL that simultaneous filings never get the same name or number.
2. Run the API on this PC and sign in with the real app.
3. Set Status to DONE and write a summary for the user.

Commit each phase to `master` once every test passes.

## Limits

- Stop after phase 5. Phase 6 is the users' pilot, and phase 7 depends on what it shows.
- Write only in this repository and under `D:\samba`. Do not touch the real Downloads, Desktop or Outlook data.
- Do not push, change Windows settings, or commit secrets.
- Git has no identity set here. Use `git -c user.name="iamhananbaig" -c user.email="iamhananbaig@users.noreply.github.com"` and leave the settings alone.

## How to test

- `bash tools/test.sh` builds, then runs every test in parallel groups in about a minute.
- After changing a screen, look at the pictures in the newest `D:\samba\_Tests\*\Screens`.

## Waiting for the user

- Docker and MySQL tests on Linux, and the phase 1 trial on the real Samba share. Both come before any real use.
- Classic or new Outlook?
