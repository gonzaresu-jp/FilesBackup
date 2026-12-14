namespace FilesBackup.Models
{
    /// <summary>
    /// 暗号化アーカイブの設定（archive_config.json）。
    /// 「暗号化 ZIP でも保存」をオンにした設定のコピー元を、定期的にパスワード付きの ZIP（AES-256）にまとめる。
    /// クラウドや持ち出し用のディスクに置いても、中身を読まれないようにするため。
    /// </summary>
    public class ArchiveConfig
    {
        public bool Enabled { get; set; } = false;

        /// <summary>ZIP を作るフォルダ（OneDrive・外付けディスク・NAS など）</summary>
        public string Folder { get; set; } = "";

        /// <summary>作り直す間隔（日）</summary>
        public int IntervalDays { get; set; } = 7;

        /// <summary>残す世代数（これより古い ZIP は削除する）</summary>
        public int Keep { get; set; } = 4;

        /// <summary>ZIP のパスワード（Windows の DPAPI で暗号化した文字列）</summary>
        public string PasswordProtected { get; set; } = "";
    }
}
