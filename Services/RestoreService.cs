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

        public record RestoreOutcome(int Files, long Bytes, int Errors, int Renamed, List<string> ErrorMessages, int SkippedLinks = 0);

        /// <summary>
        /// 復元画面で一覧を読み込んだときの設定（何番目の設定の、どのコピー元・コピー先か）。
        /// 設定の並べ替え・削除・編集の後に、別の設定のコピー元へ戻してしまわないよう、戻す直前に今の設定と照らし合わせる
        /// </summary>
        public sealed record RestoreTarget(int TaskIndex, string Source, string Destination)
        {
            /// <summary>tasks の同じ位置に、同じコピー元・コピー先の設定が今もあるか</summary>
            public bool Matches(IReadOnlyList<Models.BackupTask> tasks) =>
                TaskIndex >= 0 && TaskIndex < tasks.Count &&
                string.Equals(tasks[TaskIndex].Source, Source, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(tasks[TaskIndex].Destination, Destination, StringComparison.OrdinalIgnoreCase);

            /// <summary>
            /// 保存済みの設定に、同じコピー元・コピー先の組があるか。
            /// 画面で編集しただけ（未保存）のコピー元へ、別のコピー元のバックアップを「元の場所に戻す」ことがないように使う
            /// </summary>
            public bool IsSaved(IEnumerable<Models.BackupTask> savedTasks) =>
                savedTasks.Any(t => string.Equals(t.Source, Source, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(t.Destination, Destination, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>時点のフォルダが、そのコピー先（今のバックアップ、または前の版のフォルダ）の中にあるか</summary>
        public static bool SnapshotBelongsTo(string snapshotRoot, string destination)
        {
            if (string.IsNullOrWhiteSpace(snapshotRoot) || string.IsNullOrWhiteSpace(destination)) return false;
            try { return BackupManager.IsSameOrInside(snapshotRoot, destination); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }

        private const string StampFormat = VersionFolders.StampFormat;

        /// <summary>コピー先から戻せる時点の一覧（今のバックアップ → 新しい版の順）</summary>
        public static List<Snapshot> ListSnapshots(string destination)
        {
            string dst = Path.GetFullPath(NetworkPaths.ResolveOrThrow(destination));
            var list = new List<Snapshot> { new(L.T("今のバックアップ"), dst, null) };
            string versions = Path.Combine(dst, BackupManager.VersionsFolderName);
            if (!Directory.Exists(versions)) return list;

            DateTime now = DateTime.Now;
            foreach (var dir in Directory.EnumerateDirectories(versions))
            {
                string name = Path.GetFileName(dir);
                DateTime lastWrite;
                try { lastWrite = Directory.GetLastWriteTime(dir); }
                catch { lastWrite = DateTime.MinValue; }

                var info = VersionFolders.Classify(name, now, lastWrite);
                if (info.Kind == VersionFolderKind.NotVersionFolder)
                    continue;

                if (info.Kind == VersionFolderKind.Standard && info.Timestamp is { } when)
                {
                    list.Add(new Snapshot(L.F("{0:yyyy/MM/dd HH:mm} より前の版", when), dir, when));
                }
                else
                {
                    // 旧形式（和暦など）や日時を確定できない版も、名前を添えて復元の対象に含める
                    string format = info.Kind == VersionFolderKind.Legacy ? "旧形式の前の版（{0}）" : "日付を確認できない前の版（{0}）";
                    list.Add(new Snapshot(L.F(format, name), dir, null));
                }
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
        /// keepExisting のとき、戻す先に既にあるファイルは「名前 (復元前 日時).拡張子」に名前を変えて残す。
        /// 戻す先には一時ファイルにコピーしてから置き換えるので、途中で失敗しても戻す先にあったファイルはそのまま残る。
        /// シンボリックリンク・ジャンクションは辿らない（循環や、時点のフォルダの外を指すリンクがあるため）
        /// </summary>
        public static RestoreOutcome Restore(IEnumerable<string> items, string snapshotRoot, string targetRoot, bool keepExisting,
                                             CancellationToken ct, IProgress<string>? progress = null)
        {
            int files = 0, errors = 0, renamed = 0, skippedLinks = 0;
            long bytes = 0;
            var messages = new List<string>();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            // ドライブ文字（Z: など）と UNC が混ざっていても相対パスを正しく求められるよう、すべて同じ書き方にそろえる
            string root = Normalize(snapshotRoot);
            string target = Normalize(targetRoot);

            void AddError(string message)
            {
                errors++;
                if (messages.Count < 200) messages.Add(message);
            }

            void SkipLink(string path)
            {
                skippedLinks++;
                Logger.Warn(L.F("リンク（ジャンクションなど）は戻さずにスキップしました: {0}", path));
            }

            void RestoreFile(string path)
            {
                ct.ThrowIfCancellationRequested();
                string rel = Path.GetRelativePath(root, path);
                string dest = Path.GetFullPath(Path.Combine(target, rel));
                // 相対パスにならない（別のドライブ・共有）や、戻す先の外に出る場合は戻さない
                if (Path.IsPathRooted(rel) || rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    !IsInside(dest, target) || IsInside(dest, root))
                {
                    AddError(L.F("戻す先を決められません: {0}", path));
                    Logger.Warn(L.F("復元できませんでした: {0} -> {1} - {2}", path, dest, L.T("戻す先を決められません")));
                    return;
                }

                string dir = Path.GetDirectoryName(dest)!;
                string temp = Path.Combine(dir, $"~fbrestore-{Guid.NewGuid():N}.tmp");
                string? kept = null;
                FileAttributes? oldAttrs = null;
                try
                {
                    Directory.CreateDirectory(dir);
                    // まず一時ファイルにコピーする（失敗しても、戻す先にあったファイルには触れない）
                    File.Copy(path, temp, overwrite: false);
                    long length = new FileInfo(temp).Length;

                    if (File.Exists(dest))
                    {
                        if (keepExisting)
                        {
                            kept = UniqueKeptName(dest, stamp);
                            File.Move(dest, kept);
                        }
                        else
                        {
                            // 読み取り専用・隠し・システム属性のファイルは、そのままでは上書きできない
                            const FileAttributes blocking = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
                            var attrs = File.GetAttributes(dest);
                            if ((attrs & blocking) != 0)
                            {
                                File.SetAttributes(dest, attrs & ~blocking);
                                oldAttrs = attrs;
                            }
                        }
                    }

                    try
                    {
                        File.Move(temp, dest, overwrite: !keepExisting);
                    }
                    catch
                    {
                        // 置き換えに失敗したら、名前を変えた既存のファイルを元の名前に戻す
                        if (kept != null)
                        {
                            try { File.Move(kept, dest); kept = null; }
                            catch (Exception rollback) { Logger.Warn(L.F("名前を変えたファイルを元に戻せませんでした: {0} - {1}", kept, rollback.Message)); }
                        }
                        else if (oldAttrs != null)
                        {
                            // 属性を外した後に置き換えに失敗した場合も、既存ファイルの属性を元に戻す
                            try { if (File.Exists(dest)) File.SetAttributes(dest, oldAttrs.Value); } catch { }
                        }
                        throw;
                    }

                    if (kept != null) renamed++;
                    files++;
                    bytes += length;
                    progress?.Report(rel);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AddError($"{path}: {ex.Message}");
                    Logger.Warn(L.F("復元できませんでした: {0} -> {1} - {2}", path, dest, ex.Message));
                }
                finally
                {
                    try
                    {
                        if (File.Exists(temp))
                        {
                            File.SetAttributes(temp, FileAttributes.Normal);   // 読み取り専用のファイルをコピーした場合も消せるように
                            File.Delete(temp);
                        }
                    }
                    catch { }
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
                        foreach (var sub in new DirectoryInfo(current).EnumerateDirectories())
                        {
                            // 今のバックアップから戻すときは、前の版のフォルダは戻さない
                            if (sub.Name.Equals(BackupManager.VersionsFolderName, StringComparison.OrdinalIgnoreCase)) continue;
                            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                SkipLink(sub.FullName);
                                continue;
                            }
                            stack.Push(sub.FullName);
                        }
                        foreach (var file in Directory.EnumerateFiles(current))
                            RestoreFile(file);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        AddError($"{current}: {ex.Message}");
                    }
                }
            }

            Logger.Info(L.F("=== 復元開始: {0} -> {1} ===", root, target));
            foreach (var item in items)
            {
                string full = Normalize(item);
                if (IsInside(target, root))
                    throw new ArgumentException(L.T("戻す先に、バックアップの中のフォルダは選べません"));
                if (!IsInside(full, root))
                    throw new ArgumentException(L.F("戻す対象が、選んだ時点のフォルダの外にあります: {0}", full));

                if (Directory.Exists(full))
                {
                    if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) SkipLink(full);
                    else RestoreDir(full);
                }
                else if (File.Exists(full))
                {
                    RestoreFile(full);
                }
            }
            Logger.Info(L.F("=== 復元完了: {0} 件（{1}）, エラー {2} 件, 名前を変えて残した既存のファイル {3} 件 ===", files, BackupManager.FormatBytes(bytes), errors, renamed));
            return new RestoreOutcome(files, bytes, errors, renamed, messages, skippedLinks);
        }

        // 行き先を決められないネットワークドライブは例外にする（意図しない共有に戻さない。#49）。
        // 末尾の区切り文字は除くが、ドライブ直下（E:\）は残す（"E:" はそのドライブの「今のフォルダ」を指してしまうため）
        private static string Normalize(string path) =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(NetworkPaths.ResolveOrThrow(path)));

        /// <summary>正規化済みの path が parent と同じ、またはその配下か</summary>
        private static bool IsInside(string path, string parent)
        {
            string p = path.TrimEnd(Path.DirectorySeparatorChar), r = parent.TrimEnd(Path.DirectorySeparatorChar);
            return p.Equals(r, StringComparison.OrdinalIgnoreCase) ||
                   p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>「名前 (復元前 日時).拡張子」。既にあれば「名前 (復元前 日時 2).拡張子」… と、既存のファイルを上書きしない名前にする</summary>
        private static string UniqueKeptName(string dest, string stamp)
        {
            string dir = Path.GetDirectoryName(dest)!;
            string name = Path.GetFileNameWithoutExtension(dest), ext = Path.GetExtension(dest);
            for (int n = 1; ; n++)
            {
                string suffix = n == 1 ? stamp : $"{stamp} {n}";
                string kept = Path.Combine(dir, L.F("{0} (復元前 {1}){2}", name, suffix, ext));
                if (!File.Exists(kept) && !Directory.Exists(kept)) return kept;
            }
        }
    }
}
