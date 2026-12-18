using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>
    /// 自動実行（FilesBackup.exe auto）の結果の扱い。
    /// 終了コードはタスク スケジューラの再試行の判断に使われ、失敗の記録は失敗の通知（AlertService）の入力になる。
    /// </summary>
    public static class AutoRunPolicy
    {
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
        public static BackupResult CreateFailureRecord(Exception ex, DateTime now) => new()
        {
            Timestamp = now,
            Trigger = "auto",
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
        public static bool TryRecordFailure(Exception ex, DateTime now)
        {
            try
            {
                Logger.AppendHistory(CreateFailureRecord(ex, now));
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
