# Microsoft Store listing (Partner Center)

Partner Center の「ストア登録情報」に貼り付けるための文章です。
Text to paste into the Store listing in Partner Center.

- Store ID: `9N6W6DR7ND6F` (https://apps.microsoft.com/detail/9N6W6DR7ND6F)
- Privacy policy URL: `https://github.com/gonzaresu-jp/FilesBackup/blob/main/docs/privacy-policy.md`
- Website: `https://github.com/gonzaresu-jp/FilesBackup`
- Support contact: `https://github.com/gonzaresu-jp/FilesBackup/issues`
- Category: **Utilities & tools** → subcategory **Backup & manage files**
  (if that subcategory isn't offered, use **Utilities & tools** with no subcategory)
- Pricing: Free

---

## ja-JP

### 説明 (Description)

```
FilesBackup は、Windows PC のフォルダを定期的にバックアップするためのアプリです。コピー元からコピー先へ、新しいファイル・更新されたファイルだけをコピーする差分バックアップで、毎日・毎週・サインイン時に自動で実行できます。

コピー先のファイルはそのまま開けるので、特別なソフトがなくても中身を確認できます。

主な機能
・タスク スケジューラを使った定期的な差分バックアップ（予定時刻に PC が起動していなければ、起動後に実行）
・コピー元に無いファイルをコピー先から消すミラーモード（安全のための多くの確認つき）
・上書き・削除する前のファイルを残す世代管理と、ファイル・フォルダ単位の復元
・NAS とネットワークドライブに対応（UNC パスへの読み替え、接続待ち、切断からの再開、NAS で使えない名前の変換）
・OneDrive・Google ドライブの「オンラインのみ」のファイルはダウンロードせずにスキップ
・失敗・延期したときや、しばらく成功していないときに Windows の通知やメールで知らせる
・パスワード付きの暗号化 ZIP（AES-256）を定期的に作成
・コピー前のプレビュー、事前チェック、一時停止・再開・中止
・除外設定（パス・拡張子・ワイルドカード・フォルダ名）
・タスクトレイに常駐、ライトモードとダークモード
・日本語と英語の画面

データの収集や外部への送信は行いません。設定・ログ・履歴はすべて PC の中に保存します。
ソースコードは GitHub で MIT ライセンスで公開しています。

ご注意：大切なデータは、このアプリだけに頼らず複数の方法でバックアップしてください。ミラーモードはコピー先のファイルを削除するので、プレビューで動作を確かめてから使ってください。
```

### 短い説明 (Short description)

```
フォルダを定期的に差分バックアップ。NAS・世代管理・復元・失敗の通知に対応した、シンプルな Windows 用バックアップ アプリです。
```

### このバージョンの新機能 (What's new in this version) — 3.1.0

```
新機能の追加と使い勝手の改善、不具合の修正です。
・バックアップ設定ごとに有効/無効の切り替え、単体実行・プレビュー、ミラー・世代管理・ハッシュ比較の個別設定ができるようになりました
・世代管理（前の版）に容量の上限を設定できるようになり、次回容量不足になりそうなときは事前に知らせるようにしました
・復元画面に検索・ソートと変更ファイル一覧の表示を追加し、結果・履歴詳細ダイアログで全文コピー・ログを開く・エラーフォルダの除外追加ができるようになりました
・除外設定のプリセット・パステスト・未保存の確認、ドラッグ＆ドロップ、コピー先の空き容量表示、完了後のスリープ／シャットダウンに対応しました
・失敗通知メールの SSL/TLS（ポート 465）対応、ユーザーごとのスケジュール登録、Store 版での管理者昇格の廃止、ネットワークドライブや権限まわりの修正を行いました
```

### 製品の機能 (Product features, up to 7, each ≤ 200 chars)

1. `新しいファイル・更新されたファイルだけをコピーする差分バックアップを、毎日・毎週・サインイン時に自動で実行`
2. `上書き・削除する前のファイルを世代として残し、ファイルやフォルダ単位で元の場所や別のフォルダに復元`
3. `コピー元に無いファイルをコピー先から消すミラーモード（安全のための確認つき）`
4. `NAS とネットワークドライブに対応。接続を待って再開し、NAS で使えない名前も変換して保存`
5. `OneDrive・Google ドライブの「オンラインのみ」のファイルは、ダウンロードせずにスキップ`
6. `失敗や延期を Windows の通知とメールで連絡。パスワード付きの暗号化 ZIP（AES-256）も定期的に作成`
7. `データの収集なし。設定・ログ・履歴はすべて PC の中に保存。日本語と英語の画面`

### 検索キーワード (Search terms, up to 7)

```
バックアップ
差分バックアップ
NAS
ミラーリング
ファイルコピー
世代管理
自動バックアップ
```

---

## en-US

### Description

```
FilesBackup backs up folders on your Windows PC on a schedule. It copies only new and changed files from a source to a destination (incremental backup), and can run automatically every day, every week or at sign-in.

Backed-up files are plain files you can open without special software.

Key features
- Scheduled incremental backups (missed runs start as soon as the PC is on)
- Mirror mode with safety checks
- Versioning of overwritten and deleted files, and restore of files and folders
- NAS and network drive support (waits for the connection, resumes after a disconnect)
- Skips OneDrive and Google Drive "online-only" files instead of downloading them
- Failure notifications through Windows notifications or email
- Creates password-protected encrypted ZIP archives (AES-256) on a schedule
- Preview, pre-run checks, and pause / resume / cancel
- Exclusions by path, extension, wildcard or folder name
- Runs in the system tray, with light and dark modes
- English and Japanese interface

FilesBackup collects no data and sends nothing to the developer. Settings, logs and history stay on your PC.
The source code is published on GitHub under the MIT License.

Note: don't rely on a single tool for important data. Mirror mode deletes files in the destination, so check what it will do with Preview first.
```

### Short description

```
Scheduled incremental folder backups for Windows, with NAS support, versioning and restore, and failure notifications.
```

### What's new in this version — 3.1.0

```
New features, usability improvements, and bug fixes.
- Enable or disable individual backup sets, run or preview a single set, and override mirror mode, versioning, and hash comparison per set
- Added a size limit for previous versions (versioning) and early warnings when disk space is likely to run out on the next run
- Added search, sorting, and a changed-files view to Restore, and improved result/history dialogs with copy all, open log, and quick exclusion of error folders
- Added exclusion presets, path testing, unsaved-change prompts, drag-and-drop, destination free space display, and optional sleep/shutdown after manual backup
- Added SSL/TLS (port 465) for failure notification emails, per-user scheduled tasks, removed elevation in the Store edition, and fixed network drive and permission issues
```

### Product features (up to 7, each ≤ 200 chars)

1. `Incremental backups that copy only new and changed files, run automatically every day, every week or at sign-in`
2. `Keeps previous versions before overwriting or deleting, and restores files or folders to the original or another location`
3. `Mirror mode that removes files no longer in the source, with safety checks`
4. `Works with NAS and network drives: waits for the connection, resumes after drops, and renames files a NAS can't store`
5. `Skips OneDrive and Google Drive online-only files instead of downloading them`
6. `Failure alerts through Windows notifications and email, plus scheduled encrypted ZIP archives (AES-256)`
7. `No data collection: settings, logs and history stay on your PC. English and Japanese interface`

### Search terms (up to 7)

```
backup
incremental backup
NAS backup
mirror
file copy
versioning
scheduled backup
```

---

## Screenshots and images

- The Store requires **at least one screenshot** (PNG, **1366x768 or larger**; up to 10).
- `FilesBackup.exe --screenshots <folder>` saves a screenshot of each page and exits
  (point `FILESBACKUP_DATA_DIR` at a folder with sample settings first, as for the README images).
  The window size is fixed (client area 1180x740 at 100% DPI, scaled with the display DPI; there is no size option),
  and the current images in `docs/` are about **1196x779**, which is below the Store minimum.
  To get 1366x768 or larger, **capture on a display set to 125% scaling or higher** (1180x740 at 125% is about 1475x925),
  then check the pixel size of each PNG before uploading.
- Existing pages that make good Store screenshots: Backup (light and dark), Schedule, Exclusions, History, Settings → Protection and network.
  Capture both a Japanese set (ja-JP listing) and an English set (en-US listing).
- Capture from the **packaged** app (`packaging/build-msix.ps1 -Register`, then run the `FilesBackup.exe` app execution alias).
  An unpackaged build also shows features that the Store version doesn't have (snapshots, highest privileges, administrator mode),
  and so may the images in `docs/`; don't upload those.
- Store logo (1:1, 300x300): `packaging/store/StoreListingIcon300.png`.
- Package images (tiles, logos) are generated with
  `FilesBackup.exe --make-store-images packaging\Images`.

---

## Restricted capabilities justification (submission notes)

Paste into the "Submission options" / "Notes for certification" field when Partner Center asks why the restricted capabilities are used.

### English

```
FilesBackup is a Win32 desktop backup app (WinForms, .NET 8) packaged as MSIX. It does not install drivers or services.

runFullTrust: FilesBackup is a full-trust Win32 desktop application. It needs to read the folders the user chooses as backup sources and write to the destinations they choose (local drives, external drives, NAS and network shares), and to register a Windows Task Scheduler task so that backups run on the schedule the user sets.

No other restricted capability is used. The packaged app never requests elevation: it runs with standard user privileges, and its scheduled task is registered with standard privileges.
```

### 日本語

```
FilesBackup は、MSIX でパッケージ化した Win32 デスクトップのバックアップ アプリ（WinForms、.NET 8）です。ドライバーやサービスはインストールしません。

runFullTrust：FilesBackup は完全信頼の Win32 デスクトップ アプリです。利用者がコピー元に選んだフォルダを読み、利用者が選んだコピー先（内蔵・外付けドライブ、NAS、ネットワーク共有）に書き込むことと、利用者が設定した予定どおりにバックアップを実行するため Windows タスク スケジューラにタスクを登録することに使います。

ほかの制限付き機能は使いません。パッケージ版のアプリが管理者権限への昇格を求めることはなく、標準ユーザーの権限で動き、スケジュールのタスクも標準権限で登録します。
```
