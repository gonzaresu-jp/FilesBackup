using System.Diagnostics;
using System.Globalization;
using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

internal static partial class Program
{
    // ================= #73 履歴詳細・完了結果ダイアログの改善 =================

    private static void ResultDetailLogPathResolution()
    {
        string logDir = D("rd_logs");
        var date = new DateTime(2026, 4, 9, 23, 59, 59);
        string expected = Path.Combine(logDir, "backup_2026-04-09.log");

        // 1. 該当日のログが無い場合は Exists = false で例外を出さない
        var missing = ResultDetailHelper.ResolveLogForDate(logDir, date);
        Check(!missing.Exists && missing.Path == expected && missing.Date == new DateTime(2026, 4, 9),
            "該当日ログが無い場合はパスを解決しつつ Exists=false");
        string missingMsgJa = ResultDetailHelper.FormatMissingLogMessage(missing);
        Check(missingMsgJa.Contains("2026/04/09") && missingMsgJa.Contains("backup_2026-04-09.log"),
            $"ログ不在メッセージに日付とファイル名を含む（{missingMsgJa}）");

        // 2. ログファイルを作成すると Exists = true
        File.WriteAllText(expected, "[2026-04-09 10:00:00] [INFO] test");
        var found = ResultDetailHelper.ResolveLogForDate(logDir, date);
        Check(found.Exists && found.Path == expected, "該当日ログが存在すれば Exists=true");

        // 3. 存在しないフォルダや既定日時でも落とさない
        var noDir = ResultDetailHelper.ResolveLogForDate(Path.Combine(logDir, "does_not_exist"), default);
        Check(!noDir.Exists && noDir.Path.EndsWith("backup_0001-01-01.log", StringComparison.Ordinal),
            "ログフォルダ不在・既定日時でも例外を出さずに解決");

        // 4. 和暦カルチャ下でも西暦 yyyy-MM-dd のファイル名になる
        var savedCulture = CultureInfo.CurrentCulture;
        try
        {
            var jp = new CultureInfo("ja-JP");
            jp.DateTimeFormat.Calendar = new JapaneseCalendar();
            CultureInfo.CurrentCulture = jp;
            var underEra = ResultDetailHelper.ResolveLogForDate(logDir, date);
            Check(underEra.Exists && Path.GetFileName(underEra.Path) == "backup_2026-04-09.log",
                "和暦設定でもログファイル名は西暦 YYYY-MM-DD");
        }
        finally
        {
            CultureInfo.CurrentCulture = savedCulture;
        }

        // 5. 英語表示でもログ不在メッセージが翻訳される
        try
        {
            L.Set(english: true);
            string missingMsgEn = ResultDetailHelper.FormatMissingLogMessage(missing);
            Check(missingMsgEn.Contains("not found", StringComparison.OrdinalIgnoreCase) &&
                  missingMsgEn.Contains("backup_2026-04-09.log"),
                $"英語表示のログ不在メッセージ（{missingMsgEn}）");
        }
        finally
        {
            L.Set(english: false);
        }
    }

