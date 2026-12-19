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
        /// dst には新しい一時ファイルを指定すること（既存のファイルを直接開いて書き換えない）。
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
            }
            catch
            {
                if (created)
                    try { if (File.Exists(dst)) File.Delete(dst); } catch { }
                throw;
            }

            // 中身は写し終えている。日時・属性を付けられなくても（NAS・FAT32/exFAT など）、コピーしたファイルは消さない
            CopyMetadata(info, dst);
        }

        // コピー先に写す属性。オフライン（クラウドのみ）・ピン留めなど、その場所の状態を表す属性は写さない
        private const FileAttributes PortableAttributes =
            FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;

        private static void CopyMetadata(FileInfo info, string dst)
        {
            try { File.SetCreationTimeUtc(dst, info.CreationTimeUtc); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }

            try { File.SetLastWriteTimeUtc(dst, info.LastWriteTimeUtc); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Logger.Warn(L.F("更新日時を設定できませんでした: {0} - {1}", dst, ex.Message));
            }

            try
            {
                var attrs = info.Attributes & PortableAttributes;
                File.SetAttributes(dst, attrs == 0 ? FileAttributes.Normal : attrs);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Logger.Warn(L.F("属性を設定できませんでした: {0} - {1}", dst, ex.Message));
            }
        }
    }
}
