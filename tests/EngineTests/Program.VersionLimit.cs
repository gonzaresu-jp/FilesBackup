using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json;
using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

// 前の版（世代管理）の容量の上限（issue #62）
internal static partial class Program
{
    private static BackupOptions LimitOptions(long limit, bool mirror = false) => new()
    {
        KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = limit, MirrorMode = mirror, UseShadowCopy = false,
    };

    /// <summary>daysAgo 日前の世代フォルダを、bytes の大きさのファイル1つで作る</summary>
    private static string Gen(string dst, int daysAgo, int bytes)
    {
        string dir = Path.Combine(dst, BackupManager.VersionsFolderName, VersionFolders.Format(DateTime.Now.AddDays(-daysAgo)));
        F(Path.Combine(dir, "old.bin"), new string('o', bytes));
        return dir;
    }

    /// <summary>大きさ oldBytes の a.bin をバックアップ済みにして、コピー元を newBytes に変えた状態を作る</summary>
    private static (string Src, string Dst) Changed(string name, int oldBytes, int newBytes)
    {
        string src = D(name + "_src"), dst = D(name + "_dst");
        F(Path.Combine(dst, "a.bin"), new string('1', oldBytes), DateTime.UtcNow.AddHours(-2));
        F(Path.Combine(src, "a.bin"), new string('2', newBytes), DateTime.UtcNow);
        return (src, dst);
    }

    /// <summary>この実行で作った世代フォルダ（known 以外）</summary>
    private static List<string> NewGens(string dst, params string[] known)
    {
        string root = Path.Combine(dst, BackupManager.VersionsFolderName);
        return Directory.Exists(root) ? Directory.GetDirectories(root).Except(known, StringComparer.OrdinalIgnoreCase).ToList() : new();
    }

    private static void VersionLimitPlan()
    {
        var t = new DateTime(2026, 12, 1);
        VersionCapacity.Generation G(string name, int day, long bytes) => new(name, t.AddDays(day), bytes);
        var none = new HashSet<string>();
        var gens = new[] { G("c", 3, 100), G("a", 1, 100), G("d", 4, 100), G("b", 2, 100) };
        string Plan(long limit, long incoming = 0, HashSet<string>? run = null, bool keepPrevious = false, VersionCapacity.Generation[]? list = null) =>
            string.Concat(VersionCapacity.PlanRemoval(list ?? gens, limit, incoming, run ?? none, keepPrevious).Select(g => g.Path));

        Check(Plan(0) == "" && Plan(-1) == "", "上限が 0 以下なら何も消さない");
        Check(Plan(400) == "", "合計がちょうど上限なら消さない");
        Check(Plan(399) == "a", "上限を 1 バイトでも超えたら、いちばん古い世代から消す");
        Check(Plan(300) == "a" && Plan(299) == "ab", "上限に収まるところまで、古い順に必要な分だけ消す");
        Check(Plan(1) == "abc", "いちばん新しい世代は、上限を超えていても消さない");
        Check(Plan(400, incoming: 100) == "a", "これから増える分も合計に含める");
        Check(Plan(1, run: new HashSet<string> { "b", "d" }) == "ac", "この実行で作った世代は消さない");
        Check(Plan(1, run: new HashSet<string> { "d" }, keepPrevious: true) == "ab", "コピーが終わる前は、1つ前の世代も残す");
        Check(Plan(99, list: new[] { G("a", 1, 100) }) == "" && Plan(1, list: Array.Empty<VersionCapacity.Generation>()) == "", "世代が1つだけ・無いときは消さない");
        Check(Plan(50, list: new[] { G("z", 0, 0), G("a", 1, 100), G("b", 2, 100), G("e", 5, 0) }) == "a",
            "空の世代は消さず、いちばん新しい世代ともみなさない");
        Check(!VersionCapacity.IsTooLarge(100, 100) && VersionCapacity.IsTooLarge(101, 100) && !VersionCapacity.IsTooLarge(long.MaxValue, 0),
            "ちょうど上限の大きさのファイルは残し、超えるものだけ残さない（上限なしなら常に残す）");

        // コピー前に必要な空き：前の版を残さない大きいファイルは、上書きと同じ（差分量 + 一時ファイルの分）
        var items = new[] { new BackupManager.PlanItem("big", "big", 1100, 1000), new BackupManager.PlanItem("small", "small", 50, 40) };
        Check(BackupManager.RequiredSpace(items, true, 1) == 1150 && BackupManager.RequiredSpace(items, true, 1, 1000) == 1150,
            "残すファイルは全体の大きさが必要");
        Check(BackupManager.RequiredSpace(items, true, 1, 999) == 100 + 1000 + 50, "残さないファイルは差分量と一時ファイルの分が必要");

        // 設定の互換
        string path = Path.Combine(D("vl_json"), "options.json");
        File.WriteAllText(path, "{ \"KeepVersions\": true, \"VersionRetentionDays\": 14 }");
        var old = ConfigStore.Read<BackupOptions>(path)!;
        Check(old.MaxVersionBytes == 0 && old.VersionRetentionDays == 14, "以前の版の設定ファイル（項目なし）は上限なしとして読む");
        ConfigStore.Write(path, LimitOptions(100L << 30));
        Check(ConfigStore.Read<BackupOptions>(path)!.MaxVersionBytes == 100L << 30, "上限を保存して読み直せる");
        Check(!JsonSerializer.Deserialize<BackupResult>("{ \"TaskResults\": [ { \"Status\": \"完了\" } ] }")!.TaskResults[0].LowSpaceWarning,
            "以前の版の履歴も読める");
    }

