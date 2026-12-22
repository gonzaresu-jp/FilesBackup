namespace FilesBackup.Services
{
    /// <summary>
    /// プロセス間のロックの名前。3.0.0 以前の版はデータフォルダを含まない名前（Legacy）しか知らないので、
    /// 更新の途中で版が混在しても排他が効くよう、今の名前（Current）と両方を取る。Legacy が null なら今の名前だけを使う。
    /// CurrentIsLegacy は、今の名前が以前の版と同じ（以前の版からも開けるアクセス許可が要る）とき true
    /// </summary>
    public sealed record LockNames(string Current, string? Legacy, bool CurrentIsLegacy = false);

    /// <summary>
    /// 今の名前と以前の版の名前のミューテックスを、両方そろえて取るロック。
    ///  - 順番は必ず Current → Legacy。すべてのプロセスが同じ順番で取るので、互いに待ち合うことはない
    ///    （以前の版は Legacy だけ、3.0.1 は Current だけを取る）
    ///  - Legacy は最後に取り、待っている間は持たない。以前の版の履歴のロックは 5 秒待つとロック無しで続行するため、
    ///    持つ時間をできるだけ短くする
    ///  - どちらかを取れなければ、取れた方も放して「取れなかった」にする
    /// 取得したスレッドで Dispose すること（ミューテックスはスレッドに紐づくため）。
    /// </summary>
    public sealed class SharedLock : IDisposable
    {
        private readonly Stack<Mutex> _held = new();

        public bool Acquired { get; private set; }

        private SharedLock() { }

        /// <summary>ロックを取る。timeout は両方を合わせた待ち時間。別の権限のプロセスが作っていて開けない場合も、取れなかったことにする</summary>
        public static SharedLock Acquire(LockNames names, TimeSpan timeout)
        {
            var result = new SharedLock();
            long started = Environment.TickCount64;
            try
            {
                if (!result.TryTake(names.Current, timeout, names.CurrentIsLegacy)) return result;
                if (names.Legacy != null)
                {
                    var remaining = timeout - TimeSpan.FromMilliseconds(Environment.TickCount64 - started);
                    if (!result.TryTake(names.Legacy, remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, legacy: true)) return result;
                }
                result.Acquired = true;
                return result;
            }
            finally
            {
                if (!result.Acquired) result.ReleaseAll();
            }
        }

        private bool TryTake(string name, TimeSpan timeout, bool legacy)
        {
            Mutex mutex;
            try
            {
                mutex = SharedMutex.Open(name, legacy);
            }
            catch (UnauthorizedAccessException)
            {
                return false;   // 管理者権限で動いているプロセスが既定のセキュリティで作った＝使用中
            }

            bool taken = false;
            try
            {
                try { taken = mutex.WaitOne(timeout); }
                catch (AbandonedMutexException) { taken = true; }   // 前のプロセスがロックを持ったまま終了した
                if (taken) _held.Push(mutex);
                return taken;
            }
            finally
            {
                // 取れなかったハンドルを残さない（以前の版は、ミューテックスが在るだけで「実行中」と判定することがある）
                if (!taken) mutex.Dispose();
            }
        }

        private void ReleaseAll()
        {
            while (_held.TryPop(out var mutex))
            {
                try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
                mutex.Dispose();
            }
        }

        public void Dispose() => ReleaseAll();
    }
}
