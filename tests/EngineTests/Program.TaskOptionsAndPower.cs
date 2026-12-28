using System.Security.AccessControl;
using System.Text.Json;
using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

// 設定ごとの個別オプション（#74 提案1）と完了後の電源操作判定（#74 提案2）
internal static partial class Program
{
    private sealed class FakePowerPlatform : IPowerActionPlatform
    {
        public int SleepCalls { get; private set; }
        public int ShutdownCalls { get; private set; }
        public void Sleep() => SleepCalls++;
        public void Shutdown() => ShutdownCalls++;
    }

    private static void TaskOptionsResolution()
    {
        var global = new BackupOptions
        {
            MirrorMode = false,
            KeepVersions = true,
            VersionRetentionDays = 30,
            MaxVersionBytes = 100L << 30,
            CompareByHash = false,
            SkipHiddenAndSystem = true,
            MaxDegreeOfParallelism = 3,
        };

        // 1. 未指定（null）は全体設定をすべて継承する
        var inherited = new BackupTask { Source = @"C:\a", Destination = @"D:\a" };
        var rInherit = TaskOptionsResolver.Resolve(global, inherited);
        Check(!TaskOptionsResolver.HasOverrides(inherited), "すべて null なら HasOverrides は false");
        Check(rInherit.MirrorMode == false && rInherit.KeepVersions == true &&
              rInherit.VersionRetentionDays == 30 && rInherit.MaxVersionBytes == (100L << 30) &&
              rInherit.CompareByHash == false && rInherit.SkipHiddenAndSystem == true &&
              rInherit.MaxDegreeOfParallelism == 3,
            "未指定の設定は全体設定をそのまま継承する");

        // 2. 全項目上書き（0 による上限解除・false による無効化を含む）
        var fullOverride = new BackupTask
        {
            Source = @"C:\b",
            Destination = @"D:\b",
            MirrorMode = true,
            KeepVersions = false,
            VersionRetentionDays = 7,
            MaxVersionBytes = 0,
            CompareByHash = true,
        };
        var rFull = TaskOptionsResolver.Resolve(global, fullOverride);
        Check(TaskOptionsResolver.HasOverrides(fullOverride), "上書きがあれば HasOverrides は true");
        Check(rFull.MirrorMode == true && rFull.KeepVersions == false &&
              rFull.VersionRetentionDays == 7 && rFull.MaxVersionBytes == 0 &&
              rFull.CompareByHash == true && rFull.SkipHiddenAndSystem == true &&
              rFull.MaxDegreeOfParallelism == 3,
            "個別上書きした項目だけ差し替わり、対象外の全体項目は保たれる");

        // 3. 部分上書き（一部だけ指定し、残りは全体設定を継承）
        var partial = new BackupTask
        {
            Source = @"C:\c",
            Destination = @"D:\c",
            MirrorMode = true,
            VersionRetentionDays = 14,
        };
        var rPartial = TaskOptionsResolver.Resolve(global, partial);
        Check(TaskOptionsResolver.HasOverrides(partial), "部分上書きでも HasOverrides は true");
        Check(rPartial.MirrorMode == true && rPartial.KeepVersions == true &&
              rPartial.VersionRetentionDays == 14 && rPartial.MaxVersionBytes == (100L << 30) &&
              rPartial.CompareByHash == false,
            "部分上書きは指定した項目だけ上書きし、他は全体設定を継承する");

        // 4. 異常値の補正・純粋性（入力を変更しない）・null 入力
        var clamped = new BackupTask { VersionRetentionDays = 0, MaxVersionBytes = -500 };
        var rClamped = TaskOptionsResolver.Resolve(global, clamped);
        Check(rClamped.VersionRetentionDays == 1 && rClamped.MaxVersionBytes == 0,
            "保持日数の 0 以下は 1 に、容量上限の負値は 0 に補正する");
        Check(global.MirrorMode == false && global.KeepVersions == true && global.VersionRetentionDays == 30 &&
              global.MaxVersionBytes == (100L << 30) && global.CompareByHash == false,
            "Resolve は元の全体オプションを変更しない");
        var rNull = TaskOptionsResolver.Resolve(null, null);
        Check(!rNull.MirrorMode && rNull.KeepVersions && rNull.VersionRetentionDays == 30 && rNull.MaxVersionBytes == 0,
            "null を渡しても既定値で安全に解決する");
        Check(!TaskOptionsResolver.HasOverrides(null), "null タスクの HasOverrides は false");
    }

    private static void TaskOptionsJsonCompatibility()
    {
        string dir = D("task_opt_json");

        // 1. 旧形式の backup_config.json（個別オプション項目なし）はすべて未指定（null）として読める
        string legacyPath = Path.Combine(dir, "legacy_backup_config.json");
        File.WriteAllText(legacyPath, """
            [
              { "Source": "D:\\Photos", "Destination": "E:\\Backup\\Photos", "Archive": true },
              { "Source": "D:\\Docs", "Destination": "E:\\Backup\\Docs", "ScheduledTime": "12:30:00", "Archive": false }
            ]
            """);
        var legacy = ConfigStore.Read<List<BackupTask>>(legacyPath)!;
        Check(legacy.Count == 2 && legacy[0].Archive && legacy[1].ScheduledTime == new TimeSpan(12, 30, 0),
            "旧形式の backup_config.json の既存項目をそのまま読める");
        Check(legacy.All(t => t.MirrorMode == null && t.KeepVersions == null &&
                              t.VersionRetentionDays == null && t.MaxVersionBytes == null &&
                              t.CompareByHash == null && !TaskOptionsResolver.HasOverrides(t)),
            "旧形式の JSON はすべての個別オプションが未指定（null）として読める");

        // 2. 明示的な null を含む JSON も未指定として読める
        string explicitNullPath = Path.Combine(dir, "null_backup_config.json");
        File.WriteAllText(explicitNullPath, """
            [
              { "Source": "D:\\A", "Destination": "E:\\A", "MirrorMode": null, "KeepVersions": null, "VersionRetentionDays": null, "MaxVersionBytes": null, "CompareByHash": null }
            ]
            """);
        var explicitNull = ConfigStore.Read<List<BackupTask>>(explicitNullPath)!;
        Check(!TaskOptionsResolver.HasOverrides(explicitNull[0]), "明示的な null も未指定として読める");

        // 3. 保存・CleanTasks・Clone・エクスポート/インポートで個別上書きが往復する
        var tasks = new List<BackupTask>
        {
            new()
            {
                Source = @"D:\A",
                Destination = @"E:\A",
                Archive = true,
                MirrorMode = true,
                KeepVersions = false,
                VersionRetentionDays = 7,
                MaxVersionBytes = 0,
                CompareByHash = true,
            },
            new()
            {
                Source = @"D:\B",
                Destination = @"E:\B",
                KeepVersions = true,
                MaxVersionBytes = 50L << 30,
            },
            new()
            {
                Source = @"D:\C",
                Destination = @"E:\C",
            },
        };

        var cleaned = ConfigStore.CleanTasks(tasks);
        Check(cleaned.Count == 3 &&
              cleaned[0].MirrorMode == true && cleaned[0].KeepVersions == false &&
              cleaned[0].VersionRetentionDays == 7 && cleaned[0].MaxVersionBytes == 0 &&
              cleaned[0].CompareByHash == true && cleaned[0].Archive,
            "CleanTasks / Clone で個別上書きと既存項目がすべて保持される");

        string roundTripPath = Path.Combine(dir, "roundtrip.json");
        ConfigStore.Write(roundTripPath, cleaned);
        string rawJson = File.ReadAllText(roundTripPath);
        var loaded = ConfigStore.Read<List<BackupTask>>(roundTripPath)!;
        Check(loaded[0].MirrorMode == true && loaded[0].KeepVersions == false &&
              loaded[0].VersionRetentionDays == 7 && loaded[0].MaxVersionBytes == 0 &&
              loaded[0].CompareByHash == true,
            "個別上書き（false や 0 を含む）を保存して読み直せる");
        Check(loaded[1].MirrorMode == null && loaded[1].KeepVersions == true &&
              loaded[1].VersionRetentionDays == null && loaded[1].MaxVersionBytes == (50L << 30) &&
              loaded[1].CompareByHash == null,
            "部分上書きの未指定項目は null のまま往復する");
        Check(!TaskOptionsResolver.HasOverrides(loaded[2]), "未指定タスクは null のまま往復する");

        // 4. SettingsBundle の旧形式・新形式インポート
        string legacyBundlePath = Path.Combine(dir, "legacy_bundle.json");
        File.WriteAllText(legacyBundlePath, """
            {
              "SchemaVersion": 1,
              "Tasks": [{ "Source": "D:\\Photos", "Destination": "E:\\Backup\\Photos" }],
              "Ignore": {},
              "Options": { "MirrorMode": false, "KeepVersions": true, "VersionRetentionDays": 30 }
            }
            """);
        var bundle = ConfigStore.ReadBundle(legacyBundlePath);
        Check(bundle.Tasks.Count == 1 && !TaskOptionsResolver.HasOverrides(bundle.Tasks[0]),
            "旧形式のエクスポート JSON もインポートでき、個別オプションは未指定になる");

        // 未指定のタスクに余分な null プロパティを書かない（JSON が簡潔）
        var onlyDefault = new List<BackupTask> { new() { Source = @"D:\X", Destination = @"E:\X" } };
        string compactJson = JsonSerializer.Serialize(onlyDefault);
        Check(!compactJson.Contains("MirrorMode") && !compactJson.Contains("KeepVersions") &&
              !compactJson.Contains("VersionRetentionDays") && !compactJson.Contains("MaxVersionBytes") &&
              !compactJson.Contains("CompareByHash"),
            "未指定の個別オプションは JSON に出力しない");
    }

