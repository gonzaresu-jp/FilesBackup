using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>実行・事前チェックの対象設定と、無効のためスキップする設定の計画</summary>
    public readonly record struct TaskSelectionPlan(
        IReadOnlyList<(int Index, BackupTask Task)> Targets,
        IReadOnlyList<(int Index, BackupTask Task)> SkippedDisabled);

    /// <summary>
    /// 全体実行（有効な設定のみ対象・無効はスキップ）と単体実行（指定1件のみ対象）の絞り込みロジック。
    /// </summary>
    public static class BackupTaskSelection
    {
        /// <summary>
        /// 対象設定を絞り込む。
        /// <paramref name="targetIndex"/> が null のときは全体実行（Enabled == true を対象、false を SkippedDisabled に分類）。
        /// <paramref name="targetIndex"/> が指定されているときは単体実行（無効な設定でも明示指定として対象に含め、他の設定は対象外）。
        /// <paramref name="taskIds"/> が指定されているときは、全体実行をその設定だけに絞る（スケジュールの対象。無効な設定は全体実行と同じくスキップ）。
        /// </summary>
        public static TaskSelectionPlan Select(IReadOnlyList<BackupTask> tasks, int? targetIndex = null, IReadOnlySet<string>? taskIds = null)
        {
            ArgumentNullException.ThrowIfNull(tasks);

            if (targetIndex is int idx)
            {
                if (idx < 0 || idx >= tasks.Count)
                    throw new ArgumentOutOfRangeException(nameof(targetIndex));
                var task = tasks[idx];
                if (task == null)
                    return new TaskSelectionPlan(Array.Empty<(int, BackupTask)>(), Array.Empty<(int, BackupTask)>());
                return new TaskSelectionPlan(
                    new[] { (idx, task) },
                    Array.Empty<(int, BackupTask)>());
            }

            var targets = new List<(int, BackupTask)>();
            var skipped = new List<(int, BackupTask)>();
            for (int i = 0; i < tasks.Count; i++)
            {
                var task = tasks[i];
                if (task == null) continue;
                if (taskIds != null && (task.Id == null || !taskIds.Contains(task.Id))) continue;
                if (task.Enabled) targets.Add((i, task));
                else skipped.Add((i, task));
            }
            return new TaskSelectionPlan(targets, skipped);
        }

        /// <summary>
        /// 指定した設定が保存済み一覧のどのインデックスにあるかを探す。
        /// 保存時に空行や重複が除かれてインデックスがずれても追従できるようにする。
        /// </summary>
        public static int FindTaskIndex(IReadOnlyList<BackupTask> tasks, BackupTask target, int preferredIndex = -1)
        {
            ArgumentNullException.ThrowIfNull(tasks);
            ArgumentNullException.ThrowIfNull(target);

            if (string.IsNullOrWhiteSpace(target.Source) || string.IsNullOrWhiteSpace(target.Destination))
                return -1;

            if (preferredIndex >= 0 && preferredIndex < tasks.Count && SamePair(tasks[preferredIndex], target))
                return preferredIndex;

            for (int i = 0; i < tasks.Count; i++)
            {
                if (SamePair(tasks[i], target))
                    return i;
            }
            return -1;
        }

        private static bool SamePair(BackupTask? a, BackupTask? b) =>
            a != null && b != null &&
            string.Equals(a.Source, b.Source, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Destination, b.Destination, StringComparison.OrdinalIgnoreCase);
    }
}
