using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

// 記憶されたネットワークドライブの古い割り当てへの誤解決（#49）。
// 「覚えている共有」は一時フォルダで代用し、実際のネットワークドライブには触れない
internal static partial class Program
{
    /// <summary>ドライブ文字の今の状態を差し替える（指定しない文字は、割り当てもドライブも無い）</summary>
    private sealed class FakeMappings : IDriveMappingSource
    {
        private readonly Dictionary<char, DriveMappingEvidence> _map = new();
        public FakeMappings Set(char letter, DriveMappingEvidence evidence) { _map[letter] = evidence; return this; }
        public DriveMappingEvidence Query(char letter) =>
            _map.TryGetValue(letter, out var e) ? e : new DriveMappingEvidence(InUse: Directory.Exists($"{letter}:\\"));
    }

    /// <summary>覚えている割り当てと今の状態を差し替えて body を実行し、必ず元に戻す</summary>
    private static void WithMapping(char letter, string? remembered, DriveMappingEvidence now, Action body)
    {
        var savedMap = NetworkPaths.Remembered.ToDictionary(kv => kv.Key, kv => kv.Value);
        var savedSource = NetworkPaths.Source;
        try
        {
            var map = new Dictionary<string, string>();
            if (remembered != null) map[letter.ToString()] = remembered;
            NetworkPaths.SetRemembered(map);
            NetworkPaths.Source = new FakeMappings().Set(letter, now);
            body();
        }
        finally
        {
            NetworkPaths.Source = savedSource;
            NetworkPaths.SetRemembered(savedMap);
        }
    }

    private static void StaleMappingDecision()
    {
        const string A = @"\\nas-a\share", B = @"\\nas-b\share";
        void Expect(string name, DriveMappingEvidence now, string? remembered, DriveMappingState state,
                    string? unc = null, DriveMappingConflict conflict = DriveMappingConflict.None)
        {
            var d = DriveMappingDecision.Decide(now, remembered);
            Check(d.State == state && d.Unc == unc && d.Conflict == conflict, $"{name}（{d.State}, {d.Unc}, {d.Conflict}）");
        }
        const DriveMappingState mapped = DriveMappingState.Mapped, literal = DriveMappingState.Literal, blocked = DriveMappingState.Blocked;

        // 今つながっている
        Expect("一致：つながっていて記憶とも同じ", new(Connected: A), A, mapped, A);
        Expect("不一致：つながっている割り当てを、古い記憶より優先する", new(Connected: B), A, mapped, B);
        Expect("つながっていれば記憶が無くても使う", new(Connected: A), null, mapped, A);

        // つながっていない：Windows の登録（サインイン時に再接続）で確かめる
        Expect("一致：Windows の登録が記憶と同じ（大文字・小文字は区別しない）", new(Persistent: A.ToUpperInvariant()), A, mapped, A.ToUpperInvariant());
        Expect("登録だけがあれば使う", new(Persistent: A), null, mapped, A);
        Expect("不一致：登録と記憶が違えばどちらも使わない", new(Persistent: B), A, blocked, null, DriveMappingConflict.Mismatch);

        // 割り当てが無い
        Expect("未割り当て：記憶だけでは使わない", new(), A, blocked, null, DriveMappingConflict.Unconfirmed);
        Expect("未割り当て：記憶も無ければそのまま", new(), null, literal);

        // ローカル/外付けドライブに転用した文字（#33-5）
        Expect("外付けに転用した文字（未接続）は、古い記憶を使わない", new(LocalVolumeRegistered: true), A, blocked, null, DriveMappingConflict.LocalDrive);
        Expect("外付けの文字に登録も残っていれば、どちらとも決めない", new(Persistent: A, LocalVolumeRegistered: true), A, blocked, null, DriveMappingConflict.LocalDrive);
        Expect("ドライブがあれば、記憶や登録より優先する", new(Persistent: A, InUse: true, LocalVolumeRegistered: true), A, literal);
        Expect("外付けの登録だけで記憶が無ければそのまま", new(LocalVolumeRegistered: true), null, literal);

        // 管理者権限のプロセスから見た、標準権限側の割り当て
        Expect("昇格時：標準権限側の割り当てと記憶が同じなら使う（再接続しない割り当て）", new(UserSession: A), A, mapped, A);
        Expect("昇格時：標準権限側でつながっていれば、残っている古い登録より優先する", new(UserSession: A, Persistent: B), A, mapped, A);
        Expect("昇格時：標準権限側の割り当てが記憶と違えば使わない", new(UserSession: B), A, blocked, null, DriveMappingConflict.Mismatch);
        Expect("昇格時：標準権限側の割り当てだけでは行き先にしない", new(UserSession: B), null, blocked, null, DriveMappingConflict.Unconfirmed);
        Expect("昇格時：同じ文字がローカルにもあれば、どちらとも決めない", new(UserSession: A, InUse: true), A, blocked, null, DriveMappingConflict.LocalDrive);
    }

