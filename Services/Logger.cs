using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    public static class Logger
    {
        private const int LogRetentionDays = 30;        // ログの保持日数
        private const int MaxHistoryEntries = 100;      // 履歴の最大件数
        private const int MaxOldScheduleEntries = 20;   // 最大件数とは別に残す、スケジュールごとの最後の実行の数
        private const int MaxErrorMessagesPerEntry = 100; // 1回分の履歴に残すエラー数（多すぎると履歴が肥大化する）
        // データフォルダごとの名前（管理者運用モードでは、別のセッションのプロセスとも共有する）と、以前の版の名前の両方を取る。
        // テストで差し替える
        internal static LockNames HistoryLockNames = SharedMutex.NamesFor("FilesBackupHistoryLock");

        private static readonly object _lock = new();

        /// <summary>
        /// 履歴ファイルを置き換えず、その場で書き換えるか（管理者運用モード）。
        /// 管理者運用モードでは EnableMachineMode が履歴ファイルに「Users に変更を許可」を付けている。
        /// 別のファイルに置き換えるとこの許可が消え、管理者権限のプロセスが書いた後は標準権限の自動実行・手動実行が
        /// 履歴を書けなくなる（失敗の通知も出なくなる）ため。テストで切り替えられるようにしている
        /// </summary>
        internal static bool KeepHistoryFileInPlace = AppPaths.IsMachineMode;

        /// <summary>管理者運用モードで履歴ファイルをその場で上書きする処理（テストで書き込み途中の失敗を再現するために差し替える）</summary>
        internal static Action<string, string> WriteHistoryInPlace = File.WriteAllText;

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
        public static string GetLogPath() => GetLogPath(AppPaths.LogDir, DateTime.Now);

        /// <summary>指定した日付のログファイルのパスを返す</summary>
        public static string GetLogPath(DateTime date) => GetLogPath(AppPaths.LogDir, date);

        /// <summary>指定したログフォルダと日付からログファイルのパスを組み立てる</summary>
        public static string GetLogPath(string logDir, DateTime date) =>
            Path.Combine(logDir, $"backup_{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log");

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
                var line = $"[{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}] [{level}] {message}" + Environment.NewLine;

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
        /// <remarks>表示・集計用。読めなければ空の一覧を返す（履歴ファイルは書き換えない）</remarks>
        public static List<BackupResult> LoadHistory()
        {
            List<BackupResult> result = new();
            WithHistoryLock(write: false, () => result = TryLoadHistoryCore(out var loaded) == HistoryRead.Failed ? new() : loaded);
            return result;
        }

        private enum HistoryRead { Loaded, Missing, Corrupt, Failed }

        /// <summary>
        /// 履歴ファイルを読む。ファイルが無い（Missing）・壊れている（Corrupt）・一時的に読めない（Failed）を区別する。
        /// ウイルス対策ソフトの検査などで一時的に開けないことがあるため、少し待って読み直す
        /// </summary>
        private static HistoryRead TryLoadHistoryCore(out List<BackupResult> history)
        {
            history = new();
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (!File.Exists(AppPaths.HistoryPath)) return HistoryRead.Missing;
                    string json = File.ReadAllText(AppPaths.HistoryPath);
                    history = JsonSerializer.Deserialize<List<BackupResult>>(json) ?? new();
                    return HistoryRead.Loaded;
                }
                catch (JsonException) when (attempt < 2)
                {
                    // 古いバージョンのプロセスが書き込んでいる途中だった場合に備え、少し待って読み直す
                    Thread.Sleep(200);
                }
                catch (JsonException)
                {
                    return HistoryRead.Corrupt;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < HistoryReadAttempts - 1)
                {
                    Thread.Sleep(100 * (attempt + 1));
                }
                catch
                {
                    return HistoryRead.Failed;
                }
            }
        }

        private const int HistoryReadAttempts = 6;   // 合計 1.5 秒ほど待つ
        private static readonly TimeSpan ReadLockTimeout = TimeSpan.FromSeconds(5);
        internal static TimeSpan WriteLockTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// 他のプロセスと共有するロックを取って action を実行する（実行した場合 true）。
        /// 書き込み（write）は、ロックを取れなければ実行しない（他のプロセスとの競合で履歴を壊さないため）。
        /// 読み込みは、ロックを取れなくても実行する
        /// </summary>
        private static bool WithHistoryLock(bool write, Action action)
        {
            lock (_lock)
            {
                // 別権限のプロセスが既定のセキュリティで作ったロックは開けず、取れなかったことになる（その間は書き込まない）
                using var held = SharedLock.Acquire(HistoryLockNames, write ? WriteLockTimeout : ReadLockTimeout);
                if (!held.Acquired && write)
                {
                    Warn(L.T("履歴のロックを取得できませんでした（別のプロセスが使用中）。今回は履歴を更新しません"));
                    return false;
                }

                action();
                return true;
            }
        }

        public static void SaveHistory(List<BackupResult> history)
        {
            WithHistoryLock(write: true, () => SaveHistoryCore(history));
        }

        /// <summary>
        /// 履歴を最大件数までにする。1日に何回も実行するスケジュールがあると、月に1回のスケジュールの記録がすぐに押し出されて
        /// 「実行されていない」と誤って知らせてしまうため、押し出される分のうち、スケジュールごとに最後の1回は残す。
        /// 全設定の実行より前の記録は、その実行がすべてを受け持つので残さない（解消した失敗だけが残って、また知らせないように）
        /// </summary>
        internal static List<BackupResult> TrimHistory(List<BackupResult> history)
        {
            if (history.Count <= MaxHistoryEntries) return history;

            int cut = history.Count - MaxHistoryEntries;
            var seen = history.Skip(cut).Where(h => !h.Cancelled).SelectMany(h => h.ScheduleIds ?? new())
                              .ToHashSet(StringComparer.Ordinal);
            var kept = new SortedSet<int>();
            bool covered = history.Skip(cut).Any(CoversAllSchedules);
            for (int i = cut - 1; i >= 0 && !covered && kept.Count < MaxOldScheduleEntries; i--)
            {
                var h = history[i];
                int before = seen.Count;
                if (!h.Cancelled && h.ScheduleIds != null) seen.UnionWith(h.ScheduleIds);
                covered = CoversAllSchedules(h);
                if (seen.Count > before || covered) kept.Add(i);
            }

            // 残した回の失敗を後の実行（単体実行など）が解消していたら、その記録も残す
            foreach (int i in kept.ToList())
                foreach (var failure in history[i].TaskResults.Where(t => AlertService.IsFailedStatus(t.Status) || t.Errors > 0))
                {
                    // ファイルごとのエラーを失敗とみなすかは通知の設定によるので、エラーの無い回を優先し、無ければエラーのある回を残す
                    int Resolver(bool countFileErrors) =>
                        history.FindLastIndex(cut - 1, cut - 1 - i, h => AlertService.Supersedes(h, failure, countFileErrors));
                    int resolved = Resolver(countFileErrors: true);
                    if (resolved < 0) resolved = Resolver(countFileErrors: false);
                    if (resolved > i) kept.Add(resolved);
                }

            return kept.Select(i => history[i]).Concat(history.Skip(cut)).ToList();
        }

        /// <summary>すべてのスケジュールの分を受け持つ、全設定の実行か（始める前に止まった回・すべて無効だった回は除く）</summary>
        private static bool CoversAllSchedules(BackupResult h) =>
            !h.Cancelled && !h.SingleTask && !h.Partial && !AlertService.IsNotStarted(h) && !AlertService.IsAllDisabledSkip(h);

        private static bool SaveHistoryCore(List<BackupResult> history)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                history = TrimHistory(history);

                foreach (var h in history)
                {
                    if (h.ErrorMessages.Count > MaxErrorMessagesPerEntry)
                        h.ErrorMessages = h.ErrorMessages.Take(MaxErrorMessagesPerEntry).ToList();
                    if (h.ErrorDetails is { Count: > MaxErrorMessagesPerEntry })
                        h.ErrorDetails = h.ErrorDetails.Take(MaxErrorMessagesPerEntry).ToList();
                }

                string json = JsonSerializer.Serialize(history, HistoryJsonOptions);
                if (KeepHistoryFileInPlace)
                {
                    // 管理者運用モードでは、置き換えるとファイルに付けた書き込み許可が消えるため、そのまま上書きする
                    WriteHistoryInPlace(AppPaths.HistoryPath, json);
                    // ファイルが無くて新しく作った場合（以前の版で許可が消えた場合も）は、標準権限でも書けるよう許可を付け直す
                    try
                    {
                        AppPaths.AllowUsersToModifyFile(AppPaths.HistoryPath);
                    }
                    catch (Exception ex)
                    {
                        Warn(L.F("履歴ファイルに標準ユーザーの書き込み許可を付けられませんでした: {0}", ex.Message));
                    }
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
                return true;
            }
            catch (Exception ex)
            {
                Warn(L.F("履歴を保存できませんでした: {0}", ex.Message));
                return false;
            }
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
                bool compacted = false;

                // 読み込みと保存の間に他のプロセスが追記しても消えないよう、1つのロックの中で行う
                WithHistoryLock(write: true, () =>
                {
                    if (TryLoadHistoryCore(out var history) != HistoryRead.Loaded || history.Count == 0) return;
                    SaveHistoryCore(history);
                    compacted = true;
                });
                if (!compacted) return false;

                file.Refresh();
                Info(L.F("履歴ファイルを整理しました: {0:N0} MB → {1:N0} KB", before / 1024 / 1024, file.Length / 1024));
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>2つのファイルの長さと中身が同じか（読めない・無い場合は false）</summary>
        private static bool HasSameContent(string path1, string path2)
        {
            try
            {
                using var a = new FileStream(path1, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var b = new FileStream(path2, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (a.Length != b.Length) return false;

                var bufA = new byte[81920];
                var bufB = new byte[81920];
                while (true)
                {
                    int n = a.ReadAtLeast(bufA, bufA.Length, throwOnEndOfStream: false);
                    int m = b.ReadAtLeast(bufB, bufB.Length, throwOnEndOfStream: false);
                    if (n != m) return false;
                    if (n == 0) return true;
                    if (!bufA.AsSpan(0, n).SequenceEqual(bufB.AsSpan(0, m))) return false;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void AppendHistory(BackupResult result)
        {
            WithHistoryLock(write: true, () =>
            {
                switch (TryLoadHistoryCore(out var history))
                {
                    case HistoryRead.Failed:
                        // 一時的に読めない。空の履歴で上書きすると過去の履歴がすべて消えるので、今回は記録しない
                        Warn(L.T("履歴ファイルを読み込めないため、今回の結果を履歴に記録しませんでした"));
                        return;

                    case HistoryRead.Corrupt:
                        // 壊れた履歴は消さずに別名で残し、新しく記録する
                        string aside = Path.Combine(Path.GetDirectoryName(AppPaths.HistoryPath)!,
                            $"history.corrupt-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.json");
                        try
                        {
                            // 管理者運用モードでは、ファイルに付けた書き込み許可を保つため、控えをコピーしてその場で上書きする
                            if (KeepHistoryFileInPlace)
                            {
                                // 上書きできない履歴の控えを実行のたびに作らないよう、先に書き込み用に開けるか確かめる（中身は変えない）
                                using (new FileStream(AppPaths.HistoryPath, FileMode.Open, FileAccess.Write, FileShare.Read)) { }
                                File.Copy(AppPaths.HistoryPath, aside, overwrite: false);
                            }
                            else
                                File.Move(AppPaths.HistoryPath, aside, overwrite: false);
                        }
                        catch (Exception ex)
                        {
                            Warn(L.F("壊れた履歴ファイルを別名で残せなかったため、今回の結果を履歴に記録しませんでした: {0}", ex.Message));
                            return;
                        }

                        if (SaveHistoryCore(new() { result }))
                        {
                            Warn(L.F("履歴ファイルが壊れていたため、別名で残して新しく記録します: {0}", aside));
                        }
                        else if (KeepHistoryFileInPlace && HasSameContent(AppPaths.HistoryPath, aside))
                        {
                            // 壊れた履歴がそのまま残っているので、次の実行でまた控えを作る。控えが増え続けないよう消しておく。
                            // 書き込みの途中で失敗して履歴ファイルが変わった（切り詰められた）場合は、元の内容が控えにしか無いので残す
                            try { File.SetAttributes(aside, FileAttributes.Normal); File.Delete(aside); } catch { }
                        }
                        return;
                }

                history.Add(result);
                SaveHistoryCore(history);
            });
        }
    }
}