    private static void VersionLimitPrunes()
    {
        // 上限なし（既定）：これまでどおり、期間内の世代はすべて残す
        var (src0, dst0) = Changed("vl_off", 1000, 1000);
        string k1 = Gen(dst0, 3, 5000), k2 = Gen(dst0, 2, 5000);
        var r0 = M(new[] { (src0, dst0) }, options: LimitOptions(0)).ExecuteAllWithResult();
        Check(r0.Errors == 0 && Directory.Exists(k1) && Directory.Exists(k2) && NewGens(dst0, k1, k2).Count == 1, "上限なしなら、期間内の世代を消さない");

        // 合計 4000 → 上限 2500：古い 2 世代を消す
        var (src, dst) = Changed("vl_on", 1000, 1000);
        string g3 = Gen(dst, 3, 1000), g2 = Gen(dst, 2, 1000), g1 = Gen(dst, 1, 1000);
        string vroot = Path.Combine(dst, BackupManager.VersionsFolderName);
        string legacy = Path.Combine(vroot, "08-12-18_140000"), future = Path.Combine(vroot, "2569-12-18_140000"), notes = Path.Combine(vroot, "notes");
        foreach (var d in new[] { legacy, future, notes }) F(Path.Combine(d, "x.bin"), new string('x', 9000));

        // 世代の中のジャンクションの先は、大きさに数えず、消しもしない
        string outside = D("vl_outside");
        F(Path.Combine(outside, "precious.bin"), new string('p', 9000));
        Junction(Path.Combine(g3, "link"), outside);
        // 深い場所のもの、残すべき新しい世代を指すもの、リンク先が無いもの
        Directory.CreateDirectory(Path.Combine(g2, "sub", "deep"));
        Junction(Path.Combine(g2, "sub", "deep", "newer"), g1);
        string missing = D("vl_missing");
        Junction(Path.Combine(g2, "sub", "dangling"), missing);
        Directory.Delete(missing);

        var r = M(new[] { (src, dst) }, options: LimitOptions(2500)).ExecuteAllWithResult();
        var created = NewGens(dst, g1, g2, g3, legacy, future, notes);
        Check(r.Errors == 0 && r.TaskResults[0].Status == "完了", $"成功する（{r.TaskResults[0].Message}）");
        Check(!Directory.Exists(g3) && !Directory.Exists(g2) && Directory.Exists(g1), "上限を超えた分を、古い世代から削除する");
        Check(created.Count == 1 && new FileInfo(Path.Combine(created[0], "a.bin")).Length == 1000, "この実行で作った世代は残す");
        Check(Directory.Exists(legacy) && Directory.Exists(future) && Directory.Exists(notes),
            "日時を確定できない世代・通常のフォルダは消さず、合計にも数えない");
        Check(File.Exists(Path.Combine(outside, "precious.bin")) && File.Exists(Path.Combine(g1, "old.bin")), "世代の中のリンクの先は消さない");
        Check(!r.TaskResults[0].Message.Contains("削除できない"), "ジャンクションを含む世代も、権限によらず1回で削除できる");
        Check(r.TaskResults[0].Message.Contains("古い世代を 2 件"), "結果に、削除した世代の数を出す");

        // 変更が無い実行・プレビュー
        string extra = Gen(dst, 5, 1000);
        M(new[] { (src, dst) }, options: LimitOptions(1000)).ExecuteAllWithResult(dryRun: true);
        Check(Directory.Exists(extra) && Directory.Exists(g1), "プレビューでは削除しない");
        M(new[] { (src, dst) }, options: LimitOptions(1000)).ExecuteAllWithResult();
        Check(!Directory.Exists(extra) && !Directory.Exists(g1) && Directory.Exists(created[0]), "コピーするものが無い実行でも上限に収め、最新の世代は残す");

        // 1回の実行の合計だけで上限を超える：最新の世代は残して知らせる
        var (srcM, dstM) = Changed("vl_many", 800, 800);
        F(Path.Combine(dstM, "b.bin"), new string('1', 800), DateTime.UtcNow.AddHours(-2));
        F(Path.Combine(srcM, "b.bin"), new string('2', 800), DateTime.UtcNow);
        string prev = Gen(dstM, 1, 500);
        var rm = M(new[] { (srcM, dstM) }, options: LimitOptions(1000)).ExecuteAllWithResult();
        var newest = NewGens(dstM, prev);
        Check(!Directory.Exists(prev) && newest.Count == 1 && Directory.GetFiles(newest[0]).Length == 2 &&
              rm.TaskResults[0].Message.Contains("上限") && rm.TaskResults[0].Message.Contains("超えています"),
            $"最新の世代だけで上限を超えても残し、結果で知らせる（{rm.TaskResults[0].Message}）");
    }

