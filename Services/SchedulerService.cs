using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using FilesBackup.Models;
using Microsoft.Win32.TaskScheduler;

namespace FilesBackup.Services
{
    /// <summary>Windows タスク スケジューラへの登録と、予定実行の取りこぼし判定</summary>
    public static class SchedulerService
    {
        /// <summary>以前の版が使っていた PC 共通のタスク名。現在のユーザーのタスクがあれば移行時に削除する</summary>
        public const string LegacyTaskName = "FilesBackupAutoTask";
        private const string TaskNamePrefix = LegacyTaskName + "_";

        /// <summary>このユーザー用のタスク名（"FilesBackupAutoTask_&lt;ユーザーの SID&gt;"）</summary>
        public static string TaskName { get; } = GetCurrentUserTaskName();

        /// <summary>
        /// ユーザーごとのタスク名を作る。SID があればそれを使い、無ければアカウント名とそのハッシュを使う。
        /// タスク名に使えない文字は _ に置き換える。
        /// </summary>
        public static string GetTaskNameForUser(string? userSid, string userName)
        {
            string id;
            if (!string.IsNullOrWhiteSpace(userSid))
            {
                id = SanitizeTaskId(userSid);
            }
            else
            {
                id = "";
            }

            if (id.Length == 0)
            {
                string normalized = (userName ?? "").Trim().ToUpperInvariant();
                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..12].ToLowerInvariant();
                string account = SanitizeTaskId(userName ?? "");
                id = account.Length > 0 ? account + "_" + hash : hash;
            }
            return TaskNamePrefix + id;
        }

        private static string GetCurrentUserTaskName()
        {
            using var id = WindowsIdentity.GetCurrent();
            return GetTaskNameForUser(id.User?.Value, id.Name);
        }

        private static string SanitizeTaskId(string raw)
        {
            var sb = new StringBuilder(raw.Length);
            foreach (char ch in raw.Trim())
                sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
            return sb.ToString().TrimEnd('.');
        }

        /// <summary>別のユーザーが登録した同名のタスクがある（上書きすると、そのユーザーの自動実行が止まる）</summary>
        public sealed class TaskOwnedByOtherUserException : InvalidOperationException
        {
            public string Owner { get; }
            public TaskOwnedByOtherUserException(string owner)
                : base(L.F("別のユーザー（{0}）が登録したタスクがあります", owner)) => Owner = owner;
        }

        /// <summary>
        /// スケジュールに対応するタスクの名前。以前の版から移行したスケジュールは以前の版と同じ名前（保存するとそのまま置き換わる）、
        /// 追加したスケジュールは、その後ろに識別子を付ける
        /// </summary>
        internal static string TaskNameFor(string baseName, ScheduleEntry entry) =>
            entry.Id == ScheduleEntries.DefaultId ? baseName : baseName + "_" + entry.Id;

        /// <summary>タスクの名前から、スケジュールの識別子を求める（このアプリのスケジュールのタスクでなければ null）</summary>
        internal static string? ScheduleIdFromTaskName(string baseName, string name)
        {
            if (string.Equals(name, baseName, StringComparison.OrdinalIgnoreCase)) return ScheduleEntries.DefaultId;
            if (!name.StartsWith(baseName + "_", StringComparison.OrdinalIgnoreCase)) return null;
            string id = name[(baseName.Length + 1)..];
            return ScheduleEntries.IsValidId(id) ? id : null;
        }

        /// <summary>
        /// 有効なスケジュールを、1つずつ別のタスクとして登録する。無効にした・削除したスケジュールのタスクは削除する。
        /// </summary>
        /// <param name="taskName">登録するタスクの名前（null なら現在のユーザー用。テストが実際のタスクに触れないようにするための引数）</param>
        /// <param name="legacyTaskName">
        /// 登録後に削除する以前のタスク名。null のときは taskName も null（現在のユーザー用）の場合だけ
        /// <see cref="LegacyTaskName"/> を移行する。テストで実際の旧タスクに触れないようにするための引数
        /// </param>
        public static void Register(ScheduleConfig config, string exePath, bool overwriteOtherUsersTask = false,
                                    string? taskName = null, string? legacyTaskName = null)
        {
            using var ts = new TaskService();
            string targetName = taskName ?? TaskName;
            string? oldName = legacyTaskName ?? (taskName == null ? LegacyTaskName : null);
            if (oldName != null && string.Equals(oldName, targetName, StringComparison.OrdinalIgnoreCase))
                oldName = null;

            // 失敗時に既存の正常なタスクまで消してしまわないよう、先に新しい定義を完全に組み立ててから上書き登録する
            var desired = BuildDefinitions(ts, config, exePath, targetName);
            ApplyRegistration(new WindowsTaskRegistry(ts), targetName, desired, overwriteOtherUsersTask);

            // 新名の登録が成功してから旧タスクを消す。別ユーザーのもの・所有者を確認できないもの・
            // 別の実行ファイルを起動するものには触らない
            if (oldName != null)
                RemoveLegacyTaskIfOwned(ts, oldName, exePath);
        }

