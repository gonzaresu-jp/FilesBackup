using System.Text.Json;
using FilesBackup.Models;
using FilesBackup.Services;
using DaysOfTheWeek = Microsoft.Win32.TaskScheduler.DaysOfTheWeek;
using DailyTrigger = Microsoft.Win32.TaskScheduler.DailyTrigger;
using ExecAction = Microsoft.Win32.TaskScheduler.ExecAction;
using LogonTrigger = Microsoft.Win32.TaskScheduler.LogonTrigger;
using MonthlyTrigger = Microsoft.Win32.TaskScheduler.MonthlyTrigger;
using TaskDefinition = Microsoft.Win32.TaskScheduler.TaskDefinition;
using TaskService = Microsoft.Win32.TaskScheduler.TaskService;
using WeeklyTrigger = Microsoft.Win32.TaskScheduler.WeeklyTrigger;

namespace EngineTests;

/// <summary>
/// #74 提案3: 設定ごとのスケジュール・複数スケジュール。
/// タスクの定義は組み立てるだけで、実際のタスク スケジューラには登録しない（登録の手順は FakeTaskRegistry で確かめる）
/// </summary>
internal static partial class Program
{
    private const string ScheduleExe = @"C:\x\FilesBackup.exe";

    /// <summary>3.1.0 までの schedule_config.json の形（以前の版が読む値を確かめる）</summary>
    private sealed class OldScheduleConfig
    {
        public string Frequency { get; set; } = "毎日";
        public TimeSpan Time { get; set; }
        public List<DayOfWeek>? DaysOfWeek { get; set; }
        public bool? RunWithHighestPrivileges { get; set; }
        public bool AcPowerOnly { get; set; } = true;
        public bool WakeToRun { get; set; }
        public bool NotifyMissedRuns { get; set; } = true;
    }

    private sealed class FakeTaskRegistry : SchedulerService.ITaskRegistry
    {
        public readonly Dictionary<string, string> Tasks = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> OtherUsers = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Log = new();
        public readonly HashSet<string> Unverifiable = new(StringComparer.OrdinalIgnoreCase);   // 所有者を確認できない
        public string? FailOn, FailDeleteOn;

        public List<string> FindScheduleTasks(string baseName) =>
            Tasks.Keys.Where(n => SchedulerService.ScheduleIdFromTaskName(baseName, n) != null).ToList();
        public string? OtherUserOwner(string name) => OtherUsers.Contains(name) ? @"PC\bob" : null;
        public bool IsOwn(string name) => Tasks.ContainsKey(name) && !OtherUsers.Contains(name) && !Unverifiable.Contains(name);
        public string? ReadXml(string name) => Tasks.GetValueOrDefault(name);
        public void Register(string name, TaskDefinition definition)
        {
            if (name == FailOn) throw new UnauthorizedAccessException("denied");
            Tasks[name] = definition.XmlText;
            Log.Add("register " + name);
        }
        public void RegisterXml(string name, string xml) { Tasks[name] = xml; Log.Add("restore " + name); }
        public void Delete(string name)
        {
            if (name == FailDeleteOn) throw new UnauthorizedAccessException("denied");
            Tasks.Remove(name);
            Log.Add("delete " + name);
        }
    }

    private static ScheduleEntry Entry(string id, string frequency, params string[] times) => new()
    {
        Id = id,
        Frequency = frequency,
        Times = times.Select(t => TimeSpan.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToList(),
    };

    private static ScheduleConfig Schedules(params ScheduleEntry[] entries) =>
        new() { RunWithHighestPrivileges = false, Schedules = entries.ToList() };

    private static void WithScheduleFile(string? json, Action body)
    {
        string path = AppPaths.ScheduleConfigPath;
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (json == null) File.Delete(path);
            else File.WriteAllText(path, json);
            body();
        }
        finally
        {
            if (before == null) File.Delete(path);
            else File.WriteAllBytes(path, before);
        }
    }

    private static void ScheduleLegacyMigration()
    {
        // 以前の版が保存した3種類の設定。移行しても、同じ時刻・同じ対象（有効な設定すべて）で動く
        var cases = new (string Name, string Json, Func<TaskDefinition, bool> SameTriggers)[]
        {
            ("毎日", """{"Frequency":"毎日","Time":"03:30:00","DaysOfWeek":null,"RunWithHighestPrivileges":false,"AcPowerOnly":false,"WakeToRun":true,"NotifyMissedRuns":false}""",
                d => d.Triggers.Count == 1 && d.Triggers[0] is DailyTrigger { DaysInterval: 1 } t && t.StartBoundary.TimeOfDay == new TimeSpan(3, 30, 0)),
            ("毎週", """{"Frequency":"毎週","Time":"17:17:00","DaysOfWeek":[0,3],"RunWithHighestPrivileges":false,"AcPowerOnly":true,"WakeToRun":false,"NotifyMissedRuns":true}""",
                d => d.Triggers.Count == 1 && d.Triggers[0] is WeeklyTrigger { DaysOfWeek: DaysOfTheWeek.Sunday | DaysOfTheWeek.Wednesday } t &&
                     t.StartBoundary.TimeOfDay == new TimeSpan(17, 17, 0)),
            ("起動時", """{"Frequency":"起動時","Time":"00:00:00","DaysOfWeek":null,"RunWithHighestPrivileges":false,"AcPowerOnly":true,"WakeToRun":false,"NotifyMissedRuns":true}""",
                d => d.Triggers.Count == 1 && d.Triggers[0] is LogonTrigger),
        };

        using var ts = new TaskService();
        foreach (var (name, json, sameTriggers) in cases)
        {
            var old = JsonSerializer.Deserialize<OldScheduleConfig>(json)!;
            WithScheduleFile(json, () =>
            {
                var config = ConfigStore.LoadSchedule()!;
                Check(config.Schedules is [{ Id: ScheduleEntries.DefaultId, Enabled: true, TaskIds: null } only] && only.Frequency == name &&
                      only.Times.SequenceEqual(new[] { old.Time }) && (only.DaysOfWeek ?? new()).SequenceEqual(old.DaysOfWeek ?? new()),
                    $"{name}: 同じ頻度・時刻・曜日の、すべての設定が対象のスケジュール1つになる");
                Check(config.AcPowerOnly == old.AcPowerOnly && config.WakeToRun == old.WakeToRun && config.NotifyMissedRuns == old.NotifyMissedRuns &&
                      config.RunWithHighestPrivileges == old.RunWithHighestPrivileges, $"{name}: 実行の条件をそのまま引き継ぐ");
                Check(File.ReadAllText(AppPaths.ScheduleConfigPath) == json, $"{name}: 読み込んだだけではファイルを書き換えない");

                var defs = SchedulerService.BuildDefinitions(ts, config, ScheduleExe, "Base");
                Check(defs.Count == 1 && defs[0].Name == "Base", $"{name}: 保存し直すと、以前と同じ名前のタスクを置き換える（二重に登録しない）");
                Check(sameTriggers(defs[0].Definition), $"{name}: トリガーの種類・時刻・曜日が以前と同じ");
                var action = (ExecAction)defs[0].Definition.Actions[0];
                Check(action.Path == ScheduleExe && action.Arguments == "auto --schedule default" && action.Arguments.Split(' ')[0] == "auto",
                    $"{name}: 引数の先頭は auto のまま（以前の版に戻しても自動実行になる）");

                // 保存した後のファイルを、以前の版がそのまま読める
                ConfigStore.SaveSchedule(config);
                var asOld = JsonSerializer.Deserialize<OldScheduleConfig>(File.ReadAllText(AppPaths.ScheduleConfigPath))!;
                Check(asOld.Frequency == old.Frequency && asOld.Time == old.Time && (asOld.DaysOfWeek ?? new()).SequenceEqual(old.DaysOfWeek ?? new()),
                    $"{name}: 保存した後も、以前の版が同じ頻度・時刻・曜日を読める");
                Check(ConfigStore.LoadSchedule()!.Schedules is [{ Id: ScheduleEntries.DefaultId, TaskIds: null }], $"{name}: 保存と読み込みを繰り返しても増えない");
            });
        }

        // 以前の版で保存し直すと Schedules が消える。そのときは、直下の値（以前の版で変えた内容）を使う
        WithScheduleFile("""{"Frequency":"毎日","Time":"06:00:00","Schedules":[]}""", () =>
            Check(ConfigStore.LoadSchedule()!.Schedules is [{ Frequency: "毎日" } e] && e.Times[0] == new TimeSpan(6, 0, 0), "Schedules が空なら直下の値を使う"));
        WithScheduleFile("""{"Frequency":"毎日","Time":"06:00:00","Schedules":[{"Id":"a1","Frequency":"毎週","Times":["07:00:00"],"DaysOfWeek":[1]}]}""", () =>
            Check(ConfigStore.LoadSchedule()!.Schedules is [{ Id: "a1", Frequency: "毎週" }], "Schedules があれば直下の値より優先する"));
        WithScheduleFile(null, () => Check(ConfigStore.LoadSchedule() == null, "設定ファイルが無ければ null のまま"));

        // 予定時刻の計算も以前と同じ（取りこぼしの判定に使う）
        var weekly = new ScheduleConfig { Frequency = "毎週", Time = new TimeSpan(17, 17, 0), DaysOfWeek = new() { DayOfWeek.Sunday, DayOfWeek.Wednesday } };
        var now = new DateTime(2026, 11, 26, 10, 0, 0);
        Check(SchedulerService.LastScheduledOccurrence(ScheduleEntries.Normalize(weekly), now) == new DateTime(2026, 11, 25, 17, 17, 0), "移行しても直近の予定時刻が同じ");
    }

