namespace FilesBackup.Services
{
    public enum RestoreSortColumn { Name, Modified, Size, Type }

    /// <summary>復元画面の一覧に表示する 1 項目（現在フォルダ・配下検索・変更ファイル一覧で共通）</summary>
    public sealed record RestoreEntry(
        string FullPath,
        string Name,
        string DisplayPath,
        bool IsDirectory,
        DateTime LastWriteTime,
        long Size,
        string TypeKey);

    public sealed record RestoreListResult(
        List<RestoreEntry> Entries,
        bool LimitReached,
        int InaccessibleCount);

    /// <summary>
    /// 復元画面の絞り込み・並び替え・配下検索・世代の変更ファイル一覧を提供する。
    /// フィルタとソートは UI に依存しない純粋関数として切り出している。
    /// </summary>
    public static class RestoreBrowser
    {
        public static string TypeSortKey(string name, bool isDirectory) =>
            isDirectory ? "" : Path.GetExtension(name).TrimStart('.').ToUpperInvariant();

        public static string DisplayType(RestoreEntry entry) =>
            entry.IsDirectory
                ? (L.IsEnglish ? "Folder" : "フォルダ")
                : (entry.TypeKey.Length > 0 ? entry.TypeKey : L.T("ファイル"));

        /// <summary>クエリに部分一致（大文字小文字を区別しない、/ と \ を同一視）する項目だけを残す</summary>
        public static List<RestoreEntry> Filter(IEnumerable<RestoreEntry> entries, string? query)
        {
            string normalizedQuery = NormalizeQuery(query);
            if (normalizedQuery.Length == 0)
                return entries.ToList();

            var result = new List<RestoreEntry>();
            foreach (var entry in entries)
            {
                if (MatchesNormalizedQuery(entry.Name, entry.DisplayPath, normalizedQuery))
                    result.Add(entry);
            }
            return result;
        }

        /// <summary>
        /// 指定したカラムと向きで並び替える。
        /// foldersFirst = true のとき、並び順の向きにかかわらずフォルダをファイルより前に保つ（既存の意図を維持）。
        /// </summary>
        public static List<RestoreEntry> Sort(
            IEnumerable<RestoreEntry> entries,
            RestoreSortColumn column,
            bool ascending,
            bool foldersFirst = true)
        {
            var list = entries.ToList();
            list.Sort((a, b) => CompareEntries(a, b, column, ascending, foldersFirst));
            return list;
        }

        /// <summary>カラムヘッダークリック時の次のソート状態（同じカラムなら反転、別カラムなら昇順）</summary>
        public static (RestoreSortColumn Column, bool Ascending) NextSort(
            RestoreSortColumn currentColumn,
            bool currentAscending,
            RestoreSortColumn clickedColumn)
        {
            return clickedColumn == currentColumn
                ? (clickedColumn, !currentAscending)
                : (clickedColumn, true);
        }

        /// <summary>指定フォルダ直下の項目を列挙する（ルート直下の世代フォルダは除く）</summary>
        public static RestoreListResult ListDirectory(
            string dir,
            string snapshotRoot,
            int maxItems,
            CancellationToken ct = default)
        {
            var di = new DirectoryInfo(dir);
            bool atRoot = string.Equals(
                Path.GetFullPath(dir).TrimEnd('\\', '/'),
                Path.GetFullPath(snapshotRoot).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);

            var entries = new List<RestoreEntry>();
            bool limitReached = false;

            foreach (var sub in di.EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                if (atRoot && sub.Name.Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (entries.Count >= maxItems)
                {
                    limitReached = true;
                    break;
                }
                entries.Add(FromDirectory(sub, sub.Name));
            }

            if (!limitReached)
            {
                foreach (var file in di.EnumerateFiles())
                {
                    ct.ThrowIfCancellationRequested();
                    if (entries.Count >= maxItems)
                    {
                        limitReached = true;
                        break;
                    }
                    entries.Add(FromFile(file, file.Name));
                }
            }

            return new RestoreListResult(entries, limitReached, InaccessibleCount: 0);
        }

        /// <summary>
        /// 指定フォルダ直下を列挙しながらクエリに一致する項目だけを収集する（ルート直下の世代フォルダは除く）。
        /// 件数上限（maxItems）は一致した項目数に対して適用するため、上限超フォルダでも後ろのファイルを見つけられる。
        /// </summary>
        public static RestoreListResult SearchDirectory(
            string dir,
            string snapshotRoot,
            string? query,
            int maxItems,
            CancellationToken ct = default)
        {
            string normalizedQuery = NormalizeQuery(query);
            if (normalizedQuery.Length == 0)
                return ListDirectory(dir, snapshotRoot, maxItems, ct);

            var di = new DirectoryInfo(dir);
            bool atRoot = string.Equals(
                Path.GetFullPath(dir).TrimEnd('\\', '/'),
                Path.GetFullPath(snapshotRoot).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);

            var entries = new List<RestoreEntry>();
            bool limitReached = false;

            foreach (var sub in di.EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                if (atRoot && sub.Name.Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!MatchesNormalizedQuery(sub.Name, sub.Name, normalizedQuery))
                    continue;
                if (entries.Count >= maxItems)
                {
                    limitReached = true;
                    break;
                }
                entries.Add(FromDirectory(sub, sub.Name));
            }

            if (!limitReached)
            {
                foreach (var file in di.EnumerateFiles())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!MatchesNormalizedQuery(file.Name, file.Name, normalizedQuery))
                        continue;
                    if (entries.Count >= maxItems)
                    {
                        limitReached = true;
                        break;
                    }
                    entries.Add(FromFile(file, file.Name));
                }
            }

