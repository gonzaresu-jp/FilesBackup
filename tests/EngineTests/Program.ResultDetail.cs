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

    private static void ResultDetailB1SourceExclusionSafety()
    {
        // 実エンジン再現 1: コピー元直下のファイルが排他ロックされた場合
        string src = D(@"rd_b1_root\Docs");
        string dst = D(@"rd_b1_root\Backup");
        string srcParent = Directory.GetParent(src)!.FullName;
        string subDir = Path.Combine(src, "sub");
        Directory.CreateDirectory(subDir);
        F(Path.Combine(src, "ok1.txt"), "1");
        F(Path.Combine(src, "ok2.txt"), "2");
        F(Path.Combine(subDir, "ok3.txt"), "3");
        string locked = F(Path.Combine(src, "locked.xlsx"), "secret");

        BackupResult res1;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var mgr = new BackupManager
            {
                Tasks = { new BackupTask { Source = src, Destination = dst } },
                Options = new BackupOptions { UseShadowCopy = false },
            };
            res1 = mgr.ExecuteAllWithResult();
        }

        Check(res1.FilesCopied == 3 && res1.Errors == 1,
            $"コピー元直下ロック時の実エンジン実行（コピー {res1.FilesCopied} 件 / エラー {res1.Errors} 件）");
        Check(res1.ErrorDetails is { Count: 1 } &&
              string.Equals(res1.ErrorDetails[0].Folder, src, StringComparison.OrdinalIgnoreCase) &&
              res1.ErrorDetails[0].Scope == BackupErrorScope.SourceFile,
            "構造化 ErrorDetails にコピー元直下エラーのフォルダと範囲が記録される");

        var excludable1 = ResultDetailHelper.SelectExcludableFolders(res1, new[] { src });
        Check(excludable1.Count == 0,
            "コピー元直下ロック時、コピー元フォルダ自体は除外候補に出ない");

        var evalSrc = ResultDetailHelper.EvaluateFolderExclusion(Array.Empty<string>(), Array.Empty<string>(), src, new[] { src });
        var evalAncestor = ResultDetailHelper.EvaluateFolderExclusion(Array.Empty<string>(), Array.Empty<string>(), srcParent, new[] { src });
        Check(!evalSrc.Added && evalSrc.Status == ExclusionAddStatus.ContainsBackupSource &&
              !evalAncestor.Added && evalAncestor.Status == ExclusionAddStatus.ContainsBackupSource,
            "コピー元自体および祖先フォルダは ContainsBackupSource として追加を拒否");

        // サブフォルダのロックは除外候補になり、追加してもコピー元全体のバックアップは止まらない
        string subLocked = F(Path.Combine(subDir, "sub_locked.xlsx"), "secret2");
        BackupResult resSub;
        using (new FileStream(subLocked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var mgr = new BackupManager
            {
                Tasks = { new BackupTask { Source = src, Destination = dst } },
                Options = new BackupOptions { UseShadowCopy = false },
            };
            resSub = mgr.ExecuteAllWithResult();
        }
        var excludableSub = ResultDetailHelper.SelectExcludableFolders(resSub, new[] { src });
        Check(excludableSub.Count == 1 &&
              string.Equals(excludableSub[0].Folder, subDir, StringComparison.OrdinalIgnoreCase),
            "コピー元配下のサブフォルダは除外候補に出る");

        var ignorePaths = new List<string>();
        var addSub = ResultDetailHelper.TryAddExcludedFolder(ignorePaths, null, subDir, new[] { src });
        Check(addSub.Added && ignorePaths.Count == 1, "サブフォルダは除外設定に追加できる");

        F(Path.Combine(src, "after_exclude.txt"), "new");
        var mgrAfter = new BackupManager
        {
            Tasks = { new BackupTask { Source = src, Destination = dst } },
            Options = new BackupOptions { UseShadowCopy = false },
        };
        mgrAfter.ApplyIgnore(new IgnoreConfig { Paths = ignorePaths });
        var resAfter = mgrAfter.ExecuteAllWithResult();
        Check(resAfter.FilesCopied >= 1 && resAfter.Errors == 0 && resAfter.TaskResults[0].Status == "完了",
            "サブフォルダ除外後もコピー元全体はスキップされず新規ファイルがバックアップされる");

        // 実エンジン再現 2: コピー先接続不可（設定単位エラー）
        string src2 = D(@"rd_b1_net\Docs");
        F(Path.Combine(src2, "hello.txt"), "hello");
        BackupResult res2 = null!;
        WithMapping('Z', @"\\nas-b1\share", new DriveMappingEvidence(), () =>
        {
            var mgr = new BackupManager
            {
                Tasks = { new BackupTask { Source = src2, Destination = @"Z:\Backup" } },
                Options = new BackupOptions { UseShadowCopy = false },
            };
            res2 = mgr.ExecuteAllWithResult();
        });

        Check(res2.Errors == 1 && res2.TaskResults.Count == 1 && res2.TaskResults[0].Status == "延期",
            $"接続不可タスクの実エンジン実行（状態={res2.TaskResults[0].Status} / エラー={res2.Errors}）");
        var summary2 = ResultDetailHelper.AnalyzeErrors(res2);
        Check(summary2.TotalErrorCount == 1 && summary2.ByCategory.Any(c => c.Category == ErrorCategory.Network),
            "接続不可エラーは集計サマリーには Network として残る");
        var excludable2 = ResultDetailHelper.SelectExcludableFolders(res2, new[] { src2 });
        Check(excludable2.Count == 0,
            "接続不可の設定単位エラーは除外候補に含まれない");

        // 複数設定で入れ子になったコピー元（別設定のコピー元を誤って除外しない）
        var nestedResult = new BackupResult
        {
            Errors = 1,
            TaskResults = { new TaskResult { Source = @"D:\Work", Destination = @"E:\Bak1" } },
            ErrorDetails = new List<BackupErrorDetail>
            {
                new() { Message = @"D:\Work\Sub\a.txt -> being used by another process", Folder = @"D:\Work\Sub", Scope = BackupErrorScope.SourceFile },
            },
        };
        var nestedCandidates = ResultDetailHelper.SelectExcludableFolders(nestedResult, new[] { @"D:\Work", @"D:\Work\Sub" });
        Check(nestedCandidates.Count == 0,
            "別設定のコピー元と一致するサブフォルダは除外候補から外れる");

        // ドライブ文字と UNC の相互比較（B1 + NB4）
        WithMapping('Z', @"\\nas-b1\share", new DriveMappingEvidence(Connected: @"\\nas-b1\share"), () =>
        {
            var uncAsSource = ResultDetailHelper.EvaluateFolderExclusion(
                Array.Empty<string>(), null, @"\\nas-b1\share\Docs", new[] { @"Z:\Docs" });
            var driveAncestorOfUnc = ResultDetailHelper.EvaluateFolderExclusion(
                Array.Empty<string>(), null, @"Z:\", new[] { @"\\nas-b1\share\Docs" });
            Check(uncAsSource.Status == ExclusionAddStatus.ContainsBackupSource &&
                  driveAncestorOfUnc.Status == ExclusionAddStatus.ContainsBackupSource,
                "ドライブ文字と UNC が同じ場所・祖先でも ContainsBackupSource を検出する");

            var uncDup = ResultDetailHelper.EvaluateFolderExclusion(
                new[] { @"Z:\Docs\cache" }, null, @"\\nas-b1\share\Docs\cache", new[] { @"Z:\Docs" });
            var uncParent = ResultDetailHelper.EvaluateFolderExclusion(
                new[] { @"Z:\Docs\cache" }, null, @"\\nas-b1\share\Docs\cache\deep", new[] { @"Z:\Docs" });
            Check(uncDup.Status == ExclusionAddStatus.AlreadyExcludedExact &&
                  uncParent.Status == ExclusionAddStatus.AlreadyExcludedByParent,
                "ドライブ文字と UNC が同じ場所なら既存除外（完全一致・親一致）として検出する");
        });

        // NB1: コピー先側のエラー（容量不足・同名競合・旧履歴の削除失敗）は除外候補にならない
        string srcNb1 = D(@"rd_nb1\Src");
        string dstNb1 = D(@"rd_nb1\Dst");
        F(Path.Combine(srcNb1, "big.bin"), "1234567890");
        var mgrSpace = new BackupManager
        {
            Tasks = { new BackupTask { Source = srcNb1, Destination = dstNb1 } },
            Options = new BackupOptions { UseShadowCopy = false },
            FreeSpaceOverride = _ => 0,
        };
        var resSpace = mgrSpace.ExecuteAllWithResult();
        Check(resSpace.Errors == 1 &&
              ResultDetailHelper.AnalyzeErrors(resSpace).ByCategory.Any(c => c.Category == ErrorCategory.DiskFull) &&
              ResultDetailHelper.SelectExcludableFolders(resSpace, new[] { srcNb1 }).Count == 0,
            "容量不足エラーは集計に残しつつ除外候補（コピー先）には入れない");

        var legacyDestResult = new BackupResult
        {
            Errors = 2,
            TaskResults = { new TaskResult { Source = @"D:\Docs", Destination = @"E:\Backup" } },
            ErrorMessages =
            {
                @"削除失敗 E:\Backup\old\a.txt: アクセスが拒否されました。",
                @"ディスク容量不足のため中断: E:\Backup（空き 0 B / 必要 1 GB）",
            },
        };
        Check(ResultDetailHelper.SelectExcludableFolders(legacyDestResult, new[] { @"D:\Docs" }).Count == 0,
            "旧履歴（ErrorDetails なし）でもコピー先側のエラーは除外候補にならない");

        // NB3: フォルダ名ルールがコピー元自身の名前に誤反応しない（エンジンと一致）
        string srcDocs = D(@"rd_nb3\Docs");
        string dstDocs = D(@"rd_nb3\Dst");
        string subInDocs = Path.Combine(srcDocs, "Sub");
        Directory.CreateDirectory(subInDocs);
        F(Path.Combine(subInDocs, "keep.txt"), "ok");

        var mgrNb3 = new BackupManager
        {
            Tasks = { new BackupTask { Source = srcDocs, Destination = dstDocs } },
            Options = new BackupOptions { UseShadowCopy = false },
        };
        mgrNb3.ApplyIgnore(new IgnoreConfig { FolderNames = { "Docs" } });
        var resNb3 = mgrNb3.ExecuteAllWithResult();
        var evalNb3Sub = ResultDetailHelper.EvaluateFolderExclusion(null, new[] { "Docs" }, subInDocs, new[] { srcDocs });
        var evalNb3Inner = ResultDetailHelper.EvaluateFolderExclusion(null, new[] { "Docs" }, Path.Combine(subInDocs, "Docs"), new[] { srcDocs });
        Check(resNb3.FilesCopied == 1 &&
              evalNb3Sub.Status == ExclusionAddStatus.Added &&
              evalNb3Inner.Status == ExclusionAddStatus.AlreadyExcludedByFolderName,
            "コピー元と同名のフォルダ名ルールはコピー元配下を除外済みと誤判定せず、内側の一致のみ除外済みと判定する");
    }

    private static void ResultDetailB2PathDelimiters()
    {
        var cases = new (string Label, string Input, string Expected)[]
        {
            ("リンク切れ（半角括弧）",
                @"リンク先のファイルが見つかりません: D:\Data\Photos (old)\sub\x.jpg",
                @"D:\Data\Photos (old)\sub"),
            ("リンク切れ（x86）",
                @"リンク先のファイルが見つかりません: C:\Program Files (x86)\App\x.dll",
                @"C:\Program Files (x86)\App"),
            ("同名競合（ハイフン）",
                @"コピー先に同じ名前のフォルダがあるため、ファイルをコピーできません（前の版を残す設定がオフのため、自動では動かしません）: E:\Backup - 2026\Docs\name",
                @"E:\Backup - 2026\Docs"),
            ("ミラー中止（ハイフン）",
                @"コピー元にコピー対象のファイルが無いためミラー削除を中止: D:\Work - 2026\src",
                @"D:\Work - 2026\src"),
            ("サマリー行（x86）",
                @"  C:\Program Files (x86)\App: 10 件",
                @"C:\Program Files (x86)\App"),
            ("英語：リンク切れ（半角括弧）",
                @"The link target file was not found: D:\Data\Photos (old)\sub\x.jpg",
                @"D:\Data\Photos (old)\sub"),
            ("英語：同名競合（ハイフン）",
                @"Cannot copy the file because the destination has a folder with the same name (keeping previous versions is off, so it is not moved automatically): E:\Backup - 2026\Docs\name",
                @"E:\Backup - 2026\Docs"),
            ("英語：ミラー中止（ハイフン）",
                @"Mirror deletion cancelled because the source has no files to copy: D:\Work - 2026\src",
                @"D:\Work - 2026\src"),
            ("英語：サマリー行（x86）",
                @"  C:\Program Files (x86)\App: 10",
                @"C:\Program Files (x86)\App"),
            ("容量不足（括弧・ハイフン含むパス）",
                @"ディスク容量不足のため中断: E:\Backup (old) - 2026\Docs（空き 100 MB / 必要 2 GB）",
                @"E:\Backup (old) - 2026\Docs"),
            ("英語：容量不足（括弧・ハイフン含むパス）",
                @"Stopped, not enough disk space: E:\Backup (old) - 2026\Docs (free 100 MB / needed 2 GB)",
                @"E:\Backup (old) - 2026\Docs"),
            ("前の版への移動失敗（ハイフン含むパス＋引用符内パス）",
                @"ファイルとフォルダが入れ替わった項目を、前の版に移せませんでした: E:\Backup - 2026\Docs\item - Access to the path 'E:\Backup - 2026\Docs\item' is denied.",
                @"E:\Backup - 2026\Docs"),
            ("前の版への移動失敗（アポストロフィ＋ハイフン含むパス）",
                @"Could not move the item whose file/folder type changed to the previous versions: E:\O'Brien - 2026\Docs\item - Access to the path 'E:\O'Brien - 2026\Docs\item' is denied.",
                @"E:\O'Brien - 2026\Docs"),
        };

        foreach (var (label, input, expected) in cases)
        {
            string? actual = ResultDetailHelper.TryExtractFolder(input);
            Check(string.Equals(actual, expected, StringComparison.Ordinal),
                $"{label}: 期待={expected} / 実際={actual ?? "(null)"}");
        }

        // 実エンジン + 構造化 ErrorDetails: パスに " (" や " - " が含まれる実エラーでフォルダを正確に特定する
        string b2Src = D(@"rd_b2\Work - 2026\Photos (old)");
        string b2Sub = Path.Combine(b2Src, "Album (2026) - raw");
        string b2Dst = D(@"rd_b2\Backup - 2026\Dst (1)");
        Directory.CreateDirectory(b2Sub);
        string b2Locked = F(Path.Combine(b2Sub, "locked.jpg"), "img");
        // 同名競合をコピー先に作る（src 側はファイル、dst 側は同名フォルダ）
        F(Path.Combine(b2Sub, "conflict_item"), "file-content");
        string b2DstSub = Path.Combine(b2Dst, "Album (2026) - raw");
        Directory.CreateDirectory(Path.Combine(b2DstSub, "conflict_item"));

        BackupResult resB2;
        using (new FileStream(b2Locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var mgr = new BackupManager
            {
                Tasks = { new BackupTask { Source = b2Src, Destination = b2Dst } },
                Options = new BackupOptions { UseShadowCopy = false, KeepVersions = false },
            };
            resB2 = mgr.ExecuteAllWithResult();
        }

        var summaryB2 = ResultDetailHelper.AnalyzeErrors(resB2);
        var excludableB2 = ResultDetailHelper.SelectExcludableFolders(resB2, new[] { b2Src });
        Check(resB2.Errors == 2 && resB2.ErrorDetails is { Count: 2 },
            $"括弧・ハイフン含むパスの実エンジン実行（エラー={resB2.Errors} / 構造化詳細={resB2.ErrorDetails?.Count ?? 0}）");
        Check(summaryB2.ByFolder.Any(f => string.Equals(f.Folder, b2Sub, StringComparison.OrdinalIgnoreCase)) &&
              summaryB2.ByFolder.Any(f => string.Equals(f.Folder, b2DstSub, StringComparison.OrdinalIgnoreCase)),
            "構造化 ErrorDetails により括弧・ハイフン含むコピー元/コピー先フォルダが途中切断されず集計される");
        Check(excludableB2.Count == 1 &&
              string.Equals(excludableB2[0].Folder, b2Sub, StringComparison.OrdinalIgnoreCase),
            "除外候補にはコピー元のサブフォルダのみが正確なパスで含まれ、コピー先競合は除外される");

        // ミラー中止（ハイフン含むコピー元）の実エンジン構造化チェック
        string emptySrc = D(@"rd_b2\Empty - 2026 (src)");
        string mirrorDst = D(@"rd_b2\Mirror - 2026 (dst)");
        F(Path.Combine(mirrorDst, "extra.txt"), "old");
        var mgrMirror = new BackupManager
        {
            Tasks = { new BackupTask { Source = emptySrc, Destination = mirrorDst } },
            Options = new BackupOptions { MirrorMode = true, UseShadowCopy = false },
        };
        var resMirror = mgrMirror.ExecuteAllWithResult();
        var summaryMirror = ResultDetailHelper.AnalyzeErrors(resMirror);
        Check(resMirror.Errors == 1 &&
              summaryMirror.ByFolder.Count == 1 &&
              string.Equals(summaryMirror.ByFolder[0].Folder, emptySrc, StringComparison.OrdinalIgnoreCase) &&
              ResultDetailHelper.SelectExcludableFolders(resMirror, new[] { emptySrc }).Count == 0,
            "ミラー中止（ハイフン・括弧含むコピー元）で正確なパスが集計され、除外候補には入らない");

        // 旧履歴 JSON（ErrorDetails フィールド無し）との後方互換
        string legacyJson = """{"Timestamp":"2026-04-09T10:00:00","Errors":1,"ErrorMessages":["リンク先のファイルが見つかりません: D:\\Data\\Photos (old)\\sub\\x.jpg"],"TaskResults":[{"Source":"D:\\Data","Destination":"E:\\Bak"}]}""";
        var legacy = System.Text.Json.JsonSerializer.Deserialize<BackupResult>(legacyJson)!;
        Check(legacy.ErrorDetails == null &&
              ResultDetailHelper.AnalyzeErrors(legacy).ByFolder.FirstOrDefault()?.Folder == @"D:\Data\Photos (old)\sub" &&
              ResultDetailHelper.SelectExcludableFolders(legacy).FirstOrDefault()?.Folder == @"D:\Data\Photos (old)\sub",
            "ErrorDetails の無い旧履歴 JSON でもフォールバック解析で正しく集計・候補抽出できる");

        // NB2: 途中切断の分類（日英）
        Check(ResultDetailHelper.ClassifyErrorCategory(@"D:\Docs → \\nas\share\Docs: 途中で接続が切れたため中断しました（次回の実行で続きからコピーします）") == ErrorCategory.Network,
            "日本語の途中切断メッセージが Network に分類される");
        Check(ResultDetailHelper.ClassifyErrorCategory(@"D:\Docs → \\nas\share\Docs: Stopped because the connection was lost (the next run will resume)") == ErrorCategory.Network,
            "英語の途中切断メッセージが Network に分類される");
    }
}
