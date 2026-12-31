using System.Security.Cryptography;
using System.Text;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>
    /// バックアップ設定の識別子（<see cref="BackupTask.Id"/>）。スケジュールが対象の設定を指すのに使う。
    /// 並べ替えやコピー元・コピー先の変更があっても、同じ設定を指し続けられるようにする
    /// </summary>
    public static class BackupTaskIds
    {
        /// <summary>画面で追加した設定の識別子</summary>
        public static string New() => Guid.NewGuid().ToString("N")[..12];

        /// <summary>
        /// 識別子が無い設定（以前の版の設定）と、手で書き換えて重複した識別子を補う。
        /// コピー元・コピー先から決めるので、保存していなくても、読み込むたびに同じ識別子になる
        /// </summary>
        public static void Ensure(IEnumerable<BackupTask?> tasks)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            var missing = new List<BackupTask>();
            foreach (var task in tasks)
            {
                if (task == null) continue;
                if (string.IsNullOrWhiteSpace(task.Id) || !used.Add(task.Id)) missing.Add(task);
            }

            foreach (var task in missing)
            {
                int n = 0;
                string id;
                do id = Derive(task, n++);
                while (!used.Add(id));
                task.Id = id;
            }
        }

        private static string Derive(BackupTask task, int n)
        {
            string key = $"{task.Source}\n{task.Destination}\n{n}".ToUpperInvariant();
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        }
    }
}