        /// <summary>有効なスケジュールの、タスクの名前と定義を組み立てる（登録はしない）</summary>
        internal static List<(string Name, TaskDefinition Definition)> BuildDefinitions(TaskService ts, ScheduleConfig config, string exePath, string baseName)
        {
            var enabled = ScheduleEntries.Of(config).Where(e => e.Enabled).ToList();
            if (enabled.Count == 0)
                throw new InvalidOperationException(L.T("有効なスケジュールがありません。自動実行をやめるときは「スケジュールを解除」を使ってください。"));
            return enabled.Select(e => (TaskNameFor(baseName, e), BuildDefinition(ts, config, exePath, e))).ToList();
        }

        /// <summary>タスク スケジューラの操作（テストでは、実際のタスク スケジューラに触れないものに差し替える）</summary>
        internal interface ITaskRegistry
        {
            /// <summary>baseName のタスクと、その後ろに識別子が付いたタスクの名前</summary>
            List<string> FindScheduleTasks(string baseName);
            /// <summary>別のユーザーのタスクならそのユーザー名（無い・自分のもの・判別できないときは null）</summary>
            string? OtherUserOwner(string name);
            /// <summary>現在のユーザーのものと確認できるか（削除する前の確認）</summary>
            bool IsOwn(string name);
            /// <summary>登録されている定義（無ければ null）</summary>
            string? ReadXml(string name);
            void Register(string name, TaskDefinition definition);
            void RegisterXml(string name, string xml);
            void Delete(string name);
        }

        internal sealed class WindowsTaskRegistry(TaskService ts) : ITaskRegistry
        {
            public List<string> FindScheduleTasks(string baseName) => ts.RootFolder.Tasks.Select(t => t.Name)
                .Where(name => ScheduleIdFromTaskName(baseName, name) != null).ToList();
            public string? OtherUserOwner(string name) => FindOtherUserOwner(ts, name);
            public bool IsOwn(string name) => ts.FindTask(name) is { } task && IsTaskOwnedByCurrentUser(task, out _);
            public string? ReadXml(string name) => ts.FindTask(name)?.Xml;
            public void Register(string name, TaskDefinition definition) => ts.RootFolder.RegisterTaskDefinition(name, definition);
            public void RegisterXml(string name, string xml)
            {
                // RootFolder.RegisterTask(name, xml) は、省略時のログオンの種類（S4U）で XML の指定を上書きする。
                // 標準権限では登録できず、登録できても NAS への接続や通知ができなくなるので、定義として読み込んで元の指定のまま登録する
                using var definition = ts.NewTask();
                definition.XmlText = xml;
                ts.RootFolder.RegisterTaskDefinition(name, definition);
            }
            public void Delete(string name) => ts.RootFolder.DeleteTask(name, exceptionOnNotExists: false);
        }

