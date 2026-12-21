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

            // 同じ名前のタスクが別のユーザーのものなら、知らないうちに上書きしない
            if (!overwriteOtherUsersTask)
            {
                string? owner = FindOtherUserOwner(ts, targetName);
                if (owner != null)
                    throw new TaskOwnedByOtherUserException(owner);
            }

            // 失敗時に既存の正常なタスクまで消してしまわないよう、先に新しい定義を完全に組み立ててから上書き登録する
            var definition = BuildDefinition(ts, config, exePath);
            ts.RootFolder.RegisterTaskDefinition(targetName, definition);

            // 新名の登録が成功してから旧タスクを消す。別ユーザーのもの・所有者を確認できないもの・
            // 別の実行ファイルを起動するものには触らない
            if (oldName != null)
                RemoveLegacyTaskIfOwned(ts, oldName, exePath);
        }

        /// <summary>タスクの定義を組み立てる（登録はしない）</summary>
        internal static TaskDefinition BuildDefinition(TaskService ts, ScheduleConfig config, string exePath)
        {
            TaskDefinition td = ts.NewTask();
            td.RegistrationInfo.Description = L.T("FilesBackup 定期バックアップタスク");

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

            DateTime startBoundary = NextStartBoundary(config.Time, DateTime.Now);
            switch (config.Frequency)
            {
                case "毎日":
                    td.Triggers.Add(new DailyTrigger { DaysInterval = 1, StartBoundary = startBoundary });
                    break;

                case "毎週" when config.DaysOfWeek is { Count: > 0 }:
                    // WeeklyTrigger の既定値は日曜日なので、そこに OR すると常に日曜が含まれてしまう。先に組み立てて代入する
                    DaysOfTheWeek mask = 0;
                    foreach (var day in config.DaysOfWeek)
                        mask |= (DaysOfTheWeek)(1 << (int)day);
                    td.Triggers.Add(new WeeklyTrigger { StartBoundary = startBoundary, DaysOfWeek = mask });
                    break;

                case "起動時":
                    // 保存済みの設定名は互換のため「起動時」のまま。実際は、このユーザーのサインイン時に実行する。
                    // BootTrigger は登録に管理者権限が必要で、タスクも「ユーザーがサインインしているときだけ実行」なので
                    // サインイン前の OS 起動時には開始できない（設定・ログはユーザーごとの場所にあるため、サインイン前に動かす意味も無い）
                    td.Principal.LogonType = TaskLogonType.InteractiveToken;
                    td.Triggers.Add(new LogonTrigger { UserId = CurrentUserName() });
                    break;

                default:
                    throw new InvalidOperationException(L.T("スケジュール設定内容が不完全です（毎週の場合は曜日を選んでください）。"));
            }

            td.Actions.Add(new ExecAction(exePath, "auto", null));
            return td;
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
                if (!IsSameExecutable(path, exePath))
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

        /// <summary>
        /// 新しいタスクと旧タスクが同じ exe を起動する状態で両方残っているか（旧タスクの削除に失敗した場合）。
        /// 旧タスクが別の場所の FilesBackup を起動するものなら、二重実行ではないので false。
        /// </summary>
        private static bool HasDuplicateLegacyTask(TaskService ts, string legacyTaskName, string exe)
        {
            try
            {
                var legacy = ts.FindTask(legacyTaskName);
                if (legacy == null || !IsTaskOwnedByCurrentUser(legacy, out _))
                    return false;
                return IsSameExecutable(GetTaskExecutablePath(legacy), exe);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException)
            {
                return false;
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
        /// 自動実行のタスクを削除する（スケジュールを解除する）。タスクが無ければ false。
        /// 名前を省略したときは、このユーザーの現在のタスクと、このユーザーの旧タスク（あれば）を削除する。
        /// 別のユーザーの旧タスクには触らない。確認はアプリ側で行う。
        /// </summary>
        public static bool Unregister(string? taskName = null)
        {
            using var ts = new TaskService();
            if (taskName != null)
            {
                if (ts.FindTask(taskName) == null) return false;
                ts.RootFolder.DeleteTask(taskName, exceptionOnNotExists: false);
                return true;
            }

            bool removed = false;
            if (ts.FindTask(TaskName) != null)
            {
                ts.RootFolder.DeleteTask(TaskName, exceptionOnNotExists: false);
                removed = true;
            }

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

        /// <summary>
        /// この exe を実行する、このユーザーのタスクだけを削除する（アンインストール時）。
        /// 別の場所に入れた FilesBackup のタスクや、別のユーザーのタスクは残す。
        /// </summary>
        public static void UnregisterIfOwnedBy(string exePath)
        {
            using var ts = new TaskService();
            foreach (string name in new[] { TaskName, LegacyTaskName }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var task = ts.FindTask(name);
                if (task == null || !IsTaskOwnedByCurrentUser(task, out _))
                    continue;

                if (IsSameExecutable(GetTaskExecutablePath(task), exePath))
                    ts.RootFolder.DeleteTask(name, exceptionOnNotExists: false);
            }
        }

        public record TaskStatusInfo(bool Exists, DateTime? NextRun, DateTime? LastRun, string RunLevel, string ExecutablePath,
                                     string? Error = null, string? OtherUserOwner = null, string? TaskName = null,
                                     bool LegacyTaskRemaining = false);

        public static TaskStatusInfo GetStatus(string? taskName = null) =>
            GetStatus(taskName, taskName == null ? LegacyTaskName : null);

        internal static TaskStatusInfo GetStatus(string? taskName, string? legacyTaskName)
        {
            try
            {
                using var ts = new TaskService();
                bool useDefault = taskName == null;
                string name = taskName ?? TaskName;
                var task = ts.FindTask(name);

                // 以前の版の PC 共通タスクがこのユーザーのものとして残っていれば、その状態を返す
                // （別のユーザーの旧タスクはこのユーザーの登録としては扱わない）
                if (task == null && useDefault && legacyTaskName != null)
                {
                    var legacy = ts.FindTask(legacyTaskName);
                    if (legacy != null && IsTaskOwnedByCurrentUser(legacy, out _))
                    {
                        task = legacy;
                        name = legacyTaskName;
                    }
                }

                if (task == null)
                    return new TaskStatusInfo(false, null, null, "", "");

                DateTime? next = task.NextRunTime > new DateTime(2000, 1, 1) ? task.NextRunTime : null;
                DateTime? last = task.LastRunTime > new DateTime(2000, 1, 1) ? task.LastRunTime : null;
                // 訳さずに持ち、表示するときに L.T で訳す（言語を切り替えた後も、前の言語のまま残らないように）
                string level = task.Definition.Principal.RunLevel == TaskRunLevel.Highest ? "最高特権" : "標準権限";
                string exe = GetTaskExecutablePath(task) ?? "";
                // 旧タスクの削除に失敗して、同じ exe を起動するタスクが新旧 2 つ残っている場合に知らせる
                bool legacyRemaining = legacyTaskName != null &&
                    !string.Equals(name, legacyTaskName, StringComparison.OrdinalIgnoreCase) &&
                    HasDuplicateLegacyTask(ts, legacyTaskName, exe);
                string? owner = null;
                try { owner = FindOtherUserOwner(ts, name); } catch { }
                return new TaskStatusInfo(true, next, last, level, exe, OtherUserOwner: owner, TaskName: name,
                                          LegacyTaskRemaining: legacyRemaining);
            }
            catch (Exception ex)
            {
                return new TaskStatusInfo(false, null, null, "", "", ex.Message);
            }
        }

        /// <summary>now 以前で直近の予定実行時刻（起動時トリガーや不正な設定なら null）</summary>
        public static DateTime? LastScheduledOccurrence(ScheduleConfig config, DateTime now)
        {
            if (config.Frequency == "毎日")
            {
                DateTime today = now.Date + config.Time;
                return today <= now ? today : today.AddDays(-1);
            }

            if (config.Frequency == "毎週" && config.DaysOfWeek is { Count: > 0 })
            {
                for (int back = 0; back <= 7; back++)
                {
                    DateTime candidate = now.Date.AddDays(-back) + config.Time;
                    if (candidate <= now && config.DaysOfWeek.Contains(candidate.DayOfWeek))
                        return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// 予定の実行が行われていない場合、その予定時刻を返す。
        /// 判定材料：直近の予定時刻より後に開始した実行が履歴に無い／設定がその後に変更されていない。
        /// </summary>
        public static DateTime? FindMissedRun(ScheduleConfig config, IEnumerable<BackupResult> history, DateTime now, DateTime configSavedAt)
        {
            DateTime? scheduled = LastScheduledOccurrence(config, now);
            if (scheduled == null)
                return null;

            // 予定時刻の直後はまだ実行中・開始待ちの可能性があるので判定しない
            if (now - scheduled.Value < TimeSpan.FromMinutes(30))
                return null;

            // 予定時刻より後に設定を保存した（＝その回はまだ登録されていなかった）
            if (configSavedAt > scheduled.Value)
                return null;

            bool ran = history.Any(h => !h.Cancelled && h.Timestamp >= scheduled.Value.AddMinutes(-5));
            return ran ? null : scheduled;
        }
    }
}