    private static void ScheduleLegacyTaskRunsEverything()
    {
        string a = D("sl_a"), b = D("sl_b"), off = D("sl_off"), da = D("sl_da"), db = D("sl_db"), doff = D("sl_doff");
        foreach (string s in new[] { a, b, off }) F(Path.Combine(s, "f.txt"));
        var tasks = new List<BackupTask>
        {
            new() { Source = a, Destination = da },
            new() { Source = b, Destination = db },
            new() { Source = off, Destination = doff, Enabled = false },
        };
        BackupTaskIds.Ensure(tasks);

        // 更新しただけで、保存し直していない（登録済みのタスクの引数は auto だけ）
        Check(AutoRunPolicy.ParseScheduleId(new[] { ScheduleExe, "auto" }) == null, "以前の版が登録したタスク（auto だけ）は、スケジュールの指定なし");
        var narrowed = Schedules(Entry("default", "毎日", "03:00:00"));
        narrowed.Schedules![0].TaskIds = new() { tasks[0].Id! };
        foreach (var (name, id, config) in new (string, string?, ScheduleConfig?)[]
                 {
                     ("以前の版が登録したタスク", null, null),
                     ("以前の版が登録したタスク（対象を選んだが、登録し直せていない）", null, narrowed),
                     ("移行して登録し直したタスク", "default", ScheduleEntries.Normalize(new ScheduleConfig { Frequency = "毎日", Time = new TimeSpan(3, 0, 0) })),
                 })
        {
            foreach (string d in new[] { da, db, doff }) { Directory.Delete(d, true); Directory.CreateDirectory(d); }
            var target = ScheduleTargets.Resolve(id, config, tasks);
            var r = new BackupManager { Tasks = tasks, Options = new BackupOptions { UseShadowCopy = false } }.ExecuteAllWithResult(trigger: "auto", scope: target.Scope);
            Check(target.Status == ScheduleTargets.Status.Ok && File.Exists(Path.Combine(da, "f.txt")) && File.Exists(Path.Combine(db, "f.txt")) &&
                  !File.Exists(Path.Combine(doff, "f.txt")) && r.FilesCopied == 2 && !r.Partial, $"{name}: 有効な設定をすべて実行する");
        }
    }

    private static void ScheduleTriggersAndValidation()
    {
        using var ts = new TaskService();
        TaskDefinition Def(ScheduleEntry e) => SchedulerService.BuildDefinition(ts, Schedules(e), ScheduleExe, e);

        var many = Def(Entry("m1", "毎日", "18:00:00", "09:00:00", "12:30:00", "09:00:00"));
        Check(many.Triggers.Count == 3 && many.Triggers.All(t => t is DailyTrigger) &&
              many.Triggers.Select(t => t.StartBoundary.TimeOfDay).SequenceEqual(new[] { new TimeSpan(9, 0, 0), new TimeSpan(12, 30, 0), new TimeSpan(18, 0, 0) }),
            "1日に複数回：時刻ごとにトリガーを作り、同じ時刻は1つにする");
        Check(many.Triggers.All(t => t.StartBoundary > DateTime.Now), "どの時刻も、登録した直後には実行しない（開始境界が未来）");
        Check(((ExecAction)many.Actions[0]).Arguments == "auto --schedule m1", "起動の引数にスケジュールの識別子を付ける");

        var week = Entry("w1", "毎週", "22:00:00", "05:00:00");
        week.DaysOfWeek = new() { DayOfWeek.Tuesday, DayOfWeek.Friday };
        Check(Def(week).Triggers.OfType<WeeklyTrigger>().Count(t => t.DaysOfWeek == (DaysOfTheWeek.Tuesday | DaysOfTheWeek.Friday)) == 2, "毎週：曜日と複数の時刻（日曜は入らない）");

        var month = Entry("n1", "毎月", "01:00:00");
        month.DaysOfMonth = new() { 15, 1 };
        var monthly = Def(month).Triggers.OfType<MonthlyTrigger>().Single();
        Check(monthly.DaysOfMonth.SequenceEqual(new[] { 1, 15 }) && !monthly.RunOnLastDayOfMonth &&
              monthly.MonthsOfYear == Microsoft.Win32.TaskScheduler.MonthsOfTheYear.AllMonths, "毎月：選んだ日・すべての月");
        var lastDay = Entry("n2", "毎月", "01:00:00");
        lastDay.LastDayOfMonth = true;
        var lastDef = Def(lastDay);
        var lastTrigger = lastDef.Triggers.OfType<MonthlyTrigger>().Single();
        Check(lastTrigger.RunOnLastDayOfMonth && lastTrigger.DaysOfMonth.Length == 0 && lastDef.XmlText.Contains("<Day>Last</Day>") && !lastDef.XmlText.Contains("<Day>1</Day>"),
            "毎月：月末だけのときは、既定の 1 日が混ざらない");

        // 不完全な内容は登録しない
        var bad = new (string Name, ScheduleEntry Entry)[]
        {
            ("時刻が無い", Entry("x", "毎日")),
            ("時刻が 24 時以降", new ScheduleEntry { Id = "x", Times = { TimeSpan.FromHours(25) } }),
            ("毎週で曜日が無い", Entry("x", "毎週", "09:00:00")),
            ("毎月で日付が無い", Entry("x", "毎月", "09:00:00")),
            ("毎月で 32 日", new ScheduleEntry { Id = "x", Frequency = "毎月", Times = { TimeSpan.Zero }, DaysOfMonth = new() { 32 } }),
            ("対象が空", new ScheduleEntry { Id = "x", Times = { TimeSpan.Zero }, TaskIds = new() }),
            ("知らない頻度", Entry("x", "毎時", "09:00:00")),
            ("時刻が多すぎる", new ScheduleEntry { Id = "x", Times = Enumerable.Range(0, 25).Select(i => TimeSpan.FromMinutes(i)).ToList() }),
        };
        foreach (var (name, entry) in bad)
        {
            bool threw = false;
            try { Def(entry); } catch (InvalidOperationException) { threw = true; }
            Check(threw && ScheduleEntries.FindError(entry) != null, $"不完全なスケジュールは登録しない：{name}");
        }

        // 予定時刻
        DateTime At(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0);
        var three = Entry("t", "毎日", "09:00:00", "12:00:00", "18:00:00");
        Check(ScheduleEntries.LastOccurrence(three, At(2026, 12, 31, 13)) == At(2026, 12, 31, 12) &&
              ScheduleEntries.LastOccurrence(three, At(2026, 12, 31, 8)) == At(2026, 12, 30, 18), "複数の時刻：直近の予定を選ぶ");
        month.DaysOfMonth = new() { 31 };
        Check(ScheduleEntries.LastOccurrence(month, At(2026, 12, 30)) == At(2026, 10, 31, 1), "31 日：その日が無い月（11 月）には予定が無い");
        Check(ScheduleEntries.LastOccurrence(lastDay, At(2028, 3, 15)) == At(2028, 2, 29, 1) && ScheduleEntries.LastOccurrence(lastDay, At(2027, 3, 15)) == At(2027, 2, 28, 1),
            "月末：うるう年の 2 月も最後の日になる");
        Check(ScheduleEntries.LongestGapDays(three) == 1 && ScheduleEntries.LongestGapDays(week) == 4 && ScheduleEntries.LongestGapDays(lastDay) == 31 &&
              ScheduleEntries.LongestGapDays(month) == 61 && ScheduleEntries.LongestGapDays(Entry("l", "起動時")) == null, "予定の最大の間隔");
    }

