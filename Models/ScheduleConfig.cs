using System.Text.Json.Serialization;
using FilesBackup.Services;

namespace FilesBackup.Models
{
    /// <summary>
    /// スケジュール設定（schedule_config.json）。
    /// 実行のタイミングと対象は <see cref="Schedules"/>（複数）が持ち、実行の条件（権限・電源・通知）は全スケジュールで共通。
    /// 直下の <see cref="Frequency"/>・<see cref="Time"/>・<see cref="DaysOfWeek"/> は、スケジュールが1つだけだった以前の版の形式。
    /// 読み込むときに Schedules が無ければここから移行し、保存するときは1つ目のスケジュールを書いておく（以前の版でも読めるように）
    /// </summary>
    public class ScheduleConfig
    {
        /// <summary>実行頻度：毎日・毎週・毎月・起動時（以前の版の形式。1つ目のスケジュールの控え）</summary>
        public string Frequency { get; set; } = "毎日";

        public TimeSpan Time { get; set; }

        /// <summary>毎週のときだけ使う曜日</summary>
        public List<DayOfWeek>? DaysOfWeek { get; set; }

        /// <summary>スケジュールの一覧（以前の版の設定では null。<see cref="ScheduleEntries.Of"/> で読む）</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ScheduleEntry>? Schedules { get; set; }

        /// <summary>
        /// 最高特権で実行するか。null は旧バージョンの設定（常に最高特権で登録されていた）なので true として扱う。
        /// Microsoft Store 版では値によらず標準権限で実行し、スケジュールを保存したときに false にする（読み込んだだけでは書き換えない）。
        /// </summary>
        public bool? RunWithHighestPrivileges { get; set; }

        /// <summary>AC電源に接続している時だけ実行する（タスク スケジューラの既定と同じく true）</summary>
        public bool AcPowerOnly { get; set; } = true;

        /// <summary>スリープ中ならスリープを解除して実行する</summary>
        public bool WakeToRun { get; set; } = false;

        /// <summary>アプリを開いたとき、予定の実行が行われていなければ知らせる</summary>
        public bool NotifyMissedRuns { get; set; } = true;

        /// <summary>設定の上で最高特権が指定されているか（この版で使えるかは問わない）</summary>
        [JsonIgnore]
        public bool RequestsHighest => RunWithHighestPrivileges ?? true;

        /// <summary>実際に最高特権で登録するか</summary>
        [JsonIgnore]
        public bool EffectiveHighest => AppEdition.CanRunTaskHighest && RequestsHighest;
    }

    /// <summary>1つのスケジュール（いつ・どの設定を実行するか）。Windows のタスク1つに対応する</summary>
    public class ScheduleEntry
    {
        /// <summary>タスクの名前と起動時の引数に使う識別子（英小文字と数字）。以前の版から移行したものは <see cref="ScheduleEntries.DefaultId"/></summary>
        public string Id { get; set; } = "";

        /// <summary>画面に出す名前（空なら「毎日 12:00」のような内容を出す）</summary>
        public string Name { get; set; } = "";

        /// <summary>有効か（無効なスケジュールはタスクに登録しない）</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>実行頻度：毎日・毎週・毎月・起動時（サインイン時の意味）</summary>
        public string Frequency { get; set; } = ScheduleEntries.Daily;

        /// <summary>実行する時刻（1日に何回でも。起動時では使わない）</summary>
        public List<TimeSpan> Times { get; set; } = new();

        /// <summary>毎週のときだけ使う曜日</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<DayOfWeek>? DaysOfWeek { get; set; }

        /// <summary>毎月のときだけ使う日（1～31。その日が無い月には実行しない）</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<int>? DaysOfMonth { get; set; }

        /// <summary>毎月のとき、月の最後の日にも実行する</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool LastDayOfMonth { get; set; }

        /// <summary>
        /// 対象のバックアップ設定（<see cref="BackupTask.Id"/>）。null はすべての設定（後から追加した設定も含む。以前の版と同じ）
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? TaskIds { get; set; }
    }
}
