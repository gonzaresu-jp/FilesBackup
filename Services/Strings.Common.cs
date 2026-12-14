namespace FilesBackup.Services
{
    // 英語の対応表：複数のファイルで使う文言（履歴の状態など）
    public static partial class L
    {
        static partial void RegisterCommon(Dictionary<string, string> d)
        {
            // 履歴の状態（保存は日本語のまま。表示するときに訳す）
            d["完了"] = "Completed";
            d["完了（エラーあり）"] = "Completed (with errors)";
            d["スキップ"] = "Skipped";
            d["中止"] = "Cancelled";
            d["エラー"] = "Error";
            d["延期"] = "Postponed";
            d["容量不足"] = "Not enough space";
            d["自動"] = "Auto";
            d["手動"] = "Manual";

            // ファイルごとに訳が分かれた文言をそろえる（この表は最後に登録するので、ここが優先される）
            d["最高特権"] = "Highest";
            d["標準権限"] = "Standard";
            d["保護とネットワーク"] = "Protection and network";
            d["フォルダを選択"] = "Browse";
            d["バックアップまたはアップデートの実行中は表示を切り替えられません。"] = "You can't change this while a backup or update is running.";
        }
    }
}
