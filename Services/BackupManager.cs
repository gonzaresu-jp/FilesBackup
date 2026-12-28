using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    public enum BackupPhase { Scanning, Copying, Mirroring }

    /// <summary>進捗通知（タスク単位）</summary>
    public record BackupProgress(
        BackupPhase Phase,
        string TaskLabel,
        int Scanned,
        int EstimatedTotal,
        int Copied,
        long BytesCopied,
        long BytesPlanned,
        int Deleted,
        string Current,
        int Errors = 0,
        int TaskIndex = 0,
        int TaskCount = 0);

    public record ValidationReport(List<string> Errors, List<string> Warnings);

    public class BackupManager
    {
        private const int MaxCopyAttempts = 3;                              // 一時的なIOエラーの試行回数
        private const int ChunkSize = 100_000;                              // まとめてコピーする件数（メモリ使用量の上限）
        private const long FreeSpaceMargin = 512L * 1024 * 1024;            // 空き容量の余裕
        private const int MaxStoredErrors = 1000;                           // 保持するエラーメッセージ数
        private const int MaxLoggedErrorsPerTask = 200;                     // 1つの設定でログに詳細を書くエラー数
        private static readonly TimeSpan TimestampTolerance = TimeSpan.FromSeconds(2);   // NAS/FAT の時刻精度差を吸収
        private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);

        // 各ドライブ直下で常に除外するもの（システムが使用中でコピーできない・コピーしても意味がない）
        private static readonly string[] ForcedRootFolders = { "System Volume Information", "$RECYCLE.BIN" };
        private static readonly string[] ForcedRootFiles = { "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log.tmp", "DumpStack.log" };
        private static readonly HashSet<string> ForcedRootNames = new(ForcedRootFolders.Concat(ForcedRootFiles), StringComparer.OrdinalIgnoreCase);

        /// <summary>世代管理で前の版を残すフォルダ（コピー先の直下）。コピー元にあってもコピーせず、ミラーでも消さない</summary>
        public const string VersionsFolderName = ".FilesBackup-versions";
        /// <summary>無効な設定を全体実行・自動実行でスキップしたときの TaskResult.Status</summary>
        public const string DisabledSkipStatus = "スキップ（無効）";
        private const string VersionStampFormat = VersionFolders.StampFormat;

        // OneDrive・Google ドライブなどの「オンラインのみ」のファイル（読むとダウンロードが始まる）
        private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
        private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

        // ネットワークが切れたときに再接続を待つ時間と、1つの設定で再接続する回数の上限
        private static readonly TimeSpan ReconnectWait = TimeSpan.FromMinutes(5);
        private const int MaxReconnects = 5;

        // 再試行する価値のあるIOエラー（共有違反・ロック・ネットワーク一時障害）
        private static readonly HashSet<int> RetryableWin32Errors = new() { 32, 33, 59, 64, 121 };

        private static readonly EnumerationOptions ListOptions = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,           // 既定では隠し/システムが飛ばされるため、明示的に全件取得する
            ReturnSpecialDirectories = false,
        };

        private readonly ManualResetEventSlim _running = new(true);
        private readonly ConcurrentQueue<string> _errorMessages = new();
        private readonly ConcurrentQueue<BackupErrorDetail> _errorDetails = new();
        private int _errorCount;
        private long _lastProgressTicks;

        // 使用中のファイルを読むスナップショットと、コピーの速さの上限（実行ごと）
        private ShadowCopySet? _shadow;
        private RateLimiter? _limiter;
        private CancellationToken _runToken;

        // コピー先で使えない名前のファイル（設定ごとに一覧をログのフォルダに書き出す）
        private const int MaxReportedBadNames = 100_000;
        private readonly ConcurrentQueue<string> _badNamePaths = new();

        // この実行で作った世代フォルダ。容量の上限による整理では消さない（同じコピー先を使う他の設定の分も含む）
        private readonly HashSet<string> _runVersionDirs = new(StringComparer.OrdinalIgnoreCase);

        // 消せなかったコピー中の一時ファイル（設定の最後にもう一度消す）
        private readonly ConcurrentQueue<string> _leftoverTemps = new();

        // ネットワークの切断（設定ごとにリセット）
        private readonly object _reconnectGate = new();
        private volatile bool _connectionLost;
        private int _reconnects;

        // 除外ルール（ApplyIgnore で組み立てる）
        private IgnoreConfig _ignore = new();
        private HashSet<string> _ignorePathSet = new(StringComparer.OrdinalIgnoreCase);
        private List<string> _ignorePathList = new();
        private HashSet<string> _ignoreExtensions = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _ignoreFolderNames = new(StringComparer.OrdinalIgnoreCase);
        private List<Regex> _ignoreGlobs = new();          // 絶対パスのワイルドカード（フルパスと比べる）
        private List<Regex> _ignoreRelativeGlobs = new();  // 相対のワイルドカード（コピー元・コピー先からの相対パスと比べる）

        // 相対のワイルドカードを比べる基準（実行中の設定のコピー元・コピー先。null ならフルパスと比べる）
        private string? _globSrcRoot;
        private string? _globDstRoot;

        public List<BackupTask> Tasks { get; set; } = new();
        public BackupOptions Options { get; set; } = new();
        public IgnoreConfig Ignore => _ignore;

        /// <summary>
        /// 開始時にネットワークドライブへ接続できない場合に待つ時間。
        /// 自動実行では NAS の起動待ちなどのため数分待つ。画面からの実行では待たずに「延期」にする
        /// </summary>
        public TimeSpan NetworkWait { get; set; } = TimeSpan.Zero;

        /// <summary>暗号化アーカイブの設定（null または無効なら作らない）。自動実行で設定する</summary>
        public ArchiveConfig? Archive { get; set; }

        /// <summary>定期検証で「今日」とみなす日（テスト用。null なら今日）</summary>
        public DateTime? ScrubDayOverride { get; set; }

        /// <summary>名前の変換を、コピー先の種類によらず強制する（テスト用。null ならネットワーク上のコピー先だけ変換）</summary>
        public bool? ConvertNamesOverride { get; set; }

        /// <summary>コピー先の空き容量の取得を差し替える（テスト用。null なら実際の空き容量）</summary>
        internal Func<string, long>? FreeSpaceOverride { get; set; }

        public bool IsPaused => !_running.IsSet;
        public void Pause() => _running.Reset();
        public void Resume() => _running.Set();

        public BackupManager()
        {
            ApplyIgnore(new IgnoreConfig());
        }

        // ================= 設定の読み込み =================

        public void LoadFromJson(string jsonPath)
        {
            if (!File.Exists(jsonPath))
                throw new FileNotFoundException(L.T("設定ファイルが見つかりません"), jsonPath);
            string json = File.ReadAllText(jsonPath);
            Tasks = JsonSerializer.Deserialize<List<BackupTask>>(json) ?? new();
        }

        public void LoadIgnoreList(string ignorePath)
        {
            IgnoreConfig config = new();
            if (File.Exists(ignorePath))
            {
                config = JsonSerializer.Deserialize<IgnoreConfig>(File.ReadAllText(ignorePath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            }
            ApplyIgnore(config);
        }

        public void ApplyIgnore(IgnoreConfig config)
        {
            _ignore = config.Normalize();

            var paths = new List<string>();
            foreach (var p in _ignore.Paths)
            {
                // ネットワークドライブは UNC パスでも一致するよう、両方の形で持つ
                // （行き先を決められない文字は、除外が外れないよう、ありうる場所をすべて除外する）
                try { paths.AddRange(PossibleNormalizedPaths(p)); } catch { /* 不正なパスは無視 */ }
                try { paths.Add(Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)); } catch { }
            }

            foreach (var drive in SafeReadyDrives())
            {
                foreach (var name in ForcedRootFolders.Concat(ForcedRootFiles))
                    paths.Add(NormalizePath(Path.Combine(drive, name)));
            }

            _ignorePathList = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _ignorePathSet = new HashSet<string>(_ignorePathList, StringComparer.OrdinalIgnoreCase);
            _ignoreExtensions = new HashSet<string>(_ignore.Extensions, StringComparer.OrdinalIgnoreCase);
            _ignoreFolderNames = new HashSet<string>(_ignore.FolderNames, StringComparer.OrdinalIgnoreCase);
            // "/" を含む相対のワイルドカード（Cache/**・build/*.o）だけを、コピー元・コピー先からの相対パスと比べる。
            // それ以外（絶対パス・**/ で始まるもの・名前だけのもの）は、これまでどおりフルパスと比べる
            _ignoreGlobs = _ignore.Patterns.Where(p => !IsRelativePathGlob(p)).Select(GlobToRegex).ToList();
            _ignoreRelativeGlobs = _ignore.Patterns.Where(IsRelativePathGlob).Select(GlobToRegex).ToList();
        }

        private static IEnumerable<string> SafeReadyDrives()
        {
            var roots = new List<string>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try { if (d.IsReady) roots.Add(d.RootDirectory.FullName); } catch { }
                }
            }
            catch { }
            return roots;
        }

        // ================= 事前チェック =================

        /// <summary>
        /// 危険な設定を列挙する（保存時・実行時に使用）。
        ///  - コピー先がコピー元（または同一）の配下 → 無限コピーになる
        ///  - コピー先がシステムドライブ直下や Windows・Program Files → 誤操作でシステムを壊す恐れ
        /// </summary>
        public static List<string> FindConfigErrors(IEnumerable<BackupTask> tasks)
        {
            var errors = new List<string>();
            var protectedDirs = GetProtectedDirectories().ToList();
            string systemRoot = NormalizePath(Path.GetPathRoot(Environment.SystemDirectory)!);

            foreach (var task in tasks)
            {
                if (task == null || string.IsNullOrWhiteSpace(task.Source) || string.IsNullOrWhiteSpace(task.Destination))
                    continue;

                try
                {
                    if (IsSameOrInside(task.Destination, task.Source))
                    {
                        errors.Add(L.F("コピー先がコピー元の配下になっています: {0} → {1}", task.Source, task.Destination));
                        continue;
                    }

                    if (NormalizePath(task.Destination).Equals(systemRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add(L.F("コピー先がシステムドライブ直下です: {0}", task.Destination));
                        continue;
                    }

                    string? hit = protectedDirs.FirstOrDefault(p => IsSameOrInside(task.Destination, p));
                    if (hit != null)
                        errors.Add(L.F("コピー先がシステムの保護領域です: {0}（{1}）", task.Destination, hit));
                }
                catch (Exception ex)
                {
                    errors.Add(L.F("パスが不正です: {0} → {1}（{2}）", task.Source, task.Destination, ex.Message));
                }
            }
            return errors;
        }

        /// <summary>
        /// ミラーモードを適用すると危険なタスクを列挙する。
        /// コピー先が他のタスクのコピー元・コピー先や、自分のコピー元と重なっていると、
        /// 「コピー元に無いファイル」として他のデータを消してしまうため。
        /// </summary>
        public static List<string> FindMirrorConflicts(IReadOnlyList<BackupTask> tasks, out HashSet<int> blocked) =>
            FindMirrorConflictsCore(tasks, null, out blocked);

        /// <summary>
        /// 実効オプションでミラーモードが有効なタスクについて、他タスクや自分自身と重なる危険なタスクを列挙する。
        /// ミラー無効のタスクは対象外だが、ミラー有効なタスクのコピー先がミラー無効なタスクのコピー元・コピー先と重なる場合はブロックする。
        /// </summary>
        public static List<string> FindMirrorConflicts(IReadOnlyList<BackupTask> tasks, BackupOptions globalOptions, out HashSet<int> blocked) =>
            FindMirrorConflictsCore(tasks, globalOptions, out blocked);

        private static List<string> FindMirrorConflictsCore(IReadOnlyList<BackupTask> tasks, BackupOptions? globalOptions, out HashSet<int> blocked)
        {
            var messages = new List<string>();
            blocked = new HashSet<int>();

            for (int i = 0; i < tasks.Count; i++)
            {
                var a = tasks[i];
                if (a == null || string.IsNullOrWhiteSpace(a.Source) || string.IsNullOrWhiteSpace(a.Destination))
                    continue;
                if (globalOptions != null && !TaskOptionsResolver.Resolve(globalOptions, a).MirrorMode)
                    continue;

                try
                {
                    if (Overlaps(a.Destination, a.Source))
                    {
                        blocked.Add(i);
                        messages.Add(L.F("コピー元とコピー先が重なっています: {0} → {1}", a.Source, a.Destination));
                        continue;
                    }

                    for (int j = 0; j < tasks.Count; j++)
                    {
                        if (i == j) continue;
                        var b = tasks[j];
                        if (b == null || string.IsNullOrWhiteSpace(b.Source) || string.IsNullOrWhiteSpace(b.Destination))
                            continue;

                        if (Overlaps(a.Destination, b.Destination))
                        {
                            blocked.Add(i);
                            messages.Add(L.F("コピー先が他の設定のコピー先と重なっています: {0} と {1}", a.Destination, b.Destination));
                            break;
                        }
                        if (Overlaps(a.Destination, b.Source))
                        {
                            blocked.Add(i);
                            messages.Add(L.F("コピー先が他の設定のコピー元と重なっています: {0} と {1}", a.Destination, b.Source));
                            break;
                        }
                    }
                }
                catch
                {
                    blocked.Add(i);
                }
            }
            return messages.Distinct().ToList();
        }

        /// <summary>同じコピー先を共有する世代管理有効な設定の間で解決した保持期間・容量上限</summary>
        public readonly record struct SharedVersionPolicy(int RetentionDays, long MaxVersionBytes, bool HasRetentionConflict, bool HasLimitConflict);

        /// <summary>
        /// 同じコピー先（解決後または未確定ネットワークドライブのありうる行き先）を共有する設定をまとめ、
        /// 世代整理に使う最も残す側の値を決める。
        /// 保持日数は最大値、容量上限は 1 つでも上限なし（0）なら上限なし、そうでなければ最大値。
        /// 世代管理（実効 KeepVersions）が有効な設定だけを対象とする。
        /// </summary>
        public static Dictionary<string, SharedVersionPolicy> ResolveSharedVersionPolicies(
            IReadOnlyList<BackupTask> tasks,
            BackupOptions globalOptions,
            out List<string> conflictMessages,
            out Dictionary<int, string> taskWarnings)
        {
            conflictMessages = new List<string>();
            taskWarnings = new Dictionary<int, string>();
            var policies = new Dictionary<string, SharedVersionPolicy>(StringComparer.OrdinalIgnoreCase);

            var groups = new Dictionary<string, List<(int Index, BackupTask Task, BackupOptions Effective)>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < tasks.Count; i++)
            {
                var task = tasks[i];
                if (task == null || string.IsNullOrWhiteSpace(task.Source) || string.IsNullOrWhiteSpace(task.Destination))
                    continue;

                var eff = TaskOptionsResolver.Resolve(globalOptions, task);
                if (!eff.KeepVersions)
                    continue;

                List<string> candidates;
                try { candidates = PossibleNormalizedPaths(task.Destination); }
                catch { continue; }

                foreach (string dstKey in candidates)
                {
                    if (!groups.TryGetValue(dstKey, out var list))
                    {
                        list = new List<(int, BackupTask, BackupOptions)>();
                        groups[dstKey] = list;
                    }
                    list.Add((i, task, eff));
                }
            }

            // 同じ設定の組が未確定ドライブ文字と候補 UNC の両方で重複する場合は 1 件にまとめる
            var emittedMemberSets = new HashSet<string>(StringComparer.Ordinal);
            var seenMessages = new HashSet<string>(StringComparer.Ordinal);
            var perTaskLines = new Dictionary<int, List<string>>();

            // 設定にそのまま書かれたパスと一致するキーを優先して表示用パスを選ぶ
            var orderedGroups = groups
                .OrderByDescending(kv => kv.Value.Any(e => TryNormalizeRawPath(e.Task.Destination, out var raw) &&
                                                           raw.Equals(kv.Key, StringComparison.OrdinalIgnoreCase)))
                .ThenBy(kv => kv.Value[0].Index);

            foreach (var (dstKey, entries) in orderedGroups)
            {
                var policy = BuildSharedVersionPolicy(dstKey, entries, out var taskLines);
                policies[dstKey] = policy;

                if (taskLines.Count == 0)
                    continue;

                string memberKey = string.Join(",", entries.Select(e => e.Index));
                if (!emittedMemberSets.Add(memberKey))
                    continue;

                foreach (string msg in taskLines)
                {
                    if (seenMessages.Add(msg))
                        conflictMessages.Add(msg);
                }

                foreach (var e in entries)
                {
                    if (!perTaskLines.TryGetValue(e.Index, out var list))
                    {
                        list = new List<string>();
                        perTaskLines[e.Index] = list;
                    }
                    foreach (string msg in taskLines)
                    {
                        if (!list.Contains(msg, StringComparer.Ordinal))
                            list.Add(msg);
                    }
                }
            }

            foreach (var (idx, lines) in perTaskLines)
                taskWarnings[idx] = string.Join("\n", lines);

            return policies;
        }

        /// <summary>
        /// 実行時に解決済みのコピー先パスに対して、同じコピー先（または未確定ネットワークドライブのありうる行き先）を持つ
        /// 世代管理有効な設定をその時点で集め直し、最も残す側の保持期間・容量上限を返す。
        /// </summary>
        public static SharedVersionPolicy ResolveSharedVersionPolicyForDestination(
            IReadOnlyList<BackupTask> tasks,
            BackupOptions globalOptions,
            int currentTaskIndex,
            string resolvedDestination,
            out List<string> conflictMessages)
        {
            conflictMessages = new List<string>();
            string targetKey = NormalizeFullPath(resolvedDestination);
            var entries = new List<(int Index, BackupTask Task, BackupOptions Effective)>();

            for (int i = 0; i < tasks.Count; i++)
            {
                var task = tasks[i];
                if (task == null || string.IsNullOrWhiteSpace(task.Source) || string.IsNullOrWhiteSpace(task.Destination))
                    continue;

                var eff = TaskOptionsResolver.Resolve(globalOptions, task);
                if (!eff.KeepVersions)
                    continue;

                if (i == currentTaskIndex)
                {
                    entries.Add((i, task, eff));
                    continue;
                }

                List<string> candidates;
                try { candidates = PossibleNormalizedPaths(task.Destination); }
                catch { continue; }

                if (candidates.Any(c => c.Equals(targetKey, StringComparison.OrdinalIgnoreCase)))
                    entries.Add((i, task, eff));
            }

            if (entries.Count == 0)
            {
                var fallback = currentTaskIndex >= 0 && currentTaskIndex < tasks.Count
                    ? TaskOptionsResolver.Resolve(globalOptions, tasks[currentTaskIndex])
                    : TaskOptionsResolver.Resolve(globalOptions, null);
                return new SharedVersionPolicy(Math.Max(1, fallback.VersionRetentionDays), Math.Max(0, fallback.MaxVersionBytes), false, false);
            }

            return BuildSharedVersionPolicy(targetKey, entries, out conflictMessages);
        }

        private static SharedVersionPolicy MergeMorePermissivePolicy(SharedVersionPolicy a, SharedVersionPolicy b)
        {
            int retentionDays = Math.Max(Math.Max(1, a.RetentionDays), Math.Max(1, b.RetentionDays));
            long maxVersionBytes = (a.MaxVersionBytes <= 0 || b.MaxVersionBytes <= 0)
                ? 0
                : Math.Max(a.MaxVersionBytes, b.MaxVersionBytes);
            return new SharedVersionPolicy(
                retentionDays,
                maxVersionBytes,
                a.HasRetentionConflict || b.HasRetentionConflict,
                a.HasLimitConflict || b.HasLimitConflict);
        }

        private SharedVersionPolicy ResolveEffectiveSharedVersionPolicy(
            int taskIndex,
            string resolvedDestination,
            IReadOnlyDictionary<string, SharedVersionPolicy>? initialPolicies,
            SharedVersionPolicy baseline,
            HashSet<string>? loggedVersionConflicts,
            bool refreshDriveMappings)
        {
            if (refreshDriveMappings && Tasks.Count > 1)
                NetworkPaths.ClearLiveCache();

            var policy = baseline;
            string dstKey = NormalizeFullPath(resolvedDestination);
            if (initialPolicies != null && initialPolicies.TryGetValue(dstKey, out var initialPolicy))
                policy = MergeMorePermissivePolicy(policy, initialPolicy);

            var runtimePolicy = ResolveSharedVersionPolicyForDestination(Tasks, Options, taskIndex, resolvedDestination, out var runtimeConflicts);
            policy = MergeMorePermissivePolicy(policy, runtimePolicy);
            foreach (string msg in runtimeConflicts)
            {
                if (loggedVersionConflicts == null || loggedVersionConflicts.Add(msg))
                    Logger.Warn(msg);
            }
            return policy;
        }

        private static SharedVersionPolicy BuildSharedVersionPolicy(
            string dstKey,
            List<(int Index, BackupTask Task, BackupOptions Effective)> entries,
            out List<string> messages)
        {
            messages = new List<string>();

            int maxRetention = entries.Max(e => Math.Max(1, e.Effective.VersionRetentionDays));
            bool anyUnlimited = entries.Any(e => e.Effective.MaxVersionBytes <= 0);
            long maxLimit = anyUnlimited ? 0 : entries.Max(e => e.Effective.MaxVersionBytes);

            bool retentionConflict = entries.Count > 1 &&
                entries.Select(e => Math.Max(1, e.Effective.VersionRetentionDays)).Distinct().Count() > 1;
            bool limitConflict = entries.Count > 1 &&
                entries.Select(e => Math.Max(0L, e.Effective.MaxVersionBytes)).Distinct().Count() > 1;

            var policy = new SharedVersionPolicy(maxRetention, maxLimit, retentionConflict, limitConflict);
            if (!retentionConflict && !limitConflict)
                return policy;

            string displayDst = ChooseSharedDestinationLabel(dstKey, entries);
            if (retentionConflict)
                messages.Add(L.F("同じコピー先（{0}）を使う設定の間で前の版の保持期間が異なるため、最も長い {1} 日を適用します", displayDst, maxRetention));
            if (limitConflict)
            {
                messages.Add(maxLimit <= 0
                    ? L.F("同じコピー先（{0}）を使う設定の間で前の版の容量の上限が異なるため、上限なしを適用します", displayDst)
                    : L.F("同じコピー先（{0}）を使う設定の間で前の版の容量の上限が異なるため、最も大きい上限（{1}）を適用します", displayDst, FormatBytes(maxLimit)));
            }
            return policy;
        }

        private static string ChooseSharedDestinationLabel(
            string dstKey,
            List<(int Index, BackupTask Task, BackupOptions Effective)> entries)
        {
            foreach (var e in entries)
            {
                if (TryNormalizeRawPath(e.Task.Destination, out var raw) &&
                    raw.Equals(dstKey, StringComparison.OrdinalIgnoreCase))
                    return e.Task.Destination;
            }

            if (TryNormalizeRawPath(entries[0].Task.Destination, out var firstRaw) &&
                entries.All(e => TryNormalizeRawPath(e.Task.Destination, out var raw) &&
                                 raw.Equals(firstRaw, StringComparison.OrdinalIgnoreCase)))
                return entries[0].Task.Destination;

            return dstKey;
        }

        private static bool TryNormalizeRawPath(string path, out string normalized)
        {
            try
            {
                normalized = NormalizeFullPath(path);
                return true;
            }
            catch
            {
                normalized = "";
                return false;
            }
        }

        /// <summary>実行前の検証（コピー元の有無、書き込み可否、ドライブの有無、ミラーの安全性など）</summary>
        public ValidationReport Validate() => Validate(targetTaskIndex: null);

        /// <summary>実行前の検証。targetTaskIndex を指定するとその設定だけ、null のときは有効な設定だけを対象にする</summary>
        public ValidationReport Validate(int? targetTaskIndex)
        {
            var selection = BackupTaskSelection.Select(Tasks, targetTaskIndex);
            var activeTasks = selection.Targets.Select(x => x.Task).ToList();
            var errors = FindConfigErrors(activeTasks);
            var warnings = new List<string>();

            if (Tasks.Count == 0)
                warnings.Add(L.T("バックアップ設定がありません。"));
            else if (targetTaskIndex == null && activeTasks.Count == 0)
                warnings.Add(L.T("有効なバックアップ設定がありません（すべて無効です）。"));

            if (selection.SkippedDisabled.Count > 0)
                warnings.Add(L.F("無効な設定が {0} 件あります（全体実行ではスキップします）。", selection.SkippedDisabled.Count));

            foreach (var task in activeTasks)
            {
                if (string.IsNullOrWhiteSpace(task.Source) || string.IsNullOrWhiteSpace(task.Destination))
                {
                    warnings.Add(L.T("コピー元またはコピー先が空の設定があります（実行時はスキップします）。"));
                    continue;
                }

                try
                {
                    bool srcKnown = NetworkPaths.TryResolve(task.Source, out string src, out string srcReason);
                    bool dstKnown = NetworkPaths.TryResolve(task.Destination, out string dst, out string dstReason);

                    if (!srcKnown || (NetworkPaths.IsUnc(src) && !NetworkPaths.IsReachable(src, out srcReason)))
                        warnings.Add(L.F("コピー元に接続できません（実行時は延期します）: {0}（{1}）", task.Source, srcReason));
                    else if (!Directory.Exists(src))
                        warnings.Add(L.F("コピー元が見つかりません（実行時はスキップします）: {0}", task.Source));

                    if (!dstKnown || !NetworkPaths.IsReachable(dst, out dstReason))
                        errors.Add(L.F("コピー先に接続できません（実行時は延期します）: {0}（{1}）", task.Destination, dstReason));
                    else if (!CanWrite(dst, out string reason))
                        errors.Add(L.F("コピー先に書き込めません: {0}（{1}）", task.Destination, reason));
                }
                catch (Exception ex)
                {
                    errors.Add(L.F("パスが不正です: {0} → {1}（{2}）", task.Source, task.Destination, ex.Message));
                }
            }

            var activeIndices = selection.Targets.Select(x => x.Index).ToHashSet();

            var mirrorConflicts = FindMirrorConflicts(Tasks, Options, out var mirrorBlocked);
            if (mirrorBlocked.Overlaps(activeIndices))
            {
                foreach (var m in mirrorConflicts)
                    warnings.Add(L.F("ミラーモードを適用しません（{0}）", m));
            }

            ResolveSharedVersionPolicies(Tasks, Options, out var versionConflicts, out var versionTaskWarnings);
            if (versionTaskWarnings.Keys.Any(activeIndices.Contains))
            {
                foreach (var m in versionConflicts)
                    warnings.Add(m);
            }

            return new ValidationReport(errors.Distinct().ToList(), warnings.Distinct().ToList());
        }

        // 実際に一時ファイルを作ってみて書き込みできるか確かめる（コピー先がまだ無ければ、存在する親フォルダで確認）
        private static bool CanWrite(string path, out string reason)
        {
            reason = "";
            try
            {
                string dir = Path.GetFullPath(path);
                while (!Directory.Exists(dir))
                {
                    string? parent = Path.GetDirectoryName(dir);
                    if (string.IsNullOrEmpty(parent)) { reason = L.T("フォルダがありません"); return false; }
                    dir = parent;
                }

                string probe = Path.Combine(dir, $".filesbackup_write_test_{Guid.NewGuid():N}.tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        // ================= 実行 =================

        public int ExecuteAll() => ExecuteAllWithResult().FilesCopied;

        /// <summary>
        /// すべてのタスクを順に実行する。
        /// dryRun = true のときはコピー・削除を行わず、件数だけ数える（履歴には残さない）。
        /// 中止された場合は例外ではなく Cancelled = true の結果を返す。
        /// </summary>
        public BackupResult ExecuteAllWithResult(
            CancellationToken ct = default,
            IProgress<BackupProgress>? progress = null,
            bool dryRun = false,
            string trigger = "manual",
            int? targetTaskIndex = null)
        {
            var result = new BackupResult
            {
                Timestamp = DateTime.Now,
                Trigger = trigger,
                SingleTask = targetTaskIndex != null,
            };
            var sw = Stopwatch.StartNew();
            _errorMessages.Clear();
            _errorDetails.Clear();
            _errorCount = 0;
            _runVersionDirs.Clear();

            string label = dryRun ? L.T("プレビュー") : L.T("バックアップ");
            Logger.CleanOldLogs();
            Logger.Info(L.F("=== {0}開始 ===", label));

            // 割り当てが見えているネットワークドライブを覚えておく（管理者権限のタスクで UNC パスに読み替えるため）
            NetworkPaths.Remember();

            var mirrorConflicts = FindMirrorConflicts(Tasks, Options, out var mirrorBlocked);
            foreach (var m in mirrorConflicts)
                Logger.Warn(L.F("ミラーモードを適用しません: {0}", m));

            var initialVersionPolicies = ResolveSharedVersionPolicies(Tasks, Options, out var versionConflicts, out _);
            var loggedVersionConflicts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in versionConflicts)
            {
                if (loggedVersionConflicts.Add(m))
                    Logger.Warn(m);
            }

            var estimates = EstimateScanCounts();

            _runToken = ct;
            _shadow = Options.UseShadowCopy && AppEdition.CanUseShadowCopy && !dryRun ? new ShadowCopySet() : null;
            _limiter = Options.MaxBytesPerSecond > 0 && !dryRun ? new RateLimiter(Options.MaxBytesPerSecond) : null;
            if (_limiter != null)
                Logger.Info(L.F("コピーの速さを {0}/秒 までに抑えます", FormatBytes(Options.MaxBytesPerSecond)));

            try
            {
                var selection = BackupTaskSelection.Select(Tasks, targetTaskIndex);
                var targetIndices = selection.Targets.Select(x => x.Index).ToHashSet();
                var skippedDisabled = selection.SkippedDisabled.Select(x => x.Index).ToHashSet();

                for (int i = 0; i < Tasks.Count; i++)
                {
                    if (!targetIndices.Contains(i) && !skippedDisabled.Contains(i))
                        continue;

                    var task = Tasks[i];
                    var tr = new TaskResult { Source = task.Source, Destination = task.Destination };
                    result.TaskResults.Add(tr);

                    if (skippedDisabled.Contains(i))
                    {
                        tr.Status = DisabledSkipStatus;
                        tr.Message = L.T("設定が無効のためスキップしました");
                        Logger.Info(L.F("スキップ（無効な設定）: {0} -> {1}", task.Source, task.Destination));
                        continue;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        tr.Status = "中止";
                        result.Cancelled = true;
                        continue;
                    }

                    try
                    {
                        estimates.TryGetValue(Key(task), out int estimate);
                        bool mirror = TaskOptionsResolver.Resolve(Options, task).MirrorMode && !mirrorBlocked.Contains(i);
                        RunTask(i, task, tr, mirror, dryRun, estimate, i + 1, Tasks.Count, progress, ct, loggedVersionConflicts, initialVersionPolicies);
                    }
                    catch (OperationCanceledException)
                    {
                        tr.Status = "中止";
                        result.Cancelled = true;
                        Logger.Warn(L.F("中止しました: {0} -> {1}", task.Source, task.Destination));
                    }
                    catch (Exception ex)
                    {
                        tr.Status = "エラー";
                        tr.Message = ex.Message;
                        tr.Errors++;
                        RecordError($"{task.Source} -> {task.Destination}: {ex.Message}", task.Source, BackupErrorScope.Task);
                        Logger.Error(L.F("タスクの実行に失敗しました: {0} -> {1}", task.Source, task.Destination), ex);
                    }

                    result.FilesScanned += tr.FilesScanned;
                    result.FilesCopied += tr.FilesCopied;
                    result.FilesSkipped += tr.FilesSkipped;
                    result.FilesDeleted += tr.FilesDeleted;
                    result.BytesCopied += tr.BytesCopied;
                }

                // ---- 暗号化アーカイブ（間隔が来たものだけ。単体実行では作らない）----
                if (!dryRun && !result.Cancelled && targetTaskIndex == null && Archive is { Enabled: true } archive)
                    RunArchives(archive, result, progress, ct);
            }
            finally
            {
                _shadow?.Dispose();
                _shadow = null;
                _limiter = null;
            }

            sw.Stop();
            result.Duration = sw.Elapsed;
            result.Errors = _errorCount;
            result.ErrorMessages = _errorMessages.Take(MaxStoredErrors).ToList();
            result.ErrorDetails = _errorDetails.IsEmpty ? null : _errorDetails.Take(MaxStoredErrors).ToList();

            Logger.Info(L.F(result.Cancelled
                    ? "=== {0}中止: コピー{1}件, スキップ{2}件, 削除{3}件, エラー{4}件 ({5:F1}秒, {6}) ==="
                    : "=== {0}完了: コピー{1}件, スキップ{2}件, 削除{3}件, エラー{4}件 ({5:F1}秒, {6}) ===",
                label, result.FilesCopied, result.FilesSkipped, result.FilesDeleted, result.Errors,
                result.Duration.TotalSeconds, FormatBytes(result.BytesCopied)));

            if (!dryRun)
                Logger.AppendHistory(result);

            return result;
        }

        /// <summary>間隔によらず、対象のコピー元の暗号化アーカイブを今すぐ作る（設定画面の「今すぐ作成」）</summary>
        public List<ArchiveService.ArchiveOutcome> CreateArchivesNow(ArchiveConfig archive, CancellationToken ct, IProgress<string>? status = null)
        {
            var result = new BackupResult();
            var outcomes = new List<ArchiveService.ArchiveOutcome>();
            var progress = status == null ? null : new Progress<BackupProgress>(p => status.Report(p.Current));
            _limiter = Options.MaxBytesPerSecond > 0 ? new RateLimiter(Options.MaxBytesPerSecond) : null;
            try
            {
                RunArchives(archive, result, progress, ct, force: true, outcomes);
            }
            finally
            {
                _limiter = null;
            }
            return outcomes;
        }

        private void RunArchives(ArchiveConfig archive, BackupResult result, IProgress<BackupProgress>? progress, CancellationToken ct,
                                 bool force = false, List<ArchiveService.ArchiveOutcome>? outcomes = null)
        {
            // 同じコピー元（大文字・小文字や末尾の区切りだけが違うものを含む）は1回だけ作る（無効な設定は対象外）
            var targets = Tasks.Where(t => t.Enabled && t.Archive && !string.IsNullOrWhiteSpace(t.Source))
                               .GroupBy(t => ArchiveService.SourceKey(t.Source), StringComparer.Ordinal).Select(g => g.First()).ToList();
            if (targets.Count == 0) return;

            if (string.IsNullOrWhiteSpace(archive.Folder))
            {
                Logger.Warn(L.T("暗号化アーカイブの保存先が設定されていないため、作成しませんでした"));
                return;
            }

            string password = Secrets.Unprotect(archive.PasswordProtected);
            foreach (var task in targets)
            {
                if (ct.IsCancellationRequested) break;

                // 日時はコピー元ごとに取る（ZIP の名前に使う。前のコピー元の作成に時間がかかっても、作った時刻にする）
                var now = DateTime.Now;
                if (!force && !ArchiveService.IsDue(archive, task.Source, now)) continue;

                var tr = new TaskResult { Source = task.Source, Destination = archive.Folder };
                result.TaskResults.Add(tr);
                string label = L.F("{0} → 暗号化アーカイブ", task.Source);
                try
                {
                    _running.Wait(ct);   // 一時停止中はここで待つ

                    // コピー元自体が除外設定に含まれていれば作らない（通常のバックアップと同じ）
                    string srcNormalized = NormalizePath(task.Source);
                    if (_ignorePathList.Any(p => IsSameOrInsideNormalized(srcNormalized, p)))
                    {
                        tr.Status = "スキップ";
                        tr.Message = L.T("コピー元が除外設定に含まれています");
                        Logger.Warn(L.F("暗号化アーカイブを作りません（コピー元が除外設定に含まれています）: {0}", task.Source));
                        outcomes?.Add(new ArchiveService.ArchiveOutcome(task.Source, null, 0, 0, 0, $"{task.Source}: {tr.Message}"));
                        continue;
                    }

                    _globSrcRoot = Path.GetFullPath(NetworkPaths.Resolve(task.Source));
                    _globDstRoot = null;
                    var outcome = ArchiveService.Create(task.Source, archive.Folder, password, now,
                        f => !IsFileExcluded(f, new Counters()) && !IsOnlineOnly(f.Attributes),
                        d => !IsDirExcluded(d, new Counters()) && !d.Name.Equals(VersionsFolderName, StringComparison.OrdinalIgnoreCase),
                        ct,
                        s => progress?.Report(new BackupProgress(BackupPhase.Copying, label, 0, 0, 0, 0, 0, 0, s,
                            Volatile.Read(ref _errorCount), Tasks.Count, Tasks.Count)),
                        _limiter,
                        token => _running.Wait(token));
                    outcomes?.Add(outcome);
                    tr.FilesCopied = outcome.Files;
                    tr.BytesCopied = outcome.Bytes;
                    tr.Errors = outcome.Errors;
                    tr.Message = outcome.Message;
                    if (outcome.ZipPath == null)
                    {
                        tr.Status = "エラー";
                        RecordError($"{label}: {outcome.Message}", task.Source, BackupErrorScope.Task);
                        Logger.Warn(outcome.Message);
                    }
                    else
                    {
                        // 読めなかったファイルは、バックアップ結果のエラー件数にも入れる（通知・履歴に反映する）
                        if (outcome.Errors > 0)
                            RecordErrors(outcome.Errors, $"{label}: {outcome.Message}", task.Source, BackupErrorScope.Task);
                        tr.Status = outcome.Errors > 0 ? "完了（エラーあり）" : "完了";
                        int removed = ArchiveService.Prune(archive.Folder, task.Source, archive.Keep);
                        if (removed > 0) tr.Message += L.F(" / 古いアーカイブを {0} 件削除", removed);
                    }
                }
                catch (OperationCanceledException)
                {
                    tr.Status = "中止";
                    result.Cancelled = true;
                    outcomes?.Add(new ArchiveService.ArchiveOutcome(task.Source, null, 0, 0, 0, $"{task.Source}: {L.T("中止")}"));
                }
                catch (Exception ex)
                {
                    tr.Status = "エラー";
                    tr.Message = ex.Message;
                    tr.Errors++;
                    RecordError($"{label}: {ex.Message}", task.Source, BackupErrorScope.Task);
                    Logger.Error(L.F("暗号化アーカイブを作成できませんでした: {0}", task.Source), ex);
                    outcomes?.Add(new ArchiveService.ArchiveOutcome(task.Source, null, 0, 0, 1, ex.Message));
                }
            }
        }

        /// <summary>
        /// 定期検証の対象か。相対パスから決まる番号（0～cycle-1）が、日付から決まる番号と一致するファイルを検証する。
        /// 毎日実行すれば cycle 日で全ファイルを一巡する
        /// </summary>
        public static bool IsScrubTarget(string relativePath, int cycle, DateTime day)
        {
            if (cycle <= 0) return false;
            if (cycle == 1) return true;
            uint h = 2166136261;
            foreach (char ch in relativePath.ToLowerInvariant())
            {
                h ^= ch;
                h *= 16777619;
            }
            int today = (int)((day.Date - new DateTime(2000, 1, 1)).TotalDays % cycle);
            return h % (uint)cycle == today;
        }

        private sealed class Counters
        {
            public int Scanned, Copied, Skipped, Deleted, Errors, UnreadableDirs, LinksSkipped, UnsupportedNames;
            public int OnlineOnly, Renamed, Versioned, FromShadow, Locked, ScrubChecked, ScrubMismatch, DstAccessDenied;
            public long Bytes, PlannedBytes;
            public int VersionTooLarge, VersionsPruned;
            public long OverwriteVersionBytes, VersionsPrunedBytes;   // 上書きで前の版に移した量、容量の上限で消した量

            /// <summary>容量の上限の整理で、消せなかった・大きさを確認できなかった世代（何度試しても1件と数えるよう、パスで持つ）</summary>
            public readonly HashSet<string> VersionsNotPruned = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>書き込み権限が無くて失敗したコピー先の代表的なフォルダ（結果の案内に載せる）</summary>
            public readonly ConcurrentDictionary<string, byte> DstAccessDeniedFolders = new(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// コピー予定（コピー先の名前は、名前を変換した場合にコピー元と異なる）。
        /// ExistingSize はコピー先にある同じ名前のファイルの大きさ（無ければ 0）
        /// </summary>
        internal readonly record struct PlanItem(string SrcRelative, string DstRelative, long Size, long ExistingSize = 0);

        /// <summary>
        /// コピー前に必要な空き容量。コピー先と同じフォルダの一時ファイルにファイル全体を書いてから置き換える。
        /// 世代管理（前の版を残す）では置き換えた旧ファイルが版のフォルダに残るため、ファイル全体の大きさが必要。
        /// 上書きでは置き換えで旧ファイルの分が解放されるため、大きくなった分（差分量）と、
        /// 同時に処理中の一時ファイルが置き換え前の旧ファイルと同居する分（大きい順に dop 件）で足りる。
        /// 世代管理でも、前の版の上限（maxVersionBytes）より大きい旧ファイルは残さないので、上書きと同じに数える
        /// </summary>
        internal static long RequiredSpace(IEnumerable<PlanItem> items, bool keepVersions, int dop, long maxVersionBytes = 0)
        {
            long needed = 0;

            // 差分量（縮むファイルは 0）に、同時に処理中の一時ファイル分を足す。
            // 一時ファイルを書いているあいだは旧ファイルも残るので、差分量として数えていない分
            // （新しい大きさと既存の大きさの小さい方）を、同時に処理できる数（dop 件）だけ見込む
            int slots = Math.Clamp(dop, 1, 8);
            var inFlight = new long[slots];
            foreach (var item in items)
            {
                if (keepVersions && !VersionCapacity.IsTooLarge(item.ExistingSize, maxVersionBytes))
                {
                    needed += item.Size;
                    continue;
                }

                long existing = Math.Clamp(item.ExistingSize, 0, item.Size);
                needed += item.Size - existing;

                if (existing <= inFlight[slots - 1]) continue;
                int i = slots - 1;
                while (i > 0 && inFlight[i - 1] < existing) { inFlight[i] = inFlight[i - 1]; i--; }
                inFlight[i] = existing;
            }

            foreach (long size in inFlight) needed += size;
            return needed;
        }

        private enum ConnectionState { Fine, Recovered, Lost }

        private void RunTask(int taskIndex, BackupTask task, TaskResult tr, bool mirror, bool dryRun, int estimate,
                             int progressTaskIndex, int taskCount,
                             IProgress<BackupProgress>? progress, CancellationToken ct,
                             HashSet<string>? loggedVersionConflicts = null,
                             IReadOnlyDictionary<string, SharedVersionPolicy>? initialVersionPolicies = null)
        {
            if (string.IsNullOrWhiteSpace(task.Source) || string.IsNullOrWhiteSpace(task.Destination))
            {
                tr.Status = "スキップ";
                tr.Message = L.T("コピー元またはコピー先が空です");
                Logger.Warn(L.T("スキップ（コピー元またはコピー先が空）"));
                return;
            }

            var configErrors = FindConfigErrors(new[] { task });
            if (configErrors.Count > 0)
            {
                tr.Status = "スキップ";
                tr.Message = configErrors[0];
                tr.Errors++;
                RecordError(configErrors[0], task.Source, BackupErrorScope.Task);
                Logger.Warn(L.F("スキップ（危険な設定）: {0}", configErrors[0]));
                return;
            }

            // ネットワークドライブは UNC パスに読み替える（管理者権限のタスクなどでドライブ文字が見えなくても動くように）
            // 行き先を決められない（覚えた割り当てが古いかもしれない）ときは、意図しない共有に書いたり、
            // そこのファイルをミラーで消したりしないよう、何もせずに延期する（#49）
            string taskLabel = $"{task.Source} → {task.Destination}";
            bool srcKnown = NetworkPaths.TryResolve(task.Source, out string src, out string srcUnknown);
            bool dstKnown = NetworkPaths.TryResolve(task.Destination, out string dst, out string dstUnknown);
            if (!srcKnown || !dstKnown)
            {
                Postpone(srcKnown ? task.Destination : task.Source, isSource: !srcKnown, srcKnown ? dstUnknown : srcUnknown);
                return;
            }

            src = Path.GetFullPath(src);
            dst = Path.GetFullPath(dst);
            _globSrcRoot = src;
            _globDstRoot = dst;
            _connectionLost = false;
            _reconnects = 0;

            if (!src.Equals(Path.GetFullPath(task.Source), StringComparison.OrdinalIgnoreCase) ||
                !dst.Equals(Path.GetFullPath(task.Destination), StringComparison.OrdinalIgnoreCase))
                Logger.Info(L.F("ネットワークドライブを UNC パスで扱います: {0} -> {1}", src, dst));

            void ReportStatus(string text) =>
                progress?.Report(new BackupProgress(BackupPhase.Scanning, taskLabel, 0, estimate, 0, 0, 0, 0, text,
                    Volatile.Read(ref _errorCount), progressTaskIndex, taskCount));

            void Postpone(string path, bool isSource, string reason)
            {
                tr.Status = "延期";
                tr.Message = L.F(isSource ? "コピー元に接続できません: {0}" : "コピー先に接続できません: {0}", reason);
                tr.Errors++;
                RecordError($"{taskLabel}: {tr.Message}", path, BackupErrorScope.Task);
                Logger.Warn(L.F(isSource ? "延期（コピー元に接続できません）: {0} - {1}" : "延期（コピー先に接続できません）: {0} - {1}", path, reason));
            }

            // つながらないドライブ・共有は、ファイルごとにエラーを出さず「延期」にする
            bool EnsureReachable(string path, bool isSource)
            {
                TimeSpan wait = NetworkPaths.IsUnc(path) ? NetworkWait : TimeSpan.Zero;
                if (NetworkPaths.WaitUntilReachable(path, wait, ct, out string reason, r =>
                    {
                        Logger.Warn(L.F(isSource ? "コピー元に接続できないため、最大 {0:0} 分待ちます: {1}" : "コピー先に接続できないため、最大 {0:0} 分待ちます: {1}", wait.TotalMinutes, r));
                        ReportStatus(L.F(isSource ? "コピー元への接続を待っています…（{0}）" : "コピー先への接続を待っています…（{0}）", r));
                    }))
                    return true;

                Postpone(path, isSource, reason);
                return false;
            }

            if (NetworkPaths.IsUnc(src) && !EnsureReachable(src, isSource: true))
                return;
            if (!EnsureReachable(dst, isSource: false))
                return;

            if (!Directory.Exists(src))
            {
                tr.Status = "スキップ";
                tr.Message = L.T("コピー元が見つかりません");
                Logger.Warn(L.F("スキップ（コピー元が見つかりません）: {0}", src));
                return;
            }

            if (_ignorePathList.Any(p => IsSameOrInsideNormalized(NormalizePath(src), p)))
            {
                tr.Status = "スキップ";
                tr.Message = L.T("コピー元が除外設定に含まれています");
                Logger.Warn(L.F("スキップ（コピー元が除外設定に含まれています）: {0}", src));
                return;
            }

            // 並列数：0 は自動（ドライブの種類から決める）
            int dop;
            string dopNote;
            if (Options.MaxDegreeOfParallelism > 0)
            {
                dop = Math.Clamp(Options.MaxDegreeOfParallelism, 1, 8);
                dopNote = L.F("並列数 {0}", dop);
            }
            else
            {
                dop = DriveProbe.SuggestParallelism(src, dst, out string why);
                dopNote = L.F("並列数 自動→{0}（{1}）", dop, why);
            }

            Logger.Info(L.F("処理中: {0} -> {1}（{2}）", src, dst, dopNote) + (mirror ? L.T("（ミラーモード）") : "") + (dryRun ? L.T("（プレビュー）") : ""));

            var c = new Counters();
            var chunk = new List<PlanItem>();
            var scrub = new List<PlanItem>();   // 定期検証で読み直すファイル（変更が無くコピーしないもの）
            int scrubCycle = dryRun ? 0 : Math.Max(0, Options.ScrubCycle);
            DateTime scrubDay = ScrubDayOverride ?? DateTime.Today;
            _badNamePaths.Clear();
            var mirrorFiles = new List<string>();
            var mirrorDirs = new List<string>();
            bool stoppedForSpace = false;
            bool aborted = false;   // 途中で接続が切れた
            // ミラーの安全策で「コピー元が空か」を判定する件数（#22）。除外設定・常に除外されるもの
            // （System Volume Information・$RECYCLE.BIN など）に当たるファイルは数えない。
            // 読めなかったフォルダの中は数えない（そのフォルダに対応するコピー先はもともと削除しない）
            int sourceFiles = 0;

            var effective = TaskOptionsResolver.Resolve(Options, task);
            var activePolicy = new SharedVersionPolicy(
                Math.Max(1, effective.VersionRetentionDays),
                Math.Max(0, effective.MaxVersionBytes),
                false,
                false);
            if (effective.KeepVersions)
            {
                activePolicy = ResolveEffectiveSharedVersionPolicy(
                    taskIndex, dst, initialVersionPolicies, activePolicy, loggedVersionConflicts, refreshDriveMappings: taskIndex > 0);
            }
            long effectiveMaxVersionBytes = activePolicy.MaxVersionBytes;

            // 世代管理：上書き・削除する前のファイルを移す先（この実行の日時のフォルダ）
            string? versionDir = effective.KeepVersions && !dryRun
                ? Path.Combine(dst, VersionsFolderName, DateTime.Now.ToString(VersionStampFormat, CultureInfo.InvariantCulture))
                : null;
            if (versionDir != null) _runVersionDirs.Add(versionDir);
            long versionLimit = versionDir != null ? effectiveMaxVersionBytes : 0;

            // NAS などで使えない名前の変換は、ネットワーク上のコピー先だけに行う（ローカルの NTFS では不要）
            bool convertNames = ConvertNamesOverride ?? (Options.FixUnsupportedNames && NetworkPaths.IsUnc(dst));

            void Report(BackupPhase phase, string current, bool force = false)
            {
                if (progress == null) return;
                long now = Environment.TickCount64;
                if (!force && now - Interlocked.Read(ref _lastProgressTicks) < ProgressInterval.TotalMilliseconds) return;
                Interlocked.Exchange(ref _lastProgressTicks, now);
                progress.Report(new BackupProgress(phase, taskLabel, c.Scanned, estimate,
                    Volatile.Read(ref c.Copied), Interlocked.Read(ref c.Bytes), Interlocked.Read(ref c.PlannedBytes), c.Deleted, current,
                    Volatile.Read(ref _errorCount), progressTaskIndex, taskCount));
            }

            // タスク開始をすぐ画面へ伝える（最初のフォルダ読み取りに時間がかかっても「準備中...」で止まらないように）
            Report(BackupPhase.Scanning, src, force: true);

            // コピー予定をまとめてコピーする。容量不足なら false
            bool Flush()
            {
                if (chunk.Count == 0) return true;

                // 上書きでは置き換えで旧ファイルの分が解放されるため、差分量と同時処理中の一時ファイル分で足りる。
                // 世代管理では旧ファイルが版のフォルダに残るため、ファイル全体の大きさが必要
                long needed = RequiredSpace(chunk, versionDir != null, dop, versionLimit);
                long free = 0;
                bool enough = dryRun || EnoughSpace(dst, needed, out free);
                if (!enough && versionLimit > 0)
                {
                    // 上限に収めるためにどのみち消す古い世代を、コピーの前に消して空きを作る
                    long incoming = chunk.Where(item => !VersionCapacity.IsTooLarge(item.ExistingSize, versionLimit)).Sum(item => item.ExistingSize);
                    MakeRoomFromVersions(dst, versionLimit, incoming, needed, c, ct);
                    enough = EnoughSpace(dst, needed, out free);
                }
                if (!enough)
                {
                    string root = Path.GetPathRoot(dst) ?? dst;
                    Logger.Warn(L.F("ディスク容量不足: {0} 空き{1}, 必要{2}", root, FormatBytes(free), FormatBytes(needed)));
                    Logger.Warn(L.F("スキップ（ディスク容量不足）: {0} -> {1}", src, dst));
                    RecordError(L.F("ディスク容量不足のため中断: {0}（空き {1} / 必要 {2}）", dst, FormatBytes(free), FormatBytes(needed)), dst, BackupErrorScope.Task);
                    c.Errors++;
                    tr.Status = "容量不足";
                    tr.Message = L.F("空き {0} / 必要 {1}", FormatBytes(free), FormatBytes(needed));
                    return false;
                }

                if (dryRun)
                {
                    c.Copied += chunk.Count;
                    c.Bytes += chunk.Sum(item => item.Size);
                    chunk.Clear();
                    return true;
                }

                CopyChunk(src, dst, versionDir, versionLimit, chunk, dop, c, ct, Report);
                chunk.Clear();
                return true;
            }

            // 定期検証：読み直して内容が違ったファイルをコピーし直す
            void FlushScrub()
            {
                if (scrub.Count == 0) return;
                var bad = ScrubChunk(src, dst, scrub, dop, c, ct, Report);
                scrub.Clear();
                if (bad.Count == 0) return;
                chunk.AddRange(bad);
                foreach (var item in bad) Interlocked.Add(ref c.PlannedBytes, item.Size);
            }

            // ---- 走査（コピー元とコピー先をフォルダ単位で1回ずつ読む）----
            string rootReal = ResolveRealPath(src);
            var stack = new Stack<(string Src, string Dst, string RealDir, IReadOnlyList<string> Ancestors)>();
            stack.Push(("", "", rootReal, new[] { rootReal }));

            try
            {
                while (stack.Count > 0 && !stoppedForSpace && !aborted)
                {
                    ct.ThrowIfCancellationRequested();
                    _running.Wait(ct);

                    var entry = stack.Pop();
                    string rel = entry.Src;
                    string dstRel = entry.Dst;
                    bool isRoot = rel.Length == 0;
                    string srcDir = isRoot ? src : Path.Combine(src, rel);
                    string dstDir = isRoot ? dst : Path.Combine(dst, dstRel);

                    FileInfo[] files;
                    DirectoryInfo[] dirs;
                    try
                    {
                        var di = new DirectoryInfo(srcDir);
                        files = di.GetFiles("*", ListOptions);
                        dirs = di.GetDirectories("*", ListOptions);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        if (isRoot)
                            throw new IOException(L.F("コピー元を読み取れません: {0}", ex.Message), ex);

                        // 接続が切れていたら再接続を待って読み直す
                        var state = CheckConnection(src, dst, ct, ReportStatus);
                        if (state == ConnectionState.Recovered) { stack.Push(entry); continue; }
                        if (state == ConnectionState.Lost) { aborted = true; break; }

                        c.UnreadableDirs++;
                        Logger.Warn(L.F("フォルダを読み取れません（スキップ）: {0} - {1}", srcDir, ex.Message));
                        continue;   // 読めなかったフォルダは、ミラーでも削除対象にしない
                    }

                    // コピー先の同じフォルダを一度だけ読む（ファイルごとに問い合わせない）
                    Dictionary<string, FileInfo>? dstFiles = null;
                    DirectoryInfo[]? dstDirs = null;
                    bool mirrorHere = mirror;
                    var dstDirInfo = new DirectoryInfo(dstDir);
                    if (dstDirInfo.Exists)
                    {
                        try
                        {
                            dstFiles = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
                            foreach (var f in dstDirInfo.GetFiles("*", ListOptions))
                                dstFiles.TryAdd(f.Name, f);
                            if (mirror)
                                dstDirs = dstDirInfo.GetDirectories("*", ListOptions);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            var state = CheckConnection(src, dst, ct, ReportStatus);
                            if (state == ConnectionState.Recovered) { stack.Push(entry); continue; }
                            if (state == ConnectionState.Lost) { aborted = true; break; }

                            Logger.Warn(L.F("コピー先フォルダを読み取れません: {0} - {1}", dstDir, ex.Message));
                            dstFiles = null;
                            mirrorHere = false;
                        }
                    }

                    // ミラーで「コピー元にある」とみなす名前（変換後の名前も含む）
                    HashSet<string>? srcFileNames = mirrorHere && dstFiles != null
                        ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        : null;

                    // 名前変換時の衝突（例: "foo." と "foo_" が同じ名前になる等）を防ぐための対応表
                    Dictionary<string, string>? fileNameMap = convertNames
                        ? BuildSafeNameMap(files.Select(f => f.Name))
                        : null;
                    Dictionary<string, string>? dirNameMap = convertNames
                        ? BuildSafeNameMap(dirs.Select(d => d.Name))
                        : null;

                    // コピー元でファイル ↔ フォルダが入れ替わり、コピー先の古い方を退避した名前（ミラーの削除対象にしない）
                    var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    HashSet<string>? dstDirNames = dstDirs?.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

                    foreach (var file in files)
                    {
                        c.Scanned++;

                        string safeFileName = fileNameMap != null && fileNameMap.TryGetValue(file.Name, out var mappedFile)
                            ? mappedFile
                            : file.Name;

                        if (srcFileNames != null)
                        {
                            srcFileNames.Add(file.Name);
                            if (convertNames) srcFileNames.Add(safeFileName);
                        }

                        if (IsFileExcluded(file, c))
                        {
                            c.Skipped++;
                            continue;
                        }
                        sourceFiles++;

                        // オンラインのみのファイルは、読むとダウンロードが始まるので既定ではスキップする
                        if (!Options.DownloadOnlineOnlyFiles && IsOnlineOnly(file.Attributes))
                        {
                            c.OnlineOnly++;
                            c.Skipped++;
                            continue;
                        }

                        // リンクを辿る設定では、ファイルのシンボリックリンクはリンク先の大きさ・日時で比べる
                        // （リンク自体の大きさは 0 なので、そのままでは毎回コピーし直してしまう）
                        FileInfo info = file;
                        if (Options.FollowReparsePoints && IsLink(file))
                        {
                            FileInfo? target = null;
                            try { target = file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo; }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                            if (target == null || !target.Exists)
                            {
                                c.Errors++;
                                RecordError(L.F("リンク先のファイルが見つかりません: {0}", file.FullName),
                                    ResultDetailHelper.ExtractParentFolder(file.FullName), BackupErrorScope.SourceFile);
                                continue;
                            }
                            info = target;
                        }

                        // コピー先の名前：既にその名前であればそのまま、無ければ（変換する場合）使える名前に変える
                        string dstName = file.Name;
                        FileInfo? existing = null;
                        dstFiles?.TryGetValue(file.Name, out existing);
                        if (existing == null && convertNames && !safeFileName.Equals(file.Name, StringComparison.Ordinal))
                        {
                            dstName = safeFileName;
                            dstFiles?.TryGetValue(safeFileName, out existing);
                        }

                        bool needsCopy;
                        try
                        {
                            needsCopy = NeedsCopy(info, existing, effective.CompareByHash);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            c.Errors++;
                            RecordError($"{file.FullName} -> {ex.Message}",
                                ResultDetailHelper.ExtractParentFolder(file.FullName), BackupErrorScope.SourceFile);
                            continue;
                        }

                        if (needsCopy)
                        {
                            // コピー先の同じ名前がフォルダ（コピー元ではファイルに変わった）なら、コピーの前に退避する
                            if (existing == null && dstFiles != null &&
                                (dstDirNames?.Contains(dstName) ?? Directory.Exists(Path.Combine(dstDir, dstName))))
                            {
                                if (!ReplaceTypeChanged(new DirectoryInfo(Path.Combine(dstDir, dstName)), Path.Combine(srcDir, file.Name),
                                                        isRoot ? dstName : Path.Combine(dstRel, dstName), versionDir, effective.KeepVersions, dryRun, mirror, c, ct))
                                    continue;
                                replaced.Add(dstName);
                            }

                            if (dstName != file.Name)
                            {
                                c.Renamed++;
                                if (c.Renamed <= MaxLoggedErrorsPerTask)
                                    Logger.Info(L.F("名前を変換して保存: {0} → {1}", file.FullName, dstName));
                            }
                            chunk.Add(new PlanItem(
                                isRoot ? file.Name : Path.Combine(rel, file.Name),
                                isRoot ? dstName : Path.Combine(dstRel, dstName),
                                info.Length,
                                existing?.Length ?? 0));
                            Interlocked.Add(ref c.PlannedBytes, info.Length);
                            if (chunk.Count >= ChunkSize && !Flush())
                            {
                                stoppedForSpace = true;
                                break;
                            }
                        }
                        else
                        {
                            c.Skipped++;
                            string relPath = isRoot ? file.Name : Path.Combine(rel, file.Name);
                            if (existing != null && scrubCycle > 0 && !IsOnlineOnly(existing.Attributes) &&
                                IsScrubTarget(relPath, scrubCycle, scrubDay))
                            {
                                scrub.Add(new PlanItem(relPath, isRoot ? dstName : Path.Combine(dstRel, dstName), info.Length, existing.Length));
                                if (scrub.Count >= 10_000) FlushScrub();
                            }
                        }

                        Report(BackupPhase.Scanning, file.FullName);
                    }

                    if (stoppedForSpace)
                        break;

                    if (_connectionLost)
                    {
                        aborted = true;
                        break;
                    }

                    foreach (var dir in dirs)
                    {
                        if (IsDirExcluded(dir, c))
                            continue;

                        // リンクを辿る設定でも、先祖フォルダに戻る循環リンクは無限コピーになるためスキップする
                        string childReal;
                        IReadOnlyList<string> childAncestors;
                        if (IsLink(dir))
                        {
                            string targetReal = ResolveRealPath(dir.FullName);
                            if (IsSameOrInsideNormalized(entry.RealDir, targetReal) ||
                                entry.Ancestors.Any(a => IsSameOrInsideNormalized(a, targetReal)))
                            {
                                c.LinksSkipped++;
                                Logger.Warn(L.F("循環するジャンクション/シンボリックリンクをスキップ: {0} -> {1}", dir.FullName, targetReal));
                                continue;
                            }
                            childReal = targetReal;
                            childAncestors = new List<string>(entry.Ancestors) { entry.RealDir, targetReal };
                        }
                        else
                        {
                            childReal = Path.Combine(entry.RealDir, dir.Name);
                            childAncestors = entry.Ancestors;
                        }

                        // フォルダ名も、コピー先に元の名前のフォルダが無ければ使える名前に変える
                        string dstName = dir.Name;
                        if (dirNameMap != null && dirNameMap.TryGetValue(dir.Name, out var safeDir) &&
                            !safeDir.Equals(dir.Name, StringComparison.Ordinal) && !Directory.Exists(Path.Combine(dstDir, dir.Name)))
                        {
                            dstName = safeDir;
                            if (!Directory.Exists(Path.Combine(dstDir, safeDir)))
                                c.Renamed++;
                        }

                        // コピー先の同じ名前がファイル（コピー元ではフォルダに変わった）なら、中身をコピーする前に退避する
                        if (dstFiles != null && dstFiles.TryGetValue(dstName, out var fileInTheWay))
                        {
                            if (!ReplaceTypeChanged(fileInTheWay, Path.Combine(srcDir, dir.Name),
                                                    isRoot ? dstName : Path.Combine(dstRel, dstName), versionDir, effective.KeepVersions, dryRun, mirror, c, ct))
                                continue;
                            replaced.Add(dstName);
                        }

                        stack.Push((isRoot ? dir.Name : Path.Combine(rel, dir.Name),
                                    isRoot ? dstName : Path.Combine(dstRel, dstName),
                                    childReal, childAncestors));
                    }

                    // ミラー：コピー先にだけあるファイル・フォルダを集める（削除は全コピー完了後）。
                    // ファイル ↔ フォルダの入れ替わりで既に退避した名前は対象にしない
                    if (srcFileNames != null && dstFiles != null)
                    {
                        foreach (var kv in dstFiles)
                        {
                            if (!srcFileNames.Contains(kv.Key) && !replaced.Contains(kv.Key) &&
                                !IsProtectedFromMirror(kv.Value, Path.Combine(srcDir, kv.Key), isDirectory: false))
                                mirrorFiles.Add(kv.Value.FullName);
                        }

                        if (dstDirs != null)
                        {
                            var srcDirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var d in dirs)
                            {
                                srcDirNames.Add(d.Name);
                                if (dirNameMap != null && dirNameMap.TryGetValue(d.Name, out var mappedDir))
                                    srcDirNames.Add(mappedDir);
                            }
                            foreach (var dd in dstDirs)
                            {
                                if (!srcDirNames.Contains(dd.Name) && !replaced.Contains(dd.Name) &&
                                    !IsProtectedFromMirror(dd, Path.Combine(srcDir, dd.Name), isDirectory: true))
                                    CollectMirrorSubtree(dd, Path.Combine(srcDir, dd.Name), mirrorFiles, mirrorDirs, ct);
                            }
                        }
                    }
                }

                // ---- 残りをコピー ----
                if (!stoppedForSpace && !aborted)
                    FlushScrub();
                if (!stoppedForSpace && !aborted && !Flush())
                    stoppedForSpace = true;
                if (_connectionLost)
                    aborted = true;

                if (aborted)
                {
                    tr.Status = "延期";
                    tr.Message = L.T("途中で接続が切れたため中断しました（次回の実行で続きからコピーします）");
                    c.Errors++;
                    RecordError($"{taskLabel}: {tr.Message}", src, BackupErrorScope.Task);
                    Logger.Warn(L.F("中断（接続が切れました）: {0} -> {1}", src, dst));
                }

                // ---- ミラー削除（コピーが最後まで成功した場合のみ）----
                if (mirror && !stoppedForSpace && !aborted)
                {
                    // コピー対象のファイルが1件も無ければ削除しない（空フォルダだけのコピー元も含む）。
                    // 意図的に空のフォルダをミラーしたい場合も、削除が行われないだけで安全側に倒す
                    if (sourceFiles == 0 && (mirrorFiles.Count > 0 || mirrorDirs.Count > 0))
                    {
                        Logger.Warn(L.F("コピー元にコピー対象のファイルが無いため、ミラーによる削除を行いません（ドライブの接続間違いの可能性）: {0}", src));
                        RecordError(L.F("コピー元にコピー対象のファイルが無いためミラー削除を中止: {0}", src), src, BackupErrorScope.Task);
                        c.Errors++;
                    }
                    else
                    {
                        DeleteMirrorExtras(dst, versionDir, mirrorFiles, mirrorDirs, dryRun, c, ct, Report);
                    }
                }

                // ---- 古い版の整理 ----
                if (effective.KeepVersions && !dryRun)
                {
                    long copyVersionLimit = versionLimit;
                    long pruneVersionLimit = versionLimit;
                    string? overLimit = null;
                    if (!aborted)
                    {
                        var prunePolicy = ResolveEffectiveSharedVersionPolicy(
                            taskIndex, dst, initialVersionPolicies, activePolicy, loggedVersionConflicts, refreshDriveMappings: true);
                        pruneVersionLimit = prunePolicy.MaxVersionBytes;
                        PruneVersions(dst, prunePolicy.RetentionDays);
                        if (pruneVersionLimit > 0) overLimit = EnforceVersionLimit(dst, pruneVersionLimit, c, ct);
                    }
                    // 接続が切れて中断した回でも、それまでに消した・消せなかった世代は結果に出す（空きの見込みは調べない）
                    AddVersionNotes(dst, pruneVersionLimit, copyVersionLimit, overLimit, checkSpace: !stoppedForSpace && !aborted, c, tr, ct);
                }

                if (string.IsNullOrEmpty(tr.Status))
                    tr.Status = c.Errors > 0 ? "完了（エラーあり）" : "完了";
                var notes = new List<string>();
                if (!string.IsNullOrEmpty(tr.Message)) notes.Add(tr.Message);
                if (c.UnsupportedNames > 0)
                {
                    tr.HasAttentionNotice = true;
                    string? report = WriteBadNameReport(src, dst);
                    notes.Add(L.F("コピー先で使えない名前のファイル {0:N0} 件（NAS などは名前やパスの長さ、使える文字に制限があります）", c.UnsupportedNames) +
                              (report != null ? L.F("。一覧: {0}", report) : ""));
                }
                if (c.FromShadow > 0)
                    notes.Add(L.F("使用中のファイル {0:N0} 件をスナップショットから取得", c.FromShadow));
                if (c.Locked > 0)
                {
                    tr.HasAttentionNotice = true;
                    notes.Add(L.F("使用中でコピーできなかったファイル {0:N0} 件", c.Locked) +
                              LockedFilesHint(Options.UseShadowCopy));
                }
                if (c.DstAccessDenied > 0)
                {
                    var sampleFolders = c.DstAccessDeniedFolders.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Take(3).ToList();
                    string sampleNote = sampleFolders.Count > 0 ? L.F("。例: {0}", string.Join(", ", sampleFolders)) : "";
                    notes.Add(L.F(NetworkPaths.IsUnc(dst)
                            ? "コピー先へのアクセスが拒否されたファイル {0:N0} 件（NAS などのフォルダの所有者や書き込み権限を確認してください{1}）"
                            : "コピー先へのアクセスが拒否されたファイル {0:N0} 件（コピー先フォルダの書き込み権限や読み取り専用の設定を確認してください{1}）",
                        c.DstAccessDenied, sampleNote));
                }
                if (c.ScrubChecked > 0)
                {
                    if (c.ScrubMismatch > 0) tr.HasAttentionNotice = true;
                    notes.Add(c.ScrubMismatch > 0
                        ? L.F("定期検証 {0:N0} 件のうち、内容が違った {1:N0} 件をコピーし直しました", c.ScrubChecked, c.ScrubMismatch)
                        : L.F("定期検証 {0:N0} 件：すべて一致", c.ScrubChecked));
                }
                if (c.Renamed > 0)
                    notes.Add(L.F("名前を変換して保存 {0:N0} 件（NAS で使えない名前のため。変換内容はログに記録）", c.Renamed));
                if (c.OnlineOnly > 0)
                {
                    tr.HasAttentionNotice = true;
                    notes.Add(L.F("オンラインのみのファイル {0:N0} 件をスキップ（クラウドから未ダウンロード）", c.OnlineOnly));
                }
                if (c.Versioned > 0)
                    notes.Add(L.F("前の版を {0:N0} 件保存（{1}）", c.Versioned, VersionsFolderName));
                if (c.UnreadableDirs > 0)
                {
                    tr.HasAttentionNotice = true;
                    notes.Add(L.F("読み取れないフォルダ {0:N0} 件をスキップ", c.UnreadableDirs));
                }
                if (c.Errors > MaxLoggedErrorsPerTask)
                {
                    tr.HasAttentionNotice = true;
                    notes.Add(L.F("エラーが多いため、ログには先頭 {0} 件だけ詳細を記録", MaxLoggedErrorsPerTask));
                }
                tr.Message = string.Join(" / ", notes);

                Report(BackupPhase.Copying, "", force: true);
                Logger.Info(L.F("完了: コピー{0}件, スキップ{1}件", c.Copied, c.Skipped) +
                            (mirror ? L.F(", 削除{0}件", c.Deleted) : "") +
                            (c.LinksSkipped > 0 ? L.F(", リンク除外{0}件", c.LinksSkipped) : "") +
                            (c.UnreadableDirs > 0 ? L.F(", 読取不可フォルダ{0}件", c.UnreadableDirs) : "") +
                            (c.Versioned > 0 ? L.F(", 前の版を保存{0}件", c.Versioned) : "") +
                            (c.OnlineOnly > 0 ? L.F(", オンラインのみ{0}件", c.OnlineOnly) : "") +
                            (c.Renamed > 0 ? L.F(", 名前変換{0}件", c.Renamed) : "") +
                            (c.FromShadow > 0 ? L.F(", スナップショットから{0}件", c.FromShadow) : "") +
                            (c.DstAccessDenied > 0 ? L.F(", 書込権限エラー{0}件", c.DstAccessDenied) : "") +
                            (c.ScrubChecked > 0 ? L.F(", 定期検証{0}件（不一致{1}件）", c.ScrubChecked, c.ScrubMismatch) : "") +
                            (dryRun ? L.T("（プレビュー）") : ""));
            }
            finally
            {
                CleanupLeftoverTemps();

                // 途中中止・例外終了時にも、それまでに処理した件数と容量を記録する
                tr.FilesScanned = c.Scanned;
                tr.FilesCopied = Volatile.Read(ref c.Copied);
                tr.FilesSkipped = c.Skipped;
                tr.FilesDeleted = c.Deleted;
                tr.BytesCopied = Interlocked.Read(ref c.Bytes);
                tr.Errors += Volatile.Read(ref c.Errors);
            }
        }

        /// <summary>
        /// コピー先のファイルシステムが受け付けない名前か（NAS の名前の長さ・文字の制限、長すぎるパスなど）。
        /// 何度やり直しても成功しないため、他のエラーと分けて集計する。
        /// </summary>
        public static bool IsUnsupportedNameError(Exception ex)
        {
            if (ex is PathTooLongException) return true;
            if (ex is not IOException) return false;
            int code = ex.HResult & 0xFFFF;
            return code == 123 /* ERROR_INVALID_NAME */ || code == 206 /* ERROR_FILENAME_EXCED_RANGE */;
        }

        /// <summary>
        /// コピー先への書き込み・フォルダ作成でアクセスが拒否されたエラーか。
        /// NAS（Linux/Samba）の所有者不一致や、コピー先フォルダの権限不足を結果で案内するために判定する。
        /// </summary>
        public static bool IsDestinationAccessDenied(Exception ex, string dstRoot)
        {
            if (ex is not UnauthorizedAccessException) return false;
            string msg = ex.Message ?? "";
            if (msg.Contains(TempFilePrefix, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.IsNullOrWhiteSpace(dstRoot)) return false;

            string root = Path.TrimEndingDirectorySeparator(dstRoot);
            if (root.Length == 0) return false;

            int idx = msg.IndexOf(root, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            if (root[^1] is '\\' or '/') return true;
            int after = idx + root.Length;
            // "E:\Backup" が "E:\Backup2" に誤一致しないよう、直後がパス区切りまたは引用符・終端であることを確認する
            return after >= msg.Length || msg[after] is '\\' or '/' or '\'' or '"' or ' ' or ':' or '）';
        }

        private static string DestinationAccessFolderSample(string dstRoot, string dstRelative)
        {
            string trimmed = dstRelative.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int sep = trimmed.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            return sep > 0 ? Path.Combine(dstRoot, trimmed[..sep]) : dstRoot;
        }

        private void CopyChunk(string srcRoot, string dstRoot, string? versionDir, long maxVersionBytes, List<PlanItem> items, int dop, Counters c,
                               CancellationToken ct, Action<BackupPhase, string, bool> report)
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(dop, 1, 8),
                CancellationToken = ct,
            };

            void Status(string text) => report(BackupPhase.Copying, text, true);
            if (items.Count > 0)
                report(BackupPhase.Copying, Path.Combine(srcRoot, items[0].SrcRelative), true);

            try
            {
                Parallel.ForEach(items, options, (item, loop) =>
                {
                    _running.Wait(ct);   // 一時停止中はここで待つ
                    if (_connectionLost) { loop.Stop(); return; }

                    string s = Path.Combine(srcRoot, item.SrcRelative);
                    string d = Path.Combine(dstRoot, item.DstRelative);
                    string? v = versionDir == null ? null : Path.Combine(versionDir, item.DstRelative);

                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            var outcome = CopyOne(s, d, v, maxVersionBytes);
                            if (outcome.Versioned)
                            {
                                Interlocked.Increment(ref c.Versioned);
                                Interlocked.Add(ref c.OverwriteVersionBytes, outcome.OldSize);
                            }
                            if (outcome.TooLargeToKeep)
                            {
                                int skipped = Interlocked.Increment(ref c.VersionTooLarge);
                                if (skipped <= MaxLoggedErrorsPerTask)
                                    Logger.Warn(L.F("前の版の上限（{0}）より大きいため、前の版を残さずに上書きしました: {1}（{2}）",
                                        FormatBytes(maxVersionBytes), d, FormatBytes(outcome.OldSize)));
                            }
                            if (outcome.FromShadow)
                                Interlocked.Increment(ref c.FromShadow);
                            Interlocked.Increment(ref c.Copied);
                            Interlocked.Add(ref c.Bytes, item.Size);
                            break;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            bool badName = IsUnsupportedNameError(ex);

                            // ネットワークが切れた場合は、再接続を待ってやり直す（切れたままなら設定ごと延期）
                            if (!badName && ex is (IOException or UnauthorizedAccessException) && attempt < 3)
                            {
                                var state = CheckConnection(srcRoot, dstRoot, ct, Status);
                                if (state == ConnectionState.Recovered) continue;
                                if (state == ConnectionState.Lost) { loop.Stop(); return; }
                            }

                            int n = Interlocked.Increment(ref c.Errors);
                            if (badName)
                            {
                                Interlocked.Increment(ref c.UnsupportedNames);
                                if (_badNamePaths.Count < MaxReportedBadNames) _badNamePaths.Enqueue(d);
                            }
                            else if (IsSharingViolation(ex))
                            {
                                Interlocked.Increment(ref c.Locked);
                            }
                            else if (IsDestinationAccessDenied(ex, dstRoot))
                            {
                                Interlocked.Increment(ref c.DstAccessDenied);
                                if (c.DstAccessDeniedFolders.Count < 8)
                                    c.DstAccessDeniedFolders.TryAdd(DestinationAccessFolderSample(dstRoot, item.DstRelative), 0);
                            }
                            RecordError($"{s} -> {(badName ? L.T("コピー先で使えない名前: ") : "")}{ex.Message}",
                                ResultDetailHelper.ExtractParentFolder(s), BackupErrorScope.SourceFile);

                            // 同じ原因のエラーが大量に出てもログが肥大化しないよう、詳細は先頭だけ書く（件数は集計する）
                            if (n <= MaxLoggedErrorsPerTask)
                                Logger.Error(L.F("コピーエラー: {0}", s), ex);
                            else if (n == MaxLoggedErrorsPerTask + 1)
                                Logger.Warn(L.T("エラーが多いため、以降のエラーはログへの記録を省略します（件数は集計します）"));
                            break;
                        }
                    }

                    report(BackupPhase.Copying, s, false);
                });
            }
            catch (AggregateException ae) when (ae.Flatten().InnerExceptions.All(e => e is OperationCanceledException))
            {
                throw new OperationCanceledException(ct);
            }
        }

        /// <summary>定期検証：コピー元とコピー先を読み直して比べ、内容が違うものを返す（コピーし直す）</summary>
        private List<PlanItem> ScrubChunk(string srcRoot, string dstRoot, List<PlanItem> items, int dop, Counters c,
                                          CancellationToken ct, Action<BackupPhase, string, bool> report)
        {
            var bad = new ConcurrentBag<PlanItem>();
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(dop, 1, 8), CancellationToken = ct };
            try
            {
                Parallel.ForEach(items, options, item =>
                {
                    _running.Wait(ct);
                    string s = Path.Combine(srcRoot, item.SrcRelative);
                    string d = Path.Combine(dstRoot, item.DstRelative);
                    try
                    {
                        bool same = HashEquals(s, d);
                        Interlocked.Increment(ref c.ScrubChecked);
                        if (!same)
                        {
                            Interlocked.Increment(ref c.ScrubMismatch);
                            Logger.Warn(L.F("定期検証: コピー先の内容がコピー元と違うため、コピーし直します: {0}", d));
                            bad.Add(item);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 使用中などで読めないファイルは、今回は確かめない
                    }
                    report(BackupPhase.Copying, L.F("検証中: {0}", s), false);
                });
            }
            catch (AggregateException ae) when (ae.Flatten().InnerExceptions.All(e => e is OperationCanceledException))
            {
                throw new OperationCanceledException(ct);
            }
            return bad.ToList();
        }

        /// <summary>使用中でコピーできなかったファイルの件数に添える案内（この版でできることだけを書く）</summary>
        internal static string LockedFilesHint(bool useShadowCopy) =>
            !AppEdition.CanUseShadowCopy ? L.T("（使用しているアプリを閉じてから、もう一度実行してください）") :
            useShadowCopy ? L.T("（管理者権限で動く自動実行では、スナップショットから取得します）") :
            L.T("（「使用中のファイルをスナップショットから読む」をオンにすると取得できます）");

        /// <summary>コピー先で使えない名前のファイルの一覧を、ログのフォルダに書き出す（書き出したパス）</summary>
        private string? WriteBadNameReport(string src, string dst)
        {
            if (_badNamePaths.IsEmpty) return null;
            try
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                string path = Path.Combine(AppPaths.LogDir, $"unsupported_names_{DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture)}.txt");
                using var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(true));
                writer.WriteLine(L.F("# コピー先で使えない名前・長すぎるパスのファイル: {0} -> {1}", src, dst));
                writer.WriteLine(L.T("# パスの文字数 / いちばん長い名前の UTF-8 バイト数 / コピー先のパス"));
                writer.WriteLine(L.T("# NAS では多くの場合、1つの名前は 255 バイトまでです。深いフォルダは名前を短くするか、浅い場所へ移してください"));
                foreach (var p in _badNamePaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    int maxSegment = p.Split('\\').Max(seg => System.Text.Encoding.UTF8.GetByteCount(seg));
                    writer.WriteLine($"{p.Length}\t{maxSegment}\t{p}");
                }
                return path;
            }
            catch (Exception ex)
            {
                Logger.Warn(L.F("使えない名前の一覧を書き出せませんでした: {0}", ex.Message));
                return null;
            }
        }

        /// <summary>OldSize は置き換える前のファイルの大きさ。TooLargeToKeep は、前の版の上限より大きいため残さなかった場合</summary>
        private readonly record struct CopyOutcome(bool Versioned, bool FromShadow, long OldSize, bool TooLargeToKeep);

        private static bool IsSharingViolation(Exception ex) =>
            ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33;

        /// <summary>
        /// コピー元を読んでコピーする。使用中で読めなければ、スナップショットから読む（読めた場合 fromShadow）。
        /// 実際に読んだパスを返す（コピー後の確認に使う）
        /// </summary>
        private string CopyFromSource(string src, string dst, out bool fromShadow)
        {
            fromShadow = false;
            try
            {
                CopyWithRetry(src, dst);
                return src;
            }
            catch (IOException ex) when (IsSharingViolation(ex) && _shadow != null)
            {
                string? snap = _shadow.Map(src);
                if (snap == null) throw;
                CopyWithRetry(snap, dst);
                fromShadow = true;
                return snap;
            }
        }

        /// <summary>
        /// 1ファイルをコピーする。コピー先と同じフォルダの一時ファイルに書き（確認もそこで行い）、
        /// 書き終えてから既存のファイルと置き換える。途中で失敗・中止・切断しても、既存のバックアップは壊れない。
        /// versionPath があれば、置き換える前のファイルをそこへ移して残す（残した場合 Versioned）。
        /// ただし前の版の上限より大きいファイルは残さずに上書きする（書き終えた一時ファイルとの置き換えなので、途中で失われることはない）。
        /// </summary>
        private CopyOutcome CopyOne(string src, string dst, string? versionPath, long maxVersionBytes)
        {
            string dir = Path.GetDirectoryName(dst)!;
            Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir, TempFilePrefix + Guid.NewGuid().ToString("N")[..12] + ".tmp");

            bool versioned = false, tooLarge = false;
            long oldSize = 0;
            bool fromShadow;
            try
            {
                string readFrom = CopyFromSource(src, temp, out fromShadow);

                if (Options.VerifyAfterCopy && !HashEquals(readFrom, temp))
                {
                    // 一時的な読み書きの不具合に備えて1回だけやり直す
                    DeleteTempFile(temp);
                    CopyWithRetry(readFrom, temp);
                    if (!HashEquals(readFrom, temp))
                        throw new IOException(L.T("コピー後の確認で、コピー元とコピー先の内容が一致しません（コピー中に変更された可能性があります）"));
                }

                // ここまで既存のファイルには触らない。読み取り専用・隠し・システム属性があると置き換えられないため外す
                FileAttributes? oldAttrs = null;
                if (File.Exists(dst))
                {
                    var attrs = File.GetAttributes(dst);
                    if ((attrs & BlockingAttributes) != 0)
                    {
                        File.SetAttributes(dst, attrs & ~BlockingAttributes);
                        oldAttrs = attrs;
                    }

                    if (versionPath != null)
                    {
                        oldSize = new FileInfo(dst).Length;
                        tooLarge = VersionCapacity.IsTooLarge(oldSize, maxVersionBytes);
                        if (!tooLarge)
                            versioned = MoveToVersions(dst, versionPath);
                    }
                }

                try
                {
                    File.Move(temp, dst, overwrite: true);
                }
                catch
                {
                    if (versioned && !File.Exists(dst))
                    {
                        // 置き換えに失敗した場合、退避した元のファイルを戻してコピー先の欠損を防ぐ
                        try
                        {
                            File.Move(versionPath!, dst);
                            versioned = false;
                        }
                        catch (Exception restoreEx)
                        {
                            Logger.Warn(L.F("失敗後の元ファイル復元に失敗しました（前の版は {0} に残っています）: {1}", versionPath!, restoreEx.Message));
                        }
                    }
                    if (!versioned && oldAttrs != null)
                    {
                        try { File.SetAttributes(dst, oldAttrs.Value); } catch { }
                    }
                    throw;
                }
            }
            catch
            {
                DeleteTempFile(temp);
                throw;
            }

            return new CopyOutcome(versioned, fromShadow, oldSize, tooLarge);
        }

        /// <summary>コピー中の一時ファイルの名前の先頭（コピー元には無い名前なので、残ってもミラーで消える）</summary>
        internal const string TempFilePrefix = "~FilesBackup-";

        // 置き換え・上書きを妨げる属性
        private const FileAttributes BlockingAttributes = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;

        /// <summary>一時ファイルを消す。切断中などで消せなければ、設定の最後にもう一度消す</summary>
        private void DeleteTempFile(string temp)
        {
            try
            {
                if (!File.Exists(temp)) return;
                File.SetAttributes(temp, FileAttributes.Normal);
                File.Delete(temp);
            }
            catch
            {
                _leftoverTemps.Enqueue(temp);
            }
        }

        private void CleanupLeftoverTemps()
        {
            while (_leftoverTemps.TryDequeue(out var temp))
            {
                try
                {
                    if (!File.Exists(temp)) continue;
                    File.SetAttributes(temp, FileAttributes.Normal);
                    File.Delete(temp);
                }
                catch (Exception ex)
                {
                    Logger.Warn(L.F("コピー中の一時ファイルを削除できませんでした: {0} - {1}", temp, ex.Message));
                }
            }
        }

        private void CopyWithRetry(string src, string dst)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (_limiter != null)
                        _limiter.Copy(src, dst, _runToken, _running);
                    else
                        File.Copy(src, dst, true);
                    return;
                }
                catch (IOException ex) when (attempt < MaxCopyAttempts && RetryableWin32Errors.Contains(ex.HResult & 0xFFFF))
                {
                    Thread.Sleep(TimeSpan.FromSeconds(attempt));   // 1秒、2秒と間隔を空けて再試行
                }
            }
        }

        /// <summary>
        /// コピー元で同じ名前がファイルからフォルダに（またはその逆に）変わったとき、コピー先の古い方（dstItem）を前の版へ移す。
        /// 移せたら true。前の版は保持期間を過ぎると消えるので、次の場合は自動では動かさずエラーにする：
        ///  - 前の版を残す設定がオフ（移す先が無い）
        ///  - コピー先の古い方が、ミラーでも消さないもの（リンク・除外設定に当たるもの・前の版のフォルダなど）
        ///  - コピー先の古い方がフォルダで、ミラーモードではない（コピー元で消したファイルも残し続ける設定のため）、
        ///    またはフォルダの中にミラーでも消さないものがある
        /// </summary>
        private bool ReplaceTypeChanged(FileSystemInfo dstItem, string srcEquivalent, string dstRelative, string? versionDir,
                                        bool keepVersions, bool dryRun, bool mirror, Counters c, CancellationToken ct)
        {
            string dstPath = dstItem.FullName;
            bool isDirectory = dstItem is DirectoryInfo;

            if (dryRun ? !keepVersions : versionDir == null)
            {
                Interlocked.Increment(ref c.Errors);
                RecordError(L.F(isDirectory
                    ? "コピー先に同じ名前のフォルダがあるため、ファイルをコピーできません（前の版を残す設定がオフのため、自動では動かしません）: {0}"
                    : "コピー先に同じ名前のファイルがあるため、フォルダをコピーできません（前の版を残す設定がオフのため、自動では動かしません）: {0}", dstPath),
                    ResultDetailHelper.ExtractParentFolder(dstPath), BackupErrorScope.DestinationItem);
                return false;
            }

            if (IsProtectedFromMirror(dstItem, srcEquivalent, isDirectory) ||
                (dstItem is DirectoryInfo folder && SubtreeHasProtected(folder, srcEquivalent, ct)))
            {
                Interlocked.Increment(ref c.Errors);
                RecordError(L.F(isDirectory
                    ? "コピー先に同じ名前のフォルダ（リンクまたは除外の対象）があるため、ファイルをコピーできません: {0}"
                    : "コピー先に同じ名前のファイル（リンクまたは除外の対象）があるため、フォルダをコピーできません: {0}", dstPath),
                    ResultDetailHelper.ExtractParentFolder(dstPath), BackupErrorScope.DestinationItem);
                return false;
            }

            if (isDirectory && !mirror)
            {
                Interlocked.Increment(ref c.Errors);
                RecordError(L.F("コピー先に同じ名前のフォルダがあるため、ファイルをコピーできません（ミラーモードではないため、コピー先のフォルダは自動では動かしません）: {0}", dstPath),
                    ResultDetailHelper.ExtractParentFolder(dstPath), BackupErrorScope.DestinationItem);
                return false;
            }

            if (dryRun || versionDir == null)
                return true;

            string target = Path.Combine(versionDir, dstRelative);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (isDirectory)
                {
                    Directory.Move(dstPath, target);
                }
                else
                {
                    var attrs = File.GetAttributes(dstPath);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(dstPath, attrs & ~FileAttributes.ReadOnly);
                    File.Move(dstPath, target, overwrite: false);
                }
                Interlocked.Increment(ref c.Versioned);
                Logger.Info(L.F("コピー元でファイルとフォルダが入れ替わったため、コピー先の古い方を前の版として保存: {0}", dstPath));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Interlocked.Increment(ref c.Errors);
                string message = L.F("ファイルとフォルダが入れ替わった項目を、前の版に移せませんでした: {0} - {1}", dstPath, ex.Message);
                RecordError(message, ResultDetailHelper.ExtractParentFolder(dstPath), BackupErrorScope.DestinationItem);
                Logger.Warn(message);
                return false;
            }
        }

        /// <summary>
        /// コピー先のフォルダの中に、ミラーでも消さないもの（リンク・除外設定に当たるものなど）があるか。
        /// 読めないフォルダがあれば、分からないので「ある」とみなす
        /// </summary>
        private bool SubtreeHasProtected(DirectoryInfo root, string srcEquivalent, CancellationToken ct)
        {
            var stack = new Stack<(DirectoryInfo Dir, string SrcEq)>();
            stack.Push((root, srcEquivalent));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (dir, srcEq) = stack.Pop();
                try
                {
                    foreach (var f in dir.GetFiles("*", ListOptions))
                        if (IsProtectedFromMirror(f, Path.Combine(srcEq, f.Name), isDirectory: false))
                            return true;
                    foreach (var sub in dir.GetDirectories("*", ListOptions))
                    {
                        if (IsProtectedFromMirror(sub, Path.Combine(srcEq, sub.Name), isDirectory: true))
                            return true;
                        stack.Push((sub, Path.Combine(srcEq, sub.Name)));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 前の版として移す。移せなければ（名前が長すぎる等）ログに残して false。
        /// 同じ実行で既に残した前の版があれば、それを上書きしない（やり直しで正常な前の版を壊さない）
        /// </summary>
        private static bool MoveToVersions(string path, string versionPath)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(versionPath)!);
                File.Move(path, versionPath, overwrite: false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn(L.F("前の版を残せませんでした（そのまま上書きします）: {0} - {1}", path, ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 接続が切れていないか確かめ、切れていれば再接続を待つ。
        /// 複数のスレッドから呼ばれても、待つのは1つだけ（他は結果を待つ）。
        /// </summary>
        private ConnectionState CheckConnection(string srcRoot, string dstRoot, CancellationToken ct, Action<string> status)
        {
            if (_connectionLost) return ConnectionState.Lost;
            if (QuickReachable(srcRoot) && QuickReachable(dstRoot)) return ConnectionState.Fine;

            lock (_reconnectGate)
            {
                if (_connectionLost) return ConnectionState.Lost;
                if (QuickReachable(srcRoot) && QuickReachable(dstRoot)) return ConnectionState.Recovered;

                if (++_reconnects > MaxReconnects)
                {
                    Logger.Warn(L.T("接続が何度も切れるため、この設定を中断します"));
                    _connectionLost = true;
                    return ConnectionState.Lost;
                }

                Logger.Warn(L.F("接続が切れました。再接続を最大 {0:0} 分待ちます: {1} -> {2}", ReconnectWait.TotalMinutes, srcRoot, dstRoot));
                status(L.T("接続が切れました。再接続を待っています…"));

                bool back = NetworkPaths.WaitUntilReachable(srcRoot, ReconnectWait, ct, out _, interval: TimeSpan.FromSeconds(10)) &&
                            NetworkPaths.WaitUntilReachable(dstRoot, ReconnectWait, ct, out _, interval: TimeSpan.FromSeconds(10));
                if (back)
                {
                    Logger.Info(L.T("再接続しました。続きからコピーします"));
                    return ConnectionState.Recovered;
                }

                _connectionLost = true;
                return ConnectionState.Lost;
            }
        }

        private static bool QuickReachable(string path)
        {
            try
            {
                string? root = Path.GetPathRoot(path);
                return !string.IsNullOrEmpty(root) && Directory.Exists(root);
            }
            catch
            {
                return false;
            }
        }

        private bool NeedsCopy(FileInfo src, FileInfo? existing, bool compareByHash)
        {
            if (existing == null)
                return true;

            // サイズが違う場合は更新日時が近くても（または古くても）必ずコピーする
            if (src.Length != existing.Length)
                return true;

            TimeSpan diff = src.LastWriteTimeUtc - existing.LastWriteTimeUtc;
            if (diff.Duration() <= TimestampTolerance)
                return false;

            // コピー元の方が新しい：ハッシュ比較がオフならコピーする。
            // コピー先の方が新しい（同じ大きさのまま古い版に戻した、または更新日時を保てないコピー先）：
            // 日時だけでは決められないので、設定によらず内容で比べる（戻したファイルはコピーし、
            // 日時を保てないコピー先で毎回すべてをコピーし直して前の版を増やし続けることはしない）
            bool destinationNewer = diff < TimeSpan.Zero;
            if (!compareByHash && !destinationNewer)
                return true;

            // コピー先がオンラインのみ（クラウド上）なら、読むとダウンロードが始まるので大きさだけで判断する
            if (IsOnlineOnly(existing.Attributes))
                return false;

            try
            {
                return !HashEquals(src.FullName, existing.FullName);
            }
            catch (IOException ex) when (IsSharingViolation(ex) && !IsSharingViolationOn(existing.FullName))
            {
                // コピー元が使用中：スナップショットから読んで比べる。使えなければコピーの処理に回す
                // （コピーでもスナップショットを試し、それでも読めなければ「使用中」として数える）
                string? snap = _shadow?.Map(src.FullName);
                return snap == null || !HashEquals(snap, existing.FullName);
            }
        }

        // そのファイルを今読めないか（共有違反）。コピー先側が原因の共有違反を、コピー元のものと取り違えないため
        private static bool IsSharingViolationOn(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1)) { }
                return false;
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string ResolveRealPath(string path)
        {
            try
            {
                var target = new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true);
                if (target != null)
                    return NormalizePath(target.FullName);
            }
            catch { }
            return NormalizePath(path);
        }

        private static bool HashEquals(string a, string b)
        {
            using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            return SHA256.HashData(fa).AsSpan().SequenceEqual(SHA256.HashData(fb));
        }

        private static bool HasEnoughSpace(string dst, long needed, out long free)
        {
            // UNC パス（NAS）でも空き容量を確かめる。取得できなければコピー時のエラーに任せる
            free = NetworkPaths.GetFreeSpace(dst);
            return free < 0 || free >= needed + FreeSpaceMargin;
        }

        private bool EnoughSpace(string dst, long needed, out long free)
        {
            if (FreeSpaceOverride == null) return HasEnoughSpace(dst, needed, out free);
            free = FreeSpaceOverride(dst);
            return free < 0 || free >= needed + FreeSpaceMargin;
        }

        // ================= 世代管理 =================

        /// <summary>
        /// 容量の上限で整理できる世代と、その大きさ。日時を確定できない世代フォルダ・リンク・大きさを確認できないものは含めない
        /// （合計にも数えない。消せないもののために、新しい世代を消してしまわないように）
        /// </summary>
        private List<VersionCapacity.Generation> ListGenerations(string dstRoot, CancellationToken ct, out List<string> unmeasured)
        {
            unmeasured = new List<string>();
            var list = new List<VersionCapacity.Generation>();
            var root = new DirectoryInfo(Path.Combine(dstRoot, VersionsFolderName));
            if (!root.Exists) return list;

            DateTime now = DateTime.Now;
            foreach (var dir in root.GetDirectories("*", ListOptions))
            {
                ct.ThrowIfCancellationRequested();
                _running.Wait(ct);
                if (!IsPrunableGeneration(dir, now, out DateTime stamp)) continue;
                if (VersionCapacity.Measure(dir.FullName, ct) is { } bytes)
                    list.Add(new VersionCapacity.Generation(dir.FullName, stamp, bytes));
                else
                    unmeasured.Add(dir.FullName);
            }
            return list;
        }

        private static bool IsPrunableGeneration(DirectoryInfo dir, DateTime now, out DateTime stamp)
        {
            stamp = default;
            if (!dir.Exists || IsLink(dir)) return false;
            var info = VersionFolders.Classify(dir.Name, now, dir.LastWriteTime);
            if (info.Kind != VersionFolderKind.Standard || info.Timestamp is not { } when) return false;
            stamp = when;
            return true;
        }

        /// <summary>容量の上限のために世代を1つ消す。失敗しても、代わりに別の（より新しい）世代を消すことはしない</summary>
        private static void DeleteGeneration(VersionCapacity.Generation g, Counters c)
        {
            try
            {
                // 大きさを調べている間に変わっていないか、消す直前にもう一度確かめる
                var dir = new DirectoryInfo(g.Path);
                if (!string.Equals(dir.Parent?.Name, VersionsFolderName, StringComparison.OrdinalIgnoreCase) ||
                    !IsPrunableGeneration(dir, DateTime.Now, out _))
                    throw new IOException(L.T("世代フォルダであることを確認できません"));

                RemoveJunctions(dir);
                Directory.Delete(g.Path, recursive: true);
                c.VersionsNotPruned.Remove(g.Path);   // コピーの前には消せなかったが、今は消せた
                c.VersionsPruned++;
                c.VersionsPrunedBytes += g.Bytes;
                Logger.Info(L.F("容量の上限を超えたため、古い版を削除: {0}（{1}）", g.Path, FormatBytes(g.Bytes)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                c.VersionsNotPruned.Add(g.Path);
                Logger.Warn(L.F("古い版を削除できませんでした: {0} - {1}", g.Path, ex.Message));
            }
        }

        /// <summary>
        /// フォルダの中のジャンクションを、リンクだけ外す（リンクの先には触れない）。
        /// Directory.Delete の再帰削除は、ジャンクションをボリュームのマウント ポイントとしても外そうとして失敗し、
        /// 中身を消した後に例外になってフォルダが残る（例外の種類は管理者権限の有無で変わる）。先に外しておけば、権限によらず消せる
        /// </summary>
        private static void RemoveJunctions(DirectoryInfo root)
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                foreach (var dir in stack.Pop().GetDirectories("*", ListOptions))
                {
                    if (!IsLink(dir)) stack.Push(dir);
                    else if (ReparseTags.Get(dir.FullName) == ReparseTags.MountPoint) Directory.Delete(dir.FullName, recursive: false);
                }
            }
        }

        /// <summary>
        /// コピーに必要な空きが無いとき、これから増える分（incoming）を含めて上限に収めるために消す古い世代を、必要な分だけ先に消す。
        /// 全部消しても足りないなら、どのみちコピーできないので消さない。消せなかったり、消しても空きが増えなかったりすることもあるので、
        /// 1つ消すごとに実際の空きを見直し、残りを全部消しても足りないと分かった時点でやめる
        /// </summary>
        private void MakeRoomFromVersions(string dstRoot, long limit, long incoming, long needed, Counters c, CancellationToken ct)
        {
            try
            {
                var plan = VersionCapacity.PlanRemoval(ListGenerations(dstRoot, ct, out _), limit, incoming, _runVersionDirs, keepPrevious: true);
                long remaining = plan.Sum(g => g.Bytes);   // まだ試していない世代をすべて消せたときに空く量
                foreach (var g in plan)
                {
                    ct.ThrowIfCancellationRequested();
                    if (EnoughSpace(dstRoot, needed, out _)) return;
                    if (!EnoughSpace(dstRoot, needed - remaining, out _))
                    {
                        Logger.Warn(L.F("古い版を削除しても必要な空きを確保できないため、残りの版は削除しません: {0}", Path.Combine(dstRoot, VersionsFolderName)));
                        return;
                    }
                    DeleteGeneration(g, c);
                    remaining -= g.Bytes;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn(L.F("古い版の整理に失敗しました: {0} - {1}", Path.Combine(dstRoot, VersionsFolderName), ex.Message));
            }
        }

        /// <summary>前の版の合計が上限を超えていれば、古い世代から削除する。消せるものを消しても超えていれば、その説明を返す</summary>
        private string? EnforceVersionLimit(string dstRoot, long limit, Counters c, CancellationToken ct)
        {
            try
            {
                var generations = ListGenerations(dstRoot, ct, out var unmeasured);
                // コピーの前に消せなかった世代は、合計が上限内ならここでは消さないので、記録を残す（保持期間の整理で消えたものは除く）
                c.VersionsNotPruned.RemoveWhere(path => !Directory.Exists(path));
                c.VersionsNotPruned.UnionWith(unmeasured);
                foreach (var g in VersionCapacity.PlanRemoval(generations, limit, 0, _runVersionDirs, keepPrevious: false))
                {
                    ct.ThrowIfCancellationRequested();
                    DeleteGeneration(g, c);
                }

                long total = generations.Where(g => Directory.Exists(g.Path)).Sum(g => g.Bytes);
                if (total <= limit) return null;
                string message = L.F("前の版の合計 {0} が上限（{1}）を超えています（最新の世代は残します）", FormatBytes(total), FormatBytes(limit));
                Logger.Warn($"{message}: {Path.Combine(dstRoot, VersionsFolderName)}");
                return message;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn(L.F("古い版の整理に失敗しました: {0} - {1}", Path.Combine(dstRoot, VersionsFolderName), ex.Message));
                return L.T("前の版の容量を確認できませんでした（ログを確認してください）");
            }
        }

        /// <summary>前の版の整理の結果と、次回に空きが足りなくなりそうなときの警告を、結果のメッセージに加える</summary>
        private void AddVersionNotes(string dstRoot, long limit, long copyLimit, string? overLimit, bool checkSpace, Counters c, TaskResult tr, CancellationToken ct)
        {
            var notes = new List<string>();
            if (!string.IsNullOrEmpty(tr.Message)) notes.Add(tr.Message);

            // 上書きで前の版が増えた分だけ次回も増えるとみなし、満杯になって失敗する前に知らせる（上限なしの設定でも）
            if (checkSpace && c.OverwriteVersionBytes > 0 && !EnoughSpace(dstRoot, c.OverwriteVersionBytes, out long free) &&
                !EnoughSpace(dstRoot, c.OverwriteVersionBytes - ReclaimableNextTime(dstRoot, limit, c.OverwriteVersionBytes, ct), out _))
            {
                tr.LowSpaceWarning = true;
                string warning = L.F("保存先の空きが {0} しかなく、次回は容量不足になる恐れがあります（今回増えた前の版 {1}）。前の版の容量の上限や保持期間、除外の設定を見直してください",
                    FormatBytes(free), FormatBytes(c.OverwriteVersionBytes));
                notes.Add(warning);
                Logger.Warn($"{warning}: {dstRoot}");
            }
            if (c.VersionTooLarge > 0)
            {
                tr.HasAttentionNotice = true;
                notes.Add(L.F("前の版の上限（{0}）より大きいファイル {1:N0} 件は、前の版を残さずに上書きしました", FormatBytes(copyLimit), c.VersionTooLarge));
            }
            if (c.VersionsPruned > 0)
                notes.Add(L.F("前の版を上限（{0}）に収めるため、古い世代を {1:N0} 件（{2}）削除", FormatBytes(limit > 0 ? limit : copyLimit), c.VersionsPruned, FormatBytes(c.VersionsPrunedBytes)));
            if (c.VersionsNotPruned.Count > 0)
            {
                tr.HasAttentionNotice = true;
                notes.Add(L.F("大きさを確認できない、または削除できない古い世代が {0:N0} 件あります（ログを確認してください）", c.VersionsNotPruned.Count));
            }
            if (overLimit != null)
            {
                tr.HasAttentionNotice = true;
                notes.Add(overLimit);
            }
            tr.Message = string.Join(" / ", notes);
        }

        // 次回のコピー前に、上限に収めるための整理で空けられる量
        private long ReclaimableNextTime(string dstRoot, long limit, long incoming, CancellationToken ct)
        {
            if (limit <= 0) return 0;
            try
            {
                return VersionCapacity.PlanRemoval(ListGenerations(dstRoot, ct, out _), limit, incoming, new HashSet<string>(), keepPrevious: true)
                                      .Sum(g => g.Bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }

        /// <summary>保持期間を過ぎた版（日時のフォルダ）を削除する</summary>
        private static void PruneVersions(string dstRoot, int retentionDays)
        {
            string root = Path.Combine(dstRoot, VersionsFolderName);
            try
            {
                if (!Directory.Exists(root)) return;

                // 普段は目に入らないよう隠しフォルダにする。NAS などで隠し属性を付けられなくても、古い版の整理は続ける
                try
                {
                    var attrs = File.GetAttributes(root);
                    if ((attrs & FileAttributes.Hidden) == 0)
                        File.SetAttributes(root, attrs | FileAttributes.Hidden);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.Warn(L.F("前の版のフォルダを隠しフォルダにできませんでした: {0} - {1}", root, ex.Message));
                }

                DateTime now = DateTime.Now;
                DateTime limit = now.AddDays(-Math.Max(1, retentionDays));
                foreach (var dir in Directory.GetDirectories(root))
                {
                    string name = Path.GetFileName(dir);
                    DateTime lastWrite;
                    try { lastWrite = Directory.GetLastWriteTime(dir); }
                    catch { lastWrite = DateTime.MinValue; }

                    var info = VersionFolders.Classify(name, now, lastWrite);
                    if (info.Kind == VersionFolderKind.NotVersionFolder)
                        continue;
                    if (info.Kind != VersionFolderKind.Standard)
                    {
                        // 西暦以外の暦で作られた旧形式など、日時を安全に確定できない版は消さない
                        Logger.Warn(L.F("旧形式または日付を確認できない世代フォルダは自動削除しません: {0}", dir));
                        continue;
                    }
                    if (info.Timestamp is not { } stamp || stamp >= limit)
                        continue;

                    try
                    {
                        // リンクがあっても中身は辿らない（Directory.Delete はリンク自体を消す）
                        Directory.Delete(dir, recursive: true);
                        Logger.Info(L.F("保持期間を過ぎた版を削除: {0}", dir));
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn(L.F("古い版を削除できませんでした: {0} - {1}", dir, ex.Message));
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(L.F("古い版の整理に失敗しました: {0} - {1}", root, ex.Message));
            }
        }

        // ================= リンク・名前の変換・クラウド =================

        /// <summary>
        /// リンクとして扱う（既定では辿らず、ミラーでも消さない）リパースポイントか。
        /// リパースポイント属性だけでは判定せず、リパースポイントの種類（タグ）で決める：
        ///  - ジャンクション・シンボリックリンク・マウント ポイントなど、別の場所を指すもの → リンク
        ///  - OneDrive などのクラウドのフォルダ・ファイル（クラウド フィルター）、NTFS の重複除去、WOF（CompactOS）など、
        ///    データを持つ普通のフォルダ・ファイル → リンクではない
        ///  - それ以外（アプリの実行エイリアスなど、読めないもの）や判定できないもの → これまでどおりリンクとして扱う
        /// </summary>
        public static bool IsLink(FileSystemInfo item)
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) == 0)
                return false;
            uint? tag = ReparseTags.Get(item.FullName);
            return tag == null || !ReparseTags.IsDataTag(tag.Value);
        }

        /// <summary>OneDrive・Google ドライブなどの「オンラインのみ」のファイルか（読むとダウンロードが始まる）</summary>
        public static bool IsOnlineOnly(FileAttributes attrs) =>
            (attrs & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0;

        private const int MaxNameBytes = 255;   // NAS（ext4・Btrfs など）の名前の上限（UTF-8 のバイト数）

        /// <summary>
        /// NAS などで使えない名前を、使える名前に変える（使える名前ならそのまま返す）。
        ///  - 使えない文字（" * : &lt; &gt; ? | と制御文字）→ _
        ///  - 末尾のピリオド・空白 → _
        ///  - UTF-8 で 255 バイトを超える名前 → 拡張子を残して縮める
        /// 変換した名前には、必ず元の名前から作った短い識別子（~xxxxxxxx）を付ける。
        /// これで「foo.」と「foo_」のような名前が同じ名前にならず、同じフォルダに後からファイルが増えても、
        /// 変換後の名前は毎回同じになる（変換結果が他のファイル名に左右されない）。
        /// </summary>
        public static string SafeDestName(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char ch in name)
                sb.Append(ch < 0x20 || "\"*:<>?|".IndexOf(ch) >= 0 ? '_' : ch);

            int end = sb.Length;
            while (end > 0 && (sb[end - 1] == '.' || sb[end - 1] == ' ')) end--;
            for (int i = end; i < sb.Length; i++) sb[i] = '_';

            string s = sb.ToString();
            if (s.Equals(name, StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(s) <= MaxNameBytes)
                return name;

            string id = "~" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8].ToLowerInvariant();
            string ext = Path.GetExtension(s);
            if (Encoding.UTF8.GetByteCount(ext) > 32) ext = "";
            string stem = s[..^ext.Length];

            int budget = MaxNameBytes - Encoding.UTF8.GetByteCount(id) - Encoding.UTF8.GetByteCount(ext);
            int len = stem.Length;
            while (len > 0 && Encoding.UTF8.GetByteCount(stem.AsSpan(0, len)) > budget) len--;
            if (len > 0 && char.IsHighSurrogate(stem[len - 1])) len--;   // サロゲートペアを分断しない
            return stem[..len].TrimEnd(' ', '.') + id + ext;
        }

        /// <summary>フォルダ内の名前ごとの、コピー先での名前（変換が不要ならそのまま）</summary>
        private static Dictionary<string, string> BuildSafeNameMap(IEnumerable<string> names)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names)
                map[name] = SafeDestName(name);
            return map;
        }

        /// <summary>ドライブ（共有）の直下にあるか</summary>
        private static bool IsAtVolumeRoot(string fullPath)
        {
            string? parent = Path.GetDirectoryName(fullPath);
            string? root = Path.GetPathRoot(fullPath);
            return parent != null && root != null &&
                   parent.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>常に除外する項目か（各ドライブ直下の pagefile.sys など、このアプリの版フォルダ）</summary>
        private static bool IsAlwaysExcluded(FileSystemInfo item) =>
            item.Name.Equals(VersionsFolderName, StringComparison.OrdinalIgnoreCase) ||
            (ForcedRootNames.Contains(item.Name) && IsAtVolumeRoot(item.FullName));

        // ================= ミラー =================

        // コピー先にだけあるフォルダの中身を削除対象として集める（リンク先や除外対象には入らない）
        private void CollectMirrorSubtree(DirectoryInfo root, string srcEquivalent, List<string> files, List<string> dirs, CancellationToken ct)
        {
            var stack = new Stack<(DirectoryInfo Dir, string SrcEq)>();
            stack.Push((root, srcEquivalent));

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (dir, srcEq) = stack.Pop();
                dirs.Add(dir.FullName);

                try
                {
                    foreach (var f in dir.GetFiles("*", ListOptions))
                    {
                        if (!IsProtectedFromMirror(f, Path.Combine(srcEq, f.Name), isDirectory: false))
                            files.Add(f.FullName);
                    }
                    foreach (var sub in dir.GetDirectories("*", ListOptions))
                    {
                        if (!IsProtectedFromMirror(sub, Path.Combine(srcEq, sub.Name), isDirectory: true))
                            stack.Push((sub, Path.Combine(srcEq, sub.Name)));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.Warn(L.F("コピー先フォルダを読み取れません（ミラー削除の対象外）: {0} - {1}", dir.FullName, ex.Message));
                }
            }
        }

        private void DeleteMirrorExtras(string dstRoot, string? versionDir, List<string> files, List<string> dirs, bool dryRun,
                                        Counters c, CancellationToken ct, Action<BackupPhase, string, bool> report)
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                _running.Wait(ct);

                if (dryRun)
                {
                    c.Deleted++;
                    continue;
                }

                try
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);

                    if (versionDir != null)
                    {
                        // 世代管理：消さずに前の版として移す（保持期間を過ぎたら消える）
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(versionDir, Path.GetRelativePath(dstRoot, file)))!);
                        File.Move(file, Path.Combine(versionDir, Path.GetRelativePath(dstRoot, file)), overwrite: true);
                        c.Versioned++;
                        Logger.Info(L.F("削除（ミラー・前の版として保存）: {0}", file));
                    }
                    else
                    {
                        File.Delete(file);
                        Logger.Info(L.F("削除（ミラー）: {0}", file));
                    }
                    c.Deleted++;
                }
                catch (Exception ex)
                {
                    c.Errors++;
                    RecordError(L.F("削除失敗 {0}: {1}", file, ex.Message),
                        ResultDetailHelper.ExtractParentFolder(file), BackupErrorScope.DestinationItem);
                    Logger.Error(L.F("削除失敗: {0}", file), ex);
                }

                report(BackupPhase.Mirroring, file, false);
            }

            if (dryRun)
                return;

            // 空になったフォルダを深い順に削除（中身が残っていれば消えない）
            foreach (var dir in dirs.OrderByDescending(d => d.Length))
            {
                try { Directory.Delete(dir, recursive: false); } catch { }
            }
        }

        private bool IsProtectedFromMirror(FileSystemInfo dstItem, string srcEquivalent, bool isDirectory)
        {
            var attrs = dstItem.Attributes;

            if (IsLink(dstItem))
                return true;    // リンクの先は絶対に消さない（クラウドのファイルなど、リンクではないリパースポイントは対象）
            if (IsAlwaysExcluded(dstItem))
                return true;    // 前の版のフォルダ、ドライブ直下のシステムファイル
            if (Options.SkipHiddenAndSystem && (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                return true;
            if (_ignorePathSet.Contains(dstItem.FullName) || _ignorePathSet.Contains(srcEquivalent))
                return true;
            if (isDirectory && _ignoreFolderNames.Contains(dstItem.Name))
                return true;
            if (!isDirectory && _ignoreExtensions.Contains(Path.GetExtension(dstItem.Name)))
                return true;
            if (MatchesGlob(srcEquivalent, _globSrcRoot) || MatchesGlob(dstItem.FullName, _globDstRoot))
                return true;
            return false;
        }

        // ================= 除外判定 =================

        private bool IsFileExcluded(FileInfo file, Counters c)
        {
            if (_ignoreExtensions.Count > 0 && _ignoreExtensions.Contains(file.Extension))
                return true;
            if (_ignorePathSet.Contains(file.FullName))
                return true;
            if (IsAlwaysExcluded(file))
                return true;

            var attrs = file.Attributes;
            if (Options.SkipHiddenAndSystem && (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                return true;
            if (!Options.FollowReparsePoints && IsLink(file))
            {
                c.LinksSkipped++;
                return true;
            }

            if (MatchesGlob(file.FullName, _globSrcRoot))
                return true;
            return false;
        }

        private bool IsDirExcluded(DirectoryInfo dir, Counters c, bool log = true)
        {
            if (_ignorePathSet.Contains(dir.FullName) || _ignoreFolderNames.Contains(dir.Name))
                return true;
            if (IsAlwaysExcluded(dir))
                return true;

            var attrs = dir.Attributes;
            if (Options.SkipHiddenAndSystem && (attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                return true;
            if (!Options.FollowReparsePoints && IsLink(dir))
            {
                c.LinksSkipped++;
                if (log) Logger.Info(L.F("ジャンクション/シンボリックリンクをスキップ: {0}", dir.FullName));
                return true;
            }

            if (MatchesGlob(dir.FullName, _globSrcRoot))
                return true;
            return false;
        }

        /// <summary>
        /// ワイルドカードに一致するか。絶対パスのワイルドカードはフルパスと、相対のワイルドカードは root（コピー元・コピー先）
        /// からの相対パスと比べる（コピー元より上のフォルダの名前に一致して、コピー元ごと除外しないように）
        /// </summary>
        private bool MatchesGlob(string fullPath, string? root)
        {
            if (_ignoreGlobs.Count > 0)
            {
                string normalized = fullPath.Replace('\\', '/');
                if (_ignoreGlobs.Any(rx => rx.IsMatch(normalized)))
                    return true;
            }
            if (_ignoreRelativeGlobs.Count == 0)
                return false;

            string relative = fullPath;
            if (root != null)
            {
                string r = root.TrimEnd('\\', '/');
                if (fullPath.Length > r.Length + 1 && fullPath.StartsWith(r, StringComparison.OrdinalIgnoreCase) &&
                    (fullPath[r.Length] == '\\' || fullPath[r.Length] == '/'))
                    relative = fullPath.Substring(r.Length + 1);
            }
            relative = relative.Replace('\\', '/');
            return _ignoreRelativeGlobs.Any(rx => rx.IsMatch(relative));
        }

        /// <summary>"/" を含む相対のワイルドカード（Cache/**、build/*.o。**/ で始まるものは除く）か</summary>
        private static bool IsRelativePathGlob(string glob)
        {
            string g = glob.Replace('\\', '/').TrimStart('/');
            return !IsRootedGlob(glob) && g.Contains('/') && !g.StartsWith("**", StringComparison.Ordinal);
        }

        /// <summary>絶対パスのワイルドカード（F:\work\*.bak、\\server\share\**）か</summary>
        private static bool IsRootedGlob(string glob)
        {
            string g = glob.Replace('\\', '/');
            return g.StartsWith("//", StringComparison.Ordinal) ||
                   (g.Length >= 3 && char.IsAsciiLetter(g[0]) && g[1] == ':' && g[2] == '/');
        }

        // ワイルドカードを正規表現に変換（* は区切り内、** は区切りをまたぐ、? は1文字）
        private static Regex GlobToRegex(string glob)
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

        // ================= 補助 =================

        private void RecordError(string message, string? folder = null, BackupErrorScope scope = BackupErrorScope.Unknown)
        {
            if (Interlocked.Increment(ref _errorCount) <= MaxStoredErrors)
            {
                _errorMessages.Enqueue(message);
                _errorDetails.Enqueue(new BackupErrorDetail
                {
                    Message = message,
                    Folder = ResultDetailHelper.NormalizeFolderPath(folder),
                    Scope = scope,
                });
            }
        }

        /// <summary>まとめて数えるエラー（暗号化アーカイブの読めないファイルなど）。件数を足し、内容は1件にまとめて残す</summary>
        private void RecordErrors(int count, string message, string? folder = null, BackupErrorScope scope = BackupErrorScope.Unknown)
        {
            if (count <= 0) return;
            if (Interlocked.Add(ref _errorCount, count) - count < MaxStoredErrors)
            {
                _errorMessages.Enqueue(message);
                _errorDetails.Enqueue(new BackupErrorDetail
                {
                    Message = message,
                    Folder = ResultDetailHelper.NormalizeFolderPath(folder),
                    Scope = scope,
                });
            }
        }

        private static string Key(BackupTask t) => $"{t.Source}|{t.Destination}".ToLowerInvariant();

        // 進捗表示の目安として、前回の実行で走査した件数を使う
        private Dictionary<string, int> EstimateScanCounts()
        {
            var map = new Dictionary<string, int>();
            try
            {
                foreach (var h in Logger.LoadHistory().AsEnumerable().Reverse())
                {
                    foreach (var t in h.TaskResults)
                    {
                        string key = $"{t.Source}|{t.Destination}".ToLowerInvariant();
                        int count = t.FilesScanned > 0 ? t.FilesScanned : t.FilesCopied + t.FilesSkipped;
                        if (count > 0 && !map.ContainsKey(key))
                            map[key] = count;
                    }
                }
            }
            catch { }
            return map;
        }

        private static IEnumerable<string> GetProtectedDirectories()
        {
            var candidates = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            return candidates.Where(p => !string.IsNullOrWhiteSpace(p));
        }

        private static string NormalizeFullPath(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        /// <summary>比較用に正規化したフルパス（末尾の区切り文字なし。"E:\" は "E:"）</summary>
        /// <remarks>ネットワークドライブは UNC パスに読み替える（Z:\ と \\server\share を同じ場所として扱うため）</remarks>
        private static string NormalizePath(string path) =>
            NormalizeFullPath(NetworkPaths.Resolve(path));

        private static bool IsSameOrInsideNormalized(string p, string r) =>
            p.Equals(r, StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        // path が parent と同じ、またはその配下にあるか（"C:\foo" と "C:\foobar" を取り違えないよう区切り文字で判定）
        public static bool IsSameOrInside(string path, string parent) =>
            IsSameOrInsideNormalized(NormalizePath(path), NormalizePath(parent));

        // 行き先を決められないパスは、ありうる場所のどれかが重なれば「重なる」とみなす（ミラーで消さない側に倒す）
        private static bool Overlaps(string a, string b)
        {
            var left = PossibleNormalizedPaths(a);
            var right = PossibleNormalizedPaths(b);
            return left.Any(x => right.Any(y => IsSameOrInsideNormalized(x, y) || IsSameOrInsideNormalized(y, x)));
        }

        private static List<string> PossibleNormalizedPaths(string path) =>
            NetworkPaths.PossiblePaths(path)
                .Select(NormalizeFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return L.T("不明");
            string[] sizes = ["B", "KB", "MB", "GB", "TB"];
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1) { order++; len /= 1024; }
            return $"{len:0.##} {sizes[order]}";
        }
    }
}
