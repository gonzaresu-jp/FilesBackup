using System.Text.Encodings.Web;
using System.Text.Json;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    public static class Logger
    {
        private const int LogRetentionDays = 30;        // ログの保持日数
        private const int MaxHistoryEntries = 100;      // 履歴の最大件数
        private const int MaxErrorMessagesPerEntry = 100; // 1回分の履歴に残すエラー数（多すぎると履歴が肥大化する）
        private const string HistoryMutexName = "FilesBackupHistoryLock";

        private static readonly object _lock = new();

        private static readonly JsonSerializerOptions HistoryJsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static void Info(string message) => Write("INFO", message);
        public static void Warn(string message) => Write("WARN", message);
        public static void Error(string message, Exception? ex = null)
        {
            Write("ERROR", ex == null ? message : $"{message}: {ex.Message}");
        }

        /// <summary>日付が変わっても当日のファイルへ書く</summary>
        public static string GetLogPath() =>
            Path.Combine(AppPaths.LogDir, $"backup_{DateTime.Now:yyyy-MM-dd}.log");

        private static void Write(string level, string message)
        {
            lock (_lock)
            {
                // ログが書けなくても呼び出し元（バックアップの処理）を止めないよう、例外は外に出さない
                string path;
                try
                {
                    Directory.CreateDirectory(AppPaths.LogDir);
                    path = GetLogPath();
                }
                catch
                {
                    return;
                }
                var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}" + Environment.NewLine;

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        File.AppendAllText(path, line);
                        return;
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        // 別プロセス（自動実行など）との同時書き込み競合時は少し待って再試行する
                        Thread.Sleep(50);
                    }
                    catch
                    {
                        return;
                    }
                }
            }
        }

        /// <summary>保持日数より古いログを削除する</summary>
        public static void CleanOldLogs()
        {
            try
            {
                if (!Directory.Exists(AppPaths.LogDir)) return;
                DateTime limit = DateTime.Now.AddDays(-LogRetentionDays);
                foreach (var file in Directory.GetFiles(AppPaths.LogDir, "*.log"))
                {
                    if (File.GetLastWriteTime(file) < limit)
                        File.Delete(file);
                }
            }
            catch { }
        }

        /// <summary>履歴を読む（自動実行が書き込んでいる途中のファイルを読まないよう、書き込みと同じロックを取る）</summary>
        public static List<BackupResult> LoadHistory()
        {
            List<BackupResult> result = new();
            WithHistoryLock(() => result = LoadHistoryCore());
            return result;
        }

        private static List<BackupResult> LoadHistoryCore()
        {
            try
            {
                if (!File.Exists(AppPaths.HistoryPath)) return new();
                return JsonSerializer.Deserialize<List<BackupResult>>(File.ReadAllText(AppPaths.HistoryPath)) ?? new();
            }
            catch { return new(); }
        }

        private static void WithHistoryLock(Action action)
        {
            lock (_lock)
            {
                Mutex? mutex = null;
                bool acquired = false;
                try
                {
                    mutex = SharedMutex.Open(HistoryMutexName);
                    try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                    catch (AbandonedMutexException) { acquired = true; }
                }
                catch (UnauthorizedAccessException)
                {
                    // 別権限のプロセスが保持中の場合も、可能な範囲で続行する
                }

                try
                {
                    action();
                }
                finally
                {
                    if (acquired && mutex != null)
                    {
                        try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
                    }
                    mutex?.Dispose();
                }
            }
        }

        public static void SaveHistory(List<BackupResult> history)
        {
            WithHistoryLock(() => SaveHistoryCore(history));
        }

        private static void SaveHistoryCore(List<BackupResult> history)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                if (history.Count > MaxHistoryEntries)
                    history = history.TakeLast(MaxHistoryEntries).ToList();

                foreach (var h in history)
                {
                    if (h.ErrorMessages.Count > MaxErrorMessagesPerEntry)
                        h.ErrorMessages = h.ErrorMessages.Take(MaxErrorMessagesPerEntry).ToList();
                }

                string json = JsonSerializer.Serialize(history, HistoryJsonOptions);
                if (AppPaths.IsMachineMode)
                {
                    // 管理者運用モードでは、置き換えるとファイルに付けた書き込み許可が消えるため、そのまま上書きする
                    File.WriteAllText(AppPaths.HistoryPath, json);
                }
                else
                {
                    string temp = $"{AppPaths.HistoryPath}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        File.WriteAllText(temp, json);
                        File.Move(temp, AppPaths.HistoryPath, overwrite: true);
                    }
                    finally
                    {
                        // 失敗した場合に、一時ファイルが毎回別名で溜まらないようにする
                        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 履歴ファイルが大きすぎれば整理する（旧バージョンはエラー内容を全件保存しており、数百MBになることがあった）。
        /// 各回のエラー内容を先頭だけ残して保存し直す。件数や集計は変わらない。
        /// </summary>
        /// <returns>整理した場合 true</returns>
        public static bool CompactHistoryIfLarge(long thresholdBytes = 5 * 1024 * 1024)
        {
            try
            {
                var file = new FileInfo(AppPaths.HistoryPath);
                if (!file.Exists || file.Length < thresholdBytes) return false;

                long before = file.Length;
                var history = LoadHistory();
                if (history.Count == 0) return false;
                SaveHistory(history);

                file.Refresh();
                Info(L.F("履歴ファイルを整理しました: {0:N0} MB → {1:N0} KB", before / 1024 / 1024, file.Length / 1024));
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void AppendHistory(BackupResult result)
        {
            WithHistoryLock(() =>
            {
                var history = LoadHistoryCore();
                history.Add(result);
                SaveHistoryCore(history);
            });
        }
    }
}
