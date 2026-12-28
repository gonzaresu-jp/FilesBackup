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
            d["スキップ（無効）"] = "Skipped (disabled)";
            d["中止"] = "Cancelled";
            d["エラー"] = "Error";
            d["延期"] = "Postponed";
            d["容量不足"] = "Not enough space";
            d["自動"] = "Auto";
            d["手動"] = "Manual";

            // Microsoft Store 版
            d["Microsoft Store"] = "Microsoft Store";
            d["新しいバージョンは Microsoft Store から自動で配信されます"] = "New versions are delivered automatically through the Microsoft Store";
            d["Microsoft Store アプリの「ライブラリ」で、更新を今すぐ確認することもできます。"] = "You can also check for updates right away under Library in the Microsoft Store app.";
            d["Microsoft Store で開く"] = "Open in Microsoft Store";
            d["Microsoft Store を開けませんでした"] = "Couldn't open the Microsoft Store";
            d["Windows の設定で自動起動がオフになっています。「設定」→「アプリ」→「スタートアップ」で FilesBackup をオンにしてください。"] = "Startup is turned off in Windows settings. Turn on FilesBackup in Settings > Apps > Startup.";
            d["以前の版の設定と履歴を引き継ぎました: {0} → {1}"] = "Imported settings and history from the previous version: {0} → {1}";
            d["以前の版の設定の引き継ぎに失敗しました"] = "Couldn't import settings from the previous version";

            // ファイルごとに訳が分かれた文言をそろえる（この表は最後に登録するので、ここが優先される）
            d["最高特権"] = "Highest";
            d["標準権限"] = "Standard";
            d["保護とネットワーク"] = "Protection and network";
            d["フォルダを選択"] = "Browse";
            d["バックアップまたはアップデートの実行中は表示を切り替えられません。"] = "You can't change this while a backup or update is running.";
        }
    }
}
