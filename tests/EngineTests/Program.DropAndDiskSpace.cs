using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

internal static partial class Program
{
    private static void DropPathAcceptancePolicy()
    {
        // 1. 純粋関数テスト（モック存在判定：フォルダ / ファイル / 存在しないパス / 複数ドロップ）
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\FolderA", @"C:\FolderB" };
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\file1.txt", @"C:\file2.log" };

        bool IsDir(string p) => dirs.Contains(p);
        bool IsFile(string p) => files.Contains(p);

        // FolderOnly（コピー元・コピー先入力欄）
        var singleFolder = DropPathPolicy.Resolve(new[] { @"C:\FolderA" }, DropTargetKind.FolderOnly, IsDir, IsFile);
        Check(singleFolder.Accepted && singleFolder.Paths.Count == 1 && singleFolder.Paths[0] == @"C:\FolderA",
            "FolderOnly: 存在するフォルダ 1 件を受け入れる");

        var onlyFile = DropPathPolicy.Resolve(new[] { @"C:\file1.txt" }, DropTargetKind.FolderOnly, IsDir, IsFile);
        Check(!onlyFile.Accepted && onlyFile.Paths.Count == 0,
            "FolderOnly: ファイルのみのドロップは拒否する");

        var missingOnly = DropPathPolicy.Resolve(new[] { @"C:\NotFound", "", "   " }, DropTargetKind.FolderOnly, IsDir, IsFile);
        Check(!missingOnly.Accepted && missingOnly.Paths.Count == 0,
            "FolderOnly: 存在しないパス・空白は拒否する");

        var multiFolders = DropPathPolicy.Resolve(new[] { @"C:\NotFound", @"C:\file1.txt", @"C:\FolderA", @"C:\FolderB" }, DropTargetKind.FolderOnly, IsDir, IsFile);
        Check(multiFolders.Accepted && multiFolders.Paths.Count == 1 && multiFolders.Paths[0] == @"C:\FolderA",
            "FolderOnly: 複数ドロップ時は先頭の有効なフォルダ 1 件のみ採用する");

        // FileOrFolder（除外設定リスト）
        var multiMixed = DropPathPolicy.Resolve(
            new[] { @"C:\NotFound", @"C:\file1.txt", @"C:\FolderA", @"c:\file1.txt", @"C:\file2.log" },
            DropTargetKind.FileOrFolder, IsDir, IsFile);
        Check(multiMixed.Accepted && multiMixed.Paths.Count == 3 &&
              multiMixed.Paths[0] == @"C:\file1.txt" &&
              multiMixed.Paths[1] == @"C:\FolderA" &&
              multiMixed.Paths[2] == @"C:\file2.log",
            "FileOrFolder: 複数ドロップ時は存在するファイル・フォルダを重複排除して全件採用する");

        var nullDrop = DropPathPolicy.Resolve(null, DropTargetKind.FileOrFolder, IsDir, IsFile);
        Check(!nullDrop.Accepted && nullDrop.Paths.Count == 0, "null 入力は安全に拒否する");

        // 除外リスト重複フィルタ（未保存 dirty 判定の前提）
        var newItems = DropPathPolicy.FilterNewExclusionPaths(
            new[] { @"C:\FolderA", @"C:\file1.txt", @"C:\FolderB" },
            new[] { @"c:\foldera" });
        Check(newItems.Count == 2 && newItems[0] == @"C:\file1.txt" && newItems[1] == @"C:\FolderB",
            "FilterNewExclusionPaths が既存と重複する項目を除き新規のみ返す");

        var allDup = DropPathPolicy.FilterNewExclusionPaths(new[] { @"C:\FolderA" }, new[] { @"c:\foldera" });
        Check(allDup.Count == 0, "全件重複のときは追加件数 0（dirty にしない判定に使える）");

        // 2. 実ファイルシステムでの判定
        string realDir = D("t75_drop_dir");
        string realFile = F(Path.Combine(realDir, "sample.txt"), "data");
        string missingPath = Path.Combine(realDir, "does_not_exist");

        var realDirRes = DropPathPolicy.Resolve(new[] { realFile, realDir }, DropTargetKind.FolderOnly);
        Check(realDirRes.Accepted && realDirRes.Paths.Count == 1 && realDirRes.Paths[0] == realDir,
            "実 FS FolderOnly: ファイル混在でも実在フォルダを採用");

        var realMixedRes = DropPathPolicy.Resolve(new[] { missingPath, realFile, realDir }, DropTargetKind.FileOrFolder);
        Check(realMixedRes.Accepted && realMixedRes.Paths.Count == 2,
            "実 FS FileOrFolder: 存在しないパスを除外し実在ファイルとフォルダを採用");
    }