    private static void VersionLimitHugeFile()
    {
        var (src, dst) = Changed("vl_huge", 1001, 1200);
        string g1 = Gen(dst, 1, 900);
        var r = M(new[] { (src, dst) }, options: LimitOptions(1000)).ExecuteAllWithResult();
        Check(r.Errors == 0 && File.ReadAllText(Path.Combine(dst, "a.bin")) == new string('2', 1200), "上限より大きいファイルも新しい内容で上書きする");
        Check(NewGens(dst, g1).Count == 0 && Directory.Exists(g1), "上限より大きいファイルの前の版は残さず、他の世代も消さない");
        Check(r.TaskResults[0].Message.Contains("前の版を残さずに上書き"), $"残さなかったことを結果で知らせる（{r.TaskResults[0].Message}）");

        var (srcE, dstE) = Changed("vl_equal", 1000, 1000);
        M(new[] { (srcE, dstE) }, options: LimitOptions(1000)).ExecuteAllWithResult();
        Check(NewGens(dstE).Count == 1, "ちょうど上限の大きさのファイルは前の版を残す");

        // ミラーで消すファイルは、コピー先にしか残っていないので、上限より大きくても前の版に移す
        string srcD = D("vl_mir_src"), dstD = D("vl_mir_dst");
        F(Path.Combine(srcD, "keep.txt"), "k");
        F(Path.Combine(dstD, "gone.bin"), new string('g', 5000));
        M(new[] { (srcD, dstD) }, options: LimitOptions(1000, mirror: true)).ExecuteAllWithResult();
        var gens = NewGens(dstD);
        Check(!File.Exists(Path.Combine(dstD, "gone.bin")) && gens.Count == 1 && File.Exists(Path.Combine(gens[0], "gone.bin")),
            "ミラーで削除するファイルは、上限より大きくても前の版に残す");
    }

