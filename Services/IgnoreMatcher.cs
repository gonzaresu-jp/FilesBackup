using System.Text;
using System.Text.RegularExpressions;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    public enum IgnoreMatchKind
    {
        None,
        Path,
        Extension,
        Pattern,
        FolderName,
        AlwaysExcluded,
    }

    /// <summary>除外判定の結果。IsExcluded が true のとき、一致した種類とルールを返す</summary>
    public sealed record IgnoreMatchResult(
        bool IsExcluded,
        IgnoreMatchKind Kind,
        string MatchedRule,
        string? MatchedPath = null)
    {
        public static readonly IgnoreMatchResult Included = new(false, IgnoreMatchKind.None, "");
    }

    /// <summary>
    /// 除外ルールの照合本体。BackupManager の本番判定と、除外設定画面の「パスをテスト」の両方で同じロジックを使う。
    /// </summary>
    public sealed class IgnoreMatcher
    {
        // 各ドライブ直下で常に除外するもの（システムが使用中でコピーできない・コピーしても意味がない）
        private static readonly string[] ForcedRootFolders = { "System Volume Information", "$RECYCLE.BIN" };
        private static readonly string[] ForcedRootFiles = { "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log.tmp", "DumpStack.log" };
        private static readonly HashSet<string> ForcedRootNames = new(ForcedRootFolders.Concat(ForcedRootFiles), StringComparer.OrdinalIgnoreCase);

        public static readonly IgnoreMatcher Empty = new(new IgnoreConfig());

        private readonly Dictionary<string, string> _pathMap;
        private readonly Dictionary<string, string> _extensions;
        private readonly Dictionary<string, string> _folderNames;
        private readonly List<(Regex Regex, string Pattern)> _globs;
        private readonly List<(Regex Regex, string Pattern)> _relativeGlobs;
        private readonly IReadOnlySet<string>? _pinnedMappedRoots;

        public IgnoreConfig Config { get; }

        public IgnoreMatcher(IgnoreConfig? config)
        {
            Config = (config ?? new IgnoreConfig()).Normalize();

            _pathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Config.Paths)
            {
                // ネットワークドライブは UNC パスでも一致するよう、両方の形で持つ
                // （行き先を決められない文字は、除外が外れないよう、ありうる場所をすべて除外する）
                try
                {
                    foreach (var candidate in PossibleNormalizedPaths(p))
                        _pathMap.TryAdd(candidate, p);
                }
                catch { /* 不正なパスは無視 */ }

                try
                {
                    string normalized = Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    _pathMap.TryAdd(normalized, p);
                }
                catch { }
            }

            _extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ext in Config.Extensions)
                _extensions.TryAdd(ext, ext);

            _folderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in Config.FolderNames)
                _folderNames.TryAdd(name, name);

            // "/" を含む相対のワイルドカード（Cache/**・build/*.o）だけを、コピー元・コピー先からの相対パスと比べる。
            // それ以外（絶対パス・**/ で始まるもの・名前だけのもの）は、これまでどおりフルパスと比べる
            _globs = Config.Patterns.Where(p => !IsRelativePathGlob(p)).Select(p => (GlobToRegex(p), p)).ToList();
            _relativeGlobs = Config.Patterns.Where(IsRelativePathGlob).Select(p => (GlobToRegex(p), p)).ToList();
        }

        private IgnoreMatcher(IgnoreMatcher source, IReadOnlySet<string>? pinnedMappedRoots)
        {
            Config = source.Config;
            _pathMap = source._pathMap;
            _extensions = source._extensions;
            _folderNames = source._folderNames;
            _globs = source._globs;
            _relativeGlobs = source._relativeGlobs;
            _pinnedMappedRoots = pinnedMappedRoots;
        }

        /// <summary>
        /// 実行開始時点のネットワークドライブ割り当て一覧を保存したコピーを返す。
        /// 実行中は「保存した一覧 + 今の一覧」の合算で強制除外を判定し、途中で割り当てが外れても保護を弱めない。
        /// </summary>
        internal IgnoreMatcher WithCapturedMappedRoots() =>
            new(this, new HashSet<string>(NetworkPaths.GetMappedRoots(), StringComparer.OrdinalIgnoreCase));

        /// <summary>各ドライブ・共有直下および割り当て済みネットワークドライブ直下の強制除外項目か（pagefile.sys・System Volume Information など。世代フォルダは含まない）</summary>
        public static bool IsForcedVolumeRootItem(string fullPath, string name, out string matchedRule) =>
            IsForcedVolumeRootItem(fullPath, name, pinnedMappedRoots: null, out matchedRule);

        private static bool IsForcedVolumeRootItem(string fullPath, string name, IReadOnlySet<string>? pinnedMappedRoots, out string matchedRule)
        {
            if (ForcedRootNames.Contains(name) && IsAtVolumeOrMappedRoot(fullPath, pinnedMappedRoots))
            {
                matchedRule = name;
                return true;
            }
            matchedRule = "";
            return false;
        }

        /// <summary>常に除外する項目か（各ドライブ直下の pagefile.sys など、このアプリの版フォルダ）</summary>
        public static bool IsAlwaysExcluded(string fullPath, string name, out string matchedRule) =>
            IsAlwaysExcluded(fullPath, name, pinnedMappedRoots: null, out matchedRule);

        private static bool IsAlwaysExcluded(string fullPath, string name, IReadOnlySet<string>? pinnedMappedRoots, out string matchedRule)
        {
            if (name.Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase))
            {
                matchedRule = BackupManager.VersionsFolderName;
                return true;
            }
            return IsForcedVolumeRootItem(fullPath, name, pinnedMappedRoots, out matchedRule);
        }

        public static bool IsAlwaysExcluded(FileSystemInfo item) =>
            IsAlwaysExcluded(item.FullName, item.Name, out _);

        public static bool IsAtVolumeRoot(string fullPath)
        {
            string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
            string? parent = Path.GetDirectoryName(trimmed);
            string? root = Path.GetPathRoot(trimmed);
            return parent != null && root != null &&
                   parent.TrimEnd('\\', '/').Equals(root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAtVolumeOrMappedRoot(string fullPath, IReadOnlySet<string>? pinnedMappedRoots)
        {
            if (IsAtVolumeRoot(fullPath))
                return true;
            string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
            string? parent = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(parent))
                return false;
            string normalizedParent = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (pinnedMappedRoots != null && pinnedMappedRoots.Contains(normalizedParent))
                return true;
            return NetworkPaths.GetMappedRoots().Contains(normalizedParent);
        }

        private bool TryMatchFileBeforeAttributes(string fullPath, string fileName, string extension, out IgnoreMatchKind kind, out string rule)
        {
            if (_extensions.Count > 0 && !string.IsNullOrEmpty(extension) && _extensions.TryGetValue(extension, out var extRule))
            {
                kind = IgnoreMatchKind.Extension;
                rule = extRule;
                return true;
            }
            if (TryMatchPath(fullPath, out var pathRule))
            {
                kind = IgnoreMatchKind.Path;
                rule = pathRule;
                return true;
            }
            if (IsAlwaysExcluded(fullPath, fileName, _pinnedMappedRoots, out var forcedRule))
            {
                kind = IgnoreMatchKind.AlwaysExcluded;
                rule = forcedRule;
                return true;
            }
            kind = IgnoreMatchKind.None;
            rule = "";
            return false;
        }

        private bool TryMatchDirectoryBeforeAttributes(string fullPath, string dirName, out IgnoreMatchKind kind, out string rule)
        {
            if (TryMatchPath(fullPath, out var pathRule))
            {
                kind = IgnoreMatchKind.Path;
                rule = pathRule;
                return true;
            }
            if (_folderNames.Count > 0 && _folderNames.TryGetValue(dirName, out var folderRule))
            {
                kind = IgnoreMatchKind.FolderName;
                rule = folderRule;
                return true;
            }
            if (IsAlwaysExcluded(fullPath, dirName, _pinnedMappedRoots, out var forcedRule))
            {
                kind = IgnoreMatchKind.AlwaysExcluded;
                rule = forcedRule;
                return true;
            }
            kind = IgnoreMatchKind.None;
            rule = "";
            return false;
        }

        /// <summary>ファイル単体に対する除外判定（属性・リンク判定より先に確かめるルール）</summary>
        public bool MatchesFileBeforeAttributes(string fullPath, string fileName, string extension) =>
            TryMatchFileBeforeAttributes(fullPath, fileName, extension, out _, out _);

        /// <summary>フォルダ単体に対する除外判定（属性・リンク判定より先に確かめるルール）</summary>
        public bool MatchesDirectoryBeforeAttributes(string fullPath, string dirName) =>
            TryMatchDirectoryBeforeAttributes(fullPath, dirName, out _, out _);

        /// <summary>
        /// normalizedPath 自体またはその親フォルダが、パス指定・ドライブ直下の強制除外に含まれているか（コピー元自体のスキップ判定用）。
        /// 世代フォルダ（.FilesBackup-versions）自体はコピー元として指定する既存構成を妨げないよう含めない。
        /// </summary>
        public bool IsPathOrAncestorExcluded(string normalizedPath)
        {
            string trimmed = normalizedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (var p in _pathMap.Keys)
            {
                if (trimmed.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (trimmed.Length == 2 && trimmed[1] == ':')
                return false;

            string name = Path.GetFileName(trimmed);
            if (!string.IsNullOrEmpty(name) && IsForcedVolumeRootItem(trimmed, name, _pinnedMappedRoots, out _))
                return true;
            foreach (var anc in EnumerateAncestors(trimmed))
            {
                string ancName = Path.GetFileName(anc);
                if (!string.IsNullOrEmpty(ancName) && IsForcedVolumeRootItem(anc, ancName, _pinnedMappedRoots, out _))
                    return true;
            }
            return false;
        }

        /// <summary>ファイル単体に対する除外判定（詳細版。パステスト等で一致ルール種別を取得する用途）</summary>
        public IgnoreMatchResult MatchFile(string fullPath, string fileName, string extension, string? root = null)
        {
            if (TryMatchFileBeforeAttributes(fullPath, fileName, extension, out var kind, out var rule))
                return new IgnoreMatchResult(true, kind, rule, fullPath);
            if (TryMatchGlob(fullPath, root, out var globRule))
                return new IgnoreMatchResult(true, IgnoreMatchKind.Pattern, globRule, fullPath);
            return IgnoreMatchResult.Included;
        }

        /// <summary>フォルダ単体に対する除外判定（詳細版。パステスト等で一致ルール種別を取得する用途）</summary>
        public IgnoreMatchResult MatchDirectory(string fullPath, string dirName, string? root = null)
        {
            if (TryMatchDirectoryBeforeAttributes(fullPath, dirName, out var kind, out var rule))
                return new IgnoreMatchResult(true, kind, rule, fullPath);
            if (TryMatchGlob(fullPath, root, out var globRule))
                return new IgnoreMatchResult(true, IgnoreMatchKind.Pattern, globRule, fullPath);
            return IgnoreMatchResult.Included;
        }

        /// <summary>ミラー削除の保護判定（除外ルールに一致するものは削除しない）</summary>
        public bool IsExcludedForMirror(string dstFullPath, string dstName, string srcEquivalent, bool isDirectory, string? srcRoot, string? dstRoot)
        {
            if (IsAlwaysExcluded(dstFullPath, dstName, _pinnedMappedRoots, out _))
                return true;
            string srcTrimmed = srcEquivalent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string srcName = Path.GetFileName(srcTrimmed);
            if (!string.IsNullOrEmpty(srcName) && IsAlwaysExcluded(srcTrimmed, srcName, _pinnedMappedRoots, out _))
                return true;
            if (TryMatchPath(dstFullPath, out _) || TryMatchPath(srcEquivalent, out _))
                return true;
            if (isDirectory && _folderNames.ContainsKey(dstName))
                return true;
            if (!isDirectory && _extensions.ContainsKey(Path.GetExtension(dstName)))
                return true;
            if (TryMatchGlob(srcEquivalent, srcRoot, out _) || TryMatchGlob(dstFullPath, dstRoot, out _))
                return true;
            return false;
        }

        /// <summary>
        /// 任意のファイル/フォルダパスを本番と同じ除外ルールでテストする。
        /// 親フォルダに除外ルールが一致する場合も、本番の走査と同様に除外されるものとして判定する。
        /// </summary>
        public IgnoreMatchResult TestPath(string? inputPath, bool? isDirectory = null, IEnumerable<string>? sourceRoots = null)
        {
            string trimmed = (inputPath ?? "").Trim().Trim('"').Trim();
            if (string.IsNullOrEmpty(trimmed))
                return IgnoreMatchResult.Included;

            bool trailingSlash = trimmed.EndsWith('\\') || trimmed.EndsWith('/');
            bool? effectiveDir = isDirectory ?? (trailingSlash ? true : null);

            if (Path.IsPathFullyQualified(trimmed))
                return TestRootedPath(trimmed, effectiveDir, sourceRoots);

            return TestRelativePath(trimmed, effectiveDir);
        }

        private IgnoreMatchResult TestRootedPath(string rawPath, bool? effectiveDir, IEnumerable<string>? sourceRoots)
        {
            string full;
            try
            {
                full = NormalizeRootedPreserveRoot(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return IgnoreMatchResult.Included;
            }

            string? volumeRoot = Path.GetPathRoot(full);
            if (volumeRoot != null) volumeRoot = Path.TrimEndingDirectorySeparator(volumeRoot);
            bool isVolumeRoot = volumeRoot != null && full.Equals(volumeRoot, StringComparison.OrdinalIgnoreCase);

            if (effectiveDir == null)
            {
                try
                {
                    if (Directory.Exists(full)) effectiveDir = true;
                    else if (File.Exists(full)) effectiveDir = false;
                }
                catch { }
            }

            string? matchedSourceRoot = FindLongestMatchingRoot(full, sourceRoots);
            // 該当するコピー元が無いときは、ネットワークドライブの割り当て先フォルダ（例 J:\ → \\nas\share\sub）までの部分に
            // フォルダ名と相対ワイルドカードを当てない（利用者が入力したパスに現れないフォルダ名で誤って除外表示しないため）
            string? effectiveRoot = matchedSourceRoot ?? FindMappedDriveRoot(rawPath, full);

            // ドライブ直下や共有直下そのものがパス除外されている場合も本番と同じく配下を除外と判定する
            if (!isVolumeRoot && volumeRoot != null && TryMatchPathWithNetwork(volumeRoot, out var rootPathRule))
                return new IgnoreMatchResult(true, IgnoreMatchKind.Path, rootPathRule, volumeRoot);

            // 親フォルダを上から順に確認する（本番の走査で親が除外されれば配下もすべて除外される）
            foreach (string ancestor in EnumerateAncestors(full))
            {
                if (TryMatchPathWithNetwork(ancestor, out var ancPathRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.Path, ancPathRule, ancestor);

                string ancName = Path.GetFileName(ancestor);
                if (string.IsNullOrEmpty(ancName)) continue;

                // コピー元（または割り当て先ルート）が特定できている場合、その自身およびより上のフォルダには
                // フォルダ名・相対パターンを当てない（本番と同じ）
                bool insideSource = effectiveRoot == null ||
                    (BackupManager.IsSameOrInside(ancestor, effectiveRoot) &&
                     !SamePath(ancestor, effectiveRoot));

                if (insideSource)
                {
                    var dirHit = MatchDirectory(ancestor, ancName, effectiveRoot);
                    if (dirHit.IsExcluded) return dirHit;
                }
                else if (IsForcedVolumeRootItem(ancestor, ancName, _pinnedMappedRoots, out var forcedRule))
                {
                    return new IgnoreMatchResult(true, IgnoreMatchKind.AlwaysExcluded, forcedRule, ancestor);
                }
            }

            if (isVolumeRoot)
            {
                return TryMatchPathWithNetwork(full, out var rootRule)
                    ? new IgnoreMatchResult(true, IgnoreMatchKind.Path, rootRule, full)
                    : IgnoreMatchResult.Included;
            }

            string name = Path.GetFileName(full);

            // テスト対象がコピー元フォルダ（または割り当て先ルート）自身と一致する場合は、本番のコピー元スキップ判定（IsPathOrAncestorExcluded）と合わせる
            if (effectiveRoot != null && SamePath(full, effectiveRoot))
            {
                if (TryMatchPathWithNetwork(full, out var srcPathRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.Path, srcPathRule, full);
                if (IsForcedVolumeRootItem(full, name, _pinnedMappedRoots, out var srcForcedRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.AlwaysExcluded, srcForcedRule, full);
                return IgnoreMatchResult.Included;
            }

            if (effectiveDir == true)
            {
                if (TryMatchPathWithNetwork(full, out var pRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.Path, pRule, full);
                return MatchDirectory(full, name, effectiveRoot);
            }

            if (effectiveDir == false)
            {
                if (TryMatchPathWithNetwork(full, out var pRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.Path, pRule, full);
                return MatchFile(full, name, Path.GetExtension(name), effectiveRoot);
            }

            // 実在せず末尾に区切りも無い場合は、ファイル判定 → フォルダ判定の順で確認する
            if (TryMatchPathWithNetwork(full, out var pathHit))
                return new IgnoreMatchResult(true, IgnoreMatchKind.Path, pathHit, full);

            var fileHit = MatchFile(full, name, Path.GetExtension(name), effectiveRoot);
            if (fileHit.IsExcluded) return fileHit;

            var folderHit = MatchDirectory(full, name, effectiveRoot);
            if (folderHit.IsExcluded) return folderHit;

            return IgnoreMatchResult.Included;
        }

        private IgnoreMatchResult TestRelativePath(string rawPath, bool? effectiveDir)
        {
            string normalized = rawPath.Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
                normalized = normalized[2..];
            normalized = normalized.Trim('/');
            if (normalized.Length == 0)
                return IgnoreMatchResult.Included;

            string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return IgnoreMatchResult.Included;

            // 中間フォルダを上から順に確認
            var prefix = new StringBuilder();
            for (int i = 0; i < segments.Length - 1; i++)
            {
                string seg = segments[i];
                if (prefix.Length > 0) prefix.Append('/');
                prefix.Append(seg);
                string cumPath = prefix.ToString();

                if (_folderNames.TryGetValue(seg, out var folderRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.FolderName, folderRule, cumPath);
                if (seg.Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.AlwaysExcluded, BackupManager.VersionsFolderName, cumPath);
                if (TryMatchGlob(cumPath, root: null, out var globRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.Pattern, globRule, cumPath);
            }

            string last = segments[^1];
            if (effectiveDir != true)
            {
                string ext = Path.GetExtension(last);
                if (_extensions.Count > 0 && !string.IsNullOrEmpty(ext) && _extensions.TryGetValue(ext, out var extRule))
                    return new IgnoreMatchResult(true, IgnoreMatchKind.Extension, extRule, normalized);
            }
            if (effectiveDir != false && _folderNames.TryGetValue(last, out var lastFolderRule))
                return new IgnoreMatchResult(true, IgnoreMatchKind.FolderName, lastFolderRule, normalized);
            if (last.Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase))
                return new IgnoreMatchResult(true, IgnoreMatchKind.AlwaysExcluded, BackupManager.VersionsFolderName, normalized);
            if (TryMatchGlob(normalized, root: null, out var finalGlobRule))
                return new IgnoreMatchResult(true, IgnoreMatchKind.Pattern, finalGlobRule, normalized);

            return IgnoreMatchResult.Included;
        }

        private bool TryMatchPath(string fullPath, out string rule)
        {
            if (_pathMap.Count == 0)
            {
                rule = "";
                return false;
            }
            string key = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return _pathMap.TryGetValue(key, out rule!);
        }

        private bool TryMatchPathWithNetwork(string fullPath, out string rule)
        {
            if (TryMatchPath(fullPath, out rule))
                return true;
            if (_pathMap.Count == 0)
                return false;
            try
            {
                foreach (var candidate in PossibleNormalizedPaths(fullPath))
                {
                    if (_pathMap.TryGetValue(candidate, out rule!))
                        return true;
                }
            }
            catch { }
            rule = "";
            return false;
        }

        /// <summary>
        /// ワイルドカードに一致するか。絶対パスのワイルドカードはフルパスと、相対のワイルドカードは root（コピー元・コピー先）
        /// からの相対パスと比べる（コピー元より上のフォルダの名前に一致して、コピー元ごと除外しないように）
        /// </summary>
        public bool TryMatchGlob(string fullPath, string? root, out string matchedPattern)
        {
            if (_globs.Count > 0)
            {
                string normalized = fullPath.Replace('\\', '/');
                foreach (var (rx, pattern) in _globs)
                {
                    if (rx.IsMatch(normalized))
                    {
                        matchedPattern = pattern;
                        return true;
                    }
                }
            }

            if (_relativeGlobs.Count > 0)
            {
                string relative = fullPath;
                if (root != null)
                {
                    string r = root.TrimEnd('\\', '/');
                    if (fullPath.Length > r.Length + 1 && fullPath.StartsWith(r, StringComparison.OrdinalIgnoreCase) &&
                        (fullPath[r.Length] == '\\' || fullPath[r.Length] == '/'))
                        relative = fullPath.Substring(r.Length + 1);
                }
                relative = relative.Replace('\\', '/');
                foreach (var (rx, pattern) in _relativeGlobs)
                {
                    if (rx.IsMatch(relative))
                    {
                        matchedPattern = pattern;
                        return true;
                    }
                }
            }

            matchedPattern = "";
            return false;
        }

        private static string NormalizeRootedPreserveRoot(string path) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(NetworkPaths.Resolve(path)));

        private static string? FindMappedDriveRoot(string rawPath, string resolvedFullPath)
        {
            string? rawRoot = Path.GetPathRoot(rawPath);
            if (string.IsNullOrEmpty(rawRoot) || NetworkPaths.IsUnc(rawRoot))
                return null;
            try
            {
                string resolvedRoot = NormalizeRootedPreserveRoot(rawRoot);
                if (!SamePath(resolvedRoot, rawRoot) && BackupManager.IsSameOrInside(resolvedFullPath, resolvedRoot))
                    return resolvedRoot;
            }
            catch { }
            return null;
        }

        private static bool SamePath(string a, string b) =>
            a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
             .Equals(b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

        private static string? FindLongestMatchingRoot(string fullPath, IEnumerable<string>? sourceRoots)
        {
            if (sourceRoots == null) return null;
            string? best = null;
            foreach (var raw in sourceRoots)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    if (!BackupManager.IsSameOrInside(fullPath, raw)) continue;
                    // ドライブ直下（"C:\"）の末尾 "\" を残さないと、後続の Path.GetFullPath("C:") が
                    // カレントフォルダに解決されてしまうため Path.TrimEndingDirectorySeparator を使う
                    string norm = NormalizeRootedPreserveRoot(raw);
                    if (best == null || norm.Length > best.Length)
                        best = norm;
                }
                catch { }
            }
            return best;
        }

        private static List<string> EnumerateAncestors(string fullPath)
        {
            var stack = new Stack<string>();
            string? cur = Path.GetDirectoryName(fullPath);
            string? root = Path.GetPathRoot(fullPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            while (!string.IsNullOrEmpty(cur))
            {
                string trimmed = cur.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (root != null && trimmed.Equals(root, StringComparison.OrdinalIgnoreCase))
                    break;
                stack.Push(trimmed);
                string? next = Path.GetDirectoryName(trimmed);
                if (next == null || next.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = next;
            }

            return stack.ToList();
        }

        private static List<string> PossibleNormalizedPaths(string path) =>
            NetworkPaths.PossiblePaths(path)
                .Select(p => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .ToList();

        /// <summary>"/" を含む相対のワイルドカード（Cache/**、build/*.o。**/ で始まるものは除く）か</summary>
        internal static bool IsRelativePathGlob(string glob)
        {
            string g = glob.Replace('\\', '/').TrimStart('/');
            return !IsRootedGlob(glob) && g.Contains('/') && !g.StartsWith("**", StringComparison.Ordinal);
        }

        /// <summary>絶対パスのワイルドカード（F:\work\*.bak、\\server\share\**）か</summary>
        internal static bool IsRootedGlob(string glob)
        {
            string g = glob.Replace('\\', '/');
            return g.StartsWith("//", StringComparison.Ordinal) ||
                   (g.Length >= 3 && char.IsAsciiLetter(g[0]) && g[1] == ':' && g[2] == '/');
        }

        // ワイルドカードを正規表現に変換（* は区切り内、** は区切りをまたぐ、? は1文字）
        internal static Regex GlobToRegex(string glob)
        {
            string g = glob.Replace('\\', '/');
            // 絶対パスのパターン（F:/work/*.bak、//server/share/**）は先頭から比べる。
            // それ以外（*.tar.gz、Cache/**、build/*.o など）は相対パスのどの深さのフォルダにも一致させる
            bool rooted = IsRootedGlob(glob);
            if (!rooted) g = g.TrimStart('/');
            var sb = new StringBuilder(rooted ? "^" : "^(?:.*/)?");

            for (int i = 0; i < g.Length; i++)
            {
                char ch = g[i];
                if (ch == '*' && i + 1 < g.Length && g[i + 1] == '*')
                {
                    if (i + 2 < g.Length && g[i + 2] == '/')
                    {
                        sb.Append("(?:.*/)?");          // "**/" は 0 個以上のフォルダ
                        i += 2;
                    }
                    else if (i + 2 == g.Length && sb.Length > 0 && sb[sb.Length - 1] == '/')
                    {
                        sb.Length--;
                        sb.Append("(?:/.*)?");          // 末尾の "/**" はそのフォルダ自身と配下すべて
                        i++;
                    }
                    else
                    {
                        sb.Append(".*");
                        i++;
                    }
                }
                else if (ch == '*') sb.Append("[^/]*");
                else if (ch == '?') sb.Append("[^/]");
                else sb.Append(Regex.Escape(ch.ToString()));
            }

            sb.Append('$');
            // バックトラックしない方式で照合する（"**a**a**…" のようなパターンでも、パスの長さに比例する時間で終わる）
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        }
    }
}
