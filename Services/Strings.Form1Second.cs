namespace FilesBackup.Services
{
    // 英語の対応表：Form1 の後半（履歴・スケジュール・除外設定・設定・トレイ・アップデート）
    public static partial class L
    {
        static partial void RegisterForm1Second(Dictionary<string, string> d)
        {
            // ---- 履歴 ----
            d["履歴"] = "History";
            d["行をダブルクリックすると、設定ごとの結果とエラー内容を表示します"] = "Double-click a row to see the results and errors for each backup set";
            d["ログを開く"] = "Open log";
            d["ログフォルダを開く"] = "Open log folder";
            d["履歴をクリア"] = "Clear history";
            d["日時"] = "Date";
            d["種別"] = "Type";
            d["所要時間"] = "Duration";
            d["コピー"] = "Copied";
            d["削除"] = "Deleted";
            d["コピー量"] = "Size copied";
            d["状態"] = "Status";
            d["履歴：自動実行"] = "History: Automatic runs";
            d["履歴：手動実行"] = "History: Manual runs";
            d["履歴：完了"] = "History: Completed";
            d["履歴：要確認"] = "History: Needs attention";
            d["履歴：中止"] = "History: Cancelled";
            d["完了（空き容量わずか）"] = "Completed (low disk space)";
            d["容量不足（{0}件）"] = "Not enough space ({0})";
            d["延期（{0}件）"] = "Postponed ({0})";
            d["スキップあり（{0}件）"] = "Skipped ({0})";
            d["エラーあり"] = "With errors";
            d["日時: {0:yyyy/MM/dd HH:mm:ss}（{1}）"] = "Date: {0:yyyy/MM/dd HH:mm:ss} ({1})";
            d["所要時間: {0}"] = "Duration: {0}";
            d["コピー: {0:N0} 件（{1}）　スキップ: {2:N0} 件　削除: {3:N0} 件　エラー: {4:N0} 件"] = "Copied: {0:N0} ({1})   Skipped: {2:N0}   Deleted: {3:N0}   Errors: {4:N0}";
            d["※ 途中で中止されました"] = "* Cancelled partway through";
            d["【設定ごとの結果】"] = "[Results by backup set]";
            d["　コピー {0:N0} 件（{1}）／スキップ {2:N0} 件／削除 {3:N0} 件／エラー {4:N0} 件"] = "  Copied {0:N0} ({1}) / Skipped {2:N0} / Deleted {3:N0} / Errors {4:N0}";
            d["【エラー内容】（先頭 {0:N0} 件）"] = "[Errors] (first {0:N0})";
            d["履歴の詳細"] = "History details";
            d["履歴を全て削除しますか？"] = "Delete all history?";
            d["確認"] = "Confirm";
            d["ログファイルがありません。"] = "No log file found.";
            d["通知"] = "Notice";

            // ---- スケジュール ----
            d["スケジュール"] = "Schedule";
            d["Windows のタスク スケジューラに登録して、自動でバックアップします"] = "Registers with Windows Task Scheduler to back up automatically";
            d["実行のタイミング"] = "When to run";
            d["実行頻度は左の一覧で選びます"] = "Choose how often in the list on the left";
            d["時刻"] = "Time";
            d["曜日"] = "Days";
            d["実行の条件"] = "Conditions";
            d["最高特権で実行する"] = "Run with highest privileges";
            d["管理者権限が必要なフォルダがある場合だけオンにします（登録に管理者権限が必要）"] = "Turn on only if some folders require administrator rights (registering requires administrator rights)";
            d["以前の設定の「最高特権で実行する」は、Microsoft Store 版では使えません。標準権限で実行するので、管理者権限が必要なフォルダはバックアップできません"] = "Your earlier settings use \"Run with highest privileges\", which is not available in the Microsoft Store version. Backups run with standard privileges, so folders that require administrator rights cannot be backed up";
            d["AC電源に接続している時だけ実行する"] = "Run only when on AC power";
            d["スリープ中なら、スリープを解除して実行する"] = "Wake the computer from sleep to run";
            d["予定の実行が行われていなければ知らせる"] = "Notify me about missed runs";
            d["PC の電源が切れていた場合などに、アプリを開いたときに今すぐ実行するか確認します"] = "If a run was missed (e.g. the PC was off), asks whether to run now when you open the app";
            d["スケジュールを保存"] = "Save schedule";
            d["登録状況"] = "Registration status";
            d["毎週、選んだ曜日に実行します"] = "Runs every week on the selected days";
            d["サインイン時に実行します"] = "Runs when you sign in";
            d["毎日、決まった時刻に実行します"] = "Runs every day at a set time";
            d["曜日を1つ以上選んでください。"] = "Select at least one day.";
            d["入力エラー"] = "Invalid input";
            d["スケジュールを保存し、タスクに登録しました。"] = "The schedule was saved and registered as a task.";
            d["設定は保存しました。管理者としてアプリを再起動しますか？\n再起動後に「スケジュールを保存」をもう一度押してください。"] = "Your settings were saved. Restart the app as administrator?\nAfter restarting, click \"Save schedule\" again.";
            d["管理者運用モードのため設定の保存にも管理者権限が必要です。管理者としてアプリを再起動しますか？\n再起動後にスケジュールを設定し直して「スケジュールを保存」を押してください。"] = "In admin-managed mode, saving settings also requires administrator rights. Restart the app as administrator?\nAfter restarting, set up the schedule again and click \"Save schedule\".";
            d["タスク スケジューラへの登録に管理者権限が必要です。\n"] = "Registering with Task Scheduler requires administrator rights.\n";
            d["（「最高特権で実行する」がオンの場合や、以前のバージョンが管理者として登録したタスクを置き換える場合）\n\n"] = "(This happens when \"Run with highest privileges\" is on, or when replacing a task that an earlier version registered as administrator.)\n\n";
            d["管理者権限が必要です"] = "Administrator rights required";
            d["スケジュールの保存に失敗しました"] = "Failed to save the schedule";
            d["スケジュールを解除"] = "Remove schedule";
            d["スケジュールを解除しました。"] = "The schedule was removed.";
            d["スケジュールを解除できませんでした"] = "Could not remove the schedule";
            d["タスク スケジューラには登録されていません。"] = "Not registered with Task Scheduler.";
            d["タスク スケジューラの自動実行（{0}）を削除します。\n時刻などの設定は残るので、「スケジュールを保存」でもう一度登録できます。"] = "This deletes the automatic run ({0}) from Task Scheduler.\nYour time and other settings are kept, so you can register it again with \"Save schedule\".";
            d["※ 別のユーザー（{0}）が登録したタスクです。削除すると、そのユーザーの自動バックアップも動かなくなります。"] = "* This task was registered by another user ({0}). Deleting it also stops that user's automatic backups.";
            d["※ 別のユーザー（{0}）が登録したタスクです。保存すると上書きします"] = "* This task was registered by another user ({0}). Saving will overwrite it";
            d["タスクの削除に管理者権限が必要です。管理者としてアプリを再起動しますか？\n再起動後に「スケジュールを解除」をもう一度押してください。"] = "Deleting the task requires administrator rights. Restart the app as administrator?\nAfter restarting, click \"Remove schedule\" again.";
            d["設定は保存しましたが、タスク スケジューラに登録できませんでした。\n以前の版が管理者として登録したタスクが残っていると、Microsoft Store 版からは置き換えられません。\n\nWindows の「タスク スケジューラ」を管理者として開き、次のタスクを削除してから、「スケジュールを保存」をもう一度押してください。\n\n{0}"] = "Your settings were saved, but the task could not be registered with Task Scheduler.\nIf an earlier version registered the task as administrator, the Microsoft Store version cannot replace it.\n\nOpen Windows Task Scheduler as administrator, delete the following task, then click \"Save schedule\" again.\n\n{0}";
            d["このタスクは管理者として登録されているため、Microsoft Store 版からは削除できません。\nWindows の「タスク スケジューラ」を管理者として開き、次のタスクを削除してください。\n\n{0}"] = "This task was registered as administrator, so the Microsoft Store version cannot delete it.\nOpen Windows Task Scheduler as administrator and delete the following task.\n\n{0}";
            d["※ 最高特権で登録されています。Microsoft Store 版では使えないので、「スケジュールを保存」で標準権限のタスクに登録し直してください"] = "* Registered with highest privileges, which the Microsoft Store version cannot use. Click \"Save schedule\" to register it again with standard privileges";
            d["この PC には、別のユーザー（{0}）が登録した自動バックアップのタスクがあります。\n上書きすると、そのユーザーの自動バックアップは動かなくなります。\n\n上書きして登録しますか？"] = "This PC has an automatic backup task registered by another user ({0}).\nOverwriting it stops that user's automatic backups.\n\nOverwrite and register?";
            d["別のユーザーのタスクがあります"] = "A task from another user exists";
            d["スケジュールを登録できません"] = "Cannot register the schedule";
            d["アプリ実行エイリアスが見つかりません。\nWindows の「設定」→「アプリ」→「詳細設定」→「アプリ実行エイリアス」で FilesBackup をオンにしてから、もう一度お試しください。\n（別のアカウントで管理者として昇格して開いている場合は、普段のアカウントでアプリを開いて操作してください）"] = "The app execution alias was not found.\nTurn on FilesBackup in Windows Settings → Apps → Advanced app settings → App execution aliases, then try again.\n(If you opened the app elevated with a different administrator account, open it with your usual account instead.)";
            d["※ アプリ実行エイリアスが見つかりません。Windows の「設定」→「アプリ」→「詳細設定」→「アプリ実行エイリアス」で FilesBackup をオンにしてください"] = "* The app execution alias was not found. Turn on FilesBackup in Windows Settings → Apps → Advanced app settings → App execution aliases";
            d["タスクの状態を取得できませんでした（{0}）"] = "Could not get the task status ({0})";
            d["タスク スケジューラに未登録です。「スケジュールを保存」で登録されます。"] = "Not registered with Task Scheduler. Click \"Save schedule\" to register.";
            d["登録済み（{0}）　次回: {1}　前回: {2}"] = "Registered ({0})   Next: {1}   Last: {2}";
            d["最高特権"] = "highest privileges";
            d["標準権限"] = "standard privileges";
            d["※ 登録されている実行ファイルが、いま開いているものと異なります: {0}"] = "* The registered executable differs from the one currently running: {0}";
            d["※ 以前の版のタスク（{0}）がまだ残っています。「スケジュールを保存」で削除を再試行します"] = "* A task from an earlier version ({0}) is still present. Save schedule to try removing it again";
            d["※ これは以前の版のタスク（{0}）の状態です。このアプリのタスクは未登録で、「スケジュールを保存」を押すと別に登録されます"] = "* This is the status of a task from an earlier version ({0}). This app's own task is not registered yet; Save schedule registers it separately";
            d["以前の版のタスクが残っています"] = "A task from an earlier version is still present";
            d["以前の版のタスク（{0}）が残っています。別の実行ファイルを起動するタスクなので、「スケジュールを保存」を押しても置き換わりません。以前の版がこの PC にあると、以前の設定のまま自動バックアップ（ミラーモードの削除を含む）を続けます。\n以前の版をアンインストールするか、Windows の「タスク スケジューラ」を管理者として開いて、タスク「{0}」を削除してください。\n起動する実行ファイル: {1}"] =
                "A task from an earlier version ({0}) is still present. It starts a different executable, so \"Save schedule\" does not replace it. While the earlier version is on this PC, it keeps running automatic backups with its old settings, including mirror mode deletions.\nUninstall the earlier version, or open Windows Task Scheduler as administrator and delete the task \"{0}\".\nExecutable it starts: {1}";
            d["（確認できません）"] = "(could not be determined)";
            d["最後のバックアップ: {0:yyyy/MM/dd HH:mm}（{1}、コピー {2:N0} 件、エラー {3:N0} 件）"] = "Last backup: {0:yyyy/MM/dd HH:mm} ({1}, {2:N0} copied, {3:N0} errors)";
            d["毎週 {0} {1}"] = "Weekly {0} {1}";
            d["サインイン時"] = "At sign-in";
            d["毎日 {0}"] = "Daily {0}";

            // ---- 除外設定 ----
            d["除外設定"] = "Exclusions";
            d["コピーしないファイルやフォルダを指定します"] = "Specify files and folders not to copy";
            d["除外を追加"] = "Add exclusion";
            d["パス"] = "Path";
            d["拡張子"] = "Extension";
            d["ワイルドカード"] = "Wildcard";
            d["フォルダ名"] = "Folder name";
            d["追加"] = "Add";
            d["ファイルを選択"] = "Choose file";
            d["すべて"] = "All";
            d["Delete キーでも削除できます"] = "You can also press Delete to remove";
            d["選択した項目を削除"] = "Delete selected";
            d["除外設定を保存"] = "Save exclusions";
            d["オプション"] = "Options";
            d["手動実行と自動実行の両方に適用されます（変更はすぐに保存されます）"] = "Applies to both manual and automatic runs (changes are saved immediately)";
            d["隠し/システム属性のファイル・フォルダを除外する"] = "Exclude hidden and system files and folders";
            d["ジャンクション/シンボリックリンクを辿る"] = "Follow junctions and symbolic links";
            d["通常はオフにしてください。リンク先の意図しない範囲までコピーする恐れがあります"] = "Normally leave this off. It may copy unintended locations that the links point to";
            d["各ドライブ直下の System Volume Information・$RECYCLE.BIN・pagefile.sys などは常に除外します"] = "System Volume Information, $RECYCLE.BIN, pagefile.sys and similar items at each drive root are always excluded";
            d["そのファイル、またはそのフォルダと配下すべてを除外します"] = "Excludes the file, or the folder and everything in it";
            d[@"例: F:\steam"] = @"e.g. F:\steam";
            d["その拡張子のファイルを除外します"] = "Excludes files with this extension";
            d["例: .tmp"] = "e.g. .tmp";
            d["* は区切り内の任意の文字、** はフォルダをまたぐ任意の文字、? は1文字"] = "* matches any characters within a name, ** matches across folders, ? matches one character";
            d["例: **/Cache/**"] = "e.g. **/Cache/**";
            d["どこにあっても、この名前のフォルダを除外します"] = "Excludes folders with this name wherever they are";
            d["例: .git、node_modules"] = "e.g. .git, node_modules";
            d["{0}（{1} 件）"] = "{0} ({1})";
            d["拡張子を入力してください（例 .tmp）"] = "Enter an extension (e.g. .tmp)";
            d["* または ? を含むパターンを入力してください（例 **/Cache/**、F:\\work\\*.bak）"] = "Enter a pattern containing * or ? (e.g. **/Cache/**, F:\\work\\*.bak)";
            d["フォルダ名だけを入力してください（例 .git、node_modules）"] = "Enter a folder name only (e.g. .git, node_modules)";
            d["パスに * や ? は使えません。ワイルドカードを使う場合は種類を「ワイルドカード」にしてください。"] = "A path cannot contain * or ?. To use wildcards, set the type to \"Wildcard\".";
            d["既に追加されています。"] = "This item has already been added.";
            d["重複"] = "Duplicate";
            d["削除する項目を選択してください。"] = "Select the items to delete.";
            d["除外設定を保存しました。"] = "Exclusions saved.";
            d["除外設定の保存に失敗しました"] = "Failed to save exclusions";

            // ---- 設定：一般 ----
            d["一般"] = "General";
            d["起動と見た目の設定です"] = "Startup and appearance settings";
            d["起動と常駐"] = "Startup and system tray";
            d["Windows のサインイン時に起動して、タスクトレイに常駐する"] = "Start when I sign in to Windows and stay in the system tray";
            d["ウィンドウは出さずにトレイで待機します。アイコンをクリックすると開きます"] = "Waits in the tray without opening a window. Click the icon to open it";
            d["自動起動の設定に失敗しました"] = "Failed to set up automatic startup";
            d["ウィンドウを閉じたり最小化したりしても、終了せずにタスクトレイに常駐します（終了はトレイのメニューから）"] = "Closing or minimizing the window keeps the app running in the system tray (exit from the tray menu)";
            d["テーマ"] = "Theme";
            d["ダークモード"] = "Dark mode";
            d["左下のボタンでも切り替えられます（起動時は Windows の設定に合わせます）"] = "You can also switch with the button at the bottom left (follows the Windows setting at startup)";

            // ---- 設定：アップデート ----
            d["アップデート"] = "Updates";
            d["今のバージョン: {0}"] = "Current version: {0}";
            d["新しいバージョン"] = "New version";
            d["GitHub で公開されている最新版を確認します"] = "Checks for the latest release published on GitHub";
            d["更新を確認"] = "Check for updates";
            d["更新する"] = "Update";
            d["自動で確認"] = "Automatic checks";
            d["新しいバージョンを自動で確認する（1日1回）"] = "Check for new versions automatically (once a day)";
            d["見つかったらトレイの通知でお知らせします。「更新する」を押すと、ダウンロードからインストールまで自動で行います"] = "You'll get a tray notification when one is found. Clicking \"Update\" downloads and installs it automatically";
            d["更新前のバージョンは %LocalAppData%\\FilesBackup\\InstallBackup に保存します"] = "The previous version is kept in %LocalAppData%\\FilesBackup\\InstallBackup";

            // ---- 設定：保護とネットワーク ----
            d["保護とネットワーク"] = "Protection and network";
            d["手動実行とスケジュールによる自動実行の両方に適用されます（変更はすぐに保存されます）"] = "Applies to both manual and scheduled runs (changes are saved immediately)";
            d["前の版を残す（世代管理）"] = "Keep previous versions (versioning)";
            d["コピー元のファイルが壊れたり、ランサムウェアで暗号化されたりしても、上書きされる前の版から戻せます"] = "Even if source files are corrupted or encrypted by ransomware, you can restore the version from before they were overwritten";
            d["上書き・削除する前のファイルを残す"] = "Keep files before they are overwritten or deleted";
            d["コピー先の {0}\\日時\\ に移します（隠しフォルダ）。ミラーモードで削除するファイルも、ここに移します"] = "Moves them to {0}\\<date-time>\\ in the destination (a hidden folder). Files deleted in mirror mode are moved there too";
            d["{0} 日"] = "{0} days";
            d["保持する期間"] = "Keep for";
            d["これより古い版は、次のバックアップのときに削除します"] = "Older versions are deleted on the next backup";
            d["容量の上限"] = "Size limit";
            d["超えたら古い版から削除します（コピー先ごと。最新の版は残します）"] = "Oldest versions are deleted first (per destination; the latest is kept)";
            d["上限より大きいファイルは、上書きするときに前の版を残しません。上限なしでは、保持期間だけで整理します"] = "Overwriting a file larger than the limit keeps no previous version. No limit = retention period only";
            d["ネットワークドライブ（NAS）"] = "Network drives (NAS)";
            d["Z: などの割り当てを覚えておき、管理者権限の自動実行でも \\\\サーバー\\共有 として使います"] = "Remembers mappings such as Z: so that automatic runs with administrator rights can use them as \\\\server\\share";
            d["覚えているネットワークドライブはありません"] = "No network drives remembered";
            d["覚えている割り当て: "] = "Remembered mappings: ";
            d["、"] = ", ";
            d["割り当てを読み込み直す"] = "Reload mappings";
            d["NAS で使えない名前を、使える名前に変えて保存する"] = "Rename files whose names the NAS cannot store";
            d["長すぎる名前や末尾のピリオドなど。名前の先頭を残して ~識別子 を付けます（ログに記録）"] = "Such as names that are too long or end with a period. Keeps the start of the name and appends ~ID (recorded in the log)";
            d["接続できない場合は、ファイルごとのエラーにせず「延期」にします。スケジュール実行では最大 10 分、接続を待ちます"] = "If the drive cannot be reached, the backup is marked \"Postponed\" instead of reporting an error for each file. Scheduled runs wait up to 10 minutes for the connection";
            d["認証が必要な NAS は、Windows の「資格情報マネージャー」にユーザー名とパスワードを登録してください"] = "For a NAS that requires sign-in, save the user name and password in Windows Credential Manager";
            d["OneDrive・Google ドライブ"] = "OneDrive / Google Drive";
            d["「オンラインのみ」のファイル（クラウドにだけあり、PC にはまだ無いファイル）の扱いです"] = "How to handle online-only files (files that are in the cloud but not yet on this PC)";
            d["オンラインのみのファイルもダウンロードしてコピーする"] = "Download and copy online-only files too";
            d["オフ（おすすめ）：スキップします。オン：読むたびにダウンロードが始まるので、ディスクと回線を大量に使うことがあります"] = "Off (recommended): skip them. On: each read starts a download, which may use a lot of disk space and bandwidth";
            d["Z: などの割り当てを覚えておき、自動実行でも \\\\サーバー\\共有 として使います"] = "Remembers mappings such as Z: so that automatic runs can use them as \\\\server\\share";
            d["ロックされていて読めないファイルはコピーせず、件数を結果に表示します。使用しているアプリを閉じてから実行してください"] = "Locked files that cannot be read are not copied, and the result shows how many there were. Close the apps using them before running a backup";
            d["使用中のファイル"] = "Files in use";
            d["Outlook のデータファイルや開いたままの Excel など、ほかのアプリがロックしているファイルです"] = "Files locked by other apps, such as Outlook data files or open Excel workbooks";
            d["使用中のファイルを、スナップショット（ボリューム シャドウ コピー）から読む"] = "Read files in use from a snapshot (Volume Shadow Copy)";
            d["管理者権限で動くとき（スケジュールの自動実行は最高特権）だけ使えます。ロックされたファイルに出会ったときに作り、終わったら削除します"] = "Only works when running with administrator rights (scheduled runs use highest privileges). Created when a locked file is found and deleted afterwards";
            d["コピーの確認"] = "Copy verification";
            d["コピーした後に、内容が一致するか確かめる"] = "Verify contents after copying";
            d["コピー元とコピー先を読み直して SHA-256 で比べます。確実になりますが、コピーにかかる時間が増えます"] = "Re-reads the source and destination and compares them with SHA-256. More reliable, but copying takes longer";
            d["しない"] = "Off";
            d["{0} 回で一巡"] = "{0}-run cycle";
            d["保存先の定期検証"] = "Periodic check";
            d["実行のたびに一部のファイルを読み直し、保存後に壊れていないか確かめます（違えばコピーし直す）"] = "Each run re-reads some backed-up files to check they are not corrupted (and copies them again if they differ)";
            d["コピーの速さ"] = "Copy speed";
            d["Wi-Fi 経由の NAS などで、回線を使い切らないように上限を決められます"] = "Set a limit so copying does not use up all the bandwidth, e.g. to a NAS over Wi-Fi";
            d["上限なし"] = "No limit";
            d["{0} MB/秒"] = "{0} MB/s";
            d["速さの上限"] = "Speed limit";
            d["すべてのコピーの合計の速さです"] = "Total speed across all copies";

            // ---- 設定：保存先 ----
            d["保存先"] = "Data location";
            d["設定・ログ・履歴の保存場所です"] = "Where settings, logs and history are stored";
            d["保存先のフォルダ"] = "Data folder";
            d["フォルダを開く"] = "Open folder";
            d["管理者運用モード：全ユーザー共通の保存先を使っています。設定の変更には管理者権限が必要です。"] = "Admin-managed mode: using a data folder shared by all users. Changing settings requires administrator rights.";
            d["管理者運用モード：全ユーザー共通の保存先を使っています。Microsoft Store 版からは設定を変更できません。"] = "Admin-managed mode: using a data folder shared by all users. Settings cannot be changed from the Microsoft Store version.";
            d["共通の設定をコピーして、このユーザーの保存先に切り替えると、設定を変更できるようになります（管理者権限は不要です）"] = "Copy the shared settings and switch to this user's data folder to be able to change them (no administrator rights needed)";
            d["このユーザーの保存先に切り替える"] = "Switch to this user's data folder";
            d["共通の設定（%ProgramData%\\FilesBackup）は変更も削除もしません。ほかのユーザーには影響しません"] = "The shared settings (%ProgramData%\\FilesBackup) are not changed or deleted. Other users are not affected";
            d["共通の設定をこのユーザーの保存先（{0}）にコピーし、以後はそちらを使います。このユーザーの保存先に以前の設定が残っている場合は、共通の設定で置き換えます。\n共通の設定は、そのまま残ります。\n\n切り替えてアプリを再起動しますか？"] = "The shared settings will be copied to this user's data folder ({0}), which will be used from then on. Any earlier settings in this user's data folder will be replaced by the shared settings.\nThe shared settings are left as they are.\n\nSwitch and restart the app?";
            d["ユーザーごとの保存先を使っています。"] = "Using a per-user data folder.";
            d["管理者運用モード"] = "Admin-managed mode";
            d["PC の管理者が設定を管理し、全ユーザーで共通の設定を使う場合に使います"] = "Use this when the PC administrator manages the settings and all users share them";
            d["全ユーザー共通の保存先（%ProgramData%\\FilesBackup）を使う"] = "Use a data folder shared by all users (%ProgramData%\\FilesBackup)";
            d["切り替えには管理者権限が必要です。切り替え後にアプリを再起動します"] = "Switching requires administrator rights. The app restarts after switching";
            d["バックアップの実行中や、保存していない変更があるときは切り替えられません。"] = "You cannot switch while a backup is running or while there are unsaved changes.";
            d["切り替えには管理者権限が必要です。管理者としてアプリを再起動しますか？"] = "Switching requires administrator rights. Restart the app as administrator?";
            d["現在の設定と履歴を %ProgramData%\\FilesBackup にコピーし、全ユーザー共通の設定に切り替えます。\n以後、設定の変更には管理者権限が必要です。\n\n切り替えてアプリを再起動しますか？"] = "Your current settings and history will be copied to %ProgramData%\\FilesBackup and shared by all users.\nFrom then on, changing settings requires administrator rights.\n\nSwitch and restart the app?";
            d["共通の設定を、このユーザーの保存先（%LocalAppData%\\FilesBackup）にコピーして戻します。\n\n切り替えてアプリを再起動しますか？"] = "The shared settings will be copied back to this user's data folder (%LocalAppData%\\FilesBackup).\n\nSwitch and restart the app?";
            d["切り替えに失敗しました"] = "Failed to switch";

            // ---- 設定：インポート/エクスポート ----
            d["インポート/エクスポート"] = "Import/Export";
            d["すべての設定を1つの JSON ファイルにまとめて保存・読み込みします"] = "Save or load all settings as a single JSON file";
            d["設定ファイル"] = "Settings file";
            d["バックアップ・除外・スケジュール・オプションの設定が対象です（履歴は含みません）"] = "Includes backup, exclusion, schedule and option settings (not history)";
            d["設定をエクスポート"] = "Export settings";
            d["設定をインポート"] = "Import settings";
            d["ファイルの形式は README の「インポート/エクスポートの形式」に記載しています"] = "The file format is described in the README (import/export format section)";
            d["保存されていない変更があります。各ページで保存してからエクスポートしてください。"] = "There are unsaved changes. Save them on each page before exporting.";
            d["JSON ファイル (*.json)|*.json"] = "JSON files (*.json)|*.json";
            d["設定をエクスポートしました。\n{0}"] = "Settings exported.\n{0}";
            d["エクスポートに失敗しました"] = "Export failed";
            d["バックアップ実行中はインポートできません。"] = "You cannot import while a backup is running.";
            d["JSON ファイル (*.json)|*.json|すべてのファイル (*.*)|*.*"] = "JSON files (*.json)|*.json|All files (*.*)|*.*";
            d["読み込めませんでした。\n\n"] = "Could not read the file.\n\n";
            d["インポート"] = "Import";
            d["次の設定で、現在の設定を上書きします。よろしいですか？\n\n"] = "Your current settings will be overwritten with the following. Continue?\n\n";
            d["・バックアップ設定: {0} 件\n"] = "• Backup sets: {0}\n";
            d["・除外設定: {0} 件\n"] = "• Exclusions: {0}\n";
            d["・スケジュール: {0}\n"] = "• Schedule: {0}\n";
            d["含まれていません（現在の設定のまま）"] = "Not included (current schedule is kept)";
            d["・ミラーモード: {0}\n"] = "• Mirror mode: {0}\n";
            d["有効（個別に無効: {0} 件）"] = "On ({0} job(s) overridden to Off)";
            d["無効（個別に有効: {0} 件）"] = "Off ({0} job(s) overridden to On)";
            d["有効"] = "On";
            d["無効"] = "Off";
            d["（エクスポート日時: {0:yyyy/MM/dd HH:mm}）"] = "(Exported: {0:yyyy/MM/dd HH:mm})";
            d["インポートに失敗しました"] = "Import failed";
            d["読み込んだスケジュールをタスク スケジューラに登録しますか？"] = "Register the imported schedule with Task Scheduler?";
            d["インポートしました。"] = "Settings imported.";

            // ---- 設定：実行権限・バージョン情報 ----
            d["実行権限"] = "Privileges";
            d["通常は管理者権限なしで動きます"] = "Normally runs without administrator rights";
            d["現在の権限"] = "Current privileges";
            d["管理者として実行しています"] = "Running as administrator";
            d["標準ユーザーとして実行しています"] = "Running as a standard user";
            d["管理者として再起動"] = "Restart as administrator";
            d["次のパスワードは引き継げませんでした。再起動後に「設定」で入力し直してください。\n\n{0}"] = "The following passwords could not be carried over. After the restart, enter them again in Settings.\n\n{0}";
            d["通知メールの SMTP パスワード"] = "SMTP password for notification email";
            d["暗号化アーカイブのパスワード"] = "Password for encrypted archives";
            d["設定を読み込めませんでした（パスワードの移行をスキップします）: {0}"] = "Could not read the settings (skipping password migration): {0}";
            d["管理者権限が必要なフォルダのバックアップ、最高特権でのスケジュール登録、管理者運用モードの切り替えに使います"] = "Needed to back up folders that require administrator rights, register a schedule with highest privileges, and switch admin-managed mode";
            d["バージョン情報"] = "About";
            d["バージョン {0}"] = "Version {0}";
            d["GitHub を開く"] = "Open GitHub";
            d["Ko-fi で支援する"] = "Support on Ko-fi";
            d["設定・ログ・履歴: {0}"] = "Settings, logs and history: {0}";
            d["実行ファイル: {0}"] = "Executable: {0}";
            d["フォルダを開けませんでした"] = "Could not open the folder";
            d["開けませんでした"] = "Could not open";
            d["保存されていない変更があります。保存せずに再起動しますか？"] = "There are unsaved changes. Restart without saving?";
            d["バックアップ実行中は再起動できません。"] = "You cannot restart while a backup is running.";
            d["再起動できませんでした"] = "Could not restart";

            // ---- トレイ・起動時・終了時 ----
            d["バックアップまたはアップデートの実行中は表示を切り替えられません。"] = "You cannot change the language while a backup or update is running.";
            d["開く"] = "Open";
            d["今すぐバックアップ"] = "Back up now";
            d["バックアップを中止"] = "Stop backup";
            d["終了"] = "Exit";
            d["タスクトレイで動いています。アイコンをクリックすると開きます。"] = "FilesBackup is running in the system tray. Click the icon to open it.";
            d["バックアップ実行中です。中止してから終了してください。"] = "A backup is running. Stop it before exiting.";
            d["保存されていない変更があります。保存せずに終了しますか？"] = "There are unsaved changes. Exit without saving?";
            d["バックアップ実行中です。完了または中止してから閉じてください。"] = "A backup is running. Wait for it to finish or stop it before closing.";
            d["保存されていない変更があります。保存せずに閉じますか？"] = "There are unsaved changes. Close without saving?";
            d["アップデートしました"] = "Updated";
            d["FilesBackup {0} に更新しました。"] = "FilesBackup was updated to {0}.";
            d["アップデートに失敗しました"] = "Update failed";
            d["予定のバックアップが実行されていません"] = "A scheduled backup was missed";
            d["{0:MM/dd HH:mm} の予定が実行されていません。クリックすると今すぐ実行します。"] = "The backup scheduled for {0:MM/dd HH:mm} did not run. Click to run it now.";
            d["{0:yyyy/MM/dd HH:mm} に予定されていたバックアップが実行されていません。\n今すぐ実行しますか？"] = "The backup scheduled for {0:yyyy/MM/dd HH:mm} did not run.\nRun it now?";
            d["予定のバックアップ"] = "Scheduled backup";

            // ---- アップデート ----
            d["更新を確認しています..."] = "Checking for updates...";
            d["更新を確認できませんでした（{0}）"] = "Could not check for updates ({0})";
            d["更新を確認できませんでした。\n{0}"] = "Could not check for updates.\n{0}";
            d["最新のバージョン（{0}）を使っています。"] = "You are using the latest version ({0}).";
            d["新しいバージョンがあります"] = "A new version is available";
            d["FilesBackup {0} が公開されています。クリックすると更新できます。"] = "FilesBackup {0} is available. Click to update.";
            d["新しいバージョン {0} が公開されています（今のバージョン: {1}）"] = "Version {0} is available (current version: {1})";
            d["（最終確認: {0:MM/dd HH:mm}）"] = " (last checked: {0:MM/dd HH:mm})";
            d["新しいバージョン {0} があります。「更新する」で、ダウンロードからインストールまで自動で行います。"] = "Version {0} is available. Click \"Update\" to download and install it automatically.";
            d["最新のバージョンを使っています{0}"] = "You are using the latest version{0}";
            d["バックアップの実行中は更新できません。終わってからもう一度お試しください。"] = "You cannot update while a backup is running. Try again after it finishes.";
            d["保存されていない変更があります。保存せずに更新しますか？"] = "There are unsaved changes. Update without saving?";
            d["\n\nインストール先への書き込みに管理者権限が必要なため、確認の画面（UAC）が表示されます。"] = "\n\nWriting to the install folder requires administrator rights, so a confirmation prompt (UAC) will appear.";
            d["FilesBackup を {0} に更新します。\n\n"] = "FilesBackup will be updated to {0}.\n\n";
            d["ダウンロードが終わるとアプリをいったん終了し、ファイルを入れ替えてから自動で起動し直します。"] = "When the download finishes, the app closes, replaces its files and restarts automatically. ";
            d["設定・履歴はそのまま引き継がれ、今のバージョンは控えとして保存します。"] = "Your settings and history are kept, and the current version is saved as a backup copy.";
            d["ダウンロードしています..."] = "Downloading...";
            d["ダウンロードしています... {0:P0}"] = "Downloading... {0:P0}";
            d["インストールを開始します..."] = "Starting installation...";
            d["管理者権限の確認がキャンセルされたため、更新しませんでした。"] = "The update was not installed because the administrator prompt was cancelled.";

            // ---- 書式・補助 ----
            d["（未設定）"] = "(not set)";
            d["{0}時間{1}分"] = "{0}h {1}m";
            d["{0}分{1}秒"] = "{0}m {1}s";
            d["{0:F1}秒"] = "{0:F1}s";
        }
    }
}