            return new RestoreListResult(entries, limitReached, InaccessibleCount: 0);
        }

        /// <summary>
        /// baseDir 配下を再帰的に検索する。
        /// 上限（maxItems）に達したら打ち切り、LimitReached = true を返す。
        /// シンボリックリンク・ジャンクションは辿らない。
        /// </summary>
        public static RestoreListResult SearchRecursive(
            string baseDir,
            string snapshotRoot,
            string? query,
            int maxItems,
            CancellationToken ct,
            bool includeDirectories = true)
        {
            string normalizedQuery = NormalizeQuery(query);
            string fullRoot = Path.GetFullPath(snapshotRoot).TrimEnd('\\', '/');
            string fullBase = Path.GetFullPath(baseDir).TrimEnd('\\', '/');

            var entries = new List<RestoreEntry>();
            bool limitReached = false;
            int inaccessible = 0;

            var stack = new Stack<string>();
            stack.Push(fullBase);
            bool isBase = true;

            while (stack.Count > 0 && !limitReached)
            {
                ct.ThrowIfCancellationRequested();
                string current = stack.Pop();
                bool currentIsBase = isBase;
                isBase = false;
                bool atRoot = string.Equals(current.TrimEnd('\\', '/'), fullRoot, StringComparison.OrdinalIgnoreCase);

                DirectoryInfo di;
                try
                {
                    di = new DirectoryInfo(current);
                    var subDirs = new List<DirectoryInfo>();
                    foreach (var sub in di.EnumerateDirectories())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (atRoot && sub.Name.Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;

                        subDirs.Add(sub);

                        if (includeDirectories)
                        {
                            string rel = Path.GetRelativePath(fullBase, sub.FullName);
                            if (normalizedQuery.Length == 0 || MatchesNormalizedQuery(sub.Name, rel, normalizedQuery))
                            {
                                if (entries.Count >= maxItems)
                                {
                                    limitReached = true;
                                    break;
                                }
                                entries.Add(FromDirectory(sub, rel));
                            }
                        }
                    }

                    if (limitReached) break;

                    // 深い探索でも読みやすい順序になるよう、逆順に積む
                    for (int i = subDirs.Count - 1; i >= 0; i--)
                        stack.Push(subDirs[i].FullName);

                    foreach (var file in di.EnumerateFiles())
                    {
                        ct.ThrowIfCancellationRequested();
                        string rel = Path.GetRelativePath(fullBase, file.FullName);
                        if (normalizedQuery.Length == 0 || MatchesNormalizedQuery(file.Name, rel, normalizedQuery))
                        {
                            if (entries.Count >= maxItems)
                            {
                                limitReached = true;
                                break;
                            }
                            entries.Add(FromFile(file, rel));
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (currentIsBase) throw;
                    inaccessible++;
                }
            }

            return new RestoreListResult(entries, limitReached, inaccessible);
        }

        /// <summary>世代フォルダ内の変更ファイル一覧（空の中間フォルダを辿らず全ファイルを相対パス付きで列挙）</summary>
        public static RestoreListResult ListVersionChangedFiles(
            string snapshotRoot,
            int maxItems,
            CancellationToken ct) =>
            SearchRecursive(snapshotRoot, snapshotRoot, query: null, maxItems, ct, includeDirectories: false);

        private static RestoreEntry FromDirectory(DirectoryInfo d, string displayPath)
        {
            DateTime mtime;
            try { mtime = d.LastWriteTime; } catch { mtime = DateTime.MinValue; }
            return new RestoreEntry(d.FullName, d.Name, displayPath, IsDirectory: true, mtime, Size: 0, TypeKey: "");
        }

        private static RestoreEntry FromFile(FileInfo f, string displayPath)
        {
            DateTime mtime;
            long length;
            try { mtime = f.LastWriteTime; length = f.Length; }
            catch { mtime = DateTime.MinValue; length = 0; }
            return new RestoreEntry(f.FullName, f.Name, displayPath, IsDirectory: false, mtime, length, TypeSortKey(f.Name, isDirectory: false));
        }

        private static string NormalizeQuery(string? query) =>
            (query ?? "").Trim().Replace('/', '\\');

        private static bool MatchesNormalizedQuery(string name, string displayPath, string normalizedQuery)
        {
            if (name.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
                return true;
            string normPath = displayPath.Replace('/', '\\');
            return normPath.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
        }

        private static int CompareEntries(
            RestoreEntry a,
            RestoreEntry b,
            RestoreSortColumn column,
            bool ascending,
            bool foldersFirst)
        {
            if (foldersFirst && a.IsDirectory != b.IsDirectory)
                return a.IsDirectory ? -1 : 1;

            int cmp = column switch
            {
                RestoreSortColumn.Name => StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayPath, b.DisplayPath),
                RestoreSortColumn.Modified => DateTime.Compare(a.LastWriteTime, b.LastWriteTime),
                RestoreSortColumn.Size => a.Size.CompareTo(b.Size),
                RestoreSortColumn.Type => StringComparer.CurrentCultureIgnoreCase.Compare(DisplayType(a), DisplayType(b)),
                _ => 0,
            };

            if (!ascending) cmp = -cmp;
            if (cmp != 0) return cmp;

            int nameTie = StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayPath, b.DisplayPath);
            if (nameTie != 0) return nameTie;

            return StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath);
        }
    }
}
