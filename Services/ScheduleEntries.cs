using System.Globalization;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>スケジュールの一覧の読み方（以前の版の形式からの移行・検証・予定時刻の計算・表示）</summary>
    public static class ScheduleEntries
    {
        // 頻度の値。設定ファイルに日本語のまま保存する（以前の版と同じ）
        public const string Daily = "毎日";
        public const string Weekly = "毎週";
        public const string Monthly = "毎月";
        public const string Logon = "起動時";   // 実際はサインイン時

        /// <summary>以前の版から移行したスケジュールの識別子。タスクの名前も以前の版と同じになり、保存するとそのまま置き換わる</summary>
        public const string DefaultId = "default";

        /// <summary>1つのスケジュールに登録できる時刻の数（タスク スケジューラの上限は、タスクごとにトリガー 48 個）</summary>
        public const int MaxTimes = 24;

        private const int MaxIdLength = 32;

        /// <summary>予定をさかのぼって調べる日数。「31 日だけ」の設定は、最大で 61 日空く</summary>
        private const int LookbackDays = 62;

        /// <summary>新しいスケジュールの識別子</summary>
        public static string NewId() => Guid.NewGuid().ToString("N")[..8];

        public static bool IsValidId(string? id) =>
            id is { Length: > 0 and <= MaxIdLength } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

        /// <summary>スケジュールの一覧。以前の版の設定（Schedules が無い）なら、直下の値を1つのスケジュールとして返す</summary>
        public static IReadOnlyList<ScheduleEntry> Of(ScheduleConfig config) =>
            config.Schedules is { Count: > 0 } list ? list : new[] { FromLegacy(config) };

        /// <summary>以前の版の設定を、同じ時刻に、すべての設定を実行するスケジュールにする</summary>
        private static ScheduleEntry FromLegacy(ScheduleConfig config) => new()
        {
            Id = DefaultId,
            Frequency = config.Frequency,
            Times = new() { config.Time },
            DaysOfWeek = config.DaysOfWeek?.ToList(),
            TaskIds = null,
        };

        /// <summary>
        /// 読み込んだ設定を、Schedules に必ず1つ以上ある形にする（以前の版からの移行）。
        /// 頻度・時刻・曜日の誤りはここでは直さない（<see cref="FindError"/> で知らせる）
        /// </summary>
        public static ScheduleConfig Normalize(ScheduleConfig config)
        {
            var list = Of(config).Where(e => e != null).ToList();
            if (list.Count == 0) list.Add(FromLegacy(config));

            // 手で書き換えて使えなくなった・重複した識別子は、読み込むたびに同じ値になるように補う
            var used = new HashSet<string>(StringComparer.Ordinal);
            var invalid = new List<ScheduleEntry>();
            foreach (var entry in list)
            {
                entry.Name = entry.Name?.Trim() ?? "";
                entry.Times = (entry.Times ?? new()).Distinct().Order().ToList();
                entry.TaskIds = entry.TaskIds?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
                if (!IsValidId(entry.Id) || !used.Add(entry.Id)) invalid.Add(entry);
            }
            int n = 1;
            foreach (var entry in invalid)
            {
                while (!used.Add("s" + n)) n++;
                entry.Id = "s" + n;
            }

            config.Schedules = list;
            return config;
        }

        /// <summary>1つ目のスケジュールを、以前の版の形式（直下の値）にも書く。以前の版に戻したときに読めるようにするため</summary>
        public static void WriteLegacyFields(ScheduleConfig config)
        {
            var first = Of(config)[0];
            config.Frequency = first.Frequency;
            config.Time = first.Times.Count > 0 ? first.Times[0] : TimeSpan.Zero;
            config.DaysOfWeek = first.Frequency == Weekly ? first.DaysOfWeek?.ToList() : null;
        }

        /// <summary>以前の版の形式だけで表せるか（1つだけ・時刻が1つ・毎月でない・すべての設定が対象）</summary>
        public static bool FitsLegacyFormat(ScheduleConfig config) =>
            Of(config) is [{ Enabled: true, TaskIds: null, Id: DefaultId } only] &&
            only.Frequency != Monthly && (only.Frequency == Logon || only.Times.Count == 1);

        /// <summary>登録・表示できないスケジュールの値か。正しければ null</summary>
        public static string? FindError(ScheduleEntry entry)
        {
            if (entry.Frequency is not (Daily or Weekly or Monthly or Logon))
                return L.F("実行頻度が正しくありません: {0}", entry.Frequency);

            foreach (var time in entry.Times)
                if (time < TimeSpan.Zero || time >= TimeSpan.FromDays(1))
                    return L.F("時刻が正しくありません: {0}", time);
            if (entry.Frequency != Logon && entry.Times.Count == 0)
                return L.T("実行する時刻がありません");
            if (entry.Times.Count > MaxTimes)
                return L.F("時刻は {0} 個までです", MaxTimes);

            var badDays = entry.DaysOfWeek?.Where(d => !Enum.IsDefined(d)).Select(d => (int)d).ToList();
            if (badDays is { Count: > 0 })
                return L.F("曜日が正しくありません: {0}", string.Join(", ", badDays));
            if (entry.Frequency == Weekly && entry.DaysOfWeek is not { Count: > 0 })
                return L.T("毎週の実行に曜日がありません");

            var badDates = entry.DaysOfMonth?.Where(d => d is < 1 or > 31).ToList();
            if (badDates is { Count: > 0 })
                return L.F("日付が正しくありません: {0}", string.Join(", ", badDates));
            if (entry.Frequency == Monthly && entry.DaysOfMonth is not { Count: > 0 } && !entry.LastDayOfMonth)
                return L.T("毎月の実行に日付がありません");

            if (entry.TaskIds is { Count: 0 })
                return L.T("対象の設定がありません");
            return null;
        }

        // ---- 予定時刻 ----

        private static bool RunsOn(ScheduleEntry entry, DateTime day) => entry.Frequency switch
        {
            Daily => true,
            Weekly => entry.DaysOfWeek?.Contains(day.DayOfWeek) == true,
            Monthly => entry.DaysOfMonth?.Contains(day.Day) == true ||
                       entry.LastDayOfMonth && day.Day == DateTime.DaysInMonth(day.Year, day.Month),
            _ => false,   // サインイン時は予定時刻が無い
        };

        /// <summary>now 以前で直近の予定実行時刻（サインイン時・不正な設定なら null）</summary>
        public static DateTime? LastOccurrence(ScheduleEntry entry, DateTime now)
        {
            if (entry.Times.Count == 0) return null;
            for (int back = 0; back <= LookbackDays; back++)
            {
                DateTime day = now.Date.AddDays(-back);
                if (!RunsOn(entry, day)) continue;
                foreach (var time in entry.Times.OrderDescending())
                    if (day + time <= now) return day + time;
            }
            return null;
        }

        /// <summary>予定の実行日が最大で何日空くか（毎日なら 1。予定時刻が無ければ null）</summary>
        public static int? LongestGapDays(ScheduleEntry entry)
        {
            // 4年分（うるう年を含む）を数える
            var start = new DateTime(2024, 1, 1);
            int longest = 0;
            DateTime? previous = null;
            for (int i = 0; i < 366 + 365 * 3; i++)
            {
                DateTime day = start.AddDays(i);
                if (!RunsOn(entry, day)) continue;
                if (previous is { } p) longest = Math.Max(longest, (day - p).Days);
                previous = day;
            }
            return longest > 0 ? longest : null;
        }

        // ---- 表示 ----

        /// <summary>「毎週 日・水 09:00」のような内容</summary>
        public static string Summary(ScheduleEntry entry)
        {
            string separator = L.IsEnglish ? ", " : "・";
            string times = string.Join(separator, entry.Times.Order().Select(t => t.ToString(@"hh\:mm", CultureInfo.InvariantCulture)));
            switch (entry.Frequency)
            {
                case Weekly:
                    return L.F("毎週 {0} {1}", string.Join(separator, (entry.DaysOfWeek ?? new()).Order().Select(DayName)), times);
                case Monthly:
                    var days = (entry.DaysOfMonth ?? new()).Order().Select(d => L.F("{0}日", d)).ToList();
                    if (entry.LastDayOfMonth) days.Add(L.T("月末"));
                    return L.F("毎月 {0} {1}", string.Join(separator, days), times);
                case Logon:
                    return L.T("サインイン時");
                default:
                    return L.F("毎日 {0}", times);
            }
        }

        /// <summary>画面・ログに出す名前（付けていなければ内容）</summary>
        public static string DisplayName(ScheduleEntry entry) =>
            string.IsNullOrWhiteSpace(entry.Name) ? Summary(entry) : entry.Name;

        /// <summary>設定全体の要約（有効なスケジュールが1つならその内容、複数なら件数）</summary>
        public static string Summary(ScheduleConfig config)
        {
            var enabled = Of(config).Where(e => e.Enabled).ToList();
            return enabled.Count == 1 ? Summary(enabled[0]) : L.F("スケジュール {0} 件", enabled.Count);
        }

        /// <summary>曜日の短い名前（英語では Sun・Mon …）。手で書き換えた設定などの範囲外の値は "?"</summary>
        private static string DayName(DayOfWeek d) =>
            !Enum.IsDefined(d) ? "?" :
            L.IsEnglish ? CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[(int)d] : "日月火水木金土"[(int)d].ToString();
    }
}