        /// <summary>
        /// 組み立てた定義をまとめて登録し、設定から無くなったスケジュールのタスクを削除する。
        /// 途中で登録・削除に失敗したら、それまでに変えた分を元に戻す（一部のスケジュールだけが新しい内容で動かないように）
        /// </summary>
        internal static void ApplyRegistration(ITaskRegistry registry, string baseName,
            IReadOnlyList<(string Name, TaskDefinition Definition)> desired, bool overwriteOtherUsersTask)
        {
            // 残すと、無効にした・削除したスケジュールの時刻に起動し続ける。識別子の付いたものは、自分のものだけ削除する。
            // baseName のタスクは、登録状況でも解除でもこのユーザーの分として扱うので、所有者を確認できなくても削除する
            var keep = desired.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool IsBase(string name) => string.Equals(name, baseName, StringComparison.OrdinalIgnoreCase);
            var stale = registry.FindScheduleTasks(baseName).Where(name => !keep.Contains(name) && (IsBase(name) || registry.IsOwn(name))).ToList();

            // 同じ名前のタスクが別のユーザーのものなら、知らないうちに上書き・削除しない
            if (!overwriteOtherUsersTask)
            {
                foreach (string name in keep.Concat(stale.Where(IsBase)))
                    if (registry.OtherUserOwner(name) is string owner)
                        throw new TaskOwnedByOtherUserException(owner);
            }

            var done = new List<(string Name, string? PreviousXml)>();
            void Change(string name, System.Action change)
            {
                // 定義を読めないタスクは元に戻せないだけで、変更できるかどうかは変更の結果に任せる
                string? previous = null;
                bool readable = true;
                try { previous = registry.ReadXml(name); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { readable = false; }

                change();
                if (readable) done.Add((name, previous));
            }

            try
            {
                foreach (var (name, definition) in desired)
                    Change(name, () => registry.Register(name, definition));
                foreach (string name in stale)
                    Change(name, () => registry.Delete(name));
            }
            catch
            {
                foreach (var (name, previous) in Enumerable.Reverse(done))
                {
                    try
                    {
                        if (previous != null) registry.RegisterXml(name, previous);
                        else registry.Delete(name);
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn(L.F("登録に失敗したタスクを元に戻せませんでした: {0} - {1}", name, ex.Message));
                    }
                }
                throw;
            }
        }

        /// <summary>タスクの定義を組み立てる（登録はしない）。entry を省略すると1つ目のスケジュール</summary>
        internal static TaskDefinition BuildDefinition(TaskService ts, ScheduleConfig config, string exePath, ScheduleEntry? entry = null)
        {
            entry ??= ScheduleEntries.Of(config)[0];
            // 識別子はタスクの名前と起動の引数にそのまま入る。読み込み時に直しているが、直していない値では登録しない
            if (!ScheduleEntries.IsValidId(entry.Id))
                throw new InvalidOperationException(L.F("スケジュール設定内容が不完全です: {0}", "Id"));
            if (ScheduleEntries.FindError(entry) is string error)
                throw new InvalidOperationException(L.F("スケジュール設定内容が不完全です: {0}", error));

            TaskDefinition td = ts.NewTask();
            td.RegistrationInfo.Description = L.T("FilesBackup 定期バックアップタスク") +
                (string.IsNullOrWhiteSpace(entry.Name) ? "" : $" ({entry.Name})");

            // 予定時刻に PC が起動していなかった場合、起動後すぐに実行する
            td.Settings.StartWhenAvailable = true;
            td.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;

            // 既定（72時間）で打ち切られないようにする（初回の全体コピーは長時間かかる）
            td.Settings.ExecutionTimeLimit = TimeSpan.Zero;

            // 失敗時の再試行（自動実行が異常終了したとき 15 分おきに最大 3 回）
            td.Settings.RestartCount = 3;
            td.Settings.RestartInterval = TimeSpan.FromMinutes(15);

            // 電源条件
            td.Settings.DisallowStartIfOnBatteries = config.AcPowerOnly;
            td.Settings.StopIfGoingOnBatteries = config.AcPowerOnly;
            td.Settings.WakeToRun = config.WakeToRun;

            // 既定は標準権限。管理者権限が必要なコピー元/先がある場合だけ最高特権にする
            td.Principal.RunLevel = config.EffectiveHighest ? TaskRunLevel.Highest : TaskRunLevel.LUA;

            if (entry.Frequency == ScheduleEntries.Logon)
            {
                // 保存済みの設定名は互換のため「起動時」のまま。実際は、このユーザーのサインイン時に実行する。
                // BootTrigger は登録に管理者権限が必要で、タスクも「ユーザーがサインインしているときだけ実行」なので
                // サインイン前の OS 起動時には開始できない（設定・ログはユーザーごとの場所にあるため、サインイン前に動かす意味も無い）
                td.Principal.LogonType = TaskLogonType.InteractiveToken;
                td.Triggers.Add(new LogonTrigger { UserId = CurrentUserName() });
            }
            else
            {
                DateTime now = DateTime.Now;
                foreach (var time in entry.Times.Distinct().Order())
                    td.Triggers.Add(BuildTrigger(entry, NextStartBoundary(time, now)));
            }

            // 引数の「auto」だけなら、有効な設定をすべて実行する（以前の版が登録したタスク）。
            // スケジュールを付けても、以前の版は読み飛ばして同じように動く
            td.Actions.Add(new ExecAction(exePath, $"{AutoRunPolicy.AutoArg} {AutoRunPolicy.ScheduleArg} {entry.Id}", null));
            return td;
        }

        private static Trigger BuildTrigger(ScheduleEntry entry, DateTime startBoundary)
        {
            switch (entry.Frequency)
            {
                case ScheduleEntries.Weekly:
                    // WeeklyTrigger の既定値は日曜日なので、そこに OR すると常に日曜が含まれてしまう。先に組み立てて代入する
                    DaysOfTheWeek mask = 0;
                    foreach (var day in entry.DaysOfWeek!)
                        mask |= (DaysOfTheWeek)(1 << (int)day);
                    return new WeeklyTrigger { StartBoundary = startBoundary, DaysOfWeek = mask };

                case ScheduleEntries.Monthly:
                    // 既定値は毎月 1 日。月末だけのときは、日の指定を空にする
                    return new MonthlyTrigger
                    {
                        StartBoundary = startBoundary,
                        MonthsOfYear = MonthsOfTheYear.AllMonths,
                        DaysOfMonth = (entry.DaysOfMonth ?? new()).Distinct().Order().ToArray(),
                        RunOnLastDayOfMonth = entry.LastDayOfMonth,
                    };

                default:
                    return new DailyTrigger { DaysInterval = 1, StartBoundary = startBoundary };
            }
        }

        /// <summary>
        /// トリガーの開始境界を返す。当日の指定時刻をすでに過ぎている場合は翌日にすることで、
        /// StartWhenAvailable = true による登録直後の意図しない即時実行を防ぐ。
        /// </summary>
        public static DateTime NextStartBoundary(TimeSpan time, DateTime now)
        {
            DateTime today = now.Date + time;
            return today <= now ? today.AddDays(1) : today;
        }

        private static string CurrentUserName()
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.Name;
        }

