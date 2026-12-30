# ArcAndOffice: installing, running and looking after it

Written for the person who sets the program up and keeps it running in a small office. It assumes you can copy files and use Windows Settings, nothing more.

## 1. What this is, and what it is not

ArcAndOffice is a Windows program for quotations, invoices, payments, simple accounts and company documents. **All the data lives on the one PC it runs on**, in a local database file.

- It is built for **one PC at a time**. Two people can use the same copy by taking turns (the program locks itself after 15 minutes without use), but two PCs must **not** share the database over the network. SQLite, the database it uses, can be corrupted by that. If several people need to work at the same time, that needs a server database, which is a planned later step, not something to improvise.
- The documents folder can be on a network share. The database cannot.
- It is **not** an LHDN e-Invoice (MyInvois) system, and its accounts are simple bookkeeping, not statutory accounts or tax returns. Have your accountant look at the figures and the PDFs before you rely on them.

## 2. What you need

| | |
|---|---|
| **PC** | Windows 10 (version 1809 or later) or Windows 11, 64-bit. A screen of at least 1100 × 680. |
| **Disk space** | About 300 MB for the program, plus room for your data and documents. |
| **.NET** | Nothing, if you use the normal "self-contained" build. The small "framework-dependent" build needs the **.NET Desktop Runtime 10** installed first. |
| **Printer / PDF viewer** | Any. "Print" uses your PDF viewer's own print command; if it has none, the PDF opens instead and you press Ctrl+P. |

## 3. Making a release (for whoever builds it)

