namespace FilesBackup.Services
{
    /// <summary>
    /// コピーの速さの上限（全スレッドで共有する）。上限を超えそうなら待つ。
    /// </summary>
    public sealed class RateLimiter
    {
        private readonly object _gate = new();
        private readonly double _bytesPerSecond;
        private readonly double _burst;
        private double _tokens;
        private long _lastTicks;

        public RateLimiter(long bytesPerSecond)
        {
            _bytesPerSecond = Math.Max(1, bytesPerSecond);
            _burst = Math.Max(_bytesPerSecond / 4, 64 * 1024);   // 一度に送れる量（0.25 秒分）
            _tokens = 0;   // 始めから上限を守る（最初の一瞬だけ速くならないように）
            _lastTicks = Environment.TickCount64;
        }

        public void Consume(int bytes, CancellationToken ct)
        {
            TimeSpan wait;
            lock (_gate)
            {
                long now = Environment.TickCount64;
                _tokens = Math.Min(_burst, _tokens + (now - _lastTicks) / 1000.0 * _bytesPerSecond);
                _lastTicks = now;
                _tokens -= bytes;
                wait = _tokens >= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(-_tokens / _bytesPerSecond);
            }
            if (wait > TimeSpan.Zero)
                ct.WaitHandle.WaitOne(wait);
            ct.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// 速さを抑えながらコピーする（File.Copy と同じく、属性と日時も写す）。失敗したら作りかけのファイルを消す。
        /// running を渡すと、リセットされている（一時停止中の）間はコピーの途中でも待つ
        /// </summary>
        public void Copy(string src, string dst, CancellationToken ct, ManualResetEventSlim? running = null)
        {
            var info = new FileInfo(src);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                // シンボリックリンクは、File.Copy と同じくリンク先の日時・属性を写す（リンク自体の日時ではなく）
                try
                {
                    if (info.LinkTarget != null && info.ResolveLinkTarget(returnFinalTarget: true) is FileInfo target && target.Exists)
                        info = target;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            bool created = false;   // コピー元を開けなかった場合は、コピー先の既存のファイルに触らない
            try
            {
                using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
                using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    created = true;
                    output.SetLength(info.Length);
                    var buffer = new byte[256 * 1024];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        running?.Wait(ct);   // 一時停止中はここで待つ
                        Consume(read, ct);
                        output.Write(buffer, 0, read);
                    }
                    output.SetLength(output.Position);
                }
                File.SetCreationTimeUtc(dst, info.CreationTimeUtc);
                File.SetLastWriteTimeUtc(dst, info.LastWriteTimeUtc);
                File.SetAttributes(dst, info.Attributes & ~(FileAttributes.Compressed | FileAttributes.Encrypted | FileAttributes.SparseFile | FileAttributes.ReparsePoint));
            }
            catch
            {
                if (created)
                    try { if (File.Exists(dst)) File.Delete(dst); } catch { }
                throw;
            }
        }
    }
}
