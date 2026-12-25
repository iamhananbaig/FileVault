# File Vault

Windows app that names, files and versions the team's Excel workings, board resolutions and tax replies.
The full spec is `File Vault development spec.md`. IDs such as V1 or P6 refer to it.

## Current scope

**Phases 1 (trial), 2 (filing), 3 (versions), 4 (daily use) and 5 (cases) are built, with users and roles.**
Postponed by the user on 2026-12-25: the phase 1 trial on the real Samba share, and the Docker tests (to be done on Linux). MySQL is tested on this PC. Both must pass before any real use.
Do not build phase 7 (hearings and appeals) until the pilot, phase 6, has been done.

## File safety: these rules come first

- **Never delete user files.** This includes everything in `_History`. Never overwrite, move or rename them either, unless a spec requirement in the current phase calls for it.
- **Never write outside the test folder, `D:\samba`.** It stands in for the Samba share for now. This covers everything the app writes: versions, logs, settings, records and temporary files. Reading elsewhere is fine.
- Stand-ins for this PC's own folders (Downloads, Desktop, Recovery, queue) are in `D:\samba\_TestPC`. Never touch the real ones until the user approves it.
- Two approved exceptions: a filed original moves from the stand-in Downloads or Desktop to Recovery (F7), and the refresh token is kept in Windows Credential Manager.
- Automated tests follow the same rule. They write only under `D:\samba\_Tests`.
- All writes go through one guarded class that resolves the full path and refuses anything outside the test folder. Do not call `File.Write*`, `File.Copy`, `File.Move` or similar anywhere else.
- Define the test folder path in one place only, so it can later be changed to the real share.

These rules are about the app and its tests. Source code and build output stay in this repository.

## Technology

- C# on .NET 10, Avalonia 12, with nullable reference types on.
- MVVM with CommunityToolkit.Mvvm. Views hold layout and bindings only. View models hold screen state and never reference Avalonia controls. File and Excel work belongs in services.
- Keep compiled bindings: set `x:DataType` on every view.
- Colours come only from `Styles/Look.axaml`, once for light and once for dark, through `DynamicResource`. Each page is its own view in `Views/`.
- API in `api/`: Laravel 13 on PHP 8.4, MySQL in real use, SQLite in tests. Follow the patterns of the user's `pharmacy_soft` project.
- Roles: `App\Models\Role::PERMISSIONS` lists every permission. Saving versions needs none, because refusing it could lose work. Nobody can hand out a permission they lack.
- Sign-in: 15-minute JWT plus a rotating refresh token. The user and device are checked on every request, so disabling either works at once.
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
- Test: `bash tools/test.sh` runs everything in parallel groups, and works while the app is running. `dotnet test` works too.
- Tests without Excel: `dotnet test --filter "Needs!=Excel"`
- Tests marked `Needs=Excel` start the real Excel. The speed test needs Excel to be closed.
- Tests marked `Needs=Api` start the real API on this PC. They need PHP (Herd, or set `PHP_EXE`) and `composer install` in `api/`.
- API tests: `php vendor/bin/phpunit` in `api/`. On MySQL, set `DB_CONNECTION=mysql DB_DATABASE=filevault_test` first. Never name `filevault` there: the tests empty the database. Format with `php vendor/bin/pint`.
