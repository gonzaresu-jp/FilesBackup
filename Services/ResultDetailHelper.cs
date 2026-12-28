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
            if (result.ErrorMessages.Count >= min) return true;
            return result.Errors >= min && result.ErrorMessages.Count > 0;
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

        /// <summary>結果本文の先頭に、必要に応じてエラーサマリーを差し込んだ表示文字列を組み立てる</summary>
        public static string ComposeDisplayText(string bodyText, BackupResult result, ErrorSummary? summary = null, int summaryThreshold = DefaultSummaryThreshold)
        {
            if (!ShouldShowErrorSummary(result, summaryThreshold))
                return bodyText;

            var s = summary ?? AnalyzeErrors(result.ErrorMessages, result.Errors);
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
                "接続できません", "接続が切れました", "Cannot connect", "connection lost",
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
        public static string? TryExtractFolder(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return null;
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
                        return NormalizeFolderPath(left);
                    return ExtractParentFolder(left);
                }
            }

            // 2. "{src} → {dst}: {reason}"（接続不可・アーカイブなどのタスク単位エラー）
            int uArrow = msg.IndexOf(" → ", StringComparison.Ordinal);
            if (uArrow > 0)
            {
                string left = CleanPathToken(msg[..uArrow]);
                if (LooksLikeRootedPath(left))
                    return NormalizeFolderPath(left);
            }

            // 3. "削除失敗 {file}: {reason}" / "Delete failed {file}: {reason}"
            if (TryStripPrefix(msg, "削除失敗 ", out string rest) ||
                TryStripPrefix(msg, "Delete failed ", out rest))
            {
                int colon = rest.IndexOf(": ", StringComparison.Ordinal);
                string token = CleanPathToken(colon >= 0 ? rest[..colon] : rest);
                if (LooksLikeRootedPath(token))
                    return ExtractParentFolder(token);
            }

            // 4. "メッセージ: {path}" または "メッセージ: {path} - {reason}"（複数 ": " がある場合も順に探す）
            int searchFrom = 0;
            while (searchFrom < msg.Length)
            {
                int colonIdx = msg.IndexOf(": ", searchFrom, StringComparison.Ordinal);
                if (colonIdx < 0) break;

                string tail = msg[(colonIdx + 2)..].TrimStart();
                if (LooksLikeRootedPath(tail))
                {
                    string token = TrimTrailingReason(tail);
                    string prefix = msg[..colonIdx];
                    bool isDirectoryMessage = ContainsAny(prefix,
                        "ディスク容量不足", "not enough disk space",
                        "ミラー削除を中止", "Mirror deletion cancelled",
                        "コピー元が", "コピー先が", "destination is");
                    return isDirectoryMessage ? NormalizeFolderPath(token) : ExtractParentFolder(token);
                }

                searchFrom = colonIdx + 2;
            }

            // 5. サマリー行の形式（"　C:\path: 10 件" など、ダイアログ内のテキスト選択からの抽出にも対応）
            if (LooksLikeRootedPath(msg))
            {
                string token = TrimTrailingReason(msg);
                return NormalizeFolderPath(token);
            }

            return null;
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

        private static string TrimTrailingReason(string tail)
        {
            int end = tail.Length;
            foreach (var sep in new[] { " - ", " → ", " -> ", ": ", "（", " (" })
            {
                int i = tail.IndexOf(sep, StringComparison.Ordinal);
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
        private static string? ExtractParentFolder(string rawPath)
        {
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
        /// 既に完全一致・親フォルダ・フォルダ名ルールで除外済みなら二重追加しない。
        /// </summary>
        public static ExclusionAddResult EvaluateFolderExclusion(
            IEnumerable<string>? existingPaths,
            IEnumerable<string>? existingFolderNames,
            string? candidateFolder)
        {
            string? normalized = NormalizeFolderPath(candidateFolder);
            if (normalized == null)
                return new ExclusionAddResult(ExclusionAddStatus.InvalidPath, "");

            if (existingPaths != null)
            {
                string? parentMatch = null;
                foreach (var raw in existingPaths)
                {
                    string? existing = NormalizeFolderPath(raw);
                    if (existing == null) continue;

                    if (string.Equals(normalized, existing, StringComparison.OrdinalIgnoreCase))
                        return new ExclusionAddResult(ExclusionAddStatus.AlreadyExcludedExact, normalized, raw);

                    if (parentMatch == null && IsInsideFolder(normalized, existing))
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
                    foreach (var segment in GetFolderSegments(normalized))
                    {
                        if (nameSet.TryGetValue(segment, out var matched))
                            return new ExclusionAddResult(ExclusionAddStatus.AlreadyExcludedByFolderName, normalized, matched);
                    }
                }
            }

            return new ExclusionAddResult(ExclusionAddStatus.Added, normalized);
        }

        /// <summary>
        /// 除外パス一覧にフォルダを追加する（既に除外済み・不正パスなら変更せず false 相当のステータスを返す）。
        /// </summary>
        public static ExclusionAddResult TryAddExcludedFolder(
            ICollection<string> existingPaths,
            IEnumerable<string>? existingFolderNames,
            string? candidateFolder)
        {
            var result = EvaluateFolderExclusion(existingPaths, existingFolderNames, candidateFolder);
            if (result.Added)
                existingPaths.Add(result.NormalizedPath);
            return result;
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
