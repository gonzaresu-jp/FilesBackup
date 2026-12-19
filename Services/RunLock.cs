namespace FilesBackup.Services
{
    /// <summary>
    /// バックアップの同時実行を防ぐロック（名前付きミューテックス）。
    /// 自動実行（タスク スケジューラ）と画面からの手動実行が重ならないようにする。
    /// 取得したスレッドで Dispose すること（ミューテックスはスレッドに紐づくため）。
    /// </summary>
    public sealed class RunLock : IDisposable
    {
        private const string MutexBaseName = "FilesBackupRunLock";

        // 管理者運用モードでは、別のセッションのプロセスとも共有する（データフォルダごとの名前）
        private static readonly string MutexName = SharedMutex.ScopedName(MutexBaseName);

        // このプロセスで取得中か。ミューテックスは同じスレッドからなら何度でも取得できてしまうため、プロセス内はこれで判定する
        private static int _heldInProcess;

        private readonly Mutex? _mutex;
        private bool _disposed;
        public bool Acquired { get; }

        private RunLock(Mutex? mutex, bool acquired)
        {
            _mutex = mutex;
            Acquired = acquired;
        }

        public static RunLock TryAcquire()
        {
            if (Interlocked.CompareExchange(ref _heldInProcess, 1, 0) != 0)
                return new RunLock(null, false);   // このプロセスの別の処理が実行中

            Mutex? mutex = null;
            try
            {
                mutex = SharedMutex.Open(MutexName);
                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;   // 前の実行が異常終了していた
                }

                if (!acquired)
                {
                    mutex.Dispose();
                    Volatile.Write(ref _heldInProcess, 0);
                    return new RunLock(null, false);
                }
                return new RunLock(mutex, true);
            }
            catch (UnauthorizedAccessException)
            {
                // 管理者権限で動いている実行が作ったミューテックスは、標準権限からは開けない＝実行中
                mutex?.Dispose();
                Volatile.Write(ref _heldInProcess, 0);
                return new RunLock(null, false);
            }
            catch
            {
                mutex?.Dispose();
                Volatile.Write(ref _heldInProcess, 0);
                throw;
            }
        }

        /// <summary>他でバックアップが実行中か（このプロセスで実行中の場合も含む）</summary>
        public static bool IsBackupRunning()
        {
            using var probe = TryAcquire();
            return !probe.Acquired;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_mutex == null) return;
            if (Acquired)
            {
                try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
                Volatile.Write(ref _heldInProcess, 0);
            }
            _mutex.Dispose();
        }
    }
}
