using System.Globalization;

namespace FilesBackup.Services
{
    /// <summary>
    /// バックアップから戻す。コピー先そのもの（今のバックアップ）と、世代管理で残した前の版（日時のフォルダ）の
    /// どちらからでも、ファイル・フォルダを選んで戻せる。
    /// </summary>
    public static class RestoreService
    {
        /// <summary>戻せる時点。When が null は「今のバックアップ」</summary>
        public record Snapshot(string Label, string Root, DateTime? When);

        public record RestoreOutcome(int Files, long Bytes, int Errors, int Renamed, List<string> ErrorMessages);

        private const string StampFormat = "yyyy-MM-dd_HHmmss";

        /// <summary>コピー先から戻せる時点の一覧（今のバックアップ → 新しい版の順）</summary>
        public static List<Snapshot> ListSnapshots(string destination)
        {
            string dst = Path.GetFullPath(NetworkPaths.Resolve(destination));
            var list = new List<Snapshot> { new(L.T("今のバックアップ"), dst, null) };
            string versions = Path.Combine(dst, BackupManager.VersionsFolderName);
            if (!Directory.Exists(versions)) return list;

            foreach (var dir in Directory.EnumerateDirectories(versions))
            {
                if (DateTime.TryParseExact(Path.GetFileName(dir), StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                    list.Add(new Snapshot(L.F("{0:yyyy/MM/dd HH:mm} より前の版", when), dir, when));
            }
            return list.Take(1).Concat(list.Skip(1).OrderByDescending(s => s.When)).ToList();
        }

        /// <summary>あるファイル（コピー先からの相対パス）の版の一覧（今のバックアップ → 新しい版の順）</summary>
        public static List<(Snapshot Snapshot, FileInfo File)> FindVersionsOf(string destination, string relativePath)
        {
            var result = new List<(Snapshot, FileInfo)>();
            foreach (var snap in ListSnapshots(destination))
            {
                var file = new FileInfo(Path.Combine(snap.Root, relativePath));
                if (file.Exists) result.Add((snap, file));
            }
            return result;
        }

        /// <summary>
        /// items（snapshotRoot 配下のファイル・フォルダ）を targetRoot の同じ相対パスに戻す。
        /// keepExisting のとき、戻す先に既にあるファイルは「名前 (復元前 日時).拡張子」に名前を変えて残す
        /// </summary>
        public static RestoreOutcome Restore(IEnumerable<string> items, string snapshotRoot, string targetRoot, bool keepExisting,
                                             CancellationToken ct, IProgress<string>? progress = null)
        {
            int files = 0, errors = 0, renamed = 0;
            long bytes = 0;
            var messages = new List<string>();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string root = Path.GetFullPath(snapshotRoot);
            string target = Path.GetFullPath(NetworkPaths.Resolve(targetRoot));

            void RestoreFile(string path)
            {
                ct.ThrowIfCancellationRequested();
                string rel = Path.GetRelativePath(root, path);
                string dest = Path.Combine(target, rel);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (File.Exists(dest))
                    {
                        if (keepExisting)
                        {
                            string kept = Path.Combine(Path.GetDirectoryName(dest)!,
                                L.F("{0} (復元前 {1}){2}", Path.GetFileNameWithoutExtension(dest), stamp, Path.GetExtension(dest)));
                            File.Move(dest, kept, overwrite: true);
                            renamed++;
                        }
                        else
                        {
                            // 読み取り専用・隠し・システム属性のファイルは、そのままでは上書きできない
                            const FileAttributes blocking = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
                            var attrs = File.GetAttributes(dest);
                            if ((attrs & blocking) != 0) File.SetAttributes(dest, attrs & ~blocking);
                        }
                    }
                    File.Copy(path, dest, overwrite: true);
                    files++;
                    bytes += new FileInfo(path).Length;
                    progress?.Report(rel);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors++;
                    if (messages.Count < 200) messages.Add($"{path}: {ex.Message}");
                    Logger.Warn(L.F("復元できませんでした: {0} -> {1} - {2}", path, dest, ex.Message));
                }
            }

            void RestoreDir(string dir)
            {
                var stack = new Stack<string>();
                stack.Push(dir);
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    string current = stack.Pop();
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(current))
                        {
                            // 今のバックアップから戻すときは、前の版のフォルダは戻さない
                            if (Path.GetFileName(sub).Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase)) continue;
                            stack.Push(sub);
                        }
                        foreach (var file in Directory.EnumerateFiles(current))
                            RestoreFile(file);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        errors++;
                        if (messages.Count < 200) messages.Add($"{current}: {ex.Message}");
                    }
                }
            }

            Logger.Info(L.F("=== 復元開始: {0} -> {1} ===", root, target));
            foreach (var item in items)
            {
                string full = Path.GetFullPath(item);
                if (BackupManager.IsSameOrInside(target, root))
                    throw new ArgumentException(L.T("戻す先に、バックアップの中のフォルダは選べません"));
                if (!BackupManager.IsSameOrInside(full, root))
                    throw new ArgumentException(L.F("戻す対象が、選んだ時点のフォルダの外にあります: {0}", full));

                if (Directory.Exists(full)) RestoreDir(full);
                else if (File.Exists(full)) RestoreFile(full);
            }
            Logger.Info(L.F("=== 復元完了: {0} 件（{1}）, エラー {2} 件, 名前を変えて残した既存のファイル {3} 件 ===", files, BackupManager.FormatBytes(bytes), errors, renamed));
            return new RestoreOutcome(files, bytes, errors, renamed, messages);
        }
    }
}
