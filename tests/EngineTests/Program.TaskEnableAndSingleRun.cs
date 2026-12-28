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

    private static void TaskAlertsMissedRunHistoryAndArchive()
    {
        var cfg = new AlertConfig { StaleAfterDays = 3 };
        var now = new DateTime(2026, 12, 28, 12, 0, 0);

        // ---- B1-1: 単体実行の成功で別設定の失敗警告が消えないこと & lastSuccess が更新されないこと ----
        string srcA = D("t76_b1_srcA"), dstA = D("t76_b1_dstA");
        F(Path.Combine(srcA, "a.txt"), "ok");
        var singleMgr = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = srcA, Destination = dstA, Enabled = true },
                new() { Source = @"C:\SrcB", Destination = @"Z:\DstB", Enabled = true },
            },
            Options = new BackupOptions { UseShadowCopy = false },
        };

        var fullFailRun = new BackupResult
        {
            Timestamp = now.AddHours(-2),
            Trigger = "auto",
            TaskResults =
            {
                new TaskResult { Source = srcA, Destination = dstA, Status = "完了" },
                new TaskResult { Source = @"C:\SrcB", Destination = @"Z:\DstB", Status = "延期", Message = "接続できません" },
            },
        };
        var oldSuccess = new BackupResult
        {
            Timestamp = now.AddDays(-5),
            Trigger = "auto",
            TaskResults =
            {
                new TaskResult { Source = srcA, Destination = dstA, Status = "完了" },
                new TaskResult { Source = @"C:\SrcB", Destination = @"Z:\DstB", Status = "完了" },
            },
        };

        // 実際に単体実行を行い、その結果が履歴に残った状態を作る
        var singleSuccess = singleMgr.ExecuteAllWithResult(dryRun: false, trigger: "manual", targetTaskIndex: 0);
        Check(singleSuccess.SingleTask, "単体実行の結果に SingleTask = true が記録される");
        var savedSingle = Logger.LoadHistory().LastOrDefault();
        Check(savedSingle != null && savedSingle.SingleTask, "履歴 JSON にも SingleTask = true が保存・復元される");
        singleSuccess.Timestamp = now.AddHours(-1);

        var healthAfterSingle = AlertService.Evaluate(new List<BackupResult> { oldSuccess, fullFailRun, singleSuccess }, cfg, now);
        Check(healthAfterSingle.Level == AlertService.Level.Problem && !healthAfterSingle.Stale && healthAfterSingle.Detail.Contains("延期"),
            $"単体実行の成功で別設定の失敗警告が消えない（Level={healthAfterSingle.Level}, Title={healthAfterSingle.Title}）");
        Check(healthAfterSingle.LastSuccess == oldSuccess.Timestamp,
            $"単体実行の成功で lastSuccess が上書きされない（LastSuccess={healthAfterSingle.LastSuccess}）");

        // 60 日前の成功のあと単体実行だけ成功しても stale（しばらく成功していない）が解消しない
        var oldOnly = new BackupResult
        {
            Timestamp = now.AddDays(-60),
            Trigger = "auto",
            TaskResults = { new TaskResult { Source = srcA, Destination = dstA, Status = "完了" } },
        };
        var healthStaleAfterSingle = AlertService.Evaluate(new List<BackupResult> { oldOnly, singleSuccess }, cfg, now);
        Check(healthStaleAfterSingle.Level == AlertService.Level.Problem && healthStaleAfterSingle.Stale && healthStaleAfterSingle.LastSuccess == oldOnly.Timestamp,
            $"単体実行だけでは stale が解消しない（Level={healthStaleAfterSingle.Level}, Stale={healthStaleAfterSingle.Stale}, LastSuccess={healthStaleAfterSingle.LastSuccess}）");

        // ---- B1-2: FindMissedRun が単体実行を「予定の実行済み」とみなさないこと ----
        var daily = new ScheduleConfig { Frequency = "毎日", Time = new TimeSpan(9, 0, 0) };
        var scheduledAt = new DateTime(2026, 12, 28, 9, 0, 0);
        var missed = SchedulerService.FindMissedRun(daily, new[] { singleSuccess }, now, now.AddDays(-10));
        Check(missed == scheduledAt, $"単体実行だけでは取りこぼし通知が消えない（missed={missed}）");

        // ---- B1-3: 全設定無効の自動実行は成功に数えないこと ----
        var allDisabledToday = new BackupResult
        {
            Timestamp = now.AddHours(-1),
            Trigger = "auto",
            TaskResults =
            {
                new TaskResult { Source = srcA, Destination = dstA, Status = BackupManager.DisabledSkipStatus, Message = "設定が無効のためスキップしました" },
                new TaskResult { Source = @"C:\SrcB", Destination = @"Z:\DstB", Status = BackupManager.DisabledSkipStatus, Message = "設定が無効のためスキップしました" },
            },
        };
        var healthAllDisabled = AlertService.Evaluate(new List<BackupResult> { oldOnly, allDisabledToday }, cfg, now);
        Check(healthAllDisabled.Level == AlertService.Level.Problem && healthAllDisabled.Stale,
            $"60 日前の成功以降ずっと全設定無効なら stale 警告になる（Level={healthAllDisabled.Level}, Stale={healthAllDisabled.Stale}）");
        Check(healthAllDisabled.LastSuccess == oldOnly.Timestamp,
            $"全設定無効の実行は lastSuccess に数えない（LastSuccess={healthAllDisabled.LastSuccess}）");

        // 履歴に全設定無効の実行しかない場合も lastSuccess は null（今日にならない）
        var healthOnlyDisabled = AlertService.Evaluate(new List<BackupResult> { allDisabledToday }, cfg, now);
        Check(healthOnlyDisabled.LastSuccess == null,
            $"全設定無効の回しか無いとき lastSuccess は null（LastSuccess={healthOnlyDisabled.LastSuccess}）");

        // 有効 1 件完了 + 無効 1 件スキップの全体実行は正常な成功として数える
        var mixedOk = new BackupResult
        {
            Timestamp = now.AddHours(-1),
            Trigger = "auto",
            TaskResults =
            {
                new TaskResult { Source = srcA, Destination = dstA, Status = "完了" },
                new TaskResult { Source = @"C:\SrcB", Destination = @"Z:\DstB", Status = BackupManager.DisabledSkipStatus },
            },
        };
        var healthMixedOk = AlertService.Evaluate(new List<BackupResult> { oldOnly, mixedOk }, cfg, now);
        Check(healthMixedOk.Level == AlertService.Level.Ok && healthMixedOk.LastSuccess == mixedOk.Timestamp,
            "有効設定が1件以上完了した全体実行は成功として数える");

        // 旧履歴 JSON（SingleTask プロパティ無し）との互換性
        string legacyHistoryJson = """
        [
          {
            "Timestamp": "2026-12-28T10:00:00",
            "Duration": "00:00:05",
            "Trigger": "auto",
            "Cancelled": false,
            "Errors": 0,
            "TaskResults": [
              { "Source": "C:\\LegacyA", "Destination": "D:\\LegacyB", "Status": "完了" }
            ]
          }
        ]
        """;
        var legacyHistory = JsonSerializer.Deserialize<List<BackupResult>>(legacyHistoryJson)!;
        Check(!legacyHistory[0].SingleTask, "SingleTask 無しの旧履歴 JSON は SingleTask = false として読める");
        var legacyHealth = AlertService.Evaluate(legacyHistory, cfg, now);
        Check(legacyHealth.Level == AlertService.Level.Ok && legacyHealth.LastSuccess == legacyHistory[0].Timestamp,
            "SingleTask 無しの旧履歴 JSON を全体実行として正しく読み込める");
        Check(SchedulerService.FindMissedRun(daily, legacyHistory, now, now.AddDays(-10)) == null,
            "SingleTask 無しの旧履歴 JSON は予定の実行済みとして認識される");

        // ---- B3: 無効な設定があっても履歴状態列で「エラーあり」「空き容量わずか」が隠れないこと ----
        var errWithDisabled = new BackupResult
        {
            Errors = 3,
            TaskResults =
            {
                new TaskResult { Source = "C:\\A", Destination = "D:\\A", Status = "完了（エラーあり）", Errors = 3 },
                new TaskResult { Source = "C:\\B", Destination = "D:\\B", Status = BackupManager.DisabledSkipStatus },
            },
        };
        Check(HistoryDisplay.SummaryStatus(errWithDisabled) == L.T("エラーあり"),
            $"無効設定があってもエラーありを優先表示する（actual={HistoryDisplay.SummaryStatus(errWithDisabled)}）");

        var lowSpaceWithDisabled = new BackupResult
        {
            TaskResults =
            {
                new TaskResult { Source = "C:\\A", Destination = "D:\\A", Status = "完了", LowSpaceWarning = true, Message = "空きわずか" },
                new TaskResult { Source = "C:\\B", Destination = "D:\\B", Status = BackupManager.DisabledSkipStatus },
            },
        };
        Check(HistoryDisplay.SummaryStatus(lowSpaceWithDisabled) == L.T("完了（空き容量わずか）"),
            $"無効設定があっても空き容量わずかを優先表示する（actual={HistoryDisplay.SummaryStatus(lowSpaceWithDisabled)}）");

        var okWithDisabled = new BackupResult
        {
            TaskResults =
            {
                new TaskResult { Source = "C:\\A", Destination = "D:\\A", Status = "完了" },
                new TaskResult { Source = "C:\\B", Destination = "D:\\B", Status = BackupManager.DisabledSkipStatus },
            },
        };
        Check(HistoryDisplay.SummaryStatus(okWithDisabled) == L.F("スキップあり（{0}件）", 1) && HistoryDisplay.HistoryState(okWithDisabled) == "ok",
            $"エラーも警告も無く無効スキップのみのときはスキップあり表示・状態は ok（status={HistoryDisplay.SummaryStatus(okWithDisabled)}）");

        var realSkipAndDisabled = new BackupResult
        {
            TaskResults =
            {
                new TaskResult { Source = "C:\\A", Destination = "D:\\A", Status = "スキップ", Message = "コピー元がありません" },
                new TaskResult { Source = "C:\\B", Destination = "D:\\B", Status = BackupManager.DisabledSkipStatus },
            },
        };
        Check(HistoryDisplay.SummaryStatus(realSkipAndDisabled) == L.F("スキップあり（{0}件）", 1) && HistoryDisplay.HistoryState(realSkipAndDisabled) == "warn",
            $"通常スキップと無効スキップが混在するときは通常スキップ件数のみ数え warn になる（status={HistoryDisplay.SummaryStatus(realSkipAndDisabled)}）");

        // ---- N1: 無効から有効に戻したとき LastResultFor が無効スキップを飛ばして直近の実行結果を返すこと ----
        var taskA = new BackupTask { Source = "C:\\A", Destination = "D:\\A", Enabled = true };
        var histForTaskA = new List<BackupResult>
        {
            new()
            {
                Timestamp = now.AddDays(-2),
                TaskResults = { new TaskResult { Source = "C:\\A", Destination = "D:\\A", Status = "完了" } },
            },
            new()
            {
                Timestamp = now.AddDays(-1),
                TaskResults = { new TaskResult { Source = "C:\\A", Destination = "D:\\A", Status = BackupManager.DisabledSkipStatus } },
            },
        };
        var lastExec = HistoryDisplay.FindLastExecutedResult(histForTaskA, taskA);
        Check(lastExec != null && lastExec.Value.Task.Status == "完了",
            $"FindLastExecutedResult が無効スキップを飛ばして直近の完了を返す（actual={lastExec?.Task.Status}）");

        // ---- N4: 暗号化アーカイブの 2 条件（無効設定は対象外 / 単体実行では作らない） ----
        string arcSrcEnabled = D("t76_arc_src_en"), arcDstEnabled = D("t76_arc_dst_en");
        string arcSrcDisabled = D("t76_arc_src_dis"), arcDstDisabled = D("t76_arc_dst_dis");
        string arcOutFull = Path.Combine(_root, "t76_arc_out_full");
        string arcOutNow = Path.Combine(_root, "t76_arc_out_now");
        string arcOutSingle = Path.Combine(_root, "t76_arc_out_single");
        F(Path.Combine(arcSrcEnabled, "en.txt"), "enabled");
        F(Path.Combine(arcSrcDisabled, "dis.txt"), "disabled");

        var arcCfgFull = new ArchiveConfig
        {
            Enabled = true,
            Folder = arcOutFull,
            IntervalDays = 1,
            Keep = 4,
            PasswordProtected = Secrets.Protect("pw-test"),
        };
        var arcMgr = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = arcSrcEnabled, Destination = arcDstEnabled, Enabled = true, Archive = true },
                new() { Source = arcSrcDisabled, Destination = arcDstDisabled, Enabled = false, Archive = true },
            },
            Options = new BackupOptions { UseShadowCopy = false },
            Archive = arcCfgFull,
        };

        // 全体実行: 有効な設定のみアーカイブを作り、無効な設定は作らない
        arcMgr.ExecuteAllWithResult(dryRun: false, trigger: "manual");
        Check(ArchiveService.ListArchives(arcOutFull, arcSrcEnabled).Count == 1,
            "全体実行で有効なアーカイブ対象設定は ZIP を作る");
        Check(ArchiveService.ListArchives(arcOutFull, arcSrcDisabled).Count == 0,
            "全体実行で無効な設定（Archive=true）はアーカイブを作らない");

        // 今すぐ作成: 無効な設定は対象外
        var arcCfgNow = new ArchiveConfig
        {
            Enabled = true,
            Folder = arcOutNow,
            IntervalDays = 1,
            Keep = 4,
            PasswordProtected = Secrets.Protect("pw-test"),
        };
        var outcomesNow = arcMgr.CreateArchivesNow(arcCfgNow, CancellationToken.None);
        Check(outcomesNow.Count == 1 && string.Equals(outcomesNow[0].Source, arcSrcEnabled, StringComparison.OrdinalIgnoreCase),
            $"CreateArchivesNow は有効な設定のみ対象にする（count={outcomesNow.Count}）");
        Check(ArchiveService.ListArchives(arcOutNow, arcSrcDisabled).Count == 0,
            "CreateArchivesNow は無効な設定のアーカイブを作らない");

        // 単体実行: 有効かつ Archive=true でも単体実行ではアーカイブを作らない
        var arcCfgSingle = new ArchiveConfig
        {
            Enabled = true,
            Folder = arcOutSingle,
            IntervalDays = 1,
            Keep = 4,
            PasswordProtected = Secrets.Protect("pw-test"),
        };
        var singleArcMgr = new BackupManager
        {
            Tasks = new List<BackupTask>
            {
                new() { Source = arcSrcEnabled, Destination = arcDstEnabled, Enabled = true, Archive = true },
            },
            Options = new BackupOptions { UseShadowCopy = false },
            Archive = arcCfgSingle,
        };
        singleArcMgr.ExecuteAllWithResult(dryRun: false, trigger: "manual", targetTaskIndex: 0);
        Check(ArchiveService.ListArchives(arcOutSingle, arcSrcEnabled).Count == 0,
            "単体実行では有効な Archive=true 設定であってもアーカイブを作らない");
    }
}
