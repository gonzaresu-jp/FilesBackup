using System.Runtime.InteropServices;
using System.Text.Json;

namespace FilesBackup.Services
{
    /// <summary>
    /// ネットワークドライブ（Z: など）の扱い。
    ///  - ドライブ文字の割り当てはサインイン中のユーザーにしか見えず、管理者権限のタスクや
    ///    サインイン前の実行では「Z:\ が見つからない」になる。
    ///    そこで、割り当てが見えるときに \\server\share を覚えておき、実行時は UNC パスに読み替える。
    ///  - 覚えた割り当ては古いことがある（文字を外付けドライブに転用した、別の共有に変えた など）。
    ///    今の Windows の状態で確かめられたときだけ使い、違う・確かめられないときは使わない（#49）。
    ///  - NAS の電源が切れている・認証が通らないなどで接続できない場合の判定と待機。
    /// </summary>
    public static class NetworkPaths
    {
        private static readonly object Gate = new();
        private static Dictionary<string, string>? _remembered;
        private static readonly Dictionary<char, (DriveMappingEvidence Evidence, long Ticks)> LiveCache = new();
        private static (HashSet<string> Roots, long Ticks)? _mappedRootsCache;
        private static long _cacheVersion;
        private const long LiveCacheMs = 30_000;
        private static IDriveMappingSource _source = new WindowsDriveMappingSource();

        /// <summary>ドライブ文字の今の状態の調べ方（テストで差し替える）</summary>
        internal static IDriveMappingSource Source
        {
            get { lock (Gate) return _source; }
            set { lock (Gate) { _source = value; LiveCache.Clear(); _mappedRootsCache = null; _cacheVersion++; } }
        }

        /// <summary>ドライブ文字の割り当てキャッシュを破棄し、次回問い合わせ時に最新の Windows 状態を読み直す</summary>
        internal static void ClearLiveCache()
        {
            lock (Gate) { LiveCache.Clear(); _mappedRootsCache = null; _cacheVersion++; }
        }

        // 接続が切れたときに読み替える Win32 エラー（ネットワーク名が見つからない・接続が切れた など）
        private static readonly HashSet<int> NetworkErrors = new() { 51, 53, 59, 64, 67, 121, 1222, 1231, 1232, 1236, 2250 };

        // 認証が通らないときのエラー
        private static readonly HashSet<int> AuthErrors = new() { 5, 86, 1244, 1326, 1327, 1330, 1331, 1385, 1907, 2242 };

