using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace FilesBackup.Services
{
    /// <summary>実行中のバックアップの状態（別プロセスで動く自動実行と、常駐中の画面の間で共有する）</summary>
    public sealed class BackupRunStatus
    {
        public int ProcessId { get; set; }
        public string Trigger { get; set; } = "auto";
        public bool DryRun { get; set; }
        public DateTime StartedAtUtc { get; set; }
        public DateTime TaskStartedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
        public BackupPhase Phase { get; set; }
        public int TaskIndex { get; set; }
        public int TaskCount { get; set; }
        public string TaskLabel { get; set; } = "";
        public int Scanned { get; set; }
        public int EstimatedTotal { get; set; }
        public int Copied { get; set; }
        public long BytesCopied { get; set; }
        public long BytesPlanned { get; set; }
        public int Deleted { get; set; }
        public int Errors { get; set; }
        public string Current { get; set; } = "";
        public bool CancelRequested { get; set; }
    }

    /// <summary>
    /// バックアップ実行中の進捗ファイルと中止要求ファイルの読み書き。
    /// 自動実行（FilesBackup.exe auto）が書き込み、常駐画面（Form1）が読み取って進捗バーや経過時間を表示する。
    /// </summary>
    public static class BackupStatusStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

        /// <summary>進捗をファイルへ安全に書き出す（一時ファイルに書いてから置き換える。失敗してもバックアップは止めない）</summary>
        public static void Write(BackupRunStatus status, string? path = null)
        {
            string target = path ?? AppPaths.RunningStatusPath;
            string? temp = null;
            try
            {
                string? dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(status, JsonOptions);
                string tempPath = target + $".{status.ProcessId}.{Guid.NewGuid():N}.tmp";
                temp = tempPath;
                File.WriteAllText(tempPath, json);

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        File.Move(tempPath, target, overwrite: true);
                        temp = null;
                        return;
                    }
                    catch (IOException) when (attempt == 0)
                    {
                        Thread.Sleep(20);
                    }
                }
            }
            catch { }
            finally
            {
                if (temp != null)
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        }

        /// <summary>進捗ファイルを読む。無ければ null</summary>
        public static BackupRunStatus? TryRead(string? path = null)
        {
            string target = path ?? AppPaths.RunningStatusPath;
            if (!File.Exists(target)) return null;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return JsonSerializer.Deserialize<BackupRunStatus>(stream);
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (IOException) when (attempt == 0) { Thread.Sleep(20); }
                catch { return null; }
            }
            return null;
        }

        /// <summary>
        /// 他プロセスで実際に動いているバックアップの状態を返す。
        /// 異常終了などで残った古いファイルは片付けて null を返す。
        /// </summary>
        public static BackupRunStatus? TryReadActive(
            int? ignoreProcessId = null,
            bool checkRunLock = true,
            string? statusPath = null,
            string? cancelPath = null,
            Func<int, bool>? isProcessAlive = null)
        {
            string target = statusPath ?? AppPaths.RunningStatusPath;
            string cancel = cancelPath ?? AppPaths.CancelRequestPath;
            var status = TryRead(target);
            if (status == null) return null;
            if (ignoreProcessId.HasValue && status.ProcessId == ignoreProcessId.Value) return null;

            bool alive = (isProcessAlive ?? IsProcessAlive)(status.ProcessId);
            if (!alive || (checkRunLock && !RunLock.IsBackupRunning()))
            {
                Clear(status.ProcessId, target, cancel);
                return null;
            }

            if (!status.CancelRequested && IsCancelRequested(status.ProcessId, cancel))
                status.CancelRequested = true;

            return status;
        }

        /// <summary>進捗ファイル・中止要求ファイルを消す（expectedProcessId を指定すると、そのプロセスのものだけ消す）</summary>
        public static void Clear(int? expectedProcessId = null, string? statusPath = null, string? cancelPath = null)
        {
            string target = statusPath ?? AppPaths.RunningStatusPath;
            try
            {
                if (File.Exists(target))
                {
                    if (expectedProcessId == null || TryRead(target)?.ProcessId == expectedProcessId)
                        File.Delete(target);
                }
            }
            catch { }

            ClearCancel(expectedProcessId, cancelPath);
        }

        /// <summary>中止要求ファイルだけ消す</summary>
        public static void ClearCancel(int? expectedProcessId = null, string? cancelPath = null)
        {
            string cancel = cancelPath ?? AppPaths.CancelRequestPath;
            try
            {
                if (File.Exists(cancel))
                {
                    if (expectedProcessId == null || IsCancelRequested(expectedProcessId.Value, cancel))
                        File.Delete(cancel);
                }
            }
            catch { }
        }

        /// <summary>別プロセスで動いているバックアップに中止を要求する</summary>
        public static bool RequestCancel(int processId, string? cancelPath = null)
        {
            if (processId <= 0) return false;
            string cancel = cancelPath ?? AppPaths.CancelRequestPath;
            try
            {
                string? dir = Path.GetDirectoryName(cancel);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(cancel, processId.ToString());
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>指定プロセスに対する中止要求が出ているか</summary>
        public static bool IsCancelRequested(int processId, string? cancelPath = null)
        {
            if (processId <= 0) return false;
            string cancel = cancelPath ?? AppPaths.CancelRequestPath;
            if (!File.Exists(cancel)) return false;
            try
            {
                using var stream = new FileStream(cancel, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return int.TryParse(reader.ReadToEnd().Trim(), out int requestedPid) && requestedPid == processId;
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return true; }   // 管理者権限のプロセスは標準権限から終了判定できないため「生存」とみなす
        }
    }

    /// <summary>
    /// 自動バックアップ実行中の進捗を定期的にファイルへ書き出し、画面からの中止要求を受け取るレポーター。
    /// 大きなファイルのコピー中など進捗通知が来ない間も定期的に更新し、中止要求を監視する。
    /// </summary>
    public sealed class BackupStatusReporter : IProgress<BackupProgress>, IDisposable
    {
        private readonly object _gate = new();
        private readonly BackupRunStatus _status;
        private readonly CancellationTokenSource? _cancelSource;
        private readonly string _statusPath;
        private readonly string _cancelPath;
        private readonly int _writeIntervalMs;
        private readonly System.Threading.Timer _timer;
        private long _lastWriteTicks;
        private string _lastTaskLabel = "";
        private BackupPhase _lastPhase = BackupPhase.Scanning;
        private bool _disposed;

        public BackupStatusReporter(
            string trigger,
            int taskCount,
            CancellationTokenSource? cancelSource = null,
            bool dryRun = false,
            string? statusPath = null,
            string? cancelPath = null,
            int writeIntervalMs = 400,
            int pollIntervalMs = 500)
        {
            _cancelSource = cancelSource;
            _statusPath = statusPath ?? AppPaths.RunningStatusPath;
            _cancelPath = cancelPath ?? AppPaths.CancelRequestPath;
            _writeIntervalMs = Math.Max(50, writeIntervalMs);

            // 新しく実行を始めるので、前回の中止要求が残っていれば消す
            BackupStatusStore.ClearCancel(expectedProcessId: null, cancelPath: _cancelPath);

            var now = DateTime.UtcNow;
            _status = new BackupRunStatus
            {
                ProcessId = Environment.ProcessId,
                Trigger = trigger,
                DryRun = dryRun,
                StartedAtUtc = now,
                TaskStartedAtUtc = now,
                UpdatedAtUtc = now,
                Phase = BackupPhase.Scanning,
                TaskCount = taskCount,
                Current = L.T("準備中..."),
            };

            WriteLocked(force: true);
            _timer = new System.Threading.Timer(OnTimer, null, pollIntervalMs, pollIntervalMs);
        }

        public void Report(BackupProgress value)
        {
            lock (_gate)
            {
                if (_disposed) return;

                bool changed = value.TaskLabel != _lastTaskLabel || value.Phase != _lastPhase;
                if (value.TaskLabel != _lastTaskLabel)
                {
                    _lastTaskLabel = value.TaskLabel;
                    _status.TaskStartedAtUtc = DateTime.UtcNow;
                }
                _lastPhase = value.Phase;

                _status.Phase = value.Phase;
                _status.TaskIndex = value.TaskIndex;
                if (value.TaskCount > 0) _status.TaskCount = value.TaskCount;
                _status.TaskLabel = value.TaskLabel;
                _status.Scanned = value.Scanned;
                _status.EstimatedTotal = value.EstimatedTotal;
                _status.Copied = value.Copied;
                _status.BytesCopied = value.BytesCopied;
                _status.BytesPlanned = value.BytesPlanned;
                _status.Deleted = value.Deleted;
                _status.Errors = value.Errors;
                _status.Current = value.Current;

                CheckCancelLocked();
                WriteLocked(force: changed);
            }
        }

        private void OnTimer(object? state)
        {
            lock (_gate)
            {
                if (_disposed) return;
                bool justCancelled = CheckCancelLocked();
                bool heartbeatDue = Environment.TickCount64 - _lastWriteTicks >= 2000;
                if (justCancelled || heartbeatDue)
                    WriteLocked(force: true);
            }
        }

        private bool CheckCancelLocked()
        {
            if (_status.CancelRequested) return false;
            if (!BackupStatusStore.IsCancelRequested(_status.ProcessId, _cancelPath)) return false;

            _status.CancelRequested = true;
            _status.Current = L.T("中止しています...");
            try { _cancelSource?.Cancel(); } catch { }
            return true;
        }

        private void WriteLocked(bool force)
        {
            long nowTicks = Environment.TickCount64;
            if (!force && nowTicks - _lastWriteTicks < _writeIntervalMs) return;
            _lastWriteTicks = nowTicks;
            _status.UpdatedAtUtc = DateTime.UtcNow;
            BackupStatusStore.Write(_status, _statusPath);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            _timer.Dispose();
            BackupStatusStore.Clear(_status.ProcessId, _statusPath, _cancelPath);
        }
    }
}
