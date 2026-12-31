namespace FilesBackup.Services
{
    // 英語の対応表：複数のスケジュール（#74 提案3）
    public static partial class L
    {
        static partial void RegisterSchedules(Dictionary<string, string> d)
        {
            // 内容の表示
            d["毎月"] = "Monthly";
            d["毎月 {0} {1}"] = "Monthly {0} {1}";
            d["{0}日"] = "day {0}";
            d["月末"] = "Last day";
            d["スケジュール {0} 件"] = "{0} schedules";
            d["スケジュール: {0}"] = "Schedule: {0}";
            d["{0}: {1}"] = "{0}: {1}";

            // 編集
            d["左の一覧で選んだスケジュールを編集します。変更は「スケジュールを保存」で反映します"] = "Edits the schedule selected in the list. Changes take effect when you click Save schedule";
            d["このスケジュールを有効にする"] = "Enable this schedule";
            d["例: NAS へ週2回（空欄なら時刻を表示）"] = "e.g. NAS twice a week (leave empty to show the times)";
            d["頻度"] = "Repeat";
            d["日付"] = "Days";
            d["毎月、選んだ日に実行します"] = "Runs every month on the selected days";
            d["29～31 日は、その日が無い月には実行しません。毎月の最後の日に実行するときは「月末」を選びます"] = "Days 29–31 are skipped in months without them. Choose Last day to run on the last day of every month";
            d["時刻を追加"] = "Add time";
            d["時刻を削除"] = "Remove time";
            d["対象の設定"] = "Jobs to run";
            d["このスケジュールで実行するバックアップ設定を選びます（無効な設定は実行しません）"] = "Choose the backup jobs this schedule runs (disabled jobs are skipped)";
            d["すべての設定（後から追加した設定も含む）"] = "All jobs (including ones added later)";
            d["選んだ設定だけ"] = "Selected jobs only";
            d["対象の設定が選ばれていません。1つ以上選んでください。"] = "No jobs are selected. Choose at least one.";
            d["どの有効なスケジュールの対象にもなっていない設定があります（自動ではバックアップされません）: {0}"] = "Some jobs aren't covered by any enabled schedule (they won't be backed up automatically): {0}";
            d["対象の設定が残っていないスケジュールがあります。「スケジュール」で対象を選び直してください: {0}"] = "Some schedules have no jobs left. Choose their jobs again under Schedule: {0}";
            d["すべてのスケジュールに共通です"] = "Applies to every schedule";
            d["スケジュールを追加"] = "Add schedule";
            d["このスケジュールを削除"] = "Delete this schedule";
            d["このスケジュールを削除しますか？\n{0}\n\n（「スケジュールを保存」を押すと反映します。バックアップ設定とコピー済みのファイルは削除しません）"] =
                "Delete this schedule?\n{0}\n\n(Takes effect when you click Save schedule. Backup jobs and copied files are not deleted.)";
            d["対象に選んだバックアップ設定が、まだ保存されていません。バックアップ設定も保存しますか？"] = "Some of the selected backup jobs haven't been saved yet. Save the backup jobs too?";

            // 検証
            d["実行する時刻がありません"] = "No time is set";
            d["時刻は {0} 個までです"] = "You can set up to {0} times";
            d["日付が正しくありません: {0}"] = "Invalid day of the month: {0}";
            d["毎月の実行に日付がありません"] = "No day of the month is set for the monthly run";
            d["対象の設定がありません"] = "No jobs are selected";
            d["有効なスケジュールがありません。自動実行をやめるときは「スケジュールを解除」を使ってください。"] = "No schedule is enabled. To stop scheduled runs, use Remove schedule.";
            d["スケジュール設定内容が不完全です: {0}"] = "The schedule is incomplete: {0}";

            // 登録
            d["※ まだ登録されていないスケジュールがあります: {0}（「スケジュールを保存」で登録します）"] = "* Some schedules aren't registered yet: {0} (click Save schedule to register them)";
            d["※ 設定に無いスケジュールのタスクが {0} 件残っています（「スケジュールを保存」で削除します）"] = "* {0} task(s) remain for schedules that no longer exist (click Save schedule to delete them)";
            d["登録されているスケジュール {0} 件をすべて解除します。"] = "All {0} registered schedules will be removed.";
            d["登録に失敗したタスクを元に戻せませんでした: {0} - {1}"] = "Couldn't restore a task after registration failed: {0} - {1}";

            // 自動実行・通知
            d["別のバックアップが終わらないため、開始できませんでした"] = "Couldn't start because another backup didn't finish";
            d["スケジュールの対象の設定が、すべて削除されています。「スケジュール」で対象を選び直して保存してください。"] = "All of this schedule's jobs have been deleted. Choose its jobs again under Schedule and save.";
            d["起動されたスケジュールが設定にありません。「スケジュール」で内容を確認して、保存し直してください。"] = "The schedule that started this run isn't in the settings. Check Schedule and save it again.";
            d["前の回から解消していない失敗:"] = "Unresolved failures from earlier runs:";
            d["（{0:M/d HH:mm}）"] = " ({0:M/d HH:mm})";
            d["スケジュール「{0}」が {1} 日間実行されていません"] = "Schedule \"{0}\" hasn't run for {1} days";
            d["最後の実行: {0:yyyy/MM/dd HH:mm}"] = "Last run: {0:yyyy/MM/dd HH:mm}";
        }
    }
}
