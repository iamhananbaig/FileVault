# File Vault development spec

Dec 24, 2026

## 1. Summary

The File Vault is a Windows app that names, files and versions the team’s Excel workings, board resolutions and tax replies. Users answer one popup to file a document, work in Excel as normal, and write one line about what changed when a new version is made. The [animated demo and flowchart](https://claude.ai/artifact/1jEyhrMwZAaNr6WzzwT2YU) shows the behaviour this spec describes.

- **Problem:** in a rush, files get poor names and stay in Downloads or Desktop.
- **Result:** every filed document has a standard name, a known folder, a full version history and, where needed, a due date.
- **Main risk:** users have full access to the Samba share, so they can change or delete files outside the app. The vault can detect this, but only the Samba backup, run by the IT Admin, can undo it.

Anything marked *Proposed* is a technical choice or default that still needs your approval. Section 7 lists what is confirmed and what is still open.

## 2. Scope and architecture

The system has three parts: a Windows app on each PC, a Laravel API with MySQL on Linux, and the Samba share.

*Diagram: Only the Windows app reaches both Laravel and Samba (File Vault architecture)*

+ Windows app, on each PC (highlighted) · Watches Downloads and Desktop · Copies files and checks fingerprints · Recovers missed versions, shows reminders
+ Excel and File Explorer · Users work on the main file as normal · Full access, outside the app
+ Laravel API, on Linux · Checks login, decides names · Gives out version numbers · Never touches the files
+ Samba share · Main files · Every version in \_History · Nightly database backup in \_Backup
+ MySQL · Records only, no file contents
+ IT Admin backup · The whole share, on another machine
+ Windows app, on each PC ↔ Laravel API, on Linux: HTTPS
+ Windows app, on each PC ↔ Samba share: file copies, scans
+ Excel and File Explorer ↔ Samba share: open and save
+ Laravel API, on Linux ↔ MySQL: records
+ Samba share → IT Admin backup: backup copy

Laravel has no access to Samba, so the app does all file work and reports the result.

### Technology

| Part | Choice | Notes |
| --- | --- | --- |
| Windows app | C# on .NET 10, with Avalonia 12 | Runs in the system tray and starts with Windows. Avalonia’s Fluent theme and the MVVM pattern |
| API | Laravel on PHP 8.3 or later | Token login for each user and device |
| Database | MySQL | Runs on Linux |
| Files | Existing Samba share | Same network path on every PC |

Development and testing are on Windows. The screens can also be built on Linux, but Excel closing, Outlook drag and starting with Windows must be tested on Windows. Keep Windows-only code in its own project so the screens still run on Linux. Test Outlook drag with both classic and new Outlook, because they pass files differently.

### Users

| Name | Position | Vault role |
| --- | --- | --- |
| Admin 1 | Manager Accounts | Admin |
| Admin 2 | Administrator / Senior Accounts Executive | Admin |

Both are admins: they see every department, add departments and types, and manage users and settings. The staff role stays in the design for anyone who joins later.

### Not in the first release

- Mobile or browser access to files
- Two people editing one file at the same time
- Searching inside documents, or reading scanned text
- Approval workflows and electronic signatures

## 3. Functional requirements

### Filing

| ID | Requirement | Done when |
| --- | --- | --- |
| F1 | Watch Downloads and Desktop for new files. Ignore temporary and part-downloaded files. *Proposed types:* xlsx, xls, xlsm, docx, pdf. | A finished download triggers one popup, not several. |
| F2 | Popup asks for department, type, date (today by default) and subject. Department and type are searchable dropdowns. | A file can be filed without opening the main window. |
| F3 | Laravel checks the login and returns the name and folder. | The name follows the naming rule and never repeats an existing one. |
| F4 | Copy the file to Samba twice: main file and version 1 in `_History`. | Both copies match the source fingerprint before the app says “Filed”. |
| F5 | **Later** leaves the file where it is and adds it to the unfiled list. A daily reminder shows what is still unfiled. | The file stays on the list until it is filed or dismissed. |
| F6 | Accept attachments dragged from Outlook. | An attachment dropped on the app opens the same popup. |
| F7 | After both copies on Samba are checked, move the original from Downloads or Desktop to the Recovery folder on the same PC. | The original never moves before the check passes. The app does not ask about it again, and never empties Recovery by itself. |
| F8 | Departments and types can be added, renamed and switched off in the app. | A new entry appears in the dropdown without an app update. A code already used in folder names cannot be changed or deleted, only switched off. |

### Naming

- **File:** `YYYY-MM-DD_DEPT_Type_Subject.ext`, for example `2026-12-23_TAX_Reply_PRA-Notice.xlsx`
- **Folder:** `Vault/DEPT/Type/YYYY`, for example `Vault/TAX/Reply/2026`
- **Version** (*proposed*): `_History/<file name>/v0002.xlsx`, inside the same folder as the main file
- **Clean-up** (*proposed*): spaces become hyphens, characters Windows forbids are removed, and a repeated name gets `-2`, `-3`

### Versions

| ID | Requirement | Done when |
| --- | --- | --- |
| V1 | When Excel closes the file, compare the main file’s fingerprint with the last version. | Closing without a change creates no version. |
| V2 | If they differ, copy the main file to `_History` with the next number. | Several saves in one sitting give one version, taken at close. |
| V3 | On start, check every file this PC left open. | After a power cut, the last saved content becomes a version without user action. |
| V4 | *Proposed:* scan regularly for main files changed outside the app. | A file edited on a PC without the app gets a version at the next scan. |
| V5 | History lists number, date, user and changelog, with **Restore** and Edit from this version on each. | Any version can be opened read-only. |
| V6 | Restore copies the chosen version to the main file and records it as a new version. | Restoring 2 when 3 is the latest creates 4, and 3 is still there. |
| V7 | Before a restore, save any unversioned changes. Refuse if the file is open. | A restore never loses saved work. |
| V8 | Keep every version. The app has no delete or clean-up for history. | Version 1 of a file can still be opened after many later versions. |
| V9 | Edit from this version opens a draft copy of an older version. When Excel closes, the edited draft becomes the main file and the next version. | With 5 versions, editing from 3 creates 6, shown as “6, based on 3”. Versions 3, 4 and 5 are unchanged. |
| V10 | The main file stays as it is until the draft is finished. Allow one draft per file, and save any unversioned changes in the main file before replacing it. | Closing the draft without a change adds nothing. If the main file changed meanwhile, the app asks before replacing it. If it is open, the draft waits. After a power cut, the saved draft is offered again. |
| V11 | When a file is closed and a new version is made, ask for a changelog: “What changed in version 6?” This also applies to a finished draft and a version recovered after a power cut. | The version is stored without waiting for the answer. Closing without a change asks nothing. |
| V12 | The changelog can be skipped (proposed), then added or corrected later in History. Search covers changelogs. | A version without one shows “Add changelog”. Corrections are recorded in the audit log. Version 1 and restores get an automatic entry, such as “Restored from 2”. |

### Final, cases and due dates

| ID | Requirement | Done when |
| --- | --- | --- |
| C1 | A user can mark a file **Final**. | The record shows who marked it, when, and which version. |
| C2 | Alert both users in the app if a Final file changes. | The alert names the file and who changed it, where known. |
| C3 | A case groups related files, such as notice, working, reply and proof. | Files stay in their own folders, and one file can be in several cases. |
| C4 | A case or file can have a due date and a responsible person. | The date can be changed, and the change is logged. |
| C5 | Remind in the app only: 7, 3 and 1 days before, on the day, then daily while overdue. | Reminders missed while the PC was off show at the next start. They stop when the item is marked done. |

### Tax cases with several notices

One case covers one matter from the first notice to closing. Each notice starts a new round, and the round holds everything done to answer it.

| ID | Requirement | Done when |
| --- | --- | --- |
| T1 | A tax case records the authority, tax type, tax period and reference number. | Searching for any of these finds the case. |
| T2 | A notice starts a round. The round records the notice number, date received and reply due date. | A further notice in the same matter opens round 2 in the same case. |
| T3 | A round holds the notice, working, reply with its annexes, proof of submission and any other papers. | The case screen shows all rounds in date order, newest open. |
| T4 | When the type is Notice, the popup asks: new case, or further notice in an existing case? | Existing open cases can be searched from the popup. |
| T5 | When the type is Working, Reply or Proof, the popup asks for the case and suggests its latest open round. | A file can be moved to another round if it was put in the wrong one. |
| T6 | A further reply is a new file, never a new version of the earlier reply. It can start as a copy of the earlier reply. | The reply already submitted cannot be overwritten by the next one. |
| T7 | Marking a round as submitted asks for the date and proof, marks the reply Final and stops that round’s reminders. | The app warns if there is no proof, but still allows it. |
| T8 | Case status is set from its latest event: Reply due, Waiting for authority, Hearing fixed, Order received, Under appeal or Closed. | A new notice moves the case back to Reply due. A closed case can be reopened. |
| T9 | The due date can be extended, with a reason and the extension letter. | The original date stays visible, and reminders follow the new one. |
| T10 | Each reply has its own ordered list of annexes: Annex A, B, C, each with a title. A notice can have annexes too. | Annexes show under their reply. Changing the order changes the letters until the round is submitted. |
| T11 | An annex can be a new file or one already in the vault, including an annex from an earlier round. Several files can be added at once. | A file already in the vault is linked, not copied. It can be Annex A in round 1 and Annex C in round 2. |
| T12 | Submitting records the exact version of the reply and of every annex, and locks the list. | If an annex is edited later, the round still opens the version that was submitted. |
| T13 | Create a submission folder with copies of the reply and annexes, named in order. | The folder holds 00\_Reply, 01\_Annex-A, 02\_Annex-B and so on, ready to upload or print. |

**Example** (made-up data): PRA, sales tax, November 2026

| Round | Notice | Our work | Status |
| --- | --- | --- | --- |
| 1 | First notice, asking for input tax details | Working, reply with Annexes A to C, proof | Submitted |
| 2 | Further notice, asking for supplier invoices | Working, reply in progress with Annexes A and B | Reply due |

In File Explorer, the file name carries a short case code and round (*proposed*), so related files can be found without the app: `2026-12-23_TAX_Reply_PRA-Nov26-R1.xlsx`, then `2027-01-14_TAX_Reply_PRA-Nov26-R2.xlsx`.

### Hearings, orders and appeals

Hearings and orders stay in the case they belong to. An appeal is a new case linked to the order it challenges (*proposed*), because it has its own reference number, deadlines and papers.

| ID | Requirement | Done when |
| --- | --- | --- |
| H1 | Record a hearing with date, time, place, officer and who will attend. | It appears in the case timeline and gives the same reminders as a due date. |
| H2 | After a hearing, record what happened: adjourned, more documents asked for, or order awaited. | The app asks for the result the next day if none is recorded. |
| H3 | An adjournment sets the next hearing date and keeps the earlier one. | All hearing dates and results stay visible. |
| H4 | Papers filed at a hearing, such as written arguments or an authority letter, can have annexes. | They are locked on submission in the same way as a reply (T12). |
| H5 | Record an order with its number, order date, date received, result and amount demanded. | The order file is in the case, and the status becomes Order received. |
| H6 | After an order, ask for the next step: pay, appeal or close. Ask for the last date to pay or appeal. | The app keeps warning until a next step and date are entered. |
| H7 | Appeal creates a linked case with its forum and reference number. It links the order and any earlier files chosen. | The appeal has its own rounds, hearings and orders. Files are linked, not copied. |
| H8 | Show the whole chain, from the first notice to the latest appeal. | Any case in the chain opens from any other. |
| H9 | If an appeal order sends the matter back, reopen the original case with a new round. | The new round links to the appeal order. |
| H10 | Record a stay of recovery with its end date. | Reminders come before the stay ends. |

**The app never works out a legal deadline.** The user enters the last date from the order or on an adviser’s advice, because time limits differ by law and forum and can change.

**Example** (made-up data)

| Case | What happened | Status |
| --- | --- | --- |
| PRA, sales tax, November 2026 | 2 rounds, 2 hearings (1 adjourned), order received | Under appeal |
| Appeal against that order | Appeal filed with Annexes A to E, hearing fixed | Hearing fixed |

### Finding files

| ID | Requirement | Done when |
| --- | --- | --- |
| S1 | Home shows recent and favourite files. | Each user sees their own lists. |
| S2 | Search by subject, department, type, date and case. | Both users can find files from every department. |
| S3 | Open a file, or its folder in File Explorer. | The main file opens, never a history copy. |

## 4. Data model and API

MySQL holds records only, never file contents. The tables and endpoints below are *proposed*.

### Tables

| Table | Key fields |
| --- | --- |
| users | name, email, password hash, role (staff or admin), active |
| departments | code (TAX, unique), name, active |
| document\_types | department, name (Reply), active |
| files | department, type, subject, doc\_date, relative\_path (unique), status (reserved, active, final, missing), current\_version, created\_by |
| versions | file, version\_no, sha256, size, relative\_path, status (reserved, stored), restored\_from, based\_on, changelog, changelog\_by, changelog\_at, created\_by. Unique: file + version\_no |
| open\_sessions | file, user, device, opened\_at, last\_seen\_at, closed\_at |
| cases | title, short\_code (unique), authority, tax\_type, tax\_period, reference\_no, forum, parent\_case, appealed\_order, status, owner |
| case\_file | case, round (optional), file, label (notice, working, reply, proof, extension, hearing paper, order, stay, other) |
| due\_dates | case, round, hearing, order or file, kind (reply, hearing, payment, appeal, stay), title, original\_due\_on, due\_on, change\_reason, assigned\_to, done\_at |
| reminders | due date, user, scheduled\_for, shown\_at |
| favourites | user, file |
| audit\_log | user, device, action, file, details, created\_at. Rows are only ever added |
| backups | backup\_date (unique), sha256, size, status (created, stored, failed), stored\_by, stored\_at |
| settings | backup\_device, backup\_time |
| drafts | file, based\_on version, latest version when started, relative\_path, user, device, status (open, finished, discarded) |
| case\_rounds | case, round\_no, notice\_no, received\_on, submitted\_on, reply\_version, status (open, submitted). Unique: case + round\_no |
| annexes | round, parent file (reply, notice, hearing paper or appeal), annex file, position, title, submitted\_version |
| hearings | case, round (optional), starts\_at, place, officer, attendees, result, notes, next\_hearing |
| orders | case, order\_no, order\_date, received\_on, result (for us, partly, against us, sent back), amount, next\_step, file |

### Main endpoints

| Method and path | Purpose |
| --- | --- |
| POST /api/login | Return a token for this user and device |
| POST /api/files | Reserve the name, folder and version 1 |
| POST /api/files/{id}/versions | Reserve the next version number |
| POST /api/versions/{id}/confirm | Record fingerprint and size once the copy is checked |
| GET /api/files | Search, recent and favourites |
| GET /api/files/{id}/versions | History list |
| POST /api/files/{id}/restore | Reserve a version marked as restored from another |
| POST /api/files/{id}/final | Mark as Final |
| POST /api/sessions, PATCH /api/sessions/{id} | Record a file opened, still open or closed |
| GET /api/reminders | Reminders due for this user |
| /api/cases, /api/due-dates | Create, list and update |
| /api/departments, /api/document-types | List, add, rename and switch off |
| POST /api/backups, GET /api/backups/{id}/file, POST /api/backups/{id}/confirm | Create, download and confirm the nightly database backup (admins only) |
| POST /api/files/{id}/drafts, PATCH /api/drafts/{id} | Start a draft from an older version, then finish or discard it |
| POST /api/cases/{id}/rounds, POST /api/rounds/{id}/submit | Start a round from a notice, and mark a round as submitted |
| /api/rounds/{id}/annexes | List, add, reorder and remove annexes |
| /api/cases/{id}/hearings, /api/cases/{id}/orders | List, add and update hearings and orders |
| POST /api/orders/{id}/appeal | Create the linked appeal case |
| PATCH /api/versions/{id} | Add or correct the changelog |

### Storing a version safely

1. The app calculates the main file’s SHA-256 fingerprint.
2. Laravel reserves the next number inside a database transaction, so two PCs cannot get the same one.
3. The app copies the file to `_History` under a temporary name.
4. The app calculates the copy’s fingerprint. If it differs, the app deletes the copy and tries again.
5. The app renames the copy to its final name and confirms it with Laravel.

Each request carries a unique key, so a retry after a dropped connection does not create a second version. Unconfirmed reservations expire, unless the app reports that the copy is still in its queue.

## 5. Security, reliability and backup

**There are no private departments.** Both users can see every file, in the app and in File Explorer. Review this before giving anyone else access to the vault or its Samba folder, because they would see everything too.

### Security

- Each person has their own login. No shared or default passwords.
- Laravel stores passwords hashed. The app keeps its token in Windows Credential Manager, not in a settings file.
- All API traffic uses HTTPS, including on the office network.
- Laravel checks the login on every request, and allows admin actions only for admins. Hiding a button is not enough.
- An admin can disable a user or device, and its token stops working at once.

### When Samba is slow

The Samba server is slow at times, so the app does all file work in the background and never makes the user wait for it. The limits below are *proposed*.

| ID | Requirement | Done when |
| --- | --- | --- |
| P1 | When a file is filed, copy it to a local queue on the PC first, then send it to Samba in the background. | The popup closes within 1 second, however slow Samba is. |
| P2 | Show each file as Waiting, Copying, Filed or Failed. | “Filed” appears only after both copies on Samba are checked. |
| P3 | Keep the queue on disk and carry on after a restart. | Switching the PC off during a copy loses nothing in the queue. |
| P4 | Time out on lack of progress, not total time: 60 seconds with no data moved. Then retry with growing gaps. | A large file that is slow but still moving is never cancelled. |
| P5 | Check size and modified time first. Read the whole file for its fingerprint only if either has changed. | Closing an unchanged file does not read it across the network. |
| P6 | If the main file changes during a version copy, discard that copy and start again. | A version never mixes old and new content. |
| P7 | Load recent files, search and history from MySQL, not by listing Samba folders. | These screens stay quick while Samba is slow. |
| P8 | Run one transfer at a time per PC. Let only one PC run the regular scan (V4), outside busy hours. | The vault does not add to the slowdown. |
| P9 | Warn before shutdown if copies are still waiting. | The user sees how many files are left. |

The app cannot speed up Excel’s own opening and saving, because Excel works directly on Samba. Phase 1 therefore records open, save and copy times at different hours, so the cause of the slowness (disk, network, antivirus or server load) can be found and fixed.

### When something fails

| Situation | What the app does |
| --- | --- |
| Laravel is down | Excel work continues on Samba. Filing waits, and version checks run when Laravel returns. |
| Samba is down | New files and version copies wait in the queue (P3). The original file is not touched, and the app says Samba cannot be reached. |
| PC loses power | At the next start, V3 recovers the last content saved to Samba. Work not saved in Excel is outside the vault’s control. |
| Two people open one file | Excel locks it for the first person. The app shows who has it open. |
| Main file moved or deleted in Explorer | The app marks it missing and alerts both admins, who can restore the last version. |
| History copy changed | Its fingerprint no longer matches the record. The app warns and blocks restoring it. |

### Backup

| What | Who | How |
| --- | --- | --- |
| Laravel database | The app on the selected backup PC, every night | Encrypted copy saved to `Vault/_Backup/Laravel` on Samba |
| Samba share | IT Admin | Main files, every `_History` folder and `_Backup` |
| Laravel code and settings file | Admins | Code in Git. Settings file kept separately in a safe place |

### Nightly database backup

Laravel cannot reach Samba, so the Windows app on one PC carries the backup across. An admin selects that PC in the app’s settings. Only one PC can be selected, and choosing another replaces it.

1. At the set time each night (*proposed:* 10 pm, changeable in settings), the selected PC asks Laravel for a backup.
2. Laravel exports the database, compresses it and encrypts it.
3. The app downloads it over HTTPS and copies it to Samba through the normal queue.
4. The app checks the fingerprint, then tells Laravel the backup is stored.
5. If the PC was off at that time, the backup runs as soon as the app next starts.

The selected PC must stay on at night, with its user signed in. The screen can be locked. The app keeps the PC from going to sleep until the backup is finished.

File name (*proposed*): `2026-12-24_vault-db.sql.gz.enc`. All backups are kept.

- **Encryption key:** keep it off both Samba and the Laravel server, in a place both admins can reach. Without it, no backup can be opened.
- **Missed backup:** both admins see the date of the last good backup, and a warning when it is more than one working day old. The warning also shows on the PC that is not selected, in case the backup PC has failed.
- **Same share risk:** files and database backups now sit together on Samba, so losing that server loses both. The IT Admin’s copy must therefore be on another machine.
- **Recovery folders** on the PCs are not backed up. They are a short-term safety net only.

**To confirm with the IT Admin:** how often Samba is backed up, how long copies are kept, that `_History` and \_Backup are included, that the copy is on another machine, and that the server is on a UPS. The two backups must be restored to about the same time, or some records will point to files that are missing.

## 6. Build phases and acceptance tests

Build versioning before cases and reminders, because it carries the most technical risk.

1. **Trial:** detect Excel closing a file on your real Samba share, and take a version. Record Samba’s speed at different hours. Go on only when this is reliable, including at slow times.
2. **Filing:** login, departments, popup, naming, copying and the nightly database backup (F1 to F4, F7, F8).
3. **Versions:** history, recovery, scanning and restore (V1 to V12).
4. **Daily use:** recent, favourites, search, unfiled reminder and Outlook drag (S1 to S3, F5, F6).
5. **Cases:** Final, due dates, reminders, and tax cases with rounds, replies and annexes (C1 to C5, T1 to T13). Until phase 7, hearing papers, orders and appeals are filed in the case as ordinary documents with a due date.
6. **Pilot:** both users run it on real work before anyone else joins.
7. **Hearings and appeals:** hearings, orders, linked appeals and stays (H1 to H10), adjusted for what the pilot shows.

### Tests to pass before the pilot

- [ ] File `Book1.xlsx` as Tax, Reply. The name and folder follow the naming rule, version 1 exists, and the original is in Recovery.
- [ ] Change 100 to 150, save and close. Version 2 holds 150 and version 1 still holds 100.
- [ ] Open and close without a change. No version is added.
- [ ] Save 90, then switch the PC off at the wall. After restart, version 3 holds 90.
- [ ] Restore version 2. The main file holds 150, version 4 is recorded, and version 3 remains.
- [ ] Two PCs store a version of the same file at once. No number is repeated or lost.
- [ ] Disconnect the network during a copy. No partial file is recorded as a version.
- [ ] Change a Final file from File Explorer. Both users get an alert in the app.
- [ ] Set a due date 3 days away. The right person gets the reminder.
- [ ] With the IT Admin, restore the share and the Laravel backup onto a spare machine. Files and history match.

* [ ] Slow the connection to Samba on purpose, then file a large workbook. The popup closes at once, and the file shows Copying, then Filed.
* [ ] Restart the PC while files are waiting. The queue finishes and every fingerprint matches.
* [ ] Save the main file again during a slow version copy. The stored version matches the final content.

- [ ] Leave the backup PC on overnight, locked. The backup is on Samba in the morning.
- [ ] Switch the backup PC off overnight. The backup runs at the next start.
- [ ] Select the other PC. Only that PC makes the next backup.

* [ ] With 5 versions, edit from version 3, save and close. Version 6 is based on 3, the main file matches 6, and versions 4 and 5 remain.
* [ ] Edit from version 3, then close without a change. The main file still matches version 5, and no version is added.

- [ ] Change a file, save and close. The app asks what changed, and the answer shows in History.
- [ ] Skip the changelog, or switch the PC off while it is asking. The version is still stored, and the changelog can be added later.

* [ ] File a notice, a reply and its proof, then a further notice and further reply. One case shows two rounds in order, and the first reply is unchanged.
* [ ] Submit round 1, then file a further notice. The status goes from Waiting for authority to Reply due, with reminders for the new date only.

- [ ] Submit a reply with three annexes, then edit Annex B. The round still opens the submitted Annex B.
- [ ] Use an annex from round 1 again in round 2 under a different letter. Both rounds show it correctly.

### Tests to pass after phase 7

- [ ] Adjourn a hearing twice. All three dates show, and only the latest one gives reminders.
- [ ] Record an order without a next step. The warning stays until a step and date are entered.
- [ ] Appeal the order, then record an appeal order that sends it back. The chain shows both cases, and the original has a new round.

## 7. Decisions

### Confirmed

| Topic | Decision |
| --- | --- |
| Windows app | C# with Avalonia |
| First users | Admin 1 and Admin 2, both admins |
| Private departments | Not needed |
| Departments and types | Searchable dropdowns. Both users can add to them |
| Original after filing | Moved to a Recovery folder on each PC |
| Versions | All kept. Samba space is not a limit |
| Reminders | In the app only |
| Samba backup | IT Admin |
| Laravel backup | Made every night by the PC selected in the app, and stored in a backup folder on Samba |
| Changelog | Asked when a file is closed and a new version is made |

### Still open

- The IT Admin’s answers on the Samba backup, listed in section 5
- Approval of the items marked *Proposed*, mainly the naming clean-up, tables, endpoints and slow-Samba limits

Neither stops phase 1 from starting.
