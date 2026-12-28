namespace FilesBackup.Services
{
    // 英語の対応表：メイン画面（Form1.cs の前半：骨組み・概要・設定の編集・実行）
    // 完了・エラー・中止・自動 などの状態は Strings.Common.cs にある
    public static partial class L
    {
        static partial void RegisterForm1(Dictionary<string, string> d)
        {
            // 読み込み・保存の失敗
            d["バックアップ設定の読み込みに失敗しました"] = "Failed to load the backup jobs";
            d["オプションの読み込みに失敗しました"] = "Failed to load the options";
            d["除外設定の読み込みに失敗しました"] = "Failed to load the exclusions";
            d["スケジュールの読み込みに失敗しました"] = "Failed to load the schedule";
            d["オプションの保存に失敗しました"] = "Failed to save the options";
            d["設定の保存に失敗しました"] = "Failed to save the jobs";
            d["設定の読み込みに失敗しました"] = "Failed to load the settings";
            d["事前チェックに失敗しました"] = "Pre-check failed";
            d["バックアップ中にエラーが発生しました"] = "An error occurred during the backup";
            d["管理者運用モードでは、設定の変更に管理者権限が必要です。「設定」→「実行権限」から管理者として再起動してください。"] =
                "In administrator mode, changing settings requires administrator rights. Restart as administrator from Settings > Privileges.";
            d["全ユーザー共通の設定（管理者運用モード）は、Microsoft Store 版からは変更できません。変更する場合は、「設定」→「保存先」で、このユーザーの保存先に切り替えてください。"] =
                "Settings shared by all users (admin-managed mode) cannot be changed from the Microsoft Store version. To change them, switch to this user's data folder in Settings > Data location.";

            // ナビゲーション
            d["バックアップ"] = "Backup";
            d["履歴"] = "History";
            d["復元"] = "Restore";
            d["スケジュール"] = "Schedule";
            d["除外設定"] = "Exclusions";
            d["ライトモードにする"] = "Light mode";
            d["ダークモードにする"] = "Dark mode";
            d["設定"] = "Settings";

            // 左の一覧
            d["左の一覧から、戻すバックアップを選んでください"] = "Choose a backup to restore from the list on the left";
            d["概要"] = "Overview";
            d["未保存"] = "Unsaved";
            d["設定（上から順に実行）"] = "Jobs (run from top to bottom)";
            d["設定を追加"] = "Add job";
            d["すべて"] = "All";
            d["自動実行"] = "Automatic runs";
            d["手動実行"] = "Manual runs";
            d["結果"] = "Result";
            d["要確認"] = "Needs attention";
            d["実行頻度"] = "Frequency";
            d["毎日"] = "Daily";
            d["毎週"] = "Weekly";
            d["サインイン時"] = "At sign-in";
            d["登録状況"] = "Registration";
            d["次回"] = "Next";
            d["前回"] = "Last";
            d["権限"] = "Privileges";
            d["未登録"] = "Not registered";
            d["最高特権"] = "Highest";
            d["標準権限"] = "Standard";
            d["種類"] = "Type";
            d["パス"] = "Path";
            d["拡張子"] = "Extension";
            d["ワイルドカード"] = "Wildcard";
            d["フォルダ名"] = "Folder name";
            d["除外を追加"] = "Add exclusion";
            d["一般"] = "General";
            d["アップデート"] = "Updates";
            d["新しい版"] = "New version";
            d["保護とネットワーク"] = "Protection and network";
            d["オフ"] = "Off";
            d["通知"] = "Notifications";
            d["暗号化アーカイブ"] = "Encrypted archive";
            d["保存先"] = "Data location";
            d["共通"] = "Shared";
            d["インポート/エクスポート"] = "Import/Export";
            d["実行権限"] = "Privileges";
            d["管理者"] = "Admin";
            d["バージョン情報"] = "About";

            d["バックアップまたはアップデートの実行中は表示を切り替えられません。"] = "You can't switch the appearance while a backup or update is running.";
            d["確認"] = "Confirm";
            d["「通知」または「暗号化アーカイブ」に保存していない入力があります。テーマや言語を切り替えると、入力した内容は消えます。切り替えますか？"] = "There are unsaved entries in Notifications or Encrypted archive. Changing the theme or language will discard them. Change anyway?";

            // 概要
            d["設定を上から順に実行します。左の一覧から設定を選ぶと編集できます。"] = "Runs the jobs from top to bottom. Select a job on the left to edit it.";
            d["バックアップ設定に保存されていない変更があります。"] = "There are unsaved changes to the backup jobs.";
            d["変更を保存"] = "Save changes";
            d["あとで"] = "Later";
            d["更新する"] = "Update";
            d["実行"] = "Run";
            d["「事前チェック」と「プレビュー」で、実行前に内容を確認できます"] = "Use Pre-check and Preview to review what will happen before running";
            d["事前チェック"] = "Pre-check";
            d["プレビュー"] = "Preview";
            d["一時停止"] = "Pause";
            d["再開"] = "Resume";
            d["バックアップ開始"] = "Start backup";
            d["最後の実行"] = "Last run";
            d["コピーしたファイル"] = "Files copied";
            d["次回の予定"] = "Next scheduled";
            d["オプション"] = "Options";
            d["手動実行とスケジュールによる自動実行の両方に適用されます（変更はすぐに保存されます）"] = "Applies to both manual and scheduled runs (changes are saved immediately)";
            d["ミラーモード"] = "Mirror mode";
            d["コピー元に無いファイルをコピー先から削除します。他の設定とフォルダが重なる場合は適用しません"] = "Deletes files from the destination that no longer exist in the source. Not applied when folders overlap with another job";
            d["ハッシュで内容を比較"] = "Compare contents by hash";
            d["更新日時だけ新しく、内容が同じファイルはコピーしません（比較に時間がかかります）"] = "Skips files that are newer but have identical contents (comparison takes longer)";
            d["並列コピー数"] = "Parallel copies";
            d["自動：コピー元・コピー先のドライブの種類から決めます（HDD は 1、SSD・NAS は 4）"] = "Auto: decided by the source and destination drive types (1 for HDD, 4 for SSD/NAS)";

            // 数値のタイル
            d["まだ実行していません"] = "Not run yet";
            d["{0:N0} 件"] = "{0:N0}";
            d["要確認の設定 {0} 件"] = "{0} job(s) need attention";
            d["問題はありません"] = "No problems";
            d["スケジュール未登録"] = "No schedule registered";

            // ミラーモードの確認
            d["ミラーモードでは、コピー元に無いファイルをコピー先から削除します。"] = "Mirror mode deletes files from the destination that no longer exist in the source.";
            d["スケジュールによる自動実行にも適用されます。"] = "It also applies to scheduled runs.";
            d["・他の設定とフォルダが重なる設定には適用しません"] = "- Not applied to jobs whose folders overlap with another job";
            d["・除外設定に一致するファイルやリンクは削除しません"] = "- Files and links that match an exclusion are not deleted";
            d["現在の設定のうち {0} 件には適用されません:"] = "It will not apply to {0} of the current jobs:";
            d["有効にしますか？"] = "Turn it on?";

            // 設定の編集
            d["フォルダ"] = "Folders";
            d["コピー元の中身を、コピー先に同じ構成でコピーします"] = "Copies the contents of the source to the destination with the same structure";
            d[@"例: D:\Photos"] = @"e.g. D:\Photos";
            d[@"例: E:\Backup\Photos"] = @"e.g. E:\Backup\Photos";
            d["フォルダを選択"] = "Browse";
            d["暗号化 ZIP でも保存する"] = "Also save as an encrypted ZIP";
            d["「設定」→「暗号化アーカイブ」の保存先に、このコピー元をパスワード付きの ZIP として定期的に保存します"] = "Regularly saves this source as a password-protected ZIP to the location set in Settings > Encrypted archive";
            d["コピー元"] = "Source";
            d["コピー先"] = "Destination";
            d["前回の結果"] = "Last result";
            d["上へ"] = "Up";
            d["下へ"] = "Down";
            d["この設定を削除"] = "Delete this job";
            d["まだ実行されていません。"] = "Not run yet.";
            d["{0:yyyy/MM/dd HH:mm}（{1}）　{2}"] = "{0:yyyy/MM/dd HH:mm} ({1})  {2}";
            d["コピー {0:N0} 件（{1}） ・ スキップ {2:N0} 件 ・ 削除 {3:N0} 件 ・ エラー {4:N0} 件"] = "Copied {0:N0} ({1}) · Skipped {2:N0} · Deleted {3:N0} · Errors {4:N0}";
            d["新しい設定"] = "New job";
            d["設定 {0} / {1}（上から順に実行します）"] = "Job {0} of {1} (run from top to bottom)";
            d["コピー元が見つかりません（実行時はスキップします）"] = "Source not found (it will be skipped when run)";
            d["ドライブの種類: {0}（並列コピー数が「自動」のときは {1}）"] = "Drive types: {0} ({1} when Parallel copies is Auto)";
            d["この設定を削除しますか？\n{0}\n\n（コピー済みのファイルは削除しません）"] = "Delete this job?\n{0}\n\n(Files already copied will not be deleted)";
            d["次の設定は危険なため保存できません。修正してください。"] = "The following jobs are unsafe and can't be saved. Please fix them.";
            d["保存できません"] = "Can't save";
            d["設定を保存しました。"] = "Jobs saved.";
            d["（空の設定・重複した設定は保存しませんでした）"] = "(Empty and duplicate jobs were not saved)";
            d["次の設定にはミラーモード（削除）を適用しません:"] = "Mirror mode (deletion) will not apply to the following jobs:";

            // 実行
            d["問題は見つかりませんでした。"] = "No problems found.";
            d["【エラー】"] = "[Errors]";
            d["【注意】"] = "[Warnings]";
            d["コピーされる件数や容量は「プレビュー」で確認できます。"] = "Use Preview to see how many files and how much data will be copied.";
            d["バックアップを中止しますか？（コピー済みのファイルはそのまま残ります）"] = "Cancel the backup? (Files already copied will be kept)";
            d["中止しています..."] = "Cancelling...";
            d["バックアップ設定の変更が保存されていません。保存してから続けますか？\n（「いいえ」は保存済みの設定で続けます）"] = "Your changes to the backup jobs haven't been saved. Save before continuing?\n(\"No\" continues with the saved jobs)";
            d["別のバックアップ（スケジュールによる自動実行など）が実行中です。終わってから実行してください。"] = "Another backup (such as a scheduled run) is in progress. Please try again after it finishes.";
            d["実行中"] = "Running";
            d["次の問題があります。"] = "The following problems were found.";
            d["このまま実行しますか？（問題のある設定はスキップまたはエラーになります）"] = "Run anyway? (Jobs with problems will be skipped or fail)";
            d["実行中..."] = "Running...";
            d["自動実行中..."] = "Auto running...";
            d["プレビュー中..."] = "Previewing...";
            d["プレビュー中"] = "Previewing";
            d["準備中..."] = "Preparing...";
            d["バックアップ中"] = "Backing up";
            d["自動バックアップ中"] = "Auto backup";
            d["自動バックアップ実行中"] = "Automatic backup in progress";
            d["一時停止中"] = "Paused";
            d["詳細を見る"] = "Show details";
            d["経過 {0}"] = "Elapsed {0}";
            d["残り {0}"] = "Remaining {0}";
            d["中止を要求しています..."] = "Requesting cancellation...";
            d["実行中の自動バックアップを中止しますか？（コピー済みのファイルはそのまま残ります）"] = "Cancel the running automatic backup? (Files already copied will be kept)";
            d["中止の要求を送れませんでした。しばらく待ってからもう一度お試しください。"] = "Couldn't send the cancel request. Please try again in a moment.";
            d["FilesBackup - {0} {1}%（{2}）"] = "FilesBackup - {0} {1}% ({2})";
            d["FilesBackup - {0}（{1}）"] = "FilesBackup - {0} ({1})";
            d["バックアップを中止しました"] = "Backup cancelled";
            d["確認中"] = "Scanning";
            d["コピー中"] = "Copying";
            d["ミラー削除中"] = "Mirror deleting";
            d["　この設定の残り {0}"] = "  Remaining for this job: {0}";
            d[" / 約{0:N0}"] = " / ~{0:N0}";
            d["{0}: {1}　確認済み {2:N0}{3} 件{4}"] = "{0}: {1}  Scanned {2:N0}{3} files{4}";
            d["コピー予定"] = "To copy";
            d["コピー済み"] = "Copied";
            d[" / 予定 {0}"] = " / planned {0}";
            d["{0}: {1:N0} 件（{2}{3}）"] = "{0}: {1:N0} files ({2}{3})";
            d["　{0}: {1:N0} 件"] = "  {0}: {1:N0} files";
            d["削除予定"] = "To delete";
            d["削除"] = "Deleted";
            d["1分未満"] = "less than 1 min";
            d["約{0}分"] = "about {0} min";
            d["約{0}時間{1}分"] = "about {0} h {1} min";

            // 結果
            d["プレビューを中止しました。"] = "Preview cancelled.";
            d["プレビュー結果（実際にはコピー・削除していません）"] = "Preview result (nothing was actually copied or deleted)";
            d["バックアップを中止しました。"] = "Backup cancelled.";
            d["バックアップが完了しました。"] = "Backup completed.";
            d["コピー"] = "Copied";
            d["　{0}: {1:N0} 件（{2}）　スキップ: {3:N0} 件"] = "  {0}: {1:N0} files ({2})  Skipped: {3:N0}";
            d["　エラー: {0:N0} 件"] = "  Errors: {0:N0}";
            d["空き容量 {0}: {1}"] = "Free space {0}: {1}";
            d["空き容量: コピー先から応答が無いため確認できませんでした"] = "Free space: couldn't be checked because the destination didn't respond";
            d["所要時間: {0}"] = "Duration: {0}";
            d["エラー: {0:N0} 件（「履歴」の詳細またはログで確認できます）"] = "Errors: {0:N0} (see the details in History or the log)";
            d["バックアップ完了"] = "Backup complete";
            d["コピー: {0:N0}件 / スキップ: {1:N0}件"] = "Copied: {0:N0} / Skipped: {1:N0}";
            d["完了（確認が必要な項目あり）"] = "Completed (some items need attention)";

            // 実行中の操作の制限・保存の失敗
            d["復元または暗号化アーカイブの作成中です。終わってから、もう一度お試しください。"] = "A restore or encrypted archive is in progress. Please try again when it finishes.";
            d["復元または暗号化アーカイブの作成中は、バックアップを開始できません。終わってから、もう一度お試しください。"] = "Can't start a backup while a restore or encrypted archive is in progress. Please try again when it finishes.";
            d["アプリの設定の保存に失敗しました（次回の起動では元の設定に戻ります）"] = "Failed to save the app settings (the previous settings will be used next time)";
            d["割り当てを読み込めませんでした: {0}"] = "Couldn't reload the drive mappings: {0}";

            // 設定ごとの個別オプション（#74 提案1）
            d["個別オプション"] = "Per-job options";
            d["この設定だけ全体設定と違う動作にしたい項目を変更します（「全体設定に従う」の項目は全体設定を継承します）"] = "Override specific options for this job only (items set to \"Follow global setting\" inherit the global option)";
            d["コピー元に無いファイルをコピー先から削除します"] = "Deletes files from the destination that no longer exist in the source";
            d["上書き・削除する前のファイルを残します"] = "Keeps previous files before overwriting or deleting";
            d["世代管理が有効なときに古い版を削除する日数"] = "Days before older versions are removed when versioning is enabled";
            d["世代管理が有効なときのコピー先ごとの合計上限"] = "Total size limit per destination when versioning is enabled";
            d["更新日時だけ新しく内容が同じファイルをスキップします"] = "Skips files that are newer but have identical contents";
            d["すべて全体設定に戻す"] = "Reset all to global defaults";
            d["オン"] = "On";
            d["全体設定に従う（現在: {0}）"] = "Follow global setting (current: {0})";
            d["個別に設定：オン"] = "Override: On";
            d["個別に設定：オフ"] = "Override: Off";
            d["個別に設定：{0} 日"] = "Override: {0} days";
            d["個別に設定：{0}"] = "Override: {0}";
            d["他の設定またはコピー元とフォルダが重なるため、ミラーモード（削除）は適用されません"] = "Mirror mode (deletion) will not apply because this destination overlaps with another job or its own source";

            // 完了後の電源操作（#74 提案2）
            d["完了後の動作"] = "After backup";
            d["何もしない"] = "Do nothing";
            d["完了後にスリープする"] = "Sleep when done";
            d["完了後にシャットダウンする（未保存の作業が失われる恐れあり）"] = "Shut down when done (unsaved work may be lost)";
            d["手動バックアップがエラーなく完了したときだけ実行します（エラー・中止・一部失敗時は実行しません。実行前に 30 秒の猶予があります）"] = "Runs only when a manual backup succeeds with no errors (skipped on errors, cancellation, or partial failures; includes a 30-second countdown)";
            d["完了後の電源操作をキャンセルしました"] = "Cancelled the post-backup power action";
            d["完了後の電源操作をキャンセルしました。"] = "Post-backup power action was cancelled.";
            d["別の処理またはバックアップが実行中のため、完了後の電源操作を見送りました"] = "Skipped post-backup power action because another operation or backup is running";
            d["コピー: {0:N0}件 / スキップ: {1:N0}件（{2} 秒後にシャットダウンします）"] = "Copied: {0:N0} / Skipped: {1:N0} (shutting down in {2} seconds)";
            d["コピー: {0:N0}件 / スキップ: {1:N0}件（{2} 秒後にスリープします）"] = "Copied: {0:N0} / Skipped: {1:N0} (going to sleep in {2} seconds)";
            d["※ 一部の設定に確認事項があります（キャンセルすると結果の詳細を確認できます）"] = "* Some jobs have notices (cancel to view the full results)";
            d["シャットダウン"] = "Shutdown";
            d["スリープ"] = "Sleep";
            d["バックアップ成功完了後の電源操作を実行します: {0}"] = "Executing post-backup power action after successful backup: {0}";
            d["完了後の電源操作（{0}）に失敗しました"] = "Failed to execute post-backup power action ({0})";
            d["完了後の電源操作を見送りました: {0}"] = "Skipped post-backup power action: {0}";
            d["完了後のシャットダウン"] = "Shutdown after backup";
            d["完了後のスリープ"] = "Sleep after backup";
            d["コピー: {0:N0} 件（{1}） / スキップ: {2:N0} 件 / 所要時間: {3}"] = "Copied: {0:N0} ({1}) / Skipped: {2:N0} / Duration: {3}";
            d["バックアップが完了しました。あと {0} 秒で PC をシャットダウンします。\nほかのアプリで保存していない作業は失われる恐れがあります。"] = "Backup completed. This PC will shut down in {0} seconds.\nUnsaved work in other apps may be lost.";
            d["バックアップが完了しました。あと {0} 秒で PC をスリープします。"] = "Backup completed. This PC will go to sleep in {0} seconds.";
            d["キャンセル"] = "Cancel";
            d["今すぐシャットダウン"] = "Shut down now";
            d["今すぐスリープ"] = "Sleep now";

            // #70 設定ごとの有効/無効切替と単体実行・単体プレビュー
            d["この設定を有効にする"] = "Enable this job";
            d["オフにすると、全体実行・事前チェック・スケジュール自動実行でスキップします"] = "When off, this job is skipped in full runs, pre-checks, and scheduled automatic runs";
            d["{0}（無効）"] = "{0} (disabled)";
            d["設定 {0} / {1}（無効・全体実行ではスキップします）"] = "Job {0} of {1} (disabled; skipped in full runs)";
            d["この設定だけ実行"] = "Run this job";
            d["ほかの設定は実行せず、この設定だけを対象にします"] = "Runs only this job without running other jobs";
            d["この設定だけプレビュー"] = "Preview this job";
            d["この設定は保存されていないため実行できません。コピー元とコピー先を入力して「変更を保存」してください。"] = "This job has not been saved and cannot be run. Enter the source and destination, then click Save changes.";
            d["この設定は無効になっています。このまま、この設定だけプレビューを実行しますか？"] = "This job is disabled. Preview only this job anyway?";
            d["この設定は無効になっています。このまま、この設定だけバックアップを実行しますか？"] = "This job is disabled. Run only this job anyway?";

            // #75 ドラッグ＆ドロップ対応とコピー先空き容量の可視化
            d["コピー先の空き容量"] = "Destination free space";
            d["有効な設定のコピー先の空き容量・総容量を非同期で表示します"] = "Shows free and total space for enabled destinations asynchronously";
            d["確認中..."] = "Checking...";
            d["再取得"] = "Refresh";
            d["有効なバックアップ設定のコピー先がありません。"] = "No enabled backup destinations.";
            d["コピー先の空き容量を確認中..."] = "Checking destination free space...";
            d["コピー先の空き容量: 確認中..."] = "Destination free space: checking...";
        }
    }
}
