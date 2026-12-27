using System.Security.AccessControl;
using System.Security.Principal;
using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

// 実行中進捗の共有（自動実行↔画面）・中止要求・コピー先の書き込み権限エラーの案内
internal static partial class Program
{
    private static void BackupStatusSharingAndCancel()
    {
        string dir = D("status_share");
        string statusPath = Path.Combine(dir, "running_status.json");
        string cancelPath = Path.Combine(dir, "cancel_request.flag");

        using var cts = new CancellationTokenSource();
        using (var reporter = new BackupStatusReporter("auto", taskCount: 3, cancelSource: cts,
                   statusPath: statusPath, cancelPath: cancelPath, writeIntervalMs: 50, pollIntervalMs: 50))
        {
            var initial = BackupStatusStore.TryRead(statusPath);
            Check(initial != null && initial.ProcessId == Environment.ProcessId && initial.Trigger == "auto" && initial.TaskCount == 3,
                "開始直後に初期状態が書き出される");

            reporter.Report(new BackupProgress(BackupPhase.Scanning, @"E:\ → Z:\", 120, 1000, 10, 4096, 8192, 1, @"E:\a.txt",
                Errors: 2, TaskIndex: 1, TaskCount: 3));
            var afterScan = BackupStatusStore.TryRead(statusPath);
            Check(afterScan != null && afterScan.TaskIndex == 1 && afterScan.TaskCount == 3 &&
                  afterScan.Scanned == 120 && afterScan.EstimatedTotal == 1000 && afterScan.Copied == 10 &&
                  afterScan.BytesCopied == 4096 && afterScan.BytesPlanned == 8192 && afterScan.Deleted == 1 &&
                  afterScan.Errors == 2 && afterScan.Current == @"E:\a.txt",
                "進捗の各項目が共有ファイルに反映される");

            // 自プロセスを除外すると null、別プロセス扱い（ignoreProcessId: -1）なら取得できる
            Check(BackupStatusStore.TryReadActive(ignoreProcessId: Environment.ProcessId, checkRunLock: false,
                      statusPath: statusPath, cancelPath: cancelPath) == null,
                "自プロセスの進捗は外部実行として扱わない");
            var active = BackupStatusStore.TryReadActive(ignoreProcessId: -1, checkRunLock: false,
                statusPath: statusPath, cancelPath: cancelPath, isProcessAlive: _ => true);
            Check(active != null && active.TaskLabel == @"E:\ → Z:\" && !active.CancelRequested,
                "外部実行中の進捗を取得できる");

            // 画面から中止を要求すると CancellationToken がキャンセルされる
            Check(BackupStatusStore.RequestCancel(Environment.ProcessId, cancelPath), "中止要求を書き込める");
            var withCancel = BackupStatusStore.TryReadActive(ignoreProcessId: -1, checkRunLock: false,
                statusPath: statusPath, cancelPath: cancelPath, isProcessAlive: _ => true);
            Check(withCancel is { CancelRequested: true }, "中止要求の直後から CancelRequested が true になる");

            bool cancelled = SpinWait.SpinUntil(() => cts.IsCancellationRequested, TimeSpan.FromSeconds(3));
            Check(cancelled, "レポーターが中止要求を検知して CancellationToken をキャンセルする");
        }

        Check(!File.Exists(statusPath) && !File.Exists(cancelPath), "終了（Dispose）で進捗ファイルと中止要求ファイルが片付く");

        // 異常終了などで残った古いファイルは TryReadActive が片付ける
        BackupStatusStore.Write(new BackupRunStatus { ProcessId = 999999, Trigger = "auto", StartedAtUtc = DateTime.UtcNow }, statusPath);
        BackupStatusStore.RequestCancel(999999, cancelPath);
        var stale = BackupStatusStore.TryReadActive(ignoreProcessId: -1, checkRunLock: false,
            statusPath: statusPath, cancelPath: cancelPath, isProcessAlive: _ => false);
        Check(stale == null && !File.Exists(statusPath) && !File.Exists(cancelPath),
            "存在しないプロセスの古い進捗ファイルは自動で片付ける");
    }

