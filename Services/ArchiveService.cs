using System.Globalization;
using System.Security.Cryptography;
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

        /// <summary>
        /// コピー元のパスから、ZIP の名前に使うラベルを作る（D:\Work\資料 → D_Work_資料~1a2b3c4d）。
        /// 末尾の ~xxxxxxxx はコピー元のパスから作る識別子。記号を _ に置き換えたり長い名前を縮めたりしても、
        /// 別のコピー元（D:\Work\A_B と D:\Work\A B など）が同じ名前にならず、互いの ZIP を上書き・削除しない
        /// </summary>
        public static string LabelFor(string source)
        {
            string key = SourceKey(source);
            var sb = new StringBuilder();
            foreach (char ch in source.Trim().TrimEnd('\\', '/'))
                sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '.' ? ch : '_');
            string label = sb.ToString().Trim('_');
            while (label.Contains("__")) label = label.Replace("__", "_");
            if (label.Length > 80) label = label[..80];
            if (label.Length == 0) label = "root";
            string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8].ToLowerInvariant();
            return label + "~" + id;
        }

        /// <summary>同じコピー元かを比べるための形（フルパス・末尾の区切りなし・大文字）</summary>
        public static string SourceKey(string source)
        {
            string s = source.Trim();
            try { s = Path.GetFullPath(s); } catch { }
            s = s.TrimEnd('\\', '/');
            return s.ToUpperInvariant();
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
                                            CancellationToken ct, Action<string>? status = null, RateLimiter? limiter = null,
                                            Action<CancellationToken>? waitWhilePaused = null)
        {
            if (string.IsNullOrEmpty(password))
                return new ArchiveOutcome(source, null, 0, 0, 1, L.T("暗号化アーカイブのパスワードが設定されていない（または、この PC・ユーザーでは読めない）ため作成しませんでした"));

            // 行き先を決められないネットワークドライブは使わない（覚えた割り当てが古いと、意図しない共有に書くため。#49）
            if (!NetworkPaths.TryResolve(source, out string src, out string unknown))
                return new ArchiveOutcome(source, null, 0, 0, 1, L.F("コピー元に接続できません: {0}", unknown));
            if (!NetworkPaths.TryResolve(folder, out string outDir, out unknown))
                return new ArchiveOutcome(source, null, 0, 0, 1, L.F("コピー先に接続できません: {0}", unknown));
            src = Path.GetFullPath(src);
            outDir = Path.GetFullPath(outDir);

            if (!Directory.Exists(src))
                return new ArchiveOutcome(source, null, 0, 0, 1, L.F("コピー元が見つかりません: {0}", src));

            // 保存先がコピー元の中にあると、前に作った ZIP を次の ZIP に取り込み続けて大きくなっていくため作らない
            // （保存先、またはコピー元までの途中のフォルダが除外されていれば、ZIP は取り込まれないので作る）
            bool inside = BackupManager.IsSameOrInside(outDir, src);
            bool created = inside && !Directory.Exists(outDir);
            Directory.CreateDirectory(outDir);
            if (inside && !IsOutsideTraversal(outDir, src, includeDir))
            {
                if (created)
                    try { Directory.Delete(outDir); } catch { }
                return new ArchiveOutcome(source, null, 0, 0, 1,
                    L.F("暗号化アーカイブの保存先がコピー元の中にあるため作成しませんでした（保存先をコピー元の外にするか、除外してください）: {0}", outDir));
            }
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
                            // リンク（ジャンクション・シンボリックリンク）は辿らない。OneDrive などのクラウドのフォルダは
                            // リパースポイントでもリンクではないので含める
                            if (BackupManager.IsLink(sub)) continue;
                            if (includeDir(sub)) stack.Push(sub);
                        }

                        foreach (var file in dirFiles)
                        {
                            ct.ThrowIfCancellationRequested();
                            waitWhilePaused?.Invoke(ct);   // 一時停止中はここで待つ
                            if (!includeFile(file)) continue;
                            string rel = Path.GetRelativePath(src, file.FullName).Replace('\\', '/');

                            // 開けないファイル（使用中・権限なし）は、ZIP に何も書かずにスキップする
                            FileStream input;
                            try
                            {
                                input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                errors++;
                                if (errors <= 50)
                                    Logger.Warn(L.F("暗号化アーカイブ: 読み取れないファイルをスキップ: {0} - {1}", file.FullName, ex.Message));
                                continue;
                            }

                            long written = 0;
                            Exception? readError = null;
                            using (input)
                            {
                                // 大きさは前もって決めない（一覧を取った後や読んでいる間に大きさが変わっても、読んだ分をそのまま記録する。
                                // リンクを辿る設定のシンボリックリンクは、一覧の大きさが 0 になるため）
                                var entry = new ZipEntry(ZipEntry.CleanName(rel))
                                {
                                    DateTime = file.LastWriteTime,
                                    AESKeySize = 256,
                                    IsUnicodeText = true,
                                };
                                zip.PutNextEntry(entry);
                                while (true)
                                {
                                    int read;
                                    try
                                    {
                                        read = input.Read(buffer, 0, buffer.Length);
                                    }
                                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                                    {
                                        readError = ex;   // 読み取りのエラー：このファイルの項目を閉じて続ける
                                        break;
                                    }
                                    if (read == 0) break;
                                    limiter?.Consume(read, ct);
                                    // 書き込み（保存先）のエラーは、容量不足・NAS の切断などなので、アーカイブ全体を中止する
                                    zip.Write(buffer, 0, read);
                                    written += read;
                                }
                                // 読み取りに失敗しても項目は必ず閉じる（閉じずに次へ進むと ZIP 全体が壊れる）
                                zip.CloseEntry();
                            }

                            if (readError != null)
                            {
                                errors++;
                                if (errors <= 50)
                                    Logger.Warn(L.F("暗号化アーカイブ: 読み取りの途中で失敗しました（ZIP 内のこのファイルは不完全です）: {0} - {1}", file.FullName, readError.Message));
                                continue;
                            }

                            files++;
                            bytes += written;
                            if (files % 200 == 0) status?.Invoke(L.F("暗号化アーカイブを作成中: {0:N0} 件", files));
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

        /// <summary>コピー元の中のフォルダ dir が、走査で辿られないか（dir 自身か、コピー元までの途中のフォルダが除外・リンク）</summary>
        private static bool IsOutsideTraversal(string dir, string src, Func<DirectoryInfo, bool> includeDir)
        {
            string root = src.TrimEnd('\\', '/');
            for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            {
                if (d.FullName.TrimEnd('\\', '/').Length <= root.Length)
                    return false;   // コピー元まで来た（コピー元自体は対象外にできない）
                if (BackupManager.IsLink(d) || !includeDir(d))
                    return true;
            }
            return false;
        }

        /// <summary>残す世代数を超えた古い ZIP を削除する</summary>
        public static int Prune(string folder, string source, int keep)
        {
            int removed = 0;
            if (!NetworkPaths.TryResolve(folder, out string resolved, out _)) return 0;
            foreach (var (path, _) in ListArchives(Path.GetFullPath(resolved), source).Skip(Math.Max(1, keep)))
            {
                try { File.Delete(path); removed++; }
                catch (Exception ex) { Logger.Warn(L.F("古い暗号化アーカイブを削除できませんでした: {0} - {1}", path, ex.Message)); }
            }
            return removed;
        }
    }
}
