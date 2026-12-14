namespace FilesBackup.Models
{
    /// <summary>
    /// 失敗の通知の設定（alert_config.json）。パスワードを含むため、設定のエクスポートには含めない。
    /// </summary>
    public class AlertConfig
    {
        /// <summary>バックアップが失敗・延期したときに、Windows の通知を出してトレイのアイコンを警告表示にする</summary>
        public bool NotifyOnFailure { get; set; } = true;

        /// <summary>最後に成功してからこの日数がたったら知らせる（0 は知らせない）</summary>
        public int StaleAfterDays { get; set; } = 3;

        /// <summary>個別のファイルのエラー（使用中・名前が使えないなど）がある回も、失敗として知らせる</summary>
        public bool AlertOnFileErrors { get; set; } = false;

        /// <summary>メールでも知らせる</summary>
        public bool EmailEnabled { get; set; } = false;
        public string SmtpHost { get; set; } = "";
        public int SmtpPort { get; set; } = 587;
        public bool SmtpUseSsl { get; set; } = true;
        public string SmtpUser { get; set; } = "";

        /// <summary>SMTP のパスワード（Windows の DPAPI で暗号化した文字列）</summary>
        public string SmtpPasswordProtected { get; set; } = "";
        public string MailFrom { get; set; } = "";
        public string MailTo { get; set; } = "";
    }

    /// <summary>通知済みの状態（同じ失敗を何度も知らせないため）。ログのフォルダに保存する</summary>
    public class AlertState
    {
        /// <summary>知らせた失敗の回（履歴の日時）</summary>
        public DateTime? LastAlertedRun { get; set; }

        /// <summary>「しばらく成功していない」を最後に知らせた日</summary>
        public DateTime? LastStaleAlert { get; set; }
    }
}
