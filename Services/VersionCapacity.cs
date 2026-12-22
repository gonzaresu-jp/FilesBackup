namespace FilesBackup.Services
{
    /// <summary>
    /// 前の版（世代フォルダ）の合計容量の上限を守るための計算。
    /// どの世代を消すかはここだけで決め、削除そのものは BackupManager が行う。
    /// </summary>
    public static class VersionCapacity
    {
        /// <summary>1つの世代フォルダ。Bytes は中のファイルの大きさの合計</summary>
        public sealed record Generation(string Path, DateTime Stamp, long Bytes);

        private static readonly EnumerationOptions ListOptions = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };

        /// <summary>
        /// 上限より大きく、前の版として残さないファイルか。
        /// 残しても上限を超えたままになり、そのために他の世代をすべて消すことになるため（limit が 0 以下なら上限なし）
        /// </summary>
        public static bool IsTooLarge(long fileSize, long limit) => limit > 0 && fileSize > limit;

        /// <summary>
        /// 合計（これから増える incoming を含む）を上限に収めるために消す世代を、古い順に返す。
        ///  - ちょうど上限なら消さない。上限が 0 以下なら何も消さない
        ///  - この実行で作った世代（runPaths）と、いちばん新しい世代は、上限を超えていても消さない。
        ///    keepPrevious のとき（コピーが終わる前）は、この実行の世代を除いた中でいちばん新しい世代を残す
        ///  - 空の世代は、消しても減らないので対象にしない
        /// </summary>
        public static List<Generation> PlanRemoval(IReadOnlyCollection<Generation> generations, long limit, long incoming,
                                                   IReadOnlySet<string> runPaths, bool keepPrevious)
        {
            var plan = new List<Generation>();
            if (limit <= 0 || generations.Count == 0) return plan;

            // 空の世代は「いちばん新しい世代」とみなさない（中身のある最新の世代を消さないため）
            string? newest = generations.Where(g => g.Bytes > 0).Where(g => !keepPrevious || !runPaths.Contains(g.Path))
                                        .OrderByDescending(g => g.Stamp).FirstOrDefault()?.Path;
            long total = generations.Sum(g => g.Bytes) + Math.Max(0, incoming);
            foreach (var g in generations.OrderBy(g => g.Stamp))
            {
                if (total <= limit) break;
                if (g.Bytes <= 0 || g.Path == newest || runPaths.Contains(g.Path)) continue;
                plan.Add(g);
                total -= g.Bytes;
            }
            return plan;
        }

        /// <summary>
        /// フォルダの中のファイルの大きさの合計（リンクの先は数えない）。
        /// 一部でも読めなければ null（大きさの分からない世代を、容量を理由に消さないため）
        /// </summary>
        public static long? Measure(string root, CancellationToken ct)
        {
            long total = 0;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            try
            {
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    foreach (var item in stack.Pop().EnumerateFileSystemInfos("*", ListOptions))
                    {
                        if (BackupManager.IsLink(item)) continue;
                        if (item is DirectoryInfo dir) stack.Push(dir);
                        else if (item is FileInfo file) total += file.Length;
                    }
                }
                return total;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Logger.Warn(L.F("前の版の大きさを確認できませんでした（容量の上限による削除の対象にしません）: {0} - {1}", root, ex.Message));
                return null;
            }
        }
    }
}