        /// <summary>
        /// 登録済みのタスクが別のユーザーのものならそのユーザー名を返す（無い・自分のもの・判別できないときは null）。
        /// 定義を読めないほど権限が違う場合は "?" を返す。
        /// </summary>
        private static string? FindOtherUserOwner(TaskService ts, string taskName)
        {
            var task = ts.FindTask(taskName);
            if (task == null) return null;

            string? owner;
            try { owner = task.Definition.Principal.UserId; }
            catch (UnauthorizedAccessException) { return "?"; }
            catch (System.Runtime.InteropServices.COMException) { return "?"; }

            using var id = WindowsIdentity.GetCurrent();
            return IsSameUser(owner, id.Name, id.User?.Value) ? null : owner;
        }

        /// <summary>
        /// このタスクが現在のユーザーのものと確認できるか。定義を読めない・登録ユーザーが空・別ユーザーのものなら false（削除しない）。
        /// </summary>
        private static bool IsTaskOwnedByCurrentUser(Microsoft.Win32.TaskScheduler.Task task, out string? owner)
        {
            owner = null;
            try { owner = task.Definition.Principal.UserId; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Runtime.InteropServices.COMException) { return false; }

            // 削除に使う確認なので、空（判別できない）は自分のものとみなさない
            if (string.IsNullOrWhiteSpace(owner)) return false;
            using var id = WindowsIdentity.GetCurrent();
            return IsSameUser(owner, id.Name, id.User?.Value);
        }

        /// <summary>
        /// 以前の版の PC 共通タスクが、このユーザーのもので、今回登録する exe と同じ実行ファイルを起動するなら削除する（移行）。
        /// 別のユーザーのもの・所有者や実行ファイルを確認できないもの・別の場所の FilesBackup を起動するものは残す。新名の登録後に呼ぶ。
        /// </summary>
        private static void RemoveLegacyTaskIfOwned(TaskService ts, string legacyTaskName, string exePath)
        {
            try
            {
                var legacy = ts.FindTask(legacyTaskName);
                if (legacy == null || !IsTaskOwnedByCurrentUser(legacy, out _))
                    return;

                string? path = GetTaskExecutablePath(legacy);
                if (ClassifyLegacyTask(path, exePath) != LegacyTaskKind.SameExecutable)
                {
                    Logger.Info(L.F("以前のタスクは別の実行ファイルを起動するため削除しません: {0} - {1}", legacyTaskName, path ?? ""));
                    return;
                }

                ts.RootFolder.DeleteTask(legacyTaskName, exceptionOnNotExists: false);
                Logger.Info(L.F("以前のタスク名から移行しました: {0}", legacyTaskName));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException)
            {
                // 新名の登録自体は成功している。旧タスクが残っても次の保存時にまた移行を試みる
                Logger.Warn(L.F("以前のタスクを削除できませんでした（新しいタスクは登録済みです）: {0} - {1}", legacyTaskName, ex.Message));
            }
        }

        private static string? GetTaskExecutablePath(Microsoft.Win32.TaskScheduler.Task task) =>
            task.Definition.Actions.OfType<ExecAction>().FirstOrDefault()?.Path;

