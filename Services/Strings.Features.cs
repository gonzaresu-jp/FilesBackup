namespace FilesBackup.Services
{
    // 英語の対応表：Form1.Features.cs（通知・暗号化アーカイブ・復元）と Program.cs（自動実行の通知など）
    public static partial class L
    {
        static partial void RegisterFeatures(Dictionary<string, string> d)
        {
            // トレイ
            d["FilesBackup - 要確認: {0}"] = "FilesBackup - Attention: {0}";

            // 設定：通知
            d["通知"] = "Notifications";
            d["バックアップが失敗したときや、しばらく成功していないときに知らせます"] = "Get notified when a backup fails or hasn't succeeded for a while";
            d["失敗の通知"] = "Failure notifications";
            d["常駐中のアプリと、スケジュールの自動実行の両方が確かめます"] = "Checked both by the app running in the tray and by scheduled runs";
            d["失敗・延期したときに Windows の通知を出す"] = "Show a Windows notification when a backup fails or is postponed";
            d["トレイのアイコンにも警告の印を付けます。問題が解決する（次の回が成功する）まで印は消えません"] = "The tray icon also shows a warning badge, which stays until the problem is resolved (the next run succeeds)";
            d["知らせない"] = "Never";
            d["1 日"] = "1 day";
            d["{0} 日"] = "{0} days";
            d["成功していない期間"] = "No success for";
            d["この期間、1回も成功しなければ知らせます（PC の電源が切れていた場合など）"] = "Notify if no backup succeeds within this period (e.g. the PC was turned off)";
            d["ファイル単位のエラーがある回も、失敗として知らせる"] = "Also treat runs with file errors as failures";
            d["使用中のファイル・NAS で使えない名前など。オフ（おすすめ）では、延期・容量不足・設定ごとのエラーだけ知らせます"] = "Files in use, names not allowed on the NAS, etc. When off (recommended), only postponed runs, low disk space and per-task errors are reported";
            d["メールでも知らせる"] = "Email notifications";
            d["PC から離れていても気づけるように、SMTP でメールを送ります"] = "Send email via SMTP so you notice even when you're away from the PC";
            d["失敗したときにメールを送る"] = "Send an email when a backup fails";
            d["例: smtp.gmail.com"] = "e.g. smtp.gmail.com";
            d["暗号化して送る（SSL/TLS）"] = "Use encryption (SSL/TLS)";
            d["ポート 465 は接続の最初から SSL/TLS、587 などそのほかのポートは STARTTLS で暗号化します"] = "Port 465 uses SSL/TLS from the start; other ports such as 587 use STARTTLS";
            d["ユーザー名（多くはメールアドレス）"] = "User name (usually your email address)";
            d["パスワード"] = "Password";
            d["（保存済み。変える場合だけ入力）"] = "(Saved. Enter only to change it)";
            d["送信元（メールアドレス。空ならユーザー名）"] = "From (email address; user name if empty)";
            d["宛先（複数はカンマ区切り）"] = "To (separate multiple addresses with commas)";
            d["SMTP サーバー"] = "SMTP server";
            d["ポート"] = "Port";
            d["保存しました"] = "Saved";
            d["通知の設定の保存に失敗しました"] = "Failed to save the notification settings";
            d["メールの設定を保存"] = "Save email settings";
            d["テストメールを送る"] = "Send test email";
            d["送信しています…"] = "Sending…";
            d["[FilesBackup] テストメール"] = "[FilesBackup] Test email";
            d["FilesBackup からのテストメールです。\nPC: {0}\n送信日時: {1:yyyy/MM/dd HH:mm}"] = "This is a test email from FilesBackup.\nPC: {0}\nSent: {1:yyyy/MM/dd HH:mm}";
            d["送信しました: {0}"] = "Sent to: {0}";
            d["送信できませんでした: {0}"] = "Could not send: {0}";
            d["ユーザー名"] = "User name";
            d["送信元"] = "From";
            d["宛先"] = "To";
            d["Gmail は「アプリ パスワード」を作って入力してください（2段階認証が必要）。パスワードは Windows の機能（DPAPI）で暗号化して保存します"] = "For Gmail, create an \"app password\" and enter it (requires 2-step verification). The password is stored encrypted with Windows DPAPI";
            d["現在の状態: 正常（最後に成功: {0}）"] = "Current status: OK (last success: {0})";
            d["なし"] = "none";
            d["現在の状態: 要確認 - {0}"] = "Current status: Attention - {0}";

            // 設定：暗号化アーカイブ
            d["暗号化アーカイブ"] = "Encrypted archive";
            d["選んだコピー元を、パスワード付きの ZIP（AES-256）に定期的にまとめます。クラウドや持ち出し用のディスクに置く場合に"] = "Regularly packs selected sources into a password-protected ZIP (AES-256). Useful for cloud storage or portable disks";
            d["暗号化 ZIP を作る"] = "Create encrypted ZIPs";
            d["通常のバックアップ（コピー）に加えて作ります。自動実行のときに、間隔が来ていれば作ります"] = "Created in addition to the regular backup (copy), during automatic runs when the interval has passed";
            d["暗号化アーカイブを作る"] = "Create encrypted archives";
            d[@"例: C:\Users\you\OneDrive\Backup"] = @"e.g. C:\Users\you\OneDrive\Backup";
            d["フォルダを選択"] = "Browse";
            d["1 日ごと"] = "Daily";
            d["{0} 日ごと"] = "Every {0} days";
            d["1 世代"] = "1 version";
            d["{0} 世代"] = "{0} versions";
            d["作る間隔"] = "Interval";
            d["残す数"] = "Keep";
            d["パスワード（8 文字以上）"] = "Password (8+ characters)";
            d["確認のため、もう一度"] = "Confirm password";
            d["保存"] = "Save";
            d["今すぐ作成"] = "Create now";
            d["保存先を開く"] = "Open folder";
            d["ZIP を作るフォルダ"] = "Folder for the ZIP files";
            d["パスワードを忘れると、誰にも開けません。別の場所に控えてください。ZIP は 7-Zip など AES に対応したソフトで開けます（Windows 標準の機能では開けません）"] = "If you forget the password, no one can open the archives, so keep a copy somewhere else. Open the ZIPs with AES-capable software such as 7-Zip (Windows' built-in ZIP support can't open them)";
            d["2つのパスワードが一致しません"] = "The passwords don't match";
            d["パスワードは 8 文字以上にしてください"] = "The password must be at least 8 characters";
            d["パスワードを設定してください"] = "Please set a password";
            d["暗号化アーカイブの設定の保存に失敗しました"] = "Failed to save the encrypted archive settings";
            d["対象のコピー元がありません。「バックアップ」で設定を開き、「暗号化 ZIP でも保存する」をオンにしてください"] = "No sources selected. Open a task under \"Backup\" and turn on \"Also save as encrypted ZIP\"";
            d["対象: "] = "Sources: ";
            d["、"] = ", ";
            d["バックアップの実行中は作成できません"] = "Can't create archives while a backup is running";
            d["保存されていない設定の変更があります。先に「バックアップ」で保存してください"] = "There are unsaved changes. Save them under \"Backup\" first";
            d["保存先とパスワードを設定して保存してください"] = "Set and save a folder and a password first";
            d["対象のコピー元がありません"] = "No sources selected";
            d["作成しています…"] = "Creating…";
            d["別のバックアップが実行中です"] = "Another backup is running";
            d["作成するものがありませんでした"] = "Nothing to create";
            d["作成できませんでした: {0}"] = "Could not create: {0}";

            // 復元
            d["復元"] = "Restore";
            d["バックアップ（今の状態、または世代管理で残した前の版）から、ファイルやフォルダを戻します"] = "Restore files and folders from a backup (the current state or an earlier version kept by versioning)";
            d["時点"] = "As of";
            d["上のフォルダへ"] = "Up";
            d["読み込み直す"] = "Reload";
            d["名前"] = "Name";
            d["更新日時"] = "Modified";
            d["サイズ"] = "Size";
            d["種類"] = "Type";
            d["元の場所に戻す"] = "Restore to original location";
            d["別のフォルダに戻す"] = "Restore to another folder";
            d["このファイルの版"] = "File versions";
            d["戻すバックアップを選ぶ"] = "Choose a backup to restore";
            d["設定がありません"] = "No tasks";
            d["読み込んでいます…"] = "Loading…";
            d["コピー先を読めません: {0}"] = "Can't read the destination: {0}";
            d["フォルダを読めません: {0}"] = "Can't read the folder: {0}";
            d["ファイル"] = "File";
            d["フォルダ {0:N0} 個、ファイル {1:N0} 個"] = "Folders: {0:N0}, files: {1:N0}";
            d["（先頭の {0:N0} 個だけ表示。フォルダごと戻すとすべて戻します）"] = " (showing only the first {0:N0}; restoring the whole folder restores everything)";
            d["。フォルダはダブルクリックで開きます。Ctrl / Shift で複数選べます"] = ". Double-click a folder to open it. Use Ctrl / Shift to select multiple items";
            d["ファイル・フォルダ名で絞り込み"] = "Filter by file or folder name";
            d["配下のフォルダも検索"] = "Include subfolders";
            d["検索中止"] = "Stop search";
            d["変更ファイル一覧を直接表示"] = "Show changed files directly";
            d["{0}（変更ファイル一覧）"] = "{0} (changed files)";
            d["変更ファイルを読み込んでいます…"] = "Loading changed files…";
            d["読み込みを中止しました"] = "Loading cancelled";
            d["配下のフォルダを検索しています…"] = "Searching subfolders…";
            d["このフォルダを検索しています…"] = "Searching this folder…";
            d["変更ファイルを検索しています…"] = "Searching changed files…";
            d["検索を中止しました"] = "Search cancelled";
            d["検索できませんでした: {0}"] = "Search failed: {0}";
            d["配下検索の結果: フォルダ {0:N0} 個、ファイル {1:N0} 個"] = "Subfolder search: {0:N0} folders, {1:N0} files";
            d["絞り込み結果: フォルダ {0:N0} 個、ファイル {1:N0} 個"] = "Filtered: {0:N0} folders, {1:N0} files";
            d["変更ファイル（検索結果）: {0:N0} 個"] = "Changed files (search): {0:N0}";
            d["（上限 {0:N0} 件に達したため検索を打ち切りました）"] = " (stopped at the {0:N0}-item limit)";
            d["（読めないフォルダ {0:N0} 件をスキップ）"] = " (skipped {0:N0} unreadable folder(s))";
            d["変更ファイル（絞り込み）: {0:N0} / {1:N0} 個"] = "Changed files (filtered): {0:N0} of {1:N0}";
            d["この版の変更ファイル: {0:N0} 個"] = "Changed files in this version: {0:N0}";
            d["（上限 {0:N0} 件まで表示）"] = " (showing up to {0:N0} items)";
            d["絞り込み結果: フォルダ {0:N0} 個、ファイル {1:N0} 個（全 {2:N0} 件中）"] = "Filtered: {0:N0} folders, {1:N0} files (of {2:N0})";
            d["バックアップの実行中は戻せません。終わってからもう一度お試しください。"] = "Can't restore while a backup is running. Please try again when it finishes.";
            d["確認"] = "Confirm";
            d["{0} 個の項目"] = "{0} items";
            d["{0} を元の場所に戻します。\n\n戻す先: {1}\n\n" +
              "戻す先に同じ名前のファイルがある場合は、上書きせずに「名前 (復元前 日時)」に名前を変えて残します。\n" +
              "NAS 向けに名前を変換して保存したファイル（~識別子 付き）は、変換後の名前で戻ります。\n\n続けますか？"] =
                "Restore {0} to the original location.\n\nRestore to: {1}\n\n" +
                "Existing files with the same name are not overwritten; they are kept and renamed with a \"before restore\" date and time.\n" +
                "Files whose names were converted for the NAS (with a ~ID suffix) are restored under the converted name.\n\nContinue?";
            d["戻す先のフォルダを選んでください"] = "Choose the folder to restore to";
            d["戻しています: {0}"] = "Restoring: {0}";
            d["{0:N0} 個のファイルを戻しました（{1}）"] = "Restored {0:N0} files ({1})";
            d["。既にあった {0:N0} 個は名前を変えて残しました"] = "; {0:N0} existing files were renamed and kept";
            d["。エラー {0:N0} 件"] = "; {0:N0} errors";
            d["一部を戻せませんでした:\n\n"] = "Some items could not be restored:\n\n";
            d["\n…（詳しくはログを確認してください）"] = "\n… (see the log for details)";
            d["{0}。\n\n戻した先のフォルダを開きますか？"] = "{0}.\n\nOpen the folder it was restored to?";
            d["中止しました（それまでに戻したファイルはそのまま残っています）"] = "Cancelled (files restored so far have been kept)";
            d["戻せませんでした: {0}"] = "Could not restore: {0}";
            d["復元に失敗しました"] = "Restore failed";
            d["{0} の版"] = "Versions of {0}";
            d["ファイルの更新日時"] = "File modified";
            d["この版を元の場所に戻す"] = "Restore this version to original location";
            d["閉じる"] = "Close";
            d["{0}\n「○○ より前の版」は、その日時のバックアップで上書き・削除される前の内容です"] = "{0}\nA version \"before\" a date holds the content as it was before the backup at that time overwrote or deleted it";

            // 復元・暗号化アーカイブの同時実行の防止、設定が変わった後の誤った復元の防止
            d["バックアップ・復元・暗号化アーカイブの作成の実行中は作成できません"] = "Can't create archives while a backup, restore, or archive is running";
            d["バックアップ設定が変わったため、一覧を読み込み直します。戻すものを、もう一度選んでください。"] = "The backup jobs have changed, so the list will be reloaded. Please choose what to restore again.";
            d["バックアップまたは暗号化アーカイブの作成中は戻せません。終わってからもう一度お試しください。"] = "Can't restore while a backup or encrypted archive is running. Please try again when it finishes.";
            d["別のバックアップ（スケジュールによる自動実行など）が実行中のため、戻せませんでした。終わってからもう一度お試しください。"] = "Couldn't restore because another backup (such as a scheduled run) is running. Please try again when it finishes.";
            d["。リンク（ジャンクションなど）{0:N0} 個は戻さずにスキップしました"] = "; {0:N0} links (junctions, etc.) were skipped";
            d["版を読めません: {0}"] = "Can't read the versions: {0}";
            d["この設定には保存されていない変更があるため、元の場所に戻せません。「バックアップ」で変更を保存するか取り消してから、もう一度お試しください（「別のフォルダに戻す」は使えます）。"] =
                "This job has unsaved changes, so it can't be restored to the original location. Save or discard the changes under Backup and try again (Restore to another folder is still available).";

            // Program.cs（二重起動・自動実行の通知）
            d["既に管理者権限で起動しています。タスクトレイのアイコンから開いてください。"] = "FilesBackup is already running as administrator. Open it from the system tray icon.";
            d["既に実行されていますが、ウィンドウの呼び出しに失敗しました。"] = "FilesBackup is already running, but its window could not be shown.";
            d["バックアップ完了"] = "Backup complete";
            d["コピー: {0}件, スキップ: {1}件"] = "Copied: {0}, Skipped: {1}";
            d[", 削除: {0}件"] = ", Deleted: {0}";
            d[", エラー: {0}件"] = ", Errors: {0}";
            d["一部のバックアップを延期しました"] = "Some backups were postponed";
            d["接続できない保存先があります（{0}件）。"] = "{0} destination(s) could not be reached. ";
            d["バックアップに失敗した設定があります"] = "Some backups failed";
            d["エラー・容量不足の設定があります（{0}件）。"] = "{0} backup(s) failed with errors or insufficient space. ";
            d["自動バックアップに失敗しました"] = "Automatic backup failed";
        }
    }
}
