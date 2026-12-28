using System.Text.Json;
using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

internal static partial class Program
{
    private static void TaskEnabledLegacyJsonAndSelection()
    {
        // 1. 旧設定 JSON（Enabled プロパティ無し）は Enabled == true として読める
        string legacyJson = """
        [
          { "Source": "C:\\LegacySrcA", "Destination": "D:\\LegacyDstA", "Archive": true },
          { "Source": "C:\\LegacySrcB", "Destination": "D:\\LegacyDstB", "Enabled": false }
        ]
        """;
        Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.BackupConfigPath)!);
        File.WriteAllText(AppPaths.BackupConfigPath, legacyJson);

        var loaded = ConfigStore.LoadTasks();
        Check(loaded.Count == 2, $"旧 JSON から 2 件読み込み（{loaded.Count}）");
        Check(loaded[0].Enabled, "Enabled 無しの旧 JSON は有効（true）として読める");
        Check(loaded[0].Archive, "Archive もそのまま読める");
        Check(!loaded[1].Enabled, "Enabled: false は無効（false）として読める");

        // CleanTasks と Clone が Enabled を落とさない
        var cloned = loaded[1].Clone();
        Check(!cloned.Enabled, "Clone が Enabled = false を引き継ぐ");
        var cleaned = ConfigStore.CleanTasks(loaded);
        Check(cleaned.Count == 2 && cleaned[0].Enabled && !cleaned[1].Enabled, "CleanTasks が Enabled を保持する");

        // エクスポート/インポートでも Enabled が往復し、旧形式バンドル（Enabled 無し）も読める
        string bundlePath = Path.Combine(D("t70_bundle"), "legacy_bundle.json");
        string legacyBundleJson = """
        {
          "SchemaVersion": 1,
          "Tasks": [
            { "Source": "C:\\BundleSrc1", "Destination": "D:\\BundleDst1" },
            { "Source": "C:\\BundleSrc2", "Destination": "D:\\BundleDst2", "Enabled": false }
          ]
        }
        """;
        File.WriteAllText(bundlePath, legacyBundleJson);
        var bundle = ConfigStore.ReadBundle(bundlePath);
        Check(bundle.Tasks.Count == 2 && bundle.Tasks[0].Enabled && !bundle.Tasks[1].Enabled,
            "ReadBundle で旧 JSON は有効、Enabled=false は無効として読める");

        // 2. BackupTaskSelection.Select の絞り込み（全体・単体・範囲外）
        var tasks = new List<BackupTask>
        {
            new() { Source = @"C:\S1", Destination = @"D:\D1", Enabled = true },
            new() { Source = @"C:\S2", Destination = @"D:\D2", Enabled = false },
            new() { Source = @"C:\S3", Destination = @"D:\D3", Enabled = true },
        };

        var allPlan = BackupTaskSelection.Select(tasks, targetIndex: null);
        Check(allPlan.Targets.Count == 2 && allPlan.Targets[0].Index == 0 && allPlan.Targets[1].Index == 2,
            "全体選択は有効な設定（0, 2）のみを対象にする");
        Check(allPlan.SkippedDisabled.Count == 1 && allPlan.SkippedDisabled[0].Index == 1,
            "全体選択は無効な設定（1）を SkippedDisabled に分類する");

        var singleEnabled = BackupTaskSelection.Select(tasks, targetIndex: 2);
        Check(singleEnabled.Targets.Count == 1 && singleEnabled.Targets[0].Index == 2 && singleEnabled.SkippedDisabled.Count == 0,
            "単体選択（有効）は指定した 1 件だけを対象にする");

        var singleDisabled = BackupTaskSelection.Select(tasks, targetIndex: 1);
        Check(singleDisabled.Targets.Count == 1 && singleDisabled.Targets[0].Index == 1 && singleDisabled.SkippedDisabled.Count == 0,
            "単体選択（無効）は明示指定としてその 1 件を対象にする");

        bool threwRange = false;
        try { BackupTaskSelection.Select(tasks, targetIndex: 5); }
        catch (ArgumentOutOfRangeException) { threwRange = true; }
        Check(threwRange, "範囲外の targetIndex は ArgumentOutOfRangeException");

        // 3. FindTaskIndex（保存後のインデックスずれ追従）
        int shifted = BackupTaskSelection.FindTaskIndex(tasks, new BackupTask { Source = @"c:\s3", Destination = @"d:\d3" }, preferredIndex: 0);
        Check(shifted == 2, $"FindTaskIndex がずれたインデックスを追従（{shifted}）");
        int missing = BackupTaskSelection.FindTaskIndex(tasks, new BackupTask { Source = @"C:\Unsaved", Destination = @"D:\Unsaved" }, preferredIndex: 0);
        Check(missing == -1, "未保存の設定は FindTaskIndex が -1 を返す");
        int blank = BackupTaskSelection.FindTaskIndex(tasks, new BackupTask { Source = "", Destination = "" }, preferredIndex: 0);
        Check(blank == -1, "空の設定は FindTaskIndex が -1 を返す");
    }

    private static void TaskDisabledSkippedInFullAndAutoRun()
    {
        string src1 = D("t70_full_src1"), dst1 = D("t70_full_dst1");
        string src2 = D("t70_full_src2"), dst2 = Path.Combine(_root, "t70_full_dst2_not_created");
        F(Path.Combine(src1, "a.txt"), "hello");
        F(Path.Combine(src2, "b.txt"), "world");

        var manager = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = src1, Destination = dst1, Enabled = true },
                new() { Source = src2, Destination = dst2, Enabled = false },
            },
            Options = new BackupOptions { UseShadowCopy = false },
        };

        // 事前チェック：無効な設定（存在しないドライブや危険設定であっても）を検証対象から除外し、注意を出す
        string badDst = Path.Combine(src2, "inside_src"); // 通常なら危険設定エラー
        var validateMgr = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = src1, Destination = dst1, Enabled = true },
                new() { Source = src2, Destination = badDst, Enabled = false },
            },
            Options = new BackupOptions { UseShadowCopy = false },
        };
        var report = validateMgr.Validate();
        Check(report.Errors.Count == 0, $"事前チェックは無効な設定をエラーにしない（Errors={report.Errors.Count}）");
        Check(report.Warnings.Any(w => w.Contains("無効な設定が 1 件")), "事前チェックの注意に無効スキップ件数が入る");

        // すべて無効な場合の事前チェック
        var allDisabledMgr = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = src2, Destination = badDst, Enabled = false },
            },
            Options = new BackupOptions { UseShadowCopy = false },
        };
        var allDisabledReport = allDisabledMgr.Validate();
        Check(allDisabledReport.Errors.Count == 0 && allDisabledReport.Warnings.Any(w => w.Contains("すべて無効")),
            "すべて無効なときは事前チェックで警告する");

        // プレビュー（全体実行）：無効な設定はスキップとして結果に出る
        var preview = manager.ExecuteAllWithResult(dryRun: true, trigger: "manual");
        Check(preview.TaskResults.Count == 2, "プレビュー結果に全設定分の行がある");
        Check(preview.TaskResults[0].FilesCopied == 1 && preview.TaskResults[1].Status == BackupManager.DisabledSkipStatus,
            $"プレビューで有効は予定 1 件、無効は {preview.TaskResults[1].Status}");
        Check(!File.Exists(Path.Combine(dst1, "a.txt")) && !Directory.Exists(dst2), "プレビューはどちらもコピーしない");

        // 自動実行（全体実行）：有効だけ実行、無効はスキップ記録、エラー扱い・失敗終了コードにしない
        var autoResult = manager.ExecuteAllWithResult(dryRun: false, trigger: "auto");
        Check(File.Exists(Path.Combine(dst1, "a.txt")), "有効な設定はコピーされる");
        Check(!Directory.Exists(dst2), "無効な設定はコピーされずコピー先も作られない");
        Check(autoResult.TaskResults.Count == 2, "自動実行の結果に 2 件記録される");
        Check(autoResult.TaskResults[0].Status == "完了", $"有効な設定は完了（{autoResult.TaskResults[0].Status}）");
        Check(autoResult.TaskResults[1].Status == BackupManager.DisabledSkipStatus &&
              !string.IsNullOrEmpty(autoResult.TaskResults[1].Message),
            $"無効な設定は {BackupManager.DisabledSkipStatus} と理由が記録される");
        Check(autoResult.Errors == 0, "無効スキップはエラー件数に含まれない");
        Check(AutoRunPolicy.ExitCodeFor(autoResult) == 0, "無効スキップで自動実行の終了コードが 1 にならない");
        Check(!AlertService.IsFailed(autoResult, new AlertConfig()), "無効スキップは失敗通知の対象にならない");

        // 履歴にも無効スキップが残る
        var latestHistory = Logger.LoadHistory().LastOrDefault();
        Check(latestHistory != null && latestHistory.TaskResults.Any(r => r.Status == BackupManager.DisabledSkipStatus),
            "履歴に無効スキップのステータスが残る");
    }

    private static void TaskSingleExecutionAndPreview()
    {
        string src1 = D("t70_single_src1"), dst1 = D("t70_single_dst1");
        string src2 = D("t70_single_src2"), dst2 = D("t70_single_dst2");
        F(Path.Combine(src1, "one.txt"), "1");
        F(Path.Combine(src2, "two.txt"), "2");

        var manager = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = src1, Destination = dst1, Enabled = true },
                new() { Source = src2, Destination = dst2, Enabled = false },
            },
            Options = new BackupOptions { UseShadowCopy = false },
        };

        // 1. 単体プレビュー（設定 0 のみ）
        int historyBefore = Logger.LoadHistory().Count;
        var previewSingle = manager.ExecuteAllWithResult(dryRun: true, trigger: "manual", targetTaskIndex: 0);
        Check(previewSingle.TaskResults.Count == 1 && previewSingle.TaskResults[0].Source == src1 && previewSingle.TaskResults[0].FilesCopied == 1,
            "単体プレビューは指定設定 1 件だけ集計する");
        Check(!File.Exists(Path.Combine(dst1, "one.txt")) && !File.Exists(Path.Combine(dst2, "two.txt")),
            "単体プレビューはコピーしない");
        Check(Logger.LoadHistory().Count == historyBefore, "単体プレビューは履歴に書かない");

        // 2. 無効な設定（設定 1）の単体実行：明示指定なので実行され、設定 0 には触れない
        var runDisabledSingle = manager.ExecuteAllWithResult(dryRun: false, trigger: "manual", targetTaskIndex: 1);
        Check(runDisabledSingle.TaskResults.Count == 1 && runDisabledSingle.TaskResults[0].Source == src2 && runDisabledSingle.TaskResults[0].Status == "完了",
            $"無効な設定の単体実行が成功する（Status={runDisabledSingle.TaskResults[0].Status}）");
        Check(File.Exists(Path.Combine(dst2, "two.txt")), "指定した無効設定のファイルがコピーされた");
        Check(!File.Exists(Path.Combine(dst1, "one.txt")), "他の有効設定は実行されない");

        // 3. ミラー保護：単体実行でも他の設定とコピー先が重なっていればミラー削除しない
        string overlapSrcA = D("t70_ov_srcA"), overlapSrcB = D("t70_ov_srcB"), sharedDst = D("t70_ov_dst");
        F(Path.Combine(overlapSrcA, "a.txt"), "a");
        F(Path.Combine(overlapSrcB, "b.txt"), "b");
        F(Path.Combine(sharedDst, "keep.txt"), "keep");
        var overlapMgr = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = overlapSrcA, Destination = sharedDst, Enabled = true },
                new() { Source = overlapSrcB, Destination = sharedDst, Enabled = false },
            },
            Options = new BackupOptions { MirrorMode = true, UseShadowCopy = false },
        };
        overlapMgr.ExecuteAllWithResult(dryRun: false, trigger: "manual", targetTaskIndex: 0);
        Check(File.Exists(Path.Combine(sharedDst, "keep.txt")), "単体実行でも他設定と重なるコピー先ではミラー削除しない");
    }
}
