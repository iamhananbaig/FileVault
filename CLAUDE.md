# Fincubed Vault

Windows app that names, files and versions the team's Excel workings, board resolutions and tax replies.
The full spec is `File Vault development spec.md`. IDs such as V1 or P6 refer to it.

## Current scope

**Phases 1 to 5 and 7 are built, with users and roles.** The user asked for phase 7 (hearings and appeals) before the pilot, on 2026-12-25.
Postponed by the user on 2026-12-25: the phase 1 trial on the real Samba share, and the Docker tests (to be done on Linux). MySQL is tested on this PC. Both must pass before any real use.
Phase 6, the pilot, is run by the users: see `PILOT.md`. Adjust phase 7 to what it shows.

## File safety: these rules come first

- **Never delete user files.** This includes everything in `_History`. Never overwrite, move or rename them either, unless a spec requirement in the current phase calls for it.
- **The app writes only in its own folder (`%LOCALAPPDATA%\FileVault`), the vault and the watched folders.** The user approved this on 2026-12-25. The first screen on a new PC asks for the vault and watched folders, and Settings changes them.
- In a watched folder the app may only save dropped files and move a filed original to Recovery.
- Development and tests stay in `D:\samba`. Only the user points the app at real folders, such as Downloads or the share. Never do it for them.
- Two approved exceptions: a filed original moves from a watched folder to Recovery (F7), and the refresh token is kept in Windows Credential Manager.
- Automated tests follow the same rule. They write only under `D:\samba\_Tests`.
- All writes go through one guarded class that resolves the full path and refuses anything outside those folders. Do not call `File.Write*`, `File.Copy`, `File.Move` or similar anywhere else.
- Define the app's own folder in one place only (`VaultPaths.OwnFolder`). `VaultPaths.TestFolder` is for tests and development only. Read the others through `FolderSettings.Load`.
- Never create a vault that is missing. An empty one makes every filed document look missing.

- The installer and updater (Velopack) write only in `%LOCALAPPDATA%\FincubedVault`, where the app is installed. Never change the package id to `FileVault`: removing the app deletes the folder of that name, and it holds the app's records and waiting files.

These rules are about the app and its tests. Source code and build output stay in this repository.

## Technology

- C# on .NET 10, Avalonia 12, with nullable reference types on.
- MVVM with CommunityToolkit.Mvvm. Views hold layout and bindings only. View models hold screen state and never reference Avalonia controls. File and Excel work belongs in services.
- Keep compiled bindings: set `x:DataType` on every view.
- Colours come only from `Styles/Look.axaml`, once for light and once for dark, through `DynamicResource`. Each page is its own view in `Views/`.
- API in `api/`: Laravel 13 on PHP 8.4, MySQL in real use, SQLite in tests. Follow the patterns of the user's `pharmacy_soft` project.
- Case status is `cases.last_event`, set by whatever happened last. The app never works out a legal deadline: every date comes from the user.
- A due date for a hearing or an order's next step ends only by recording the result or the step.
- Roles: `App\Models\Role::PERMISSIONS` lists every permission. Saving versions needs none, because refusing it could lose work. Nobody can hand out a permission they lack.
- Sign-in: 15-minute JWT plus a rotating refresh token. The user and device are checked on every request, so disabling either works at once.
- Backups: made at night by the chosen PC, or by hand in Settings. Restoring (admins only) goes through `DatabaseRestore`: check everything first, store a backup of now, and load the old data again if anything fails. It never touches files in the vault. The secret key is never saved or logged.
- Updates: `IUpdates`, installed only while no copy of the app runs, never while files are being filed. The source is set when building.
- Every change goes in `audit_log`, shown under History to those with `audit.view`. Never put a password or key in it.
- Lock the parent row before any plain read in a transaction that gives out names or numbers.
- Docker: `docker-compose.yml`, `web/` (nginx) and `deploy/DEPLOY.md`.

## Project separation

- Windows-only code (Excel, COM, Win32 calls, registry) lives in its own project, never in the project with the screens.
- Screens and view models use it only through interfaces, so the screens still build and run on Linux.

## File work

- Run it in the background. Never block the UI thread, because the real share is slow at times.
- A version counts as stored only after the copy's SHA-256 matches the source.
- Do not rely on `FileSystemWatcher` alone, because it can miss events on network shares. Back it up with polling.
- Replace a main file only through `GuardedWriter.ReplaceMain`, after its current content is stored as a version. Compare the content itself just before replacing.
- Do not trust an equal size and modified time when the time is under 3 seconds old. exFAT rounds it to 2 seconds.
- Ask "is this the same content?" through `SameContent`, never by hash alone. Excel changes 8 bytes in an `.xls` just by opening it.
- To tell whether a file is open on this PC, use `IWorkbookProbe.OpenHere`. Lock checks cannot tell this PC from another.

## Commands

- Build: `dotnet build`
- Release copy: `bash tools/release.sh`
- Installer: `bash tools/installer.sh 1.1.0`, then follow "New version of the app" in `deploy/DEPLOY.md`
- Test: `bash tools/test.sh` runs everything in parallel groups, and works while the app is running. `dotnet test` works too.
- Tests without Excel: `dotnet test --filter "Needs!=Excel"`
- Tests marked `Needs=Excel` start the real Excel. The speed test needs Excel to be closed.
- Tests marked `Needs=Api` start the real API on this PC. They need PHP (Herd, or set `PHP_EXE`) and `composer install` in `api/`.
- API tests: `php vendor/bin/phpunit` in `api/`. On MySQL, set `DB_CONNECTION=mysql DB_DATABASE=filevault_test` first. Never name `filevault` there: the tests empty the database. Format with `php vendor/bin/pint`.
