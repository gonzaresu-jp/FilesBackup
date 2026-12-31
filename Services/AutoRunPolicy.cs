using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>
    /// 自動実行（FilesBackup.exe auto）の結果の扱い。
    /// 終了コードはタスク スケジューラの再試行の判断に使われ、失敗の記録は失敗の通知（AlertService）の入力になる。
    /// </summary>
    public static class AutoRunPolicy
    {
        /// <summary>自動実行の引数（FilesBackup.exe auto）</summary>
        public const string AutoArg = "auto";

        /// <summary>実行するスケジュールの引数（auto --schedule 識別子）。無ければ有効な設定をすべて実行する（以前の版が登録したタスク）</summary>
        public const string ScheduleArg = "--schedule";

        /// <summary>引数のスケジュールの識別子。引数が無ければ null、値が無ければ空（設定に無いスケジュールとして扱う）</summary>
        public static string? ParseScheduleId(IReadOnlyList<string> args)
        {
            for (int i = 0; i < args.Count; i++)
                if (args[i].Equals(ScheduleArg, StringComparison.OrdinalIgnoreCase))
                    return i + 1 < args.Count ? args[i + 1].Trim().ToLowerInvariant() : "";
            return null;
        }

        /// <summary>ほかのバックアップが終わるのを待つ時間。初回の全体コピーは長時間かかる</summary>
        public static readonly TimeSpan RunLockWait = TimeSpan.FromHours(12);

        /// <summary>
        /// 実行のロックを取る。取れなければ、ほかのバックアップが終わるまで待つ。
        /// 同じ時刻に複数のスケジュールが起動したとき、後のものを飛ばすと、その対象の設定が次の予定
        /// （毎週・毎月なら何日も先）までバックアップされないため
        /// </summary>
        internal static RunLock WaitForRunLock(TimeSpan timeout, TimeSpan interval)
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                var runLock = RunLock.TryAcquire();
                if (runLock.Acquired || waited.Elapsed >= timeout) return runLock;
                runLock.Dispose();
                Thread.Sleep(interval);
            }
        }

        /// <summary>
        /// 終了コード。延期・エラー・容量不足の設定が1つでもあれば 1（タスク スケジューラに失敗として残し、再試行させる）。
        /// 失敗の通知（AlertService.IsFailed）が失敗とみなす状態と同じ。
        /// </summary>
        public static int ExitCodeFor(BackupResult result) =>
            result.TaskResults.Any(t => AlertService.IsFailedStatus(t.Status)) ? 1 : 0;

        /// <summary>
        /// バックアップを始める前・実行中に例外で止まったときの履歴の記録。
        /// 履歴に残さないと、失敗の通知が前回の成功を見て「正常」と判断し、失敗がメールにも出なくなる。
        /// </summary>
        public static BackupResult CreateFailureRecord(Exception ex, DateTime now, string? scheduleId = null) => new()
        {
            Timestamp = now,
            Trigger = "auto",
            ScheduleIds = string.IsNullOrEmpty(scheduleId) ? null : new() { scheduleId },
            Partial = scheduleId != null,   // ほかのスケジュールの予定まで「実行済み」にしない
            Errors = 1,
            ErrorMessages = { ex.Message },
            TaskResults =
            {
                new TaskResult
                {
                    Source = L.T("自動バックアップの開始"),
                    Status = "エラー",
                    Message = ex.Message,
                    Errors = 1,
                },
            },
        };

        /// <summary>例外で止まったことを履歴に記録する。記録できなければ false（呼び出し側でログに残す）</summary>
        public static bool TryRecordFailure(Exception ex, DateTime now, string? scheduleId = null)
        {
            try
            {
                Logger.AppendHistory(CreateFailureRecord(ex, now, scheduleId));
                return true;
            }
            catch (Exception recordEx)
            {
                Logger.Error(L.T("失敗を履歴に記録できませんでした"), recordEx);
                return false;
            }
        }
    }
}