    private static void ScheduleTargetSelection()
    {
        string a = D("st_a"), b = D("st_b"), c = D("st_c"), da = D("st_da"), db = D("st_db"), dc = D("st_dc"), arc = D("st_arc");
        foreach (string s in new[] { a, b, c }) F(Path.Combine(s, "f.txt"));
        var tasks = new List<BackupTask>
        {
            new() { Source = a, Destination = da, Archive = true },
            new() { Source = b, Destination = db, Archive = true },
            new() { Source = c, Destination = dc, Enabled = false },
        };
        BackupTaskIds.Ensure(tasks);
        string ia = tasks[0].Id!, ib = tasks[1].Id!, ic = tasks[2].Id!;

        var local = Entry("local", "毎日", "03:00:00");
        local.TaskIds = new() { ia };
        var nas = Entry("nas", "毎週", "22:00:00");
        nas.DaysOfWeek = new() { DayOfWeek.Sunday };
        nas.Name = "NAS";
        nas.TaskIds = new() { ib, ic, "deleted" };
        var config = Schedules(local, nas);

        Check(AutoRunPolicy.ParseScheduleId(new[] { "x", "auto", "--schedule", "nas" }) == "nas" && AutoRunPolicy.ParseScheduleId(new[] { "x", "auto", "--schedule" }) == "",
            "引数からスケジュールを読む（値が無ければ空）");

        BackupResult Run(string id, ArchiveConfig? archive = null) => new BackupManager { Tasks = tasks, Options = new BackupOptions { UseShadowCopy = false }, Archive = archive }
            .ExecuteAllWithResult(trigger: "auto", scope: ScheduleTargets.Resolve(id, config, tasks).Scope);

        var r1 = Run("local", new ArchiveConfig { Enabled = true, Folder = arc, PasswordProtected = Secrets.Protect("pw") });
        Check(File.Exists(Path.Combine(da, "f.txt")) && !File.Exists(Path.Combine(db, "f.txt")), "対象の設定だけを実行する");
        Check(r1.TaskResults.All(t => t.Source == a) && r1.Partial && r1.ScheduleIds is ["local"] && r1.ScheduleName == "毎日 03:00", "履歴には対象の設定だけを残し、どのスケジュールかを記録する");
        Check(ArchiveService.ListArchives(arc, a).Count == 1 && ArchiveService.ListArchives(arc, b).Count == 0, "暗号化アーカイブも対象の設定の分だけ作る");
        var saved = Logger.LoadHistory()[^1];
        Check(saved.Partial && saved.ScheduleIds is ["local"] && saved.ScheduleName == r1.ScheduleName, "履歴 JSON に保存・復元される");

        var nasTarget = ScheduleTargets.Resolve("nas", config, tasks);
        var r2 = Run("nas");
        Check(nasTarget.MissingTasks == 1 && File.Exists(Path.Combine(db, "f.txt")) && !File.Exists(Path.Combine(dc, "f.txt")) &&
              r2.TaskResults.Single(t => t.Source == c).Status == BackupManager.DisabledSkipStatus, "無効な設定は対象でもスキップし、削除済みの設定は除く");
        var report = new BackupManager { Tasks = tasks, Options = new BackupOptions() }.Validate(null, nasTarget.Scope);
        Check(report.Warnings.Any(w => w.Contains("無効な設定が 1 件")) && report.Errors.Count == 0, "事前の検証も対象だけにする");

        // 決められないとき
        nas.Enabled = false;
        var empty = Entry("empty", "毎日", "01:00:00");
        empty.TaskIds = new() { "deleted" };
        config.Schedules!.Add(empty);
        Check(ScheduleTargets.Resolve("nas", config, tasks).Status == ScheduleTargets.Status.Disabled, "無効にしたスケジュールは実行しない");
        Check(ScheduleTargets.Resolve("gone", config, tasks) is { Status: ScheduleTargets.Status.NotFound, Scope: null } &&
              ScheduleTargets.Resolve("", config, tasks).Status == ScheduleTargets.Status.NotFound &&
              ScheduleTargets.Resolve("local", null, tasks).Status == ScheduleTargets.Status.NotFound, "設定に無いスケジュールを、すべての設定の実行にすり替えない");
        Check(ScheduleTargets.Resolve("empty", config, tasks).Status == ScheduleTargets.Status.NoTargets &&
              ScheduleTargets.WithoutTargets(config, tasks) is [{ Id: "empty" }], "対象がすべて削除されたスケジュールを見つける");
        Check(ScheduleTargets.Uncovered(config, tasks) is [{ } only] && only.Id == ib, "どの有効なスケジュールにも入っていない有効な設定を見つける");
        config.Schedules.Add(Entry("all", "毎月", "00:00:00"));
        Check(ScheduleTargets.Uncovered(config, tasks).Count == 0, "すべての設定が対象のスケジュールがあれば、漏れは無い");

        // 取りこぼしをまとめて実行する範囲
        Check(ScheduleTargets.Combine(new[] { local, nas }) is { TaskIds: { } union, ScheduleIds: ["local", "nas"] } && union.SetEquals(new[] { ia, ib, ic, "deleted" }) &&
              ScheduleTargets.Combine(new[] { local, config.Schedules[^1] }).TaskIds == null, "複数のスケジュールの対象をまとめる");

        // 削除した設定を、開いていないスケジュールの対象からも除く
        var pruned = Schedules(Entry("p1", "毎日", "01:00:00"), Entry("p2", "毎日", "02:00:00"), Entry("p3", "毎日", "03:00:00"));
        pruned.Schedules![0].TaskIds = new() { ia, "deleted" };
        pruned.Schedules[1].TaskIds = new() { "deleted" };
        ScheduleTargets.RemoveMissing(pruned, tasks.Select(t => t.Id!).ToHashSet());
        Check(pruned.Schedules[0].TaskIds!.SequenceEqual(new[] { ia }) && pruned.Schedules[2].TaskIds == null &&
              ScheduleEntries.FindError(pruned.Schedules[0]) == null && ScheduleEntries.FindError(pruned.Schedules[1]) == "対象の設定がありません",
            "もう無い設定を対象から除き、1つも残らなければ誤りとして見つける（すべての設定が対象のものは変えない）");

        // ミラーモードの安全策は、対象外の設定も含めて判定する
        string m1 = D("st_m1"), m2 = D("st_m2"), md = D("st_md");
        F(Path.Combine(m1, "1.txt")); F(Path.Combine(m2, "2.txt"));
        var overlap = new List<BackupTask> { new() { Source = m1, Destination = md }, new() { Source = m2, Destination = md } };
        BackupTaskIds.Ensure(overlap);
        var mirror = new BackupManager { Tasks = overlap, Options = new BackupOptions { MirrorMode = true, KeepVersions = false, UseShadowCopy = false } };
        mirror.ExecuteAllWithResult();
        var one = Entry("one", "毎日", "01:00:00");
        one.TaskIds = new() { overlap[0].Id! };
        var rm = mirror.ExecuteAllWithResult(trigger: "auto", scope: ScheduleTargets.Resolve("one", Schedules(one), overlap).Scope);
        Check(rm.FilesDeleted == 0 && File.Exists(Path.Combine(md, "2.txt")), "一部の設定だけの実行でも、コピー先を共有する別の設定のファイルをミラーで削除しない");

        // 世代の保持期間も、コピー先を共有する対象外の設定に合わせる
        string v1 = D("st_v1"), v2 = D("st_v2"), vd = D("st_vd");
        F(Path.Combine(v1, "1.txt")); F(Path.Combine(v2, "2.txt"));
        string old = Path.Combine(vd, BackupManager.VersionsFolderName, DateTime.Now.AddDays(-10).ToString(VersionFolders.StampFormat, System.Globalization.CultureInfo.InvariantCulture));
        var shared = new List<BackupTask> { new() { Source = v1, Destination = vd, VersionRetentionDays = 3 }, new() { Source = v2, Destination = vd, VersionRetentionDays = 60 } };
        BackupTaskIds.Ensure(shared);
        one.TaskIds = new() { shared[0].Id! };
        BackupResult Scoped(List<BackupTask> list)
        {
            F(Path.Combine(old, "kept.txt"));
            return new BackupManager { Tasks = list, Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, UseShadowCopy = false } }
                .ExecuteAllWithResult(trigger: "auto", scope: ScheduleTargets.Resolve("one", Schedules(one), list).Scope);
        }
        Scoped(shared);
        bool keptWithOther = File.Exists(Path.Combine(old, "kept.txt"));
        Scoped(shared.Take(1).ToList());
        Check(keptWithOther && !File.Exists(Path.Combine(old, "kept.txt")), "一部の設定だけの実行でも、対象外の設定の長い保持期間を守る（その設定が無ければ削除する）");
    }

    private static void ScheduleTaskIdentifiers()
    {
        List<BackupTask> Load() => JsonSerializer.Deserialize<List<BackupTask>>("""[{"Source":"C:\\A","Destination":"D:\\A"},{"Source":"C:\\B","Destination":"D:\\B"}]""")!;
        var first = Load(); BackupTaskIds.Ensure(first);
        var again = Load(); again.Reverse(); BackupTaskIds.Ensure(again);
        Check(first[0].Id != first[1].Id && first[0].Id == again[1].Id && first[1].Id == again[0].Id, "識別子の無い以前の設定は、並べ替えても読み込むたびに同じ識別子になる");

        // コピー元を変えた後に、元のコピー元の設定を追加しても、識別子が重ならない
        first[0].Source = @"C:\Moved";
        first.Add(new BackupTask { Source = @"C:\A", Destination = @"D:\A" });
        string kept = first[0].Id!;
        BackupTaskIds.Ensure(first);
        Check(first[0].Id == kept && first.Select(t => t.Id).Distinct().Count() == 3, "コピー元を変えても識別子は変わらず、後から追加した設定と重ならない");
        var copied = new List<BackupTask> { new() { Id = "same", Source = "1", Destination = "2" }, new() { Id = "same", Source = "3", Destination = "4" } };
        BackupTaskIds.Ensure(copied);
        Check(copied[0].Id == "same" && copied[1].Id != "same", "手で書き換えて重複した識別子は、後の設定を付け直す");

        string path = AppPaths.BackupConfigPath;
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """[{"Source":"C:\\A","Destination":"D:\\A","Archive":true}]""");
            string id = ConfigStore.LoadTasks()[0].Id!;
            Check(!File.ReadAllText(path).Contains("\"Id\""), "読み込んだだけでは識別子を書き込まない");
            ConfigStore.PersistTaskIds();
            var saved = ConfigStore.LoadTasks()[0];
            Check(File.ReadAllText(path).Contains(id) && saved.Id == id && saved.Archive, "スケジュールの対象に選ぶときは、識別子をファイルに残す（ほかの項目は変えない）");
            Check(ConfigStore.CleanTasks(new[] { saved })[0].Id == id, "保存で整えても識別子を引き継ぐ");
        }
        finally
        {
            if (before == null) File.Delete(path); else File.WriteAllBytes(path, before);
        }

        // 手で書き換えたスケジュールの識別子（タスクの名前と引数に使うので、使える文字を限る）
        var odd = Schedules(Entry("a b\" /x", "毎日", "01:00:00"), Entry("ok", "毎日", "02:00:00"), Entry("ok", "毎日", "03:00:00"));
        ScheduleEntries.Normalize(odd);
        Check(odd.Schedules!.All(e => ScheduleEntries.IsValidId(e.Id)) && odd.Schedules!.Select(e => e.Id).Distinct().Count() == 3 && odd.Schedules![1].Id == "ok",
            "使えない・重複したスケジュールの識別子を付け直す");
        Check(ScheduleEntries.IsValidId(ScheduleEntries.NewId()) && !ScheduleEntries.IsValidId("") && !ScheduleEntries.IsValidId("A") && !ScheduleEntries.IsValidId(new string('a', 33)), "識別子の形式");
    }

    private static void ScheduleRegistrationPlan()
    {
        using var ts = new TaskService();
        const string name = "FilesBackupAutoTask_S-1-5-21-1001";
        List<(string, TaskDefinition)> Defs(ScheduleConfig c) => SchedulerService.BuildDefinitions(ts, c, ScheduleExe, name);
        void Apply(FakeTaskRegistry r, ScheduleConfig c, bool overwrite = false) => SchedulerService.ApplyRegistration(r, name, Defs(c), overwrite);

        Check(SchedulerService.ScheduleIdFromTaskName(name, name) == "default" && SchedulerService.ScheduleIdFromTaskName(name, name + "_ab12") == "ab12" &&
              SchedulerService.ScheduleIdFromTaskName(name, name + "9") == null && SchedulerService.ScheduleIdFromTaskName(name, name + "9_ab12") == null &&
              SchedulerService.ScheduleIdFromTaskName(name, SchedulerService.LegacyTaskName) == null,
            "タスクの名前とスケジュールの対応（SID が似た別のユーザーのタスクを含めない）");

        foreach (string badId in new[] { "", "a b", "A_1" })
        {
            bool rejected = false;
            try { Defs(Schedules(Entry(badId, "毎日", "03:00:00"))); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, $"タスクの名前と引数に使えない識別子（\"{badId}\"）のスケジュールは登録しない");
        }

        // 以前の版のタスクが1つある状態から、2つに増やす
        var reg = new FakeTaskRegistry { Tasks = { [name] = "<old/>", ["Unrelated"] = "<u/>", [name + "9"] = "<other user/>" } };
        var nas = Entry("nas1", "毎週", "22:00:00");
        nas.DaysOfWeek = new() { DayOfWeek.Sunday };
        var config = Schedules(Entry("default", "毎日", "03:00:00"), nas);
        Apply(reg, config);
        Check(reg.Tasks.Count == 4 && reg.Tasks[name].Contains("auto --schedule default") && reg.Tasks[name + "_nas1"].Contains("auto --schedule nas1"),
            "スケジュールごとに別のタスクを登録し、以前のタスクは置き換える");

        // 無効・削除
        nas.Enabled = false;
        Apply(reg, config);
        Check(!reg.Tasks.ContainsKey(name + "_nas1") && reg.Tasks.ContainsKey(name), "無効にしたスケジュールのタスクは削除する");
        nas.Enabled = true;
        Apply(reg, Schedules(nas));
        Check(!reg.Tasks.ContainsKey(name) && reg.Tasks.ContainsKey(name + "_nas1"), "以前から移行したスケジュールを削除すると、そのタスクも削除する");
        Check(reg.Tasks["Unrelated"] == "<u/>" && reg.Tasks[name + "9"] == "<other user/>", "関係の無いタスク・別のユーザーのタスクには触らない");

        bool threw = false;
        nas.Enabled = false;
        try { Apply(reg, Schedules(nas)); } catch (InvalidOperationException) { threw = true; }
        Check(threw && reg.Tasks.ContainsKey(name + "_nas1"), "すべて無効なら登録せず、今のタスクも消さない（解除は別の操作）");
        nas.Enabled = true;

        // 途中で失敗したら元に戻す
        var partial = new FakeTaskRegistry { Tasks = { [name] = "<old/>", [name + "_stale"] = "<stale/>" }, FailOn = name + "_nas1" };
        threw = false;
        try { Apply(partial, config); } catch (UnauthorizedAccessException) { threw = true; }
        Check(threw && partial.Tasks.Count == 2 && partial.Tasks[name] == "<old/>" && partial.Tasks[name + "_stale"] == "<stale/>",
            "途中で登録に失敗したら、登録済みの分を元の内容に戻し、ほかのタスクも消さない");
        partial.FailOn = null;
        partial.Tasks.Clear();
        partial.FailOn = name + "_nas1";
        try { Apply(partial, config); } catch (UnauthorizedAccessException) { }
        Check(partial.Tasks.Count == 0, "元が未登録なら、途中まで登録したタスクを残さない");

        // 不要なタスクを削除できないとき（以前の版が管理者として登録した default を、標準権限で削除しようとした など）
        var locked = new FakeTaskRegistry { Tasks = { [name] = "<admin/>", [name + "_a"] = "<a/>", [name + "_nas1"] = "<nas-old/>" }, FailDeleteOn = name };
        threw = false;
        try { Apply(locked, Schedules(nas)); } catch (UnauthorizedAccessException) { threw = true; }
        Check(threw && locked.Tasks.Count == 3 && locked.Tasks[name] == "<admin/>" && locked.Tasks[name + "_a"] == "<a/>" && locked.Tasks[name + "_nas1"] == "<nas-old/>",
            "不要なタスクを削除できなければ失敗として知らせ、登録・削除した分を元に戻す");
        var unverified = new FakeTaskRegistry { Tasks = { [name] = "<x/>", [name + "_a"] = "<a/>" }, Unverifiable = { name, name + "_a" } };
        Apply(unverified, Schedules(nas));
        Check(!unverified.Tasks.ContainsKey(name) && unverified.Tasks.ContainsKey(name + "_a"), "このユーザーの名前のタスクは、所有者を確認できなくても残さない（識別子の付いたものは残す）");
        var foreign = new FakeTaskRegistry { Tasks = { [name] = "<bob/>" }, OtherUsers = { name } };
        threw = false;
        try { Apply(foreign, Schedules(nas)); } catch (SchedulerService.TaskOwnedByOtherUserException) { threw = true; }
        Check(threw && foreign.Log.Count == 0, "不要になったタスクが別のユーザーのものなら、黙って削除せずに確認を求める");

        // 別のユーザーのタスク
        var others = new FakeTaskRegistry { Tasks = { [name + "_nas1"] = "<bob/>", [name + "_old"] = "<bob2/>" }, OtherUsers = { name + "_nas1", name + "_old" } };
        threw = false;
        try { Apply(others, config); } catch (SchedulerService.TaskOwnedByOtherUserException ex) { threw = ex.Owner == @"PC\bob"; }
        Check(threw && others.Log.Count == 0, "別のユーザーのタスクがあれば、何も登録せずに確認を求める");
        Apply(others, config, overwrite: true);
        Check(others.Tasks[name + "_nas1"].Contains("nas1") && others.Tasks.ContainsKey(name + "_old"), "上書きを選んでも、登録しない名前の、別のユーザーのタスクは削除しない");

        // 解除
        var all = new FakeTaskRegistry { Tasks = { [name] = "a", [name + "_x1"] = "b", [name + "_bob"] = "c", ["Unrelated"] = "d" }, OtherUsers = { name + "_bob" } };
        Check(SchedulerService.RemoveScheduleTasks(all, name) && all.Tasks.Keys.Order().SequenceEqual(new[] { name + "_bob", "Unrelated" }.Order()),
            "解除すると、追加したスケジュールのタスクもすべて削除する");
        Check(!SchedulerService.RemoveScheduleTasks(new FakeTaskRegistry(), name), "未登録なら false");

        // 登録に失敗して、設定だけ保存されたスケジュール
        var onlyDefault = new SchedulerService.TaskStatusInfo(true, null, null, "標準権限", ScheduleExe, Schedules: new[] { new SchedulerService.RegisteredSchedule("default", null, null) });
        var legacyOnly = onlyDefault with { TaskName = "old", LegacyTaskName = "old", LegacyTask = SchedulerService.LegacyTaskKind.SameExecutable, Schedules = Array.Empty<SchedulerService.RegisteredSchedule>() };
        Check(SchedulerService.IsRegistered(onlyDefault, config.Schedules![0]) && !SchedulerService.IsRegistered(onlyDefault, nas) &&
              SchedulerService.IsRegistered(legacyOnly, config.Schedules[0]) && !SchedulerService.IsRegistered(onlyDefault with { Exists = false }, config.Schedules[0]),
            "登録されていないスケジュールの予定は、取りこぼしに数えない（以前の版の共通タスクは登録済みとみなす）");

        // 設定と登録の食い違い
        var status = new SchedulerService.TaskStatusInfo(true, null, null, "標準権限", ScheduleExe,
            Schedules: new[] { new SchedulerService.RegisteredSchedule("default", null, null), new SchedulerService.RegisteredSchedule("gone", null, null) });
        nas.Name = "NAS";
        var notes = SchedulerService.ScheduleMismatchNotes(status, config);
        Check(notes.Count == 2 && notes[0].Contains("NAS") && notes[1].Contains("1 件"), "登録されていないスケジュールと、設定に無いタスクを知らせる");
        Check(SchedulerService.ScheduleMismatchNotes(status with { Schedules = status.Schedules!.Take(1).ToList() }, Schedules(Entry("default", "毎日", "03:00:00"))).Count == 0 &&
              SchedulerService.ScheduleMismatchNotes(status with { Exists = false }, config).Count == 0, "一致している・未登録なら知らせない");
    }

    private static void ScheduleMissedRunsAndHistory()
    {
        var saved = new DateTime(2026, 1, 1);
        var now = new DateTime(2026, 12, 31, 12, 0, 0);   // 木曜
        var local = Entry("local", "毎日", "03:00:00", "09:00:00");
        local.TaskIds = new() { "a" };
        var nas = Entry("nas", "毎週", "22:00:00");
        nas.DaysOfWeek = new() { DayOfWeek.Sunday };
        nas.TaskIds = new() { "b" };
        var config = Schedules(local, nas);
        BackupResult Ran(DateTime at, string? id, bool partial = true) => new() { Timestamp = at, Trigger = "auto", ScheduleIds = id == null ? null : new() { id }, Partial = partial };
        string Missed(params BackupResult[] h) => string.Join(",", SchedulerService.FindMissedRuns(config, h, now, saved).Select(m => $"{m.Entry.Id}@{m.Scheduled:MMdd-HHmm}"));

        var sunday = new DateTime(2026, 12, 27, 22, 0, 0);
        Check(Missed(Ran(now.Date.AddHours(9), "local")) == "nas@1227-2200", "ほかのスケジュールの実行を、NAS の予定の実行済みとみなさない");
        Check(Missed(Ran(sunday, "nas"), Ran(now.Date.AddHours(3), "local")) == "local@1231-0900", "1日に複数回：直近の時刻の取りこぼしを見つける");
        Check(Missed(Ran(sunday, "nas"), Ran(now.Date.AddHours(9), "local")) == "", "どちらも実行済みなら知らせない");
        Check(Missed(Ran(now.AddHours(-1), null, partial: false)) == "", "全設定の実行は、すべてのスケジュールの実行済みとみなす");
        var longRun = Ran(now.Date.AddHours(3), "local");
        longRun.Duration = TimeSpan.FromHours(7);
        Check(Missed(Ran(sunday, "nas"), longRun) == "", "前の回が予定時刻をまたいで続いていたら、取りこぼしにしない");
        nas.Enabled = false;
        Check(Missed(Ran(now.Date.AddHours(9), "local")) == "", "無効なスケジュールの予定は数えない");
        nas.Enabled = true;

        // 自動実行の失敗の記録も、ほかのスケジュールの実行済みにしない
        var failure = AutoRunPolicy.CreateFailureRecord(new IOException("x"), now, "local");
        Check(Missed(failure) == "nas@1227-2200" && AutoRunPolicy.CreateFailureRecord(new IOException("x"), now) is { Partial: false, ScheduleIds: null }, "失敗の記録は、そのスケジュールの分として残す");

        // 1日に何回も実行しても、毎月のスケジュールの記録が押し出されて「実行されていない」と誤って知らせない
        var history = new List<BackupResult> { Ran(now.AddDays(-60), "monthly"), Ran(now.AddDays(-29), "monthly"), Ran(now.AddDays(-28), null, partial: false) };
        for (int i = 150; i > 0; i--) history.Add(Ran(now.AddHours(-4 * i), "local"));
        var trimmed = Logger.TrimHistory(history);
        Check(trimmed.Count == 101 && trimmed[0] is { ScheduleIds: null, Partial: false }, $"件数の上限とは別に、最後の全設定の実行を残す。それより前の記録は残さない（{trimmed.Count} 件）");
        var noFull = Logger.TrimHistory(history.Where(h => h.Partial).ToList());
        Check(noFull.Count == 101 && noFull[0].ScheduleIds is ["monthly"] && noFull[0].Timestamp == now.AddDays(-29), $"件数の上限とは別に、スケジュールごとの最後の実行を残す（{noFull.Count} 件）");
        var singles = Enumerable.Range(0, 100).Select(i => new BackupResult { Timestamp = now.AddMinutes(i), SingleTask = true });
        Check(Logger.TrimHistory(history.Take(3).Concat(singles).ToList()) is { Count: 101 } onlySingles && onlySingles[0] is { SingleTask: false, Partial: false }, "単体実行ばかりが続いても、最後の全設定の実行を残す");
        Check(Logger.TrimHistory(noFull.Append(Ran(now, "local")).ToList()) is { Count: 101 } next && next[0].Timestamp == now.AddDays(-29), "次の記録でも残る");
        var many = Enumerable.Range(0, 300).Select(i => Ran(now.AddHours(i), "s" + i)).ToList();
        Check(Logger.TrimHistory(many).Count == 120, "削除したスケジュールの記録が増え続けない");
        Check(Logger.TrimHistory(Enumerable.Range(0, 150).Select(i => Ran(now.AddHours(i), null, partial: false)).ToList()).Count == 100, "スケジュールの指定が無い履歴は、これまでどおり 100 件");
    }

    private static void ScheduleHealthPerSchedule()
    {
        var now = new DateTime(2026, 12, 31, 12, 0, 0);
        var cfg = new AlertConfig { StaleAfterDays = 3 };
        const string sa = @"C:\A", da = @"D:\A", sb = @"C:\B", db = @"\\nas\B";
        TaskResult A(string status = "完了") => new() { Source = sa, Destination = da, Status = status };
        TaskResult B(string status = "完了") => new() { Source = sb, Destination = db, Status = status };
        BackupResult Run(double hoursAgo, string? id, params TaskResult[] results) =>
            new() { Timestamp = now.AddHours(-hoursAgo), Trigger = "auto", ScheduleIds = id == null ? null : new() { id }, Partial = id != null, TaskResults = results.ToList() };

        var local = Entry("local", "毎日", "03:00:00");
        local.TaskIds = new() { "a" };
        var nas = Entry("nas", "毎週", "22:00:00");
        nas.Name = "NAS";
        nas.DaysOfWeek = new() { DayOfWeek.Sunday };
        nas.TaskIds = new() { "b" };
        var schedule = Schedules(local, nas);
        var tasks = new List<BackupTask> { new() { Id = "a", Source = sa, Destination = da }, new() { Id = "b", Source = sb, Destination = db } };
        AlertService.Health Eval(params BackupResult[] h) => AlertService.Evaluate(h, cfg, now, schedule, tasks);

        var nasFailed = Run(30, "nas", B("延期"));
        var carried = Eval(nasFailed, Run(9, "local", A()));
        Check(carried is { Level: AlertService.Level.Problem, Stale: false, Carried: true } && carried.LatestRun == nasFailed && carried.Detail.Contains(db) && !carried.Detail.Contains(da),
            "ほかのスケジュールが成功しても、NAS の失敗は隠れない");
        var both = Eval(nasFailed, Run(9, "local", A("エラー")));
        Check(both.Level == AlertService.Level.Problem && !both.Carried && both.Detail.Contains(da) && both.Detail.Contains(db), "直近の回も失敗していれば、解消していない失敗と一緒に知らせる");

        Check(Eval(nasFailed, Run(20, "nas", B()), Run(9, "local", A())).Level == AlertService.Level.Ok, "同じスケジュールの次の回が成功すれば解消する");
        Check(Eval(nasFailed, Run(20, null, A(), B()), Run(9, "local", A())).Level == AlertService.Level.Ok, "全設定の実行が成功すれば解消する");
        var single = Run(20, null, B());
        single.SingleTask = true;
        Check(Eval(nasFailed, single, Run(9, "local", A())).Level == AlertService.Level.Ok, "その設定の単体実行が成功すれば解消する");
        var singleFailed = Run(20, null, B("エラー"));
        singleFailed.SingleTask = true;
        Check(Eval(nasFailed, singleFailed, Run(9, "local", A())) is { Carried: true } again && again.LatestRun == nasFailed, "単体実行がまた失敗したときは、解消したことにしない");
        BackupResult NotStarted(double hoursAgo) => AutoRunPolicy.CreateFailureRecord(new IOException("始められない"), now.AddHours(-hoursAgo), "nas");
        Check(Eval(nasFailed, NotStarted(20), Run(9, "local", A())) is { Carried: true } unstarted && unstarted.Detail.Contains(db) && unstarted.Detail.Contains("始められない"),
            "同じスケジュールが始める前に止まったときは、前の失敗を解消したことにしない");

        // 履歴が押し出されても、解消した失敗がまた現れない
        var busy = Enumerable.Range(0, 120).Reverse().Select(i => Run(i * 0.1, "local", A())).ToList();
        AlertService.Health Trimmed(params BackupResult[] h) => Eval(Logger.TrimHistory(h.Concat(busy).ToList()).ToArray());
        Check(Trimmed(nasFailed).Carried && Trimmed(nasFailed, single).Level == AlertService.Level.Ok && Trimmed(nasFailed, singleFailed).Carried &&
              Trimmed(nasFailed, Run(20, null, A(), B())).Level == AlertService.Level.Ok, "履歴が件数の上限を超えても、解消していない失敗だけが残る");
        var singleWithFileErrors = Run(20, null, B("完了（エラーあり）"));
        singleWithFileErrors.SingleTask = true;
        singleWithFileErrors.TaskResults[0].Errors = 1;
        Check(Eval(nasFailed, singleWithFileErrors, Run(9, "local", A())).Level == AlertService.Level.Ok && Trimmed(nasFailed, singleWithFileErrors).Level == AlertService.Level.Ok,
            "ファイルのエラーだけが残った単体実行で解消した失敗も、履歴が押し出された後に現れない");
        Check(Eval(AutoRunPolicy.CreateFailureRecord(new IOException("x"), now.AddHours(-30), ""), Run(9, "local", A())).Level == AlertService.Level.Ok, "スケジュールの指定が欠けた起動の失敗を、いつまでも残さない");
        Check(Eval(Run(30, null, A(), B("延期")), Run(9, "local", A())).Level == AlertService.Level.Problem, "スケジュールを分ける前の、全設定の実行での失敗も残る");
        nas.Enabled = false;
        Check(Eval(nasFailed, Run(9, "local", A())).Level == AlertService.Level.Ok, "無効・削除したスケジュールの失敗は、いつまでも知らせない");
        nas.Enabled = true;
        Check(AlertService.Evaluate(new[] { nasFailed, Run(9, "local", A()) }, cfg, now, schedule, tasks.Take(1).ToList()).Level == AlertService.Level.Ok, "削除した設定の失敗は、いつまでも知らせない");
        Check(Eval(NotStarted(30), Run(9, "local", A())).Carried && Eval(NotStarted(30), Run(20, "nas", B()), Run(9, "local", A())).Level == AlertService.Level.Ok &&
              Eval(NotStarted(30), NotStarted(29), Run(9, "local", A())).Detail.Split('\n').Length == 1,
            "開始する前の失敗は、そのスケジュールが次に始まるまで残し、続いても1件だけ示す");
        Check(Eval(AutoRunPolicy.CreateFailureRecord(new IOException("x"), now.AddHours(-30)), Run(9, "local", A())).Level == AlertService.Level.Ok, "全設定の実行が開始する前の失敗は、次の回が始まれば解消する");

        // 停止しているスケジュール
        var dailyRuns = Enumerable.Range(0, 20).Reverse().Select(d => Run(d * 24 + 9, "local", A())).ToList();
        AlertService.Health WithNas(double daysAgo) => Eval(dailyRuns.Append(Run(daysAgo * 24, "nas", B())).ToArray());
        Check(WithNas(6).Level == AlertService.Level.Ok, "毎週のスケジュールは、StaleAfterDays（3 日）より空いても、間隔のうちは知らせない");
        var stopped = WithNas(12);
        Check(stopped is { Level: AlertService.Level.Problem, Stale: true } && stopped.Title.Contains("NAS") && stopped.Title.Contains("12"), $"予定の間隔を過ぎても実行されていないスケジュールを知らせる（{stopped.Title}）");

        var failedThenStopped = Eval(dailyRuns.Append(Run(12 * 24, "nas", B("延期"))).ToArray());
        Check(failedThenStopped.Stale && failedThenStopped.Title.Contains("NAS") && failedThenStopped.Detail.Contains(db), "失敗したまま止まったスケジュールは、1回知らせて終わりにせず、毎日知らせる");

        var bothDaily = Schedules(local, Entry("nas", "毎日", "22:00:00"));
        Check(AlertService.Evaluate(new[] { Run(36, "nas", B()), Run(9, "local", A()) }, new AlertConfig { StaleAfterDays = 1 }, now, bothDaily, tasks).Stale, "毎日のスケジュールの停止は、設定した日数で知らせる");

        // 予定の間隔が長いスケジュールだけのとき
        var monthlyOnly = Entry("default", "毎月", "03:00:00");
        monthlyOnly.DaysOfMonth = new() { 1 };
        AlertService.Health Only(ScheduleEntry e, double daysAgo) => AlertService.Evaluate(new[] { Run(daysAgo * 24, null, A()) }, cfg, now, Schedules(e), tasks);
        Check(Only(monthlyOnly, 30).Level == AlertService.Level.Ok && Only(monthlyOnly, 33).Stale, "毎月だけなら、次の予定までは「成功していません」と知らせず、過ぎたら知らせる");
        Check(Only(Entry("default", "毎日", "03:00:00"), 4).Stale && Only(Entry("default", "起動時"), 4).Stale, "毎日・サインイン時は、これまでどおり設定した日数で知らせる");
        Check(AlertService.Evaluate(new[] { Run(4 * 24, null, A()) }, cfg, now, Schedules(monthlyOnly, Entry("d", "毎日", "03:00:00")), tasks).Stale, "頻度の高いスケジュールがあれば、そちらに合わせる");

        // 通知は繰り返さない：NAS の失敗を知らせた後、ローカルの別の失敗を知らせ、それが解消しても、NAS の失敗をもう一度は知らせない
        ResetAlertEnvironment(new AlertConfig { NotifyOnFailure = true, StaleAfterDays = 0 });
        string taskPath = AppPaths.BackupConfigPath;
        byte[]? before = File.Exists(taskPath) ? File.ReadAllBytes(taskPath) : null;
        try
        {
            WithScheduleFile(null, () =>
            {
                ConfigStore.SaveSchedule(schedule);
                ConfigStore.SaveTasks(tasks);
                Logger.AppendHistory(nasFailed);
                var n1 = AlertService.CheckAndRecord(false, now.AddHours(-29));
                Logger.AppendHistory(Run(20, "local", A()));
                var n2 = AlertService.CheckAndRecord(false, now.AddHours(-19));
                Logger.AppendHistory(Run(10, "local", A("エラー")));
                var n3 = AlertService.CheckAndRecord(false, now.AddHours(-9));
                Logger.AppendHistory(Run(5, "local", A()));
                var n4 = AlertService.CheckAndRecord(false, now.AddHours(-4));
                Check(n1 != null && n2 == null && n3 != null && n3.Body.Contains(db) && n4 == null, "解消していない失敗は、繰り返し通知しない");
                Check(AlertService.EvaluateSaved(Logger.LoadHistory(), cfg, now).Carried, "通知済みでも、状態は要確認のまま");
            });
        }
        finally
        {
            if (before == null) File.Delete(taskPath); else File.WriteAllBytes(taskPath, before);
            ResetAlertEnvironment(new AlertConfig());
        }
    }

    private static void ScheduleWaitsForRunningBackup()
    {
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var held = RunLock.TryAcquire();
            acquired.Set();
            release.Wait();
        });
        holder.Start();
        acquired.Wait();

        using (var timedOut = AutoRunPolicy.WaitForRunLock(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(20)))
            Check(!timedOut.Acquired, "ほかのバックアップが終わらなければ、待つのをやめる");

        var timer = new System.Threading.Timer(_ => release.Set(), null, 200, Timeout.Infinite);
        using (var waited = AutoRunPolicy.WaitForRunLock(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(20)))
            Check(waited.Acquired, "同じ時刻に起動した別のスケジュールは、飛ばさずに、先の実行が終わってから始める");
        holder.Join();
        timer.Dispose();
        Check(!RunLock.IsBackupRunning(), "終わったらロックを返す");
    }

    private static void ScheduleBundleCompatibility()
    {
        string taskPath = AppPaths.BackupConfigPath;
        byte[]? before = File.Exists(taskPath) ? File.ReadAllBytes(taskPath) : null;
        try
        {
            WithScheduleFile("""{"Frequency":"毎週","Time":"21:30:00","DaysOfWeek":[0,6]}""", () =>
            {
                ConfigStore.SaveTasks(new() { new() { Source = @"C:\BundleA", Destination = @"D:\BundleA" }, new() { Source = @"C:\BundleB", Destination = @"D:\BundleB" } });
                Check(ConfigStore.CreateBundle().SchemaVersion == 1, "以前の版の形式で表せるスケジュールなら、以前の版でも読み込めるファイルを書き出す");

                var tasks = ConfigStore.LoadTasks();
                var config = ConfigStore.LoadSchedule()!;
                var monthly = Entry("m1", "毎月", "02:00:00", "14:00:00");
                monthly.Name = "月次";
                monthly.DaysOfMonth = new() { 1 };
                monthly.LastDayOfMonth = true;
                monthly.TaskIds = new() { tasks[1].Id! };
                config.Schedules!.Add(monthly);
                ConfigStore.SaveSchedule(config);

                // Schedules だけを手で書き換えたファイル（直下の控えが古い）
                File.WriteAllText(AppPaths.ScheduleConfigPath, """{"Frequency":"毎日","Time":"01:00:00","Schedules":[{"Id":"default","Frequency":"毎週","Times":["05:00:00"],"DaysOfWeek":[1]}]}""");
                Check(ConfigStore.CreateBundle() is { SchemaVersion: 1, Schedule: { Frequency: "毎週", Time.Hours: 5, DaysOfWeek: [DayOfWeek.Monday] } }, "以前の版の形式で書き出すときは、直下の値を実際のスケジュールに合わせる");
                ConfigStore.SaveSchedule(config);

                string path = Path.Combine(_root, "bundle_schedules.json");
                ConfigStore.Export(path);
                var read = ConfigStore.ReadBundle(path);
                Check(read.SchemaVersion == 2, "新しい内容を含むときは形式のバージョンを上げる（以前の版が一部を落として取り込まない）");
                Check(read.Schedule!.Schedules is [{ Id: "default" }, { Id: "m1", Name: "月次", LastDayOfMonth: true, DaysOfMonth: [1], Times.Count: 2 } m] &&
                      m.TaskIds!.Single() == read.Tasks[1].Id, "書き出しと読み込みで、複数のスケジュールと対象が変わらない");
            });
        }
        finally
        {
            if (before == null) File.Delete(taskPath); else File.WriteAllBytes(taskPath, before);
        }

        string legacy = Path.Combine(_root, "bundle_v1.json");
        File.WriteAllText(legacy, """{"SchemaVersion":1,"Tasks":[{"Source":"C:\\X","Destination":"D:\\X"}],"Schedule":{"Frequency":"毎日","Time":"08:00:00"}}""");
        var old = ConfigStore.ReadBundle(legacy);
        Check(old.Schedule!.Schedules is [{ Id: "default", TaskIds: null }] && old.Tasks[0].Id != null, "以前の版が書き出したファイルを読み込める");

        string bad = Path.Combine(_root, "bundle_bad.json");
        File.WriteAllText(bad, """{"SchemaVersion":2,"Schedule":{"Schedules":[{"Id":"a","Times":["08:00:00"]},{"Id":"b","Name":"月次","Frequency":"毎月","Times":["08:00:00"],"DaysOfMonth":[0]}]}}""");
        string message = "";
        try { ConfigStore.ReadBundle(bad); } catch (InvalidDataException ex) { message = ex.Message; }
        Check(message.Contains("月次") && message.Contains("日付"), $"誤りがあれば、どのスケジュールかを示して読み込まない（{message.Replace("\n", " ")}）");

        // 英語の表示
        var weekly = Entry("w", "毎週", "09:00:00");
        weekly.DaysOfWeek = new() { DayOfWeek.Monday, DayOfWeek.Thursday };
        var last = Entry("l", "毎月", "09:00:00");
        last.LastDayOfMonth = true;
        Check(ScheduleEntries.Summary(weekly) == "毎週 月・木 09:00" && ScheduleEntries.Summary(last) == "毎月 月末 09:00" &&
              ScheduleEntries.Summary(Schedules(weekly, last)) == "スケジュール 2 件", "内容の表示");
        try
        {
            L.Set(english: true);
            Check(ScheduleEntries.Summary(weekly) == "Weekly Mon, Thu 09:00" && ScheduleEntries.Summary(last) == "Monthly Last day 09:00", "内容の表示（英語）");
        }
        finally
        {
            L.Set(english: false);
        }
    }
}
