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

    private static void AsMachineMode(Action body)
    {
        AppPaths.MachineModeOverride = true;
        try { body(); }
        finally { AppPaths.MachineModeOverride = null; }
    }

    private static bool Denied(Action save)
    {
        try { save(); return false; }
        catch (UnauthorizedAccessException) { return true; }
    }

    // テスト用の保存先（書き込みの権限はある）を共有設定に見立てて、権限に頼らずに断ることを確かめる
    private static void StoreSharedConfigReadOnly()
    {
        string aside = AppPaths.ConfigDir + "_aside";
        bool hadConfig = Directory.Exists(AppPaths.ConfigDir);
        if (hadConfig) Directory.Move(AppPaths.ConfigDir, aside);
        var history = Logger.LoadHistory();
        var alertState = ConfigStore.LoadAlertState();
        var remembered = NetworkPaths.Remembered.ToDictionary(kv => kv.Key, kv => kv.Value);

        var highest = new ScheduleConfig { Frequency = "毎日", RunWithHighestPrivileges = true };
        var saves = new (string Name, string Path, Action Save)[]
        {
            ("バックアップ設定", AppPaths.BackupConfigPath, () => ConfigStore.SaveTasks(new() { new() { Source = @"E:\", Destination = @"Z:\" } })),
            ("除外設定", AppPaths.IgnoreConfigPath, () => ConfigStore.SaveIgnore(new IgnoreConfig())),
            ("スケジュール", AppPaths.ScheduleConfigPath, () => ConfigStore.SaveSchedule(highest)),
            ("オプション", AppPaths.OptionsConfigPath, () => ConfigStore.SaveOptions(new BackupOptions { MirrorMode = true })),
            ("通知", AppPaths.AlertConfigPath, () => ConfigStore.SaveAlert(new AlertConfig { SmtpHost = "smtp.example.test" })),
            ("暗号化アーカイブ", AppPaths.ArchiveConfigPath, () => ConfigStore.SaveArchive(new ArchiveConfig { Enabled = true })),
            ("インポート", AppPaths.BackupConfigPath, () => ConfigStore.ApplyBundle(new SettingsBundle { Tasks = new(), Ignore = new(), Options = new(), Schedule = highest })),
            ("エクスポート先に共有設定のフォルダを選んだとき", Path.Combine(AppPaths.ConfigDir, "export.json"), () => ConfigStore.Export(Path.Combine(AppPaths.ConfigDir, "export.json"))),
        };
        string legacyDir = AppPaths.LegacyConfigDir;
        bool createdLegacy = !Directory.Exists(legacyDir);
        try
        {
            F(Path.Combine(legacyDir, "ignore_config.json"), "{}");
            AsMachineMode(() => AsEdition(store: true, () =>
            {
                Check(AppPaths.IsConfigReadOnly, "管理者運用モードの共有設定は、Store 版では読み取り専用");

                // 1. 共有側にまだ無いファイル（%ProgramData% の既定の権限では、標準ユーザーでも作れてしまう）
                foreach (var (name, _, save) in saves)
                    Check(Denied(save) && !Directory.Exists(AppPaths.ConfigDir), $"新しく作る保存を断り、フォルダも一時ファイルも作らない（{name}）");
                Check(highest.RunWithHighestPrivileges == true, "保存を断ったときは、渡されたスケジュールの設定も書き換えない");

                AppPaths.MigrateLegacyConfig();
                NetworkPaths.SetRemembered(new Dictionary<string, string> { ["Q"] = @"\\nas\share" });
                Check(!Directory.Exists(AppPaths.ConfigDir), "起動時の設定の移行と、ネットワークドライブの控えも、共有設定には書かない");
                Check(NetworkPaths.Remembered.ContainsKey("Q"), "ネットワークドライブの割り当ては、このプロセスの中では使える");

                // 2. すでにあるファイル（管理者として動いていれば、権限の上では上書きできる）
                string Original(string path) => path == AppPaths.BackupConfigPath ? "[ ]" : "{ }";
                foreach (var (_, path, _) in saves) F(path, Original(path));
                foreach (var (name, path, save) in saves)
                    Check(Denied(save) && File.ReadAllText(path) == Original(path), $"上書きする保存を断り、内容を変えない（{name}）");
                Check(Directory.GetFiles(AppPaths.ConfigDir).Length == saves.Select(s => s.Path).Distinct().Count(), "一時ファイルを残さない");

                // 3. 履歴・ログ・ユーザーごとの設定は対象外
                string marker = "read-only-" + Guid.NewGuid().ToString("N");
                Logger.Info(marker);
                Check(File.ReadAllText(Logger.GetLogPath()).Contains(marker), "ログは書ける");
                Logger.SaveHistory(new List<BackupResult> { new() { Trigger = "auto", Timestamp = DateTime.Now } });
                Check(Logger.LoadHistory().Count == 1, "履歴は書ける");
                Check(!Denied(() => ConfigStore.SaveAlertState(new AlertState())) && !Denied(() => ConfigStore.SaveAppSettings(ConfigStore.LoadAppSettings())),
                    "通知済みの状態（Logs）と、ユーザーごとのアプリの設定は書ける");
                string outside = Path.Combine(_root, "read_only_export.json");
                ConfigStore.Write(outside, new BackupOptions());
                Check(File.Exists(outside), "共有設定の外へのエクスポートはできる");

                // 4. このユーザーの保存先への切り替え（移行先は断らず、共有側は変えない）
                File.WriteAllText(AppPaths.AlertConfigPath, "{\"SmtpHost\":\"smtp.example.test\",\"SmtpPasswordProtected\":\"" +
                    Secrets.Protect("mail-pw", DataProtectionScope.LocalMachine) + "\"}");
                string sharedAlert = File.ReadAllText(AppPaths.AlertConfigPath), user = D("ro_user");
                AppPaths.LeaveMachineMode(user, AppPaths.DataDir);
                var moved = ConfigStore.Read<AlertConfig>(Path.Combine(user, "Config", "alert_config.json"))!;
                Check(moved.SmtpHost == "smtp.example.test" && Secrets.Unprotect(moved.SmtpPasswordProtected) == "mail-pw" && !IsMachineScoped(moved.SmtpPasswordProtected) &&
                      File.ReadAllText(Path.Combine(user, "Config", "options_config.json")) == Original(AppPaths.OptionsConfigPath),
                    "このユーザーの保存先への切り替えは、これまでどおりできる");
                Check(File.ReadAllText(AppPaths.AlertConfigPath) == sharedAlert, "切り替えても共有設定は変えない");
            }));

            // 5. 書き込める状態では、これまでどおり保存する
            void SavesAll(string label)
            {
                Directory.Delete(AppPaths.ConfigDir, true);
                Check(!AppPaths.IsConfigReadOnly && saves.All(s => !Denied(s.Save) && File.Exists(s.Path)), label);
            }
            AsMachineMode(() => AsEdition(store: false, () => SavesAll("管理者運用モードを切り替えられる版は、共有設定に保存できる")));
            AsEdition(store: true, () => SavesAll("Store 版でも、通常の保存先には保存できる"));
            AsEdition(store: false, () => SavesAll("パッケージ化していない版の通常の保存先にも保存できる"));
        }
        finally
        {
            if (createdLegacy) Directory.Delete(legacyDir, true);
            else File.Delete(Path.Combine(legacyDir, "ignore_config.json"));
            if (Directory.Exists(AppPaths.ConfigDir)) Directory.Delete(AppPaths.ConfigDir, true);
            if (hadConfig) Directory.Move(aside, AppPaths.ConfigDir);
            Logger.SaveHistory(history);
            ConfigStore.SaveAlertState(alertState);
            NetworkPaths.SetRemembered(remembered);
        }
    }

    // 実際のタスク（FilesBackupAutoTask）には触れず、使い捨ての名前で確かめる
    private static void LegacyTaskOfOtherExecutable()
    {
        string exe = PackageInfo.LaunchPath, oldExe = Path.Combine(_root, "OldFilesBackup", "FilesBackup.exe");
        string id = Guid.NewGuid().ToString("N")[..8], name = "FilesBackupTestCur_" + id, legacy = "FilesBackupTestOld_" + id;
        var config = new ScheduleConfig { Frequency = "起動時", RunWithHighestPrivileges = false, AcPowerOnly = false };
        SchedulerService.TaskStatusInfo Status() => SchedulerService.GetStatus(name, legacy);
        string Notes(SchedulerService.TaskStatusInfo s) => string.Join("\n", SchedulerService.StatusNotes(s));

        Check(SchedulerService.ClassifyLegacyTask($"\"{exe.ToUpperInvariant()}\"", exe) == SchedulerService.LegacyTaskKind.SameExecutable, "同じ実行ファイルなら、保存で置き換わる");
        Check(new[] { oldExe, "", null }.All(p => SchedulerService.ClassifyLegacyTask(p, exe) == SchedulerService.LegacyTaskKind.OtherExecutable),
            "別の実行ファイル・確認できないものは、保存しても残る");
        try
        {
            // 旧タスクなし
            Check(!Status().Exists && SchedulerService.LegacyTaskWarning(Status()) == null, "旧タスクも新しいタスクも無ければ警告しない");
            SchedulerService.Register(config, exe, taskName: name, legacyTaskName: legacy);
            Check(Status() is { Exists: true, LegacyTask: SchedulerService.LegacyTaskKind.None } && SchedulerService.LegacyTaskWarning(Status()) == null && Notes(Status()) == "",
                "旧タスクが無ければ、保存した後も警告しない");
            SchedulerService.Unregister(name);

            // 別の実行ファイルの旧タスク：保存する前
            SchedulerService.Register(config, oldExe, taskName: legacy);
            var before = Status();
            string? warning = SchedulerService.LegacyTaskWarning(before);
            Check(before.Exists && before.IsLegacyTask && before.LegacyTask == SchedulerService.LegacyTaskKind.OtherExecutable && before.LegacyExecutablePath == oldExe,
                "保存する前に、別の実行ファイルの旧タスクと判定する");
            Check(warning != null && warning.Contains("置き換わりません") && warning.Contains("アンインストール") && warning.Contains($"タスク「{legacy}」を削除") && warning.Contains(oldExe),
                $"残ることと、対処（アンインストールかタスクの削除）を案内する（{warning}）");
            AsEdition(store: true, () => Check(!Notes(before with { RunLevel = "最高特権" }).Contains("登録し直してください"),
                "最高特権の旧タスクでも、保存すれば置き換わるとは案内しない"));
            L.Set(english: true);
            try
            {
                string en = SchedulerService.LegacyTaskWarning(before)!;
                Check(en.Contains("does not replace it") && en.Contains("Uninstall the earlier version") && en.Contains($"delete the task \"{legacy}\"") && !Notes(before).Contains('※'),
                    $"英語でも同じ内容を案内する（{en}）");
            }
            finally { L.Set(english: false); }

            // 保存した後・開き直したとき
            SchedulerService.Register(config, exe, taskName: name, legacyTaskName: legacy);
            var after = Status();
            Check(after.TaskName == name && !after.IsLegacyTask && !after.LegacyTaskRemaining && SchedulerService.LegacyTaskWarning(after) == warning,
                "保存した後も旧タスクが残っていれば、同じ警告を出す");
            Check(SchedulerService.LegacyTaskWarning(Status()) == warning, "状態を取り直しても、残っている間は警告する");
            SchedulerService.Unregister(legacy);
            Check(SchedulerService.LegacyTaskWarning(Status()) == null, "旧タスクを削除すれば警告しない");
            SchedulerService.Unregister(name);

            // 自分の実行ファイルの旧タスク：保存で置き換わる
            SchedulerService.Register(config, exe, taskName: legacy);
            var own = Status();
            Check(own.IsLegacyTask && own.LegacyTask == SchedulerService.LegacyTaskKind.SameExecutable && SchedulerService.LegacyTaskWarning(own) == null && Notes(own) == "",
                "自分の実行ファイルの旧タスクは、保存する前も警告しない");
            AsEdition(store: true, () => Check(Notes(own with { RunLevel = "最高特権" }).Contains("登録し直してください"),
                "自分の実行ファイルの最高特権のタスクは、これまでどおり保存し直すよう案内する"));
            SchedulerService.Register(config, exe, taskName: name, legacyTaskName: legacy);
            Check(Status() is { LegacyTask: SchedulerService.LegacyTaskKind.None } && !SchedulerService.GetStatus(legacy).Exists, "保存すると、自分の実行ファイルの旧タスクは置き換わる");
        }
        finally
        {
            foreach (string n in new[] { name, legacy })
                try { SchedulerService.Unregister(n); } catch { }
        }
    }
}
