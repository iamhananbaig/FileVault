# File Vault

Windows app that names, files and versions the team's Excel workings, board resolutions and tax replies.
The full spec is `File Vault development spec.md`. IDs such as V1 or P6 refer to it.

## Current scope

**Phase 1 (the trial) only:** detect Excel closing a file, take a version, and record file speeds at different hours.
Do not build anything from later phases (Laravel API, login, filing popup, restore, cases) until the user says so.

## File safety: these rules come first

- **Never delete user files.** This includes everything in `_History`. Never overwrite, move or rename them either, unless a spec requirement in the current phase calls for it.
- **Never write outside the test folder, `D:\samba`.** It stands in for the Samba share for now. This covers everything the app writes: versions, logs, settings, records and temporary files. Reading elsewhere is fine.
- Automated tests follow the same rule. They write only under `D:\samba\_Tests`.
- All writes go through one guarded class that resolves the full path and refuses anything outside the test folder. Do not call `File.Write*`, `File.Copy`, `File.Move` or similar anywhere else.
- Define the test folder path in one place only, so it can later be changed to the real share.

These rules are about the app and its tests. Source code and build output stay in this repository.

## Technology

- C# on .NET 10, Avalonia 12, with nullable reference types on.
- MVVM with CommunityToolkit.Mvvm. Views hold layout and bindings only. View models hold screen state and never reference Avalonia controls. File and Excel work belongs in services.
- Keep compiled bindings: set `x:DataType` on every view.

## Project separation

- Windows-only code (Excel, COM, Win32 calls, registry) lives in its own project, never in the project with the screens.
- Screens and view models use it only through interfaces, so the screens still build and run on Linux.

## File work

- Run it in the background. Never block the UI thread, because the real share is slow at times.
- A version counts as stored only after the copy's SHA-256 matches the source.
- Do not rely on `FileSystemWatcher` alone, because it can miss events on network shares. Back it up with polling.

## Commands

- Build: `dotnet build`
- Test: `dotnet test`
- Tests without Excel: `dotnet test --filter "Needs!=Excel"`
- Tests marked `Needs=Excel` start the real Excel. The speed test needs Excel to be closed.
