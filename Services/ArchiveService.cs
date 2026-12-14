using System.Globalization;
using System.Text;
using FilesBackup.Models;
using ICSharpCode.SharpZipLib.Zip;

namespace FilesBackup.Services
{
    /// <summary>
    /// コピー元をパスワード付きの ZIP（AES-256）にまとめる。
    /// 開くには 7-Zip などの AES に対応したソフトが必要（Windows 標準の ZIP 表示では開けない）。
    /// </summary>
    public static class ArchiveService
    {
        public const string FilePrefix = "FilesBackup_";
        private const string StampFormat = "yyyy-MM-dd_HHmmss";

        public record ArchiveOutcome(string Source, string? ZipPath, int Files, long Bytes, int Errors, string Message);

        /// <summary>コピー元のパスから、ZIP の名前に使うラベルを作る（D:\Work\資料 → D_Work_資料）</summary>
        public static string LabelFor(string source)
        {
            var sb = new StringBuilder();
            foreach (char ch in source.TrimEnd('\\', '/'))
                sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '.' ? ch : '_');
            string label = sb.ToString().Trim('_');
            while (label.Contains("__")) label = label.Replace("__", "_");
            if (label.Length > 80) label = label[..80];
            return label.Length == 0 ? "root" : label;
        }

        /// <summary>このコピー元の ZIP を、新しい順に返す</summary>
        public static List<(string Path, DateTime Created)> ListArchives(string folder, string source)
        {
            var list = new List<(string, DateTime)>();
            string prefix = FilePrefix + LabelFor(source) + "_";
            if (!Directory.Exists(folder)) return list;
            foreach (var file in Directory.EnumerateFiles(folder, prefix + "*.zip"))
            {
                string stamp = Path.GetFileNameWithoutExtension(file)[prefix.Length..];
                if (DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when))
                    list.Add((file, when));
            }
            return list.OrderByDescending(x => x.Item2).ToList();
        }

        public static bool IsDue(ArchiveConfig config, string source, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(config.Folder)) return false;
            var latest = ListArchives(Path.GetFullPath(NetworkPaths.Resolve(config.Folder)), source).FirstOrDefault();
            return latest.Path == null || now - latest.Created >= TimeSpan.FromDays(Math.Max(1, config.IntervalDays)) - TimeSpan.FromHours(1);
        }

        /// <summary>
        /// source を ZIP にまとめる。includeFile / includeDir で除外設定を適用する。
        /// 作りかけのファイルは .partial のまま残さず、完成してから名前を付ける
        /// </summary>
        public static ArchiveOutcome Create(string source, string folder, string password, DateTime now,
                                            Func<FileInfo, bool> includeFile, Func<DirectoryInfo, bool> includeDir,
                                            CancellationToken ct, Action<string>? status = null, RateLimiter? limiter = null)
        {
            if (string.IsNullOrEmpty(password))
                return new ArchiveOutcome(source, null, 0, 0, 1, L.T("暗号化アーカイブのパスワードが設定されていない（または、この PC・ユーザーでは読めない）ため作成しませんでした"));

            string src = Path.GetFullPath(NetworkPaths.Resolve(source));
            if (!Directory.Exists(src))
                return new ArchiveOutcome(source, null, 0, 0, 1, L.F("コピー元が見つかりません: {0}", src));

            string outDir = Path.GetFullPath(NetworkPaths.Resolve(folder));
            Directory.CreateDirectory(outDir);
            string zipPath = Path.Combine(outDir, $"{FilePrefix}{LabelFor(source)}_{now.ToString(StampFormat, CultureInfo.InvariantCulture)}.zip");
            string partial = zipPath + ".partial";

            int files = 0, errors = 0;
            long bytes = 0;
            var buffer = new byte[256 * 1024];
            try
            {
                using (var fs = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipOutputStream(fs) { Password = password, IsStreamOwner = false })
                {
                    zip.SetLevel(6);
                    zip.UseZip64 = UseZip64.Dynamic;

                    var stack = new Stack<DirectoryInfo>();
                    stack.Push(new DirectoryInfo(src));
                    while (stack.Count > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        var dir = stack.Pop();
                        FileInfo[] dirFiles;
                        DirectoryInfo[] subDirs;
                        try
                        {
                            dirFiles = dir.GetFiles();
                            subDirs = dir.GetDirectories();
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            errors++;
                            Logger.Warn(L.F("暗号化アーカイブ: フォルダを読み取れません: {0} - {1}", dir.FullName, ex.Message));
                            continue;
                        }

                        foreach (var sub in subDirs)
                        {
                            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;   // リンクは辿らない
                            if (includeDir(sub)) stack.Push(sub);
                        }

                        foreach (var file in dirFiles)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!includeFile(file)) continue;
                            string rel = Path.GetRelativePath(src, file.FullName).Replace('\\', '/');
                            try
                            {
                                using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                                var entry = new ZipEntry(ZipEntry.CleanName(rel))
                                {
                                    DateTime = file.LastWriteTime,
                                    Size = file.Length,
                                    AESKeySize = 256,
                                    IsUnicodeText = true,
                                };
                                zip.PutNextEntry(entry);
                                int read;
                                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    limiter?.Consume(read, ct);
                                    zip.Write(buffer, 0, read);
                                }
                                zip.CloseEntry();
                                files++;
                                bytes += file.Length;
                                if (files % 200 == 0) status?.Invoke(L.F("暗号化アーカイブを作成中: {0:N0} 件", files));
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                errors++;
                                if (errors <= 50)
                                    Logger.Warn(L.F("暗号化アーカイブ: 読み取れないファイルをスキップ: {0} - {1}", file.FullName, ex.Message));
                            }
                        }
                    }
                    zip.Finish();
                }

                File.Move(partial, zipPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(partial)) File.Delete(partial); } catch { }
                throw;
            }

            long size = new FileInfo(zipPath).Length;
            string msg = L.F("暗号化アーカイブを作成: {0}（{1:N0} 件, {2}）", zipPath, files, BackupManager.FormatBytes(size)) +
                         (errors > 0 ? L.F(" / 読み取れないファイル {0:N0} 件", errors) : "");
            Logger.Info(msg);
            return new ArchiveOutcome(source, zipPath, files, bytes, errors, msg);
        }

        /// <summary>残す世代数を超えた古い ZIP を削除する</summary>
        public static int Prune(string folder, string source, int keep)
        {
            int removed = 0;
            foreach (var (path, _) in ListArchives(Path.GetFullPath(NetworkPaths.Resolve(folder)), source).Skip(Math.Max(1, keep)))
            {
                try { File.Delete(path); removed++; }
                catch (Exception ex) { Logger.Warn(L.F("古い暗号化アーカイブを削除できませんでした: {0} - {1}", path, ex.Message)); }
            }
            return removed;
        }
    }
}
