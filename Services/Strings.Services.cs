namespace FilesBackup.Services
{
    // 英語の対応表：Services（バックアップの処理・通知・復元・スケジュール・更新）の文言とログ
    public static partial class L
    {
        static partial void RegisterServices(Dictionary<string, string> d)
        {
            // AlertService
            d["まだ実行していません"] = "Not run yet";
            d["エラー {0:N0} 件"] = "{0:N0} errors";
            d["（{0}）"] = " ({0})";
            d["{0:M/d HH:mm} のバックアップが失敗しました"] = "The backup at {0:M/d HH:mm} failed";
            d["保存先の空き容量が残りわずかです"] = "The backup destination is running out of space";
            d["{0} 日間、バックアップが成功していません"] = "No successful backup for {0} days";
            d["最後に成功: {0}"] = "Last success: {0}";
            d["なし"] = "None";
            d["PC の電源が切れていた、スケジュールが無効になっている、などが考えられます。"] = "The PC may have been turned off, or the schedule may be disabled.";
            d["正常"] = "OK";
            d["失敗の通知メールを送信しました: {0}"] = "Sent a failure notification email: {0}";
            d["通知メールを送信できませんでした"] = "Could not send the notification email";
            d["詳しくは FilesBackup の「履歴」またはログを確認してください。"] = "For details, check History or the logs in FilesBackup.";
            d["ログ: {0}"] = "Logs: {0}";
            d["SMTP サーバーと宛先を設定してください"] = "Set the SMTP server and the recipient";
            d["最後の実行（{0:M/d HH:mm}）は失敗しました。"] = "The last run ({0:M/d HH:mm}) failed.";
            d["通知の状態を保存できないため、通知メールを送信しませんでした"] = "The notification email was not sent because the notification state cannot be saved";
            d["通知の状態を保存できませんでした: {0}"] = "Could not save the notification state: {0}";
            d["SMTP のポート番号は 1〜65535 で指定してください（{0}）"] = "The SMTP port must be between 1 and 65535 ({0})";
            d["ポート 465 は SSL/TLS での接続専用です。「暗号化して送る」をオンにするか、別のポートを指定してください"] = "Port 465 only accepts SSL/TLS connections. Turn on \"Use encryption\" or use another port";
            d["英数字以外の文字を含むメールアドレスには対応していません: {0}"] = "Email addresses with non-ASCII characters are not supported: {0}";
            d["SMTP サーバー（{0}:{1}）が時間内に応答しませんでした。サーバー名とポートを確認してください"] = "The SMTP server ({0}:{1}) did not respond in time. Check the server name and port";
            d["SMTP サーバー（{0}:{1}）と SSL/TLS で安全に接続できませんでした。サーバー名・ポートと、サーバーの証明書を確認してください: {2}"] = "Could not establish a secure SSL/TLS connection to the SMTP server ({0}:{1}). Check the server name, the port and the server's certificate: {2}";
            d["SMTP サーバーが、対応している認証方式（PLAIN・LOGIN）を受け付けていません"] = "The SMTP server does not accept a supported authentication method (PLAIN or LOGIN)";
            d["SMTP サーバーの認証に失敗しました。ユーザー名とパスワードを確認してください: {0}"] = "SMTP authentication failed. Check the user name and password: {0}";
            d["SMTP サーバーが宛先を拒否しました: {0}"] = "The SMTP server rejected the recipient: {0}";
            d["SMTP サーバーがエラーを返しました: {0}"] = "The SMTP server returned an error: {0}";
            d["SMTP サーバーが接続を切りました"] = "The SMTP server closed the connection";
            d["SMTP サーバーの応答を解釈できませんでした"] = "Could not understand the SMTP server's response";
            d["「送信元」にメールアドレスを設定してください"] = "Set an email address in \"From\"";
            d["送信元がメールアドレスの形式ではありません: {0}\n「送信元」にメールアドレスを設定してください"] = "The sender is not an email address: {0}\nSet an email address in \"From\"";
            d["宛先がメールアドレスの形式ではありません: {0}"] = "The recipient is not an email address: {0}";
            d["保存されている SMTP のパスワードを復号できません（別のユーザーや別の PC で保存した可能性があります）。パスワードを入力し直して保存してください"] = "The saved SMTP password cannot be decrypted (it may have been saved by another user or on another PC). Enter the password again and save";

            // AutoRunPolicy
            d["自動バックアップの開始"] = "Starting the automatic backup";
            d["失敗を履歴に記録できませんでした"] = "Could not record the failure in the history";

            // AppPaths
            d["設定を移行しました: {0} → {1}"] = "Migrated settings: {0} → {1}";
            d["設定の移行に失敗しました"] = "Failed to migrate settings";
            d["FilesBackup の設定・ログ・履歴をこのフォルダに保存します。このファイルを削除すると、ユーザー単位の保存先に戻ります。"] = "FilesBackup saves its settings, logs and history in this folder. Delete this file to go back to per-user storage.";

            // ArchiveService
            d["暗号化アーカイブのパスワードが設定されていない（または、この PC・ユーザーでは読めない）ため作成しませんでした"] = "Encrypted archive not created: no password is set (or it cannot be read on this PC / by this user)";
            d["コピー元が見つかりません: {0}"] = "Source not found: {0}";
            d["暗号化アーカイブ: フォルダを読み取れません: {0} - {1}"] = "Encrypted archive: cannot read folder: {0} - {1}";
            d["暗号化アーカイブを作成中: {0:N0} 件"] = "Creating encrypted archive: {0:N0} files";
            d["暗号化アーカイブ: 読み取れないファイルをスキップ: {0} - {1}"] = "Encrypted archive: skipped unreadable file: {0} - {1}";
            d["暗号化アーカイブを作成: {0}（{1:N0} 件, {2}）"] = "Created encrypted archive: {0} ({1:N0} files, {2})";
            d[" / 読み取れないファイル {0:N0} 件"] = " / {0:N0} unreadable files";
            d["古い暗号化アーカイブを削除できませんでした: {0} - {1}"] = "Could not delete old encrypted archive: {0} - {1}";
            d["暗号化アーカイブの保存先がコピー元の中にあるため作成しませんでした（保存先をコピー元の外にするか、除外してください）: {0}"] = "Encrypted archive not created: the archive folder is inside the source (choose a folder outside the source, or exclude it): {0}";
            d["暗号化アーカイブ: 読み取りの途中で失敗しました（ZIP 内のこのファイルは不完全です）: {0} - {1}"] = "Encrypted archive: reading failed partway (this file is incomplete in the ZIP): {0} - {1}";
            d["暗号化アーカイブを作りません（コピー元が除外設定に含まれています）: {0}"] = "Encrypted archive not created (the source is excluded by the exclusion settings): {0}";

            // BackupManager: validation
            d["設定ファイルが見つかりません"] = "Settings file not found";
            d["コピー先がコピー元の配下になっています: {0} → {1}"] = "The destination is inside the source: {0} → {1}";
            d["コピー先がシステムドライブ直下です: {0}"] = "The destination is the root of the system drive: {0}";
            d["コピー先がシステムの保護領域です: {0}（{1}）"] = "The destination is a protected system location: {0} ({1})";
            d["パスが不正です: {0} → {1}（{2}）"] = "Invalid path: {0} → {1} ({2})";
            d["コピー元とコピー先が重なっています: {0} → {1}"] = "The source and destination overlap: {0} → {1}";
            d["コピー先が他の設定のコピー先と重なっています: {0} と {1}"] = "The destination overlaps another entry's destination: {0} and {1}";
            d["コピー先が他の設定のコピー元と重なっています: {0} と {1}"] = "The destination overlaps another entry's source: {0} and {1}";
            d["バックアップ設定がありません。"] = "No backup entries.";
            d["コピー元またはコピー先が空の設定があります（実行時はスキップします）。"] = "Some entries have an empty source or destination (they will be skipped).";
            d["コピー元に接続できません（実行時は延期します）: {0}（{1}）"] = "Cannot connect to the source (will be postponed): {0} ({1})";
            d["コピー元が見つかりません（実行時はスキップします）: {0}"] = "Source not found (will be skipped): {0}";
            d["コピー先に接続できません（実行時は延期します）: {0}（{1}）"] = "Cannot connect to the destination (will be postponed): {0} ({1})";
            d["コピー先に書き込めません: {0}（{1}）"] = "Cannot write to the destination: {0} ({1})";
            d["ミラーモードを適用しません（{0}）"] = "Mirror mode will not be applied ({0})";
            d["同じコピー先（{0}）を使う設定の間で前の版の保持期間が異なるため、最も長い {1} 日を適用します"] = "Jobs sharing the same destination ({0}) have different version retention periods, so the longest period ({1} days) will be used";
            d["同じコピー先（{0}）を使う設定の間で前の版の容量の上限が異なるため、上限なしを適用します"] = "Jobs sharing the same destination ({0}) have different version size limits, so no limit will be applied";
            d["同じコピー先（{0}）を使う設定の間で前の版の容量の上限が異なるため、最も大きい上限（{1}）を適用します"] = "Jobs sharing the same destination ({0}) have different version size limits, so the largest limit ({1}) will be used";
            d["フォルダがありません"] = "The folder does not exist";

            // BackupManager: run
            d["プレビュー"] = "Preview";
            d["バックアップ"] = "Backup";
            d["=== {0}開始 ==="] = "=== {0} started ===";
            d["ミラーモードを適用しません: {0}"] = "Mirror mode not applied: {0}";
            d["コピーの速さを {0}/秒 までに抑えます"] = "Limiting copy speed to {0}/s";
            d["中止しました: {0} -> {1}"] = "Cancelled: {0} -> {1}";
            d["タスクの実行に失敗しました: {0} -> {1}"] = "Task failed: {0} -> {1}";
            d["=== {0}中止: コピー{1}件, スキップ{2}件, 削除{3}件, エラー{4}件 ({5:F1}秒, {6}) ==="] = "=== {0} cancelled: {1} copied, {2} skipped, {3} deleted, {4} errors ({5:F1}s, {6}) ===";
            d["=== {0}完了: コピー{1}件, スキップ{2}件, 削除{3}件, エラー{4}件 ({5:F1}秒, {6}) ==="] = "=== {0} completed: {1} copied, {2} skipped, {3} deleted, {4} errors ({5:F1}s, {6}) ===";
            d["暗号化アーカイブの保存先が設定されていないため、作成しませんでした"] = "Encrypted archive not created: no destination folder is set";
            d["{0} → 暗号化アーカイブ"] = "{0} → encrypted archive";
            d[" / 古いアーカイブを {0} 件削除"] = " / deleted {0} old archives";
            d["暗号化アーカイブを作成できませんでした: {0}"] = "Could not create encrypted archive: {0}";
            d["コピー元またはコピー先が空です"] = "The source or destination is empty";
            d["スキップ（コピー元またはコピー先が空）"] = "Skipped (empty source or destination)";
            d["スキップ（危険な設定）: {0}"] = "Skipped (unsafe setting): {0}";
            d["ネットワークドライブを UNC パスで扱います: {0} -> {1}"] = "Using UNC paths for network drives: {0} -> {1}";
            d["コピー元に接続できないため、最大 {0:0} 分待ちます: {1}"] = "Cannot connect to the source; waiting up to {0:0} min: {1}";
            d["コピー先に接続できないため、最大 {0:0} 分待ちます: {1}"] = "Cannot connect to the destination; waiting up to {0:0} min: {1}";
            d["コピー元への接続を待っています…（{0}）"] = "Waiting for the source to connect… ({0})";
            d["コピー先への接続を待っています…（{0}）"] = "Waiting for the destination to connect… ({0})";
            d["コピー元に接続できません: {0}"] = "Cannot connect to the source: {0}";
            d["コピー先に接続できません: {0}"] = "Cannot connect to the destination: {0}";
            d["延期（コピー元に接続できません）: {0} - {1}"] = "Postponed (cannot connect to the source): {0} - {1}";
            d["延期（コピー先に接続できません）: {0} - {1}"] = "Postponed (cannot connect to the destination): {0} - {1}";
            d["コピー元が見つかりません"] = "Source not found";
            d["スキップ（コピー元が見つかりません）: {0}"] = "Skipped (source not found): {0}";
            d["コピー元が除外設定に含まれています"] = "The source is excluded by the exclusion settings";
            d["スキップ（コピー元が除外設定に含まれています）: {0}"] = "Skipped (source is excluded): {0}";
            d["並列数 {0}"] = "parallelism {0}";
            d["並列数 自動→{0}（{1}）"] = "parallelism auto→{0} ({1})";
            d["処理中: {0} -> {1}（{2}）"] = "Processing: {0} -> {1} ({2})";
            d["（ミラーモード）"] = " (mirror mode)";
            d["（プレビュー）"] = " (preview)";
            d["ディスク容量不足: {0} 空き{1}, 必要{2}"] = "Not enough disk space: {0} free {1}, needed {2}";
            d["スキップ（ディスク容量不足）: {0} -> {1}"] = "Skipped (not enough disk space): {0} -> {1}";
            d["ディスク容量不足のため中断: {0}（空き {1} / 必要 {2}）"] = "Stopped, not enough disk space: {0} (free {1} / needed {2})";
            d["空き {0} / 必要 {1}"] = "Free {0} / needed {1}";
            d["コピー元を読み取れません: {0}"] = "Cannot read the source: {0}";
            d["フォルダを読み取れません（スキップ）: {0} - {1}"] = "Cannot read folder (skipped): {0} - {1}";
            d["コピー先フォルダを読み取れません: {0} - {1}"] = "Cannot read destination folder: {0} - {1}";
            d["名前を変換して保存: {0} → {1}"] = "Saved under a converted name: {0} → {1}";
            d["循環するジャンクション/シンボリックリンクをスキップ: {0} -> {1}"] = "Skipped circular junction/symbolic link: {0} -> {1}";
            d["途中で接続が切れたため中断しました（次回の実行で続きからコピーします）"] = "Stopped because the connection was lost (the next run will resume)";
            d["中断（接続が切れました）: {0} -> {1}"] = "Stopped (connection lost): {0} -> {1}";
            d["コピー元にコピー対象のファイルが無いため、ミラーによる削除を行いません（ドライブの接続間違いの可能性）: {0}"] = "The source has no files to copy, so mirror deletion was not performed (the wrong drive may be connected): {0}";
            d["コピー元にコピー対象のファイルが無いためミラー削除を中止: {0}"] = "Mirror deletion cancelled because the source has no files to copy: {0}";

            // BackupManager: result notes
            d["コピー先で使えない名前のファイル {0:N0} 件（NAS などは名前やパスの長さ、使える文字に制限があります）"] = "{0:N0} files have names the destination cannot use (NAS devices and similar limit name/path length and allowed characters)";
            d["。一覧: {0}"] = ". List: {0}";
            d["使用中のファイル {0:N0} 件をスナップショットから取得"] = "Read {0:N0} in-use files from a snapshot";
            d["使用中でコピーできなかったファイル {0:N0} 件"] = "{0:N0} files could not be copied because they were in use";
            d["。例: {0}"] = ". Example: {0}";
            d["コピー先へのアクセスが拒否されたファイル {0:N0} 件（NAS などのフォルダの所有者や書き込み権限を確認してください{1}）"] = "{0:N0} files were denied access at the destination (check folder ownership and write permissions on the NAS or share{1})";
            d["コピー先へのアクセスが拒否されたファイル {0:N0} 件（コピー先フォルダの書き込み権限や読み取り専用の設定を確認してください{1}）"] = "{0:N0} files were denied access at the destination (check write permissions and read-only settings on the destination folder{1})";
            d[", 書込権限エラー{0}件"] = ", {0} permission errors";
            d["（管理者権限で動く自動実行では、スナップショットから取得します）"] = " (scheduled runs with administrator rights read them from a snapshot)";
            d["（使用しているアプリを閉じてから、もう一度実行してください）"] = " (close the apps using them and run the backup again)";
            d["（「使用中のファイルをスナップショットから読む」をオンにすると取得できます）"] = " (turn on \"Read in-use files from a snapshot\" to copy them)";
            d["定期検証 {0:N0} 件のうち、内容が違った {1:N0} 件をコピーし直しました"] = "Verification: {0:N0} files checked, {1:N0} with different content were copied again";
            d["定期検証 {0:N0} 件：すべて一致"] = "Verification: {0:N0} files checked, all match";
            d["名前を変換して保存 {0:N0} 件（NAS で使えない名前のため。変換内容はログに記録）"] = "Saved {0:N0} files under converted names (names not allowed on the NAS; see the log for details)";
            d["オンラインのみのファイル {0:N0} 件をスキップ（クラウドから未ダウンロード）"] = "Skipped {0:N0} online-only files (not downloaded from the cloud)";
            d["前の版を {0:N0} 件保存（{1}）"] = "Kept {0:N0} previous versions ({1})";
            d["読み取れないフォルダ {0:N0} 件をスキップ"] = "Skipped {0:N0} unreadable folders";
            d["エラーが多いため、ログには先頭 {0} 件だけ詳細を記録"] = "Too many errors; only the first {0} are logged in detail";
            d["完了: コピー{0}件, スキップ{1}件"] = "Done: {0} copied, {1} skipped";
            d[", 削除{0}件"] = ", {0} deleted";
            d[", リンク除外{0}件"] = ", {0} links skipped";
            d[", 読取不可フォルダ{0}件"] = ", {0} unreadable folders";
            d[", 前の版を保存{0}件"] = ", {0} previous versions kept";
            d[", オンラインのみ{0}件"] = ", {0} online-only";
            d[", 名前変換{0}件"] = ", {0} renamed";
            d[", スナップショットから{0}件"] = ", {0} from snapshot";
            d[", 定期検証{0}件（不一致{1}件）"] = ", {0} verified ({1} mismatched)";

            // BackupManager: copy
            d["コピー先で使えない名前: "] = "Name not allowed at the destination: ";
            d["コピーエラー: {0}"] = "Copy error: {0}";
            d["エラーが多いため、以降のエラーはログへの記録を省略します（件数は集計します）"] = "Too many errors; further errors will not be logged (they are still counted)";
            d["定期検証: コピー先の内容がコピー元と違うため、コピーし直します: {0}"] = "Verification: the destination differs from the source, copying again: {0}";
            d["検証中: {0}"] = "Verifying: {0}";
            d["# コピー先で使えない名前・長すぎるパスのファイル: {0} -> {1}"] = "# Files with names the destination cannot use or paths that are too long: {0} -> {1}";
            d["# パスの文字数 / いちばん長い名前の UTF-8 バイト数 / コピー先のパス"] = "# Path length (characters) / UTF-8 bytes of the longest name / destination path";
            d["# NAS では多くの場合、1つの名前は 255 バイトまでです。深いフォルダは名前を短くするか、浅い場所へ移してください"] = "# Most NAS devices allow up to 255 bytes per name. Shorten names in deep folders or move them to a shallower location";
            d["使えない名前の一覧を書き出せませんでした: {0}"] = "Could not write the list of unsupported names: {0}";
            d["コピー後の確認で、コピー元とコピー先の内容が一致しません（コピー中に変更された可能性があります）"] = "After copying, the source and destination contents do not match (the file may have changed during the copy)";
            d["失敗後の元ファイル復元に失敗しました（前の版は {0} に残っています）: {1}"] = "Could not restore the original file after the failure (the previous version is kept in {0}): {1}";
            d["前の版を残せませんでした（そのまま上書きします）: {0} - {1}"] = "Could not keep the previous version (overwriting it): {0} - {1}";
            d["接続が何度も切れるため、この設定を中断します"] = "The connection keeps dropping; stopping this entry";
            d["接続が切れました。再接続を最大 {0:0} 分待ちます: {1} -> {2}"] = "Connection lost. Waiting up to {0:0} min to reconnect: {1} -> {2}";
            d["接続が切れました。再接続を待っています…"] = "Connection lost. Waiting to reconnect…";
            d["再接続しました。続きからコピーします"] = "Reconnected. Resuming the copy";
            d["保持期間を過ぎた版を削除: {0}"] = "Deleted version past the retention period: {0}";
            d["古い版を削除できませんでした: {0} - {1}"] = "Could not delete old version: {0} - {1}";
            d["古い版の整理に失敗しました: {0} - {1}"] = "Failed to clean up old versions: {0} - {1}";
            d["前の版の大きさを確認できませんでした（容量の上限による削除の対象にしません）: {0} - {1}"] = "Could not determine the size of a previous version (it will not be deleted by the size limit): {0} - {1}";
            d["前の版の上限（{0}）より大きいため、前の版を残さずに上書きしました: {1}（{2}）"] = "Overwritten without keeping the previous version because it is larger than the size limit ({0}): {1} ({2})";
            d["古い版を削除しても必要な空きを確保できないため、残りの版は削除しません: {0}"] = "Not deleting the remaining versions because that still would not free enough space: {0}";
            d["世代フォルダであることを確認できません"] = "Could not confirm that this is a version folder";
            d["容量の上限を超えたため、古い版を削除: {0}（{1}）"] = "Deleted old version to stay within the size limit: {0} ({1})";
            d["前の版の合計 {0} が上限（{1}）を超えています（最新の世代は残します）"] = "Previous versions total {0}, over the limit of {1} (the latest version is kept)";
            d["前の版の容量を確認できませんでした（ログを確認してください）"] = "Could not check the size of previous versions (see the log)";
            d["保存先の空きが {0} しかなく、次回は容量不足になる恐れがあります（今回増えた前の版 {1}）。前の版の容量の上限や保持期間、除外の設定を見直してください"] = "Only {0} is free at the destination, so the next backup may run out of space (previous versions grew by {1} this time). Review the size limit and retention period for previous versions, or your exclusions";
            d["前の版の上限（{0}）より大きいファイル {1:N0} 件は、前の版を残さずに上書きしました"] = "Overwrote {1:N0} files larger than the previous-version size limit ({0}) without keeping the previous version";
            d["前の版を上限（{0}）に収めるため、古い世代を {1:N0} 件（{2}）削除"] = "Deleted {1:N0} old versions ({2}) to stay within the size limit ({0})";
            d["大きさを確認できない、または削除できない古い世代が {0:N0} 件あります（ログを確認してください）"] = "{0:N0} old versions could not be measured or deleted (see the log)";
            d["前の版のフォルダを隠しフォルダにできませんでした: {0} - {1}"] = "Could not hide the previous versions folder: {0} - {1}";
            d["旧形式の前の版（{0}）"] = "Previous version in an old format ({0})";
            d["日付を確認できない前の版（{0}）"] = "Previous version with an unconfirmed date ({0})";
            d["旧形式または日付を確認できない世代フォルダは自動削除しません: {0}"] = "Not deleting an old-format version folder with an unconfirmed date automatically: {0}";
            d["コピー中の一時ファイルを削除できませんでした: {0} - {1}"] = "Could not delete the temporary file used for copying: {0} - {1}";
            d["更新日時を設定できませんでした: {0} - {1}"] = "Could not set the modified time: {0} - {1}";
            d["属性を設定できませんでした: {0} - {1}"] = "Could not set the attributes: {0} - {1}";
            d["コピー先フォルダを読み取れません（ミラー削除の対象外）: {0} - {1}"] = "Cannot read destination folder (excluded from mirror deletion): {0} - {1}";
            d["削除（ミラー・前の版として保存）: {0}"] = "Deleted (mirror, kept as previous version): {0}";
            d["削除（ミラー）: {0}"] = "Deleted (mirror): {0}";
            d["削除失敗 {0}: {1}"] = "Delete failed {0}: {1}";
            d["削除失敗: {0}"] = "Delete failed: {0}";
            d["ジャンクション/シンボリックリンクをスキップ: {0}"] = "Skipped junction/symbolic link: {0}";
            d["リンク先のファイルが見つかりません: {0}"] = "The link target file was not found: {0}";
            d["コピー先に同じ名前のフォルダがあるため、ファイルをコピーできません（前の版を残す設定がオフのため、自動では動かしません）: {0}"] = "Cannot copy the file because the destination has a folder with the same name (keeping previous versions is off, so it is not moved automatically): {0}";
            d["コピー先に同じ名前のファイルがあるため、フォルダをコピーできません（前の版を残す設定がオフのため、自動では動かしません）: {0}"] = "Cannot copy the folder because the destination has a file with the same name (keeping previous versions is off, so it is not moved automatically): {0}";
            d["コピー元でファイルとフォルダが入れ替わったため、コピー先の古い方を前の版として保存: {0}"] = "A file and a folder swapped places in the source; kept the old destination item as a previous version: {0}";
            d["コピー先に同じ名前のフォルダ（リンクまたは除外の対象）があるため、ファイルをコピーできません: {0}"] = "Cannot copy the file because the destination has a folder with the same name that is a link or excluded: {0}";
            d["コピー先に同じ名前のファイル（リンクまたは除外の対象）があるため、フォルダをコピーできません: {0}"] = "Cannot copy the folder because the destination has a file with the same name that is a link or excluded: {0}";
            d["コピー先に同じ名前のフォルダがあるため、ファイルをコピーできません（ミラーモードではないため、コピー先のフォルダは自動では動かしません）: {0}"] = "Cannot copy the file because the destination has a folder with the same name (not in mirror mode, so the destination folder is not moved automatically): {0}";
            d["ファイルとフォルダが入れ替わった項目を、前の版に移せませんでした: {0} - {1}"] = "Could not move the item whose file/folder type changed to the previous versions: {0} - {1}";
            d["不明"] = "Unknown";

            // ConfigStore
            d["設定ファイルを読み込めませんでした。"] = "Could not read the settings file.";
            d["対応していない形式のバージョンです（SchemaVersion: {0}）。"] = "Unsupported format version (SchemaVersion: {0}).";
            d["バックアップ設定に空の項目があります。"] = "The backup settings contain an empty entry.";
            d["危険な設定が含まれているため読み込めません。"] = "Cannot load the file because it contains unsafe settings.";
            d["スケジュールの設定が正しくないため読み込めません。"] = "Cannot load the file because the schedule settings are invalid.";
            d["実行頻度が正しくありません: {0}"] = "Invalid frequency: {0}";
            d["時刻が正しくありません: {0}"] = "Invalid time: {0}";
            d["曜日が正しくありません: {0}"] = "Invalid day of the week: {0}";
            d["毎週の実行に曜日がありません"] = "No day of the week is set for the weekly run";
            d["設定ファイルを読み込めませんでした: {0} - {1}"] = "Could not read the settings file: {0} - {1}";

            // DriveProbe / Logger / NetworkPaths
            d["ネットワーク"] = "Network";
            d["履歴ファイルを整理しました: {0:N0} MB → {1:N0} KB"] = "Trimmed the history file: {0:N0} MB → {1:N0} KB";
            d["履歴のロックを取得できませんでした（別のプロセスが使用中）。今回は履歴を更新しません"] = "Could not lock the history (another process is using it). The history was not updated this time";
            d["履歴を保存できませんでした: {0}"] = "Could not save the history: {0}";
            d["履歴ファイルを読み込めないため、今回の結果を履歴に記録しませんでした"] = "Could not read the history file, so this result was not added to the history";
            d["履歴ファイルが壊れていたため、別名で残して新しく記録します: {0}"] = "The history file was damaged; it was kept under another name and a new history was started: {0}";
            d["壊れた履歴ファイルを別名で残せなかったため、今回の結果を履歴に記録しませんでした: {0}"] = "Could not keep the damaged history file under another name, so this result was not added to the history: {0}";
            d["履歴ファイルに標準ユーザーの書き込み許可を付けられませんでした: {0}"] = "Could not allow standard users to write to the history file: {0}";
            d["パスが不正です"] = "Invalid path";
            d["{0} が見つかりません（ドライブが接続されているか確認してください）"] = "{0} not found (check that the drive is connected)";
            d["{0} の認証が通りません。Windows の「資格情報マネージャー」で、この NAS/共有のユーザー名とパスワードを登録してください"] = "Authentication to {0} failed. Register the user name and password for this NAS/share in Windows Credential Manager";
            d["{0} の割り当てが、覚えているものと今の Windows の設定で違います（{1}）。ドライブを接続し直してからアプリを開くか、設定のパスを \\\\サーバー\\共有 の形にしてください"] = "The mapping of {0} that was remembered differs from the current Windows setting ({1}). Reconnect the drive and open the app, or enter the path as \\\\server\\share in the settings";
            d["{0} は、ネットワークドライブ（{1}）にも、この PC のドライブや外付けドライブにも割り当てられているため、どちらか決められません。使うドライブを接続してからアプリを開くか、設定のパスを見直してください"] = "{0} is assigned both to a network drive ({1}) and to a drive on this PC or an external drive, so the app can't tell which one is meant. Connect the drive you want to use and open the app, or review the path in the settings";
            d["{0} の今の割り当てを確かめられないため、前に覚えた {1} は使いません。ドライブを接続し直すか、設定のパスを \\\\サーバー\\共有 の形にしてください"] = "The current mapping of {0} can't be confirmed, so the remembered {1} is not used. Reconnect the drive, or enter the path as \\\\server\\share in the settings";
            d["{0} に接続できません（NAS の電源やネットワークを確認してください）"] = "Cannot connect to {0} (check the NAS power and the network)";

            // RestoreService
            d["今のバックアップ"] = "Current backup";
            d["{0:yyyy/MM/dd HH:mm} より前の版"] = "Version before {0:yyyy/MM/dd HH:mm}";
            d["{0} (復元前 {1}){2}"] = "{0} (before restore {1}){2}";
            d["復元できませんでした: {0} -> {1} - {2}"] = "Could not restore: {0} -> {1} - {2}";
            d["=== 復元開始: {0} -> {1} ==="] = "=== Restore started: {0} -> {1} ===";
            d["リンク（ジャンクションなど）は戻さずにスキップしました: {0}"] = "Skipped a link (junction, etc.) instead of restoring it: {0}";
            d["戻す先を決められません: {0}"] = "Couldn't determine where to restore: {0}";
            d["戻す先を決められません"] = "Couldn't determine where to restore";
            d["名前を変えたファイルを元に戻せませんでした: {0} - {1}"] = "Couldn't rename the kept file back: {0} - {1}";
            d["戻す先に、バックアップの中のフォルダは選べません"] = "You cannot restore into a folder inside the backup";
            d["戻す対象が、選んだ時点のフォルダの外にあります: {0}"] = "The item to restore is outside the selected snapshot folder: {0}";
            d["=== 復元完了: {0} 件（{1}）, エラー {2} 件, 名前を変えて残した既存のファイル {3} 件 ==="] = "=== Restore completed: {0} files ({1}), {2} errors, {3} existing files kept under new names ===";

            // SchedulerService
            d["FilesBackup 定期バックアップタスク"] = "FilesBackup scheduled backup task";
            d["別のユーザー（{0}）が登録したタスクがあります"] = "A task registered by another user ({0}) exists";
            d["以前のタスク名から移行しました: {0}"] = "Migrated from the previous task name: {0}";
            d["以前のタスクを削除できませんでした（新しいタスクは登録済みです）: {0} - {1}"] = "Could not delete the previous task (the new task is already registered): {0} - {1}";
            d["以前のタスクは別の実行ファイルを起動するため削除しません: {0} - {1}"] = "Not deleting the previous task because it runs a different executable: {0} - {1}";
            d["スケジュール設定内容が不完全です（毎週の場合は曜日を選んでください）。"] = "The schedule is incomplete (for weekly, choose the days of the week).";
            d["最高特権"] = "Highest privileges";
            d["標準権限"] = "Standard privileges";

            d["このユーザーは、管理者運用モードの共通の設定を使わず、このフォルダの設定を使います。このファイルを削除すると、共通の設定に戻ります。"] = "This user uses the settings in this folder instead of the shared settings of admin-managed mode. Delete this file to go back to the shared settings.";

            // AppPaths
            d["全ユーザー共通の設定は読み取り専用のため、保存できません: {0}"] = "The settings shared by all users are read-only, so they can't be saved: {0}";

            // ShadowCopySet
            d["使用中のファイルがありますが、管理者権限ではないためスナップショットを作れません: {0}"] = "Some files are in use, but a snapshot cannot be created without administrator rights: {0}";
            d["スナップショットを作れないドライブです（固定ディスクではありません）: {0}"] = "Snapshots are not supported on this drive (not a fixed disk): {0}";
            d["スナップショットの作成に失敗しました（コード {0}）: {1}"] = "Failed to create a snapshot (code {0}): {1}";
            d["使用中のファイルを読むため、スナップショットを作成しました: {0} ({1})"] = "Created a snapshot to read in-use files: {0} ({1})";
            d["スナップショットを作成できませんでした: {0} - {1}"] = "Could not create a snapshot: {0} - {1}";
            d["スナップショットを削除できませんでした（{0}）: {1}"] = "Could not delete snapshot ({0}): {1}";
            d["スナップショットを削除しました（{0} 件）"] = "Deleted snapshots ({0})";

            // UpdateService
            d["更新ファイルの取得先が GitHub ではありません。"] = "The update file is not hosted on GitHub.";
            d["更新ファイル名が不正です。"] = "Invalid update file name.";
            d["ハッシュファイルの取得先が GitHub ではありません。"] = "The hash file is not hosted on GitHub.";
            d["ハッシュファイルを読み取れませんでした。"] = "Could not read the hash file.";
            d["更新ファイルのハッシュが公開されていないため、安全を確認できません。"] = "The update's hash is not published, so its integrity cannot be verified.";
            d["ダウンロードしたファイルが壊れています（ハッシュが一致しません）。"] = "The downloaded file is corrupted (hash mismatch).";
            d["更新ファイルに FilesBackup.exe が含まれていません。"] = "The update file does not contain FilesBackup.exe.";
            d["アップデートを開始します: {0} → {1}（{2}）"] = "Starting update: {0} → {1} ({2})";

            // PostBackupPower
            d["プレビュー実行のため、完了後の電源操作は行いません。"] = "Post-backup power action is skipped for preview runs.";
            d["エラーで終了したため、完了後の電源操作は行いません。"] = "Post-backup power action is skipped because the backup ended with an error.";
            d["自動実行では完了後の電源操作は行いません。"] = "Post-backup power action does not run for automatic backups.";
            d["バックアップが中止されたため、完了後の電源操作は行いません。"] = "Post-backup power action is skipped because the backup was cancelled.";
            d["エラーが発生したため、完了後の電源操作は行いません。"] = "Post-backup power action is skipped because errors occurred.";
            d["実行されたバックアップ設定が無いため、完了後の電源操作は行いません。"] = "Post-backup power action is skipped because no backup jobs ran.";
            d["一部またはすべての設定が正常に完了しなかったため、完了後の電源操作は行いません。"] = "Post-backup power action is skipped because one or more jobs did not complete cleanly.";
            d["スリープを開始できませんでした（エラーコード: {0}）"] = "Could not put the PC to sleep (error code: {0})";
            d["シャットダウンの権限を有効にできませんでした（エラーコード: {0}）。PC のポリシー等で制限されている可能性があります。"] = "Could not enable the shutdown privilege (error code: {0}). It may be restricted by PC policy.";
            d["シャットダウンを開始できませんでした（エラーコード: {0}）"] = "Could not start shutdown (error code: {0})";

            // #70 設定ごとの有効/無効切替と単体実行
            d["有効なバックアップ設定がありません（すべて無効です）。"] = "No enabled backup entries (all entries are disabled).";
            d["無効な設定が {0} 件あります（全体実行ではスキップします）。"] = "{0} disabled entry(ies) will be skipped in full runs.";
            d["設定が無効のためスキップしました"] = "Skipped because this entry is disabled";
            d["スキップ（無効な設定）: {0} -> {1}"] = "Skipped (disabled entry): {0} -> {1}";

            // #75 コピー先空き容量の可視化
            d["コピー先の空き容量: 応答がないため取得できませんでした"] = "Destination free space: unavailable (no response)";
            d["コピー先の空き容量: 取得できません"] = "Destination free space: unavailable";
            d["コピー先の空き容量: {0} / 総容量 {1}（空き {2:0}%）"] = "Destination free space: {0} / total {1} ({2:0}% free)";
            d["{0}　空き {1} / {2}（空き {3:0}%）"] = "{0}  Free {1} / {2} ({3:0}% free)";
            d["{0}　応答がないため取得できませんでした"] = "{0}  Unavailable (no response)";
            d["{0}　取得できません"] = "{0}  Unavailable";
        }
    }
}
