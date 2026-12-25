# Pilot checklist (phase 6)

Both users run File Vault on real work before anyone else joins. "Proven" means an automated test covers it on this PC, not on the real share.

## Decide or set up first

- [ ] **Records folder on each PC.** The queue, Recovery and records are kept in `D:\samba` (`VaultPaths.TestFolder`). The second PC needs a folder of its own, for example under the user's local app data.
- [ ] **Server.** Run the API on Linux with Docker and https (`deploy/DEPLOY.md`). The app refuses plain http except on the same PC. Use a MySQL user with fewer rights than root.
- [ ] **Backup key.** Run `php artisan backup:keygen`, and keep the secret key away from the server.
- [ ] **Real folders.** On each PC, choose the shared vault, Downloads and Desktop under Settings.
- [ ] **Start with Windows.** Tick it under Settings on each PC.

## Tests from the spec

| Test | Status |
|---|---|
| File `Book1.xlsx` as Tax, Reply | Proven, also in the real app with a Working |
| 100 to 150 makes version 2 | Proven with real Excel |
| Open and close makes no version | Proven with real Excel |
| Switch the PC off at the wall after saving | **By hand.** Only stopping the app and crashing Excel are proven |
| Restore version 2 | Proven |
| Two PCs store a version at once | Proven with two copies of the app, and on MySQL with four servers. **By hand with two PCs** |
| Disconnect the network during a copy | **By hand on the real share** |
| Change a Final file from File Explorer | Server part proven. **By hand with both users** |
| Due date 3 days away | Proven |
| Restore share and backup on a spare machine | **By hand with the IT admin** |
| Slow connection, large workbook | **By hand on the real share** |
| Restart while files are waiting | Proven for the app. **By hand for the PC** |
| Save again during a slow copy | Proven |
| Backup overnight, missed, and on the other PC | **By hand.** Needs the server and the key |
| Edit from version 3 of 5, with and without a change | Proven |
| Changelog asked, skipped, and added later | Proven |
| Notice, reply, proof, then a second round | Proven |
| Drag from classic and new Outlook | **By hand.** Only proven with stand-in data |

Also run the phase 1 trial on the real share first: record its speed at different hours, and go on only if versions are reliable at slow times.
