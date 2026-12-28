namespace FilesBackup.Models
{
    public class BackupTask
    {
        public string Source { get; set; } = "";
        public string Destination { get; set; } = "";

        // 新しく追加：バックアップ実行時刻（24時間形式）
        public TimeSpan? ScheduledTime { get; set; }

        /// <summary>このコピー元を、暗号化 ZIP でも定期的に保存する（設定の「暗号化アーカイブ」）</summary>
        public bool Archive { get; set; }

        /// <summary>この設定を実行するか（false のときは全体実行・事前チェック・自動実行でスキップ）</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// 同じ内容の複製を作る。項目を増やしたときに保存処理で取りこぼさないよう、
        /// 個別に代入せず MemberwiseClone で全項目を引き継ぐ（以前は Source と Destination しか複製せず、Archive が毎回消えていた）
        /// </summary>
        public BackupTask Clone() => (BackupTask)MemberwiseClone();
    }
}