    private static void ResultDetailErrorAggregation()
    {
        // 1. 基本集計：件数降順・大文字小文字統合・各種エラー形式からの抽出と分類
        var sample = new List<string>
        {
            @"C:\Data\Locked\a.xlsx -> The process cannot access the file 'C:\Data\Locked\a.xlsx' because it is being used by another process.",
            @"c:\data\locked\b.xlsx -> 別のプロセスで使用されているため、プロセスはファイルにアクセスできません。",
            @"C:\Data\Locked\c.xlsx -> The process cannot access the file because it is being used by another process.",
            @"D:\Nas\BadNames\file?bad*.txt -> コピー先で使えない名前: ファイル名、ディレクトリ名、またはボリューム ラベルの構文が間違っています。",
            @"D:\Nas\BadNames\long_name.txt -> Name not allowed at the destination: Path too long",
            @"\\nas\share\secret\doc.pdf -> Access to the path '\\nas\share\secret\doc.pdf' is denied.",
            @"削除失敗 E:\Mirror\old\a.txt: アクセスが拒否されました。",
            @"リンク先のファイルが見つかりません: F:\Links\broken.txt",
            @"G:\Src → H:\Dst: コピー先に接続できません: ネットワーク パスが見つかりません",
            @"原因不明の一般エラー（パスなし）",
        };

        var summary = ResultDetailHelper.AnalyzeErrors(sample);
        Check(summary.AnalyzedMessageCount == sample.Count && summary.TotalErrorCount == sample.Count,
            $"全 {sample.Count} 件を集計");
        Check(summary.UnknownFolderCount == 1, "パスを含まないエラーはフォルダ不明として計上");
        Check(summary.ByFolder.Sum(f => f.Count) + summary.UnknownFolderCount == summary.AnalyzedMessageCount,
            "フォルダ別合計 + 不明件数 == 集計件数");
        Check(summary.ByCategory.Sum(c => c.Count) == summary.AnalyzedMessageCount,
            "種別合計 == 集計件数");
        Check(summary.ByFolder[0].Folder.Equals(@"C:\Data\Locked", StringComparison.OrdinalIgnoreCase) &&
              summary.ByFolder[0].Count == 3,
            $"最多フォルダが先頭かつ大文字小文字を統合（{summary.ByFolder[0].Folder}: {summary.ByFolder[0].Count}）");
        Check(summary.ByFolder[1].Folder == @"D:\Nas\BadNames" && summary.ByFolder[1].Count == 2,
            "不正文字を含むファイル名からも親フォルダを安全に抽出");
        Check(summary.ByFolder.Any(f => f.Folder == @"\\nas\share\secret" && f.Count == 1),
            "UNC パスの親フォルダを抽出");
        Check(summary.ByFolder.Any(f => f.Folder == @"E:\Mirror\old" && f.Count == 1),
            "削除失敗メッセージから親フォルダを抽出");
        Check(summary.ByFolder.Any(f => f.Folder == @"F:\Links" && f.Count == 1),
            "壊れたリンクメッセージから親フォルダを抽出");
        Check(summary.ByFolder.Any(f => f.Folder == @"G:\Src" && f.Count == 1),
            "タスク単位エラーから対象フォルダを抽出");
        Check(summary.ByCategory[0].Category == ErrorCategory.InUse && summary.ByCategory[0].Count == 3,
            "エラー種別の最多が使用中（3件）");
        Check(summary.ByCategory.Any(c => c.Category == ErrorCategory.AccessDenied && c.Count == 2),
            "英語・日本語のアクセス拒否を同一種別に集計");
        Check(summary.ByCategory.Any(c => c.Category == ErrorCategory.UnsupportedNameOrPath && c.Count == 2),
            "使えない名前・パス長超過を集計");

        // 2. 同数時の安定性（入力順を変えても同一の並びになる）
        var tiedA = new[]
        {
            @"C:\FolderC\1.txt -> Access is denied.",
            @"C:\FolderC\2.txt -> Access is denied.",
            @"C:\FolderA\1.txt -> being used by another process",
            @"C:\FolderA\2.txt -> being used by another process",
            @"C:\FolderB\1.txt -> could not find file",
            @"C:\FolderB\2.txt -> could not find file",
        };
        var tiedB = tiedA.Reverse().ToArray();
        var sA = ResultDetailHelper.AnalyzeErrors(tiedA);
        var sB = ResultDetailHelper.AnalyzeErrors(tiedB);
        Check(sA.ByFolder.Select(x => x.Folder).SequenceEqual(new[] { @"C:\FolderA", @"C:\FolderB", @"C:\FolderC" }) &&
              sA.ByFolder.SequenceEqual(sB.ByFolder),
            "フォルダ同数時の並び順が入力順に依らず決定的");
        Check(sA.ByCategory.SequenceEqual(sB.ByCategory) &&
              sA.ByCategory.Select(x => x.Category).SequenceEqual(new[]
              {
                  ErrorCategory.InUse, ErrorCategory.AccessDenied, ErrorCategory.NotFound,
              }),
            "エラー種別同数時の並び順が入力順に依らず決定的");

        // 3. 先頭表示のしきい値と ComposeDisplayText（少数エラー時は本文を変えず、多い回は先頭に差し込む）
        var few = new BackupResult
        {
            Errors = 2,
            ErrorMessages = { @"C:\A\1.txt -> Access is denied.", @"C:\A\2.txt -> Access is denied." },
        };
        Check(!ResultDetailHelper.ShouldShowErrorSummary(few), "2件は既定しきい値未満でサマリー非表示");
        Check(ResultDetailHelper.ComposeDisplayText("本文テスト", few) == "本文テスト",
            "サマリー非表示時は元の本文をそのまま返す");

        var many = new BackupResult
        {
            Errors = 250,
            ErrorMessages = sample,
        };
        Check(ResultDetailHelper.ShouldShowErrorSummary(many), "エラーが多い回はサマリーを表示");
        string composed = ResultDetailHelper.ComposeDisplayText("本文テスト", many);
        Check(composed.StartsWith("【エラー集計】（全 250 件のうち記録された 10 件を集計）", StringComparison.Ordinal) &&
              composed.EndsWith("本文テスト", StringComparison.Ordinal),
            "エラー集計が結果本文の先頭に差し込まれ、全件数と記録件数の差も明示される");

        // 英語表示のサマリー整形
        try
        {
            L.Set(english: true);
            string enSummary = ResultDetailHelper.FormatErrorSummary(ResultDetailHelper.AnalyzeErrors(sample, 250));
            Check(enSummary.Contains("[Error summary]") && enSummary.Contains("- By error type") && enSummary.Contains("- By folder"),
                "英語表示でもエラー集計が翻訳される");
        }
        finally
        {
            L.Set(english: false);
        }

        // 4. 大量件数（50,000 件・250 フォルダ）でも高速かつ破綻しないこと
        const int totalMessages = 50_000;
        const int uniqueFolders = 250;
        var huge = new List<string>(totalMessages);
        for (int i = 0; i < totalMessages; i++)
        {
            int folderIdx = i % uniqueFolders;
            string reason = (i % 4) switch
            {
                0 => "The process cannot access the file because it is being used by another process.",
                1 => "Access to the path is denied.",
                2 => "コピー先で使えない名前: invalid",
                _ => "Could not find file.",
            };
            huge.Add($@"D:\Bulk\Dir_{folderIdx:D3}\file_{i}.dat -> {reason}");
        }

        var sw = Stopwatch.StartNew();
        var bigSummary = ResultDetailHelper.AnalyzeErrors(huge, totalMessages);
        string bigFormatted = ResultDetailHelper.FormatErrorSummary(bigSummary, maxFolders: 10);
        sw.Stop();

        Check(bigSummary.AnalyzedMessageCount == totalMessages &&
              bigSummary.ByFolder.Count == uniqueFolders &&
              bigSummary.ByFolder.Sum(f => f.Count) == totalMessages &&
              bigSummary.ByCategory.Sum(c => c.Count) == totalMessages,
            $"大量 {totalMessages:N0} 件・{uniqueFolders} フォルダの集計が完全一致（{sw.ElapsedMilliseconds} ms）");
        Check(bigFormatted.Contains("ほか 240 フォルダ（計 48,000 件）") && bigFormatted.Length < 4000,
            "大量フォルダ時もサマリー出力が上位＋残件数に収まる");
    }

