using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FilesBackup.Models;
using FilesBackup.Services;
using Microsoft.Win32.SafeHandles;

namespace EngineTests;

// バックアップエンジン・暗号化アーカイブの不具合（#25 #26 #33）の回帰テスト
internal static partial class Program
{
    // ================= #25 リンクではないリパースポイント =================

    private static void CloudPlaceholdersAreNotLinks()
    {
        // OneDrive と同じクラウド フィルター（cldflt）のプレースホルダーを一時的な同期ルートに作る。
        // リパースポイント属性は付くがリンクではない（ジャンクション・シンボリックリンクとは違う）
        string src = D("cf_src"), dst = D("cf_dst"), arcOut = Path.Combine(_root, "cf_arc");
        F(Path.Combine(src, "cloudDir", "a.txt"), "in cloud folder");
        F(Path.Combine(src, "cloud.txt"), "cloud file");
        F(Path.Combine(src, "plain.txt"), "plain");
        F(Path.Combine(dst, "stale.txt"), "only in destination");

        if (!CloudFiles.TryRegister(src, out string why) || !CloudFiles.TryRegister(dst, out why))
        {
            Console.WriteLine($"SKIP  クラウドのプレースホルダーを作れません（{why}）");
            CloudFiles.UnregisterAll();
            return;
        }

        sbyte previousMode = CloudFiles.ExposePlaceholders();
        try
        {
            bool converted = CloudFiles.TryConvert(Path.Combine(src, "cloudDir"), out why) &&
                             CloudFiles.TryConvert(Path.Combine(src, "cloudDir", "a.txt"), out why) &&
                             CloudFiles.TryConvert(Path.Combine(src, "cloud.txt"), out why) &&
                             CloudFiles.TryConvert(Path.Combine(dst, "stale.txt"), out why);
            var dirInfo = new DirectoryInfo(Path.Combine(src, "cloudDir"));
            var fileInfo = new FileInfo(Path.Combine(src, "cloud.txt"));
            if (!converted || (dirInfo.Attributes & FileAttributes.ReparsePoint) == 0 || (fileInfo.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                Console.WriteLine($"SKIP  クラウドのプレースホルダーにリパースポイント属性が付きません（{why}）");
                return;
            }
            Check(dirInfo.LinkTarget == null && fileInfo.LinkTarget == null, "前提：クラウドのプレースホルダーはリパースポイントだがリンクではない");
            Check(!BackupManager.IsLink(dirInfo) && !BackupManager.IsLink(fileInfo), "クラウドのフォルダ・ファイルをリンクと判定しない");
            uint? cloudTag = ReparseTags.Get(fileInfo.FullName);
            Check(cloudTag != null && ReparseTags.IsDataTag(cloudTag.Value), $"クラウドのタグ（0x{cloudTag:X8}）はデータとして扱う");

            // バックアップ：既定（リンクを辿らない）でも、クラウドのフォルダ・ファイルはコピーする
            var opt = new BackupOptions { UseShadowCopy = false, MirrorMode = true, KeepVersions = false };
            var r = M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
            Check(File.Exists(Path.Combine(dst, "cloudDir", "a.txt")) && File.Exists(Path.Combine(dst, "cloud.txt")) && File.Exists(Path.Combine(dst, "plain.txt")),
                $"クラウドのフォルダ・ファイルもバックアップする（コピー {r.FilesCopied} 件, {r.TaskResults[0].Message}）");

            // ミラー：コピー先のクラウドのファイルも、コピー元に無ければ削除する（リンクとして保護し続けない）
            Check(!File.Exists(Path.Combine(dst, "stale.txt")), "ミラー：コピー先のクラウドのファイルも、コピー元に無ければ削除する");

            // 暗号化アーカイブ：クラウドのサブフォルダも含める
            var outcome = ArchiveService.Create(src, arcOut, "pw-cloud", DateTime.Now, f => true, d => true, CancellationToken.None);
            using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(outcome.ZipPath!) { Password = "pw-cloud" })
                Check(zip.GetEntry("cloudDir/a.txt") != null && zip.GetEntry("cloud.txt") != null, "暗号化アーカイブにクラウドのフォルダ・ファイルを含める");
        }
        finally
        {
            CloudFiles.SetMode(previousMode);
            CloudFiles.UnregisterAll();
        }
    }