    private static void StaleMappingResolve()
    {
        const string A = @"\\nas-a\share", B = @"\\nas-b\share";
        const char Z = 'Z';
        WithMapping(Z, A, new(Connected: B), () =>
            Check(NetworkPaths.Resolve(@"z:\x\y") == B + @"\x\y", "つながっている割り当てで読み替える（小文字の文字でも）"));

        WithMapping(Z, A, new(), () =>
        {
            Check(!NetworkPaths.TryResolve(@"Z:\x", out string p, out string why) && p == @"Z:\x" && why.Contains("Z:") && why.Contains(A),
                $"確かめられない記憶には読み替えず、理由を返す（{why}）");
            Check(NetworkPaths.Resolve(@"Z:\x") == @"Z:\x", "Resolve も古い共有を返さない");
            bool threw = false;
            try { NetworkPaths.ResolveOrThrow(@"Z:\x"); } catch (IOException) { threw = true; }
            Check(threw, "ResolveOrThrow は例外にする");
            Check(NetworkPaths.PossiblePaths(@"Z:\x").SequenceEqual(new[] { @"Z:\x", A + @"\x" }), "重なりの確認用には、ありうる場所をすべて返す");

            // UNC・ローカル・拡張パスは、記憶の影響を受けない
            foreach (string path in new[] { @"\\nas-a\share\x", @"\\?\UNC\nas-a\share\x", @"\\?\C:\x", Path.Combine(_root, "x"), "", "x" })
                Check(NetworkPaths.TryResolve(path, out string same, out string none) && same == path && none == "", $"そのまま使う: \"{path}\"");
        });

        // 昇格したプロセスから標準権限側の割り当てを読む処理の、変換と実際の読み取り
        Check(WindowsDriveMappingSource.ParseDeviceTarget(@"\Device\LanmanRedirector\;Z:000000000027ae58\nas-a\share\sub") == @"\\nas-a\share\sub" &&
              WindowsDriveMappingSource.ParseDeviceTarget(@"\Device\Mup\;WebDavRedirector\;Z:1f\server@SSL\DavWWWRoot") == @"\\server@SSL\DavWWWRoot",
            "ネットワークドライブのデバイス名を UNC にする");
        Check(WindowsDriveMappingSource.ParseDeviceTarget(@"\Device\HarddiskVolume3") == null &&
              WindowsDriveMappingSource.ParseDeviceTarget(@"\??\C:\Temp") == null, "ローカルドライブ・subst はネットワークとみなさない");

        var real = new WindowsDriveMappingSource();
        char sys = char.ToUpperInvariant(Path.GetPathRoot(Environment.SystemDirectory)![0]);
        var system = real.Query(sys);
        Check(system.Connected == null && system.InUse, "実際のシステムドライブはローカルと判定する");
        var unused = real.Query(UnusedDriveLetter());
        Check(unused.Connected == null && !unused.InUse, "実際に使っていない文字は、割り当てもドライブも無い");

        long logon = WindowsDriveMappingSource.CurrentLogonId();
        var live = "ABDEFGHIJKLMNOPQRSTUVWXYZ".Select(c => (Letter: c, Unc: real.Query(c).Connected)).Where(x => x.Unc != null).ToList();
        if (live.Count == 0)
            Console.WriteLine("SKIP  サインインの割り当ての読み取り（ネットワークドライブが無い）");
        else
            Check(live.All(x => string.Equals(WindowsDriveMappingSource.MappingOfLogon(logon, x.Letter), x.Unc, StringComparison.OrdinalIgnoreCase)),
                $"サインインの ID から読んだ割り当てが、Windows の答えと同じ（{live.Count} 台）");
    }