On a PC with the .NET 10 SDK:

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish.ps1
```

This runs all the tests, then produces `artifacts\ArcAndOffice-<version>-win-x64.zip` and a `.sha256` file. Add `-FrameworkDependent` for the small build that needs the .NET Desktop Runtime, and `-SkipTests` only for a quick trial.

Before giving a release to anyone, run it once on a clean PC (section 4), create the first administrator, make a quotation, an invoice and a PDF, and take a backup.

The version number is `<Version>` in `src\ArcAndOffice\ArcAndOffice.csproj`. It is shown at the foot of the sidebar and written to the log.

## 4. Installing

There is no installer yet. This is deliberate for now: it is one program file.

1. Check the zip against its `.sha256` file if it came by email or a download (`Get-FileHash file.zip -Algorithm SHA256`).
2. Unzip it to a folder you control, for example `C:\Program Files\ArcAndOffice` or `C:\ArcAndOffice`. Not a Downloads folder, and not a folder that other people can change.
3. Make a shortcut to `ArcAndOffice.exe` on the desktop.
4. The first time it runs, Windows may show **"Windows protected your PC"** (SmartScreen), because the program is not digitally signed. Choose *More info*, then *Run anyway*, once. Buying a code-signing certificate removes this warning. It is not done yet.

To remove it: delete the program folder. Your data is **not** in that folder and stays where it is (section 6) until you delete it yourself.

## 5. First start

1. The first screen asks you to create the **administrator account**. There is no default password. Use at least 10 characters and keep it somewhere safe. If the only administrator forgets their password, see section 9.
2. Open **Company Settings** and fill in the company name, address, tax ID, bank details (printed on invoices), tax rate and name (e.g. SST), currency, number prefixes and default terms. Add the logo if you have one.
3. Choose where documents are stored (*Company Documents Storage*). The default is fine for one PC. A shared folder on another PC or a NAS also works, if the PC running ArcAndOffice can always reach it.
4. Open **Users** and add the other people, each with the lowest role that lets them do their work (Staff, Accountant, Manager, Administrator; the README has the table). Everyone gets a one-time password and must choose their own at first sign-in.
5. The first time each person signs in, a short guide opens by itself. They can skip it, and reopen it later with the ? button in the sidebar.
6. Make a backup straight away (section 7) so you know it works.

A new installation is **empty**. No sample customers or quotations are made. To try the program with sample data, start it once with the environment variable `ARCANDOFFICE_DEMO_DATA=1` on a brand-new data folder (see section 6). Never do that on real data: the sample records are only added to an empty database.

## 6. Where everything is kept

Everything is under `%LOCALAPPDATA%\ArcAndOffice` (for example `C:\Users\Sara\AppData\Local\ArcAndOffice`), for the Windows user who runs the program:

| What | Where |
|---|---|
| The database (quotations, invoices, accounts, users, activity log) | `quotations.db` |
| Automatic and safety backups | `Backups\` |
| The application log | `Logs\` (one file a day, the last 14 kept) |
| Uploaded company documents | `Files\`, unless you chose another folder in Company Settings |
| Temporary copies made when you open a document | `%TEMP%\ArcAndOffice\` (cleared at sign-out and at start and exit) |

Other people who log in to the same PC with their own Windows account get their own, separate, empty data. If you want one shared set of data on a PC with several Windows users, set `ARCANDOFFICE_DATA_DIR` (below) to the same folder for all of them.

**Settings you can change with an environment variable** (Windows: *Settings → System → About → Advanced system settings → Environment Variables*):

| Variable | What it does |
|---|---|
| `ARCANDOFFICE_DATA_DIR` | Keeps all the data in another folder instead of the one above. Use a local drive, never a network share, for the reason in section 1. |
| `ARCANDOFFICE_DEMO_DATA` | `1` adds sample customers, products and quotations to a new, empty database. |
| `ARCANDOFFICE_IDLE_MINUTES` | Minutes without keyboard or mouse before the screen locks. 15 if not set. |

## 7. Backups and restoring

**What is backed up automatically:** the database. The first time the program starts each day it saves a copy in `Backups\` and checks that the copy can be opened and is not damaged; a copy that fails the check is thrown away and you are warned. The last 14 days are kept. Before an upgrade changes the database, a `before-upgrade-…` copy is made first, and the upgrade does not go ahead if that copy cannot be saved.

**What is not backed up automatically:** the uploaded **documents** (`Files\` or your chosen folder), and anything on a disk that fails. Backups on the same disk do not protect you from the disk dying, being stolen, or a fire.

A sensible routine:

1. **Every week, and before anything risky**, open *Company Settings → Data & Backups* and use **Back up now…** to save a copy to a USB drive or a cloud-synced folder. Use **Back up documents…** to copy the documents folder as well (it only copies what is new).
2. **Every few months, test a restore** on another PC or a spare data folder (below). A backup you have never restored is a hope, not a backup.
3. Keep at least one copy somewhere other than the office.

**A backup contains everything**, including user accounts (with their password hashes) and customer details. Treat the files as confidential.

**To restore:** *Company Settings → Data & Backups → Restore from backup…* (administrators only).

1. Choose the backup file. The program checks it first and refuses a damaged file, a file that is not an ArcAndOffice database, or one made by a newer version of the program, and tells you why.
2. It tells you what the file holds and what will be replaced: **all** quotations, invoices, accounts, **user accounts and passwords** and the activity log. Anything entered after the backup was made will not be in it. Read this carefully.
3. If you confirm, the program saves your current data as `Backups\before-restore-<date and time>.db`, restarts, and replaces the data with the backup. A restore can therefore itself be undone by restoring that file.
4. After restarting you sign in with the accounts **from the backup**.

A backup made by an older version of the program can be restored; it is brought up to date when the program starts. The documents folder is not changed by a restore. If documents are missing afterwards, copy them back from your documents backup into the documents folder, then open *Company Documents* and use **Check files** to confirm every file is present and unchanged.

## 8. Upgrading

1. Make a backup (section 7).
2. Close ArcAndOffice. Replace `ArcAndOffice.exe` with the new one (keep a copy of the old one until you are happy).
3. Start it. If the new version changes the database, a `before-upgrade-…` copy is saved first and the upgrade runs by itself.

To go back to the old version after an upgrade, put the old `ArcAndOffice.exe` back **and** restore the `before-upgrade` backup. An older program cannot read a database that a newer one has already upgraded; it would refuse to start or misread it.

## 9. When something goes wrong

**First look at the log.** *Company Settings → Data & Backups → Open log folder*. The newest file is today's. Look through a log before sending it to anyone: error messages can contain names and file paths.

| Problem | What to do |
|---|---|
| **The program does not start, or shows "The database could not be initialized"** | Read the newest log. Check the disk is not full and the data folder is not read-only. If the database is damaged, restore the newest backup in `Backups\`: close the program, copy that file over `quotations.db`, and delete `quotations.db-wal` and `quotations.db-shm` if they exist. |
| **"The automatic backup could not be made"** | Usually a full disk or a locked Backups folder. The program still starts. Fix it soon: you are running without that day's backup. |
| **Forgotten password** | Another administrator can reset it in *Users*. |
| **The only administrator forgot their password** | There is deliberately no back door. Close the program. Copy `quotations.db` somewhere safe. Open it with a SQLite tool such as *DB Browser for SQLite* and delete all rows from the `Users` table. Save. The next start shows the first-run screen again and creates a new administrator; all quotations and documents are kept. |
| **A document shows "Missing"** | The file is no longer in the documents folder (moved, deleted, or the folder setting was changed). Copy it back from a backup. *Check files* lists every missing or changed document. |
| **"…has changed since it was uploaded, so it was not opened"** | The stored file no longer matches what was uploaded: it has been edited or is damaged. Restore it from a backup. This is logged. |
| **A restore is refused** | The message says why. "Newer version": update the program first. "Damaged": use a different backup. |
| **Print opens the PDF instead of printing** | Your PDF viewer has no direct print command. Press Ctrl+P in the viewer. |
| **"Database is locked"** | Another copy of the program (or a backup tool, or a sync program) has the database open. Close it. Do not put the data folder in a cloud-synced folder (OneDrive, Dropbox): they copy the file while it changes and can corrupt it. Use the backup buttons to copy to such folders instead. |
| **The screen is locked and nobody is there** | That is the idle lock. The same person types their password to carry on, with their open page and unsaved work intact. |

## 10. Keeping it secure

- **Disk encryption.** The database is an ordinary file. Anyone who can open the data folder in Windows can read it, with or without the program. The program's passwords and roles stop mistakes and casual use, not someone with access to the files. Turn on **BitLocker** (or the Windows "Device encryption") on the PC, use a Windows password, and lock the PC when you leave it.
- **Folder permissions.** Make sure only the intended Windows users can open the data folder.
- **Backups** are as sensitive as the live data (section 7).
- **Updates.** Keep Windows updated. Install new versions of the program when they are offered.
- **Accounts.** One account per person, the lowest role that works, deactivate or delete people who leave (the Users page; the activity log keeps their name against what they did, and you cannot delete yourself or the last active administrator). Review the **Activity Log** now and then: it shows sign-ins, failed attempts, approvals, invoices issued and voided, payments, and changes to accounts and settings.
- **Passwords** are stored as salted hashes (PBKDF2). Five wrong attempts lock an account for 15 minutes.

## 11. Maintainer's checklist for each release

- [ ] `dotnet test ArcAndOffice.sln` passes (the `tools\publish.ps1` script does this).
- [ ] Version number raised in `ArcAndOffice.csproj`.
- [ ] If the database changed: a migration exists, and the upgrade test passes (it restores an older database and upgrades it).
- [ ] `tools\publish.ps1` run; zip and `.sha256` produced.
- [ ] Unzipped on a clean PC and tried: first-run setup, sign-in, quotation to invoice to payment, PDF, backup, restore of that backup.
- [ ] README and this guide updated for anything that changed.
- [ ] Release tagged in git (`git tag v1.0.0`), zip and checksum kept with the tag.
