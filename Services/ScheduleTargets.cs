using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>スケジュールで実行する範囲</summary>
    /// <param name="TaskIds">対象の設定（<see cref="BackupTask.Id"/>）。null はすべての設定</param>
    /// <param name="ScheduleIds">この実行が受け持つスケジュール（履歴に残し、取りこぼしや失敗をスケジュールごとに判定する）</param>
    /// <param name="Name">履歴・ログに出す名前</param>
    public sealed record BackupScope(IReadOnlySet<string>? TaskIds, IReadOnlyList<string> ScheduleIds, string Name);

    /// <summary>自動実行のときに、起動されたスケジュールから対象の設定を決める</summary>
    public static class ScheduleTargets
    {
        public enum Status
        {
            Ok,
            /// <summary>設定に無いスケジュール（設定の入れ替えなどで、登録済みのタスクだけが残っている）</summary>
            NotFound,
            /// <summary>無効にしたスケジュール</summary>
            Disabled,
            /// <summary>対象の設定が1つも残っていない（すべて削除された）</summary>
            NoTargets,
        }

        /// <param name="Scope">実行する範囲。null は、スケジュールを指定しない実行（有効な設定をすべて実行する）</param>
        /// <param name="MissingTasks">対象のうち、もう無い設定の数</param>
        public sealed record Resolution(Status Status, BackupScope? Scope, int MissingTasks = 0);

        /// <summary>
        /// 起動の引数で指定されたスケジュールの対象を決める。
        /// <paramref name="scheduleId"/> が null（引数が "auto" だけ）なのは、以前の版が登録したタスク。
        /// 保存し直していなくても、以前の版と同じく、有効な設定をすべて実行する
        /// </summary>
        public static Resolution Resolve(string? scheduleId, ScheduleConfig? config, IReadOnlyList<BackupTask> tasks)
        {
            if (scheduleId == null) return new(Status.Ok, null);

            var entry = config == null ? null : ScheduleEntries.Of(config).FirstOrDefault(e => e.Id == scheduleId);
            if (entry == null) return new(Status.NotFound, null);
            if (!entry.Enabled) return new(Status.Disabled, null);

            string name = ScheduleEntries.DisplayName(entry);
            if (entry.TaskIds == null) return new(Status.Ok, new BackupScope(null, new[] { entry.Id }, name));

            var known = KnownTargets(entry, tasks);
            int missing = entry.TaskIds.Count - known.Count;
            return known.Count == 0
                ? new(Status.NoTargets, null, missing)
                : new(Status.Ok, new BackupScope(known, new[] { entry.Id }, name), missing);
        }

        private static HashSet<string> KnownTargets(ScheduleEntry entry, IEnumerable<BackupTask> tasks)
        {
            var existing = tasks.Where(t => t?.Id != null).Select(t => t.Id!).ToHashSet(StringComparer.Ordinal);
            existing.IntersectWith(entry.TaskIds!);
            return existing;
        }

        /// <summary>複数のスケジュールをまとめて実行する範囲（取りこぼした予定を、今すぐ実行するとき）</summary>
        public static BackupScope Combine(IReadOnlyList<ScheduleEntry> entries) => new(
            entries.Any(e => e.TaskIds == null) ? null : entries.SelectMany(e => e.TaskIds!).ToHashSet(StringComparer.Ordinal),
            entries.Select(e => e.Id).ToList(),
            string.Join(L.IsEnglish ? ", " : "・", entries.Select(ScheduleEntries.DisplayName)));

        /// <summary>
        /// スケジュールの対象から、もう無い設定を除く（保存する前に呼ぶ）。
        /// 1つも残らなかったスケジュールは対象が空になり、<see cref="ScheduleEntries.FindError"/> で見つかる
        /// </summary>
        public static void RemoveMissing(ScheduleConfig config, IReadOnlySet<string> knownTaskIds)
        {
            foreach (var entry in ScheduleEntries.Of(config))
                entry.TaskIds?.RemoveAll(id => !knownTaskIds.Contains(id));
        }

        /// <summary>有効なスケジュールのうち、対象の設定が1つも残っていないもの</summary>
        public static List<ScheduleEntry> WithoutTargets(ScheduleConfig config, IReadOnlyList<BackupTask> tasks) =>
            ScheduleEntries.Of(config).Where(e => e.Enabled && e.TaskIds != null && KnownTargets(e, tasks).Count == 0).ToList();

        /// <summary>どの有効なスケジュールの対象にもなっていない、有効な設定（自動ではバックアップされない）</summary>
        public static List<BackupTask> Uncovered(ScheduleConfig config, IReadOnlyList<BackupTask> tasks)
        {
            var enabled = ScheduleEntries.Of(config).Where(e => e.Enabled).ToList();
            if (enabled.Count == 0 || enabled.Any(e => e.TaskIds == null)) return new();
            var covered = enabled.SelectMany(e => e.TaskIds!).ToHashSet(StringComparer.Ordinal);
            return tasks.Where(t => t is { Enabled: true } && !covered.Contains(t.Id ?? "") &&
                                    !string.IsNullOrWhiteSpace(t.Source) && !string.IsNullOrWhiteSpace(t.Destination)).ToList();
        }
    }
}