    private static void DestinationSpaceProbeAndFormat()
    {
        // 1. 取得可否判定
        Check(!DestinationSpaceProbe.CanAttemptQuery(null), "CanAttemptQuery: null は不可");
        Check(!DestinationSpaceProbe.CanAttemptQuery("   "), "CanAttemptQuery: 空白は不可");
        Check(DestinationSpaceProbe.CanAttemptQuery(@"C:\Backup"), "CanAttemptQuery: ローカルパスは可");
        Check(DestinationSpaceProbe.CanAttemptQuery(@"\\nas\share\backup"), "CanAttemptQuery: UNC パスは可");

        // 2. 容量フォーマット（日本語・英語）
        long free = 250L * 1024 * 1024 * 1024;
        long total = 1000L * 1024 * 1024 * 1024;
        var okInfo = new DestinationSpaceInfo(DestinationSpaceStatus.Available, @"D:\Backup", free, total);
        Check(okInfo.IsAvailable && Math.Abs(okInfo.FreeRatio - 0.25) < 0.001 && Math.Abs(okInfo.UsedRatio - 0.75) < 0.001 && !okInfo.IsLowSpace,
            "Available 情報の割合と空き十分判定が正しい");

        string jaSummary = DestinationSpaceProbe.FormatSummary(okInfo);
        Check(jaSummary.Contains("250 GB") && jaSummary.Contains("1000 GB") && jaSummary.Contains("25%"),
            $"日本語フォーマットが空き・総容量・割合を含む（{jaSummary}）");

        var lowInfo = new DestinationSpaceInfo(DestinationSpaceStatus.Available, @"D:\Backup", 2L * 1024 * 1024 * 1024, 100L * 1024 * 1024 * 1024);
        Check(lowInfo.IsLowSpace, "空き 2% / 2 GB は低容量警告になる");

        var failInfo = new DestinationSpaceInfo(DestinationSpaceStatus.Unavailable, @"Z:\Missing", -1, -1);
        Check(!failInfo.IsAvailable && DestinationSpaceProbe.FormatSummary(failInfo).Contains("取得できません"),
            "取得失敗時は「取得できません」を表示する");

        var timeoutInfo = new DestinationSpaceInfo(DestinationSpaceStatus.TimedOut, @"\\slow-nas\share", -1, -1);
        Check(!timeoutInfo.IsAvailable && DestinationSpaceProbe.FormatSummary(timeoutInfo).Contains("応答がない"),
            "タイムアウト時は応答なしの文言を表示する");

        var emptyInfo = new DestinationSpaceInfo(DestinationSpaceStatus.Empty, "", -1, -1);
        Check(DestinationSpaceProbe.FormatSummary(emptyInfo) == "", "空パスは空文字を返す");

        // 英語フォーマットもプレースホルダ含め機能する
        try
        {
            L.Set(english: true);
            string enSummary = DestinationSpaceProbe.FormatSummary(okInfo);
            Check(enSummary.Contains("250 GB") && enSummary.Contains("1000 GB") && enSummary.Contains("25%"),
                $"英語フォーマットが正しく表示される（{enSummary}）");
            string enEntry = DestinationSpaceProbe.FormatDestinationEntry(@"D:\Backup", timeoutInfo);
            Check(enEntry.Contains("no response"), $"英語の概要一覧タイムアウト表示（{enEntry}）");
        }
        finally
        {
            L.Set(english: false);
        }

        // 3. 非同期取得：成功 / 失敗 / 例外 / タイムアウト（UI を固めない）
        var asyncOk = DestinationSpaceProbe.QueryAsync(
            @"C:\Backup",
            (string _, out long f, out long t) => { f = 50L << 30; t = 200L << 30; return true; },
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Check(asyncOk.Status == DestinationSpaceStatus.Available && asyncOk.FreeBytes == (50L << 30) && asyncOk.TotalBytes == (200L << 30),
            "非同期取得が正常に空き・総容量を返す");

        var asyncFail = DestinationSpaceProbe.QueryAsync(
            @"C:\Backup",
            (string _, out long f, out long t) => { f = -1; t = -1; return false; },
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Check(asyncFail.Status == DestinationSpaceStatus.Unavailable, "取得失敗時は例外にせず Unavailable を返す");

        var asyncEx = DestinationSpaceProbe.QueryAsync(
            @"C:\Backup",
            (string _, out long f, out long t) => throw new IOException("simulated error"),
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Check(asyncEx.Status == DestinationSpaceStatus.Unavailable, "リーダー例外時も落とさず Unavailable を返す");

        using var blockGate = new ManualResetEventSlim(false);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var asyncTimeout = DestinationSpaceProbe.QueryAsync(
            @"\\slow-nas\share",
            (string _, out long f, out long t) =>
            {
                blockGate.Wait(TimeSpan.FromSeconds(5));
                f = 100;
                t = 200;
                return true;
            },
            TimeSpan.FromMilliseconds(120)).GetAwaiter().GetResult();
        sw.Stop();
        blockGate.Set();
        Check(asyncTimeout.Status == DestinationSpaceStatus.TimedOut && sw.Elapsed < TimeSpan.FromSeconds(2),
            $"応答遅延時はタイムアウトで即返る（Status={asyncTimeout.Status}, {sw.ElapsedMilliseconds}ms）");

        // 4. 実ローカルドライブでの取得
        var realSpace = DestinationSpaceProbe.QueryAsync(_root, TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        Check(realSpace.IsAvailable && realSpace.TotalBytes > 0 && realSpace.FreeBytes >= 0 && realSpace.FreeBytes <= realSpace.TotalBytes,
            $"実ドライブの空き/総容量を取得できる（{DestinationSpaceProbe.FormatSummary(realSpace)}）");

        // 5. 概要画面用コピー先抽出（無効設定は除外・重複排除）
        var overviewDests = DestinationSpaceProbe.CollectOverviewDestinations(new[]
        {
            new BackupTask { Source = @"C:\A", Destination = @"D:\Backup\A", Enabled = true },
            new BackupTask { Source = @"C:\B", Destination = @"d:\backup\a", Enabled = true },
            new BackupTask { Source = @"C:\C", Destination = @"E:\DisabledDst", Enabled = false },
            new BackupTask { Source = @"C:\D", Destination = @"F:\Backup\D", Enabled = true },
            new BackupTask { Source = @"C:\E", Destination = "   ", Enabled = true },
        });
        Check(overviewDests.Count == 2 && overviewDests[0] == @"D:\Backup\A" && overviewDests[1] == @"F:\Backup\D",
            "CollectOverviewDestinations が有効設定のコピー先だけを重複排除して返す");

        // 6. プレビュー後の空き容量問い合わせ対象（B2: 延期・無効スキップを除外し、有効のみ対象）
        var previewTargets = DestinationSpaceProbe.CollectPreviewSpaceTargets(
            new[]
            {
                new TaskResult { Source = @"C:\A", Destination = @"C:\Backup\A", Status = "完了" },
                new TaskResult { Source = @"C:\B", Destination = @"\\offline-nas\share\B", Status = BackupManager.DisabledSkipStatus },
                new TaskResult { Source = @"C:\C", Destination = @"\\postponed-nas\share\C", Status = "延期" },
                new TaskResult { Source = @"C:\D", Destination = @"C:\Backup\D", Status = "完了" },
                new TaskResult { Source = @"C:\E", Destination = "", Status = "完了" },
            },
            p => p);
        Check(previewTargets.Count == 1 &&
              string.Equals(previewTargets[0].Root, @"C:\", StringComparison.OrdinalIgnoreCase) &&
              previewTargets.All(t => !t.Path.Contains("offline-nas", StringComparison.OrdinalIgnoreCase)),
            $"CollectPreviewSpaceTargets が無効スキップ・延期を除外して有効設定のみ返す（count={previewTargets.Count}, paths={string.Join(", ", previewTargets.Select(t => t.Path))}）");
    }
}