        /// <summary>
        /// ネットワーク上のパス（\\server\share、\\?\UNC\server\share）か。
        /// 拡張長のローカルパス（\\?\C:\…、\\.\C:\…）やボリュームのパス（\\?\Volume{…}\）はネットワークではない
        /// </summary>
        public static bool IsUnc(string path)
        {
            if (!path.StartsWith(@"\\", StringComparison.Ordinal))
                return false;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
                return path.AsSpan(4).StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        /// <summary>そのドライブ文字について、今の Windows から分かること（短い間は前の結果を使う）</summary>
        private static DriveMappingEvidence GetEvidence(char letter)
        {
            letter = char.ToUpperInvariant(letter);
            IDriveMappingSource source;
            lock (Gate)
            {
                if (LiveCache.TryGetValue(letter, out var hit) && Environment.TickCount64 - hit.Ticks < LiveCacheMs)
                    return hit.Evidence;
                source = _source;
            }

            var evidence = source.Query(letter);
            lock (Gate)
            {
                if (ReferenceEquals(source, _source))
                    LiveCache[letter] = (evidence, Environment.TickCount64);
            }
            return evidence;
        }

        /// <summary>今のユーザーで見えていて、つながっている割り当て（無ければ null）</summary>
        public static string? GetLiveMapping(char letter) => GetEvidence(letter).Connected;

        /// <summary>覚えている割り当て（ドライブ文字 → \\server\share）</summary>
        public static IReadOnlyDictionary<string, string> Remembered
        {
            get
            {
                lock (Gate)
                {
                    if (_remembered == null)
                    {
                        _remembered = new(StringComparer.OrdinalIgnoreCase);
                        try
                        {
                            if (File.Exists(AppPaths.NetworkDrivesPath))
                            {
                                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(AppPaths.NetworkDrivesPath));
                                if (map != null)
                                    foreach (var kv in map)
                                        if (kv.Key.Length == 1 && char.IsLetter(kv.Key[0]) && IsUnc(kv.Value))
                                            _remembered[kv.Key.ToUpperInvariant()] = kv.Value.TrimEnd('\\');
                            }
                        }
                        catch { }
                    }
                    return new Dictionary<string, string>(_remembered, StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        /// <summary>今見えているネットワークドライブの割り当てを覚える（変わっていれば保存）</summary>
        public static void Remember()
        {
            lock (Gate) { LiveCache.Clear(); _mappedRootsCache = null; _cacheVersion++; }   // 古い結果ではなく、今の割り当てを覚える
            var current = Remembered;
            var updated = new Dictionary<string, string>(current, StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    char letter = char.ToUpperInvariant(drive.Name[0]);
                    if (drive.DriveType == DriveType.Network)
                    {
                        string? unc = GetLiveMapping(letter);
                        if (unc != null) updated[letter.ToString()] = unc;
                    }
                    else
                    {
                        // かつてネットワークドライブだった文字がローカル/外付けドライブに置き換わっていれば古い記憶を消す
                        updated.Remove(letter.ToString());
                    }
                }
            }
            catch { }

            bool changed = updated.Count != current.Count ||
                           updated.Any(kv => !current.TryGetValue(kv.Key, out var v) || !string.Equals(v, kv.Value, StringComparison.OrdinalIgnoreCase));
            if (!changed) return;

            SetRemembered(updated);
        }

        /// <summary>覚えている割り当てを置き換える（テスト用にも使う）</summary>
        public static void SetRemembered(IDictionary<string, string> map)
        {
            lock (Gate)
            {
                _remembered = new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
                _mappedRootsCache = null;
                _cacheVersion++;
                try
                {
                    // 共有設定が読み取り専用なら保存しない（例外になり、このプロセスの中でだけ使う）
                    AppPaths.EnsureConfigWritable(AppPaths.NetworkDrivesPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.NetworkDrivesPath)!);
                    string json = JsonSerializer.Serialize(
                        _remembered.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value),
                        new JsonSerializerOptions { WriteIndented = true });
                    // 管理者運用モードでは Config 配下（管理者だけが書き込める）なので、標準権限のプロセスからは
                    // 保存できない（このプロセスの中でだけ使う）。同じフォルダに作った一時ファイルはフォルダの権限を引き継ぐ
                    string temp = $"{AppPaths.NetworkDrivesPath}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        File.WriteAllText(temp, json);
                        File.Move(temp, AppPaths.NetworkDrivesPath, overwrite: true);
                    }
                    finally
                    {
                        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// ネットワークドライブのパスを UNC パスに読み替える（Z:\foo → \\server\share\foo）。
        /// ローカルドライブや、割り当てが分からないパスはそのまま返す。
        /// 行き先を決められないパスもそのまま返す（覚えている共有には読み替えない）。
        /// 書き込む・削除する処理では、そのまま進めないよう TryResolve か ResolveOrThrow を使う
        /// </summary>
        public static string Resolve(string path)
        {
            TryResolve(path, out string resolved, out _);
            return resolved;
        }

        /// <summary>
        /// Resolve と同じ読み替えを行う。覚えている割り当てが今の状態と食い違う・確かめられないために
        /// 行き先を決められなければ false と、その理由を返す（resolved は元のパスのまま）
        /// </summary>
        public static bool TryResolve(string path, out string resolved, out string reason)
        {
            resolved = path;
            reason = "";
            if (!HasDriveLetter(path)) return true;

            var decision = Decide(path[0]);
            if (decision.State == DriveMappingState.Mapped)
                resolved = Join(decision.Unc!, path);
            if (decision.State != DriveMappingState.Blocked)
                return true;

            string drive = $"{char.ToUpperInvariant(path[0])}:";
            string known = string.Join(", ", decision.Candidates);
            reason = decision.Conflict switch
            {
                DriveMappingConflict.Mismatch =>
                    L.F("{0} の割り当てが、覚えているものと今の Windows の設定で違います（{1}）。ドライブを接続し直してからアプリを開くか、設定のパスを \\\\サーバー\\共有 の形にしてください", drive, known),
                DriveMappingConflict.LocalDrive =>
                    L.F("{0} は、ネットワークドライブ（{1}）にも、この PC のドライブや外付けドライブにも割り当てられているため、どちらか決められません。使うドライブを接続してからアプリを開くか、設定のパスを見直してください", drive, known),
                _ =>
                    L.F("{0} の今の割り当てを確かめられないため、前に覚えた {1} は使いません。ドライブを接続し直すか、設定のパスを \\\\サーバー\\共有 の形にしてください", drive, known),
            };
            return false;
        }

        /// <summary>Resolve と同じ読み替えを行う。行き先を決められなければ例外にする</summary>
        public static string ResolveOrThrow(string path) =>
            TryResolve(path, out string resolved, out string reason) ? resolved : throw new IOException(reason);

        /// <summary>
        /// そのパスが指しているかもしれない場所をすべて返す（行き先が決まっていれば1つだけ）。
        /// 重なりや除外の確認で、行き先を決められないパスを見落とさないために使う
        /// </summary>
        public static IReadOnlyList<string> PossiblePaths(string path)
        {
            if (!HasDriveLetter(path)) return new[] { path };
            var decision = Decide(path[0]);
            return decision.State switch
            {
                DriveMappingState.Mapped => new[] { Join(decision.Unc!, path) },
                DriveMappingState.Blocked => decision.Candidates.Select(unc => Join(unc, path)).Prepend(path).ToList(),
                _ => new[] { path },
            };
        }

        /// <summary>
        /// 割り当てが確定しているネットワークドライブの接続先フォルダ一覧（末尾区切りなし、大文字小文字無視）。
        /// ドライブ直下の強制除外（$RECYCLE.BIN・pagefile.sys 等）を、共有内サブフォルダ割り当てにも適用するために使う。
        /// DriveInfo.IsReady のようにネットワーク応答を待つ呼び出しは行わない。
        /// </summary>
        internal static IReadOnlySet<string> GetMappedRoots()
        {
            long version;
            lock (Gate)
            {
                if (_mappedRootsCache is { } hit && Environment.TickCount64 - hit.Ticks < LiveCacheMs)
                    return hit.Roots;
                version = _cacheVersion;
            }

            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (char letter = 'A'; letter <= 'Z'; letter++)
            {
                try
                {
                    var decision = Decide(letter);
                    if (decision.State == DriveMappingState.Mapped && !string.IsNullOrEmpty(decision.Unc))
                    {
                        string norm = Path.GetFullPath(decision.Unc)
                            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                        if (norm.Length > 0)
                            roots.Add(norm);
                    }
                }
                catch { }
            }

            lock (Gate)
            {
                if (_cacheVersion == version)
                    _mappedRootsCache = (roots, Environment.TickCount64);
            }
            return roots;
        }

        private static bool HasDriveLetter(string path) =>
            !string.IsNullOrWhiteSpace(path) && path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]);

        private static DriveMappingDecision Decide(char letter)
        {
            letter = char.ToUpperInvariant(letter);
            Remembered.TryGetValue(letter.ToString(), out string? remembered);
            return DriveMappingDecision.Decide(GetEvidence(letter), remembered);
        }

        private static string Join(string unc, string path)
        {
            string rest = path.Substring(2).TrimStart('\\', '/');
            return rest.Length == 0 ? unc + "\\" : unc + "\\" + rest;
        }

        /// <summary>そのパスのドライブ（共有）に今つながるか。つながらない場合は理由を返す</summary>
        public static bool IsReachable(string path, out string reason)
        {
            reason = "";
            string? root;
            try { root = Path.GetPathRoot(Path.GetFullPath(path)); }
            catch (Exception ex) { reason = ex.Message; return false; }
            if (string.IsNullOrEmpty(root)) { reason = L.T("パスが不正です"); return false; }

            try
            {
                if (Directory.Exists(root)) return true;
            }
            catch { }

            if (!IsUnc(root))
            {
                reason = L.F("{0} が見つかりません（ドライブが接続されているか確認してください）", root);
                return false;
            }

            // 共有に接続できない理由を調べる（認証・NAS の電源など）
            try
            {
                using var e = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
                e.MoveNext();
                return true;
            }
            catch (Exception ex)
            {
                reason = Describe(ex, root);
                return false;
            }
        }

        /// <summary>接続できない理由を、利用者が対処しやすい文に直す</summary>
        public static string Describe(Exception ex, string root)
        {
            int code = ex.HResult & 0xFFFF;
            bool unc = IsUnc(root);

            if (unc && (ex is UnauthorizedAccessException || AuthErrors.Contains(code)))
                return L.F("{0} の認証が通りません。Windows の「資格情報マネージャー」で、この NAS/共有のユーザー名とパスワードを登録してください", root);
            if (unc && (NetworkErrors.Contains(code) || ex is DirectoryNotFoundException))
                return L.F("{0} に接続できません（NAS の電源やネットワークを確認してください）", root);
            if (ex is DirectoryNotFoundException || code == 3 || code == 21)
                return L.F("{0} が見つかりません（ドライブが接続されているか確認してください）", root);
            return $"{root}: {ex.Message}";
        }

        /// <summary>ネットワーク障害が原因と思われる IO エラーか</summary>
        public static bool IsNetworkError(Exception ex) =>
            ex is IOException && NetworkErrors.Contains(ex.HResult & 0xFFFF);

        /// <summary>
        /// つながるまで待つ（maxWait まで、interval おきに確認）。
        /// onWaiting は待ち始めたときに1回呼ぶ。つながれば true。
        /// </summary>
        public static bool WaitUntilReachable(string path, TimeSpan maxWait, CancellationToken ct, out string reason,
                                              Action<string>? onWaiting = null, TimeSpan? interval = null)
        {
            if (IsReachable(path, out reason))
                return true;
            if (maxWait <= TimeSpan.Zero)
                return false;

            onWaiting?.Invoke(reason);
            var step = interval ?? TimeSpan.FromSeconds(15);
            var deadline = DateTime.UtcNow + maxWait;
            while (DateTime.UtcNow < deadline)
            {
                if (ct.WaitHandle.WaitOne(step))
                    ct.ThrowIfCancellationRequested();
                lock (Gate) { LiveCache.Clear(); _mappedRootsCache = null; _cacheVersion++; }
                if (IsReachable(path, out reason))
                    return true;
            }
            return false;
        }

        // ================= 空き容量 =================

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceEx(string directoryName, out ulong freeBytesAvailable,
                                                     out ulong totalBytes, out ulong totalFreeBytes);

        /// <summary>空き容量（UNC パスやマウントポイントでも取得できる）。取得できなければ -1</summary>
        public static long GetFreeSpace(string path) =>
            TryGetDiskSpace(path, out long free, out _) ? free : -1;

        /// <summary>空き容量と総容量（UNC パスやマウントポイントでも取得できる）。取得できなければ false</summary>
        public static bool TryGetDiskSpace(string path, out long freeBytes, out long totalBytes)
        {
            freeBytes = -1;
            totalBytes = -1;
            try
            {
                string full = Path.GetFullPath(path);
                // マウント先ボリュームの空き容量を正しく取れるよう、存在する最も近い親フォルダを渡す
                string? target = full;
                while (!string.IsNullOrEmpty(target) && !Directory.Exists(target))
                    target = Path.GetDirectoryName(target);
                if (string.IsNullOrEmpty(target))
                    target = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(target)) return false;
                if (!target.EndsWith('\\')) target += "\\";
                if (!GetDiskFreeSpaceEx(target, out ulong free, out ulong total, out _)) return false;
                freeBytes = (long)Math.Min(free, long.MaxValue);
                totalBytes = (long)Math.Min(total, long.MaxValue);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
