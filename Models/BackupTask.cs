using System.Text.Json.Serialization;

namespace FilesBackup.Models
{
    public class BackupTask
    {
        /// <summary>
        /// この設定の識別子。スケジュールが対象の設定を指すのに使う（以前の版の設定では null。読み込むときに
        /// <see cref="FilesBackup.Services.BackupTaskIds.Ensure"/> で補う）
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Id { get; set; }

        public string Source { get; set; } = "";
        public string Destination { get; set; } = "";

        // 新しく追加：バックアップ実行時刻（24時間形式）
        public TimeSpan? ScheduledTime { get; set; }

        /// <summary>このコピー元を、暗号化 ZIP でも定期的に保存する（設定の「暗号化アーカイブ」）</summary>
        public bool Archive { get; set; }

        /// <summary>この設定を実行するか（false のときは全体実行・事前チェック・自動実行でスキップ）</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>この設定のミラーモード個別上書き（null なら全体設定を継承）</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? MirrorMode { get; set; }

        /// <summary>この設定の世代管理（前の版を残す）個別上書き（null なら全体設定を継承）</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? KeepVersions { get; set; }

        /// <summary>この設定の世代保持日数の個別上書き（null なら全体設定を継承）</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? VersionRetentionDays { get; set; }

        /// <summary>この設定の世代容量上限（バイト、0 は上限なし）の個別上書き（null なら全体設定を継承）</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? MaxVersionBytes { get; set; }

        /// <summary>この設定のハッシュ比較の個別上書き（null なら全体設定を継承）</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? CompareByHash { get; set; }

        /// <summary>
        /// 同じ内容の複製を作る。項目を増やしたときに保存処理で取りこぼさないよう、
        /// 個別に代入せず MemberwiseClone で全項目を引き継ぐ（以前は Source と Destination しか複製せず、Archive が毎回消えていた）
        /// </summary>
        public BackupTask Clone() => (BackupTask)MemberwiseClone();
    }
}
