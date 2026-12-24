using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Xml.Linq;
using FilesBackup.Models;
using FilesBackup.Services;
using TaskRunLevel = Microsoft.Win32.TaskScheduler.TaskRunLevel;
using TaskService = Microsoft.Win32.TaskScheduler.TaskService;

namespace EngineTests;

// Microsoft Store 版（allowElevation なし）で使えない機能の判定と、以前の設定からの移行
internal static partial class Program
{
    private static void AsEdition(bool store, Action body)
    {
        var before = AppEdition.IsStoreOverride;
        AppEdition.IsStoreOverride = store;
        try { body(); }
        finally { AppEdition.IsStoreOverride = before; }
    }

    private static bool[] ElevatedFeatures() => new[]
    {
        AppEdition.CanRestartElevated, AppEdition.CanRunTaskHighest, AppEdition.CanUseShadowCopy, AppEdition.CanSwitchMachineMode,
    };

    private static void StoreEditionFeatures()
    {
        Check(AppEdition.IsStore == PackageInfo.IsPackaged, "差し替えていなければ、実際のパッケージの状態で判定する");
        AsEdition(store: true, () => Check(AppEdition.IsStore && ElevatedFeatures().All(x => !x), "Store 版では、昇格が前提の機能をすべて使えない"));
        AsEdition(store: false, () => Check(!AppEdition.IsStore && ElevatedFeatures().All(x => x), "パッケージ化していない版では、すべて使える"));
    }

    private static void StoreManifestCapabilities()
    {
        var capabilities = XDocument.Load(Path.Combine(RepositoryRoot(), "packaging", "AppxManifest.xml"))
            .Descendants().Where(e => e.Name.LocalName == "Capability").Select(e => (string?)e.Attribute("Name")).ToList();
        Check(capabilities.SequenceEqual(new[] { "runFullTrust" }),
            $"マニフェストの capability は runFullTrust だけ（{string.Join(", ", capabilities)}）");
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    private static void StoreScheduleRunLevel()
    {
        using var ts = new TaskService();
        TaskRunLevel LevelOf(bool? highest) => SchedulerService.BuildDefinition(ts,
            new ScheduleConfig { Frequency = "毎日", RunWithHighestPrivileges = highest }, @"C:\x\FilesBackup.exe").Principal.RunLevel;

        foreach (bool? value in new bool?[] { null, true, false })
        {
            string label = value?.ToString() ?? "null";
            var desktop = value == false ? TaskRunLevel.LUA : TaskRunLevel.Highest;
            AsEdition(store: true, () => Check(LevelOf(value) == TaskRunLevel.LUA, $"Store 版は標準権限のタスクにする（設定値 {label}）"));
            AsEdition(store: false, () => Check(LevelOf(value) == desktop, $"パッケージ化していない版は設定どおり（設定値 {label}）"));
        }
    }

    private static void StoreScheduleMigration()
    {
        string path = AppPaths.ScheduleConfigPath;
        string? original = File.Exists(path) ? File.ReadAllText(path) : null;
        try
        {
            foreach (string value in new[] { "null", "true" })
            {
                string json = "{\"Frequency\":\"毎週\",\"Time\":\"17:17:00\",\"DaysOfWeek\":[0,3],\"RunWithHighestPrivileges\":" + value + ",\"WakeToRun\":true}";
                F(path, json);
                AsEdition(store: true, () =>
                {
                    var config = ConfigStore.LoadSchedule()!;
                    Check(!config.EffectiveHighest && config.RequestsHighest && File.ReadAllText(path) == json,
                        $"Store 版：以前の設定（{value}）は標準権限として扱い、読み込んだだけでは書き換えない");
                    ConfigStore.SaveSchedule(config);
                    var saved = ConfigStore.LoadSchedule()!;
                    Check(saved.RunWithHighestPrivileges == false && !saved.RequestsHighest, $"Store 版：保存すると false にする（{value}）");
                    Check(saved.Frequency == "毎週" && saved.Time == new TimeSpan(17, 17, 0) && saved.DaysOfWeek!.Count == 2 && saved.WakeToRun,
                        $"Store 版：ほかの項目はそのまま（{value}）");
                });
                AsEdition(store: false, () =>
                {
                    F(path, json);
                    var config = ConfigStore.LoadSchedule()!;
                    bool? before = config.RunWithHighestPrivileges;
                    ConfigStore.SaveSchedule(config);
                    var saved = ConfigStore.LoadSchedule()!;
                    Check(saved.RunWithHighestPrivileges == before && saved.EffectiveHighest, $"パッケージ化していない版は設定値を変えない（{value}）");
                });
            }
        }
        finally
        {
            if (original != null) File.WriteAllText(path, original);
            else File.Delete(path);
        }
    }

    private static void StoreLockedFiles()
    {
        string src = D("store_locked_src"), dst = D("store_locked_dst");
        string locked = F(Path.Combine(src, "locked.txt"));
        F(Path.Combine(src, "free.txt"));
        var options = new BackupOptions { UseShadowCopy = true, KeepVersions = false };

        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            AsEdition(store: true, () =>
            {
                string message = M(new[] { (src, dst) }, options: options).ExecuteAllWithResult().TaskResults[0].Message;
                Check(File.Exists(Path.Combine(dst, "free.txt")) && !File.Exists(Path.Combine(dst, "locked.txt")),
                    "Store 版：使用中のファイルはスナップショットを使わずに飛ばし、ほかはコピーする");
                Check(message.Contains("使用中でコピーできなかったファイル 1 件") && message.Contains("アプリを閉じて") &&
                      !message.Contains("管理者") && !message.Contains("スナップショット"),
                    $"Store 版：できない操作を案内しない（{message}）");
            });
        }
        Check(options.UseShadowCopy, "スナップショットの設定値は変えない");

        AsEdition(store: false, () => Check(
            BackupManager.LockedFilesHint(true).Contains("管理者権限で動く自動実行") && BackupManager.LockedFilesHint(false).Contains("オンにすると"),
            "パッケージ化していない版の案内は変えない"));
    }