    private static void TaskOptionsEngineExecution()
    {
        // 1. ミラーモードの個別上書き（全体オフ＋設定1のみオン / 全体オン＋設定1のみオフ）
        string ms1 = D("to_m1_src"), md1 = D("to_m1_dst");
        string ms2 = D("to_m2_src"), md2 = D("to_m2_dst");
        F(Path.Combine(ms1, "keep.txt"), "1");
        F(Path.Combine(md1, "extra.txt"), "del");
        F(Path.Combine(ms2, "keep.txt"), "2");
        F(Path.Combine(md2, "extra.txt"), "stay");

        var m1 = new BackupManager
        {
            Options = new BackupOptions { MirrorMode = false, KeepVersions = false, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = ms1, Destination = md1, MirrorMode = true },
                new BackupTask { Source = ms2, Destination = md2 },
            },
        };
        var r1 = m1.ExecuteAllWithResult();
        Check(r1.Errors == 0 && !File.Exists(Path.Combine(md1, "extra.txt")) && File.Exists(Path.Combine(md2, "extra.txt")),
            "全体ミラーオフでも、個別ミラーオンの設定だけ不要ファイルを削除する");

        // 全体オン＋設定1のみオフ
        F(Path.Combine(md1, "extra2.txt"), "stay");
        var m2 = new BackupManager
        {
            Options = new BackupOptions { MirrorMode = true, KeepVersions = false, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = ms1, Destination = md1, MirrorMode = false },
                new BackupTask { Source = ms2, Destination = md2 },
            },
        };
        var r2 = m2.ExecuteAllWithResult();
        Check(r2.Errors == 0 && File.Exists(Path.Combine(md1, "extra2.txt")) && !File.Exists(Path.Combine(md2, "extra.txt")),
            "全体ミラーオンでも、個別ミラーオフの設定は削除しない");

        // 2. ミラー競合の安全策は個別ミラーオンにも働く（全体オフでも重なるコピー先は削除しない）
        string ovSrc1 = D("to_ov1_src"), ovSrc2 = D("to_ov2_src"), ovDst = D("to_ov_dst");
        F(Path.Combine(ovSrc1, "a.txt"), "a");
        F(Path.Combine(ovSrc2, "b.txt"), "b");
        F(Path.Combine(ovDst, "b.txt"), "b");
        F(Path.Combine(ovDst, "orphan.txt"), "stay");
        var ovTasks = new List<BackupTask>
        {
            new() { Source = ovSrc1, Destination = ovDst, MirrorMode = true },
            new() { Source = ovSrc2, Destination = ovDst },
        };
        var globalOff = new BackupOptions { MirrorMode = false, KeepVersions = false, UseShadowCopy = false };
        var ovConflicts = BackupManager.FindMirrorConflicts(ovTasks, globalOff, out var ovBlocked);
        Check(ovConflicts.Count > 0 && ovBlocked.Contains(0) && !ovBlocked.Contains(1),
            "全体ミラーオフでも個別ミラーオンでコピー先が重なれば競合としてブロックする");
        var mOv = new BackupManager { Options = globalOff, Tasks = ovTasks };
        Check(mOv.Validate().Warnings.Any(w => w.Contains("ミラーモードを適用しません")), "Validate も個別ミラーの競合を警告する");
        var rOv = mOv.ExecuteAllWithResult();
        Check(rOv.FilesDeleted == 0 && rOv.TaskResults[0].FilesDeleted == 0 &&
              File.Exists(Path.Combine(ovDst, "a.txt")) && File.Exists(Path.Combine(ovDst, "b.txt")) &&
              File.Exists(Path.Combine(ovDst, "orphan.txt")),
            "競合時は個別ミラーオンでも削除件数 0 で、他設定およびどのコピー元にも無いファイルが残る");

        // 全体オンでも全タスクが個別ミラーオフなら競合警告は出ない
        var bothOff = new List<BackupTask>
        {
            new() { Source = ovSrc1, Destination = ovDst, MirrorMode = false },
            new() { Source = ovSrc2, Destination = ovDst, MirrorMode = false },
        };
        var noConflicts = BackupManager.FindMirrorConflicts(bothOff, new BackupOptions { MirrorMode = true }, out var noneBlocked);
        Check(noConflicts.Count == 0 && noneBlocked.Count == 0,
            "全体ミラーオンでも全設定が個別オフならミラー競合を警告しない");

        // 3. 世代管理（KeepVersions / VersionRetentionDays / MaxVersionBytes）の個別上書き
        var oldTime = DateTime.UtcNow.AddHours(-2);
        string vs1 = D("to_v1_src"), vd1 = D("to_v1_dst");
        string vs2 = D("to_v2_src"), vd2 = D("to_v2_dst");
        string vs3 = D("to_v3_src"), vd3 = D("to_v3_dst");
        string vs4 = D("to_v4_src"), vd4 = D("to_v4_dst");

        // vd1: KeepVersions = false で上書きしても前の版を作らない
        F(Path.Combine(vd1, "f.txt"), "old", oldTime);
        F(Path.Combine(vs1, "f.txt"), "new", DateTime.UtcNow);

        // vd2: VersionRetentionDays = 7 で 10 日前の世代を削除（全体は 30 日）
        F(Path.Combine(vs2, "f.txt"), "same", oldTime);
        F(Path.Combine(vd2, "f.txt"), "same", oldTime);
        string tenDaysAgo = Gen(vd2, 10, 100);
        string threeDaysAgo = Gen(vd2, 3, 100);

        // vd3: MaxVersionBytes = 1000 で 1500B のファイルの上書きは前の版を残さない
        F(Path.Combine(vd3, "big.bin"), new string('1', 1500), oldTime);
        F(Path.Combine(vs3, "big.bin"), new string('2', 1500), DateTime.UtcNow);

        // vd4: 全体（MaxVersionBytes = 0）を継承し、1500B の前の版を残す
        F(Path.Combine(vd4, "big.bin"), new string('1', 1500), oldTime);
        F(Path.Combine(vs4, "big.bin"), new string('2', 1500), DateTime.UtcNow);

        var mv = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = vs1, Destination = vd1, KeepVersions = false },
                new BackupTask { Source = vs2, Destination = vd2, VersionRetentionDays = 7 },
                new BackupTask { Source = vs3, Destination = vd3, MaxVersionBytes = 1000 },
                new BackupTask { Source = vs4, Destination = vd4 },
            },
        };
        var rv = mv.ExecuteAllWithResult();
        Check(rv.Errors == 0, $"世代管理の個別上書きテストがエラーなく完了（errors={rv.Errors}）");
        Check(!Directory.Exists(Path.Combine(vd1, BackupManager.VersionsFolderName)),
            "個別 KeepVersions=false の設定は前の版を残さない");
        Check(!Directory.Exists(tenDaysAgo) && Directory.Exists(threeDaysAgo),
            "個別 VersionRetentionDays=7 の設定は 10 日前の版を削除し 3 日前の版は残す");
        Check(NewGens(vd3).Count == 0 && rv.TaskResults[2].Message.Contains("前の版を残さずに上書き"),
            "個別 MaxVersionBytes=1000 の設定は上限超えファイルの前の版を残さない");
        Check(NewGens(vd4).Count == 1,
            "容量上限を継承した設定（上限なし）は同じ大きさのファイルの前の版を残す");

        // 4. ハッシュ比較の個別上書き（全体オフ＋設定1のみオン）
        string hs1 = D("to_h1_src"), hd1 = D("to_h1_dst");
        string hs2 = D("to_h2_src"), hd2 = D("to_h2_dst");
        F(Path.Combine(hd1, "same.txt"), "identical", oldTime);
        F(Path.Combine(hs1, "same.txt"), "identical", DateTime.UtcNow);
        F(Path.Combine(hd2, "same.txt"), "identical", oldTime);
        F(Path.Combine(hs2, "same.txt"), "identical", DateTime.UtcNow);

        var mh = new BackupManager
        {
            Options = new BackupOptions { CompareByHash = false, KeepVersions = false, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = hs1, Destination = hd1, CompareByHash = true },
                new BackupTask { Source = hs2, Destination = hd2 },
            },
        };
        var rh = mh.ExecuteAllWithResult();
        Check(rh.TaskResults[0].FilesCopied == 0 && rh.TaskResults[0].FilesSkipped == 1,
            "個別 CompareByHash=true の設定は内容同一で日時だけ新しいファイルをスキップする");
        Check(rh.TaskResults[1].FilesCopied == 1 && rh.TaskResults[1].FilesSkipped == 0,
            "全体 CompareByHash=false を継承した設定は日時が新しいファイルをコピーする");

        // 5. N8: 全体オフ・個別オン（KeepVersions）の世代整理と上限適用、全体上限なし・個別上限の EnforceVersionLimit、プレビュー時の型入れ替わり
        string n8s1 = D("to_n8_kv_src"), n8d1 = D("to_n8_kv_dst");
        F(Path.Combine(n8s1, "a.txt"), "same", oldTime);
        F(Path.Combine(n8d1, "a.txt"), "same", oldTime);
        string n8Old = Gen(n8d1, 10, 100);
        string n8New = Gen(n8d1, 3, 100);

        string n8s2 = D("to_n8_lim_src"), n8d2 = D("to_n8_lim_dst");
        F(Path.Combine(n8s2, "a.txt"), "same", oldTime);
        F(Path.Combine(n8d2, "a.txt"), "same", oldTime);
        string n8gOld = Gen(n8d2, 3, 800);
        string n8gNew = Gen(n8d2, 1, 800);

        var mn8 = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = false, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = n8s1, Destination = n8d1, KeepVersions = true, VersionRetentionDays = 7 },
                new BackupTask { Source = n8s2, Destination = n8d2, KeepVersions = true, MaxVersionBytes = 1000 },
            },
        };
        var rn8 = mn8.ExecuteAllWithResult();
        Check(rn8.Errors == 0 && !Directory.Exists(n8Old) && Directory.Exists(n8New),
            "全体 KeepVersions=false でも個別 KeepVersions=true の古い世代は保持期間で整理される");
        Check(!Directory.Exists(n8gOld) && Directory.Exists(n8gNew),
            "全体 KeepVersions=false / MaxVersionBytes=0 でも個別 KeepVersions=true / MaxVersionBytes=1000 で古い世代が上限整理される");

        // 全体 KeepVersions=true・上限なし のとき、個別 MaxVersionBytes=1000 で EnforceVersionLimit が効く
        string n8s3 = D("to_n8_enf_src"), n8d3 = D("to_n8_enf_dst");
        F(Path.Combine(n8s3, "a.txt"), "same", oldTime);
        F(Path.Combine(n8d3, "a.txt"), "same", oldTime);
        string n8eOld = Gen(n8d3, 3, 800);
        string n8eNew = Gen(n8d3, 1, 800);
        var mn8Enf = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks = { new BackupTask { Source = n8s3, Destination = n8d3, MaxVersionBytes = 1000 } },
        };
        var rn8Enf = mn8Enf.ExecuteAllWithResult();
        Check(rn8Enf.Errors == 0 && !Directory.Exists(n8eOld) && Directory.Exists(n8eNew),
            "全体上限なしでも個別 MaxVersionBytes=1000 で既存世代が上限整理される");

        // プレビュー（dryRun）でのファイル↔フォルダ入れ替わりが個別 KeepVersions に従う
        string swSrc1 = D("to_n8_sw1_src"), swDst1 = D("to_n8_sw1_dst");
        F(Path.Combine(swSrc1, "as_file"), "file");
        Directory.CreateDirectory(Path.Combine(swDst1, "as_file"));
        F(Path.Combine(swDst1, "as_file", "inner.txt"), "x");
        Directory.CreateDirectory(Path.Combine(swSrc1, "as_dir"));
        F(Path.Combine(swSrc1, "as_dir", "inner.txt"), "y");
        F(Path.Combine(swDst1, "as_dir"), "oldfile");

        var mSwOn = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = false, MirrorMode = true, UseShadowCopy = false },
            Tasks = { new BackupTask { Source = swSrc1, Destination = swDst1, KeepVersions = true } },
        };
        var rSwOn = mSwOn.ExecuteAllWithResult(dryRun: true);
        Check(rSwOn.Errors == 0, $"プレビュー時、全体 KeepVersions=false でも個別 true なら型入れ替わりをエラーにしない（errors={rSwOn.Errors}）");

        var mSwOff = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, MirrorMode = true, UseShadowCopy = false },
            Tasks = { new BackupTask { Source = swSrc1, Destination = swDst1, KeepVersions = false } },
        };
        var rSwOff = mSwOff.ExecuteAllWithResult(dryRun: true);
        Check(rSwOff.Errors == 2, $"プレビュー時、全体 KeepVersions=true でも個別 false なら型入れ替わり（ファイル↔フォルダ両方）をエラーにする（errors={rSwOff.Errors}）");

        // ハッシュ比較の逆向き（全体オン＋設定1のみオフ）
        string hs3 = D("to_h3_src"), hd3 = D("to_h3_dst");
        string hs4 = D("to_h4_src"), hd4 = D("to_h4_dst");
        F(Path.Combine(hd3, "same.txt"), "identical", oldTime);
        F(Path.Combine(hs3, "same.txt"), "identical", DateTime.UtcNow);
        F(Path.Combine(hd4, "same.txt"), "identical", oldTime);
        F(Path.Combine(hs4, "same.txt"), "identical", DateTime.UtcNow);
        var mhRev = new BackupManager
        {
            Options = new BackupOptions { CompareByHash = true, KeepVersions = false, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = hs3, Destination = hd3, CompareByHash = false },
                new BackupTask { Source = hs4, Destination = hd4 },
            },
        };
        var rhRev = mhRev.ExecuteAllWithResult();
        Check(rhRev.TaskResults[0].FilesCopied == 1 && rhRev.TaskResults[1].FilesCopied == 0,
            "全体 CompareByHash=true でも個別 false の設定は日時が新しいファイルをコピーする");
    }

    private static void TaskOptionsSharedDestinationVersions()
    {
        var oldTime = DateTime.UtcNow.AddHours(-2);

        // B1 再現表 1: 同じコピー先（末尾区切り違い含む）で A=個別 7 日 / B=個別 365 日
        string r1sA = D("b1_r1_srcA"), r1sB = D("b1_r1_srcB"), r1Dst = D("b1_r1_dst");
        F(Path.Combine(r1sA, "a.txt"), "a", oldTime);
        F(Path.Combine(r1sB, "b.txt"), "b", oldTime);
        string r1g10 = Gen(r1Dst, 10, 100);
        string r1g100 = Gen(r1Dst, 100, 100);
        string r1g400 = Gen(r1Dst, 400, 100);

        var mR1 = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = r1sA, Destination = r1Dst, VersionRetentionDays = 7 },
                new BackupTask { Source = r1sB, Destination = r1Dst + Path.DirectorySeparatorChar, VersionRetentionDays = 365 },
            },
        };
        var vR1 = mR1.Validate();
        Check(vR1.Warnings.Any(w => w.Contains("保持期間") && w.Contains("365")),
            $"B1: 個別 7 日 vs 365 日は Validate で最大値 365 日の適用を警告する（warnings={string.Join(" / ", vR1.Warnings)}）");
        var resR1 = mR1.ExecuteAllWithResult();
        Check(resR1.Errors == 0 && Directory.Exists(r1g10) && Directory.Exists(r1g100) && !Directory.Exists(r1g400),
            "B1: 個別 7 日 vs 365 日の共有コピー先では 10 日前・100 日前が残り、400 日前だけ削除される");

        // B1 再現表 2: 同じコピー先で A=継承（30 日）/ B=個別 365 日
        string r2sA = D("b1_r2_srcA"), r2sB = D("b1_r2_srcB"), r2Dst = D("b1_r2_dst");
        F(Path.Combine(r2sA, "a.txt"), "a", oldTime);
        F(Path.Combine(r2sB, "b.txt"), "b", oldTime);
        string r2g10 = Gen(r2Dst, 10, 100);
        string r2g100 = Gen(r2Dst, 100, 100);

        var mR2 = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = r2sA, Destination = r2Dst },
                new BackupTask { Source = r2sB, Destination = r2Dst, VersionRetentionDays = 365 },
            },
        };
        var vR2 = mR2.Validate();
        Check(vR2.Warnings.Any(w => w.Contains("保持期間") && w.Contains("365")),
            $"B1: 継承 30 日 vs 個別 365 日は Validate で警告する（warnings={string.Join(" / ", vR2.Warnings)}）");
        var resR2 = mR2.ExecuteAllWithResult();
        Check(resR2.Errors == 0 && Directory.Exists(r2g10) && Directory.Exists(r2g100),
            "B1: 継承 30 日 vs 個別 365 日の共有コピー先では 10 日前・100 日前の両方が残る");

        // B1 容量上限 1: 同じコピー先で A=上限 1000 B / B=上限なし（800 B 世代 x 2）
        string l1sA = D("b1_l1_srcA"), l1sB = D("b1_l1_srcB"), l1Dst = D("b1_l1_dst");
        F(Path.Combine(l1sA, "a.txt"), "a", oldTime);
        F(Path.Combine(l1sB, "b.txt"), "b", oldTime);
        string l1gOld = Gen(l1Dst, 3, 800);
        string l1gNew = Gen(l1Dst, 1, 800);

        var mL1 = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = l1sA, Destination = l1Dst, MaxVersionBytes = 1000 },
                new BackupTask { Source = l1sB, Destination = l1Dst },
            },
        };
        var vL1 = mL1.Validate();
        Check(vL1.Warnings.Any(w => w.Contains("容量の上限") && w.Contains("上限なし")),
            $"B1: 上限 1000 B vs 上限なしは Validate で上限なしの適用を警告する（warnings={string.Join(" / ", vL1.Warnings)}）");
        var resL1 = mL1.ExecuteAllWithResult();
        Check(resL1.Errors == 0 && Directory.Exists(l1gOld) && Directory.Exists(l1gNew),
            "B1: 上限 1000 B vs 上限なしの共有コピー先では 800 B の世代 2 つがどちらも残る");

        // B1 容量上限 2: 同じコピー先で A=上限 1000 B / B=上限 2000 B（800 B 世代 x 3 = 2400 B）→ 2000 B が使われ、古い 1 件だけ削除され 2 件（1600 B）が残る
        string l2sA = D("b1_l2_srcA"), l2sB = D("b1_l2_srcB"), l2Dst = D("b1_l2_dst");
        F(Path.Combine(l2sA, "a.txt"), "a", oldTime);
        F(Path.Combine(l2sB, "b.txt"), "b", oldTime);
        string l2g3 = Gen(l2Dst, 3, 800);
        string l2g2 = Gen(l2Dst, 2, 800);
        string l2g1 = Gen(l2Dst, 1, 800);

        var mL2 = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = l2sA, Destination = l2Dst, MaxVersionBytes = 1000 },
                new BackupTask { Source = l2sB, Destination = l2Dst, MaxVersionBytes = 2000 },
            },
        };
        var vL2 = mL2.Validate();
        Check(vL2.Warnings.Any(w => w.Contains("容量の上限")),
            $"B1: 上限 1000 B vs 2000 B は Validate で警告する（warnings={string.Join(" / ", vL2.Warnings)}）");
        var resL2 = mL2.ExecuteAllWithResult();
        Check(resL2.Errors == 0 && !Directory.Exists(l2g3) && Directory.Exists(l2g2) && Directory.Exists(l2g1),
            "B1: 上限 1000 B vs 2000 B の共有コピー先では大きい 2000 B が適用され、2 世代（1600 B）が残る");

        // B1 MakeRoomFromVersions: コピー前の空き確保でも共有コピー先の上限（上限なし）を守る
        const long margin = 512L * 1024 * 1024;
        string mrSrcA = D("b1_mr_srcA"), mrSrcB = D("b1_mr_srcB"), mrDst = D("b1_mr_dst");
        F(Path.Combine(mrDst, "a.bin"), new string('1', 600), oldTime);
        F(Path.Combine(mrSrcA, "a.bin"), new string('2', 1000), DateTime.UtcNow);
        F(Path.Combine(mrSrcB, "b.txt"), "b", oldTime);
        F(Path.Combine(mrDst, "b.txt"), "b", oldTime);
        string mrOld = Gen(mrDst, 3, 800);
        string mrNew = Gen(mrDst, 1, 800);

        var mMr = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = mrSrcA, Destination = mrDst, MaxVersionBytes = 1000 },
                new BackupTask { Source = mrSrcB, Destination = mrDst },
            },
            // 1000B 必要だが 500B しか空きがない状態（1000B 上限なら mrOld(800B) を消して空きを作ってしまう）
            FreeSpaceOverride = _ => margin + 500,
        };
        var resMr = mMr.ExecuteAllWithResult();
        Check(resMr.TaskResults[0].Status == "容量不足" && Directory.Exists(mrOld) && Directory.Exists(mrNew),
            "B1: コピー前の MakeRoomFromVersions でも共有コピー先の「上限なし」を守り、古い世代を削除しない");

        // B1 補足: 片方が KeepVersions=false なら競合扱いにならず、KeepVersions=true 側の個別値が効く
        string ncSrcA = D("b1_nc_srcA"), ncSrcB = D("b1_nc_srcB"), ncDst = D("b1_nc_dst");
        F(Path.Combine(ncSrcA, "a.txt"), "a", oldTime);
        F(Path.Combine(ncSrcB, "b.txt"), "b", oldTime);
        string ncOld = Gen(ncDst, 10, 100);
        var mNc = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = ncSrcA, Destination = ncDst, VersionRetentionDays = 7 },
                new BackupTask { Source = ncSrcB, Destination = ncDst, KeepVersions = false },
            },
        };
        var vNc = mNc.Validate();
        Check(!vNc.Warnings.Any(w => w.Contains("保持期間") || w.Contains("容量の上限")),
            "B1: 片方が KeepVersions=false なら世代管理の食い違い警告は出ない");
        var resNc = mNc.ExecuteAllWithResult();
        Check(resNc.Errors == 0 && !Directory.Exists(ncOld),
            "B1: 片方が KeepVersions=false なら KeepVersions=true 側の保持期間（7 日）がそのまま適用される");

        // B1 補足: 365 日側のコピー元が存在せずスキップされても、共有コピー先の 100 日前の世代は守られる
        string skSrcA = D("b1_sk_srcA"), skDst = D("b1_sk_dst");
        F(Path.Combine(skSrcA, "a.txt"), "a", oldTime);
        string sk100 = Gen(skDst, 100, 100);
        var mSk = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = skSrcA, Destination = skDst, VersionRetentionDays = 7 },
                new BackupTask { Source = Path.Combine(_root, "b1_sk_missing_src"), Destination = skDst, VersionRetentionDays = 365 },
            },
        };
        var resSk = mSk.ExecuteAllWithResult();
        Check(resSk.Errors == 0 && Directory.Exists(sk100),
            "B1: 365 日設定のコピー元が未接続でスキップされても、共有コピー先の 100 日前の世代は消されない");

        // N-f: CopyChunk に渡す容量上限も共有コピー先の統一値を使う（上限 100 B 側で 600 B を上書きしても、5000 B 側があるため版が残る）
        string ccSrcA = D("nf_cc_srcA"), ccSrcB = D("nf_cc_srcB"), ccDst = D("nf_cc_dst");
        F(Path.Combine(ccDst, "large.bin"), new string('1', 600), oldTime);
        F(Path.Combine(ccSrcA, "large.bin"), new string('2', 600), DateTime.UtcNow);
        F(Path.Combine(ccSrcB, "other.txt"), "b", oldTime);
        F(Path.Combine(ccDst, "other.txt"), "b", oldTime);
        var mCc = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = ccSrcA, Destination = ccDst, MaxVersionBytes = 100 },
                new BackupTask { Source = ccSrcB, Destination = ccDst, MaxVersionBytes = 5000 },
            },
        };
        var resCc = mCc.ExecuteAllWithResult();
        Check(resCc.Errors == 0 && NewGens(ccDst).Count == 1 && !resCc.TaskResults[0].Message.Contains("前の版を残さずに上書き"),
            "N-f: 共有コピー先で小さい上限側のタスクが上限超えファイルを上書きしても、大きい上限に従って前の版を残す");

        // R1 再現 A: 片方が共有パス（7 日・上限 1000 B）、もう片方が Z:\bk（365 日・上限なし）で Z: の行き先を確かめられない場合
        char z = UnusedDriveLetter();
        string raShare = D("r1_a_share");
        string raDstShare = Path.Combine(raShare, "bk");
        string raSrc1 = D("r1_a_src1"), raSrc2 = D("r1_a_src2");
        F(Path.Combine(raSrc1, "a.txt"), "a", oldTime);
        F(Path.Combine(raSrc2, "b.txt"), "b", oldTime);
        string ra100 = Gen(raDstShare, 100, 800);
        string ra10 = Gen(raDstShare, 10, 800);

        WithMapping(z, raShare, new(), () =>
        {
            var mRa = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = raSrc1, Destination = raDstShare, VersionRetentionDays = 7, MaxVersionBytes = 1000 },
                    new BackupTask { Source = raSrc2, Destination = $@"{z}:\bk", VersionRetentionDays = 365, MaxVersionBytes = 0 },
                },
            };
            var vRa = mRa.Validate();
            Check(vRa.Warnings.Any(w => w.Contains("保持期間") && w.Contains("365")),
                $"R1-A: Z: が未確定でも共有パス側と合わせて Validate で 365 日の適用を警告する（warnings={string.Join(" / ", vRa.Warnings)}）");
            Check(vRa.Warnings.Any(w => w.Contains("容量の上限") && w.Contains("上限なし")),
                $"R1-A: Z: が未確定でも共有パス側と合わせて Validate で上限なしの適用を警告する（warnings={string.Join(" / ", vRa.Warnings)}）");
            BackupManager.ResolveSharedVersionPolicies(mRa.Tasks, mRa.Options, out _, out var raTaskWarnings);
            Check(raTaskWarnings.ContainsKey(0) && raTaskWarnings.ContainsKey(1),
                "R1-A: 編集画面向けのタスク警告が共有パス側・Z: 側の両方に付く");

            var resRa = mRa.ExecuteAllWithResult();
            Check(resRa.TaskResults[0].Status == "完了" && resRa.TaskResults[1].Status == "延期",
                $"R1-A: 共有パス側は完了し Z: 側は延期する（{resRa.TaskResults[0].Status}, {resRa.TaskResults[1].Status}）");
            Check(Directory.Exists(ra100) && Directory.Exists(ra10),
                "R1-A: Z: の行き先を確かめられなくても、100 日前および上限超えの世代が消されない");
        });

        // R1 再現 B: 実行開始時は Z: が未確定だが、前のタスクの実行中に Z: の割り当てが確定した場合
        string rbShare = D("r1_b_share");
        string rbDstShare = Path.Combine(rbShare, "bk");
        string rbSrc1 = D("r1_b_src1"), rbDst1 = D("r1_b_dst1");
        string rbSrc2 = D("r1_b_src2"), rbSrc3 = D("r1_b_src3");
        F(Path.Combine(rbSrc1, "trigger.txt"), "go");
        F(Path.Combine(rbSrc2, "a.txt"), "a", oldTime);
        F(Path.Combine(rbSrc3, "b.txt"), "b", oldTime);
        string rb100 = Gen(rbDstShare, 100, 100);

        WithMapping(z, rbShare, new(), () =>
        {
            bool connectedMidRun = false;
            var mRb = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = rbSrc1, Destination = rbDst1 },
                    new BackupTask { Source = rbSrc2, Destination = $@"{z}:\bk", VersionRetentionDays = 7 },
                    new BackupTask { Source = rbSrc3, Destination = $@"{z}:\bk", VersionRetentionDays = 365 },
                },
                FreeSpaceOverride = dstPath =>
                {
                    // タスク 1 の実行中に Z: が接続されキャッシュが更新された状況を再現
                    if (!connectedMidRun && dstPath.Equals(Path.GetFullPath(rbDst1), StringComparison.OrdinalIgnoreCase))
                    {
                        connectedMidRun = true;
                        NetworkPaths.Source = new FakeMappings().Set(z, new(Connected: rbShare));
                    }
                    return 100L << 30;
                },
            };
            var resRb = mRb.ExecuteAllWithResult();
            Check(connectedMidRun, "R1-B: （前提）タスク 1 の実行中に Z: の割り当てが確定した");
            Check(resRb.Errors == 0 && resRb.TaskResults.All(t => t.Status == "完了"),
                $"R1-B: 3 タスクすべて完了する（errors={resRb.Errors}, statuses={string.Join(",", resRb.TaskResults.Select(t => t.Status))}）");
            Check(Directory.Exists(rb100),
                "R1-B: 実行中に Z: の割り当てが確定しても、警告どおり 365 日が適用され 100 日前の世代が残る");
        });

        // R1 再現 B2: 開始時に未記憶・未接続だった Z: が実行中に接続された場合でも、共有パス側で保護される
        string rb2Share = D("r1_b2_share");
        string rb2DstShare = Path.Combine(rb2Share, "bk");
        string rb2Src1 = D("r1_b2_src1"), rb2Dst1 = D("r1_b2_dst1");
        string rb2Src2 = D("r1_b2_src2"), rb2Src3 = D("r1_b2_src3");
        F(Path.Combine(rb2Src1, "trigger.txt"), "go");
        F(Path.Combine(rb2Src2, "a.txt"), "a", oldTime);
        F(Path.Combine(rb2Src3, "b.txt"), "b", oldTime);
        string rb2_100 = Gen(rb2DstShare, 100, 100);

        WithMapping(z, null, new(), () =>
        {
            bool connectedMidRun = false;
            var mRb2 = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = rb2Src1, Destination = rb2Dst1 },
                    new BackupTask { Source = rb2Src2, Destination = rb2DstShare, VersionRetentionDays = 7 },
                    new BackupTask { Source = rb2Src3, Destination = $@"{z}:\bk", VersionRetentionDays = 365 },
                },
                FreeSpaceOverride = dstPath =>
                {
                    if (!connectedMidRun && dstPath.Equals(Path.GetFullPath(rb2Dst1), StringComparison.OrdinalIgnoreCase))
                    {
                        connectedMidRun = true;
                        NetworkPaths.Source = new FakeMappings().Set(z, new(Connected: rb2Share));
                    }
                    return 100L << 30;
                },
            };
            var resRb2 = mRb2.ExecuteAllWithResult();
            Check(connectedMidRun && resRb2.Errors == 0 && Directory.Exists(rb2_100),
                "R1-B2: 開始時に未接続だった Z: が実行中に接続された場合も、共有パス側の 100 日前の世代が残る");
        });

        // R1 補足（不一致 Mismatch）: Z: の候補が 2 つの共有に分かれるとき、それぞれの共有ごとに正しく判定し無関係な共有同士を混ぜない
        string rmShareA = D("r1_m_shareA"), rmShareB = D("r1_m_shareB");
        string rmDstA = Path.Combine(rmShareA, "bk"), rmDstB = Path.Combine(rmShareB, "bk");
        string rmSrcA = D("r1_m_srcA"), rmSrcZ = D("r1_m_srcZ"), rmSrcB = D("r1_m_srcB");
        F(Path.Combine(rmSrcA, "a.txt"), "a", oldTime);
        F(Path.Combine(rmSrcZ, "z.txt"), "z", oldTime);
        F(Path.Combine(rmSrcB, "b.txt"), "b", oldTime);
        string rmA100 = Gen(rmDstA, 100, 100);
        string rmB100 = Gen(rmDstB, 100, 100);
        string rmB10 = Gen(rmDstB, 10, 100);

        WithMapping(z, rmShareA, new(Persistent: rmShareB), () =>
        {
            var mRm = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = rmSrcA, Destination = rmDstA, VersionRetentionDays = 365 },
                    new BackupTask { Source = rmSrcZ, Destination = $@"{z}:\bk", VersionRetentionDays = 7 },
                    new BackupTask { Source = rmSrcB, Destination = rmDstB, VersionRetentionDays = 14 },
                },
            };
            var vRm = mRm.Validate();
            Check(vRm.Warnings.Any(w => w.Contains("365")) && vRm.Warnings.Any(w => w.Contains("14")),
                $"R1-Mismatch: 各共有ごとの警告（365 日と 14 日）が出る（warnings={string.Join(" / ", vRm.Warnings)}）");
            var resRm = mRm.ExecuteAllWithResult();
            Check(resRm.TaskResults[0].Status == "完了" && resRm.TaskResults[1].Status == "延期" && resRm.TaskResults[2].Status == "完了",
                "R1-Mismatch: 共有 A・B は完了し Z: は延期する");
            Check(Directory.Exists(rmA100) && !Directory.Exists(rmB100) && Directory.Exists(rmB10),
                "R1-Mismatch: 共有 A は 365 日、共有 B は 14 日が独立して適用される");
        });

        // R1 補足（不一致 Mismatch・逆向き）: Z: 側が 365 日で共有 A（7 日）・共有 B（14 日）の両方が候補のとき、両方の 100 日前世代を守る
        string rm2ShareA = D("r1_m2_shareA"), rm2ShareB = D("r1_m2_shareB");
        string rm2DstA = Path.Combine(rm2ShareA, "bk"), rm2DstB = Path.Combine(rm2ShareB, "bk");
        string rm2SrcA = D("r1_m2_srcA"), rm2SrcZ = D("r1_m2_srcZ"), rm2SrcB = D("r1_m2_srcB");
        F(Path.Combine(rm2SrcA, "a.txt"), "a", oldTime);
        F(Path.Combine(rm2SrcZ, "z.txt"), "z", oldTime);
        F(Path.Combine(rm2SrcB, "b.txt"), "b", oldTime);
        string rm2A100 = Gen(rm2DstA, 100, 100);
        string rm2B100 = Gen(rm2DstB, 100, 100);

        WithMapping(z, rm2ShareA, new(Persistent: rm2ShareB), () =>
        {
            var mRm2 = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = rm2SrcA, Destination = rm2DstA, VersionRetentionDays = 7 },
                    new BackupTask { Source = rm2SrcZ, Destination = $@"{z}:\bk", VersionRetentionDays = 365 },
                    new BackupTask { Source = rm2SrcB, Destination = rm2DstB, VersionRetentionDays = 14 },
                },
            };
            BackupManager.ResolveSharedVersionPolicies(mRm2.Tasks, mRm2.Options, out var rm2Conflicts, out var rm2TaskWarns);
            Check(rm2Conflicts.Count == 2 && rm2TaskWarns.ContainsKey(0) && rm2TaskWarns.ContainsKey(1) && rm2TaskWarns.ContainsKey(2) &&
                  rm2TaskWarns[1].Contains('\n'),
                "R1-Mismatch-Protect: 候補が 2 つある Z: のタスク警告に両共有の警告が含まれる");
            var resRm2 = mRm2.ExecuteAllWithResult();
            Check(Directory.Exists(rm2A100) && Directory.Exists(rm2B100),
                "R1-Mismatch-Protect: Z: が 365 日のとき、候補となりうる共有 A・共有 B の両方で 100 日前の世代が守られる");
        });

        // N-d: 通常の版保存では HasAttentionNotice は立たず、上限超え上書きでは立つ
        string ndSrc1 = D("nd_ok_src"), ndDst1 = D("nd_ok_dst");
        F(Path.Combine(ndDst1, "normal.txt"), "old", oldTime);
        F(Path.Combine(ndSrc1, "normal.txt"), "new", DateTime.UtcNow);
        string ndSrc2 = D("nd_warn_src"), ndDst2 = D("nd_warn_dst");
        F(Path.Combine(ndDst2, "big.bin"), new string('1', 1500), oldTime);
        F(Path.Combine(ndSrc2, "big.bin"), new string('2', 1500), DateTime.UtcNow);
        var mNd = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks =
            {
                new BackupTask { Source = ndSrc1, Destination = ndDst1 },
                new BackupTask { Source = ndSrc2, Destination = ndDst2, MaxVersionBytes = 1000 },
            },
        };
        var resNd = mNd.ExecuteAllWithResult();
        Check(!string.IsNullOrEmpty(resNd.TaskResults[0].Message) && !resNd.TaskResults[0].HasAttentionNotice,
            "N-d: 通常の前の版保存のメッセージだけでは HasAttentionNotice を立てない");
        Check(resNd.TaskResults[1].HasAttentionNotice,
            "N-d: 上限超えで前の版を残さなかった場合は HasAttentionNotice を立てる");

        // NB-1-A / NB-1-B / NB-1-C: 実行中に Z: を別共有へ付け替え / 外付けドライブに転用 / 未確定から別共有へ接続しても、
        // 開始時の警告どおり最も残す側の保持期間・容量上限で世代を守る
        static string ReadNewLogText(string logPath, long startOffset)
        {
            if (!File.Exists(logPath)) return "";
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (startOffset < 0 || startOffset > fs.Length) startOffset = 0;
            fs.Seek(startOffset, SeekOrigin.Begin);
            using var sr = new StreamReader(fs);
            return sr.ReadToEnd();
        }

        void RunNb1MidRunChange(
            string tag,
            string? initialRemembered,
            DriveMappingEvidence initialEvidence,
            DriveMappingEvidence midRunEvidence,
            string expectedZStatus)
        {
            string share = D($"nb1_{tag}_share");
            string dstShare = Path.Combine(share, "bk");
            string src1 = D($"nb1_{tag}_src1"), dst1 = D($"nb1_{tag}_dst1");
            string src2 = D($"nb1_{tag}_src2"), src3 = D($"nb1_{tag}_src3");
            F(Path.Combine(src1, "trigger.txt"), "go");
            F(Path.Combine(src2, "a.txt"), "a", oldTime);
            F(Path.Combine(src3, "b.txt"), "b", oldTime);
            string gen100 = Gen(dstShare, 100, 800);
            string gen10 = Gen(dstShare, 10, 800);

            WithMapping(z, initialRemembered, initialEvidence, () =>
            {
                string logPath = Logger.GetLogPath();
                long logOffset = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
                bool changedMidRun = false;
                var mgr = new BackupManager
                {
                    Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                    Tasks =
                    {
                        new BackupTask { Source = src1, Destination = dst1 },
                        new BackupTask { Source = src2, Destination = dstShare, VersionRetentionDays = 7, MaxVersionBytes = 1000 },
                        new BackupTask { Source = src3, Destination = $@"{z}:\bk", VersionRetentionDays = 365, MaxVersionBytes = 0 },
                    },
                    FreeSpaceOverride = dstPath =>
                    {
                        if (!changedMidRun && dstPath.Equals(Path.GetFullPath(dst1), StringComparison.OrdinalIgnoreCase))
                        {
                            changedMidRun = true;
                            NetworkPaths.Source = new FakeMappings().Set(z, midRunEvidence);
                        }
                        return 100L << 30;
                    },
                };
                var res = mgr.ExecuteAllWithResult();
                string newLog = ReadNewLogText(logPath, logOffset);
                Check(changedMidRun, $"NB-1({tag}): （前提）タスク 1 の実行中に Z: の割り当てが変化した");
                Check(newLog.Contains("365 日を適用") && newLog.Contains("上限なしを適用"),
                    $"NB-1({tag}): 開始時の警告ログに 365 日・上限なしの適用が記録される");
                Check(res.TaskResults[1].Status == "完了" && res.TaskResults[2].Status == expectedZStatus,
                    $"NB-1({tag}): 共有パス側は完了し Z: 側は期待どおり（{res.TaskResults[1].Status}, {res.TaskResults[2].Status}）");
                Check(Directory.Exists(gen100) && Directory.Exists(gen10),
                    $"NB-1({tag}): 実行中に Z: の行き先が変わっても警告どおり 365 日・上限なしが適用され、100 日前・上限超え世代が残る");
            });
        }

        RunNb1MidRunChange(
            "rebind_other",
            initialRemembered: null,
            initialEvidence: new(Connected: D("nb1_rebind_other_share")),
            midRunEvidence: new(Connected: D("nb1_other_a")),
            expectedZStatus: "完了");
        RunNb1MidRunChange(
            "external_drive",
            initialRemembered: null,
            initialEvidence: new(Connected: D("nb1_external_drive_share")),
            midRunEvidence: new(InUse: true),
            expectedZStatus: "延期");
        RunNb1MidRunChange(
            "unconfirmed_to_other",
            initialRemembered: D("nb1_unconfirmed_to_other_share"),
            initialEvidence: new(),
            midRunEvidence: new(Connected: D("nb1_other_c")),
            expectedZStatus: "完了");

        // NB-2 後半（＋NB-5 実行時新規警告）: 開始時に未記憶・未接続の Z: が 1 件目のコピー中に接続された場合、
        // 整理直前の再集計（キャッシュ更新込み）で 365 日・上限なしを適用し、警告をログに記録する
        string nb2Share = D("nb2_midcopy_share");
        string nb2DstShare = Path.Combine(nb2Share, "bk");
        string nb2Src1 = D("nb2_midcopy_src1"), nb2Src2 = D("nb2_midcopy_src2");
        F(Path.Combine(nb2Src1, "a.txt"), "a", oldTime);
        F(Path.Combine(nb2Src2, "b.txt"), "b", oldTime);
        string nb2Gen100 = Gen(nb2DstShare, 100, 800);
        string nb2Gen10 = Gen(nb2DstShare, 10, 800);

        WithMapping(z, null, new(), () =>
        {
            var dynamicMappings = new FakeMappings().Set(z, new());
            NetworkPaths.Source = dynamicMappings;
            string logPath = Logger.GetLogPath();
            long logOffset = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
            bool connectedDuringCopy = false;

            var mNb2 = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = nb2Src1, Destination = nb2DstShare, VersionRetentionDays = 7, MaxVersionBytes = 1000 },
                    new BackupTask { Source = nb2Src2, Destination = $@"{z}:\bk", VersionRetentionDays = 365, MaxVersionBytes = 0 },
                },
                FreeSpaceOverride = dstPath =>
                {
                    // 1 件目のコピー中に Z: が接続される（Source 再代入なしでキャッシュ越しの再集計も検証）
                    if (!connectedDuringCopy && dstPath.Equals(Path.GetFullPath(nb2DstShare), StringComparison.OrdinalIgnoreCase))
                    {
                        connectedDuringCopy = true;
                        dynamicMappings.Set(z, new(Connected: nb2Share));
                    }
                    return 100L << 30;
                },
            };
            var resNb2 = mNb2.ExecuteAllWithResult();
            string newLog = ReadNewLogText(logPath, logOffset);
            Check(connectedDuringCopy && resNb2.Errors == 0 && resNb2.TaskResults.All(t => t.Status == "完了"),
                $"NB-2 後半: 1 件目のコピー中に Z: が接続され両タスク完了する（errors={resNb2.Errors}）");
            Check(Directory.Exists(nb2Gen100) && Directory.Exists(nb2Gen10),
                "NB-2 後半: コピー中に Z: が接続された場合、整理直前の再集計で 100 日前および上限超えの世代が残る");
            Check(newLog.Contains("365 日を適用") && newLog.Contains("上限なしを適用"),
                "NB-5/NB-2 後半: 実行中に新しく判明した共有の食い違い警告がログに記録される");
        });

        // 残しすぎ防止の確認: 単体設定・別フォルダ・世代管理オフ・付け替え後の次回実行では期待どおり 7 日で整理される
        string nrSingleSrc = D("nr_single_src"), nrSingleDst = D("nr_single_dst");
        F(Path.Combine(nrSingleSrc, "a.txt"), "a", oldTime);
        string nrSingle100 = Gen(nrSingleDst, 100, 100);
        string nrSingle3 = Gen(nrSingleDst, 3, 100);
        var mNrSingle = new BackupManager
        {
            Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
            Tasks = { new BackupTask { Source = nrSingleSrc, Destination = nrSingleDst, VersionRetentionDays = 7 } },
        };
        var resNrSingle = mNrSingle.ExecuteAllWithResult();
        Check(resNrSingle.Errors == 0 && !Directory.Exists(nrSingle100) && Directory.Exists(nrSingle3),
            "残しすぎ防止: 単体設定（7 日）では 100 日前が削除され 3 日前が残る");

        string nrShare = D("nr_share"), nrOtherShare = D("nr_other_share");
        string nrDiffDst1 = Path.Combine(nrShare, "bk1");
        string nrDiffSrc1 = D("nr_diff_src1"), nrDiffSrc2 = D("nr_diff_src2");
        F(Path.Combine(nrDiffSrc1, "a.txt"), "a", oldTime);
        F(Path.Combine(nrDiffSrc2, "b.txt"), "b", oldTime);
        string nrDiff100 = Gen(nrDiffDst1, 100, 100);
        WithMapping(z, nrShare, new(Connected: nrShare), () =>
        {
            var mNrDiff = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = nrDiffSrc1, Destination = nrDiffDst1, VersionRetentionDays = 7 },
                    new BackupTask { Source = nrDiffSrc2, Destination = $@"{z}:\bk2", VersionRetentionDays = 365 },
                },
            };
            var resNrDiff = mNrDiff.ExecuteAllWithResult();
            Check(resNrDiff.Errors == 0 && !Directory.Exists(nrDiff100),
                "残しすぎ防止: 別フォルダ（bk1 と Z:\\bk2）では bk1 の 100 日前が 7 日設定どおり削除される");
        });

        string nrOffDst = Path.Combine(nrShare, "bk_off");
        string nrOffSrc1 = D("nr_off_src1"), nrOffSrc2 = D("nr_off_src2");
        F(Path.Combine(nrOffSrc1, "a.txt"), "a", oldTime);
        F(Path.Combine(nrOffSrc2, "b.txt"), "b", oldTime);
        string nrOff100 = Gen(nrOffDst, 100, 100);
        WithMapping(z, nrShare, new(Connected: nrShare), () =>
        {
            var mNrOff = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = nrOffSrc1, Destination = nrOffDst, VersionRetentionDays = 7 },
                    new BackupTask { Source = nrOffSrc2, Destination = $@"{z}:\bk_off", KeepVersions = false, VersionRetentionDays = 365 },
                },
            };
            var resNrOff = mNrOff.ExecuteAllWithResult();
            Check(resNrOff.Errors == 0 && !Directory.Exists(nrOff100),
                "残しすぎ防止: Z: 側の世代管理がオフなら共有パス側の 100 日前は 7 日設定どおり削除される");
        });

        string nrNextDst = Path.Combine(nrShare, "bk_next");
        string nrNextSrc1 = D("nr_next_src1"), nrNextSrc2 = D("nr_next_src2");
        F(Path.Combine(nrNextSrc1, "a.txt"), "a", oldTime);
        F(Path.Combine(nrNextSrc2, "b.txt"), "b", oldTime);
        string nrNext100 = Gen(nrNextDst, 100, 100);
        WithMapping(z, nrShare, new(Connected: nrOtherShare), () =>
        {
            var mNrNext = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, MaxVersionBytes = 0, UseShadowCopy = false },
                Tasks =
                {
                    new BackupTask { Source = nrNextSrc1, Destination = nrNextDst, VersionRetentionDays = 7 },
                    new BackupTask { Source = nrNextSrc2, Destination = $@"{z}:\bk_next", VersionRetentionDays = 365 },
                },
            };
            var resNrNext = mNrNext.ExecuteAllWithResult();
            Check(resNrNext.Errors == 0 && !Directory.Exists(nrNext100),
                "残しすぎ防止: 開始時から別共有へ付け替え済みの次回実行では、元の共有の 100 日前は 7 日設定どおり削除される");
        });

        // NB-5 補強: 未確定ドライブ文字と候補 UNC の両方に同じ設定の組が属するとき、重複警告を 1 件にまとめる
        string dupShare = D("nb5_dup_share");
        WithMapping(z, dupShare, new(), () =>
        {
            var dupTasks = new List<BackupTask>
            {
                new() { Source = D("nb5_dup_s1"), Destination = $@"{z}:\bk", VersionRetentionDays = 7 },
                new() { Source = D("nb5_dup_s2"), Destination = $@"{z}:\bk", VersionRetentionDays = 365 },
            };
            BackupManager.ResolveSharedVersionPolicies(dupTasks, new BackupOptions { KeepVersions = true }, out var dupConflicts, out var dupTaskWarns);
            Check(dupConflicts.Count == 1 && dupTaskWarns.Count == 2 && !dupTaskWarns[0].Contains('\n'),
                $"NB-5: 未確定 Z: と候補 UNC で同じ設定の組が重複するとき警告を 1 件にまとめる（count={dupConflicts.Count}）");
        });

        // NB-5 補強: 読み取れないフォルダをスキップした場合は HasAttentionNotice を立てる
        string urSrc = D("nb5_ur_src"), urDst = D("nb5_ur_dst");
        F(Path.Combine(urSrc, "ok.txt"), "ok");
        string urLocked = Path.Combine(urSrc, "locked");
        F(Path.Combine(urLocked, "inner.txt"), "inner");
        AddDeny(urLocked, FileSystemRights.ListDirectory);
        try
        {
            var mUr = new BackupManager
            {
                Options = new BackupOptions { KeepVersions = false, UseShadowCopy = false },
                Tasks = { new BackupTask { Source = urSrc, Destination = urDst } },
            };
            var resUr = mUr.ExecuteAllWithResult();
            Check(resUr.Errors == 0 && resUr.TaskResults[0].HasAttentionNotice &&
                  resUr.TaskResults[0].Message.Contains("読み取れないフォルダ 1 件"),
                "NB-5: 読み取れないフォルダをスキップした場合はエラー 0 件のまま HasAttentionNotice を立てる");
        }
        finally
        {
            RemoveDeny(urLocked, FileSystemRights.ListDirectory);
        }
    }

    private static void PostBackupPowerDecision()
    {
        static BackupResult MakeResult(
            bool cancelled = false,
            int errors = 0,
            string trigger = "manual",
            params (string Status, int Errors)[] tasks)
        {
            var r = new BackupResult { Cancelled = cancelled, Errors = errors, Trigger = trigger };
            foreach (var (status, err) in tasks)
                r.TaskResults.Add(new TaskResult { Source = @"C:\s", Destination = @"D:\d", Status = status, Errors = err });
            return r;
        }

        var okSingle = MakeResult(tasks: ("完了", 0));
        var okMulti = MakeResult(tasks: new[] { ("完了", 0), ("完了", 0) });

        // 1. 選択肢「何もしない」は成功しても実行しない
        var dNone = PostBackupPower.Evaluate(PostBackupAction.None, okSingle);
        Check(!dNone.ShouldExecute && dNone.Action == PostBackupAction.None && dNone.SkipReason == null,
            "選択肢が「何もしない」なら実行しない");

        // 2. 成功完了時はスリープ／シャットダウンを許可する
        var dSleep = PostBackupPower.Evaluate(PostBackupAction.Sleep, okMulti);
        Check(dSleep.ShouldExecute && dSleep.Action == PostBackupAction.Sleep && dSleep.SkipReason == null,
            "全設定がエラーなしで完了すればスリープを許可する");
        var dShutdown = PostBackupPower.Evaluate(PostBackupAction.Shutdown, okSingle);
        Check(dShutdown.ShouldExecute && dShutdown.Action == PostBackupAction.Shutdown && dShutdown.SkipReason == null,
            "全設定がエラーなしで完了すればシャットダウンを許可する");

        // 3. プレビュー・例外・null・自動実行・中止・エラー・一部失敗・設定 0 件はすべて実行しない
        foreach (var action in new[] { PostBackupAction.Sleep, PostBackupAction.Shutdown })
        {
            Check(!PostBackupPower.Evaluate(action, okSingle, dryRun: true).ShouldExecute,
                $"プレビュー実行では {action} を実行しない");
            Check(!PostBackupPower.Evaluate(action, okSingle, exceptionOccurred: true).ShouldExecute,
                $"例外発生時は {action} を実行しない");
            Check(!PostBackupPower.Evaluate(action, null).ShouldExecute,
                $"結果が null のときは {action} を実行しない");
            Check(!PostBackupPower.Evaluate(action, MakeResult(trigger: "auto", tasks: ("完了", 0))).ShouldExecute,
                $"自動実行では {action} を実行しない");
            Check(!PostBackupPower.Evaluate(action, MakeResult(cancelled: true, tasks: ("中止", 0))).ShouldExecute,
                $"中止時は {action} を実行しない");
            Check(!PostBackupPower.Evaluate(action, MakeResult(errors: 1, tasks: ("完了", 0))).ShouldExecute,
                $"結果エラー件数 > 0 のときは {action} を実行しない");
            Check(!PostBackupPower.Evaluate(action, MakeResult(errors: 0, tasks: ("完了", 1))).ShouldExecute,
                $"タスク単位エラー件数 > 0 のときは {action} を実行しない");
            Check(!PostBackupPower.Evaluate(action, MakeResult()).ShouldExecute,
                $"実行された設定が 0 件のときは {action} を実行しない");

            foreach (string badStatus in new[] { "完了（エラーあり）", "エラー", "延期", "容量不足", "スキップ", "中止", "" })
            {
                var partial = MakeResult(tasks: new[] { ("完了", 0), (badStatus, 0) });
                var dec = PostBackupPower.Evaluate(action, partial);
                Check(!dec.ShouldExecute && !string.IsNullOrEmpty(dec.SkipReason),
                    $"一部失敗（{badStatus}）時は {action} を実行しない");
            }
        }

        // 4. テスト用の差し替えプラットフォームで、判定に応じた呼び出しだけが行われることを検証（実機のスリープ/シャットダウンは発火しない）
        var platform = new FakePowerPlatform();
        Check(!PostBackupPower.Execute(dNone, platform) && platform.SleepCalls == 0 && platform.ShutdownCalls == 0,
            "None では電源操作を呼ばない");
        Check(!PostBackupPower.Execute(PostBackupPower.Evaluate(PostBackupAction.Shutdown, MakeResult(cancelled: true, tasks: ("中止", 0))), platform) &&
              platform.SleepCalls == 0 && platform.ShutdownCalls == 0,
            "中止判定では電源操作を呼ばない");
        Check(PostBackupPower.Execute(dSleep, platform) && platform.SleepCalls == 1 && platform.ShutdownCalls == 0,
            "Sleep 許可時だけ Sleep を 1 回呼ぶ");
        Check(PostBackupPower.Execute(dShutdown, platform) && platform.SleepCalls == 1 && platform.ShutdownCalls == 1,
            "Shutdown 許可時だけ Shutdown を 1 回呼ぶ");

        // 4b. N1: 実行直前の排他・ビジー再確認（RunLock が他で取られている場合は見送る）
        var idlePlatform = new FakePowerPlatform();
        using (var held = RunLock.TryAcquire())
        {
            Check(held.Acquired, "（準備）RunLock を取得できる");
            bool ranWhileLocked = PostBackupPower.ExecuteIfIdle(dShutdown, idlePlatform, () =>
            {
                using var retry = RunLock.TryAcquire();
                return retry.Acquired;
            });
            Check(!ranWhileLocked && idlePlatform.ShutdownCalls == 0,
                "N1: RunLock 取得中（別バックアップ実行中）は電源操作を見送る");
        }
        bool ranWhenBusyFlag = PostBackupPower.ExecuteIfIdle(dSleep, idlePlatform, () => false);
        Check(!ranWhenBusyFlag && idlePlatform.SleepCalls == 0,
            "N1: IsBusy 相当（canExecuteNow=false）のときは電源操作を見送る");
        bool ranWhenIdle = PostBackupPower.ExecuteIfIdle(dSleep, idlePlatform, () =>
        {
            using var retry = RunLock.TryAcquire();
            return retry.Acquired;
        });
        Check(ranWhenIdle && idlePlatform.SleepCalls == 1,
            "N1: RunLock を再取得できアイドル状態なら電源操作を実行する");

        // 5. 英語表示でもスキップ理由や B1 の警告文が英語になる
        L.Set(english: true);
        try
        {
            var enCancel = PostBackupPower.Evaluate(PostBackupAction.Sleep, MakeResult(cancelled: true, tasks: ("中止", 0)));
            Check(enCancel.SkipReason != null && enCancel.SkipReason.Contains("cancelled"),
                $"英語表示でスキップ理由が英語になる（{enCancel.SkipReason}）");

            string enDst = D("b1_en_dst");
            var enTasks = new List<BackupTask>
            {
                new() { Source = D("b1_en_s1"), Destination = enDst, VersionRetentionDays = 7, MaxVersionBytes = 1000 },
                new() { Source = D("b1_en_s2"), Destination = enDst, VersionRetentionDays = 365, MaxVersionBytes = 0 },
            };
            BackupManager.ResolveSharedVersionPolicies(enTasks, new BackupOptions { KeepVersions = true }, out var enConflicts, out _);
            Check(enConflicts.Count == 2 && enConflicts[0].Contains("365 days") && enConflicts[1].Contains("no limit"),
                $"英語表示で共有コピー先の世代警告が英語になる（{string.Join(" / ", enConflicts)}）");
        }
        finally
        {
            L.Set(english: false);
        }
    }
}
