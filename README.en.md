# FilesBackup

[![CI](https://github.com/gonzaresu-jp/FilesBackup/actions/workflows/ci.yml/badge.svg)](https://github.com/gonzaresu-jp/FilesBackup/actions/workflows/ci.yml) [![Latest release](https://img.shields.io/github/v/release/gonzaresu-jp/FilesBackup)](https://github.com/gonzaresu-jp/FilesBackup/releases/latest) [![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

English | [日本語](README.md)

FilesBackup is an app for **backing up folders on a Windows PC on a schedule**.

It copies only new and changed files from a source to a destination (incremental copy).
A file is copied when the source is newer (the modified times differ by more than 2 seconds) or when the sizes differ. If the sizes differ, the destination is overwritten even when it is newer (with versioning on, the overwritten file is kept as a previous version).
It registers with Windows Task Scheduler so backups can run daily, weekly or at startup.

The app is available in **English and Japanese**. Switch the language in Settings → General → Language. By default it follows the Windows display language.

> ⚠️ This is a personal project. Don't make it the only backup of important data,
> and check what it will do with **Check** and **Preview** before you rely on it.
> **Mirror mode** in particular deletes files in the destination.

## Backup vs. sync tools

If you want files you are editing to stay identical on every machine, a sync tool
such as Syncthing is the better fit.

FilesBackup is for static files such as assets, photos and finished work: it copies
them on a schedule and keeps previous versions. Because it doesn't sync continuously,
an accidental delete or overwrite doesn't spread to the destination right away, and
the files in the destination can be opened as they are.

## ⬇️ Download

Download `FilesBackup-Setup.exe` from the [latest release](https://github.com/gonzaresu-jp/FilesBackup/releases/latest) and run it.
The [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) is required
(the installer tells you if it is missing).
If you prefer not to use the installer, `FilesBackup.zip` works too.
See "Installation" below for details.

- Requirements: Windows (.NET 8 Desktop Runtime)
- Price: free ([MIT License](LICENSE))
- Network use: only checking for and downloading updates (HTTPS to GitHub only).
  Your settings, logs, history and backed-up files are never sent anywhere
- Changes: [CHANGELOG.md](CHANGELOG.md)

## 🧩 Features

The window is laid out in three parts: icons on the far left switch pages, the second column lists items, and the right side shows and edits the selected item.
There are light and dark modes (toggle with the button at the bottom left; at startup the app follows the Windows setting).

### 1. Backup

![Backup](docs/backup.png)

- The second column lists backup jobs **in the order they run, top to bottom**. Each icon shows the last result (completed, needs attention, not run yet).
- **Check**: verifies that the source exists, the destination is writable and the drive is present, and looks for dangerous settings.
- **Preview**: copies nothing, but shows how many files and how much data would be copied or deleted, and the free space at the destination.
- **Start backup**: the window stays usable while a backup runs, and you can **pause / resume / cancel** it.
  Progress shows files checked, files and data copied, the current file, and an estimate of the time left for the current job.
- The last run, copied files, errors and the next scheduled run are visible at a glance.
- **Mirror mode**: deletes files from the destination that no longer exist in the source (with the safeguards described below).
- **Parallel copies**: "Auto" decides from the drive types of the source and destination (1 for HDDs, 4 for SSDs and NAS).
- **Compare contents by hash**: files whose modified time changed but whose contents are the same are not copied.

![Editing a job](docs/task.png)

- Select a job in the list to change its source or destination, reorder it or delete it.
- Dangerous settings (such as a destination inside the source) and missing sources are flagged right away.

### 2. Schedule

![Schedule](docs/schedule.png)

- Choose how often (daily, weekly, at startup) and at what time, then **Save schedule** to register it with Task Scheduler.
- You can choose **Run with highest privileges** (off by default), **Run only on AC power** and **Wake the computer to run**.
- If the PC was off at the scheduled time, the backup runs as soon as it starts.
  The app also tells you about missed runs when you open it, and lets you run the backup right there.
- If a scheduled run ends abnormally, it is retried every 15 minutes, up to 3 times.
- Shows the registration status (next and last run, privileges) and the result of the last backup.

### 3. Exclusions

![Exclusions](docs/ignore.png)

| Type | Example | Meaning |
| --- | --- | --- |
| Path | `F:\steam` | That file, or that folder and everything in it |
| Extension | `.tmp` | Files with that extension (compound extensions such as `.tar.gz` are treated as the wildcard `*.tar.gz`) |
| Wildcard | `**/Cache/**`, `F:\work\*.bak`, `*.tar.gz` | `*` matches within one path segment, `**` spans folders, `?` matches one character. A pattern without a separator (`\`) matches by name in any folder |
| Folder name | `.git`, `node_modules` | Folders with that name, wherever they are |

- **Exclude hidden/system files and folders** (optional).
- **Junctions and symbolic links are not followed by default** (you can choose to follow them).
- `System Volume Information`, `$RECYCLE.BIN`, `pagefile.sys`, `hiberfil.sys` and `swapfile.sys` at the root of each drive are always excluded.

### 4. History

![History](docs/history.png)

- Lists each run's date and time, type (scheduled / manual), duration, copied / skipped / deleted / error counts, amount copied and status.
  Filter in the second column by scheduled / manual or completed / needs attention / cancelled.
- Double-click a row to see the results and errors for each job.
- Files whose names can't be used on a NAS or similar (names too long, invalid characters) are counted separately from other errors.
- Logs (`%LocalAppData%\FilesBackup\Logs\backup_YYYY-MM-DD.log`) are deleted automatically after 30 days.
  When many errors share the same cause, only the first 200 are logged in detail (all of them are counted).

### 5. Settings

- Open the storage folder, **import/export settings**, **restart as administrator**, and switch **administrator mode**.
- **Language**: in Settings → General → Language, choose Auto (follows the Windows display language), 日本語 or English.
- Settings → Protection and network configures the following (applies to both manual and scheduled runs).

![Protection and network](docs/protection.png)

#### Keep previous versions (versioning)

- Before a file is overwritten or deleted, it is moved to `.FilesBackup-versions\<date-time>\` (a hidden folder) in the destination (on by default).
  Files that mirror mode deletes are moved here instead of being deleted.
- If a source file gets corrupted or encrypted by ransomware, you can get back the version from before it was overwritten.
- Versions older than the retention period (30 days by default) are deleted during the next backup.

#### Network drives (NAS)

- Drive mappings such as `Z:` are only visible to the signed-in user, so scheduled runs with administrator privileges or runs before sign-in used to fail because `Z:\` could not be found.
  The app remembers the mapping (`Z:` → `\\server\share`) when it starts, and **copies via the UNC path** at run time.
- If the share can't be reached, the job is **postponed** instead of producing an error for every file. Scheduled runs wait up to 10 minutes for the NAS to wake up.
- If the connection drops during a copy, the app waits up to 5 minutes for it to come back and continues where it left off. If it doesn't, the job is postponed and resumes on the next run.
- If authentication fails, the app suggests saving the NAS user name and password in Windows Credential Manager.
- Free space is checked on NAS destinations too.
- **Rename files whose names a NAS can't store** (on by default): names longer than 255 bytes in UTF-8, names ending in a period or space, and names with invalid characters
  are saved as the start of the original name plus `~<id>`. The id is derived only from the original name,
  so the converted name doesn't change when more files are added to the folder, and two names such as `foo.` and `foo_` never end up with the same converted name (renames are logged).

#### OneDrive and Google Drive

- "Online-only" files (files that exist only in the cloud and haven't been downloaded to the PC) are skipped by default,
  because reading them starts a download every time and uses a lot of disk and bandwidth. You can choose to download and copy them instead.
- Google Drive for desktop (the G: drive) and OneDrive sync folders can be used as a source or destination like any other folder.

#### Files in use

- Files locked by other apps, such as Outlook data files (.pst) or Excel workbooks left open,
  are copied **by reading them from a Volume Shadow Copy (snapshot)** (on by default).
- A snapshot is created once per drive, only when a locked file is encountered, and deleted when the run ends.
- Creating one requires administrator privileges, which scheduled runs (with highest privileges) have. When you run a backup from the window with standard privileges,
  the result shows how many files were in use.

#### Copy verification

- **Verify contents after copying** (off by default): re-reads the source and destination and compares them with SHA-256.
- **Periodic check of the backup** (off by default): on each run, re-reads about 1/N of the unchanged files and compares them with the source (every file is covered over N runs).
  This catches files that became corrupted at the destination after they were saved (a failing NAS disk, for example) and copies them again.

#### Copy speed

- You can set a speed limit (1–100 MB/s); there is no limit by default. Useful to avoid saturating the connection to a NAS over Wi-Fi, for example.

#### List of names the destination can't store

- Files that couldn't be copied because their names or paths are too long for a NAS or similar are listed in a file in the log folder
  (`unsupported_names_<date-time>.txt`, with the path length and the byte length of the longest name), and the history result shows where it is.
  Use it to tidy up, for example by shortening the names of deeply nested folders.

#### Notifications (Settings → Notifications)

- You get a Windows notification when a backup **fails or is postponed**, and when **there has been no successful backup for a while** (3 days by default).
  The tray icon also shows a warning mark until the next successful run. The same failure isn't reported over and over.
- By default only postponements, insufficient space and per-job errors count as failures (you can also include per-file errors, such as files in use).
- Notifications can **also be sent by email** (SMTP; for Gmail, use an app password). You can send a test email to check the setup.
  The password is encrypted with Windows DPAPI and is not included in exported settings.

#### Encrypted archive (Settings → Encrypted archive)

- Sources whose jobs have "Also save as an encrypted ZIP" turned on are periodically packed into a **password-protected ZIP (AES-256)**.
  This keeps the contents private when the archive is stored in the cloud (such as OneDrive) or on a disk you take with you.
- You choose how often to create one (every 7 days by default) and how many to keep (4 by default). An archive is created during a scheduled run when it is due, and you can also click "Create now".
- Exclusions and skipping of online-only files apply just as they do to normal backups.
- Open the ZIP with **software that supports AES, such as 7-Zip** (the ZIP viewer built into Windows can't open it).
  If you forget the password, nobody can open it, so keep a copy somewhere else.

### 6. Restore

- Choose Restore on the left, then pick the backup (job) to restore from.
- Under **Point in time**, choose the current backup or a previous version kept by versioning ("Versions before …"), then browse the folders and select files and folders (multiple selection is supported).
- **Restore to original location**: restores to the same place in the source. If a file with the same name exists, it is not overwritten; the restored file is saved as `name (before restore <date-time>).ext`.
- **Restore to another folder**: restores into the folder you choose, keeping the same structure (restoring a folder restores everything in it).
- **Versions of this file**: lists the current backup and the previous versions of the selected file, and restores the one you choose.
- Files that were renamed for a NAS (with a `~<id>` suffix) are restored under the converted name.

### 7. Runs in the system tray

- **Starts when you sign in to Windows and stays in the system tray** (without opening a window; turn this off in Settings → General).
- Closing or minimizing the window doesn't quit the app; it stays in the tray. Click the tray icon to open it.
- The tray menu offers **Back up now / Cancel / Check for updates / Exit**.
- Tray notifications tell you when a scheduled backup was missed, when a backup failed, and when a new version is available.
  While backups are failing, the tray icon shows a warning mark.
- While idle in the tray, the app doesn't build its window and returns unused memory to the OS, so it uses only a few MB to about 20 MB
  (the window is built when you open it and discarded when you close it; memory use during a backup grows with the number of files).

### 8. Automatic updates

- Checks GitHub for the latest release once a day (check manually or turn this off in Settings → Updates).
- When a new version is available, you are told in a tray notification and in the window. **Click "Update" and the download, installation and restart happen automatically.**
  - Downloaded files are verified with SHA-256 before use (they are fetched only from GitHub over HTTPS).
  - The previous version is saved to `%LocalAppData%\FilesBackup\InstallBackup`. Settings and history carry over unchanged.
  - If the app is installed where writing requires administrator privileges, such as `C:\Program Files`, a UAC prompt appears once for each update.
  - No update is installed while a backup is running (including scheduled runs).

![Dark mode](docs/backup_dark.png)

## 🛡️ Safety behaviour

- **Jobs whose source can't be found are skipped**, and the other jobs still run to the end.
- Jobs whose **destination is inside the source** (which would copy forever) or that target **the root of the system drive, Windows or Program Files** can't be saved or run.
- **Free space is checked** against the amount that actually needs copying (the difference). If there isn't enough, that job stops and the problem is recorded.
- **Mirror mode** doesn't delete anything when:
  - the destination overlaps another job's source or destination, or its own source
  - the file to delete matches an exclusion, or is a link (junction)
  - a source folder couldn't be read, or the source was empty (possibly the wrong drive was connected)
  - the copy didn't finish because of insufficient space, cancellation or a lost connection
- With versioning on, files are kept for the retention period before being overwritten or deleted by mirror mode.
- Jobs whose drive or NAS can't be reached are postponed, so the history isn't flooded with errors.
- Scheduled and manual runs never run at the same time.

## ⚙️ Settings files

Settings are stored in `%LocalAppData%\FilesBackup\Config` (earlier versions stored them in a `Config` folder next to the exe; they are copied over automatically on first start and the old files are left in place).

In **administrator mode** (Settings → Storage), settings are stored in `%ProgramData%\FilesBackup`, shared by all users.
Changing settings then requires administrator privileges, and logs and history are made writable by scheduled runs with standard privileges.
Switching modes requires administrator privileges and restarts the app.

| File | Contents |
| --- | --- |
| `backup_config.json` | Backup jobs (list of sources and destinations) |
| `ignore_config.json` | Exclusions (`Paths`, `Extensions`, `Patterns`, `FolderNames`) |
| `schedule_config.json` | Schedule |
| `options_config.json` | Mirror mode, parallel copies, hash comparison, hidden files, links, versioning, renaming, online-only files, verification after copying, snapshots, speed limit and periodic check |
| `alert_config.json` | Notification and email settings (the password is encrypted with DPAPI and not included in exports) |
| `archive_config.json` | Encrypted archive settings (the password is encrypted with DPAPI and not included in exports) |

Remembered network drive mappings are stored in `%LocalAppData%\FilesBackup\network_drives.json`.

### Import/export format

Settings → Export settings saves all settings to a single JSON file.

```jsonc
{
  "SchemaVersion": 1,                       // Format version (currently 1)
  "ExportedAt": "2026-11-26T22:00:00+09:00",
  "AppVersion": "2.0.0.0",
  "Tasks": [                                // Run from top to bottom
    { "Source": "E:\\", "Destination": "Z:\\", "Archive": false }   // Archive = also save as an encrypted ZIP
  ],
  "Ignore": {
    "Paths": ["F:\\steam"],                 // Absolute paths
    "Extensions": [".tmp", ".log"],         // Extensions
    "Patterns": ["**/Cache/**"],            // Wildcards
    "FolderNames": [".git"]                 // Folder names
  },
  "Schedule": {                             // Optional (if omitted, the current schedule is kept)
    "Frequency": "毎週",                    // 毎日 (daily) / 毎週 (weekly) / 起動時 (at startup); the values are always written in Japanese
    "Time": "17:17:00",
    "DaysOfWeek": [0, 3],                   // 0 = Sunday … 6 = Saturday (for weekly)
    "RunWithHighestPrivileges": false,
    "AcPowerOnly": true,
    "WakeToRun": false,
    "NotifyMissedRuns": true
  },
  "Options": {
    "MirrorMode": false,
    "SkipHiddenAndSystem": false,
    "FollowReparsePoints": false,
    "CompareByHash": false,
    "MaxDegreeOfParallelism": 0,            // 0 = auto, 1–8 = fixed
    "KeepVersions": true,                   // Keep the previous version before overwriting or deleting
    "VersionRetentionDays": 30,             // Days to keep previous versions
    "DownloadOnlineOnlyFiles": false,       // Also download and copy online-only files
    "FixUnsupportedNames": true,            // Rename files whose names a NAS can't store
    "VerifyAfterCopy": false,               // Verify contents after copying
    "UseShadowCopy": true,                  // Read files in use from a snapshot
    "MaxBytesPerSecond": 0,                 // Copy speed limit (bytes per second; 0 = no limit)
    "ScrubCycle": 0                         // Periodic check (covers everything over N runs; 0 = off)
  }
}
```

On import, the format version and dangerous settings (such as a destination inside the source) are checked before anything is overwritten.

## 📦 Installation

1. Open the latest version on the [Releases page](https://github.com/gonzaresu-jp/FilesBackup/releases/latest)
2. Download `FilesBackup-Setup.exe` and run it
3. On the first screen, choose where to install
   - **All users** (default): installs to `C:\Program Files\FilesBackup`. Requires administrator privileges, and each update shows a UAC prompt.
   - **Only me**: installs to `%LocalAppData%\Programs\FilesBackup`. No administrator privileges needed, and updates proceed without prompts.

The installer is shown in English or Japanese, following the Windows display language.
The [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) is required (the installer tells you if it is missing).
After installation, the app updates itself.

> The installer isn't code-signed, so when you download and run it Windows may show "Windows protected your PC".
> If so, click "More info" → "Run anyway". This doesn't appear for the app's automatic updates.

Without the installer, you can unzip `FilesBackup.zip` anywhere and run `FilesBackup.exe` (in that case, updates replace the files in that folder).

The app normally runs without administrator privileges. To back up folders that require them, restart as administrator from Settings → Privileges.

## ❌ Uninstallation

Uninstall **FilesBackup** from Windows Settings → Apps → Installed apps.
This also removes the sign-in startup entry and the Task Scheduler task (**FilesBackupAutoTask**).
Settings, logs and history are kept; delete `%LocalAppData%\FilesBackup` if you don't need them.

If you used the zip version, turn off "Start at sign-in" in Settings → General, exit from the tray,
then delete the folder and the **FilesBackupAutoTask** task in Task Scheduler.

## 🛠️ Building and testing

```powershell
dotnet build FilesBackup.csproj -c Release
```

```powershell
dotnet run --project tests/EngineTests -c Release
```

`tests/EngineTests` exercises the backup engine (incremental copy, exclusions, mirror safeguards, cancel and pause, settings migration and more).
Settings, logs and history are written to a temporary folder, so your real environment isn't affected.

The screenshots in this README can be generated by pointing `FILESBACKUP_DATA_DIR` at a folder containing sample settings
and running `FilesBackup.exe --screenshots <output folder>` (it saves each page as an image and exits).

The app icon (`Assets\app.ico`) is drawn from the same shape as the logo in the window. To regenerate it, run:

```powershell
.\bin\Release\net8.0-windows\FilesBackup.exe --make-icon Assets\app.ico
```

## 🚀 Publishing a release (delivering automatic updates)

Bump `Version` in `FilesBackup.csproj`, describe the changes in `CHANGELOG.md`, commit, and push a tag with the same number.
GitHub Actions (`.github/workflows/release.yml`) then runs the tests, builds the app and the installer,
and publishes `FilesBackup-Setup.exe`, `FilesBackup.zip` and their `.sha256` files to GitHub Releases.
The installer is built with Inno Setup (`installer/FilesBackup.iss`).
Installed copies of the app find this release and update themselves.

```powershell
git tag v2.1.0
```

```powershell
git push origin v2.1.0
```

Tags must be `v` + the version number (e.g. `v2.1.0`). Other tags and pre-releases are not offered as automatic updates.
If the tag doesn't match `Version` in `FilesBackup.csproj`, the Release workflow fails.

## 🗺️ Improvement log

These are improvements identified since the first version, all of which have been implemented.
Please send new requests through an [Issue](https://github.com/gonzaresu-jp/FilesBackup/issues/new/choose).

### 0. Immediate (stability and safety)
- [x] **Skip missing sources** and carry on
- [x] **Block copying into the source itself** (warned on save and at run time, and not run)
- [x] **Don't follow junctions/symbolic links by default** (can be enabled)
- [x] **Asynchronous UI** (usable while running, can be cancelled)
- [x] **Better exception handling** (unreadable folders or path problems don't crash the app; the cause and path are logged)

### 1. Security and privileges
- [x] **Optional scheduler privileges** (standard by default, "highest privileges" only when needed; existing setups keep highest privileges)
- [x] **New settings location** (per user in `%LocalAppData%`, migrated automatically from the old location)
- [x] **Administrator mode** (stored in `%ProgramData%`, shared by all users)
- [x] **Named pipe input validation** (only the same user can connect; anything other than "SHOW" is discarded)
- [x] **Destination blocklist** (root of the system drive, Windows, Program Files)

### 2. Performance and scale
- [x] **Parallel copies** ("Auto" decides from the drive type: 1 for HDDs, 4 for SSDs and NAS; 1–8 can also be set manually)
- [x] **Long paths** (paths over 260 characters, when Windows long path support is enabled)
- [x] **Tolerance in timestamp comparison** (±2 seconds)
- [x] **Log rotation** (deleted automatically after 30 days)
- [x] **Better change detection**: optional hash comparison
- [x] **Faster scanning**: the source and destination are read once per folder (previously the whole drive was scanned three times)

### 3. Filters and exclusions
- [x] **Separate schema for extensions and paths** (`Paths`, `Extensions`, `Patterns`, `FolderNames`)
- [x] **Wildcard/glob** support
- [x] **Optional skipping of hidden/system files**

### 4. Scheduling and operation
- [x] **Catch up on missed runs** (run as soon as possible by Task Scheduler, plus a notice when the app opens)
- [x] **Run only on AC power / wake to run**
- [x] **Retry/backoff** (up to 3 times per file; failed scheduled runs retried every 15 minutes, up to 3 times)
- [x] **Run history view** (with details)

### 5. UX and usability
- [x] **Preview (dry run)**
- [x] **Progress bar / current file / estimated time left** (the estimate is per job, based on the file count from the previous run)
- [x] **Redesigned window** (new design built from an icon bar, lists and cards; light/dark)
- [x] **System tray** (starts at sign-in, notifications, tray menu)
- [x] **Automatic updates** (downloaded from GitHub Releases, verified and installed)
- [x] **Cancel/pause/resume**
- [x] **Pre-run check** (`dst` inside `src`, not writable, missing drive, etc.)
- [x] **Import/export of settings** (JSON schema shown above)

## 💬 Support

- Bug reports and requests: [GitHub Issues](https://github.com/gonzaresu-jp/FilesBackup/issues/new/choose)
  (this is a personal project, so replies may take a few days)
- Security issues: please report them as described in [SECURITY.md](SECURITY.md), not in a public issue
- Supporting development: [Ko-fi](https://ko-fi.com/T2F6280SIU) (entirely optional; features are the same either way). You can also open it from Settings → About in the app

  [![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/T2F6280SIU)

## 📄 License

FilesBackup is released under the [MIT License](LICENSE). You may use, modify and redistribute the code.
The "FilesBackup" name and icon are not covered by the license, though,
so please use a different name and icon if you distribute a fork or modified version.
