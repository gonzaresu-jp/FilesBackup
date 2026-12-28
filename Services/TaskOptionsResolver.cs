using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>
    /// 全体オプション（<see cref="BackupOptions"/>）とバックアップ設定ごとの個別上書き（<see cref="BackupTask"/>）から、
    /// その設定で実際に使うオプション（実効オプション）を解決する。
    /// 未指定（null）の項目は全体オプションを継承する。
    /// </summary>
    public static class TaskOptionsResolver
    {
        /// <summary>全体設定と設定ごとの個別上書きを合成した実効オプションを返す（入力オブジェクトは変更しない）</summary>
        public static BackupOptions Resolve(BackupOptions? global, BackupTask? task)
        {
            var effective = (global ?? new BackupOptions()).Clone();
            if (task == null) return effective;

            if (task.MirrorMode.HasValue)
                effective.MirrorMode = task.MirrorMode.Value;
            if (task.KeepVersions.HasValue)
                effective.KeepVersions = task.KeepVersions.Value;
            if (task.VersionRetentionDays.HasValue)
                effective.VersionRetentionDays = Math.Max(1, task.VersionRetentionDays.Value);
            if (task.MaxVersionBytes.HasValue)
                effective.MaxVersionBytes = Math.Max(0, task.MaxVersionBytes.Value);
            if (task.CompareByHash.HasValue)
                effective.CompareByHash = task.CompareByHash.Value;

            return effective;
        }

        /// <summary>この設定に全体設定からの個別上書きが 1 つでもあるか</summary>
        public static bool HasOverrides(BackupTask? task) =>
            task != null && (
                task.MirrorMode.HasValue ||
                task.KeepVersions.HasValue ||
                task.VersionRetentionDays.HasValue ||
                task.MaxVersionBytes.HasValue ||
                task.CompareByHash.HasValue);
    }
}
