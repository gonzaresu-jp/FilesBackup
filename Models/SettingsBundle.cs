namespace FilesBackup.Models
{
    /// <summary>
    /// 設定のインポート/エクスポート用ファイルの形式（JSON）。
    /// スキーマは README の「設定のインポート/エクスポート」に記載。
    /// </summary>
    public class SettingsBundle
    {
        /// <summary>読み込める形式のバージョン。2 は、複数・毎月・複数時刻・対象を選んだスケジュールを含むもの</summary>
        public const int CurrentSchemaVersion = 2;

        /// <summary>以前の版でも読み込める形式のバージョン（スケジュールが以前の版の形式で表せるとき）</summary>
        public const int LegacySchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public DateTime ExportedAt { get; set; } = DateTime.Now;
        public string AppVersion { get; set; } = "";

        public List<BackupTask> Tasks { get; set; } = new();
        public IgnoreConfig Ignore { get; set; } = new();
        public ScheduleConfig? Schedule { get; set; }
        public BackupOptions Options { get; set; } = new();
    }
}
