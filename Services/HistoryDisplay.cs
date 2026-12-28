using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>
    /// 履歴一覧の要約状態と、設定ごとの直近の実行結果の判定（画面とテストで共通利用する）。
    /// </summary>
    public static class HistoryDisplay
    {
        public static string HistoryState(BackupResult h)
        {
            if (h.Cancelled) return "cancel";
            bool attention = h.Errors > 0 || h.TaskResults.Any(t =>
                t.LowSpaceWarning ||
                t.Status is "容量不足" or "エラー" or "延期" ||
                (t.Status.StartsWith("スキップ") && t.Status != BackupManager.DisabledSkipStatus));
            return attention ? "warn" : "ok";
        }

        public static string SummaryStatus(BackupResult h)
        {
            if (h.Cancelled) return L.T("中止");
            int capacity = h.TaskResults.Count(t => t.Status == "容量不足");
            int postponed = h.TaskResults.Count(t => t.Status == "延期");
            int skipped = h.TaskResults.Count(t => t.Status.StartsWith("スキップ") && t.Status != BackupManager.DisabledSkipStatus);
            int disabled = h.TaskResults.Count(t => t.Status == BackupManager.DisabledSkipStatus);
            if (capacity > 0) return L.F("容量不足（{0}件）", capacity);
            if (postponed > 0) return L.F("延期（{0}件）", postponed);
            if (skipped > 0) return L.F("スキップあり（{0}件）", skipped);
            if (h.Errors > 0 || h.TaskResults.Any(t => t.Status == "エラー")) return L.T("エラーあり");
            if (h.TaskResults.Any(t => t.LowSpaceWarning)) return L.T("完了（空き容量わずか）");
            if (disabled > 0) return L.F("スキップあり（{0}件）", disabled);
            return L.T("完了");
        }

        public static (BackupResult Run, TaskResult Task)? FindLastExecutedResult(
            IReadOnlyList<BackupResult> history,
            BackupTask task)
        {
            for (int i = history.Count - 1; i >= 0; i--)
            {
                var t = history[i].TaskResults.FirstOrDefault(r =>
                    r.Status != BackupManager.DisabledSkipStatus &&
                    string.Equals(r.Source, task.Source, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.Destination, task.Destination, StringComparison.OrdinalIgnoreCase));
                if (t != null) return (history[i], t);
            }
            return null;
        }
    }
}