    private static void StaleMappingBackup()
    {
        char z = UnusedDriveLetter();
        string src = D("sm_src"), oldNas = D("sm_old_nas");
        F(Path.Combine(src, "new.txt"), "new");
        string precious = F(Path.Combine(oldNas, "backup", "precious.txt"), "precious");
        string dst = $@"{z}:\backup";
        var mirror = new BackupOptions { MirrorMode = true, KeepVersions = false, UseShadowCopy = false };

        bool Untouched() => File.Exists(precious) && File.ReadAllText(precious) == "precious" &&
                            Directory.GetFileSystemEntries(oldNas, "*", SearchOption.AllDirectories).Length == 2;

        // コピー先：確かめられない・違う・外付けに転用した文字なら、古い共有に書かない・消さない
        foreach (var (name, now) in new (string, DriveMappingEvidence)[]
                 {
                     ("未割り当て", new()),
                     ("不一致", new(Persistent: @"\\nas-b\share")),
                     ("外付けに転用して未接続", new(LocalVolumeRegistered: true)),
                 })
        {
            WithMapping(z, oldNas, now, () =>
            {
                var m = M(new[] { (src, dst) }, options: mirror);
                var r = m.ExecuteAllWithResult();
                Check(r.TaskResults[0].Status == "延期" && r.Errors == 1 && r.FilesCopied == 0 && r.FilesDeleted == 0 && Untouched(),
                    $"コピー先が{name}：古い共有に書かず、ミラーでも消さずに延期する（{r.TaskResults[0].Message}）");
                Check(AlertService.IsFailedStatus(r.TaskResults[0].Status) && AutoRunPolicy.ExitCodeFor(r) == 1, $"コピー先が{name}：自動実行は失敗として知らせる");
                var v = m.Validate();
                Check(v.Errors.Any(e => e.Contains($"{z}:")) && Untouched(), $"コピー先が{name}：事前チェックでエラーにし、書き込みも試さない");
            });
        }

        // コピー元：古い共有から読んだり、ミラーで今のバックアップを消したりしない。黙ってスキップもしない
        string keepDst = D("sm_keep_dst");
        string kept = F(Path.Combine(keepDst, "kept.txt"), "kept");
        WithMapping(z, oldNas, new(), () =>
        {
            var r = M(new[] { (dst, keepDst) }, options: mirror).ExecuteAllWithResult();
            Check(r.TaskResults[0].Status == "延期" && r.Errors == 1 && File.Exists(kept) && !File.Exists(Path.Combine(keepDst, "precious.txt")),
                "コピー元が未割り当て：古い共有から読まずに延期する");
        });

        // 決められないコピー先があっても、ほかの設定は続ける
        string okDst = Path.Combine(_root, "sm_ok_dst");
        WithMapping(z, oldNas, new(), () =>
        {
            var r = M(new[] { (src, dst), (src, okDst) }).ExecuteAllWithResult();
            Check(r.TaskResults[0].Status == "延期" && File.Exists(Path.Combine(okDst, "new.txt")), "延期しても、ほかの設定は実行する");
        });

        // ほかの設定のミラーが、決められない文字の指す場所と重なるかもしれないときは、ミラーを適用しない
        WithMapping(z, oldNas, new(), () =>
        {
            var r = M(new[] { (src, Path.Combine(oldNas, "backup")), (dst, Path.Combine(_root, "sm_other")) }, options: mirror).ExecuteAllWithResult();
            Check(r.FilesDeleted == 0 && File.Exists(precious), "決められない文字のコピー元と重なりうるコピー先では、ミラーで消さない");
            File.Delete(Path.Combine(oldNas, "backup", "new.txt"));
        });

        // 除外に書いた文字の行き先を決められなくても、除外は外れない
        WithMapping(z, oldNas, new(), () =>
        {
            string ignDst = Path.Combine(_root, "sm_ign_dst");
            M(new[] { (oldNas, ignDst) }, new IgnoreConfig { Paths = { dst } }).ExecuteAllWithResult();
            Check(!File.Exists(Path.Combine(ignDst, "backup", "precious.txt")), "除外は、ありうる場所すべてに効く");
        });

        // 暗号化アーカイブ・復元も、古い共有を使わない
        WithMapping(z, oldNas, new(), () =>
        {
            var toOld = ArchiveService.Create(src, dst, "password123", DateTime.Now, _ => true, _ => true, CancellationToken.None);
            var fromOld = ArchiveService.Create(dst, Path.Combine(_root, "sm_zip"), "password123", DateTime.Now, _ => true, _ => true, CancellationToken.None);
            Check(toOld.ZipPath == null && toOld.Errors == 1 && fromOld.ZipPath == null && fromOld.Errors == 1 && Untouched(), "暗号化アーカイブを作らずエラーにする");
            Check(ArchiveService.Prune(dst, src, 1) == 0, "古いアーカイブの整理もしない");

            int refused = 0;
            try { RestoreService.Restore(new[] { Path.Combine(src, "new.txt") }, src, dst, true, CancellationToken.None); } catch (IOException) { refused++; }
            try { RestoreService.ListSnapshots(dst); } catch (IOException) { refused++; }
            Check(refused == 2 && Untouched(), "復元の戻す先・一覧にも使わない");
        });

        // 確かめられた割り当てなら、これまでどおり UNC（ここでは代わりのフォルダ）に読み替えてコピーする
        foreach (var (name, now) in new (string, DriveMappingEvidence)[]
                 {
                     ("Windows の登録と一致", new(Persistent: oldNas)),
                     ("標準権限側の割り当てと一致", new(UserSession: oldNas)),
                 })
        {
            WithMapping(z, oldNas, now, () =>
            {
                string copied = Path.Combine(oldNas, "backup", "new.txt");
                if (File.Exists(copied)) File.Delete(copied);
                var r = M(new[] { (src, dst) }).ExecuteAllWithResult();
                Check(r.TaskResults[0].Status == "完了" && r.FilesCopied == 1 && File.Exists(copied), $"{name}：読み替えてコピーする（{r.TaskResults[0].Status}）");
            });
        }
    }
}
