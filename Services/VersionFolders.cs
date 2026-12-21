using System.Globalization;
using System.Text.RegularExpressions;

namespace FilesBackup.Services
{
    public enum VersionFolderKind
    {
        /// <summary>世代フォルダの名前ではない（通常のフォルダ。削除も復元一覧への表示もしない）</summary>
        NotVersionFolder,
        /// <summary>現在の西暦の日時フォルダ（保持期間を過ぎたら削除してよい）</summary>
        Standard,
        /// <summary>西暦以外の暦で作られた可能性がある旧形式の日時フォルダ（削除しない）</summary>
        Legacy,
        /// <summary>日時として解釈できるが、西暦以外の暦や異常な日時・フォルダの更新日時と合わないもの（削除しない）</summary>
        Ambiguous,
    }

    public sealed record VersionFolderInfo(string Name, VersionFolderKind Kind, DateTime? Timestamp, string? Detail = null);

    /// <summary>
    /// .FilesBackup-versions の直下にある世代フォルダの名前を判定する。
    /// 以前の版は文化依存の書式で日時を付けていたため、和暦・民国暦・仏暦などでは西暦以外の年になった。
    /// 名前だけでは暦や元号を安全に特定できないことがあるので、曖昧なものは削除対象にしない。
    /// </summary>
    public static class VersionFolders
    {
        public const string StampFormat = "yyyy-MM-dd_HHmmss";
        private const double MaxClockMismatchDays = 200 * 365.25;

        private static readonly Regex StandardPattern = new(
            @"^[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{6}\z",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // 2〜3 桁の年は現在の書式（4 桁の西暦）では作られない。和暦（例: 08-...）や民国暦（例: 115-...）の可能性がある
        private static readonly Regex LegacyPattern = new(
            @"^(?<year>[0-9]{2,3})-(?<month>[0-9]{2})-(?<day>[0-9]{2})_(?<hour>[0-9]{2})(?<minute>[0-9]{2})(?<second>[0-9]{2})\z",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // ヘブライ暦では年・月・日がヘブライ文字になる（例: תשפ״ז-ד׳-ח׳_140000）。記号は ASCII の ' " にもなる
        private static readonly Regex HebrewLegacyPattern = new(
            @"^(?<year>[\u05D0-\u05EA][\u05D0-\u05EA\u05F3\u05F4'""]{0,7})-(?<month>[\u05D0-\u05EA][\u05D0-\u05EA\u05F3\u05F4'""]{0,3})-(?<day>[\u05D0-\u05EA][\u05D0-\u05EA\u05F3\u05F4'""]{0,3})_(?<hour>[0-9]{2})(?<minute>[0-9]{2})(?<second>[0-9]{2})\z",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static string Format(DateTime when) =>
            when.ToString(StampFormat, CultureInfo.InvariantCulture);

        /// <summary>
        /// フォルダ名を判定する。directoryTime にはそのフォルダの更新日時（ローカル時刻）を渡す。
        /// 名前の日付と大きく食い違う場合（西暦以外の暦を西暦として読んだ場合など）は曖昧として扱う。
        /// </summary>
        public static VersionFolderInfo Classify(string name, DateTime now, DateTime? directoryTime = null)
        {
            if (string.IsNullOrEmpty(name))
                return new VersionFolderInfo(name ?? "", VersionFolderKind.NotVersionFolder, null);

            if (StandardPattern.IsMatch(name) &&
                DateTime.TryParseExact(name, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
            {
                // 未来の日付は、仏暦（西暦 + 543）やヘブライ暦などを西暦として読んだ可能性がある。削除しない
                if (when > now.AddDays(1))
                    return new VersionFolderInfo(name, VersionFolderKind.Ambiguous, null, "future");

                // 1900 年より前や 200 年以上前の日付はこのアプリの世代フォルダではありえない。
                // 和暦の 0008 年や、ヒジュラ暦 1448 年（西暦 1448 年と読める）・ペルシャ暦 1405 年などを削除対象にしない
                if (when.Year < 1900 || when < now.AddDays(-MaxClockMismatchDays))
                    return new VersionFolderInfo(name, VersionFolderKind.Ambiguous, null, "too-old");

                // フォルダの実際の更新日時と何百年も離れているものも、西暦以外の暦として作られた可能性があるため削除しない
                if (directoryTime is { } actual && IsUsableFileTime(actual) &&
                    Math.Abs((actual - when).TotalDays) > MaxClockMismatchDays)
                    return new VersionFolderInfo(name, VersionFolderKind.Ambiguous, null, "timestamp-mismatch");

                return new VersionFolderInfo(name, VersionFolderKind.Standard, when);
            }

            var match = LegacyPattern.Match(name);
            if (match.Success && TryParseLegacyTime(match, out int hour, out int minute, out int second) &&
                int.TryParse(match.Groups["month"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int month) &&
                int.TryParse(match.Groups["day"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int day) &&
                month is >= 1 and <= 12 && day is >= 1 and <= 31 &&
                hour is >= 0 and <= 23 && minute is >= 0 and <= 59 && second is >= 0 and <= 59)
            {
                return new VersionFolderInfo(name, VersionFolderKind.Legacy, null, "legacy");
            }

            var hebrew = HebrewLegacyPattern.Match(name);
            if (hebrew.Success && TryParseLegacyTime(hebrew, out int hh, out int mm, out int ss) &&
                hh is >= 0 and <= 23 && mm is >= 0 and <= 59 && ss is >= 0 and <= 59)
            {
                return new VersionFolderInfo(name, VersionFolderKind.Legacy, null, "legacy");
            }

            return new VersionFolderInfo(name, VersionFolderKind.NotVersionFolder, null);
        }

        private static bool TryParseLegacyTime(Match match, out int hour, out int minute, out int second)
        {
            hour = minute = second = 0;
            return int.TryParse(match.Groups["hour"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out hour) &&
                   int.TryParse(match.Groups["minute"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minute) &&
                   int.TryParse(match.Groups["second"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out second);
        }

        private static bool IsUsableFileTime(DateTime time) =>
            time.Year is >= 1601 and <= 9998;
    }
}
