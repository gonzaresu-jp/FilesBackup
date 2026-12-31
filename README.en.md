# FilesBackup

[![CI](https://github.com/gonzaresu-jp/FilesBackup/actions/workflows/ci.yml/badge.svg)](https://github.com/gonzaresu-jp/FilesBackup/actions/workflows/ci.yml) [![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

English | [日本語](README.md)

FilesBackup is an app for **backing up folders on a Windows PC on a schedule**.

It copies only new and changed files from a source to a destination (incremental copy).
A file is copied when the source is newer (the modified times differ by more than 2 seconds) or when the sizes differ. If the sizes differ, the destination is overwritten even when it is newer (with versioning on, the overwritten file is kept as a previous version).
It registers with Windows Task Scheduler so backups can run daily, weekly, monthly or at sign-in. Different jobs can run on different schedules, and a schedule can run several times a day.

The app is available in **English and Japanese**. Switch the language in Settings → General → Language. By default it follows the Windows display language.

> Note: This is a personal project. Don't make it the only backup of important data,
> and check what it will do with **Check** and **Preview** before you rely on it.
> **Mirror mode** in particular deletes files in the destination.

## Backup vs. sync tools

If you want files you are editing to stay identical on every machine, a sync tool
such as Syncthing is the better fit.

FilesBackup is for static files such as assets, photos and finished work: it copies
them on a schedule and keeps previous versions. Because it doesn't sync continuously,
an accidental delete or overwrite doesn't spread to the destination right away, and
the files in the destination can be opened as they are.

## Download

FilesBackup is available from the Microsoft Store.

<a href="https://apps.microsoft.com/detail/9N6W6DR7ND6F"><img src="https://get.microsoft.com/images/en-us%20dark.svg" alt="Get it from Microsoft" width="200"></a>

- Requirements: Windows 10 version 2004 (build 19041) or later, x64 or ARM64
  (the .NET runtime is included in the app, so you don't need to install it separately)
- Price: free (the source code is published under the [MIT License](LICENSE))
- Updates: delivered automatically through the Microsoft Store
- Network use: only copying to the destinations you configure (such as a NAS) and, if you set it up, sending notification emails.
  Your settings, logs, history and backed-up files are never sent to the developer ([privacy policy](docs/privacy-policy.md))
- Changes: [CHANGELOG.md](CHANGELOG.md)

> Up to version 2.6.0, an installer and a zip were distributed through GitHub Releases. From 3.0.0, FilesBackup is distributed only through the Microsoft Store.
> See "Installation" below for moving from the GitHub version.

## Features

The window is laid out in three parts: icons on the far left switch pages, the second column lists items, and the right side shows and edits the selected item.
There are light and dark modes (toggle with the button at the bottom left; at startup the app follows the Windows setting).

### Backup

![Backup](docs/backup.png)

- The second column lists backup jobs **in the order they run, top to bottom**. Each icon shows the last result (completed, needs attention, not run yet).
- **Check**: verifies that the source exists, the destination is writable and the drive is present, and looks for dangerous settings.
- **Preview**: copies nothing, but shows how many files and how much data would be copied or deleted, and the free space at the destination.
- **Start backup**: the window stays usable while a backup runs, and you can **pause / resume / cancel** it.
  Progress shows files checked, files and data copied, the current file, and an estimate of the time left for the current job.
- **After backup**: before starting or while a manual backup is running, you can choose to put the PC to sleep or shut it down when done. It only runs if every job completes with no errors (skipped on errors, cancellation or partial failures), after a 30-second cancellable countdown (shutting down may lose unsaved work in other apps). Skipped unreadable folders are not counted as errors (if there are notices, the countdown indicates so and cancelling opens the full result). On some Modern Standby PCs, sleep may fail with an error.
- The last run, copied files, errors and the next scheduled run are visible at a glance.
- **Mirror mode**: deletes files from the destination that no longer exist in the source (with the safeguards described below).
- **Parallel copies**: "Auto" decides from the drive types of the source and destination (1 for HDDs, 4 for SSDs and NAS).
- **Compare contents by hash**: files whose modified time changed but whose contents are the same are not copied.

![Editing a job](docs/task.png)

- Select a job in the list to enable or disable it, change its source or destination, reorder or delete it, or run/preview only that job. Disabled jobs are skipped in full runs, pre-checks, and scheduled runs.
- You can drag and drop folders from Explorer into the source and destination fields, and destination free/total space is shown asynchronously (also summarized on the Overview page).
- **Per-job options**: override mirror mode, versioning (on/off, retention days, size limit) and hash comparison for an individual job. Any unset option inherits the global setting. When multiple jobs share the same destination with different retention periods or size limits, the most permissive setting (longest retention / largest or unlimited size limit) is applied and flagged in Pre-check and the job editor (jobs with per-job versioning turned off are excluded; shared destinations are matched by resolved paths, so matches through junctions or symbolic links, different server aliases or IP addresses for the same share, and `subst` drives are not detected as the same destination).
- Dangerous settings (such as a destination inside the source) and missing sources are flagged right away.

### Schedule

![Schedule](docs/schedule.png)

- Choose how often (daily, weekly, monthly, at sign-in) and at what time, then **Save schedule** to register it with Task Scheduler.
  "At sign-in" runs every time you sign in (it cannot run before sign-in, when Windows starts).
- **Multiple schedules**: click **Add schedule** on the left to create as many as you need. Each has its own name, on/off switch, frequency, times and jobs (for example, "Photos" daily at 12:00 and 21:00, "NAS" every Sunday, and "Everything" on the last day of each month).
- **Several times a day**: click **Add time** to give one schedule up to 24 times.
- **Monthly**: pick one or more dates, and/or the last day of the month. Days 29–31 are skipped in months that don't have them; to run on the final day of every month, choose the last day.
- **Jobs to run**: choose all jobs (including ones you add later) or only the ones you select. Disabled jobs never run either way. The page tells you when an enabled job isn't covered by any enabled schedule.
- If your schedules run less often than the "no successful backup" period (3 days by default), such as weekly or monthly only, you are not alerted until the next scheduled run is overdue.
- If several schedules start at the same time, they run one after another (each waits up to 12 hours for the previous backup to finish).
- The power, wake, privilege and missed-run settings are shared by all schedules.
- Settings from earlier versions, which had a single schedule, carry over as the first schedule (covering all jobs). The task that is already registered also keeps running at the same time for the same jobs, even if you don't save again.
- **Remove schedule** deletes all registered tasks (your time and other settings are kept).
- The task name (`FilesBackupAutoTask_<your user SID>`) is per user. If the earlier shared `FilesBackupAutoTask` task still exists for you and starts the same executable as the FilesBackup you are using, saving migrates to the new name and removes the old task (another user's task is left untouched).
  If it starts a different executable (such as an earlier version you haven't uninstalled), the old task remains after saving. The app shows a warning while it remains; uninstall the earlier version, or delete `FilesBackupAutoTask` in Task Scheduler.
- You can choose **Run only on AC power**, **Wake the computer to run** and **Run with highest privileges** (off by default; GitHub version only, the Microsoft Store version always uses standard privileges).
- If the PC was off at the scheduled time, the backup runs as soon as it starts.
  The app also tells you about missed runs when you open it, and lets you run the backup right there.
- If a scheduled run ends abnormally, it is retried every 15 minutes, up to 3 times.
- Shows the registration status (next and last run, privileges) and the result of the last backup.
- One Task Scheduler task is registered for each enabled schedule. The first is named **FilesBackupAutoTask_<your user SID>**; schedules you add have `_<id>` appended. Each task starts the app through the app execution alias `%LocalAppData%\Microsoft\WindowsApps\FilesBackup.exe` (unpackaged versions start the exe directly).

### Exclusions

![Exclusions](docs/ignore.png)

| Type | Example | Meaning |
| --- | --- | --- |
| Path | `F:\steam` | That file, or that folder and everything in it |
| Extension | `.tmp` | Files with that extension (compound extensions such as `.tar.gz` are treated as the wildcard `*.tar.gz`) |
| Wildcard | `**/Cache/**`, `F:\work\*.bak`, `*.tar.gz` | `*` matches within one path segment, `**` spans folders, `?` matches one character. A pattern without a separator (`\`) matches by name in any folder |
| Folder name | `.git`, `node_modules` | Folders with that name, wherever they are |

- You can drag and drop files and folders from Explorer onto the exclusions list to add them.
- **Common presets** (Dev projects, Temp & cache, Logs & dumps) let you add typical exclusion rules at once without duplicates.
- **Test a path**: enter any file or folder path to immediately see whether it is excluded and which rule matches, including unsaved edits.
- Unsaved changes to Exclusions or Schedule display an unsaved banner and sidebar indicator, and prompt to save before starting a backup or preview.
- **Exclude hidden/system files and folders** (optional).
- **Junctions and symbolic links are not followed by default** (you can choose to follow them).
- `System Volume Information`, `$RECYCLE.BIN`, `pagefile.sys`, `hiberfil.sys` and `swapfile.sys` at the root of each drive are always excluded.

### History

![History](docs/history.png)

- Lists each run's date and time, type (scheduled / manual), duration, copied / skipped / deleted / error counts, amount copied and status.
  Filter in the second column by scheduled / manual or completed / needs attention / cancelled.
- Double-click a row to see the results and errors for each job. From both the manual result and history detail dialogs, you can copy the full text, open that day's log file, and add errored folders to your exclusions (runs with many errors also show a per-folder and per-type summary at the top).
- Files whose names can't be used on a NAS or similar (names too long, invalid characters) are counted separately from other errors.
- Logs (`Logs\backup_YYYY-MM-DD.log` in the data folder; see "Settings files") are deleted automatically after 30 days.
  When many errors share the same cause, only the first 200 are logged in detail (all of them are counted).

### Settings

- Open the storage folder and **import/export settings**. **Restart as administrator** and switching to **administrator mode** are not available in the Microsoft Store version (GitHub version only).
- **Language**: in Settings → General → Language, choose Auto (follows the Windows display language), 日本語 or English.
- Settings → Protection and network configures the following (applies to both manual and scheduled runs).

![Protection and network](docs/protection.png)

#### Keep previous versions (versioning)

- Before a file is overwritten or deleted, it is moved to `.FilesBackup-versions\<date-time>\` (a hidden folder) in the destination (on by default).
  Files that mirror mode deletes are moved here instead of being deleted.
- If a source file gets corrupted or encrypted by ransomware, you can get back the version from before it was overwritten.
- Versions older than the retention period (30 days by default) are deleted during the next backup.
- If you set a **size limit** (none by default), the oldest versions are deleted when the total size of previous versions exceeds it. Set one if you back up large files that change every time, such as virtual disks (`.vhdx`).
  - The limit applies to each destination folder. If several destinations are on the same drive, choose limits whose total fits the drive.
  - The latest version is kept even when it exceeds the limit (this is noted in the result and the log). Once a later backup creates a newer version, it can be deleted.
  - Files larger than the limit are overwritten without keeping the previous version (noted in the result and the log). Files that mirror mode deletes are always moved to the previous versions, whatever their size.
  - When there isn't enough free space to copy, only as many old versions as needed are deleted before copying, out of those the limit would remove anyway. If deleting all of them wouldn't be enough, versions within the limit are kept and the job stops because of insufficient space. If this only becomes clear partway through (a version can't be deleted, or deleting it doesn't free space), the remaining versions are kept and the job stops.
  - Version folders whose date or size can't be determined are neither counted nor deleted.
- Whether or not you set a limit, the result, history and notifications warn you when the next backup may run out of space if overwritten files add as much to the previous versions as this time.
- Old-format version folders created by earlier versions under a non-Gregorian calendar (such as Japanese era years) are shown in the restore list. Folders whose date cannot be determined safely are not deleted automatically.

#### Network drives (NAS)

- Drive mappings such as `Z:` are only visible to the signed-in user, so scheduled runs with administrator privileges or runs before sign-in used to fail because `Z:\` could not be found.
  The app remembers the mapping (`Z:` → `\\server\share`) when it starts, and **copies via the UNC path** at run time.
- A remembered mapping is used only when the current state of Windows confirms it (a connected mapping, or one registered with "Reconnect at sign-in").
  If the letter now points to another share, has been reused for an external drive, or can't be confirmed, the job is **postponed** with the reason shown, so that nothing is written to an unintended share.
  If the mapping can't be confirmed (for example, in runs before sign-in), enter the source and destination as `\\server\share`.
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
  are copied **by reading them from a Volume Shadow Copy (snapshot)** (on by default). **Not available in the Microsoft Store version (GitHub version only).**
- A snapshot is created once per drive, only when a locked file is encountered, and deleted when the run ends.
- Creating one requires administrator privileges, which scheduled runs (with highest privileges) have. When you run a backup from the window with standard privileges,
  the result shows how many files were in use.
- The Microsoft Store version doesn't copy locked files it can't read, and shows how many there were in the result. Close the apps using them and run the backup again.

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
- Notifications can **also be sent by email** (SMTP; for Gmail, use an app password. Port 465 uses SSL/TLS from the start; other ports such as 587 use STARTTLS). You can send a test email to check the setup.
  The password is encrypted with Windows DPAPI and is not included in exported settings.

#### Encrypted archive (Settings → Encrypted archive)

- Sources whose jobs have "Also save as an encrypted ZIP" turned on are periodically packed into a **password-protected ZIP (AES-256)**.
  This keeps the contents private when the archive is stored in the cloud (such as OneDrive) or on a disk you take with you.
- You choose how often to create one (every 7 days by default) and how many to keep (4 by default). An archive is created during a scheduled run when it is due, and you can also click "Create now".
- Exclusions and skipping of online-only files apply just as they do to normal backups.
- Open the ZIP with **software that supports AES, such as 7-Zip** (the ZIP viewer built into Windows can't open it).
  If you forget the password, nobody can open it, so keep a copy somewhere else.

### Restore

- Choose Restore on the left, then pick the backup (job) to restore from.
- Under **Point in time**, choose the current backup or a previous version kept by versioning ("Versions before …"), then browse the folders and select files and folders (multiple selection is supported).
- **Search and filter**: filter the current folder immediately as you type, or turn on **Include subfolders** to search recursively (with a result limit notice and a stop button).
- **Column sorting**: click the **Name**, **Modified**, **Size**, or **Type** column header to sort ascending or descending (folders stay grouped first).
- **Show changed files directly**: when a previous version snapshot is selected, you can list all changed files directly without navigating through empty intermediate folders (turn it off to browse the folder tree).
- **Restore to original location**: restores to the same place in the source. If a file with the same name exists, it is not overwritten; the existing file is renamed to `name (before restore <date-time>).ext` and kept, and the restored file is placed under the original name.
- **Restore to another folder**: restores into the folder you choose, keeping the same structure (restoring a folder restores everything in it).
- **Versions of this file**: lists the current backup and the previous versions of the selected file, and restores the one you choose.
- Files that were renamed for a NAS (with a `~<id>` suffix) are restored under the converted name.

### Runs in the system tray

- **Starts when you sign in to Windows and stays in the system tray** (without opening a window; turn this off in Settings → General).
  If you turned FilesBackup off in Windows Settings → Apps → Startup, the app can't turn it back on; turn it on again on that page (the app tells you so).
- Closing or minimizing the window doesn't quit the app; it stays in the tray. Click the tray icon to open it.
- The tray menu offers **Open / Back up now / Cancel / Exit**.
- Tray notifications tell you when a scheduled backup was missed and when a backup failed.
  While backups are failing, the tray icon shows a warning mark.
- While idle in the tray, the app doesn't build its window and returns unused memory to the OS, so it uses only a few MB to about 20 MB
  (the window is built when you open it and discarded when you close it; memory use during a backup grows with the number of files).

### Updates

- New versions are delivered automatically through the Microsoft Store. Settings and history carry over unchanged.
- **Open in Microsoft Store** in Settings → Updates opens the app's Store page.

![Dark mode](docs/backup_dark.png)

## Safety behaviour

- **Jobs whose source can't be found are skipped**, and the other jobs still run to the end.
- Jobs whose **destination is inside the source** (which would copy forever) or that target **the root of the system drive, Windows or Program Files** can't be saved or run.
- **Free space is checked** against the amount that actually needs copying (the difference). If there isn't enough, that job stops and the problem is recorded.
- **Mirror mode** doesn't delete anything when:
  - the destination overlaps another job's source or destination, or its own source
  - the file to delete matches an exclusion, or is a link (junction)
  - a source folder couldn't be read, or the source was empty (possibly the wrong drive was connected)
  - the copy didn't finish because of insufficient space, cancellation or a lost connection
- With versioning on, files are kept for the retention period before being overwritten or deleted by mirror mode (if you set a size limit, the oldest versions beyond it are deleted).
- Jobs whose drive or NAS can't be reached are postponed, so the history isn't flooded with errors.
- Scheduled and manual runs never run at the same time. A scheduled run waits (up to 12 hours) for another backup to finish before it starts.

## Settings files

Settings, logs and history are stored in the following data folder.

| Version | Data folder |
| --- | --- |
| Microsoft Store version | `%LocalAppData%\Packages\Yuzuki17.FilesBackup_kn0j6kbt5hdxj\LocalState` |
| GitHub version (up to 2.6.0) | `%LocalAppData%\FilesBackup` |
| Administrator mode | `%ProgramData%\FilesBackup` |

The settings files are in the `Config` folder inside the data folder. You can open the data folder from Settings → Data location.
The first time the Microsoft Store version starts, it copies the settings, history and remembered network drive mappings of the earlier version from `%LocalAppData%\FilesBackup`, if they exist (the original files are left in place).

In **administrator mode** (Settings → Data location; GitHub version only), settings are stored in `%ProgramData%\FilesBackup`, shared by all users.
Changing settings then requires administrator privileges, and logs and history are made writable by scheduled runs with standard privileges.
Switching modes requires administrator privileges and restarts the app with standard privileges (it stays elevated if, for example, UAC is disabled or you elevated with a different administrator account).

The Microsoft Store version can't turn administrator mode on. On a PC where it is already on, the app reads the shared settings and backs up with them, but can't change them (it doesn't write to the shared `Config` folder even when running as administrator; logs and history are still recorded in the shared data folder).
Click **Switch to this user's data folder** in Settings → Data location to copy the shared settings to your own data folder and use that from then on (no administrator privileges needed; the history is copied only if you don't have one yet).
`%ProgramData%\FilesBackup` is neither changed nor deleted, so other users aren't affected. To go back to the shared settings, delete `left_machine_mode.flag` in the data folder and restart the app.

| File | Contents |
| --- | --- |
| `backup_config.json` | Backup jobs (list of sources and destinations) |
| `ignore_config.json` | Exclusions (`Paths`, `Extensions`, `Patterns`, `FolderNames`) |
| `schedule_config.json` | Schedules (`Schedules` is the list; the top-level `Frequency`, `Time` and `DaysOfWeek` are a copy of the first one so that earlier versions can still read it) |
| `options_config.json` | Mirror mode, parallel copies, hash comparison, hidden files, links, versioning, renaming, online-only files, verification after copying, snapshots, speed limit and periodic check |
| `alert_config.json` | Notification and email settings (the password is encrypted with DPAPI and not included in exports) |
| `archive_config.json` | Encrypted archive settings (the password is encrypted with DPAPI and not included in exports) |

Remembered network drive mappings are stored in `network_drives.json` in the data folder (in administrator mode, in `%ProgramData%\FilesBackup\Config`, which only administrators can write to; the Microsoft Store version only reads them there and doesn't save them).

### Import/export format

Settings → Export settings saves all settings to a single JSON file.

```jsonc
{
  "SchemaVersion": 2,                       // Format version (currently 2; 1 can also be imported)
  "ExportedAt": "2026-11-26T22:00:00+09:00",
  "AppVersion": "2.0.0.0",
  "Tasks": [                                // Run from top to bottom
    {
      "Id": "3f9a1c20",                     // Job ID (optional; referenced by TaskIds in schedules)
      "Source": "E:\\",
      "Destination": "Z:\\",
      "Archive": false,                     // Also save as an encrypted ZIP
      "Enabled": true                       // Enabled (defaults to true)
      // Optional per-job overrides (omit to inherit the global setting):
      // "MirrorMode": true,
      // "KeepVersions": true,
      // "VersionRetentionDays": 30,
      // "MaxVersionBytes": 0,              // 0 = no limit
      // "CompareByHash": false
    }
  ],
  "Ignore": {
    "Paths": ["F:\\steam"],                 // Absolute paths
    "Extensions": [".tmp", ".log"],         // Extensions
    "Patterns": ["**/Cache/**"],            // Wildcards
    "FolderNames": [".git"]                 // Folder names
  },
  "Schedule": {                             // Optional (if omitted, the current schedule is kept)
    "Frequency": "毎週",                    // Copy of the first schedule (read only when Schedules is missing)
    "Time": "17:17:00",
    "DaysOfWeek": [0, 3],                   // 0 = Sunday … 6 = Saturday (for weekly)
    "Schedules": [                          // List of schedules
      {
        "Id": "default",                    // Lowercase letters and digits; must be unique
        "Name": "NAS twice a week",         // Display name (if empty, the frequency and time are shown)
        "Enabled": true,
        "Frequency": "毎週",                // 毎日 (daily) / 毎週 (weekly) / 毎月 (monthly) / 起動時 (at sign-in); the values are always written in Japanese
        "Times": ["17:17:00"],              // Up to 24 times
        "DaysOfWeek": [0, 3],
        "TaskIds": ["3f9a1c20"]             // IDs of the jobs to run (if omitted, all jobs)
      },
      {
        "Id": "5b07de41",
        "Name": "",
        "Enabled": true,
        "Frequency": "毎月",
        "Times": ["09:00:00", "21:00:00"],
        "DaysOfMonth": [1, 15],             // Dates (for monthly)
        "LastDayOfMonth": true              // Also run on the last day of the month (defaults to false)
      }
    ],
    "RunWithHighestPrivileges": false,      // The Microsoft Store version always uses standard privileges and saves false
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
    "MaxVersionBytes": 0,                   // Size limit for previous versions (bytes, per destination; 0 = no limit)
    "DownloadOnlineOnlyFiles": false,       // Also download and copy online-only files
    "FixUnsupportedNames": true,            // Rename files whose names a NAS can't store
    "VerifyAfterCopy": false,               // Verify contents after copying
    "UseShadowCopy": true,                  // Read files in use from a snapshot (not used by the Microsoft Store version)
    "MaxBytesPerSecond": 0,                 // Copy speed limit (bytes per second; 0 = no limit)
    "ScrubCycle": 0                         // Periodic check (covers everything over N runs; 0 = off)
  }
}
```

If the first schedule is the only one, it is enabled, it is daily, weekly or at sign-in with a single time, and it covers all jobs, the file is written with `SchemaVersion` 1 so earlier versions can import it. Otherwise it is 2 and earlier versions refuse it, which keeps them from importing only part of your schedules.

On import, the format version and dangerous settings (such as a destination inside the source) are checked before anything is overwritten.

## Installation

Click "Get" on the [Microsoft Store page](https://apps.microsoft.com/detail/9N6W6DR7ND6F) to install the app.
After that, the Microsoft Store updates it automatically (you can also check right away under Library in the Microsoft Store app).

The app runs without administrator privileges.

#### Features not available in the Microsoft Store version

The Microsoft Store version can't elevate to administrator, so the following features are not available (and not shown) in it.
Features marked "GitHub version only" in this README work only in the version that was distributed on GitHub (up to 2.6.0) and in unpackaged builds you make from the source in this repository.

- Reading files in use from a Volume Shadow Copy (snapshot)
- "Run with highest privileges" for schedules
- "Restart as administrator" (backing up folders that require administrator privileges)
- Switching to administrator mode (settings shared by all users)

### Moving from the GitHub version

Follow these steps in order.

1. Install the Microsoft Store version.
2. Uninstall the earlier version from Windows Settings → Apps → Installed apps.
   This also removes the sign-in startup entry and the Task Scheduler task that the earlier version registered (settings, logs and history are kept).
   If you used the zip version, exit from the tray, delete the folder, and also delete the `FilesBackupAutoTask` task in Task Scheduler.
3. Start the Microsoft Store version. On first start it copies the earlier version's settings, history and remembered network drive mappings from `%LocalAppData%\FilesBackup` (the original files are left in place).
4. If you used a schedule, open Schedule and click **Save schedule** again.
   A task that starts the Microsoft Store version is registered under a new name. It runs with standard privileges, even if you used "Run with highest privileges" before.
   Saving does not replace the earlier version's `FilesBackupAutoTask` task. While that task remains, the earlier version keeps running with its old settings, so the app shows a warning on the Schedule page and when you save. Uninstall the earlier version, or open Windows Task Scheduler as administrator and delete that task.
   If it can't be registered because a task that the earlier version registered as administrator is still there, open Windows Task Scheduler as administrator, delete the task shown in the message, and save again.
5. If you used administrator mode, the app reads the shared settings but can't change them or save a schedule. To change settings, click **Switch to this user's data folder** in Settings → Data location (see "Settings files").

## Uninstallation

Before uninstalling, click **Remove schedule** in Schedule to turn off the automatic run (or, in Task Scheduler, delete the **FilesBackupAutoTask_<your user SID>** task and every task with the same name followed by `_<id>`; if an earlier shared **FilesBackupAutoTask** task is still there, delete that too).
The Microsoft Store version can't remove this task when it is uninstalled, so a leftover task would keep failing.

Then uninstall **FilesBackup** from Windows Settings → Apps → Installed apps.
This also removes the sign-in startup entry and the app's data folder (settings, logs and history).
If you want to keep your settings, export them first from Settings → Export settings.
If you used administrator mode, `%ProgramData%\FilesBackup` is left in place; delete it if you don't need it.

## Building and testing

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
.\bin\Release\net8.0-windows10.0.19041.0\FilesBackup.exe --make-icon Assets\app.ico
```

## Building the Microsoft Store package

The Windows SDK (`makeappx.exe`) is required. The package is self-contained (it includes the .NET runtime).

```powershell
pwsh packaging\build-msix.ps1              # builds the x64 .msix in packaging\out
pwsh packaging\build-msix.ps1 -Arch arm64  # ARM64
pwsh packaging\build-bundle.ps1            # bundles x64 and ARM64 into a .msixbundle
```

Add `-Register` to register the built layout on this PC for development, so you can run it as a package (requires Windows Developer Mode).

The Store images (tiles and logos) can be regenerated like this:

```powershell
.\bin\Release\net8.0-windows10.0.19041.0\FilesBackup.exe --make-store-images packaging\Images
```

## Publishing a release

Bump `Version` in `FilesBackup.csproj`, describe the changes in `CHANGELOG.md`, commit, and push a tag with the same number.
GitHub Actions (`.github/workflows/store.yml`) then runs the tests, builds the x64 and ARM64 packages,
and uploads the `.msixbundle` as an Actions artifact.

```powershell
git tag v3.0.0
```

```powershell
git push origin v3.0.0
```

Tags must be `v` + the version number (e.g. `v3.0.0`). If the tag doesn't match `Version` in `FilesBackup.csproj`, the workflow fails.
Submission to the Microsoft Store is done manually by uploading the artifact's `.msixbundle` in Partner Center.
The Store listing text is kept in [packaging/store/listing.md](packaging/store/listing.md).

## Support

- Bug reports and requests: [GitHub Issues](https://github.com/gonzaresu-jp/FilesBackup/issues/new/choose)
  (this is a personal project, so replies may take a few days)
- Security issues: please report them as described in [SECURITY.md](SECURITY.md), not in a public issue
- Supporting development: [Ko-fi](https://ko-fi.com/T2F6280SIU) (entirely optional; features are the same either way). You can also open it from Settings → About in the app

  [![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/T2F6280SIU)

## License

FilesBackup is released under the [MIT License](LICENSE). You may use, modify and redistribute the code.
The "FilesBackup" name and icon are not covered by the license, though,
so please use a different name and icon if you distribute a fork or modified version.