    private static void VersionLimitUndeletable()
    {
        // 使用中で消せない世代があっても、代わりに新しい世代を消さない
        var (src, dst) = Changed("vl_lock", 1000, 1000);
        string g3 = Gen(dst, 3, 1000), g2 = Gen(dst, 2, 1000);
        BackupResult r;
        using (new FileStream(Path.Combine(g3, "old.bin"), FileMode.Open, FileAccess.Read, FileShare.Read))
            r = M(new[] { (src, dst) }, options: LimitOptions(2000)).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(g3, "old.bin")) && Directory.Exists(g2), "消せない世代の代わりに、より新しい世代を消さない");
        Check(r.Errors == 0 && r.TaskResults[0].Message.Contains("削除できない古い世代が 1 件") && r.TaskResults[0].Message.Contains("超えています"),
            $"消せなかったことを結果で知らせる（{r.TaskResults[0].Message}）");

        // 大きさを確認できない世代は消さない
        var (srcU, dstU) = Changed("vl_unread", 1000, 1000);
        string u3 = Gen(dstU, 3, 1000), u2 = Gen(dstU, 2, 1000);
        string blocked = Path.Combine(u3, "blocked");
        F(Path.Combine(blocked, "x.bin"), "x");
        AddDeny(blocked, FileSystemRights.ListDirectory);
        try
        {
            var ru = M(new[] { (srcU, dstU) }, options: LimitOptions(1000)).ExecuteAllWithResult();
            Check(File.Exists(Path.Combine(u3, "old.bin")) && !Directory.Exists(u2) && ru.TaskResults[0].Message.Contains("大きさを確認できない"),
                $"大きさを確認できない世代は消さずに知らせる（{ru.TaskResults[0].Message}）");
        }
        finally
        {
            RemoveDeny(blocked, FileSystemRights.ListDirectory);
        }
    }

    private static void VersionLimitFreeSpace()
    {
        const long margin = 512L * 1024 * 1024;
        static long Used(string dir) => Directory.GetFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Sum(f => new FileInfo(f).Length);

        // 使える容量が（余裕を除いて）capacity のドライブに見せる
        BackupResult Run(string src, string dst, long limit, long capacity)
        {
            var m = M(new[] { (src, dst) }, options: LimitOptions(limit));
            m.FreeSpaceOverride = _ => margin + capacity - Used(dst);
            return m.ExecuteAllWithResult();
        }

        // 使用 4000（現在 1000 + 世代 3000）、空き 500、必要 1000。上限 3000 に収めるには 1 世代消せばよい
        var (src, dst) = Changed("vl_room", 1000, 1000);
        string g3 = Gen(dst, 3, 1000), g2 = Gen(dst, 2, 1000), g1 = Gen(dst, 1, 1000);
        var r = Run(src, dst, 3000, 4500);
        Check(r.Errors == 0 && r.TaskResults[0].Status == "完了" && File.ReadAllText(Path.Combine(dst, "a.bin")).StartsWith('2') &&
              !Directory.Exists(g3) && Directory.Exists(g2) && Directory.Exists(g1),
            $"空きが足りなければ、上限に収めるために消す世代を先に消してコピーする（{r.TaskResults[0].Status}: {r.TaskResults[0].Message}）");

        // 全部消しても足りない：上限内の世代は消さない
        var (srcN, dstN) = Changed("vl_noroom", 1000, 9000);
        string n2 = Gen(dstN, 2, 1000), n1 = Gen(dstN, 1, 1000);
        var rn = Run(srcN, dstN, 2000, 4000);
        Check(rn.TaskResults[0].Status == "容量不足" && Directory.Exists(n2) && Directory.Exists(n1) && File.ReadAllText(Path.Combine(dstN, "a.bin")).StartsWith('1'),
            "消しても足りないなら、世代を消さずに容量不足として中断する");

        // ここから、コピーに 2000 必要で、上限 3000 に収めるために消してよいのが g3・g2 の 2 世代（最新の g1 は残す）という状態で確かめる
        (string Src, string Dst, string G3, string G2, string G1) TwoRemovable(string name)
        {
            var (s, d) = Changed(name, 2000, 2000);
            return (s, d, Gen(d, 3, 1000), Gen(d, 2, 1000), Gen(d, 1, 1000));
        }
        static FileStream Hold(string file, FileShare share) => new(file, FileMode.Open, FileAccess.Read, share);

        // 空き 0。g3 が使用中で消せない：g2 を消しても足りないので、g2 には触れない
        var a = TwoRemovable("vl_stuck");
        BackupResult ra;
        using (Hold(Path.Combine(a.G3, "old.bin"), FileShare.Read))
            ra = Run(a.Src, a.Dst, 3000, 5000);
        Check(ra.TaskResults[0].Status == "容量不足" && File.ReadAllText(Path.Combine(a.Dst, "a.bin")).StartsWith('1') &&
              File.Exists(Path.Combine(a.G3, "old.bin")) && Directory.Exists(a.G2) && Directory.Exists(a.G1),
            "先に消す世代が消せず、残りを消しても足りないなら、残りの世代は消さない");
        Check(ra.TaskResults[0].Message.Contains("削除できない古い世代が 1 件") && !ra.TaskResults[0].Message.Contains("古い世代を"),
            $"コピー前の削除の失敗も、合計が上限内でも結果で知らせる（{ra.TaskResults[0].Message}）");

        // 消しても空きが増えない（圧縮・重複除去・ごみ箱のある NAS など）：足りないと分かった時点でやめる
        var b = TwoRemovable("vl_nogain");
        var mb = M(new[] { (b.Src, b.Dst) }, options: LimitOptions(3000));
        mb.FreeSpaceOverride = _ => margin;
        var rb = mb.ExecuteAllWithResult();
        Check(rb.TaskResults[0].Status == "容量不足" && !Directory.Exists(b.G3) && Directory.Exists(b.G2) && Directory.Exists(b.G1),
            $"消しても空きが増えなければ、残りの世代は消さない（{rb.TaskResults[0].Message}）");

        // g3 が消せなくても、予定に入っている g2 を消せば足りるならコピーする。最後の整理で g3 にもう一度失敗しても 1 件と数える
        var e = TwoRemovable("vl_stuck_ok");
        BackupResult re;
        using (Hold(Path.Combine(e.G3, "old.bin"), FileShare.Read))
            re = Run(e.Src, e.Dst, 3000, 6000);
        Check(re.TaskResults[0].Status == "完了" && File.ReadAllText(Path.Combine(e.Dst, "a.bin")).StartsWith('2') &&
              File.Exists(Path.Combine(e.G3, "old.bin")) && !Directory.Exists(e.G2) && Directory.Exists(e.G1) &&
              re.TaskResults[0].Message.Contains("古い世代を 1 件") && re.TaskResults[0].Message.Contains("削除できない古い世代が 1 件"),
            $"残りの予定で足りるなら続けてコピーし、同じ世代の失敗を二重に数えない（{re.TaskResults[0].Message}）");

        // g3 だけで足りる：g2 は先に消さない。コピーが成功すると最後の整理で g2 も消えるので、コピー元を使用中にして失敗させ、先行削除だけを見る
        var o = TwoRemovable("vl_minimum");
        BackupResult rm;
        using (Hold(Path.Combine(o.Src, "a.bin"), FileShare.None))
            rm = Run(o.Src, o.Dst, 3000, 6000);
        Check(rm.Errors == 1 && File.ReadAllText(Path.Combine(o.Dst, "a.bin")).StartsWith('1') &&
              !Directory.Exists(o.G3) && Directory.Exists(o.G2) && Directory.Exists(o.G1),
            $"必要な空きができたら、上限に収める予定の世代が残っていても先行削除をやめる（{rm.TaskResults[0].Message}）");

        // 上限なし：空きが足りなくても世代に触れない
        var rz = Run(srcN, dstN, 0, 4000);
        Check(rz.TaskResults[0].Status == "容量不足" && Directory.Exists(n2) && Directory.Exists(n1), "上限なしなら、空きが足りなくても世代を消さない");

        // 今回は成功したが、次回は足りなくなりそう（上限なしでも知らせる）
        var (srcW, dstW) = Changed("vl_warn", 1000, 1000);
        var rw = Run(srcW, dstW, 0, 2500);
        Check(rw.Errors == 0 && rw.TaskResults[0].Status == "完了" && rw.TaskResults[0].LowSpaceWarning && rw.TaskResults[0].Message.Contains("容量不足になる恐れ"),
            $"次回に容量不足になりそうなら、成功した回で知らせる（{rw.TaskResults[0].Message}）");
        var health = AlertService.Evaluate(new[] { rw }, new AlertConfig(), DateTime.Now);
        Check(health.Level == AlertService.Level.Problem && !health.Stale && health.LastSuccess == rw.Timestamp && health.Detail.Contains("容量不足になる恐れ"),
            "空きの警告も通知の対象にする（成功した回としては数える）");
        Check(AutoRunPolicy.ExitCodeFor(rw) == 0, "空きの警告だけなら、自動実行は成功のまま");

        var (srcO, dstO) = Changed("vl_ok", 1000, 1000);
        var ro = Run(srcO, dstO, 0, 3000);
        Check(!ro.TaskResults[0].LowSpaceWarning && AlertService.Evaluate(new[] { ro }, new AlertConfig(), DateTime.Now).Level == AlertService.Level.Ok,
            "次回の分の空きがあれば警告しない");

        // 空きは少ないが、上限に収めるための整理で次回の分を空けられるなら警告しない
        var (srcC, dstC) = Changed("vl_cap", 1000, 1000);
        Gen(dstC, 1, 1000);
        var rc = Run(srcC, dstC, 2000, 3000 + 500);
        Check(rc.TaskResults[0].Status == "完了" && !rc.TaskResults[0].LowSpaceWarning, $"整理で空けられるなら警告しない（{rc.TaskResults[0].Message}）");
    }
}