    private static void StoreLeavesMachineMode()
    {
        string user = D("lm_user"), machine = Path.Combine(_root, "lm_machine");
        ConfigStore.Write(Path.Combine(user, "Config", "options_config.json"), new BackupOptions { MirrorMode = true });
        ConfigStore.Write(Path.Combine(user, "Config", "schedule_config.json"), new ScheduleConfig { RunWithHighestPrivileges = true });
        ConfigStore.Write(Path.Combine(user, "Config", "alert_config.json"),
            new AlertConfig { SmtpHost = "smtp.example.test", SmtpPasswordProtected = Secrets.Protect("mail-pw", DataProtectionScope.CurrentUser) });
        F(Path.Combine(user, "history.json"), "[{\"Trigger\":\"auto\"}]");
        F(Path.Combine(user, "network_drives.json"), "{\"Z\":\"\\\\\\\\nas\\\\share\"}");
        AppPaths.EnableMachineMode(user, machine);

        bool Mode(bool store, string u)
        {
            bool result = false;
            AsEdition(store, () => result = AppPaths.ResolveMachineMode(u, machine));
            return result;
        }
        string Snapshot(string dir) => string.Join("\n", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Order()
            .Select(p => $"{p}|{File.GetLastWriteTimeUtc(p).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}"));

        // 1. 有効な PC で Store 版を起動しても、勝手に切り替えず、共有設定をそのまま使う
        string before = Snapshot(machine);
        Check(Mode(true, user) && Mode(false, user), "管理者運用モードが有効なら、Store 版も共有設定を読み取って使う");
        Check(!AppPaths.ResolveMachineMode(user, Path.Combine(_root, "lm_none")), "印が無ければ通常の保存先");

        // 2. このユーザーだけやめる（履歴などがまだ無いユーザー）
        string other = D("lm_other");
        ConfigStore.Write(Path.Combine(other, "Config", "options_config.json"), new BackupOptions { MirrorMode = false });
        var lost = AppPaths.LeaveMachineMode(other, machine);
        var alert = ConfigStore.Read<AlertConfig>(Path.Combine(other, "Config", "alert_config.json"))!;
        Check(lost.Count == 0 && ConfigStore.Read<BackupOptions>(Path.Combine(other, "Config", "options_config.json"))!.MirrorMode &&
              ConfigStore.Read<ScheduleConfig>(Path.Combine(other, "Config", "schedule_config.json"))!.RunWithHighestPrivileges == true &&
              alert.SmtpHost == "smtp.example.test",
            "共有設定をユーザーの保存先に引き継ぐ");
        Check(Secrets.Unprotect(alert.SmtpPasswordProtected) == "mail-pw" && !IsMachineScoped(alert.SmtpPasswordProtected),
            "パスワードはユーザー単位で暗号化し直す");
        Check(File.ReadAllText(Path.Combine(other, "history.json")).Contains("auto") && File.ReadAllText(Path.Combine(other, "network_drives.json")).Contains("nas"),
            "履歴とネットワークドライブの控えは、無ければ引き継ぐ");
        Check(Snapshot(machine) == before, "共有設定・履歴・印のファイルは、変更も削除もしない");
        Check(!Mode(true, other) && Mode(true, user), "やめたユーザーだけ通常の保存先になり、ほかのユーザーは共有設定のまま");
        Check(Mode(false, other), "パッケージ化していない版の動作は変わらない");

        // 3. ユーザー側に既にある履歴は上書きしない
        string own = D("lm_own");
        F(Path.Combine(own, "history.json"), "[{\"Trigger\":\"manual\"}]");
        AppPaths.LeaveMachineMode(own, machine);
        Check(File.ReadAllText(Path.Combine(own, "history.json")).Contains("manual"), "ユーザーの履歴があれば上書きしない");

        // 4. 共有設定を読めないときは、空の設定に切り替えない
        string denied = D("lm_denied");
        ConfigStore.Write(Path.Combine(denied, "Config", "options_config.json"), new BackupOptions { VersionRetentionDays = 77 });
        var config = new DirectoryInfo(Path.Combine(machine, "Config"));
        using var identity = WindowsIdentity.GetCurrent();
        var rule = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = config.GetAccessControl();
        security.AddAccessRule(rule);
        config.SetAccessControl(security);
        try
        {
            bool failed = false;
            try { AppPaths.LeaveMachineMode(denied, machine); } catch (UnauthorizedAccessException) { failed = true; }
            Check(failed && Mode(true, denied) &&
                  ConfigStore.Read<BackupOptions>(Path.Combine(denied, "Config", "options_config.json"))!.VersionRetentionDays == 77,
                "共有設定を読めなければエラーにし、切り替えもユーザーの設定の変更もしない");
        }
        finally
        {
            security.RemoveAccessRule(rule);
            config.SetAccessControl(security);
        }

        // 5. 印だけが残っていて共有設定が無いとき
        string flagOnly = Path.Combine(_root, "lm_flag_only"), stranded = D("lm_stranded");
        F(Path.Combine(flagOnly, "machine_mode.flag"));
        AppPaths.LeaveMachineMode(stranded, flagOnly);
        AsEdition(store: true, () => Check(!AppPaths.ResolveMachineMode(stranded, flagOnly), "共有設定が無く印だけでも、通常の保存先に移れる"));
    }
}
