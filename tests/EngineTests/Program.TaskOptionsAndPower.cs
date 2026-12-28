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
        mOv.ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(ovDst, "a.txt")) && File.Exists(Path.Combine(ovDst, "b.txt")),
            "競合時は個別ミラーオンでも他設定のファイルを削除しない");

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

        // 5. 英語表示でもスキップ理由が英語になる
        L.Set(english: true);
        try
        {
            var enCancel = PostBackupPower.Evaluate(PostBackupAction.Sleep, MakeResult(cancelled: true, tasks: ("中止", 0)));
            Check(enCancel.SkipReason != null && enCancel.SkipReason.Contains("cancelled"),
                $"英語表示でスキップ理由が英語になる（{enCancel.SkipReason}）");
        }
        finally
        {
            L.Set(english: false);
        }
    }
}