    /// <summary>テスト用に、クラウド フィルター API（cldapi.dll）で同期ルートとプレースホルダーを作る</summary>
    private static class CloudFiles
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SyncRegistration
        {
            public uint StructSize;
            public string ProviderName;
            public string ProviderVersion;
            public IntPtr SyncRootIdentity;
            public uint SyncRootIdentityLength;
            public IntPtr FileIdentity;
            public uint FileIdentityLength;
            public Guid ProviderId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SyncPolicies
        {
            public uint StructSize;
            public ushort HydrationPrimary, HydrationModifier;
            public ushort PopulationPrimary, PopulationModifier;
            public uint InSync, HardLink, PlaceholderManagement;
        }

        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
        private static extern int CfRegisterSyncRoot(string path, ref SyncRegistration registration, ref SyncPolicies policies, int flags);

        [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
        private static extern int CfUnregisterSyncRoot(string path);

        [DllImport("cldapi.dll")]
        private static extern int CfConvertToPlaceholder(SafeFileHandle handle, byte[] identity, uint identityLength, int flags, IntPtr usn, IntPtr overlapped);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("ntdll.dll")]
        private static extern sbyte RtlQueryProcessPlaceholderCompatibilityMode();

        [DllImport("ntdll.dll")]
        private static extern sbyte RtlSetProcessPlaceholderCompatibilityMode(sbyte mode);

        private static readonly List<string> Roots = new();

        public static bool TryRegister(string root, out string why)
        {
            try
            {
                var reg = new SyncRegistration
                {
                    StructSize = (uint)Marshal.SizeOf<SyncRegistration>(),
                    ProviderName = "FilesBackupTest",
                    ProviderVersion = "1.0",
                    ProviderId = Guid.NewGuid(),
                };
                // ハイドレーション：全体、取り込み：常に全体（同期ソフトが動いていなくても読める）
                var policies = new SyncPolicies { StructSize = (uint)Marshal.SizeOf<SyncPolicies>(), HydrationPrimary = 2, PopulationPrimary = 3 };
                int hr = CfRegisterSyncRoot(root, ref reg, ref policies, 0);
                why = $"CfRegisterSyncRoot 0x{hr:X8}";
                if (hr != 0) return false;
                Roots.Add(root);
                return true;
            }
            catch (Exception ex)
            {
                why = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        public static bool TryConvert(string path, out string why)
        {
            // GENERIC_READ | GENERIC_WRITE、共有はすべて、OPEN_EXISTING、FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT
            using var handle = CreateFileW(path, 0xC0000000, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                why = $"CreateFile {Marshal.GetLastWin32Error()}";
                return false;
            }
            int hr = CfConvertToPlaceholder(handle, new byte[] { 1 }, 1, 1 /* CF_CONVERT_FLAG_MARK_IN_SYNC */, IntPtr.Zero, IntPtr.Zero);
            why = $"CfConvertToPlaceholder 0x{hr:X8}";
            return hr == 0;
        }

        /// <summary>プレースホルダーをリパースポイントとして見せる（多くのアプリの既定と同じ）。元のモードを返す</summary>
        public static sbyte ExposePlaceholders()
        {
            try
            {
                sbyte previous = RtlQueryProcessPlaceholderCompatibilityMode();
                RtlSetProcessPlaceholderCompatibilityMode(2 /* PHCM_EXPOSE_PLACEHOLDERS */);
                return previous;
            }
            catch
            {
                return -1;
            }
        }

        public static void SetMode(sbyte mode)
        {
            if (mode < 0) return;
            try { RtlSetProcessPlaceholderCompatibilityMode(mode); } catch { }
        }

        public static void UnregisterAll()
        {
            foreach (var root in Roots)
                try { CfUnregisterSyncRoot(root); } catch { }
            Roots.Clear();
        }
    }

    // ================= #26 暗号化アーカイブ =================

    private static void ArchiveRobustness()
    {
        var now = new DateTime(2026, 12, 1, 9, 0, 0);

        // 1. 読んでいる間（一覧を取った後）に大きさが変わっても、アーカイブ全体を失敗にしない
        string s1 = D("arcR_src");
        F(Path.Combine(s1, "grow.txt"), "short");
        F(Path.Combine(s1, "other.txt"), "other");
        ArchiveService.ArchiveOutcome? o1 = null;
        Exception? e1 = null;
        try
        {
            o1 = ArchiveService.Create(s1, Path.Combine(_root, "arcR_out"), "pw", now,
                f =>
                {
                    if (f.Name == "grow.txt") File.AppendAllText(f.FullName, " and then it grew a lot while being archived");
                    return true;
                },
                d => true, CancellationToken.None);
        }
        catch (Exception ex) { e1 = ex; }
        Check(e1 == null && o1?.ZipPath != null && o1.Files == 2 && o1.Errors == 0,
            $"読み取り中に大きさが変わっても ZIP を作る（{e1?.GetType().Name} {e1?.Message}{o1?.Message}）");
        if (o1?.ZipPath != null)
        {
            using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(o1.ZipPath) { Password = "pw" })
            using (var reader = new StreamReader(zip.GetInputStream(zip.GetEntry("grow.txt"))))
                Check(reader.ReadToEnd() == "short and then it grew a lot while being archived", "大きさが変わったファイルは読んだ内容で保存する");

            // 大きさを前もって決めない書き方でも、7-Zip で開ける（あれば確かめる）
            string sevenZip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
            if (File.Exists(sevenZip))
            {
                string s1b = D("arcR_7z_src");
                var payload = new byte[3 << 20];
                new Random(7).NextBytes(payload);
                File.WriteAllBytes(Path.Combine(s1b, "big.bin"), payload);
                F(Path.Combine(s1b, "sub", "small.txt"), "small");
                var o1b = ArchiveService.Create(s1b, Path.Combine(_root, "arcR_7z_out"), "pw 7z", now, f => true, d => true, CancellationToken.None);
                var psi = new System.Diagnostics.ProcessStartInfo(sevenZip) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
                foreach (var a in new[] { "t", "-ppw 7z", o1b.ZipPath! }) psi.ArgumentList.Add(a);
                using var p = System.Diagnostics.Process.Start(psi)!;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                Check(p.ExitCode == 0 && output.Contains("Everything is Ok"), $"7-Zip で検査して問題が無い（終了コード {p.ExitCode}）");
            }
            else
            {
                Console.WriteLine("SKIP  7-Zip での検査（7-Zip がありません）");
            }
        }

        // 2. 名前（ラベル）が同じになる別々のコピー元
        string baseDir = D("arcR_label");
        string a1 = D(Path.Combine("arcR_label", "A_B")), a2 = D(Path.Combine("arcR_label", "A B")), a3 = D(Path.Combine("arcR_label", "A", "B"));
        string longA = D(Path.Combine("arcR_label", new string('x', 90) + "1")), longB = D(Path.Combine("arcR_label", new string('x', 90) + "2"));
        var labels = new[] { a1, a2, a3, longA, longB }.Select(ArchiveService.LabelFor).ToList();
        Check(labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 5, $"別々のコピー元は別の名前になる（{string.Join(" / ", labels)}）");
        // Windows のファイル名は大文字・小文字を区別しないので、ラベルも大文字・小文字を区別せずに同じならよい
        Check(string.Equals(ArchiveService.LabelFor(a1), ArchiveService.LabelFor(a1.ToUpperInvariant() + "\\"), StringComparison.OrdinalIgnoreCase),
            "同じコピー元は、大文字・小文字や末尾の区切りによらず同じ名前");
        Check(Regex.IsMatch(ArchiveService.LabelFor(@"D:\Work\資料"), @"^D_Work_資料~[0-9a-f]{8}$"), "ラベルは読める名前とコピー元の識別子（~xxxxxxxx）");

        F(Path.Combine(a1, "one.txt"), "one");
        F(Path.Combine(a2, "two.txt"), "two");
        string out2 = Path.Combine(_root, "arcR_out2");
        var m2 = M(new[] { (a1, D("arcR_dst1")), (a2, D("arcR_dst2")) });
        m2.Tasks.ForEach(t => t.Archive = true);
        var cfg2 = new ArchiveConfig { Enabled = true, Folder = out2, IntervalDays = 7, Keep = 1, PasswordProtected = Secrets.Protect("pw") };
        var made = m2.CreateArchivesNow(cfg2, CancellationToken.None);
        var zips = Directory.GetFiles(out2, "*.zip");
        Check(zips.Length == 2, $"名前が似たコピー元のアーカイブを上書きしない（{zips.Length} 個）");
        Check(ArchiveService.ListArchives(out2, a1).Count == 1 && ArchiveService.ListArchives(out2, a2).Count == 1,
            "世代の一覧・整理は、そのコピー元のアーカイブだけを対象にする");

        // 3. 「今すぐ作成」の結果に ZIP のパスを返す
        Check(made.Count == 2 && made.All(o => o.ZipPath != null && File.Exists(o.ZipPath)), "「今すぐ作成」の結果に作った ZIP のパスを返す");

        // 4. 保存先がコピー元の中：作らない（過去の ZIP を取り込み続けないように）
        string s4 = D("arcR_inside");
        F(Path.Combine(s4, "doc.txt"), "doc");
        string inner = Path.Combine(s4, "zips");
        var o4 = ArchiveService.Create(s4, inner, "pw", now, f => true, d => true, CancellationToken.None);
        Check(o4.ZipPath == null && o4.Errors == 1 && !(Directory.Exists(inner) && Directory.GetFiles(inner).Length > 0),
            $"保存先がコピー元の中なら作らない（{o4.Message}）");
        // 4a. 保存先のフォルダを除外していれば、コピー元の中でも作る（ZIP を取り込まないため）
        string inner4a = Path.Combine(D("arcR_inside_ex"), "zips");
        F(Path.Combine(Path.GetDirectoryName(inner4a)!, "doc.txt"), "doc");
        var o4a = ArchiveService.Create(Path.GetDirectoryName(inner4a)!, inner4a, "pw", now, f => true,
            d => !string.Equals(d.Name, "zips", StringComparison.OrdinalIgnoreCase), CancellationToken.None);
        Check(o4a.ZipPath != null && o4a.Errors == 0 && o4a.Files == 1,
            $"保存先のフォルダを除外していれば、コピー元の中でも作る（{o4a.Message}）");

        // 5. 読めないファイルがあった場合、バックアップ結果のエラー件数に入れる
        string s5 = D("arcR_locked");
        F(Path.Combine(s5, "ok.txt"), "ok");
        F(Path.Combine(s5, "locked.txt"), "locked");
        var m5 = M(new[] { (s5, D("arcR_dst5")) });
        m5.Tasks[0].Archive = true;
        m5.ExecuteAllWithResult();   // 先にコピーしておき、次の実行のエラーがアーカイブだけから出るようにする
        m5.Archive =new ArchiveConfig { Enabled = true, Folder = Path.Combine(_root, "arcR_out5"), PasswordProtected = Secrets.Protect("pw") };
        BackupResult r5;
        using (new FileStream(Path.Combine(s5, "locked.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            r5 = m5.ExecuteAllWithResult();
        var archiveTask = r5.TaskResults.Last();
        Check(archiveTask.Status == "完了（エラーあり）" && archiveTask.Errors == 1 && r5.TaskResults[0].Errors == 0 && r5.Errors == 1,
            $"アーカイブの読めないファイルを結果のエラー件数に入れる（{archiveTask.Status}, 結果のエラー {r5.Errors}）");

        // 6. コピー元自体が除外設定に含まれていれば作らない（通常のバックアップと同じ）
        string s6 = D("arcR_ignored");
        F(Path.Combine(s6, "x.txt"), "x");
        string out6 = Path.Combine(_root, "arcR_out6");
        var m6 = M(new[] { (s6, D("arcR_dst6")) }, new IgnoreConfig { Paths = { s6 } });
        m6.Tasks[0].Archive = true;
        var r6 = m6.CreateArchivesNow(new ArchiveConfig { Enabled = true, Folder = out6, PasswordProtected = Secrets.Protect("pw") }, CancellationToken.None);
        Check(!Directory.Exists(out6) || Directory.GetFiles(out6, "*.zip").Length == 0, "除外設定に含まれるコピー元はアーカイブしない");

        // 7. 一時停止中はアーカイブも進まない
        string s7 = D("arcR_pause");
        for (int i = 0; i < 5; i++) F(Path.Combine(s7, $"p{i}.txt"), "p");
        var m7 = M(new[] { (s7, D("arcR_dst7")) });
        m7.Tasks[0].Archive = true;
        var cfg7 = new ArchiveConfig { Enabled = true, Folder = Path.Combine(_root, "arcR_out7"), PasswordProtected = Secrets.Protect("pw") };
        m7.Pause();
        var t7 = Task.Run(() => m7.CreateArchivesNow(cfg7, CancellationToken.None));
        Thread.Sleep(600);
        bool stillWaiting = !t7.IsCompleted;
        m7.Resume();
        var r7 = t7.Result;
        Check(stillWaiting && r7.Count == 1 && r7[0].Errors == 0, "一時停止中は暗号化アーカイブも進まず、再開すると完了する");
    }

    // ================= #33 エンジンのエッジケース =================

    private static void EngineEdgeCases()
    {
        // 1. 同じ大きさで古い版に戻したファイル（git checkout・復元など）もコピーする
        string s1 = D("edge_rollback_src"), d1 = D("edge_rollback_dst");
        var old = DateTime.UtcNow.AddDays(-3);
        F(Path.Combine(s1, "a.txt"), "OLD", old);
        F(Path.Combine(d1, "a.txt"), "NEW", DateTime.UtcNow.AddHours(-1));
        M(new[] { (s1, d1) }).ExecuteAllWithResult();
        Check(File.ReadAllText(Path.Combine(d1, "a.txt")) == "OLD", "同じ大きさで古い日時に戻ったファイルもコピーする");

        // 2. ハッシュ比較で、コピー元が使用中：ハッシュの読み取りエラーにせず、コピーの処理（使用中の集計）に回す
        string s2 = D("edge_hashlock_src"), d2 = D("edge_hashlock_dst");
        F(Path.Combine(s2, "db.dat"), "same", DateTime.UtcNow.AddHours(-1));
        F(Path.Combine(d2, "db.dat"), "same", DateTime.UtcNow.AddHours(-5));
        BackupResult r2;
        using (new FileStream(Path.Combine(s2, "db.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            r2 = M(new[] { (s2, d2) }, options: new BackupOptions { CompareByHash = true, UseShadowCopy = false }).ExecuteAllWithResult();
        Check(r2.TaskResults[0].Message.Contains("使用中でコピーできなかったファイル 1 件"),
            $"ハッシュ比較でも使用中のファイルは使用中として扱う（{r2.TaskResults[0].Message}）");

        // 3. 他のプロセスが書き込み中（共有を許可）のファイル：速さの上限つきのコピーと File.Copy は同じ動き
        //    （どちらも共有違反にならずに読む。上限の有無で、スナップショットを使うかどうかが変わらない）
        string s3 = D("edge_rl_src");
        F(Path.Combine(s3, "writing.db"), "being written");
        bool CopiesWhileWritten(Action<string, string> copy, string name)
        {
            using var writer = new FileStream(Path.Combine(s3, "writing.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            try { copy(Path.Combine(s3, "writing.db"), Path.Combine(_root, name)); return true; }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32) { return false; }
        }
        bool viaLimiter = CopiesWhileWritten((a, b) => new RateLimiter(1 << 20).Copy(a, b, CancellationToken.None), "edge_rl_dst.db");
        bool viaFileCopy = CopiesWhileWritten((a, b) => File.Copy(a, b, true), "edge_fc_dst.db");
        Check(viaLimiter == viaFileCopy, $"書き込み中のファイルの扱いは、速さの上限の有無で変わらない（上限あり {viaLimiter} / File.Copy {viaFileCopy}）");

        // 4. ファイル ↔ フォルダの入れ替わり（前の版を残す設定：既定）
        string s4 = D("edge_type_src"), d4 = D("edge_type_dst");
        F(Path.Combine(s4, "X"), "now a file");
        F(Path.Combine(s4, "Y", "inner.txt"), "now a folder");
        F(Path.Combine(d4, "X", "old.txt"), "was a folder");
        F(Path.Combine(d4, "Y"), "was a file");
        var r4 = M(new[] { (s4, d4) }).ExecuteAllWithResult();
        string vroot = Path.Combine(d4, BackupManager.VersionsFolderName);
        Check(File.Exists(Path.Combine(d4, "Y", "inner.txt")) && Directory.Exists(vroot) &&
              Directory.GetFiles(vroot, "Y", SearchOption.AllDirectories).Length == 1,
            "ファイルがフォルダに変わったら、コピー先の古いファイルを前の版に移してコピーする");
        // ミラーでない設定では、コピー先のフォルダ（コピー元で消したファイルも残している）は前の版に移さない（保持期間後に消えるため）
        Check(File.Exists(Path.Combine(d4, "X", "old.txt")) && r4.Errors == 1 &&
              r4.ErrorMessages.Any(e => e.Contains("ミラーモードではない")),
            $"ミラーでない設定では、フォルダがファイルに変わってもコピー先のフォルダは動かさずエラーにする（{string.Join(" / ", r4.ErrorMessages)}）");

        // 4b. ミラーでは、フォルダ・ファイルとも前の版に移してから入れ替える
        string s4b = D("edge_type_m_src"), d4b = D("edge_type_m_dst");
        F(Path.Combine(s4b, "X"), "file");
        F(Path.Combine(s4b, "Y", "inner.txt"), "folder");
        F(Path.Combine(d4b, "X", "old.txt"), "old");
        F(Path.Combine(d4b, "Y"), "old");
        var r4b = M(new[] { (s4b, d4b) }, options: new BackupOptions { MirrorMode = true, UseShadowCopy = false }).ExecuteAllWithResult();
        string vroot4b = Path.Combine(d4b, BackupManager.VersionsFolderName);
        Check(File.Exists(Path.Combine(d4b, "X")) && File.ReadAllText(Path.Combine(d4b, "X")) == "file" &&
              File.Exists(Path.Combine(d4b, "Y", "inner.txt")) && r4b.Errors == 0,
            $"ミラーではファイルとフォルダの入れ替わりをバックアップする（エラー {r4b.Errors}）");
        Check(Directory.Exists(vroot4b) && Directory.GetFiles(vroot4b, "old.txt", SearchOption.AllDirectories).Length == 1 &&
              Directory.GetFiles(vroot4b, "Y", SearchOption.AllDirectories).Length == 1,
            "入れ替わる前のフォルダ・ファイルは前の版として残す");

        // 4c. ミラーでも、コピー先のフォルダの中にミラーで消さないもの（除外の対象）があれば動かさない
        string s4c = D("edge_type_m2_src"), d4c = D("edge_type_m2_dst");
        F(Path.Combine(s4c, "X"), "file");
        F(Path.Combine(d4c, "X", "keep.tmp"), "excluded, kept by mirror");
        var r4c = M(new[] { (s4c, d4c) }, new IgnoreConfig { Extensions = { ".tmp" } },
                    new BackupOptions { MirrorMode = true, UseShadowCopy = false }).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(d4c, "X", "keep.tmp")) && r4c.Errors == 1,
            "コピー先のフォルダの中に除外の対象があれば、入れ替わりでも動かさない");

        // 5. "/" を含む相対のワイルドカード（Cache/**・build/*.o）
        string s5 = D("edge_glob_src"), d5 = Path.Combine(_root, "edge_glob_dst");
        F(Path.Combine(s5, "keep.txt"));
        F(Path.Combine(s5, "Cache", "c.txt"));
        F(Path.Combine(s5, "proj", "build", "x.o"));
        F(Path.Combine(s5, "proj", "build", "x.c"));
        F(Path.Combine(s5, "proj", "build2", "y.o"));
        M(new[] { (s5, d5) }, new IgnoreConfig { Patterns = { "Cache/**", "build/*.o" } }).ExecuteAllWithResult();
        var copied5 = Directory.GetFiles(d5, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d5, f)).OrderBy(x => x).ToList();
        Check(copied5.SequenceEqual(new[] { "keep.txt", @"proj\build\x.c", @"proj\build2\y.o" }),
            $"\"/\" を含む相対のワイルドカードも一致させる（{string.Join(", ", copied5)}）");

        // 6. ワイルドカードの欄に書いたドットファイル名・相対パスは、拡張子や（カレントフォルダ基準の）パスに変えない
        var n6 = new IgnoreConfig { Patterns = { ".env", "Cache/Temp" }, Paths = { ".tmp", "relative\\dir" } }.Normalize();
        Check(n6.Patterns.Contains(".env") && n6.Patterns.Contains("Cache/Temp") && !n6.Extensions.Contains(".env") && n6.Paths.Count == 0,
            $"ワイルドカード欄のドットファイル名・相対パスはそのまま（拡張子 {string.Join(",", n6.Extensions)} / パス {string.Join(",", n6.Paths)} / パターン {string.Join(",", n6.Patterns)}）");
        Check(n6.Extensions.SequenceEqual(new[] { ".tmp" }) && n6.Patterns.Contains("relative\\dir"),
            "旧形式のパス欄の拡張子は拡張子、相対パスはワイルドカードとして扱う");
        string s6 = D("edge_dot_src"), d6 = Path.Combine(_root, "edge_dot_dst");
        F(Path.Combine(s6, ".env"), "secret");
        F(Path.Combine(s6, "prod.env"), "keep");
        F(Path.Combine(s6, "sub", "Cache", "Temp", "t.txt"));
        M(new[] { (s6, d6) }, new IgnoreConfig { Patterns = { ".env", "Cache/Temp" } }).ExecuteAllWithResult();
        var copied6 = Directory.GetFiles(d6, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d6, f)).ToList();
        Check(copied6.SequenceEqual(new[] { "prod.env" }), $"ドットファイル名だけを除外し、同じ拡張子の別ファイルは残す（{string.Join(", ", copied6)}）");

        // 7. 極端に遅くなるワイルドカードでも、走査が止まらない
        var glob = typeof(BackupManager).GetMethod("GlobToRegex", BindingFlags.NonPublic | BindingFlags.Static)!;
        var rx = (Regex)glob.Invoke(null, new object[] { "**a**a**a**a**a**a**a**a**a**a**b" })!;
        string longPath = "C:/" + string.Join("/", Enumerable.Repeat(new string('a', 30), 8));
        var match = Task.Run(() => rx.IsMatch(longPath));
        Check(match.Wait(TimeSpan.FromSeconds(5)) && !match.Result, "ワイルドカードの照合が極端に遅くならない");

        // 8. 設定のインポート：スケジュールの不正な曜日・時刻は読み込まない
        foreach (var (json, what) in new[]
                 {
                     ("{\"SchemaVersion\":1,\"Schedule\":{\"Frequency\":\"毎週\",\"Time\":\"09:00:00\",\"DaysOfWeek\":[7]}}", "曜日 7"),
                     ("{\"SchemaVersion\":1,\"Schedule\":{\"Frequency\":\"毎週\",\"Time\":\"09:00:00\",\"DaysOfWeek\":[-1]}}", "曜日 -1"),
                     ("{\"SchemaVersion\":1,\"Schedule\":{\"Frequency\":\"毎日\",\"Time\":\"1.02:00:00\"}}", "時刻 26:00"),
                     ("{\"SchemaVersion\":1,\"Schedule\":{\"Frequency\":\"毎時\",\"Time\":\"09:00:00\"}}", "頻度 毎時"),
                 })
        {
            string path = Path.Combine(_root, "bad_schedule.json");
            File.WriteAllText(path, json);
            bool rejected = false;
            try { ConfigStore.ReadBundle(path); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, $"スケジュールの不正な値（{what}）を含む設定は読み込まない");
        }
        string okPath = Path.Combine(_root, "ok_schedule.json");
        File.WriteAllText(okPath, "{\"SchemaVersion\":1,\"Schedule\":{\"Frequency\":\"毎週\",\"Time\":\"21:30:00\",\"DaysOfWeek\":[0,6]}}");
        Check(ConfigStore.ReadBundle(okPath).Schedule?.DaysOfWeek?.Count == 2, "正しいスケジュールは読み込める");

        // 9. NTFS の拡張長のローカルパス（\\?\C:\...）はネットワークとみなさない
        string sys = Path.GetPathRoot(Environment.SystemDirectory)!;
        Check(!NetworkPaths.IsUnc(@"\\?\" + sys + "Windows") && !NetworkPaths.IsUnc(@"\\.\" + sys + "Windows") &&
              NetworkPaths.IsUnc(@"\\?\UNC\server\share\x") && NetworkPaths.IsUnc(@"\\server\share"),
            "拡張長のローカルパスはネットワークとみなさない（\\\\?\\UNC\\ と \\\\server はネットワーク）");

        // 10. スナップショット：拡張長のローカルパスはローカルとして扱い、ボリュームの種類は Win32 で調べる
        Check(ShadowCopySet.LocalPath(@"\\?\" + sys + @"Users\a.txt") == sys + @"Users\a.txt" &&
              ShadowCopySet.LocalPath(@"\\?\UNC\server\share\a.txt") == null && ShadowCopySet.LocalPath(@"\\server\share\a.txt") == null,
            "スナップショットの対象：拡張長のローカルパスはローカル、ネットワークは対象外");
        Check(ShadowCopySet.IsFixedVolume(sys) && ShadowCopySet.IsFixedVolume(sys.TrimEnd('\\')),
            "システムドライブは固定ディスク（ドライブ直下以外のマウント先も同じ方法で判定する）");

        // 12.速さの上限つきのコピーは、一時停止するとファイルの途中でも待つ
        var big = new byte[2 << 20];
        File.WriteAllBytes(Path.Combine(s3, "big.bin"), big);
        using (var running = new ManualResetEventSlim(false))
        {
            var copy = Task.Run(() => new RateLimiter(64L << 20).Copy(Path.Combine(s3, "big.bin"), Path.Combine(_root, "edge_rl_pause.bin"), CancellationToken.None, running));
            Thread.Sleep(500);
            bool waiting = !copy.IsCompleted;
            running.Set();
            copy.Wait(TimeSpan.FromSeconds(30));
            Check(waiting && copy.IsCompletedSuccessfully && new FileInfo(Path.Combine(_root, "edge_rl_pause.bin")).Length == big.Length,
                "速さの上限つきのコピーは一時停止中は進まず、再開すると最後までコピーする");
        }

        // 13. ファイル ↔ フォルダの入れ替わり：前の版を残す設定がオフなら、自動では動かさずエラーにする（コピー先はそのまま）
        string s13 = D("edge_type_nov_src"), d13 = D("edge_type_nov_dst");
        F(Path.Combine(s13, "X"), "file");
        F(Path.Combine(d13, "X", "keep.txt"), "do not touch");
        var r13 = M(new[] { (s13, d13) }, options: new BackupOptions { KeepVersions = false, UseShadowCopy = false }).ExecuteAllWithResult();
        Check(r13.Errors == 1 && File.Exists(Path.Combine(d13, "X", "keep.txt")) && r13.ErrorMessages.Any(e => e.Contains("同じ名前のフォルダ")),
            $"前の版を残さない設定では、入れ替わりを自動で動かさずエラーにする（{string.Join(" / ", r13.ErrorMessages)}）");

        // 13a. コピー先の古い方が除外の対象（ミラーでも消さないもの）なら、前の版を残す設定でも動かさない
        string s13a = D("edge_type_prot_src"), d13a = D("edge_type_prot_dst");
        F(Path.Combine(s13a, ".git"), "gitdir: ../.git/worktrees/x");   // 作業ツリーでは .git がファイルになる
        F(Path.Combine(d13a, ".git", "config"), "excluded but kept");
        var r13a = M(new[] { (s13a, d13a) }, new IgnoreConfig { FolderNames = { ".git" } }).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(d13a, ".git", "config")) && r13a.Errors == 1 &&
              !Directory.Exists(Path.Combine(d13a, BackupManager.VersionsFolderName)),
            $"除外の対象になっているコピー先のフォルダは、入れ替わりでも動かさない（{string.Join(" / ", r13a.ErrorMessages)}）");

        // 13b. プレビューでは、入れ替わりの退避も行わない
        string s13b = D("edge_type_dry_src"), d13b = D("edge_type_dry_dst");
        F(Path.Combine(s13b, "X"), "file");
        F(Path.Combine(d13b, "X", "keep.txt"), "old");
        var r13b = M(new[] { (s13b, d13b) }, options: new BackupOptions { MirrorMode = true, UseShadowCopy = false }).ExecuteAllWithResult(dryRun: true);
        Check(r13b.FilesCopied == 1 && r13b.FilesDeleted == 0 && File.Exists(Path.Combine(d13b, "X", "keep.txt")), "プレビューでは入れ替わりの退避もしない");
        var r13c = M(new[] { (s13b, d13b) }, options: new BackupOptions { MirrorMode = true, KeepVersions = false, UseShadowCopy = false }).ExecuteAllWithResult(dryRun: true);
        Check(r13c.Errors == 1 && r13c.FilesCopied == 0, "前の版を残さない設定では、プレビューでも入れ替わりをエラーとして示す（実行と同じ）");

        // 13d. 更新日時を保てないコピー先（コピー先の方が新しく、内容は同じ）では、毎回コピーし直さない
        string s13d = D("edge_newer_src"), d13d = D("edge_newer_dst");
        F(Path.Combine(s13d, "same.txt"), "same content", DateTime.UtcNow.AddDays(-2));
        F(Path.Combine(d13d, "same.txt"), "same content", DateTime.UtcNow);
        var r13d = M(new[] { (s13d, d13d) }).ExecuteAllWithResult();
        Check(r13d.FilesCopied == 0, "コピー先の方が新しくても内容が同じならコピーしない（日時を保てないコピー先で毎回コピーし直さない）");

        // 13e. "/" を含む相対のワイルドカードは、コピー元より上のフォルダの名前には一致しない
        string s13e = D(Path.Combine("edge_glob_root", "Docs")), d13e = Path.Combine(_root, "edge_glob_root_dst");
        F(Path.Combine(s13e, "top.txt"));
        F(Path.Combine(s13e, "inner", "Docs", "skip.txt"));
        M(new[] { (s13e, d13e) }, new IgnoreConfig { Patterns = { "Docs/**" } }).ExecuteAllWithResult();
        var copied13e = Directory.Exists(d13e) ? Directory.GetFiles(d13e, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d13e, f)).ToList() : new List<string>();
        Check(copied13e.SequenceEqual(new[] { "top.txt" }), $"相対のワイルドカードはコピー元からの相対パスで比べる（{string.Join(", ", copied13e)}）");

        // 13f. ワイルドカード欄のワイルドカードの無い絶対パスは、これまでどおりパスとして扱う
        var n13f = new IgnoreConfig { Patterns = { @"Z:\data\tmp" } }.Normalize();
        Check(n13f.Paths.SequenceEqual(new[] { @"Z:\data\tmp" }) && n13f.Patterns.Count == 0, "ワイルドカードの無い絶対パスはパスとして扱う");

        // 14. リンクの判定：ジャンクションはリンク、普通のフォルダ・ファイルはリンクではない
        string s14 = D("edge_link_src"), outside = D("edge_link_outside");
        F(Path.Combine(s14, "f.txt"));
        Junction(Path.Combine(s14, "j"), outside);
        Check(BackupManager.IsLink(new DirectoryInfo(Path.Combine(s14, "j"))) && !BackupManager.IsLink(new DirectoryInfo(s14)) &&
              !BackupManager.IsLink(new FileInfo(Path.Combine(s14, "f.txt"))),
            "ジャンクションはリンク、普通のフォルダ・ファイルはリンクではない");
        Check(ReparseTags.Get(Path.Combine(s14, "j")) == 0xA0000003 && ReparseTags.Get(s14) == null, "ジャンクションのタグを読める（IO_REPARSE_TAG_MOUNT_POINT）");
        Check(ReparseTags.IsDataTag(0x9000001A) && ReparseTags.IsDataTag(0x9000601A) && ReparseTags.IsDataTag(0x80000013) && ReparseTags.IsDataTag(0x80000017) &&
              !ReparseTags.IsDataTag(0xA000000C) && !ReparseTags.IsDataTag(0xA0000003) && !ReparseTags.IsDataTag(0x8000001B) && !ReparseTags.IsDataTag(0x12345678),
            "クラウド・重複除去・WOF はデータ、シンボリックリンク・ジャンクション・アプリの実行エイリアス・知らない種類はリンク扱い");

        // 14b. アプリの実行エイリアス（WindowsApps の .exe。読めない）は、これまでどおりリンクとして飛ばす
        string aliasDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
        var alias = Directory.Exists(aliasDir)
            ? new DirectoryInfo(aliasDir).EnumerateFiles("*.exe").FirstOrDefault(f => (f.Attributes & FileAttributes.ReparsePoint) != 0)
            : null;
        if (alias != null)
            Check(BackupManager.IsLink(alias) && ReparseTags.Get(alias.FullName) == 0x8000001B, $"アプリの実行エイリアスはリンクとして扱う（{alias.Name}）");
        else
            Console.WriteLine("SKIP  アプリの実行エイリアスが見つかりません");

        // 15. リンクを辿る設定：ファイルのシンボリックリンクは、リンク先の大きさ・日時で比べる（毎回コピーし直さない）
        string s15 = D("edge_symlink_src"), d15 = D("edge_symlink_dst"), target15 = Path.Combine(D("edge_symlink_target"), "t.txt");
        F(target15, "target content", DateTime.UtcNow.AddHours(-1));
        bool linked;
        try { File.CreateSymbolicLink(Path.Combine(s15, "link.txt"), target15); linked = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { linked = false; }
        if (linked)
        {
            var opt15 = new BackupOptions { FollowReparsePoints = true, UseShadowCopy = false };
            var first = M(new[] { (s15, d15) }, options: opt15).ExecuteAllWithResult();
            var second = M(new[] { (s15, d15) }, options: opt15).ExecuteAllWithResult();
            Check(first.FilesCopied == 1 && File.ReadAllText(Path.Combine(d15, "link.txt")) == "target content" && second.FilesCopied == 0,
                $"ファイルのシンボリックリンクを毎回コピーし直さない（1 回目 {first.FilesCopied} 件, 2 回目 {second.FilesCopied} 件）");
            string d15r = D("edge_symlink_rl_dst");
            var opt15r = new BackupOptions { FollowReparsePoints = true, UseShadowCopy = false, MaxBytesPerSecond = 1 << 20 };
            var firstR = M(new[] { (s15, d15r) }, options: opt15r).ExecuteAllWithResult();
            var secondR = M(new[] { (s15, d15r) }, options: opt15r).ExecuteAllWithResult();
            Check(firstR.FilesCopied == 1 && secondR.FilesCopied == 0,
                $"速さの上限があっても、ファイルのシンボリックリンクを毎回コピーし直さない（1 回目 {firstR.FilesCopied} 件, 2 回目 {secondR.FilesCopied} 件）");

            var o15 = ArchiveService.Create(s15, Path.Combine(_root, "edge_symlink_arc"), "pw", DateTime.Now, f => true, d => true, CancellationToken.None);
            Check(o15.ZipPath != null && o15.Errors == 0 && o15.Bytes == "target content".Length,
                $"暗号化アーカイブも、ファイルのシンボリックリンクをリンク先の内容で保存する（{o15.Message}）");
        }
        else
        {
            Console.WriteLine("SKIP  ファイルのシンボリックリンク（作成には開発者モードか管理者権限が必要）");
        }

        // 16. 保存する前に読み直す設定（通知・暗号化アーカイブ）：読めないファイルを空の設定で上書きしない
        Directory.CreateDirectory(AppPaths.ConfigDir);
        ConfigStore.SaveArchive(new ArchiveConfig { Folder = @"D:\zips", PasswordProtected = "protected-secret" });
        string archivePath = AppPaths.ArchiveConfigPath;
        string saved = File.ReadAllText(archivePath);
        bool strictThrows = false;
        string lenientPassword;
        using (new FileStream(archivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { ConfigStore.LoadArchiveForUpdate(); } catch (IOException) { strictThrows = true; }
            lenientPassword = ConfigStore.LoadArchive().PasswordProtected;
        }
        Check(strictThrows && lenientPassword == "", "読めない設定は、保存用の読み込みでは例外にする（表示用は既定の設定）");

        File.WriteAllText(archivePath, "{ broken json");
        Check(ConfigStore.LoadArchiveForUpdate().PasswordProtected == "", "JSON が壊れた設定は既定の設定にする（画面から保存し直せるように）");

        File.WriteAllText(archivePath, saved);
        ArchiveConfig? loaded = null;
        using (var hold = new FileStream(archivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var reader = Task.Run(() => loaded = ConfigStore.LoadArchiveForUpdate());
            Thread.Sleep(150);
            hold.Dispose();   // 保存中のような一時的なロックが解ける
            reader.Wait(TimeSpan.FromSeconds(10));
        }
        Check(loaded?.PasswordProtected == "protected-secret", "一時的に読めない設定は、少し待って読み直す");
        ConfigStore.SaveArchive(new ArchiveConfig());
    }
}
