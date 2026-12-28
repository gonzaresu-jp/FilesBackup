using System.Globalization;
using System.Text;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>エラー種別（件数集計・表示用）</summary>
    public enum ErrorCategory
    {
        InUse,
        AccessDenied,
        UnsupportedNameOrPath,
        NotFound,
        Network,
        DiskFull,
        DeleteFailed,
        TypeConflict,
        Other,
    }

    public sealed record FolderErrorCount(string Folder, int Count);
    public sealed record CategoryErrorCount(ErrorCategory Category, int Count);

    public sealed record ErrorSummary(
        int TotalErrorCount,
        int AnalyzedMessageCount,
        IReadOnlyList<FolderErrorCount> ByFolder,
        IReadOnlyList<CategoryErrorCount> ByCategory,
        int UnknownFolderCount);

    public sealed record LogFileLookup(string Path, DateTime Date, bool Exists);

    public enum ExclusionAddStatus
    {
        Added,
        AlreadyExcludedExact,
        AlreadyExcludedByParent,
        AlreadyExcludedByFolderName,
        ContainsBackupSource,
        InvalidPath,
    }

    public sealed record ExclusionAddResult(
        ExclusionAddStatus Status,
        string NormalizedPath,
        string? MatchedRule = null)
    {
        public bool Added => Status == ExclusionAddStatus.Added;
        public bool AlreadyExcluded => Status is ExclusionAddStatus.AlreadyExcludedExact
            or ExclusionAddStatus.AlreadyExcludedByParent
            or ExclusionAddStatus.AlreadyExcludedByFolderName;
    }

    /// <summary>
    /// 完了結果・履歴詳細ダイアログ向けの純粋ロジック（ログパス解決・エラー集計・除外フォルダ追加判定）。
    /// UI に依存せず EngineTests から直接テストできるように分離している。
    /// </summary>
    public static class ResultDetailHelper
    {
        /// <summary>この件数以上のエラーがある回では、先頭にフォルダ別・種別サマリーを表示する</summary>
        public const int DefaultSummaryThreshold = 3;

        /// <summary>サマリー本文に列挙するフォルダ数の既定上限（超えた分は「ほか N フォルダ」にまとめる）</summary>
        public const int DefaultMaxSummaryFolders = 10;

        /// <summary>除外候補の選択欄に載せるフォルダ数の上限</summary>
        public const int MaxSelectableFolders = 200;

        // ================= ログパス解決 =================

        /// <summary>指定した日時のバックアップログ（backup_YYYY-MM-DD.log）のパスと存在有無を返す</summary>
        public static LogFileLookup ResolveLogForDate(string logDir, DateTime timestamp)
        {
            string safeDir = logDir ?? "";
            string path = Logger.GetLogPath(safeDir, timestamp);
            bool exists = !string.IsNullOrEmpty(safeDir) && File.Exists(path);
            return new LogFileLookup(path, timestamp.Date, exists);
        }

        /// <summary>該当日のログが見つからないときの案内文</summary>
        public static string FormatMissingLogMessage(LogFileLookup lookup) =>
            L.F("{0:yyyy/MM/dd} のログファイル（{1}）が見つかりません。", lookup.Date, Path.GetFileName(lookup.Path));

        // ================= エラー集計 =================

        /// <summary>結果・履歴詳細の先頭にエラーサマリーを表示すべきか</summary>
        public static bool ShouldShowErrorSummary(BackupResult result, int threshold = DefaultSummaryThreshold)
        {
            if (result == null) return false;
            int min = Math.Max(1, threshold);
            int recorded = result.ErrorDetails is { Count: > 0 } ? result.ErrorDetails.Count : result.ErrorMessages.Count;
            if (recorded >= min) return true;
            return result.Errors >= min && recorded > 0;
        }

        /// <summary>
        /// BackupResult からエラー集計を行う。
        /// 構造化された ErrorDetails がある場合は文字列パースに依存せずそのまま集計し、
        /// 旧バージョンの履歴（ErrorDetails なし）は ErrorMessages から集計する。
        /// </summary>
        public static ErrorSummary AnalyzeErrors(BackupResult? result)
        {
            if (result == null)
                return new ErrorSummary(0, 0, Array.Empty<FolderErrorCount>(), Array.Empty<CategoryErrorCount>(), 0);

            if (result.ErrorDetails is { Count: > 0 })
                return AnalyzeErrorDetails(result.ErrorDetails, result.Errors);

            return AnalyzeErrors(result.ErrorMessages, result.Errors);
        }

        /// <summary>構造化されたエラー詳細一覧からフォルダ別・種別集計を行う</summary>
        public static ErrorSummary AnalyzeErrorDetails(IEnumerable<BackupErrorDetail>? errorDetails, int? reportedTotalErrors = null)
        {
            var folderCounts = new Dictionary<string, (string Display, int Count)>(StringComparer.OrdinalIgnoreCase);
            var categoryCounts = new Dictionary<ErrorCategory, int>();
            int analyzed = 0;
            int unknownFolders = 0;

            if (errorDetails != null)
            {
                foreach (var detail in errorDetails)
                {
                    if (detail == null || string.IsNullOrWhiteSpace(detail.Message)) continue;
                    analyzed++;

                    string? folder = NormalizeFolderPath(detail.Folder);
                    if (folder == null && detail.Scope == BackupErrorScope.Unknown)
                        folder = TryExtractFolder(detail.Message);

                    if (folder != null)
                    {
                        if (folderCounts.TryGetValue(folder, out var entry))
                            folderCounts[folder] = (entry.Display, entry.Count + 1);
                        else
                            folderCounts[folder] = (folder, 1);
                    }
                    else
                    {
                        unknownFolders++;
                    }

                    var cat = ClassifyErrorCategory(detail.Message);
                    categoryCounts[cat] = categoryCounts.TryGetValue(cat, out int c) ? c + 1 : 1;
                }
            }

            return BuildErrorSummary(folderCounts, categoryCounts, analyzed, unknownFolders, reportedTotalErrors);
        }

        /// <summary>
        /// エラーメッセージ一覧をフォルダ別・エラー種別ごとに集計する純粋関数。
        /// 件数降順、同数時はフォルダ名（大文字小文字無視→Ordinal）または種別定義順で安定に並べる。
        /// </summary>
        public static ErrorSummary AnalyzeErrors(IEnumerable<string>? errorMessages, int? reportedTotalErrors = null)
        {
            var folderCounts = new Dictionary<string, (string Display, int Count)>(StringComparer.OrdinalIgnoreCase);
            var categoryCounts = new Dictionary<ErrorCategory, int>();
            int analyzed = 0;
            int unknownFolders = 0;

            if (errorMessages != null)
            {
                foreach (var raw in errorMessages)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    analyzed++;

                    string? folder = TryExtractFolder(raw);
                    if (folder != null)
                    {
                        if (folderCounts.TryGetValue(folder, out var entry))
                            folderCounts[folder] = (entry.Display, entry.Count + 1);
                        else
                            folderCounts[folder] = (folder, 1);
                    }
                    else
                    {
                        unknownFolders++;
                    }

                    var cat = ClassifyErrorCategory(raw);
                    categoryCounts[cat] = categoryCounts.TryGetValue(cat, out int c) ? c + 1 : 1;
                }
            }

            return BuildErrorSummary(folderCounts, categoryCounts, analyzed, unknownFolders, reportedTotalErrors);
        }

        private static ErrorSummary BuildErrorSummary(
            Dictionary<string, (string Display, int Count)> folderCounts,
            Dictionary<ErrorCategory, int> categoryCounts,
            int analyzed,
            int unknownFolders,
            int? reportedTotalErrors)
        {
            var byFolder = folderCounts.Values
                .Select(v => new FolderErrorCount(v.Display, v.Count))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Folder, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Folder, StringComparer.Ordinal)
                .ToList();

            var byCategory = categoryCounts
                .Select(kv => new CategoryErrorCount(kv.Key, kv.Value))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => (int)x.Category)
                .ToList();

            int total = reportedTotalErrors.HasValue ? Math.Max(reportedTotalErrors.Value, analyzed) : analyzed;
            return new ErrorSummary(total, analyzed, byFolder, byCategory, unknownFolders);
        }

        /// <summary>
        /// 「除外設定に追加」の候補フォルダ一覧を組み立てる。
        /// - 設定単位エラー（接続不可・切断・容量不足・ミラー中止等）やコピー先側エラーは候補に含めない
        /// - コピー元フォルダ自体およびその上位フォルダは候補に含めない（追加すると設定ごとスキップされるため）
        /// - コピー元一覧が分かっている場合は、いずれかのコピー元の配下にあるサブフォルダだけを候補にする
        /// </summary>
        public static IReadOnlyList<FolderErrorCount> SelectExcludableFolders(
            BackupResult? result,
            IEnumerable<string>? additionalBackupSources = null)
        {
            if (result == null) return Array.Empty<FolderErrorCount>();

            var allSources = new List<string>();
            if (result.TaskResults != null)
            {
                foreach (var tr in result.TaskResults)
                    if (!string.IsNullOrWhiteSpace(tr?.Source))
                        allSources.Add(tr.Source);
            }
            if (additionalBackupSources != null)
            {
                foreach (var src in additionalBackupSources)
                    if (!string.IsNullOrWhiteSpace(src))
                        allSources.Add(src);
            }

            var expandedSources = BuildExpandedSourceList(allSources);
            var folderCounts = new Dictionary<string, (string Display, int Count)>(StringComparer.OrdinalIgnoreCase);

            void Consider(string? rawFolder, BackupErrorScope scope)
            {
                if (scope is BackupErrorScope.Task or BackupErrorScope.DestinationItem)
                    return;

                string? normalized = NormalizeFolderPath(rawFolder);
                if (normalized == null) return;

                if (expandedSources.Count > 0)
                {
                    var candidateVariants = ExpandComparablePaths(normalized);
                    if (ContainsAnyBackupSource(candidateVariants, expandedSources, out _))
                        return;
                    if (!IsStrictlyInsideAnyBackupSource(candidateVariants, expandedSources))
                        return;
                }

                if (folderCounts.TryGetValue(normalized, out var entry))
                    folderCounts[normalized] = (entry.Display, entry.Count + 1);
                else
                    folderCounts[normalized] = (normalized, 1);
            }

            if (result.ErrorDetails is { Count: > 0 })
            {
                foreach (var detail in result.ErrorDetails)
                {
                    if (detail == null || string.IsNullOrWhiteSpace(detail.Message)) continue;
                    string? folder = detail.Folder;
                    var scope = detail.Scope;
                    if (folder == null && scope == BackupErrorScope.Unknown)
                        TryParseErrorMessage(detail.Message, out folder, out scope);
                    Consider(folder, scope);
                }
            }
            else if (result.ErrorMessages != null)
            {
                foreach (var raw in result.ErrorMessages)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    if (TryParseErrorMessage(raw, out string? folder, out var scope))
                        Consider(folder, scope);
                }
            }

            return folderCounts.Values
                .Select(v => new FolderErrorCount(v.Display, v.Count))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Folder, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Folder, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>結果本文の先頭に、必要に応じてエラーサマリーを差し込んだ表示文字列を組み立てる</summary>
        public static string ComposeDisplayText(string bodyText, BackupResult result, ErrorSummary? summary = null, int summaryThreshold = DefaultSummaryThreshold)
        {
            if (!ShouldShowErrorSummary(result, summaryThreshold))
                return bodyText;

            var s = summary ?? AnalyzeErrors(result);
            if (s.AnalyzedMessageCount == 0)
                return bodyText;

            string block = FormatErrorSummary(s);
            if (string.IsNullOrEmpty(block))
                return bodyText;

            return string.IsNullOrEmpty(bodyText)
                ? block
                : block + Environment.NewLine + Environment.NewLine + bodyText;
        }

        /// <summary>エラー集計を見やすいテキストブロックへ整形する</summary>
        public static string FormatErrorSummary(ErrorSummary summary, int maxFolders = DefaultMaxSummaryFolders)
        {
            if (summary == null || summary.AnalyzedMessageCount == 0)
                return "";

            int folderLimit = Math.Max(1, maxFolders);
            var sb = new StringBuilder();

            if (summary.TotalErrorCount > summary.AnalyzedMessageCount)
                sb.AppendLine(L.F("【エラー集計】（全 {0:N0} 件のうち記録された {1:N0} 件を集計）", summary.TotalErrorCount, summary.AnalyzedMessageCount));
            else
                sb.AppendLine(L.F("【エラー集計】（{0:N0} 件）", summary.AnalyzedMessageCount));

            if (summary.ByCategory.Count > 0)
            {
                sb.AppendLine(L.T("・エラー種別"));
                foreach (var c in summary.ByCategory)
                    sb.AppendLine(L.F("  {0}: {1:N0} 件", CategoryLabel(c.Category), c.Count));
            }

            if (summary.ByFolder.Count > 0 || summary.UnknownFolderCount > 0)
            {
                sb.AppendLine(L.T("・フォルダ別"));
                int shown = Math.Min(summary.ByFolder.Count, folderLimit);
                for (int i = 0; i < shown; i++)
                {
                    var f = summary.ByFolder[i];
                    sb.AppendLine(L.F("  {0}: {1:N0} 件", f.Folder, f.Count));
                }

                if (summary.ByFolder.Count > shown)
                {
                    int restFolders = summary.ByFolder.Count - shown;
                    int restCount = 0;
                    for (int i = shown; i < summary.ByFolder.Count; i++)
                        restCount += summary.ByFolder[i].Count;
                    sb.AppendLine(L.F("  … ほか {0:N0} フォルダ（計 {1:N0} 件）", restFolders, restCount));
                }

                if (summary.UnknownFolderCount > 0)
                    sb.AppendLine(L.F("  {0}: {1:N0} 件", L.T("（フォルダ不明）"), summary.UnknownFolderCount));
            }

            return sb.ToString().TrimEnd();
        }

        public static string CategoryLabel(ErrorCategory category) => category switch
        {
            ErrorCategory.InUse => L.T("使用中（ファイルロック）"),
            ErrorCategory.AccessDenied => L.T("アクセス拒否（権限）"),
            ErrorCategory.UnsupportedNameOrPath => L.T("使えない名前・長すぎるパス"),
            ErrorCategory.NotFound => L.T("ファイル・フォルダが見つからない"),
            ErrorCategory.Network => L.T("ネットワーク・接続エラー"),
            ErrorCategory.DiskFull => L.T("ディスク容量不足"),
            ErrorCategory.DeleteFailed => L.T("削除失敗"),
            ErrorCategory.TypeConflict => L.T("ファイルとフォルダの競合"),
            _ => L.T("その他のエラー"),
        };

        /// <summary>エラーメッセージからエラー種別を判定する（日本語・英語のどちらのメッセージにも対応）</summary>
        public static ErrorCategory ClassifyErrorCategory(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return ErrorCategory.Other;

            // パス部分の文字列に誤反応しないよう、メッセージ側（-> や : の後ろ）を優先して判定する
            string reason = ExtractReasonPart(message);

            if (ContainsAny(reason,
                "コピー先で使えない名前", "Name not allowed at the destination",
                "path too long", "too long", "長すぎます", "文字数が制限を超えています",
                "illegal characters", "invalid characters",
                "ファイル名、ディレクトリ名、またはボリューム ラベルの構文が間違っています",
                "syntax is incorrect"))
                return ErrorCategory.UnsupportedNameOrPath;

            if (ContainsAny(reason,
                "being used by another process", "別のプロセスで使用されているため",
                "sharing violation", "共有違反", "プロセスはファイルにアクセスできません"))
                return ErrorCategory.InUse;

            if (ContainsAny(reason,
                "access is denied", "unauthorized", "アクセスが拒否されました",
                "アクセスは拒否されました", "許可されていません", "書き込み権限") ||
                (reason.Contains("access to the path", StringComparison.OrdinalIgnoreCase) &&
                 reason.Contains("denied", StringComparison.OrdinalIgnoreCase)))
                return ErrorCategory.AccessDenied;

            if (ContainsAny(message,
                "ディスク容量不足", "not enough disk space", "not enough space",
                "十分な空き領域がありません", "there is not enough space on the disk"))
                return ErrorCategory.DiskFull;

            if (ContainsAny(message,
                "接続できません", "接続が切れました", "接続が切れた", "Cannot connect", "connection lost", "connection was lost",
                "network path was not found", "ネットワーク パスが見つかりません",
                "semaphore timeout", "セマフォ タイムアウト", "network name is no longer available",
                "指定されたネットワーク名は利用できません"))
                return ErrorCategory.Network;

            if (ContainsAny(message,
                "同じ名前のフォルダ", "同じ名前のファイル", "入れ替わった",
                "same name", "swapped places"))
                return ErrorCategory.TypeConflict;

            if (ContainsAny(reason,
                "could not find", "cannot find", "not found",
                "見つかりません", "見つかりませんでした", "指定されたファイルが見つかりません",
                "指定されたパスが見つかりません"))
                return ErrorCategory.NotFound;

            if (message.StartsWith("削除失敗", StringComparison.Ordinal) ||
                message.StartsWith("Delete failed", StringComparison.OrdinalIgnoreCase))
                return ErrorCategory.DeleteFailed;

            return ErrorCategory.Other;
        }

        private static string ExtractReasonPart(string message)
        {
            int arrow = message.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow >= 0)
            {
                string right = message[(arrow + 4)..];
                // タスク単位のエラー（C:\src -> D:\dst: 理由）の場合は ": " の後ろを見る
                if (LooksLikeRootedPath(right))
                {
                    int colon = right.IndexOf(": ", StringComparison.Ordinal);
                    if (colon >= 0) return right[(colon + 2)..];
                }
                return right;
            }

            int uArrow = message.IndexOf(" → ", StringComparison.Ordinal);
            if (uArrow >= 0)
            {
                string right = message[(uArrow + 3)..];
                int colon = right.IndexOf(": ", StringComparison.Ordinal);
                return colon >= 0 ? right[(colon + 2)..] : right;
            }

            if (message.StartsWith("削除失敗 ", StringComparison.Ordinal) ||
                message.StartsWith("Delete failed ", StringComparison.OrdinalIgnoreCase))
            {
                int colon = message.IndexOf(": ", StringComparison.Ordinal);
                if (colon >= 0) return message[(colon + 2)..];
            }

            return message;
        }

        /// <summary>
        /// エラーメッセージから対象フォルダ（ファイルエラーはその親フォルダ、タスク単位エラーはそのフォルダ）を抽出する。
        /// 抽出できない場合は null を返す。
        /// </summary>
        public static string? TryExtractFolder(string message) =>
            TryParseErrorMessage(message, out string? folder, out _) ? folder : null;

        /// <summary>
        /// エラーメッセージの形式ごとに末尾の理由を安全に取り除き、対象フォルダと発生範囲（コピー元ファイル／コピー先／タスク単位）を返す。
        /// パス中の " ("・"（"・" - " で誤切断しないよう、共通区切りではなくメッセージ形式ごとに解析する。
        /// </summary>
        public static bool TryParseErrorMessage(string message, out string? folder, out BackupErrorScope scope)
        {
            folder = null;
            scope = BackupErrorScope.Unknown;
            if (string.IsNullOrWhiteSpace(message)) return false;
            string msg = message.Trim();

            // 1. "{path} -> {reason}" または "{src} -> {dst}: {reason}"
            int arrow = msg.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow > 0)
            {
                string left = CleanPathToken(msg[..arrow]);
                if (LooksLikeRootedPath(left))
                {
                    string right = msg[(arrow + 4)..].TrimStart();
                    // タスク単位のエラーは左辺自体がフォルダ
                    if (LooksLikeRootedPath(right))
                    {
                        scope = BackupErrorScope.Task;
                        folder = NormalizeFolderPath(left);
                    }
                    else
                    {
                        scope = BackupErrorScope.SourceFile;
                        folder = ExtractParentFolder(left);
                    }
                    return folder != null;
                }
            }

            // 2. "{src} → {dst}: {reason}"（接続不可・途中切断・アーカイブなどのタスク単位エラー）
            int uArrow = msg.IndexOf(" → ", StringComparison.Ordinal);
            if (uArrow > 0)
            {
                string left = CleanPathToken(msg[..uArrow]);
                if (LooksLikeRootedPath(left))
                {
                    scope = BackupErrorScope.Task;
                    folder = NormalizeFolderPath(left);
                    return folder != null;
                }
            }

            // 3. "削除失敗 {file}: {reason}" / "Delete failed {file}: {reason}"
            if (TryStripPrefix(msg, "削除失敗 ", out string rest) ||
                TryStripPrefix(msg, "Delete failed ", out rest))
            {
                int colon = rest.IndexOf(": ", StringComparison.Ordinal);
                string token = CleanPathToken(colon >= 0 ? rest[..colon] : rest);
                if (LooksLikeRootedPath(token))
                {
                    scope = BackupErrorScope.DestinationItem;
                    folder = ExtractParentFolder(token);
                    return folder != null;
                }
            }

            // 4. "メッセージ: {path}[末尾の補足]"（複数 ": " がある場合も順に探す）
            int searchFrom = 0;
            while (searchFrom < msg.Length)
            {
                int colonIdx = msg.IndexOf(": ", searchFrom, StringComparison.Ordinal);
                if (colonIdx < 0) break;

                string tail = msg[(colonIdx + 2)..].TrimStart();
                if (LooksLikeRootedPath(tail))
                {
                    string prefix = msg[..colonIdx];

                    // 4a. リンク切れ: 行末までがコピー元ファイルパス
                    if (ContainsAny(prefix, "リンク先のファイルが見つかりません", "link target file was not found"))
                    {
                        scope = BackupErrorScope.SourceFile;
                        folder = ExtractParentFolder(tail);
                        return folder != null;
                    }

                    // 4b. ミラー削除中止: 行末までがコピー元フォルダパス
                    if (ContainsAny(prefix, "ミラー削除を中止", "Mirror deletion cancelled"))
                    {
                        scope = BackupErrorScope.Task;
                        folder = NormalizeFolderPath(tail);
                        return folder != null;
                    }

                    // 4c. 前の版への移動失敗: "{dstPath} - {ex.Message}"
                    if (ContainsAny(prefix, "前の版に移せませんでした", "to the previous versions"))
                    {
                        scope = BackupErrorScope.DestinationItem;
                        folder = ExtractParentFolder(StripTrailingDashReason(tail));
                        return folder != null;
                    }

                    // 4d. 同名のファイル/フォルダ競合: 行末までがコピー先パス
                    if (ContainsAny(prefix, "同じ名前のフォルダ", "同じ名前のファイル", "with the same name"))
                    {
                        scope = BackupErrorScope.DestinationItem;
                        folder = ExtractParentFolder(tail);
                        return folder != null;
                    }

                    // 4e. ディスク容量不足: "{dst}（空き ...）" / "{dst} (free ...)"
                    if (ContainsAny(prefix, "ディスク容量不足", "not enough disk space"))
                    {
                        scope = BackupErrorScope.Task;
                        folder = NormalizeFolderPath(StripTrailingDiskSpaceSuffix(tail));
                        return folder != null;
                    }

                    // 4f. 危険な設定エラー（FindConfigErrors）
                    if (ContainsAny(prefix,
                        "コピー先がコピー元の配下", "destination is inside the source",
                        "コピー元とコピー先が重なっています", "source and destination overlap",
                        "パスが不正です", "Invalid path"))
                    {
                        int sep = tail.IndexOf(" → ", StringComparison.Ordinal);
                        string token = sep > 0 ? tail[..sep] : tail;
                        scope = BackupErrorScope.Task;
                        folder = NormalizeFolderPath(token);
                        return folder != null;
                    }

                    if (ContainsAny(prefix, "コピー先がシステムドライブ直下", "root of the system drive"))
                    {
                        scope = BackupErrorScope.Task;
                        folder = NormalizeFolderPath(tail);
                        return folder != null;
                    }

                    if (ContainsAny(prefix, "コピー先がシステムの保護領域", "protected system location"))
                    {
                        scope = BackupErrorScope.Task;
                        folder = NormalizeFolderPath(StripTrailingParenthesizedRootedPath(tail));
                        return folder != null;
                    }

                    // 4g. その他の "メッセージ: パス" 形式（Windows パスに出現し得ない区切りだけを外し、括弧やハイフンは壊さない）
                    string genericToken = StripPathIllegalTrailingDelimiter(tail);
                    bool isDirectoryMessage = ContainsAny(prefix, "コピー元が", "コピー先が", "destination is", "source is");
                    scope = isDirectoryMessage ? BackupErrorScope.Task : BackupErrorScope.Unknown;
                    folder = isDirectoryMessage ? NormalizeFolderPath(genericToken) : ExtractParentFolder(genericToken);
                    return folder != null;
                }

                searchFrom = colonIdx + 2;
            }

            // 5. サマリー行の形式（"  C:\Program Files (x86)\App: 10 件" / "  C:\Program Files (x86)\App: 10"）
            //    またはフォルダパス単体の選択。末尾の ": 件数"（パスに使えない ": " 以降）だけを外す
            if (LooksLikeRootedPath(msg))
            {
                string token = StripPathIllegalTrailingDelimiter(msg);
                scope = BackupErrorScope.Unknown;
                folder = NormalizeFolderPath(token);
                return folder != null;
            }

            return false;
        }

        private static bool TryStripPrefix(string text, string prefix, out string rest)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                rest = text[prefix.Length..].TrimStart();
                return true;
            }
            rest = "";
            return false;
        }

        /// <summary>容量不足メッセージ末尾の「（空き …）」／「 (free …)」だけを外す</summary>
        private static string StripTrailingDiskSpaceSuffix(string tail)
        {
            string trimmed = tail.TrimEnd();
            if (trimmed.EndsWith('）'))
            {
                int idx = trimmed.LastIndexOf("（空き ", StringComparison.Ordinal);
                if (idx > 0) return CleanPathToken(trimmed[..idx]);
            }
            if (trimmed.EndsWith(')'))
            {
                int idx = trimmed.LastIndexOf(" (free ", StringComparison.OrdinalIgnoreCase);
                if (idx > 0) return CleanPathToken(trimmed[..idx]);
            }
            return CleanPathToken(trimmed);
        }

        /// <summary>システムの保護領域エラー末尾の「（C:\Windows）」／「 (C:\Windows)」だけを外す</summary>
        private static string StripTrailingParenthesizedRootedPath(string tail)
        {
            string trimmed = tail.TrimEnd();
            if (trimmed.EndsWith('）'))
            {
                int idx = trimmed.LastIndexOf('（');
                if (idx > 0 && LooksLikeRootedPath(trimmed[(idx + 1)..^1]))
                    return CleanPathToken(trimmed[..idx]);
            }
            if (trimmed.EndsWith(')'))
            {
                int idx = trimmed.LastIndexOf(" (", StringComparison.Ordinal);
                if (idx > 0 && LooksLikeRootedPath(trimmed[(idx + 2)..^1]))
                    return CleanPathToken(trimmed[..idx]);
            }
            return CleanPathToken(trimmed);
        }

        /// <summary>"{path} - {ex.Message}" 形式から末尾の " - 理由" だけを外す</summary>
        private static string StripTrailingDashReason(string tail)
        {
            // ex.Message 内にパスが引用符付きで含まれる場合（例: 'E:\Backup - 2026\Docs\item' や '\\nas\share\a - b'）に
            // その中の " - " を拾わないよう、パスに使えない文字または引用符付き UNC より前の最後の " - " を探す
            int searchLimit = tail.Length;
            int startAfterRoot = tail.Length >= 3 && tail[1] == ':' ? 2 : 0;
            for (int i = startAfterRoot; i < tail.Length; i++)
            {
                char c = tail[i];
                if (c is '"' or '<' or '>' or '|' or ':')
                {
                    searchLimit = i;
                    break;
                }
                if (c == '\'' && i + 2 < tail.Length && tail[i + 1] == '\\' && tail[i + 2] == '\\')
                {
                    searchLimit = i;
                    break;
                }
            }

            if (searchLimit > 0)
            {
                int idx = tail.LastIndexOf(" - ", searchLimit - 1, StringComparison.Ordinal);
                if (idx > 0)
                    return CleanPathToken(tail[..idx]);
            }

            int fallback = tail.IndexOf(" - ", StringComparison.Ordinal);
            return fallback > 0 ? CleanPathToken(tail[..fallback]) : CleanPathToken(tail);
        }

        /// <summary>Windows のパスに現れない区切り（": "・" -> "・" → "）だけを取り除く</summary>
        private static string StripPathIllegalTrailingDelimiter(string tail)
        {
            int end = tail.Length;
            int minIdx = tail.Length >= 2 && tail[1] == ':' ? 2 : 0;
            foreach (var sep in new[] { " -> ", " → ", ": " })
            {
                int i = tail.IndexOf(sep, minIdx, StringComparison.Ordinal);
                if (i > 0 && i < end) end = i;
            }
            return CleanPathToken(tail[..end]);
        }

        private static string CleanPathToken(string raw)
        {
            string s = raw.Trim().Trim('"', '\'');
            if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                s = @"\\" + s[8..];
            else if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
                s = s[4..];
            return s.Replace('/', '\\');
        }

        private static bool LooksLikeRootedPath(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string t = CleanPathToken(s);
            if (t.Length >= 3 && IsAsciiLetter(t[0]) && t[1] == ':' && t[2] == '\\')
                return true;
            if (t.StartsWith(@"\\", StringComparison.Ordinal) && t.Length >= 5)
            {
                int second = t.IndexOf('\\', 2);
                if (second > 2 && second < t.Length - 1) return true;
            }
            return false;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        /// <summary>文字列ベースで親フォルダを返す（不正文字を含むパスでも例外を出さない）</summary>
        public static string? ExtractParentFolder(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string p = CleanPathToken(rawPath);
            if (!LooksLikeRootedPath(p)) return null;

            // 末尾が \ ならフォルダそのものとして正規化する
            if (p.EndsWith('\\'))
                return NormalizeFolderPath(p);

            // ドライブパス: X:\...
            if (p.Length >= 3 && IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\')
            {
                int last = p.LastIndexOf('\\');
                if (last <= 2) return p[..3];
                return NormalizeFolderPath(p[..last]);
            }

            // UNC パス: \\server\share\...
            if (p.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int serverEnd = p.IndexOf('\\', 2);
                if (serverEnd < 0) return null;
                int shareEnd = p.IndexOf('\\', serverEnd + 1);
                if (shareEnd < 0) return p; // \\server\share のみ
                int last = p.LastIndexOf('\\');
                if (last <= shareEnd) return p[..shareEnd];
                return NormalizeFolderPath(p[..last]);
            }

            return null;
        }

        /// <summary>フォルダパスを正規化する（末尾の \ はドライブ直下のみ残す。無効なら null）</summary>
        public static string? NormalizeFolderPath(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return null;
            string p = CleanPathToken(rawPath);
            if (!LooksLikeRootedPath(p)) return null;
            if (IgnoreConfig.IsPattern(p)) return null;

            // 連続する末尾の \ を整理
            if (p.Length >= 3 && IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\')
            {
                string trimmed = p.TrimEnd('\\');
                return trimmed.Length == 2 ? trimmed + "\\" : trimmed;
            }

            if (p.StartsWith(@"\\", StringComparison.Ordinal))
            {
                string trimmed = p.TrimEnd('\\');
                int serverEnd = trimmed.IndexOf('\\', 2);
                if (serverEnd <= 2 || serverEnd >= trimmed.Length - 1) return null;
                return trimmed;
            }

            return null;
        }

        // ================= 除外設定への追加判定 =================

        /// <summary>
        /// 指定したフォルダを除外設定に追加できるか判定する純粋関数。
        /// - コピー元フォルダ自体またはその上位フォルダなら追加を拒否する（ドライブ文字と UNC の両方で比較）
        /// - 既に完全一致・親フォルダ・フォルダ名ルールで除外済みなら二重追加しない（ドライブ文字と UNC の両方で比較）
        /// </summary>
        public static ExclusionAddResult EvaluateFolderExclusion(
            IEnumerable<string>? existingPaths,
            IEnumerable<string>? existingFolderNames,
            string? candidateFolder,
            IEnumerable<string>? backupSources = null)
        {
            string? normalized = NormalizeFolderPath(candidateFolder);
            if (normalized == null)
                return new ExclusionAddResult(ExclusionAddStatus.InvalidPath, "");

            var candidateVariants = ExpandComparablePaths(normalized);
            var expandedSources = BuildExpandedSourceList(backupSources);

            if (expandedSources.Count > 0 &&
                ContainsAnyBackupSource(candidateVariants, expandedSources, out string? matchedSource))
            {
                return new ExclusionAddResult(ExclusionAddStatus.ContainsBackupSource, normalized, matchedSource);
            }

            if (existingPaths != null)
            {
                string? parentMatch = null;
                foreach (var raw in existingPaths)
                {
                    var existingVariants = ExpandComparablePaths(raw);
                    if (existingVariants.Count == 0) continue;

                    if (AreSameLocation(candidateVariants, existingVariants))
                        return new ExclusionAddResult(ExclusionAddStatus.AlreadyExcludedExact, normalized, raw);

                    if (parentMatch == null && IsStrictlyInsideLocation(candidateVariants, existingVariants))
                        parentMatch = raw;
                }

                if (parentMatch != null)
                    return new ExclusionAddResult(ExclusionAddStatus.AlreadyExcludedByParent, normalized, parentMatch);
            }

            if (existingFolderNames != null)
            {
                var nameSet = new HashSet<string>(
                    existingFolderNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim().Trim('\\', '/')),
                    StringComparer.OrdinalIgnoreCase);

                if (nameSet.Count > 0)
                {
                    // エンジンはコピー元自身の名前・上位フォルダ名をフォルダ名ルールで除外しない。
                    // コピー元の配下にあることが分かっている場合は、最も深いコピー元より下の階層だけを照合する
                    foreach (var segment in GetEffectiveFolderSegmentsForNameRule(normalized, candidateVariants, expandedSources))
                    {
                        if (nameSet.TryGetValue(segment, out var matched))
                            return new ExclusionAddResult(ExclusionAddStatus.AlreadyExcludedByFolderName, normalized, matched);
                    }
                }
            }

            return new ExclusionAddResult(ExclusionAddStatus.Added, normalized);
        }

        /// <summary>
        /// 除外パス一覧にフォルダを追加する（コピー元自体・上位フォルダ・既に除外済み・不正パスなら変更せず結果を返す）。
        /// </summary>
        public static ExclusionAddResult TryAddExcludedFolder(
            ICollection<string> existingPaths,
            IEnumerable<string>? existingFolderNames,
            string? candidateFolder,
            IEnumerable<string>? backupSources = null)
        {
            var result = EvaluateFolderExclusion(existingPaths, existingFolderNames, candidateFolder, backupSources);
            if (result.Added)
                existingPaths.Add(result.NormalizedPath);
            return result;
        }

        private static List<(string Raw, List<string> Variants)> BuildExpandedSourceList(IEnumerable<string>? backupSources)
        {
            var result = new List<(string Raw, List<string> Variants)>();
            if (backupSources == null) return result;
            foreach (var raw in backupSources)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var variants = ExpandComparablePaths(raw);
                if (variants.Count > 0)
                    result.Add((raw.Trim(), variants));
            }
            return result;
        }

        /// <summary>ドライブ文字と UNC パスの両方で比較できるよう、ありうる正規化済みパス一覧を返す</summary>
        private static List<string> ExpandComparablePaths(string? rawPath)
        {
            string? normalized = NormalizeFolderPath(rawPath);
            if (normalized == null) return new List<string>();

            var list = new List<string> { normalized };
            try
            {
                foreach (var p in NetworkPaths.PossiblePaths(normalized))
                {
                    string? n = NormalizeFolderPath(p);
                    if (n != null && !list.Contains(n, StringComparer.OrdinalIgnoreCase))
                        list.Add(n);
                }
            }
            catch
            {
                // ネットワークドライブの解決に失敗しても正規化済みパスのみで比較を続ける
            }
            return list;
        }

        private static bool AreSameLocation(IReadOnlyList<string> left, IReadOnlyList<string> right)
        {
            foreach (var a in left)
                foreach (var b in right)
                    if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                        return true;
            return false;
        }

        private static bool IsStrictlyInsideLocation(IReadOnlyList<string> candidate, IReadOnlyList<string> parent)
        {
            foreach (var c in candidate)
                foreach (var p in parent)
                    if (IsInsideFolder(c, p))
                        return true;
            return false;
        }

        private static bool ContainsAnyBackupSource(
            IReadOnlyList<string> candidateVariants,
            IReadOnlyList<(string Raw, List<string> Variants)> expandedSources,
            out string? matchedSource)
        {
            foreach (var (raw, sourceVariants) in expandedSources)
            {
                // 候補がコピー元と同一、またはコピー元が候補の配下（＝候補がコピー元の上位）
                if (AreSameLocation(candidateVariants, sourceVariants) ||
                    IsStrictlyInsideLocation(sourceVariants, candidateVariants))
                {
                    matchedSource = raw;
                    return true;
                }
            }
            matchedSource = null;
            return false;
        }

        private static bool IsStrictlyInsideAnyBackupSource(
            IReadOnlyList<string> candidateVariants,
            IReadOnlyList<(string Raw, List<string> Variants)> expandedSources)
        {
            foreach (var (_, sourceVariants) in expandedSources)
            {
                if (IsStrictlyInsideLocation(candidateVariants, sourceVariants))
                    return true;
            }
            return false;
        }

        private static IEnumerable<string> GetEffectiveFolderSegmentsForNameRule(
            string normalizedCandidate,
            IReadOnlyList<string> candidateVariants,
            IReadOnlyList<(string Raw, List<string> Variants)> expandedSources)
        {
            string? bestCandidate = null;
            string? bestSource = null;
            int bestSourceLen = -1;

            foreach (var (_, sourceVariants) in expandedSources)
            {
                foreach (var c in candidateVariants)
                {
                    foreach (var s in sourceVariants)
                    {
                        if (IsInsideFolder(c, s) && s.Length > bestSourceLen)
                        {
                            bestSourceLen = s.Length;
                            bestCandidate = c;
                            bestSource = s;
                        }
                    }
                }
            }

            if (bestCandidate != null && bestSource != null)
            {
                int start = bestSource.EndsWith('\\') ? bestSource.Length : bestSource.Length + 1;
                if (start >= bestCandidate.Length) return Array.Empty<string>();
                return bestCandidate[start..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            }

            return GetFolderSegments(normalizedCandidate);
        }

        /// <summary>candidate が parent の配下（同一を含まない）かどうかをパス区切り境界つきで判定する</summary>
        private static bool IsInsideFolder(string normalizedCandidate, string normalizedParent)
        {
            if (normalizedCandidate.Length <= normalizedParent.Length)
                return false;

            if (normalizedParent.EndsWith('\\'))
                return normalizedCandidate.StartsWith(normalizedParent, StringComparison.OrdinalIgnoreCase);

            return normalizedCandidate.StartsWith(normalizedParent, StringComparison.OrdinalIgnoreCase) &&
                   normalizedCandidate[normalizedParent.Length] == '\\';
        }

        private static IEnumerable<string> GetFolderSegments(string normalizedFolder)
        {
            int start = 0;
            if (normalizedFolder.Length >= 3 && IsAsciiLetter(normalizedFolder[0]) && normalizedFolder[1] == ':' && normalizedFolder[2] == '\\')
            {
                start = 3;
            }
            else if (normalizedFolder.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int serverEnd = normalizedFolder.IndexOf('\\', 2);
                if (serverEnd < 0) yield break;
                int shareEnd = normalizedFolder.IndexOf('\\', serverEnd + 1);
                if (shareEnd < 0) yield break;
                start = shareEnd + 1;
            }

            if (start >= normalizedFolder.Length) yield break;
            foreach (var part in normalizedFolder[start..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                yield return part;
        }

        private static bool ContainsAny(string text, params string[] needles)
        {
            foreach (var n in needles)
                if (text.Contains(n, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}
