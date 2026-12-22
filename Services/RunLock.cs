namespace FilesBackup.Services
{
    /// <summary>
    /// バックアップの同時実行を防ぐロック（名前付きミューテックス）。
    /// 自動実行（タスク スケジューラ）と画面からの手動実行が重ならないようにする。
    /// 取得したスレッドで Dispose すること（ミューテックスはスレッドに紐づくため）。
    /// </summary>
    public sealed class RunLock : IDisposable
    {
        // データフォルダごとの名前（管理者運用モードでは、別のセッションのプロセスとも共有する）と、以前の版の名前の両方を取る。
        // テストで差し替える
        internal static LockNames Names = SharedMutex.NamesFor("FilesBackupRunLock");

        // このプロセスで取得中か。ミューテックスは同じスレッドからなら何度でも取得できてしまうため、プロセス内はこれで判定する
        private static int _heldInProcess;

        private readonly SharedLock? _lock;
        private bool _disposed;
        public bool Acquired => _lock != null;

        private RunLock(SharedLock? acquired)
        {
            _lock = acquired;
        }

        public static RunLock TryAcquire()
        {
            if (Interlocked.CompareExchange(ref _heldInProcess, 1, 0) != 0)
                return new RunLock(null);   // このプロセスの別の処理が実行中

            SharedLock? acquired = null;
            try
            {
                // 取れない・開けない（管理者権限で動いている実行が作った）場合は、どちらの名前でも「実行中」とみなす
                var attempt = SharedLock.Acquire(Names, TimeSpan.Zero);
                if (attempt.Acquired) acquired = attempt;
                return new RunLock(acquired);
            }
            finally
            {
                if (acquired == null) Volatile.Write(ref _heldInProcess, 0);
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
            if (_lock == null) return;
            _lock.Dispose();
            Volatile.Write(ref _heldInProcess, 0);
        }
    }
}