    private static void ResultDetailExclusionAddition()
    {
        var paths = new List<string> { @"C:\Existing\Cache", @"D:\RootExcluded\" };
        var folderNames = new List<string> { "node_modules", ".git" };

        // 1. 未除外フォルダは追加でき、末尾区切りは正規化される
        var added = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"E:\Work\Temp\");
        Check(added.Added && added.Status == ExclusionAddStatus.Added &&
              added.NormalizedPath == @"E:\Work\Temp" && paths.Contains(@"E:\Work\Temp"),
            "未除外フォルダを追加しパスを正規化する");

        // 2. 既に除外済み（完全一致・大文字小文字違い・末尾スラッシュ違い）は二重追加しない
        int countAfterAdd = paths.Count;
        var dup1 = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"e:\work\temp/");
        var dup2 = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"C:\existing\cache");
        Check(!dup1.Added && dup1.Status == ExclusionAddStatus.AlreadyExcludedExact &&
              !dup2.Added && dup2.Status == ExclusionAddStatus.AlreadyExcludedExact &&
              paths.Count == countAfterAdd,
            "既に除外済みのフォルダは二重追加しない");

        // 3. 親フォルダが既に除外済みなら二重追加しない
        var underParent = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"C:\Existing\Cache\Sub\Deep");
        Check(!underParent.Added && underParent.Status == ExclusionAddStatus.AlreadyExcludedByParent &&
              underParent.MatchedRule == @"C:\Existing\Cache" && paths.Count == countAfterAdd,
            "親フォルダが既に除外済みなら二重追加しない");

        // 4. 兄弟フォルダの接頭辞一致（C:\Existing\Cache vs C:\Existing\Cache2）を誤判定しない
        var sibling = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"C:\Existing\Cache2");
        Check(sibling.Added && sibling.NormalizedPath == @"C:\Existing\Cache2",
            "名前が前方一致するだけの別フォルダは除外済みと誤判定しない");

        // 5. ドライブ直下が除外済みならその配下は親一致
        var drivePaths = new List<string> { @"X:\" };
        var underDrive = ResultDetailHelper.EvaluateFolderExclusion(drivePaths, null, @"X:\Logs");
        Check(!underDrive.Added && underDrive.Status == ExclusionAddStatus.AlreadyExcludedByParent,
            "ドライブ直下が除外済みなら配下フォルダは除外済みと判定");

        // 6. フォルダ名ルールで既に除外されている場合
        var byName = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"F:\Repo\App\node_modules\pkg");
        Check(!byName.Added && byName.Status == ExclusionAddStatus.AlreadyExcludedByFolderName &&
              string.Equals(byName.MatchedRule, "node_modules", StringComparison.OrdinalIgnoreCase),
            "フォルダ名ルールに一致するフォルダは二重追加しない");

        // 7. UNC パスの追加・重複・親子判定・兄弟境界
        var uncPaths = new List<string>();
        var uncAdd = ResultDetailHelper.TryAddExcludedFolder(uncPaths, null, @"\\nas\share\cache\");
        var uncDup = ResultDetailHelper.TryAddExcludedFolder(uncPaths, null, @"\\NAS\SHARE\Cache");
        var uncSub = ResultDetailHelper.TryAddExcludedFolder(uncPaths, null, @"\\nas\share\cache\sub");
        var uncSib = ResultDetailHelper.TryAddExcludedFolder(uncPaths, null, @"\\nas\share\cache2");
        Check(uncAdd.Added && uncAdd.NormalizedPath == @"\\nas\share\cache" &&
              uncDup.Status == ExclusionAddStatus.AlreadyExcludedExact &&
              uncSub.Status == ExclusionAddStatus.AlreadyExcludedByParent &&
              uncSib.Added && uncPaths.Count == 2,
            "UNC パスの除外追加・重複・親子判定");

        // 8. 不正パス（空・相対パス・ワイルドカード）は追加しない
        int beforeInvalid = paths.Count;
        var inv1 = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, "");
        var inv2 = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"relative\folder");
        var inv3 = ResultDetailHelper.TryAddExcludedFolder(paths, folderNames, @"C:\Work\*.tmp");
        Check(inv1.Status == ExclusionAddStatus.InvalidPath &&
              inv2.Status == ExclusionAddStatus.InvalidPath &&
              inv3.Status == ExclusionAddStatus.InvalidPath &&
              paths.Count == beforeInvalid,
            "空文字・相対パス・ワイルドカードは追加を拒否");

        // 9. IgnoreConfig の後方互換（追加したパスが Normalize を通して維持される）
        var cfg = new IgnoreConfig { Paths = paths, FolderNames = folderNames }.Normalize();
        Check(cfg.Paths.Contains(@"E:\Work\Temp", StringComparer.OrdinalIgnoreCase) &&
              cfg.Paths.Contains(@"C:\Existing\Cache2", StringComparer.OrdinalIgnoreCase),
            "追加したパスが IgnoreConfig.Normalize でそのまま維持される");
    }
}