        private static bool IsSameExecutable(string? taskPath, string? exePath)
        {
            if (string.IsNullOrWhiteSpace(taskPath) || string.IsNullOrWhiteSpace(exePath))
                return false;
            try
            {
                return string.Equals(Path.GetFullPath(taskPath.Trim('"')), Path.GetFullPath(exePath.Trim('"')),
                                     StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException
                                          or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }

        /// <summary>このユーザーに残っている、以前の版の PC 共通タスクの種類</summary>
        public enum LegacyTaskKind
        {
            /// <summary>残っていない（別のユーザーのもの・所有者を確認できないものを含む）</summary>
            None,

            /// <summary>このアプリと同じ実行ファイルを起動する。スケジュールを保存すると、新しい名前のタスクに置き換わる</summary>
            SameExecutable,

            /// <summary>
            /// 別の実行ファイル（アンインストールしていない以前の版など）を起動する、または実行ファイルを確認できない。
            /// 保存しても置き換わらず残るので、利用者に対処してもらう
            /// </summary>
            OtherExecutable,
        }

        /// <summary>このユーザーの旧タスクが起動する実行ファイルから、保存で置き換わるかどうかを決める</summary>
        internal static LegacyTaskKind ClassifyLegacyTask(string? legacyExecutable, string launchPath) =>
            IsSameExecutable(legacyExecutable, launchPath) ? LegacyTaskKind.SameExecutable : LegacyTaskKind.OtherExecutable;

        /// <summary>このユーザーのものと確認できる旧タスク（無い・別のユーザーのもの・確認できないときは null）</summary>
        private static Microsoft.Win32.TaskScheduler.Task? FindOwnLegacyTask(TaskService ts, string legacyTaskName)
        {
            try
            {
                var legacy = ts.FindTask(legacyTaskName);
                return legacy != null && IsTaskOwnedByCurrentUser(legacy, out _) ? legacy : null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// タスクに登録されているユーザー（DOMAIN\name・name・SID のいずれか）が、現在のユーザーと同じか。
        /// 登録ユーザーが空など判別できないときは、同じとみなす（従来どおり上書きできる）。
        /// </summary>
        public static bool IsSameUser(string? taskUser, string currentName, string? currentSid)
        {
            if (string.IsNullOrWhiteSpace(taskUser)) return true;
            taskUser = taskUser.Trim();
            if (string.Equals(taskUser, currentName, StringComparison.OrdinalIgnoreCase)) return true;
            if (currentSid != null && string.Equals(taskUser, currentSid, StringComparison.OrdinalIgnoreCase)) return true;

            // ドメイン（PC 名）の表記ゆれ（"user" と "PC\user"）は、アカウント名だけで比べる。ドメインが違えば別ユーザー
            string taskAccount = AccountPart(taskUser, out string? taskDomain);
            string currentAccount = AccountPart(currentName, out string? currentDomain);
            if (!string.Equals(taskAccount, currentAccount, StringComparison.OrdinalIgnoreCase)) return false;
            return taskDomain == null || currentDomain == null ||
                   string.Equals(taskDomain, currentDomain, StringComparison.OrdinalIgnoreCase);
        }

        private static string AccountPart(string user, out string? domain)
        {
            int slash = user.IndexOf('\\');
            if (slash < 0) { domain = null; return user; }
            domain = user[..slash];
            return user[(slash + 1)..];
        }

        /// <summary>
        /// 自動実行のタスクを、追加したスケジュールの分も含めて削除する（スケジュールを解除する）。タスクが無ければ false。
        /// 名前を省略したときは、このユーザーの現在のタスクと、このユーザーの旧タスク（あれば）を削除する。
        /// 別のユーザーの旧タスクには触らない。確認はアプリ側で行う。
        /// </summary>
        public static bool Unregister(string? taskName = null)
        {
            using var ts = new TaskService();
            bool removed = RemoveScheduleTasks(new WindowsTaskRegistry(ts), taskName ?? TaskName);
            if (taskName != null) return removed;

            if (!string.Equals(LegacyTaskName, TaskName, StringComparison.OrdinalIgnoreCase))
            {
                var legacy = ts.FindTask(LegacyTaskName);
                if (legacy != null && IsTaskOwnedByCurrentUser(legacy, out _))
                {
                    ts.RootFolder.DeleteTask(LegacyTaskName, exceptionOnNotExists: false);
                    removed = true;
                }
            }
            return removed;
        }

        internal static bool RemoveScheduleTasks(ITaskRegistry registry, string baseName)
        {
            bool removed = false;
            foreach (string name in registry.FindScheduleTasks(baseName))
            {
                // このユーザーの名前のタスクは、所有者によらず削除する（画面で確認済み）。識別子の付いたものは、自分のものだけ
                if (!string.Equals(name, baseName, StringComparison.OrdinalIgnoreCase) && !registry.IsOwn(name)) continue;
                registry.Delete(name);
                removed = true;
            }
            return removed;
        }

        /// <summary>
        /// この exe を実行する、このユーザーのタスクだけを削除する（アンインストール時）。
        /// 別の場所に入れた FilesBackup のタスクや、別のユーザーのタスクは残す。
        /// </summary>
        public static void UnregisterIfOwnedBy(string exePath)
        {
            using var ts = new TaskService();
            var names = new WindowsTaskRegistry(ts).FindScheduleTasks(TaskName).Append(LegacyTaskName);
            foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var task = ts.FindTask(name);
                if (task == null || !IsTaskOwnedByCurrentUser(task, out _))
                    continue;

                if (IsSameExecutable(GetTaskExecutablePath(task), exePath))
                    ts.RootFolder.DeleteTask(name, exceptionOnNotExists: false);
            }
        }

        /// <summary>登録されている、スケジュール1つ分のタスク</summary>
        public record RegisteredSchedule(string Id, DateTime? NextRun, DateTime? LastRun);

        /// <param name="LegacyTask">このユーザーに残っている旧タスク（新しいタスクがあるかどうかによらない）</param>
        /// <param name="LegacyTaskName">その旧タスクの名前</param>
        /// <param name="LegacyExecutablePath">その旧タスクが起動する実行ファイル（確認できなければ空）</param>
        /// <param name="Schedules">スケジュールごとのタスク（NextRun・LastRun は、その中で最も早い次回・最も新しい前回）</param>
        public record TaskStatusInfo(bool Exists, DateTime? NextRun, DateTime? LastRun, string RunLevel, string ExecutablePath,
                                     string? Error = null, string? OtherUserOwner = null, string? TaskName = null,
                                     LegacyTaskKind LegacyTask = LegacyTaskKind.None, string LegacyTaskName = "",
                                     string LegacyExecutablePath = "", IReadOnlyList<RegisteredSchedule>? Schedules = null)
        {
            /// <summary>新しいタスクが無く、この情報が旧タスクのものか</summary>
            public bool IsLegacyTask => LegacyTask != LegacyTaskKind.None &&
                string.Equals(TaskName, LegacyTaskName, StringComparison.OrdinalIgnoreCase);

            /// <summary>旧タスクの削除に失敗して、同じ実行ファイルのタスクが新旧 2 つ残っているか</summary>
            public bool LegacyTaskRemaining => LegacyTask == LegacyTaskKind.SameExecutable && !IsLegacyTask;
        }

        public static TaskStatusInfo GetStatus(string? taskName = null) =>
            GetStatus(taskName, taskName == null ? LegacyTaskName : null);

        internal static TaskStatusInfo GetStatus(string? taskName, string? legacyTaskName)
        {
            try
            {
                using var ts = new TaskService();
                string baseName = taskName ?? TaskName;
                string name = baseName;
                var own = FindOwnScheduleTasks(ts, baseName);
                var task = own.FirstOrDefault().Task;
                if (task != null) name = task.Name;

                // 以前の版の PC 共通タスク（別のユーザーの旧タスクはこのユーザーの登録としては扱わない）。
                // 保存で置き換わるかどうかは、保存するときに登録する実行ファイルと比べて決める
                var legacy = legacyTaskName == null || string.Equals(name, legacyTaskName, StringComparison.OrdinalIgnoreCase)
                    ? null : FindOwnLegacyTask(ts, legacyTaskName);
                string legacyExe = legacy == null ? "" : GetTaskExecutablePath(legacy) ?? "";
                var legacyKind = legacy == null ? LegacyTaskKind.None : ClassifyLegacyTask(legacyExe, PackageInfo.LaunchPath);

                // 新しいタスクが無ければ、旧タスクの状態を返す
                if (task == null && legacy != null)
                {
                    task = legacy;
                    name = legacyTaskName!;
                }

                if (task == null)
                    return new TaskStatusInfo(false, null, null, "", "");

                var schedules = own.Select(x => new RegisteredSchedule(x.Id, ValidDate(x.Task.NextRunTime), ValidDate(x.Task.LastRunTime))).ToList();
                DateTime? next = own.Count > 0 ? schedules.Min(x => x.NextRun) : ValidDate(task.NextRunTime);
                DateTime? last = own.Count > 0 ? schedules.Max(x => x.LastRun) : ValidDate(task.LastRunTime);
                // 訳さずに持ち、表示するときに L.T で訳す（言語を切り替えた後も、前の言語のまま残らないように）
                // 複数あるときは、どれか1つでも違っていれば知らせられるよう、最高特権のもの・別の実行ファイルのものを優先する
                var registered = own.Count > 0 ? own.Select(x => x.Task).ToList() : new() { task };
                string level = registered.Any(t => t.Definition.Principal.RunLevel == TaskRunLevel.Highest) ? "最高特権" : "標準権限";
                var executables = registered.Select(t => GetTaskExecutablePath(t) ?? "").ToList();
                string exe = executables.FirstOrDefault(p => p.Length > 0 && !string.Equals(p, PackageInfo.LaunchPath, StringComparison.OrdinalIgnoreCase)) ?? executables[0];
                string? owner = null;
                try { owner = FindOtherUserOwner(ts, name); } catch { }
                return new TaskStatusInfo(true, next, last, level, exe, OtherUserOwner: owner, TaskName: name,
                                          LegacyTask: legacyKind, LegacyTaskName: legacy == null ? "" : legacyTaskName!,
                                          LegacyExecutablePath: legacyExe, Schedules: schedules);
            }
            catch (Exception ex)
            {
                return new TaskStatusInfo(false, null, null, "", "", ex.Message);
            }
        }

        /// <summary>タスク スケジューラは、予定・実行が無いときに 1999 年などの日時を返す</summary>
        private static DateTime? ValidDate(DateTime value) => value > new DateTime(2000, 1, 1) ? value : null;

        /// <summary>
        /// このユーザーのスケジュールのタスク（以前の版と同じ名前のものを先頭にする）。
        /// 識別子の付いたタスクは、このユーザーのものと確認できるものだけ
        /// </summary>
        private static List<(string Id, Microsoft.Win32.TaskScheduler.Task Task)> FindOwnScheduleTasks(TaskService ts, string baseName)
        {
            var found = new List<(string Id, Microsoft.Win32.TaskScheduler.Task Task)>();
            foreach (var task in ts.RootFolder.Tasks)
            {
                string? id = ScheduleIdFromTaskName(baseName, task.Name);
                if (id == null || id != ScheduleEntries.DefaultId && !IsTaskOwnedByCurrentUser(task, out _)) continue;
                if (id == ScheduleEntries.DefaultId) found.Insert(0, (id, task));
                else found.Add((id, task));
            }
            return found;
        }

        /// <summary>
        /// そのスケジュールがタスクとして登録されているか（登録に失敗して設定だけ保存したものは、予定が無いのと同じ）。
        /// 以前の版の PC 共通タスクは、すべての設定を実行するので、登録されているとみなす
        /// </summary>
        public static bool IsRegistered(TaskStatusInfo status, ScheduleEntry entry) =>
            status.Exists && (status.IsLegacyTask || status.Schedules == null || status.Schedules.Any(s => s.Id == entry.Id));

        /// <summary>保存済みの設定と、登録されているタスクの食い違いについての注意書き</summary>
        public static List<string> ScheduleMismatchNotes(TaskStatusInfo status, ScheduleConfig config)
        {
            var notes = new List<string>();
            if (!status.Exists || status.IsLegacyTask || status.Schedules == null) return notes;

            var enabled = ScheduleEntries.Of(config).Where(e => e.Enabled).ToList();
            var registered = status.Schedules.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var missing = enabled.Where(e => !registered.Contains(e.Id)).Select(ScheduleEntries.DisplayName).ToList();
            if (missing.Count > 0)
                notes.Add(L.F("※ まだ登録されていないスケジュールがあります: {0}（「スケジュールを保存」で登録します）", string.Join(L.IsEnglish ? ", " : "、", missing)));

            registered.ExceptWith(enabled.Select(e => e.Id));
            if (registered.Count > 0)
                notes.Add(L.F("※ 設定に無いスケジュールのタスクが {0} 件残っています（「スケジュールを保存」で削除します）", registered.Count));
            return notes;
        }

        /// <summary>
        /// 別の実行ファイルを起動する旧タスクが残っているときの警告（無ければ null）。
        /// 保存する前・保存した直後・スケジュール画面の表示で、同じものを使う
        /// </summary>
        public static string? LegacyTaskWarning(TaskStatusInfo status) =>
            status.LegacyTask != LegacyTaskKind.OtherExecutable ? null :
            L.F("以前の版のタスク（{0}）が残っています。別の実行ファイルを起動するタスクなので、「スケジュールを保存」を押しても置き換わりません。以前の版がこの PC にあると、以前の設定のまま自動バックアップ（ミラーモードの削除を含む）を続けます。\n以前の版をアンインストールするか、Windows の「タスク スケジューラ」を管理者として開いて、タスク「{0}」を削除してください。\n起動する実行ファイル: {1}",
                status.LegacyTaskName, status.LegacyExecutablePath.Length > 0 ? status.LegacyExecutablePath : L.T("（確認できません）"));

        /// <summary>登録済みのタスクについての注意書き（<see cref="LegacyTaskWarning"/> の内容は含めない）</summary>
        public static List<string> StatusNotes(TaskStatusInfo status)
        {
            var notes = new List<string>();
            if (!status.Exists) return notes;

            if (status.IsLegacyTask && status.LegacyTask == LegacyTaskKind.OtherExecutable)
            {
                // 保存しても置き換わらないタスクなので、「保存で登録し直してください」とは案内しない
                notes.Add(L.F("※ これは以前の版のタスク（{0}）の状態です。このアプリのタスクは未登録で、「スケジュールを保存」を押すと別に登録されます", status.LegacyTaskName));
                return notes;
            }

            if (!string.IsNullOrEmpty(status.ExecutablePath) &&
                !string.Equals(status.ExecutablePath, PackageInfo.LaunchPath, StringComparison.OrdinalIgnoreCase))
                notes.Add(L.F("※ 登録されている実行ファイルが、いま開いているものと異なります: {0}", status.ExecutablePath));
            if (!AppEdition.CanRunTaskHighest && status.RunLevel == "最高特権")
                notes.Add(L.T("※ 最高特権で登録されています。Microsoft Store 版では使えないので、「スケジュールを保存」で標準権限のタスクに登録し直してください"));
            if (!string.IsNullOrEmpty(status.OtherUserOwner))
                notes.Add(L.F("※ 別のユーザー（{0}）が登録したタスクです。保存すると上書きします", status.OtherUserOwner));
            if (status.LegacyTaskRemaining)
                notes.Add(L.F("※ 以前の版のタスク（{0}）がまだ残っています。「スケジュールを保存」で削除を再試行します", status.LegacyTaskName));
            return notes;
        }

        /// <summary>now 以前で直近の予定実行時刻（サインイン時だけ・不正な設定なら null）。複数のスケジュールがあれば最も新しいもの</summary>
        public static DateTime? LastScheduledOccurrence(ScheduleConfig config, DateTime now) =>
            ScheduleEntries.Of(config).Where(e => e.Enabled).Max(e => ScheduleEntries.LastOccurrence(e, now));

        /// <summary>予定の実行が行われていないスケジュールがあれば、その予定時刻（複数あれば最も新しいもの）を返す</summary>
        public static DateTime? FindMissedRun(ScheduleConfig config, IEnumerable<BackupResult> history, DateTime now, DateTime configSavedAt) =>
            FindMissedRuns(config, history, now, configSavedAt).Max(m => (DateTime?)m.Scheduled);

        /// <summary>
        /// 予定の実行が行われていないスケジュールと、その予定時刻を返す。
        /// 判定材料：直近の予定時刻より後に、そのスケジュールの対象を実行した記録が履歴に無い／設定がその後に変更されていない。
        /// </summary>
        public static List<(ScheduleEntry Entry, DateTime Scheduled)> FindMissedRuns(
            ScheduleConfig config, IEnumerable<BackupResult> history, DateTime now, DateTime configSavedAt)
        {
            var missed = new List<(ScheduleEntry, DateTime)>();
            var runs = history.Where(h => !h.Cancelled && !h.SingleTask).ToList();
            foreach (var entry in ScheduleEntries.Of(config))
            {
                if (!entry.Enabled || ScheduleEntries.LastOccurrence(entry, now) is not { } scheduled)
                    continue;

                // 予定時刻の直後はまだ実行中・開始待ちの可能性があるので判定しない
                if (now - scheduled < TimeSpan.FromMinutes(30))
                    continue;

                // 予定時刻より後に設定を保存した（＝その回はまだ登録されていなかった）
                if (configSavedAt > scheduled)
                    continue;

                // 予定時刻に前の回がまだ実行中だった場合は、新しく始まらなくても実行済みとみなす（終わった時刻で比べる）。
                // 一部の設定だけの実行は、そのスケジュールのものだけを数える（ほかのスケジュールの実行では代わりにならない）
                bool ran = runs.Any(h => h.Timestamp + h.Duration >= scheduled.AddMinutes(-5) &&
                                         (!h.Partial || h.ScheduleIds?.Contains(entry.Id) == true));
                if (!ran) missed.Add((entry, scheduled));
            }
            return missed;
        }
    }
}