    private static void ProgressTaskIndexAndErrors()
    {
        string s1 = D("prog_s1"), d1 = D("prog_d1");
        string s2 = D("prog_s2"), d2 = D("prog_d2");
        F(Path.Combine(s1, "a.txt"), "one");
        F(Path.Combine(s2, "b.txt"), "two");

        var reports = new List<BackupProgress>();
        var progress = new SyncProgress<BackupProgress>(p => { lock (reports) reports.Add(p); });
        var result = M(new[] { (s1, d1), (s2, d2) }).ExecuteAllWithResult(progress: progress);

        Check(result.FilesCopied == 2 && result.Errors == 0, "2 つのタスクが正常に完了する");
        Check(reports.Any(r => r.TaskIndex == 1 && r.TaskCount == 2), "進捗通知に 1/2 のタスク番号が入る");
        Check(reports.Any(r => r.TaskIndex == 2 && r.TaskCount == 2), "進捗通知に 2/2 のタスク番号が入る");
        Check(reports.Any(r => r.Phase == BackupPhase.Copying), "コピー開始時のフェーズ通知が出る");
    }

    private static void DestinationAccessDeniedClassificationAndHint()
    {
        Check(BackupManager.IsDestinationAccessDenied(
                new UnauthorizedAccessException(@"Access to the path '\\192.168.1.70\Data\crossiaxr.com\~FilesBackup-98f26514aa96.tmp' is denied."),
                @"\\192.168.1.70\Data\"),
            "NAS の一時ファイル作成拒否をコピー先の権限エラーと判定する");
        Check(BackupManager.IsDestinationAccessDenied(
                new UnauthorizedAccessException(@"Access to the path '\\192.168.1.70\Data\crossiaxr.com\workers\monitor' is denied."),
                @"\\192.168.1.70\Data\"),
            "NAS のサブフォルダ作成拒否をコピー先の権限エラーと判定する");
        Check(BackupManager.IsDestinationAccessDenied(
                new UnauthorizedAccessException(@"Access to the path 'E:\sub\file.txt' is denied."),
                @"E:\"),
            "ドライブ直下がコピー先の場合もコピー先の権限エラーと判定する");
        Check(!BackupManager.IsDestinationAccessDenied(
                new UnauthorizedAccessException(@"Access to the path 'E:\Backup2\file.txt' is denied."),
                @"E:\Backup"),
            "前方一致するだけの別フォルダを誤判定しない");
        Check(!BackupManager.IsDestinationAccessDenied(
                new UnauthorizedAccessException(@"Access to the path 'D:\secret\file.txt' is denied."),
                @"E:\Backup"),
            "コピー元側のアクセス拒否をコピー先の権限エラーと誤判定しない");
        Check(!BackupManager.IsDestinationAccessDenied(
                new IOException(@"Access to the path 'E:\Backup\file.txt' is denied."),
                @"E:\Backup"),
            "IOException は権限エラーとして誤分類しない");

        // 実際にコピー先サブフォルダの書き込みを拒否して、結果の案内が出ることを確かめる
        string src = D("perm_src"), dst = D("perm_dst");
        F(Path.Combine(src, "locked_dir", "a.txt"), "hello");
        F(Path.Combine(src, "ok.txt"), "world");
        string deniedSub = D(Path.Combine("perm_dst", "locked_dir"));

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User;
        if (user == null) return;

        var di = new DirectoryInfo(deniedSub);
        var denyRule = new FileSystemAccessRule(user, FileSystemRights.Write | FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny);
        var sec = di.GetAccessControl();
        sec.AddAccessRule(denyRule);
        di.SetAccessControl(sec);
        try
        {
            var res = M(new[] { (src, dst) }, options: new BackupOptions { UseShadowCopy = false, KeepVersions = false }).ExecuteAllWithResult();
            var tr = res.TaskResults[0];
            Check(File.Exists(Path.Combine(dst, "ok.txt")), "権限のあるファイルは問題なくコピーされる");
            Check(tr.Errors == 1, $"書き込み拒否の 1 件がエラーとして数えられる（{tr.Errors}）");
            Check(tr.Message.Contains("コピー先へのアクセスが拒否されたファイル 1 件") && tr.Message.Contains("locked_dir"),
                $"結果メッセージに書き込み権限エラーの案内と代表フォルダが含まれる（{tr.Message}）");
        }
        finally
        {
            var restore = di.GetAccessControl();
            restore.RemoveAccessRule(denyRule);
            di.SetAccessControl(restore);
        }
    }
}
