using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>コピー先容量の取得状態</summary>
    public enum DestinationSpaceStatus
    {
        Empty,
        Available,
        Unavailable,
        TimedOut,
    }

    /// <summary>コピー先の空き容量・総容量の取得結果</summary>
    public readonly record struct DestinationSpaceInfo(
        DestinationSpaceStatus Status,
        string Path,
        long FreeBytes,
        long TotalBytes)
    {
        public bool IsAvailable => Status == DestinationSpaceStatus.Available && FreeBytes >= 0 && TotalBytes > 0;

        /// <summary>空き容量の割合（0.0〜1.0）。取得できない場合は -1</summary>
        public double FreeRatio => IsAvailable ? Math.Clamp((double)FreeBytes / TotalBytes, 0.0, 1.0) : -1.0;

        /// <summary>使用済み容量の割合（0.0〜1.0）。取得できない場合は -1</summary>
        public double UsedRatio => IsAvailable ? Math.Clamp(1.0 - FreeRatio, 0.0, 1.0) : -1.0;

        /// <summary>空き容量が少ない警告目安（空き 10% 未満、または 5 GB 未満）</summary>
        public bool IsLowSpace => IsAvailable && (FreeRatio < 0.10 || FreeBytes < 5L * 1024 * 1024 * 1024);
    }

    /// <summary>
    /// コピー先の空き容量・総容量をタイムアウト付きで非同期取得し、表示用文字列へ整形する。
    /// NAS 応答待ちで UI が固まらないよう、取得処理はバックグラウンドで実行して期限で打ち切る。
    /// </summary>
    public static class DestinationSpaceProbe
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

        internal delegate bool SpaceReader(string path, out long freeBytes, out long totalBytes);

        /// <summary>容量取得を試みられる形式のパスか（空・不正文字・ルート無しを除外する純粋判定）</summary>
        public static bool CanAttemptQuery(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string trimmed = path.Trim();
            try
            {
                string full = Path.GetFullPath(trimmed);
                return !string.IsNullOrEmpty(Path.GetPathRoot(full));
            }
            catch
            {
                return false;
            }
        }

        public static Task<DestinationSpaceInfo> QueryAsync(
            string? path,
            TimeSpan? timeout = null,
            CancellationToken ct = default) =>
            QueryAsync(path, DefaultReader, timeout, ct);

        internal static async Task<DestinationSpaceInfo> QueryAsync(
            string? path,
            SpaceReader reader,
            TimeSpan? timeout = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(path))
                return new DestinationSpaceInfo(DestinationSpaceStatus.Empty, "", -1, -1);

            string trimmed = path.Trim();
            if (!CanAttemptQuery(trimmed))
                return new DestinationSpaceInfo(DestinationSpaceStatus.Unavailable, trimmed, -1, -1);

            TimeSpan limit = timeout ?? DefaultTimeout;
            if (limit <= TimeSpan.Zero) limit = TimeSpan.FromMilliseconds(1);

            var probeTask = Task.Run(() =>
            {
                try
                {
                    if (reader(trimmed, out long free, out long total) && free >= 0 && total > 0)
                        return new DestinationSpaceInfo(DestinationSpaceStatus.Available, trimmed, free, total);
                    return new DestinationSpaceInfo(DestinationSpaceStatus.Unavailable, trimmed, -1, -1);
                }
                catch
                {
                    return new DestinationSpaceInfo(DestinationSpaceStatus.Unavailable, trimmed, -1, -1);
                }
            });

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delayTask = Task.Delay(limit, delayCts.Token);
            var completed = await Task.WhenAny(probeTask, delayTask).ConfigureAwait(false);
            if (completed == probeTask)
            {
                delayCts.Cancel();
                return await probeTask.ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            return new DestinationSpaceInfo(DestinationSpaceStatus.TimedOut, trimmed, -1, -1);
        }

        private static bool DefaultReader(string path, out long freeBytes, out long totalBytes)
        {
            freeBytes = -1;
            totalBytes = -1;
            if (!NetworkPaths.TryResolve(path, out string resolved, out _))
                return false;
            return NetworkPaths.TryGetDiskSpace(resolved, out freeBytes, out totalBytes);
        }

        /// <summary>設定編集画面用の空き容量サマリー文字列</summary>
        public static string FormatSummary(DestinationSpaceInfo info) => info.Status switch
        {
            DestinationSpaceStatus.Empty => "",
            DestinationSpaceStatus.Available => FormatAvailable(info.FreeBytes, info.TotalBytes),
            DestinationSpaceStatus.TimedOut => L.T("コピー先の空き容量: 応答がないため取得できませんでした"),
            _ => L.T("コピー先の空き容量: 取得できません"),
        };

        /// <summary>空き容量と総容量のフォーマット（テスト可能な純粋関数）</summary>
        public static string FormatAvailable(long freeBytes, long totalBytes)
        {
            if (freeBytes < 0 || totalBytes <= 0)
                return L.T("コピー先の空き容量: 取得できません");
            double freePercent = Math.Clamp((double)freeBytes / totalBytes * 100.0, 0.0, 100.0);
            return L.F("コピー先の空き容量: {0} / 総容量 {1}（空き {2:0}%）",
                BackupManager.FormatBytes(freeBytes),
                BackupManager.FormatBytes(totalBytes),
                freePercent);
        }

        /// <summary>概要画面のコピー先一覧用の1行フォーマット</summary>
        public static string FormatDestinationEntry(string destination, DestinationSpaceInfo info) => info.Status switch
        {
            DestinationSpaceStatus.Available =>
                L.F("{0}　空き {1} / {2}（空き {3:0}%）",
                    destination,
                    BackupManager.FormatBytes(info.FreeBytes),
                    BackupManager.FormatBytes(info.TotalBytes),
                    Math.Clamp((double)info.FreeBytes / info.TotalBytes * 100.0, 0.0, 100.0)),
            DestinationSpaceStatus.TimedOut =>
                L.F("{0}　応答がないため取得できませんでした", destination),
            _ =>
                L.F("{0}　取得できません", destination),
        };

        /// <summary>概要画面に表示するコピー先一覧（有効な設定のコピー先を重複排除して順序維持）</summary>
        public static IReadOnlyList<string> CollectOverviewDestinations(IEnumerable<BackupTask> tasks)
        {
            var destinations = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var task in tasks)
            {
                if (task == null || !task.Enabled || string.IsNullOrWhiteSpace(task.Destination)) continue;
                string dst = task.Destination.Trim();
                if (seen.Add(dst))
                    destinations.Add(dst);
            }
            return destinations;
        }

        /// <summary>
        /// プレビュー結果から空き容量を問い合わせるコピー先を抽出する（延期・無効スキップを除外し、ルート単位で重複排除）。
        /// </summary>
        public static IReadOnlyList<(string Root, string Path)> CollectPreviewSpaceTargets(
            IEnumerable<TaskResult> taskResults,
            Func<string, string>? pathResolver = null)
        {
            var resolve = pathResolver ?? NetworkPaths.Resolve;
            var targets = new List<(string Root, string Path)>();
            var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in taskResults)
            {
                if (t == null || string.IsNullOrWhiteSpace(t.Destination) ||
                    t.Status is "延期" or BackupManager.DisabledSkipStatus)
                    continue;
                string resolved = resolve(t.Destination);
                string? root = SafeRoot(resolved);
                if (root != null && seenRoots.Add(root))
                    targets.Add((root, resolved));
            }
            return targets;
        }

        private static string? SafeRoot(string path)
        {
            try
            {
                string? root = Path.GetPathRoot(Path.GetFullPath(path));
                return string.IsNullOrEmpty(root) ? null : root;
            }
            catch
            {
                return null;
            }
        }
    }
}
