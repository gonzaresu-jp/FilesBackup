namespace FilesBackup.Models
{
    /// <summary>アプリ自体の設定（app_settings.json）。ユーザーごとに保存する（管理者運用モードでも共通化しない）</summary>
    public class AppSettings
    {
        /// <summary>Windows のサインイン時に起動して、タスクトレイに常駐する</summary>
        public bool StartWithWindows { get; set; } = true;

        /// <summary>表示する言語："auto"（Windows の表示言語に合わせる）・"ja"・"en"</summary>
        public string Language { get; set; } = "auto";
    }
}
