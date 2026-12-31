using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using FilesBackup.Models;
using FilesBackup.Services;
using BootTrigger = Microsoft.Win32.TaskScheduler.BootTrigger;
using DailyTrigger = Microsoft.Win32.TaskScheduler.DailyTrigger;
using LogonTrigger = Microsoft.Win32.TaskScheduler.LogonTrigger;
using TaskLogonType = Microsoft.Win32.TaskScheduler.TaskLogonType;
using TaskRunLevel = Microsoft.Win32.TaskScheduler.TaskRunLevel;
using TaskService = Microsoft.Win32.TaskScheduler.TaskService;

namespace EngineTests;

internal static partial class Program
{
    private static int _failures;
    private static string _root = "";

    private static int Main()
    {
        _root = Path.Combine(Path.GetTempPath(), "fbtest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);

        // 文言は日本語で確かめる（英語の Windows の CI でも同じ）
        L.Set(english: false);

        // 実際の %LocalAppData%\FilesBackup を汚さないよう、テスト用フォルダを使う（AppPaths を触る前に設定する）
        Environment.SetEnvironmentVariable("FILESBACKUP_DATA_DIR", Path.Combine(_root, "appdata"));

        var tests = new (string Name, Action Body)[]
        {
            ("基本コピーと差分", BasicAndIncremental),
            ("存在しないコピー元はスキップして続行", MissingSourceContinues),
            ("コピー先がコピー元の配下なら実行しない", DestinationInsideSource),
            ("ジャンクションは既定で辿らない", JunctionsNotFollowed),
            ("除外（パス・拡張子・パターン・フォルダ名・旧形式）", IgnoreRules),
            ("隠し/システムのスキップ（ルートは対象外）", HiddenSystemSkip),
            ("ミラー：不要ファイル削除と保護", MirrorDeletesAndProtects),
            ("ミラー：コピー先が重なる設定には適用しない", MirrorBlockedOnOverlap),
            ("ミラー：コピー元が空なら削除しない", MirrorEmptySourceSafety),
            ("プレビューはコピーも履歴記録もしない", DryRun),
            ("一時停止と再開", PauseResume),
            ("中止", Cancel),
            ("ハッシュ比較", HashCompare),
            ("時刻の許容誤差", TimestampTolerance),
            ("強制除外（pagefile.sys など）", ForcedExcludes),
            ("空き容量の判定", FreeSpaceCheck),
            ("事前チェック", Validation),
            ("設定：旧形式の除外を分類・インポート/エクスポート", ConfigStoreRoundTrip),
            ("設定：旧保存先からの移行", Migration),
            ("設定：Store 版の引き継ぎ・管理者運用モードの切り替え", AppPathsMigration),
            ("スケジュール：取りこぼし判定", MissedRunDetection),
            ("履歴：記録とエラー数の上限", History),
            ("同時実行ロック", RunLockWorks),
            ("並列数の自動決定・使えない名前の分類・進捗の予定量", AutoParallelAndClassification),
            ("アプリ設定の保存", AppSettingsRoundTrip),
            ("言語の決定（L.Init）", LanguageInit),
            ("Store 用の画像の大きさ", StoreImageSizes),
            ("世代管理：上書き・ミラー削除の前の版を残す", VersionsKept),
            ("名前の変換：NAS で使えない名前", SafeNames),
            ("接続できないコピー先は延期", UnreachableDestinationPostponed),
            ("ネットワークドライブの読み替え", NetworkDriveResolve),
            ("オンラインのみのファイルの判定・コピー後の確認", OnlineOnlyAndVerify),
            ("サイズ不一致のコピー・循環リンク防止・失敗時復元・中止時集計", EngineSafetyFixes),
            ("スケジュール開始境界・ネットワークドライブ記憶の整理", SchedulerAndNetworkFixes),
            ("複合拡張子の除外・名前変換の衝突回避と件数カウント", IgnoreAndSafeNamesFixes),
            ("速さの上限・定期検証・使用中のファイル", SpeedScrubAndLocked),
            ("暗号化アーカイブ", EncryptedArchive),
            ("設定の保存でアーカイブ指定・実行時刻が消えない（#21）", TaskSaveKeepsAllFields),
            ("管理者運用モードの切り替えでパスワードを暗号化し直す（#29）", MachineModeSecretsMigration),
            ("失敗の通知の判定", Alerts),
            ("失敗の通知：失敗後の停止・メールの再送・状態保存・排他", AlertStaleAndDelivery),
            ("メール設定の検証（ポート 465・送信元・宛先・パスワード）", EmailValidation),
            ("#51 SMTP の暗号化方式と、最初から TLS で接続する送信（ポート 465）", SmtpImplicitTls),
            ("自動実行：終了コードと起動時の例外の記録", AutoRunExitCodeAndFailureRecord),
            ("スケジュール：サインイン時・解除・別ユーザー", SchedulerLogonUnregisterAndOwner),
            ("スケジュール：ユーザーごとのタスク名と旧タスクの移行（#52）", SchedulerPerUserTaskNameAndMigration),
            ("復元", Restore),
            ("復元：パスの書き方の混在・失敗時の巻き戻し・退避の上書き・リンク", RestoreSafety),
            ("復元：読み込んだ設定と今の設定の照合", RestoreTargetGuard),
            ("英語の対応表", EnglishStrings),
            ("ミラー：ドライブ直下のシステムフォルダだけなら空とみなす", MirrorEmptyDriveRoot),
            ("ミラー：読めないフォルダの中は削除しない", MirrorUnreadableDir),
            ("世代管理：和暦でも版の日時を西暦で付ける", VersionStampCalendar),
            ("世代管理：旧形式の世代フォルダを判定し、復元に含め安全に扱う（#54）", LegacyVersionFolders),
            ("世代管理：容量の上限の判定（#62）", VersionLimitPlan),
            ("世代管理：容量の上限で古い世代から削除（#62）", VersionLimitPrunes),
            ("世代管理：上限より大きいファイル（#62）", VersionLimitHugeFile),
            ("世代管理：消せない・読めない世代（#62）", VersionLimitUndeletable),
            ("世代管理：空き不足のときの整理と事前の警告（#62）", VersionLimitFreeSpace),
            ("世代管理：隠し属性を付けられなくても古い版を整理する", PruneWhenHiddenFails),
            ("コピー失敗・中止で既存のバックアップを壊さない", CopyFailureKeepsExisting),
            ("前の版を上書きしない", VersionNotOverwritten),
            ("隠し・システム属性のファイルの上書き", HiddenDestinationOverwrite),
            ("速さの上限つきコピーの属性", LimiterAttributes),
            ("名前付きミューテックスを同じユーザーで開き直せる", SharedMutexReopen),
            ("同時実行ロック：同じスレッドからの確認", RunLockSameThread),
            ("#56 以前の版と共通の名前（ロック・ミューテックス・パイプ）", LegacyNamesPinned),
            ("#56 新旧の名前のロック：相互排他と解放", SharedLockExcludesOldVersions),
            ("#56 新旧の名前のロック：以前の版が先に作った場合", SharedLockWhenOldVersionCreatedFirst),
            ("#56 新旧の名前のロック：取得順序・待ち時間・異常終了", SharedLockOrderAndTimeout),
            ("#56 新旧の名前のロック：混在して競合してもデッドロックしない", SharedLockMixedContention),
            ("#56 同時実行ロック：以前の版と重ならない", RunLockExcludesOldVersions),
            ("#56 履歴：以前の版が使用中は待ち、空かなければ書かない", HistoryWaitsForOldVersions),
            ("#56 ウィンドウの呼び出し：以前の版のパイプとも通じる", ShowPipeAcrossVersions),
            ("履歴：読めないときに過去の履歴を消さない", HistoryNotWiped),
            ("履歴：管理者運用モードで作り直しても標準ユーザーの書き込み許可を保つ", HistoryKeepsUsersAccess),
            ("履歴：上書きできない壊れた履歴の控えを実行のたびに増やさない", HistoryCorruptAsideNotPiledUp),
            ("履歴：書き込みの途中で失敗しても壊れた履歴の控えを消さない（#46）", HistoryCorruptAsideKeptOnPartialWrite),
            ("#25 クラウドのフォルダ・ファイルはリンクとして除外しない", CloudPlaceholdersAreNotLinks),
            ("#26 暗号化アーカイブの例外・名前の衝突・保存先・エラー集計", ArchiveRobustness),
            ("#33 差分判定・速さの上限・型の入れ替わり・除外・インポート検証", EngineEdgeCases),
            ("#49 覚えた割り当ての判定（一致・不一致・未割り当て・転用）", StaleMappingDecision),
            ("#49 覚えた割り当ての読み替え", StaleMappingResolve),
            ("#49 古い割り当ての共有に書かない・消さない", StaleMappingBackup),
            ("#34 テーマ・言語の切り替え前に未保存の入力を確認する", UnsavedInputGuardConfirm),
            ("#50 再起動：起動方法の選択と引数", RestartRoutes),
            ("#50 再起動：標準権限に戻せないときの切り替え", RestartFallbacks),
            ("#50 再起動：子プロセスからの合図", RestartAckSignal),
            ("Store 版：昇格が前提の機能の判定", StoreEditionFeatures),
            ("Store 版：マニフェストの capability", StoreManifestCapabilities),
            ("Store 版：タスクの権限", StoreScheduleRunLevel),
            ("Store 版：最高特権の設定の移行（null・true）", StoreScheduleMigration),
            ("Store 版：使用中のファイル", StoreLockedFiles),
            ("Store 版：管理者運用モードが有効な環境", StoreLeavesMachineMode),
            ("Store 版：共有設定には保存しない", StoreSharedConfigReadOnly),
            ("以前の版のタスク：別の実行ファイルなら残ることを警告する", LegacyTaskOfOtherExecutable),
            ("#74 設定ごとの個別オプション：継承・上書き・部分上書きの解決", TaskOptionsResolution),
            ("#74 設定ごとの個別オプション：旧設定 JSON 互換と保存往復", TaskOptionsJsonCompatibility),
            ("#74 設定ごとの個別オプション：バックアップ実行への反映と安全策", TaskOptionsEngineExecution),
            ("#74 設定ごとの個別オプション：共有コピー先の世代保持・容量上限（B1 回帰）", TaskOptionsSharedDestinationVersions),
            ("#74 完了後の電源操作：実行可否判定と安全策", PostBackupPowerDecision),
            ("#70 設定の有効/無効：旧 JSON 互換・絞り込み・インデックス追従", TaskEnabledLegacyJsonAndSelection),
            ("#70 無効な設定の全体実行・事前チェック・自動実行スキップ", TaskDisabledSkippedInFullAndAutoRun),
            ("#70 単体実行・単体プレビューとミラー保護", TaskSingleExecutionAndPreview),
            ("#76 単体実行・全設定無効の通知/取りこぼし/履歴状態/アーカイブ条件", TaskAlertsMissedRunHistoryAndArchive),
            ("#75 ドラッグ＆ドロップの受け付け判定（フォルダ・ファイル・存在しないパス）", DropPathAcceptancePolicy),
            ("#75 コピー先の空き容量・総容量の非同期取得・タイムアウト・整形", DestinationSpaceProbeAndFormat),
            ("実行中進捗の共有と中止要求", BackupStatusSharingAndCancel),
            ("進捗通知のタスク番号とフェーズ", ProgressTaskIndexAndErrors),
            ("コピー先のアクセス拒否の分類と案内", DestinationAccessDeniedClassificationAndHint),
            ("#73 履歴詳細・結果：該当日ログのパス解決", ResultDetailLogPathResolution),
            ("#73 履歴詳細・結果：エラー集計（件数順・同数時の安定性・大量件数）", ResultDetailErrorAggregation),
            ("#73 履歴詳細・結果：除外フォルダ追加の判定と二重追加防止", ResultDetailExclusionAddition),
            ("#73 回帰(B1)：コピー元自体・設定単位エラーを除外候補にしない", ResultDetailB1SourceExclusionSafety),
            ("#73 回帰(B2/NB2)：括弧・ハイフン含むパス抽出と途中切断分類", ResultDetailB2PathDelimiters),
            ("#71 未保存変更の実行前確認（タスク・除外・スケジュール）", UnsavedRunGuard),
            ("#71 除外設定の定番プリセットと重複排除", IgnorePresetsApplyAndDedup),
            ("#71 除外マッチャーのパス一致テスト（本番と共通ロジック）", IgnoreMatcherTestPath),
            ("#71 除外マッチャー回帰：ミラー保護・世代フォルダコピー元・ドライブ直下テスト", IgnoreMatcherRegressions),
            ("#72 復元画面のフィルタ・ソート純粋関数", RestoreFilterAndSortPure),
            ("#72 復元画面の配下検索・上限・キャンセル・世代変更ファイル一覧", RestoreSearchAndVersionFlat),
            ("#74 複数スケジュール：以前の設定の移行（同じ時刻・対象・タスク名）", ScheduleLegacyMigration),
            ("#74 複数スケジュール：以前の版が登録したタスクは全設定を実行する", ScheduleLegacyTaskRunsEverything),
            ("#74 複数スケジュール：複数時刻・毎週・毎月のトリガーと検証", ScheduleTriggersAndValidation),
            ("#74 複数スケジュール：自動実行の対象の設定", ScheduleTargetSelection),
            ("#74 複数スケジュール：設定とスケジュールの識別子", ScheduleTaskIdentifiers),
            ("#74 複数スケジュール：登録・削除・失敗時の復旧", ScheduleRegistrationPlan),
            ("#74 複数スケジュール：取りこぼし判定と履歴の保持", ScheduleMissedRunsAndHistory),
            ("#74 複数スケジュール：失敗と停止の判定", ScheduleHealthPerSchedule),
            ("#74 複数スケジュール：同時刻の起動は順番に実行する", ScheduleWaitsForRunningBackup),
            ("#74 複数スケジュール：インポート/エクスポートの互換", ScheduleBundleCompatibility),
        };

        foreach (var (name, body) in tests)
        {
            Console.WriteLine($"--- {name}");
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Check(false, $"例外: {ex.GetType().Name}: {ex.Message}");
            }
        }

        Cleanup();
        Console.WriteLine(_failures == 0 ? "\nALL PASSED" : $"\n{_failures} FAILED");
        return _failures == 0 ? 0 : 1;
    }

    // ================= ヘルパー =================

    private static void Check(bool condition, string name)
    {
        Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {name}");
        if (!condition) _failures++;
    }

    private static string D(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string F(string path, string content = "x", DateTime? mtimeUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (mtimeUtc != null) File.SetLastWriteTimeUtc(path, mtimeUtc.Value);
        return path;
    }

    private static BackupManager M(IEnumerable<(string Src, string Dst)> tasks, IgnoreConfig? ignore = null, BackupOptions? options = null)
    {
        var m = new BackupManager
        {
            Tasks = tasks.Select(t => new BackupTask { Source = t.Src, Destination = t.Dst }).ToList(),
            // テストでは、使用中のファイルのスナップショット（管理者権限の CI で実際に作られる）を使わない
            Options = options ?? new BackupOptions { UseShadowCopy = false },
        };
        m.ApplyIgnore(ignore ?? new IgnoreConfig());
        return m;
    }

    private static char UnusedDriveLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        return "BGIJKLMNOSTUVW".First(c => !used.Contains(c));
    }

    // ================= 2.4.0 で追加した機能 =================

    private static void VersionsKept()
    {
        string src = D("v_src"), dst = D("v_dst");
        var t0 = DateTime.UtcNow.AddHours(-2);
        F(Path.Combine(src, "a.txt"), "v1", t0);
        F(Path.Combine(src, "sub", "b.txt"), "keep", t0);
        F(Path.Combine(src, BackupManager.VersionsFolderName, "x.txt"), "do not copy", t0);
        var opt = new BackupOptions { MirrorMode = true, KeepVersions = true, VersionRetentionDays = 30 };

        M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        Check(!Directory.Exists(Path.Combine(dst, BackupManager.VersionsFolderName)), "初回は前の版なし・コピー元の版フォルダはコピーしない");

        // 更新と削除
        F(Path.Combine(src, "a.txt"), "v2", DateTime.UtcNow);
        File.Delete(Path.Combine(src, "sub", "b.txt"));
        // 保持期間を過ぎた古い版
        string old = Path.Combine(dst, BackupManager.VersionsFolderName, "2000-01-01_000000");
        F(Path.Combine(old, "old.txt"), "old");

        var r = M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        string vroot = Path.Combine(dst, BackupManager.VersionsFolderName);
        var stamps = Directory.GetDirectories(vroot);
        Check(File.ReadAllText(Path.Combine(dst, "a.txt")) == "v2", "新しい内容で上書き");
        Check(stamps.Length == 1 && File.ReadAllText(Path.Combine(stamps[0], "a.txt")) == "v1", "上書き前の版を残す");
        Check(!File.Exists(Path.Combine(dst, "sub", "b.txt")) && File.Exists(Path.Combine(stamps[0], "sub", "b.txt")),
              "ミラーで消すファイルは前の版として移す");
        Check(!Directory.Exists(old), "保持期間を過ぎた版は削除");
        Check((File.GetAttributes(vroot) & FileAttributes.Hidden) != 0, "版フォルダは隠しフォルダ");
        Check(r.Errors == 0 && r.TaskResults[0].Message.Contains("前の版"), "結果に前の版の件数");

        // 3回目：版フォルダはミラーで消されない
        M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        Check(Directory.Exists(vroot) && File.Exists(Path.Combine(stamps[0], "a.txt")), "版フォルダはミラーで消さない");

        // 世代管理オフ
        string dst2 = D("v_dst2");
        var off = new BackupOptions { KeepVersions = false };
        M(new[] { (src, dst2) }, options: off).ExecuteAllWithResult();
        F(Path.Combine(src, "a.txt"), "v3", DateTime.UtcNow.AddMinutes(1));
        M(new[] { (src, dst2) }, options: off).ExecuteAllWithResult();
        Check(!Directory.Exists(Path.Combine(dst2, BackupManager.VersionsFolderName)), "オフなら前の版を残さない");
    }

    private static void SafeNames()
    {
        Check(BackupManager.SafeDestName("report.txt") == "report.txt", "使える名前はそのまま");
        Check(System.Text.RegularExpressions.Regex.IsMatch(BackupManager.SafeDestName("a?b."), "^a_b_~[0-9a-f]{8}$"), "使えない文字と末尾のピリオドは置き換えて識別子を付ける");
        Check(BackupManager.SafeDestName("name ").StartsWith("name_~") && BackupManager.SafeDestName("name ") != BackupManager.SafeDestName("name."), "末尾の空白・ピリオドは別の名前になる");

        string longName = new string('あ', 100) + ".txt";   // UTF-8 で 304 バイト
        string safe = BackupManager.SafeDestName(longName);
        Check(System.Text.Encoding.UTF8.GetByteCount(safe) <= 255 && safe.EndsWith(".txt") && safe.Contains('~'), "長すぎる名前は縮めて識別子を付ける");
        Check(safe == BackupManager.SafeDestName(longName), "同じ名前は毎回同じ変換");
        Check(safe != BackupManager.SafeDestName(new string('あ', 99) + "い.txt"), "違う名前は違う変換");

        string emoji = string.Concat(Enumerable.Repeat("😀", 70));
        string safeEmoji = BackupManager.SafeDestName(emoji);
        Check(System.Text.Encoding.UTF8.GetByteCount(safeEmoji) <= 255 && !char.IsHighSurrogate(safeEmoji[safeEmoji.IndexOf('~') - 1]),
              "サロゲートペアを分断しない");

        // 実際のコピー（ローカルで変換を強制）
        string src = D("n_src"), dst = D("n_dst");
        string longDir = new string('い', 90);
        F(Path.Combine(src, longName), "x");
        F(Path.Combine(src, longDir, "inner.txt"), "y");
        var opt = new BackupOptions { MirrorMode = true };
        var m = M(new[] { (src, dst) }, options: opt);
        m.ConvertNamesOverride = true;
        var r1 = m.ExecuteAllWithResult();
        Check(r1.Errors == 0 && File.Exists(Path.Combine(dst, safe)) && !File.Exists(Path.Combine(dst, longName)), "変換した名前で保存");
        Check(File.Exists(Path.Combine(dst, BackupManager.SafeDestName(longDir), "inner.txt")), "フォルダ名も変換");

        var m2 = M(new[] { (src, dst) }, options: opt);
        m2.ConvertNamesOverride = true;
        var r2 = m2.ExecuteAllWithResult();
        Check(r2.FilesCopied == 0 && r2.FilesDeleted == 0 && File.Exists(Path.Combine(dst, safe)), "2回目はコピーせず、ミラーでも消さない");
        Check(!r2.TaskResults[0].Message.Contains("名前を変換"), "2回目（差分なし）は名前変換件数を計上しない");
    }

    private static void UnreachableDestinationPostponed()
    {
        string src = D("u_src");
        for (int i = 0; i < 20; i++) F(Path.Combine(src, $"f{i}.txt"));
        char free = UnusedDriveLetter();
        var r = M(new[] { (src, $"{free}:\\backup") }).ExecuteAllWithResult();
        Check(r.TaskResults[0].Status == "延期", "状態は延期");
        Check(r.Errors == 1 && r.FilesCopied == 0, "ファイルごとのエラーにしない");
    }

    private static void NetworkDriveResolve()
    {
        char free = UnusedDriveLetter();
        var saved = NetworkPaths.Remembered.ToDictionary(kv => kv.Key, kv => kv.Value);
        var savedSource = NetworkPaths.Source;
        try
        {
            // 覚えた割り当ては、今の Windows の登録と同じときだけ使う（#49）
            NetworkPaths.Source = new FakeMappings().Set(free, new(Persistent: @"\\nas-test\share"));
            NetworkPaths.SetRemembered(new Dictionary<string, string> { [free.ToString()] = @"\\nas-test\share" });
            Check(NetworkPaths.Resolve($@"{free}:\photos\2024") == @"\\nas-test\share\photos\2024", "覚えた割り当てで UNC に読み替え");
            Check(NetworkPaths.Resolve($@"{free}:\") == @"\\nas-test\share\", "ドライブ直下");
            string local = Path.Combine(_root, "x");
            Check(NetworkPaths.Resolve(local) == local, "ローカルのパスはそのまま");
            Check(File.Exists(AppPaths.NetworkDrivesPath), "割り当てを保存");
        }
        finally
        {
            NetworkPaths.Source = savedSource;
            NetworkPaths.SetRemembered(saved);
        }
    }

    private static void OnlineOnlyAndVerify()
    {
        Check(BackupManager.IsOnlineOnly((FileAttributes)0x00400000), "RECALL_ON_DATA_ACCESS はオンラインのみ");
        Check(BackupManager.IsOnlineOnly((FileAttributes)0x00040000), "RECALL_ON_OPEN はオンラインのみ");
        Check(BackupManager.IsOnlineOnly(FileAttributes.Offline), "Offline はオンラインのみ");
        Check(!BackupManager.IsOnlineOnly(FileAttributes.Archive | FileAttributes.ReadOnly), "通常のファイルは対象外");

        string src = D("vf_src"), dst = D("vf_dst");
        F(Path.Combine(src, "a.bin"), new string('z', 100_000));
        var r = M(new[] { (src, dst) }, options: new BackupOptions { VerifyAfterCopy = true }).ExecuteAllWithResult();
        Check(r.FilesCopied == 1 && r.Errors == 0, "コピー後の確認つきでコピー");
    }

    private static void EngineSafetyFixes()
    {
        // 1. 時刻が同じ（または古い）でもサイズが違えばコピーする
        string s1 = D("sf1_src"), d1 = D("sf1_dst");
        var t0 = DateTime.UtcNow.AddMinutes(-5);
        F(Path.Combine(s1, "a.txt"), "hello world", t0);
        F(Path.Combine(d1, "a.txt"), "hi", t0);
        var r1 = M(new[] { (s1, d1) }).ExecuteAllWithResult();
        Check(r1.FilesCopied == 1 && File.ReadAllText(Path.Combine(d1, "a.txt")) == "hello world",
            "更新日時が同じでもサイズが異なるファイルはコピーする");

        // 2. 循環ジャンクション（FollowReparsePoints = true でも無限ループしない）
        string s2 = D("sf2_src"), d2 = Path.Combine(_root, "sf2_dst");
        string sub2 = D(Path.Combine("sf2_src", "sub"));
        F(Path.Combine(s2, "root.txt"), "r");
        F(Path.Combine(sub2, "sub.txt"), "s");
        string loopLink = Path.Combine(sub2, "loop");
        Junction(loopLink, s2);
        try
        {
            var r2 = M(new[] { (s2, d2) }, options: new BackupOptions { FollowReparsePoints = true }).ExecuteAllWithResult();
            Check(r2.FilesCopied == 2 && !Directory.Exists(Path.Combine(d2, "sub", "loop")),
                "循環ジャンクションはリンク追跡オンでもスキップする");
        }
        finally
        {
            if (Directory.Exists(loopLink)) Directory.Delete(loopLink);
        }

        // 3. 世代管理有効時にコピー失敗したら退避した元のファイルをコピー先に復元する
        string s3 = D("sf3_src"), d3 = D("sf3_dst");
        string srcLocked = F(Path.Combine(s3, "doc.txt"), "new-version-data", DateTime.UtcNow);
        string dstExisting = F(Path.Combine(d3, "doc.txt"), "old-good-data", DateTime.UtcNow.AddHours(-1));
        using (new FileStream(srcLocked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var r3 = M(new[] { (s3, d3) }, options: new BackupOptions { KeepVersions = true, UseShadowCopy = false }).ExecuteAllWithResult();
            Check(r3.Errors >= 1 && File.Exists(dstExisting) && File.ReadAllText(dstExisting) == "old-good-data",
                "コピー失敗時は退避した既存ファイルをコピー先に復元する");
        }

        // 4. 途中中止時にも、それまでにコピーした件数と容量を結果に反映する
        string s4 = D("sf4_src"), d4 = Path.Combine(_root, "sf4_dst");
        for (int i = 0; i < 400; i++) F(Path.Combine(s4, $"f{i:D3}.bin"), new string('a', 4096));
        using var cts = new CancellationTokenSource();
        var m4 = M(new[] { (s4, d4) }, options: new BackupOptions { MaxDegreeOfParallelism = 1, UseShadowCopy = false });
        BackupResult r4;
        // 途中のファイルを開いたままにして、そこでコピーを数秒止める（速い環境でも、中止する前に全部終わらないように）
        using (new FileStream(Path.Combine(s4, "f200.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var t4 = Task.Run(() => m4.ExecuteAllWithResult(ct: cts.Token));
            var waitUntil = DateTime.UtcNow.AddSeconds(30);
            while (!t4.IsCompleted && DateTime.UtcNow < waitUntil &&
                   !(Directory.Exists(d4) && Directory.GetFiles(d4).Length >= 5))
                Thread.Sleep(5);
            cts.Cancel();
            r4 = t4.Result;
        }
        Check(r4.Cancelled && r4.FilesCopied >= 1 && r4.BytesCopied >= 4096 && r4.TaskResults[0].FilesCopied == r4.FilesCopied,
            $"途中中止でもコピー済み件数・容量を記録（{r4.FilesCopied}件, {r4.BytesCopied}B）");
    }

    private static void SchedulerAndNetworkFixes()
    {
        // 1. StartBoundary は過ぎた時刻なら翌日になる
        var now = new DateTime(2026, 12, 14, 10, 0, 0);
        Check(SchedulerService.NextStartBoundary(new TimeSpan(9, 0, 0), now) == new DateTime(2026, 12, 15, 9, 0, 0),
            "過ぎた時刻の開始境界は翌日になる");
        Check(SchedulerService.NextStartBoundary(new TimeSpan(10, 0, 0), now) == new DateTime(2026, 12, 15, 10, 0, 0),
            "現在時刻ちょうどなら翌日になる");
        Check(SchedulerService.NextStartBoundary(new TimeSpan(15, 30, 0), now) == new DateTime(2026, 12, 14, 15, 30, 0),
            "これからの時刻なら当日になる");

        // 2. ローカルドライブに置き換わった文字の古いネットワーク割り当ては Remember() で消える（見えないネットワーク割り当ては残る）
        char free = UnusedDriveLetter();
        char localLetter = char.ToUpperInvariant(Path.GetPathRoot(Environment.SystemDirectory)![0]);
        var saved = NetworkPaths.Remembered.ToDictionary(kv => kv.Key, kv => kv.Value);
        try
        {
            NetworkPaths.SetRemembered(new Dictionary<string, string>
            {
                [localLetter.ToString()] = @"\\old-nas\share",
                [free.ToString()] = @"\\nas-keep\share",
            });
            NetworkPaths.Remember();
            var after = NetworkPaths.Remembered;
            Check(!after.ContainsKey(localLetter.ToString()), "ローカルドライブに置き換わった文字の古い記憶を消す");
            Check(after.TryGetValue(free.ToString(), out var kept) && kept == @"\\nas-keep\share",
                "未接続のネットワーク割り当て記憶は維持する");
        }
        finally
        {
            NetworkPaths.SetRemembered(saved);
        }

        // 3. 未作成サブフォルダでも空き容量を取得できる
        long space = NetworkPaths.GetFreeSpace(Path.Combine(_root, "not_created_yet", "deep"));
        Check(space > 0, "未作成フォルダでも親から空き容量を取得できる");
    }

    private static void IgnoreAndSafeNamesFixes()
    {
        // 1. 複合拡張子（*.tar.gz / .tar.gz）は Extensions ではなく Patterns に分類され、正しく除外される
        Check(!IgnoreConfig.IsExtension("*.tar.gz") && !IgnoreConfig.IsExtension(".tar.gz"), "複合拡張子は単一拡張子として誤分類しない");
        Check(IgnoreConfig.IsExtension("*.tmp") && IgnoreConfig.IsExtension(".tmp"), "通常の拡張子は拡張子として判定する");

        var cfg = new IgnoreConfig
        {
            Paths = { "*.tar.gz" },
            Extensions = { ".log.bak", ".tmp" },
        }.Normalize();
        Check(cfg.Extensions.SequenceEqual(new[] { ".tmp" }), "単一拡張子だけ Extensions に残る");
        Check(cfg.Patterns.Contains("*.tar.gz") && cfg.Patterns.Contains("*.log.bak"), "複合拡張子は Patterns に振り分けられる");

        string src = D("ign2_src"), dst = Path.Combine(_root, "ign2_dst");
        F(Path.Combine(src, "keep.txt"), "ok");
        F(Path.Combine(src, "plain.gz"), "ok");
        F(Path.Combine(src, "archive.tar.gz"), "skip");
        F(Path.Combine(src, "sub", "nested.tar.gz"), "skip");
        F(Path.Combine(src, "app.log.bak"), "skip");
        F(Path.Combine(src, "temp.tmp"), "skip");

        var r = M(new[] { (src, dst) }, cfg).ExecuteAllWithResult();
        var copied = Directory.GetFiles(dst, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(dst, f))
            .OrderBy(x => x)
            .ToList();
        Check(copied.SequenceEqual(new[] { "keep.txt", "plain.gz" }),
            $"複合拡張子のみ除外し単一 .gz は残す（{string.Join(", ", copied)}）");

        // 2. 名前変換で衝突する候補（foo_ / foo. / foo ）が一意な変換名に分かれる
        var buildMap = typeof(BackupManager).GetMethod("BuildSafeNameMap", BindingFlags.NonPublic | BindingFlags.Static)!;
        var map = (Dictionary<string, string>)buildMap.Invoke(null, new object[] { new[] { "foo_", "foo.", "foo " } })!;
        Check(map["foo_"] == "foo_", "変換不要なファイル名はそのまま維持する");
        Check(map.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3,
            $"衝突する変換候補が一意になる（{string.Join(", ", map.Values)}）");
    }

    // ================= 2.5.0 で追加した機能 =================

    private static void SpeedScrubAndLocked()
    {
        // 1. 速さの上限：1 MB を 4 MB/秒 で写すと 0.15 秒以上かかり、内容と更新日時は同じ
        string s1 = D("sp_src"), d1 = D("sp_dst");
        var data = new byte[1 << 20];
        new Random(1).NextBytes(data);
        string srcFile = Path.Combine(s1, "big.bin");
        File.WriteAllBytes(srcFile, data);
        File.SetLastWriteTimeUtc(srcFile, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var limiter = new RateLimiter(4L << 20);
        var sw = Stopwatch.StartNew();
        limiter.Copy(srcFile, Path.Combine(d1, "big.bin"), CancellationToken.None);
        sw.Stop();
        Check(sw.Elapsed >= TimeSpan.FromMilliseconds(150), $"速さの上限で待つ（{sw.ElapsedMilliseconds} ms）");
        Check(File.ReadAllBytes(Path.Combine(d1, "big.bin")).AsSpan().SequenceEqual(data) &&
              File.GetLastWriteTimeUtc(Path.Combine(d1, "big.bin")) == new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            "速さを抑えたコピーでも内容と更新日時が同じ");

        var r1 = M(new[] { (s1, D("sp_dst2")) }, options: new BackupOptions { MaxBytesPerSecond = 64L << 20, UseShadowCopy = false }).ExecuteAllWithResult();
        Check(r1.FilesCopied == 1 && File.Exists(Path.Combine(_root, "sp_dst2", "big.bin")), "速さの上限を設定してもバックアップできる");

        // 2. 定期検証の対象：7 日で各ファイルがちょうど1回ずつ選ばれる
        var paths = Enumerable.Range(0, 50).Select(i => $"dir\\file{i}.txt").ToList();
        bool once = paths.All(p => Enumerable.Range(0, 7).Count(d => BackupManager.IsScrubTarget(p, 7, new DateTime(2026, 1, 1).AddDays(d))) == 1);
        Check(once, "定期検証は 7 回で各ファイルを1回ずつ確かめる");

        // 3. 定期検証：大きさと日時が同じでも、内容が壊れていればコピーし直す
        string s3 = D("scrub_src"), d3 = D("scrub_dst");
        var t0 = DateTime.UtcNow.AddHours(-1);
        F(Path.Combine(s3, "a.txt"), "original", t0);
        F(Path.Combine(s3, "b.txt"), "unchanged", t0);
        M(new[] { (s3, d3) }).ExecuteAllWithResult();
        File.WriteAllText(Path.Combine(d3, "a.txt"), "corrupt!");   // 同じ大きさで中身だけ壊す
        File.SetLastWriteTimeUtc(Path.Combine(d3, "a.txt"), t0);
        var m3 = M(new[] { (s3, d3) }, options: new BackupOptions { ScrubCycle = 1, UseShadowCopy = false, KeepVersions = false });
        var r3 = m3.ExecuteAllWithResult();
        Check(File.ReadAllText(Path.Combine(d3, "a.txt")) == "original", "定期検証で壊れたファイルをコピーし直す");
        Check(r3.TaskResults[0].Message.Contains("定期検証 2 件") && r3.TaskResults[0].Message.Contains("1 件をコピーし直しました"),
            $"定期検証の結果を記録（{r3.TaskResults[0].Message}）");
        var r3b = M(new[] { (s3, d3) }).ExecuteAllWithResult();
        Check(r3b.FilesCopied == 0 && !r3b.TaskResults[0].Message.Contains("定期検証"), "定期検証がオフなら読み直さない");

        // 4. 使用中のファイル：スナップショットを使わない設定では、件数と理由を記録して他は続ける
        string s4 = D("lock_src"), d4 = D("lock_dst");
        F(Path.Combine(s4, "locked.txt"), "locked");
        F(Path.Combine(s4, "free.txt"), "free");
        BackupResult r4;
        using (new FileStream(Path.Combine(s4, "locked.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            r4 = M(new[] { (s4, d4) }).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(d4, "free.txt")) && !File.Exists(Path.Combine(d4, "locked.txt")), "使用中のファイル以外はコピーする");
        Check(r4.TaskResults[0].Message.Contains("使用中でコピーできなかったファイル 1 件"), $"使用中のファイルの件数を記録（{r4.TaskResults[0].Message}）");

        // 4b. 管理者権限なら、使用中のファイルをスナップショットから読む（CI は管理者権限で動く）
        if (ShadowCopySet.IsElevated)
        {
            string s4b = D("shadow_src"), d4b = D("shadow_dst");
            F(Path.Combine(s4b, "locked.txt"), "from snapshot");
            BackupResult r4b;
            using (new FileStream(Path.Combine(s4b, "locked.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                r4b = M(new[] { (s4b, d4b) }, options: new BackupOptions { UseShadowCopy = true }).ExecuteAllWithResult();
            Check(File.Exists(Path.Combine(d4b, "locked.txt")) && File.ReadAllText(Path.Combine(d4b, "locked.txt")) == "from snapshot" &&
                  r4b.TaskResults[0].Message.Contains("スナップショットから取得"),
                $"使用中のファイルをスナップショットから読む（{r4b.TaskResults[0].Message}）");
        }
        else
        {
            Console.WriteLine("SKIP  使用中のファイルをスナップショットから読む（管理者権限が必要）");
        }

        // 5. スナップショット上のパスへの読み替え
        Check(ShadowCopySet.MapToDevice(@"C:\Users\a\b.txt", @"C:\", @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy3") ==
              @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy3\Users\a\b.txt", "スナップショット上のパスに読み替える");
        using (var set = new ShadowCopySet())
            Check(set.Map(@"\\server\share\a.txt") == null, "ネットワーク上のファイルはスナップショットの対象外");
    }

    private static void EncryptedArchive()
    {
        string src = D("arc_src"), outDir = Path.Combine(_root, "arc_out");
        F(Path.Combine(src, "doc.txt"), "secret text");
        F(Path.Combine(src, "sub", "note.md"), "note");
        F(Path.Combine(src, "skip.tmp"), "temp");
        var now = new DateTime(2026, 12, 1, 9, 0, 0);

        var outcome = ArchiveService.Create(src, outDir, "correct horse", now,
            f => f.Extension != ".tmp", d => true, CancellationToken.None);
        Check(outcome.ZipPath != null && File.Exists(outcome.ZipPath) && outcome.Files == 2, $"暗号化 ZIP を作る（{outcome.Message}）");
        Check(!Directory.EnumerateFiles(outDir, "*.partial").Any(), "作りかけのファイルを残さない");

        using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(outcome.ZipPath!) { Password = "correct horse" })
        {
            var entry = zip.GetEntry("doc.txt");
            using var reader = new StreamReader(zip.GetInputStream(entry));
            Check(entry != null && entry.IsCrypted && entry.AESKeySize == 256 && reader.ReadToEnd() == "secret text", "AES-256 で暗号化され、パスワードで読める");
            Check(zip.GetEntry("sub/note.md") != null && zip.GetEntry("skip.tmp") == null, "サブフォルダを含め、除外したファイルは含めない");
        }

        bool wrongFails;
        try
        {
            using var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(outcome.ZipPath!) { Password = "wrong" };
            using var s = zip.GetInputStream(zip.GetEntry("doc.txt"));
            new StreamReader(s).ReadToEnd();
            wrongFails = false;
        }
        catch { wrongFails = true; }
        Check(wrongFails, "違うパスワードでは読めない");

        var none = ArchiveService.Create(src, outDir, "", now, f => true, d => true, CancellationToken.None);
        Check(none.ZipPath == null && none.Errors == 1, "パスワードが無ければ作らない");

        // 世代の整理と間隔
        for (int i = 1; i <= 3; i++)
            ArchiveService.Create(src, outDir, "pw", now.AddDays(i * 7), f => true, d => true, CancellationToken.None);
        int removed = ArchiveService.Prune(outDir, src, keep: 2);
        Check(removed == 2 && ArchiveService.ListArchives(outDir, src).Count == 2, "残す数を超えた古い ZIP を削除する");
        var cfg = new ArchiveConfig { Enabled = true, Folder = outDir, IntervalDays = 7, Keep = 2, PasswordProtected = Secrets.Protect("pw") };
        Check(!ArchiveService.IsDue(cfg, src, now.AddDays(21).AddDays(3)) && ArchiveService.IsDue(cfg, src, now.AddDays(21).AddDays(7)),
            "作る間隔が来たときだけ作る");
        Check(Secrets.Unprotect(cfg.PasswordProtected) == "pw" && Secrets.Unprotect("garbage") == "", "パスワードを暗号化して保存し、戻せる");

        // バックアップの実行と一緒に作る（対象のコピー元だけ）
        string out2 = Path.Combine(_root, "arc_out2");
        var m = M(new[] { (src, D("arc_dst")) });
        m.Tasks[0].Archive = true;
        m.Archive = new ArchiveConfig { Enabled = true, Folder = out2, IntervalDays = 7, Keep = 4, PasswordProtected = Secrets.Protect("pw2") };
        var r1 = m.ExecuteAllWithResult();
        var r2 = m.ExecuteAllWithResult();
        Check(r1.TaskResults.Count == 2 && r1.TaskResults[1].Status == "完了" && ArchiveService.ListArchives(out2, src).Count == 1,
            "バックアップの後に、対象のコピー元の暗号化 ZIP を作る");
        Check(r2.TaskResults.Count == 1, "間隔が来ていなければ作らない");
        var now2 = m.CreateArchivesNow(m.Archive, CancellationToken.None);
        Check(now2.Count == 1 && now2[0].Errors == 0, "「今すぐ作成」は間隔によらず作る");
    }

    private static void Alerts()
    {
        var cfg = new AlertConfig { StaleAfterDays = 3 };
        var now = new DateTime(2026, 12, 10, 12, 0, 0);
        BackupResult Run(DateTime when, string status, int errors = 0) => new()
        {
            Timestamp = when,
            Errors = errors,
            TaskResults = { new TaskResult { Source = "C:\\a", Destination = "Z:\\b", Status = status, Errors = errors } },
        };

        Check(AlertService.Evaluate(new List<BackupResult>(), cfg, now).Level == AlertService.Level.Ok, "履歴が無ければ知らせない");
        var ok = new List<BackupResult> { Run(now.AddHours(-5), "完了") };
        Check(AlertService.Evaluate(ok, cfg, now).Level == AlertService.Level.Ok, "直近が成功なら正常");
        var failed = new List<BackupResult> { Run(now.AddDays(-1), "完了"), Run(now.AddHours(-2), "延期", 1) };
        var h = AlertService.Evaluate(failed, cfg, now);
        Check(h.Level == AlertService.Level.Problem && !h.Stale && h.Detail.Contains("延期"), "直近が延期なら知らせる");
        var fileErrors = new List<BackupResult> { Run(now.AddHours(-2), "完了（エラーあり）", 3) };
        Check(AlertService.Evaluate(fileErrors, cfg, now).Level == AlertService.Level.Ok &&
              AlertService.Evaluate(fileErrors, new AlertConfig { AlertOnFileErrors = true }, now).Level == AlertService.Level.Problem,
            "ファイル単位のエラーは、設定したときだけ失敗とみなす");
        var stale = new List<BackupResult> { Run(now.AddDays(-5), "完了") };
        var hs = AlertService.Evaluate(stale, cfg, now);
        Check(hs.Level == AlertService.Level.Problem && hs.Stale, "しばらく成功していなければ知らせる");
        Check(AlertService.Evaluate(stale, new AlertConfig { StaleAfterDays = 0 }, now).Level == AlertService.Level.Ok, "期間を「知らせない」にすれば知らせない");

        // 同じ失敗は1回だけ知らせる（履歴と通知済みの状態を使う）
        Logger.SaveHistory(new List<BackupResult>());
        ConfigStore.SaveAlert(new AlertConfig());
        Logger.AppendHistory(Run(DateTime.Now.AddMinutes(-1), "延期", 1));
        var first = AlertService.CheckAndRecord(sendEmail: false);
        var second = AlertService.CheckAndRecord(sendEmail: false);
        Check(first != null && second == null, "同じ失敗を何度も知らせない");
        Logger.AppendHistory(Run(DateTime.Now, "延期", 1));
        Check(AlertService.CheckAndRecord(sendEmail: false) != null, "新しい失敗は改めて知らせる");
        Check(AlertService.BuildBody(h).Contains("最後に成功"), "メールの本文に最後に成功した日時を書く");
        Logger.SaveHistory(new List<BackupResult>());
    }

    // ================= 失敗の通知・自動実行・スケジュールの修正（issue #31 / #32） =================

    private static BackupResult AlertRun(DateTime when, string status, int errors = 0) => new()
    {
        Timestamp = when,
        Trigger = "auto",
        Errors = errors,
        TaskResults = { new TaskResult { Source = "C:\\a", Destination = "Z:\\b", Status = status, Errors = errors } },
    };

    /// <summary>通知の状態と履歴を空にして、メールの設定を用意する</summary>
    private static void ResetAlertEnvironment(AlertConfig config)
    {
        Logger.SaveHistory(new List<BackupResult>());
        ConfigStore.SaveAlert(config);
        File.Delete(AppPaths.ScheduleConfigPath);   // 予定の間隔も判定に使うので、ほかのテストが残した設定を読まないようにする
        string state = AppPaths.AlertStatePath;
        if (Directory.Exists(state)) Directory.Delete(state, true);
        if (File.Exists(state)) File.Delete(state);
        AlertService.ResetSessionForTests();
    }

    private static AlertConfig MailConfig() => new()
    {
        NotifyOnFailure = true,
        StaleAfterDays = 3,
        EmailEnabled = true,
        SmtpHost = "smtp.invalid",
        MailFrom = "from@example.com",
        MailTo = "to@example.com",
    };

    private static void AlertStaleAndDelivery()
    {
        var cfg = new AlertConfig { StaleAfterDays = 3 };
        var now = new DateTime(2026, 12, 10, 12, 0, 0);

        // 1. 直近が失敗のまま、その後まったく実行されない（スケジュール停止・PC の電源オフ）→ 期間を過ぎたら「成功していない」へ移る
        var stoppedAfterFailure = new List<BackupResult> { AlertRun(now.AddDays(-6), "完了"), AlertRun(now.AddDays(-5), "エラー", 1) };
        var stopped = AlertService.Evaluate(stoppedAfterFailure, cfg, now);
        Check(stopped.Level == AlertService.Level.Problem && stopped.Stale && stopped.Title.Contains("6 日間") && stopped.Detail.Contains("最後の実行"),
            "直近が失敗のまま実行が止まって期間を過ぎたら、「成功していない」の通知に移る");
        var recentFailure = new List<BackupResult> { AlertRun(now.AddDays(-4), "完了"), AlertRun(now.AddDays(-1), "エラー", 1) };
        var recent = AlertService.Evaluate(recentFailure, cfg, now);
        Check(recent.Level == AlertService.Level.Problem && !recent.Stale, "失敗から期間内なら、従来どおり失敗として知らせる");
        var failingEveryDay = new List<BackupResult> { AlertRun(now.AddDays(-9), "完了"), AlertRun(now.AddDays(-2), "エラー", 1), AlertRun(now.AddHours(-3), "エラー", 1) };
        Check(!AlertService.Evaluate(failingEveryDay, cfg, now).Stale, "失敗しながら実行が続いている間は、回ごとの失敗の通知に任せる（日次の再通知にしない）");
        Check(AlertService.Evaluate(stoppedAfterFailure, new AlertConfig { StaleAfterDays = 0 }, now).Stale == false, "期間を「知らせない」にすれば、失敗のままでも日次の通知にしない");

        var originalSender = AlertService.EmailSender;
        try
        {
            int sent = 0;
            bool failSend = true;
            AlertService.EmailSender = (c, s, b) => { sent++; if (failSend) throw new IOException("network is down"); };
            var lockWait = TimeSpan.FromSeconds(3);

            // 2. 送れなかったメールは「送信済み」にならず、間隔をあけて再送する。Windows の通知は 1 回だけ
            ResetAlertEnvironment(MailConfig());
            var t0 = DateTime.Now;
            Logger.AppendHistory(AlertRun(t0.AddMinutes(-1), "エラー", 1));
            var first = AlertService.CheckAndRecord(true, t0, lockWait);
            var state = ConfigStore.LoadAlertState();
            Check(first != null && sent == 1, "メールの送信に失敗しても、Windows の通知は出し、メールは 1 回試す");
            Check(state.LastAlertedRun != null && state.LastEmailedRun == null && state.LastEmailFailure != null,
                "送れなかったメールは送信済みにしない（通知済みとは別に記録する）");
            Check(AlertService.CheckAndRecord(true, t0.AddMinutes(10), lockWait) == null && sent == 1,
                "送信に失敗した直後は再送を試さず、Windows の通知も繰り返さない");
            failSend = false;
            var retried = AlertService.CheckAndRecord(true, t0.AddMinutes(31), lockWait);
            state = ConfigStore.LoadAlertState();
            Check(sent == 2 && retried == null && state.LastEmailedRun != null && state.LastEmailFailure == null,
                "間隔をあけると再送し、送れたら送信済みにする（通知は繰り返さない）");
            Check(AlertService.CheckAndRecord(true, t0.AddMinutes(60), lockWait) == null && sent == 2, "送信済みの失敗は、それ以上送らない");

            // 3. 状態ファイルに書けないときは、メールを送らない（10 分ごとの送り続けを防ぐ）
            ResetAlertEnvironment(MailConfig());
            Directory.CreateDirectory(AppPaths.AlertStatePath);   // ファイルの場所をフォルダにして、書き込みを失敗させる
            sent = 0;
            Logger.AppendHistory(AlertRun(t0.AddMinutes(-1), "エラー", 1));
            var unsaved = AlertService.CheckAndRecord(true, t0, lockWait);
            Check(unsaved != null && sent == 0, "通知の状態を保存できないときは、メールを送らない");
            Check(AlertService.CheckAndRecord(true, t0.AddMinutes(10), lockWait) == null && AlertService.CheckAndRecord(true, t0.AddHours(2), lockWait) == null && sent == 0,
                "状態を保存できなくても、同じ通知を繰り返さない");
            Directory.Delete(AppPaths.AlertStatePath, true);

            // 4. 別のプロセスが状態を更新中なら、この回は何もしない（二重送信しない）。空けば通知する
            ResetAlertEnvironment(MailConfig());
            sent = 0;
            Logger.AppendHistory(AlertRun(t0.AddMinutes(-1), "エラー", 1));
            using var held = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var holder = new Thread(() =>
            {
                using var m = SharedMutex.Open(AlertService.StateLockName);
                m.WaitOne();
                held.Set();
                release.Wait();
                m.ReleaseMutex();
            });
            holder.Start();
            held.Wait();
            var blocked = AlertService.CheckAndRecord(true, t0, TimeSpan.FromMilliseconds(200));
            release.Set();
            holder.Join();
            Check(blocked == null && sent == 0, "別のプロセスが状態を更新中なら、通知もメールも送らない");
            var afterRelease = AlertService.CheckAndRecord(true, t0, lockWait);
            Check(afterRelease != null && sent == 1, "排他が空けば、通知してメールを送る");

            // 5. 以前の版の状態（通知とメールを区別していない）は送信済みとして引き継ぎ、更新直後に同じメールを再送しない
            ResetAlertEnvironment(MailConfig());
            sent = 0;
            Logger.AppendHistory(AlertRun(t0.AddMinutes(-1), "エラー", 1));
            var runTime = Logger.LoadHistory()[^1].Timestamp;
            ConfigStore.SaveAlertState(new AlertState { LastAlertedRun = runTime });
            Check(AlertService.CheckAndRecord(true, t0, lockWait) == null && sent == 0, "以前の版で通知済みの失敗は、メールも送信済みとみなす");

            // 6. 止まったままの失敗は、日次の「成功していない」を毎日知らせ直し、メールも毎日送る
            ResetAlertEnvironment(MailConfig());
            sent = 0;
            Logger.AppendHistory(AlertRun(t0.AddDays(-5), "エラー", 1));
            var day1 = AlertService.CheckAndRecord(true, t0, lockWait);
            Check(day1 != null && day1.Stale && sent == 1, "失敗のまま止まっていれば、「成功していない」を通知してメールを送る");
            Check(AlertService.CheckAndRecord(true, t0.AddMinutes(30), lockWait) == null && sent == 1, "同じ日には繰り返さない");
            var day2 = AlertService.CheckAndRecord(true, t0.AddDays(1), lockWait);
            Check(day2 != null && day2.Stale && sent == 2, "翌日にも知らせ直す（メールも送る）");
        }
        finally
        {
            AlertService.EmailSender = originalSender;
            string state = AppPaths.AlertStatePath;
            if (Directory.Exists(state)) Directory.Delete(state, true);
            Logger.SaveHistory(new List<BackupResult>());
            AlertService.ResetSessionForTests();
        }
    }

    private static void EmailValidation()
    {
        AlertConfig C(Action<AlertConfig>? edit = null)
        {
            var c = new AlertConfig
            {
                SmtpHost = "smtp.invalid", SmtpPort = 587, SmtpUser = "user@example.com",
                MailFrom = "from@example.com", MailTo = "to@example.com",
            };
            edit?.Invoke(c);
            return c;
        }
        bool Rejects(AlertConfig c, string messagePart)
        {
            try { using var m = AlertService.BuildMessage(c, "s", "b"); return false; }
            catch (InvalidOperationException ex) { return ex.Message.Contains(messagePart); }
        }
        bool Builds(AlertConfig c)
        {
            try { using var m = AlertService.BuildMessage(c, "s", "b"); return true; }
            catch { return false; }
        }

        Check(Builds(C()), "正しい設定ならメールを組み立てられる");
        Check(Builds(C(c => c.SmtpPort = 465)), "ポート 465（最初から TLS）でもメールを組み立てられる");
        Check(Rejects(C(c => { c.SmtpPort = 465; c.SmtpUseSsl = false; }), "465"), "ポート 465 で暗号化がオフなら、組み合わせの誤りと分かるエラーにする");
        Check(Rejects(C(c => c.SmtpPort = 0), "ポート番号") && Rejects(C(c => c.SmtpPort = 70000), "ポート番号"), "範囲外のポート番号を拒否する");
        Check(Rejects(C(c => { c.MailFrom = ""; c.SmtpUser = ""; }), "送信元"), "認証なしで送信元も空なら、送信元の設定を求める");
        Check(Rejects(C(c => { c.MailFrom = ""; c.SmtpUser = "AKIAIOSFODNN7EXAMPLE"; }), "メールアドレスの形式"),
            "ユーザー名がメールアドレスでなく送信元が空なら、分かるエラーにする（SES の IAM キーなど）");
        Check(Builds(C(c => c.SmtpUser = "AKIAIOSFODNN7EXAMPLE")), "ユーザー名がメールアドレスでなくても、送信元があれば送れる");
        Check(Builds(C(c => c.SmtpUser = "")), "認証なしの SMTP リレーは、送信元があれば送れる");
        Check(Rejects(C(c => c.MailTo = "not an address"), "宛先"), "宛先がメールアドレスでなければ拒否する");
        Check(Rejects(C(c => c.MailTo = " , ; "), "宛先"), "宛先が区切りだけなら拒否する");
        Check(Builds(C(c => c.MailTo = "a@example.com; b@example.com, c@example.com")), "宛先は、カンマ・セミコロン区切りで複数指定できる");

        bool sendRejected;
        try { AlertService.SendEmail(C(c => { c.SmtpPort = 465; c.SmtpUseSsl = false; }), "s", "b"); sendRejected = false; }
        catch (InvalidOperationException) { sendRejected = true; }
        Check(sendRejected, "SendEmail は、ポート 465 で暗号化がオフなら接続を試みずに InvalidOperationException にする");

        // パスワード：保存してあるのに復号できないなら、空のパスワードで認証せず、原因が分かるエラーにする
        bool undecryptable;
        try { AlertService.ResolvePassword(C(c => c.SmtpPasswordProtected = "bm90LWEtZHBhcGktYmxvYg==")); undecryptable = false; }
        catch (InvalidOperationException ex) { undecryptable = ex.Message.Contains("復号"); }
        Check(undecryptable, "復号できないパスワードは、空のパスワードで認証を試みずエラーにする");
        Check(AlertService.ResolvePassword(C(c => c.SmtpPasswordProtected = Secrets.Protect("pw-123"))) == "pw-123", "保存したパスワードは復号して使う");
        Check(AlertService.ResolvePassword(C()) == "", "パスワードを保存していなければ空のまま（エラーにしない）");
        Check(AlertService.ResolvePassword(C(c => { c.SmtpUser = ""; c.SmtpPasswordProtected = "bm90LWEtZHBhcGktYmxvYg=="; })) == "", "認証しない設定では、パスワードの復号を求めない");
    }

    private static void AutoRunExitCodeAndFailureRecord()
    {
        BackupResult R(params string[] statuses)
        {
            var r = new BackupResult { Timestamp = DateTime.Now };
            foreach (var s in statuses) r.TaskResults.Add(new TaskResult { Status = s });
            return r;
        }
        Check(AutoRunPolicy.ExitCodeFor(R("完了", "スキップ")) == 0, "成功・スキップだけなら終了コード 0");
        Check(AutoRunPolicy.ExitCodeFor(R("完了（エラーあり）")) == 0, "ファイル単位のエラーだけなら 0（失敗の通知の既定と同じ。再試行しない）");
        Check(AutoRunPolicy.ExitCodeFor(R("完了", "延期")) == 1, "延期があれば 1");
        Check(AutoRunPolicy.ExitCodeFor(R("エラー")) == 1, "エラーがあれば 1（タスク スケジューラの再試行が働く）");
        Check(AutoRunPolicy.ExitCodeFor(R("完了", "容量不足")) == 1, "容量不足があれば 1");

        // 起動時の例外：履歴に残らないと、失敗の確認が前回の成功を見て「正常」と判断する
        ResetAlertEnvironment(new AlertConfig { NotifyOnFailure = true, StaleAfterDays = 3 });
        try
        {
            Logger.AppendHistory(AlertRun(DateTime.Now.AddHours(-2), "完了"));
            Check(AlertService.CheckAndRecord(false) == null, "（前提）前回が成功なら、通知しない");

            var ex = new InvalidDataException("tasks.json is not valid");
            Check(AutoRunPolicy.TryRecordFailure(ex, DateTime.Now), "起動時の例外を履歴に記録できる");
            var notice = AlertService.CheckAndRecord(false);
            Check(notice != null && notice.Body.Contains("tasks.json is not valid"), "記録した失敗は、失敗の通知（メール含む）の対象になる");
            Check(AlertService.IsFailed(AutoRunPolicy.CreateFailureRecord(ex, DateTime.Now), new AlertConfig()), "起動時の失敗の記録は、失敗とみなされる");
        }
        finally
        {
            Logger.SaveHistory(new List<BackupResult>());
            ResetAlertEnvironment(new AlertConfig());
        }
    }

    private static void SchedulerLogonUnregisterAndOwner()
    {
        string me = WindowsIdentity.GetCurrent().Name;
        string? sid = WindowsIdentity.GetCurrent().User?.Value;

        // 別のユーザーの判定（タスク名は PC で共通）
        Check(SchedulerService.IsSameUser(me, me, sid), "同じユーザー名なら同じユーザー");
        Check(SchedulerService.IsSameUser(me.ToUpperInvariant(), me, sid), "大文字小文字は区別しない");
        Check(SchedulerService.IsSameUser(me.Split('\\')[^1], me, sid), "ドメインなしの名前でも同じユーザー");
        Check(sid != null && SchedulerService.IsSameUser(sid, me, sid), "SID で登録されていても同じユーザー");
        Check(SchedulerService.IsSameUser(null, me, sid) && SchedulerService.IsSameUser("", me, sid), "登録ユーザーが空なら判別できないので同じ扱い");
        Check(!SchedulerService.IsSameUser(@"OTHERPC\bob", @"MYPC\alice", "S-1-5-21-1"), "アカウント名が違えば別のユーザー");
        Check(!SchedulerService.IsSameUser(@"OTHERPC\alice", @"MYPC\alice", "S-1-5-21-1"), "ドメイン（PC 名）が違えば別のユーザー");
        Check(!SchedulerService.IsSameUser("S-1-5-21-2", @"MYPC\alice", "S-1-5-21-1"), "別の SID は別のユーザー");

        // 「起動時」はサインイン時のトリガーにする（BootTrigger は登録に管理者権限が必要で、サインイン前には開始できない）
        string exe = Environment.ProcessPath ?? "FilesBackup.exe";
        var onStart = new ScheduleConfig { Frequency = "起動時", RunWithHighestPrivileges = false, AcPowerOnly = false };
        using (var ts = new TaskService())
        {
            var def = SchedulerService.BuildDefinition(ts, onStart, exe);
            var logon = def.Triggers.OfType<LogonTrigger>().ToList();
            Check(logon.Count == 1 && logon[0].UserId == me && !def.Triggers.OfType<BootTrigger>().Any(), "「起動時」は、このユーザーのサインイン時のトリガーで登録する（BootTrigger は使わない）");
            Check(def.Principal.LogonType == TaskLogonType.InteractiveToken && def.Principal.RunLevel == TaskRunLevel.LUA, "標準権限・サインイン中のユーザーで実行する");
            var daily = SchedulerService.BuildDefinition(ts, new ScheduleConfig { Frequency = "毎日", Time = new TimeSpan(3, 0, 0) }, exe);
            Check(daily.Triggers.OfType<DailyTrigger>().Count() == 1, "毎日は従来どおり DailyTrigger");
        }

        // 登録した自動実行を、アプリから解除（削除）できる。実際のタスク名には触れず、使い捨ての名前で確かめる
        string name = "FilesBackupTest_" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            SchedulerService.Register(onStart, exe, taskName: name);
            var status = SchedulerService.GetStatus(name);
            Check(status.Exists && status.Error == null && status.OtherUserOwner == null, "タスクを登録できる（自分のタスクは別のユーザー扱いにならない）");

            SchedulerService.Register(onStart, exe, taskName: name);   // 自分のタスクの上書きは確認なしで通る
            Check(SchedulerService.GetStatus(name).Exists, "自分が登録したタスクは、そのまま上書きできる");

            // 登録に失敗したときに元へ戻す処理（RegisterXml）で、ログオンの種類とトリガーが変わらない
            using (var ts = new TaskService())
            {
                var registry = new SchedulerService.WindowsTaskRegistry(ts);
                string original = registry.ReadXml(name)!;
                bool Restored()
                {
                    using var task = ts.FindTask(name);
                    return task != null && task.Xml == original && task.Definition.Principal.LogonType == TaskLogonType.InteractiveToken &&
                           task.Definition.Triggers.Count == 1 && task.Definition.Triggers[0] is LogonTrigger;
                }
                registry.Delete(name);
                registry.RegisterXml(name, original);
                Check(Restored(), "削除したタスクを元に戻しても、InteractiveToken・サインイン時のトリガーを含む定義が変わらない");

                SchedulerService.Register(new ScheduleConfig { Frequency = "毎日", Time = new TimeSpan(3, 0, 0), RunWithHighestPrivileges = false }, exe, taskName: name);
                Check(registry.ReadXml(name) != original, "元に戻す前は、別の内容で上書きされている");
                registry.RegisterXml(name, original);
                Check(Restored(), "上書きしたタスクも、元の定義に戻せる");
            }

            Check(SchedulerService.Unregister(name), "解除するとタスクを削除する");
            Check(!SchedulerService.GetStatus(name).Exists, "解除後は未登録になる");
            Check(!SchedulerService.Unregister(name), "未登録のときの解除は何もしない（false）");
        }
        finally
        {
            try { SchedulerService.Unregister(name); } catch { }
        }
    }

    private static void SchedulerPerUserTaskNameAndMigration()
    {
        string? sid = WindowsIdentity.GetCurrent().User?.Value;
        string current = SchedulerService.TaskName;
        Check(current.StartsWith("FilesBackupAutoTask_") && current != SchedulerService.LegacyTaskName,
            $"タスク名は PC 共通の旧名ではなくユーザーごとの名前（{current}）");
        Check(!string.IsNullOrWhiteSpace(sid) ? current == "FilesBackupAutoTask_" + sid : current.Length > "FilesBackupAutoTask_".Length,
            "タスク名にこのユーザーの SID（SID が無ければアカウントの識別子）を含める");

        string alice = SchedulerService.GetTaskNameForUser("S-1-5-21-1000", @"PC\alice");
        string bob = SchedulerService.GetTaskNameForUser("S-1-5-21-2000", @"PC\bob");
        Check(alice == "FilesBackupAutoTask_S-1-5-21-1000" && alice != bob, "ユーザー（SID）ごとに違うタスク名になる");
        string weird = SchedulerService.GetTaskNameForUser("S-1-5-21-1/2 3", "");
        Check(weird == "FilesBackupAutoTask_S-1-5-21-1_2_3", $"SID にタスク名で使えない文字があれば置き換える（{weird}）");

        string noSid1 = SchedulerService.GetTaskNameForUser(null, @"PC\alice");
        string noSid2 = SchedulerService.GetTaskNameForUser("", @"PC\alice");
        string noSid3 = SchedulerService.GetTaskNameForUser("   ", @"PC\bob");
        Check(noSid1 == noSid2 && noSid1 != noSid3 && noSid1.StartsWith("FilesBackupAutoTask_") &&
              noSid1 == SchedulerService.GetTaskNameForUser(null, @"PC\alice"),
            $"SID が無いときはアカウント名とハッシュで区別する（{noSid1} / {noSid3}）");

        string exe = Environment.ProcessPath ?? "FilesBackup.exe";
        var onStart = new ScheduleConfig { Frequency = "起動時", RunWithHighestPrivileges = false, AcPowerOnly = false };
        string id = Guid.NewGuid().ToString("N")[..8];
        string newName = "FilesBackupTestNew_" + id;
        string legacyName = "FilesBackupTestLegacy_" + id;
        string untouchedLegacy = "FilesBackupTestLegacyStay_" + id;
        string failedName = "FilesBackupTestNewFail_" + id;
        string otherExeLegacy = "FilesBackupTestLegacyOtherExe_" + id;
        string duplicateLegacy = "FilesBackupTestLegacyDup_" + id;
        try
        {
            // 以前の版の PC 共通タスクを、このユーザーの新しいタスク名に移行する
            SchedulerService.Register(onStart, exe, taskName: legacyName);
            SchedulerService.Register(onStart, exe, taskName: newName, legacyTaskName: legacyName);
            var status = SchedulerService.GetStatus(newName);
            Check(status.Exists && status.TaskName == newName && !SchedulerService.GetStatus(legacyName).Exists,
                "新しいタスクを登録してから旧タスク名のタスクを削除する");
            Check(!SchedulerService.GetStatus(legacyName).Exists && SchedulerService.GetStatus(newName).Exists,
                "移行後は新しいタスクだけが残る");

            // 旧タスクが別の場所の FilesBackup（ポータブル版など）を起動するなら削除しない
            string otherExe = Path.Combine(_root, "OtherFilesBackup", "FilesBackup.exe");
            SchedulerService.Register(onStart, otherExe, taskName: otherExeLegacy);
            SchedulerService.Register(onStart, exe, taskName: newName, legacyTaskName: otherExeLegacy);
            Check(SchedulerService.GetStatus(newName).Exists && SchedulerService.GetStatus(otherExeLegacy).Exists,
                "旧タスクの実行ファイルが今登録するものと違えば削除しない");
            Check(!SchedulerService.GetStatus(newName, otherExeLegacy).LegacyTaskRemaining,
                "別の実行ファイルの旧タスクは、保存で削除を再試行できるとは案内しない");

            // 旧タスクの削除に失敗して同じ exe のタスクが新旧残った場合は状態で警告する
            SchedulerService.Register(onStart, exe, taskName: duplicateLegacy);
            SchedulerService.Register(onStart, exe, taskName: newName);
            Check(SchedulerService.GetStatus(newName, duplicateLegacy).LegacyTaskRemaining,
                "同じ exe を起動する新旧のタスクが両方残っていれば警告する");

            // テスト用にタスク名を指定したときは、実環境の旧タスク名には触れない
            SchedulerService.Register(onStart, exe, taskName: untouchedLegacy);
            SchedulerService.Register(onStart, exe, taskName: newName);
            Check(SchedulerService.GetStatus(untouchedLegacy).Exists,
                "テスト用のタスク名を指定したときは、旧タスクを勝手に削除しない");

            // 新しいタスクの登録に失敗したら旧タスクは消さない
            bool threw = false;
            try
            {
                SchedulerService.Register(new ScheduleConfig { Frequency = "毎週" }, exe,
                    taskName: failedName, legacyTaskName: untouchedLegacy);
            }
            catch (InvalidOperationException) { threw = true; }
            Check(threw && !SchedulerService.GetStatus(failedName).Exists && SchedulerService.GetStatus(untouchedLegacy).Exists,
                "新しいタスクを登録できなかったときは旧タスクを残す");
        }
        finally
        {
            foreach (string name in new[] { newName, legacyName, untouchedLegacy, failedName, otherExeLegacy, duplicateLegacy })
            {
                try { SchedulerService.Unregister(name); } catch { }
            }
        }
    }

    private static void Restore()
    {
        string src = D("rs_src"), dst = D("rs_dst");
        var t0 = DateTime.UtcNow.AddHours(-2);
        F(Path.Combine(src, "doc.txt"), "v1", t0);
        F(Path.Combine(src, "sub", "x.txt"), "x1", t0);
        M(new[] { (src, dst) }).ExecuteAllWithResult();
        File.WriteAllText(Path.Combine(src, "doc.txt"), "v2-longer");
        M(new[] { (src, dst) }).ExecuteAllWithResult();   // v1 は前の版に残る

        var snaps = RestoreService.ListSnapshots(dst);
        Check(snaps.Count == 2 && snaps[0].When == null && snaps[1].When != null, "今のバックアップと前の版の時点を一覧にする");
        var versions = RestoreService.FindVersionsOf(dst, "doc.txt");
        Check(versions.Count == 2 && File.ReadAllText(versions[1].File.FullName) == "v1", "ファイルの版を一覧にする");

        // 前の版を元の場所に戻す：今のファイルは名前を変えて残る
        var outcome = RestoreService.Restore(new[] { versions[1].File.FullName }, versions[1].Snapshot.Root, src, keepExisting: true, CancellationToken.None);
        Check(outcome.Files == 1 && outcome.Renamed == 1 && File.ReadAllText(Path.Combine(src, "doc.txt")) == "v1", "前の版を元の場所に戻す");
        Check(Directory.GetFiles(src, "doc (復元前 *).txt").Length == 1, "戻す先にあったファイルは名前を変えて残す");

        // 今のバックアップからフォルダごと別の場所に戻す（前の版のフォルダは戻さない）
        string other = Path.Combine(_root, "rs_other");
        var all = RestoreService.Restore(new[] { dst }, dst, other, keepExisting: true, CancellationToken.None);
        Check(File.ReadAllText(Path.Combine(other, "doc.txt")) == "v2-longer" && File.Exists(Path.Combine(other, "sub", "x.txt")) &&
              !Directory.Exists(Path.Combine(other, BackupManager.VersionsFolderName)) && all.Errors == 0,
            "フォルダごと戻す（前の版のフォルダは含めない）");

        bool refused;
        try { RestoreService.Restore(new[] { Path.Combine(dst, "doc.txt") }, dst, Path.Combine(dst, "inner"), true, CancellationToken.None); refused = false; }
        catch (ArgumentException) { refused = true; }
        Check(refused, "バックアップの中には戻さない");
    }

    private static void RestoreSafety()
    {
        // 1. 時点のフォルダがドライブ文字、戻す項目が実際のパス（UNC など）と書き方が混ざっていても、
        //    バックアップの中のファイル自身を戻す先にしない
        char free = UnusedDriveLetter();
        var saved = NetworkPaths.Remembered.ToDictionary(kv => kv.Key, kv => kv.Value);
        var savedSource = NetworkPaths.Source;
        string mixedDst = D("rsm_dst"), mixedTarget = D("rsm_target");
        F(Path.Combine(mixedDst, "a.txt"), "backup");
        F(Path.Combine(mixedTarget, "a.txt"), "current");
        try
        {
            NetworkPaths.Source = new FakeMappings().Set(free, new(Persistent: _root));
            NetworkPaths.SetRemembered(new Dictionary<string, string> { [free.ToString()] = _root });
            var mixed = RestoreService.Restore(new[] { Path.Combine(mixedDst, "a.txt") }, $@"{free}:\rsm_dst", mixedTarget, keepExisting: true, CancellationToken.None);
            Check(File.Exists(Path.Combine(mixedDst, "a.txt")) && File.ReadAllText(Path.Combine(mixedDst, "a.txt")) == "backup" &&
                  Directory.GetFiles(mixedDst, "a (復元前 *).txt").Length == 0,
                "パスの書き方が混ざっても、バックアップの中のファイルを動かさない");
            Check(mixed.Files == 1 && File.ReadAllText(Path.Combine(mixedTarget, "a.txt")) == "backup", "パスの書き方が混ざっても、戻す先に戻す");
        }
        finally
        {
            NetworkPaths.Source = savedSource;
            NetworkPaths.SetRemembered(saved);
        }

        // 2. 戻す途中でコピーに失敗したら、名前を変えた既存のファイルを元に戻す
        string failSnap = D("rsf_snap"), failTarget = D("rsf_target");
        F(Path.Combine(failSnap, "locked.txt"), "from backup");
        F(Path.Combine(failTarget, "locked.txt"), "keep me");
        RestoreService.RestoreOutcome failed;
        using (new FileStream(Path.Combine(failSnap, "locked.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            failed = RestoreService.Restore(new[] { Path.Combine(failSnap, "locked.txt") }, failSnap, failTarget, keepExisting: true, CancellationToken.None);
        Check(failed.Errors == 1 && failed.Files == 0 && failed.Renamed == 0, $"コピーできなければエラーとして数える（エラー {failed.Errors} 件・戻した {failed.Files} 件・名前を変えた {failed.Renamed} 件）");
        Check(File.Exists(Path.Combine(failTarget, "locked.txt")) && File.ReadAllText(Path.Combine(failTarget, "locked.txt")) == "keep me",
            "コピーに失敗したら、戻す先にあったファイルをそのまま残す");
        Check(Directory.GetFiles(failTarget).Length == 1, "失敗しても、退避したファイルや作りかけのファイルを残さない");

        // 3. 同じ秒に2回戻しても、前に退避したファイルを上書きしない
        string twiceSnap = D("rst_snap"), twiceTarget = D("rst_target");
        F(Path.Combine(twiceSnap, "b.txt"), "from backup");
        F(Path.Combine(twiceTarget, "b.txt"), "original");
        RestoreService.Restore(new[] { Path.Combine(twiceSnap, "b.txt") }, twiceSnap, twiceTarget, keepExisting: true, CancellationToken.None);
        RestoreService.Restore(new[] { Path.Combine(twiceSnap, "b.txt") }, twiceSnap, twiceTarget, keepExisting: true, CancellationToken.None);
        var kept = Directory.GetFiles(twiceTarget, "b (復元前 *).txt");
        Check(kept.Length == 2 && kept.Any(k => File.ReadAllText(k) == "original"), $"退避したファイルを上書きしない（{kept.Length} 個）");

        // 4. 循環するジャンクションや、時点のフォルダの外を指すジャンクションは辿らない
        string linkSnap = D("rsl_snap"), linkTarget = Path.Combine(_root, "rsl_target"), outside = D("rsl_outside");
        F(Path.Combine(linkSnap, "sub", "c.txt"), "c");
        F(Path.Combine(outside, "secret.txt"), "outside");
        string loopLink = Path.Combine(linkSnap, "sub", "loop"), extLink = Path.Combine(linkSnap, "ext");
        Junction(loopLink, linkSnap);
        Junction(extLink, outside);
        try
        {
            var linked = RestoreService.Restore(new[] { linkSnap }, linkSnap, linkTarget, keepExisting: true, CancellationToken.None);
            Check(File.Exists(Path.Combine(linkTarget, "sub", "c.txt")) && !Directory.Exists(Path.Combine(linkTarget, "sub", "loop")),
                "循環するジャンクションを辿らない");
            Check(!File.Exists(Path.Combine(linkTarget, "ext", "secret.txt")) && linked.SkippedLinks == 2, $"時点のフォルダの外を指すジャンクションを辿らない（スキップ {linked.SkippedLinks} 個）");
            var direct = RestoreService.Restore(new[] { extLink }, linkSnap, linkTarget, keepExisting: true, CancellationToken.None);
            Check(direct.Files == 0 && direct.SkippedLinks == 1 && !File.Exists(Path.Combine(linkTarget, "ext", "secret.txt")), "選んだ項目がジャンクションでも辿らない");
        }
        finally
        {
            // 循環するジャンクションは後片付けで辿らないよう、先にリンクだけ消す
            if (Directory.Exists(loopLink)) Directory.Delete(loopLink);
            if (Directory.Exists(extLink)) Directory.Delete(extLink);
        }

        // 5. 読み取り専用のファイルを戻しても、一時ファイルを残さない
        string roSnap = D("rsr_snap"), roTarget = D("rsr_target");
        string ro = F(Path.Combine(roSnap, "ro.txt"), "read only");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var roOutcome = RestoreService.Restore(new[] { ro }, roSnap, roTarget, keepExisting: false, CancellationToken.None);
        Check(roOutcome.Files == 1 && File.ReadAllText(Path.Combine(roTarget, "ro.txt")) == "read only" &&
              Directory.GetFiles(roTarget, "~fbrestore-*").Length == 0, "読み取り専用のファイルも戻し、一時ファイルを残さない");
        File.SetAttributes(ro, FileAttributes.Normal);
        File.SetAttributes(Path.Combine(roTarget, "ro.txt"), FileAttributes.Normal);

        // 5b. 一時ファイルへのコピーは終わったが、既存ファイルの置き換えに失敗した場合:
        //     既存ファイルの内容と属性をそのまま残し、一時ファイルも残さない
        string replaceSnap = D("rsx_snap"), replaceTarget = D("rsx_target");
        F(Path.Combine(replaceSnap, "keep.txt"), "from backup");
        string existingFile = F(Path.Combine(replaceTarget, "keep.txt"), "current data");
        File.SetAttributes(existingFile, FileAttributes.ReadOnly | FileAttributes.Hidden);
        RestoreService.RestoreOutcome replaceFailed;
        // 読み取りは許すが削除は許さない開き方にして、一時ファイルからの置き換えだけを失敗させる
        using (new FileStream(existingFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            replaceFailed = RestoreService.Restore(new[] { Path.Combine(replaceSnap, "keep.txt") }, replaceSnap, replaceTarget, keepExisting: false, CancellationToken.None);
        Check(replaceFailed.Errors == 1 && replaceFailed.Files == 0 && File.ReadAllText(existingFile) == "current data",
            $"置き換えに失敗したら既存ファイルの内容を残す（エラー {replaceFailed.Errors} 件・戻した {replaceFailed.Files} 件）");
        Check((File.GetAttributes(existingFile) & (FileAttributes.ReadOnly | FileAttributes.Hidden)) == (FileAttributes.ReadOnly | FileAttributes.Hidden),
            "置き換えに失敗したら既存ファイルの属性も元に戻す");
        Check(Directory.GetFiles(replaceTarget, "~fbrestore-*").Length == 0, "置き換えに失敗しても一時ファイルを残さない");
        File.SetAttributes(existingFile, FileAttributes.Normal);

        // 6. コピー先がドライブ直下（E:\ など）でも戻せる（今のフォルダがそのドライブにあっても、相対パスを取り違えない）
        string driveSnap = D("rsd_snap"), driveTarget = D("rsd_target");
        F(Path.Combine(driveSnap, "sub", "d.txt"), "drive root");
        char letter = UnusedDriveLetter();
        string savedCwd = Environment.CurrentDirectory;
        if (!RunSubst($"{letter}: \"{driveSnap}\""))
        {
            Console.WriteLine("SKIP  ドライブ直下からの復元（subst が使えない環境）");
            return;
        }
        try
        {
            Environment.CurrentDirectory = $@"{letter}:\sub";
            var fromRoot = RestoreService.Restore(new[] { $@"{letter}:\sub\d.txt" }, $@"{letter}:\", driveTarget, keepExisting: true, CancellationToken.None);
            Check(fromRoot.Files == 1 && fromRoot.Errors == 0 && File.Exists(Path.Combine(driveTarget, "sub", "d.txt")),
                $"ドライブ直下のバックアップから戻す（戻した {fromRoot.Files} 件・エラー {fromRoot.Errors} 件）");
        }
        finally
        {
            Environment.CurrentDirectory = savedCwd;
            RunSubst($"{letter}: /d");
        }
    }

    private static bool RunSubst(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("subst.exe", args) { CreateNoWindow = true, UseShellExecute = false })!;
            p.WaitForExit(10_000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void RestoreTargetGuard()
    {
        // 復元画面で読み込んだ設定と、今の設定が食い違えば戻さない（並べ替え・削除・編集の後に別の設定のコピー元へ戻さない）
        var a = new BackupTask { Source = @"C:\A", Destination = @"E:\BackupA" };
        var b = new BackupTask { Source = @"C:\B", Destination = @"E:\BackupB" };
        var loaded = new RestoreService.RestoreTarget(0, a.Source, a.Destination);
        Check(loaded.Matches(new List<BackupTask> { a, b }), "読み込んだときと同じ設定なら戻せる");
        Check(!loaded.Matches(new List<BackupTask> { b, a }), "並べ替えた後は、同じ位置の別の設定に戻さない");
        Check(!new RestoreService.RestoreTarget(1, b.Source, b.Destination).Matches(new List<BackupTask> { a }), "削除して件数が減っても例外にならず、戻さない");
        Check(!loaded.Matches(new List<BackupTask> { new() { Source = @"C:\A2", Destination = a.Destination }, b }), "コピー元を書き換えた後は戻さない");
        Check(!new RestoreService.RestoreTarget(-1, "", "").Matches(new List<BackupTask> { a }), "未選択なら戻さない");

        // 画面でコピー元を書き換えただけ（未保存）の設定は、保存済みの設定と食い違うので「元の場所に戻す」に使わない
        var edited = new RestoreService.RestoreTarget(0, @"C:\Edited", a.Destination);
        Check(loaded.IsSaved(new[] { b, a }), "保存済みの設定にある組なら、元の場所に戻せる");
        Check(!edited.IsSaved(new[] { a, b }), "未保存の編集で変わったコピー元には戻さない");

        string dst = D("rtg_dst"), other = D("rtg_other");
        Check(RestoreService.SnapshotBelongsTo(dst, dst), "今のバックアップはそのコピー先の時点");
        Check(RestoreService.SnapshotBelongsTo(Path.Combine(dst, BackupManager.VersionsFolderName, "2026-01-01_000000"), dst), "前の版のフォルダもそのコピー先の時点");
        Check(!RestoreService.SnapshotBelongsTo(other, dst), "別の設定のコピー先の時点は、そのコピー先の時点ではない");
        Check(!RestoreService.SnapshotBelongsTo(dst + "2", dst), "名前の前方が同じだけのフォルダは別のコピー先");
        Check(!RestoreService.SnapshotBelongsTo("", dst), "空のパスは対象外");
    }

    // ================= データ消失の修正（#22 #23 #24 #28） =================

    private static void MirrorEmptyDriveRoot()
    {
        // 空のドライブにも Windows が作るフォルダだけがある状態を、subst で作ったドライブ直下で再現する
        string root = D("drv_root");
        foreach (var name in new[] { "System Volume Information", "$RECYCLE.BIN" })
        {
            string dir = Path.Combine(root, name);
            F(Path.Combine(dir, "sys.dat"), "system");
            File.SetAttributes(dir, FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System);
        }
        string dst = D("drv_dst");
        string photo = F(Path.Combine(dst, "photo.jpg"), "precious");
        string doc = F(Path.Combine(dst, "docs", "a.txt"), "precious");

        char letter = UnusedDriveLetter();
        if (!Subst(letter, root))
        {
            Console.WriteLine("SKIP  ドライブ直下の再現（subst が使えない）");
            return;
        }
        try
        {
            string srcRoot = $"{letter}:\\";
            var opt = new BackupOptions { MirrorMode = true, KeepVersions = false, UseShadowCopy = false };
            var r1 = M(new[] { (srcRoot, dst) }, options: opt).ExecuteAllWithResult();
            Check(File.Exists(photo) && File.Exists(doc) && r1.FilesDeleted == 0 && r1.Errors >= 1,
                $"ドライブ直下にシステムのフォルダしかなければ削除しない（削除 {r1.FilesDeleted} 件, エラー {r1.Errors} 件）");

            // 除外設定に当たるファイルしかない場合も、コピー元は空とみなす
            F(Path.Combine(root, "cache.tmp"), "t");
            var r2 = M(new[] { (srcRoot, dst) }, new IgnoreConfig { Extensions = { ".tmp" } }, opt).ExecuteAllWithResult();
            Check(File.Exists(photo) && File.Exists(doc) && r2.FilesDeleted == 0,
                $"除外したファイルしかなければ削除しない（削除 {r2.FilesDeleted} 件）");

            // 実際にファイルがあれば、ミラーは今までどおり削除する
            F(Path.Combine(root, "real.txt"), "r");
            var r3 = M(new[] { (srcRoot, dst) }, options: opt).ExecuteAllWithResult();
            Check(!File.Exists(photo) && File.Exists(Path.Combine(dst, "real.txt")) &&
                  !Directory.Exists(Path.Combine(dst, "System Volume Information")),
                $"コピーするファイルがあればミラー削除する（削除 {r3.FilesDeleted} 件）");
        }
        finally
        {
            Subst(letter, null);
        }
    }

    private static void MirrorUnreadableDir()
    {
        string src = D("ur_src"), dst = D("ur_dst");
        F(Path.Combine(src, "keep.txt"), "k");
        string locked = Path.Combine(src, "locked");
        F(Path.Combine(locked, "inner.txt"), "i");
        var opt = new BackupOptions { MirrorMode = true, KeepVersions = false, UseShadowCopy = false };
        M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        string extra = F(Path.Combine(dst, "locked", "only_in_backup.txt"), "b");

        AddDeny(locked, FileSystemRights.ListDirectory);
        try
        {
            var r = M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
            Check(File.Exists(Path.Combine(dst, "locked", "inner.txt")) && File.Exists(extra) && r.FilesDeleted == 0 &&
                  r.TaskResults[0].Message.Contains("読み取れないフォルダ 1 件"),
                $"読めないコピー元フォルダに対応するコピー先は削除しない（削除 {r.FilesDeleted} 件）");
        }
        finally
        {
            RemoveDeny(locked, FileSystemRights.ListDirectory);
        }
    }

    private static void VersionStampCalendar()
    {
        string src = D("cal_src"), dst = D("cal_dst");
        F(Path.Combine(src, "a.txt"), "v1", DateTime.UtcNow.AddHours(-2));
        var opt = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, UseShadowCopy = false };
        M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        F(Path.Combine(src, "a.txt"), "v2-new", DateTime.UtcNow);

        var saved = CultureInfo.CurrentCulture;
        var japanese = (CultureInfo)CultureInfo.GetCultureInfo("ja-JP").Clone();
        japanese.DateTimeFormat.Calendar = new JapaneseCalendar();
        Check(DateTime.Now.ToString("yyyy", japanese) != DateTime.Now.ToString("yyyy", CultureInfo.InvariantCulture),
            $"和暦では年が西暦と違う（{DateTime.Now.ToString("yyyy", japanese)}）");
        try
        {
            CultureInfo.CurrentCulture = japanese;
            M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }

        string vroot = Path.Combine(dst, BackupManager.VersionsFolderName);
        var stamps = Directory.Exists(vroot) ? Directory.GetDirectories(vroot).Select(Path.GetFileName).ToList() : new List<string?>();
        Check(stamps.Count == 1 && stamps[0]!.StartsWith(DateTime.Now.ToString("yyyy-", CultureInfo.InvariantCulture)) &&
              File.ReadAllText(Path.Combine(vroot, stamps[0]!, "a.txt")) == "v1",
            $"和暦でも前の版を西暦の日時で残し、すぐに消さない（{string.Join(", ", stamps)}）");
        Check(RestoreService.ListSnapshots(dst).Count == 2, "和暦で作った前の版も復元の一覧に出る");
    }

    private static void LegacyVersionFolders()
    {
        var now = new DateTime(2026, 12, 18, 15, 0, 0);

        // 名前の判定（西暦の標準形式・旧形式・曖昧・通常のフォルダ）
        var standard = VersionFolders.Classify("2026-12-18_140000", now, now);
        Check(standard.Kind == VersionFolderKind.Standard && standard.Timestamp == new DateTime(2026, 12, 18, 14, 0, 0),
            "西暦の標準形式は世代フォルダとして日時を読み取る");
        Check(VersionFolders.Classify("08-12-18_140000", now, now).Kind == VersionFolderKind.Legacy,
            "和暦の 2 桁の年で作られた世代フォルダを旧形式として判定する");
        Check(VersionFolders.Classify("115-12-18_140000", now, now).Kind == VersionFolderKind.Legacy,
            "民国暦の 3 桁の年で作られた世代フォルダを旧形式として判定する");
        Check(VersionFolders.Classify("תשפ״ז-ד׳-ח׳_140000", now, now).Kind == VersionFolderKind.Legacy &&
              VersionFolders.Classify("תשפ\"ז-ד'-ח'_140000", now, now).Kind == VersionFolderKind.Legacy,
            "ヘブライ暦の文字で作られた世代フォルダを旧形式として判定する");
        Check(VersionFolders.Classify("2569-12-18_140000", now, now).Kind == VersionFolderKind.Ambiguous,
            "仏暦など未来の西暦として読める世代フォルダは削除対象にしない");
        Check(VersionFolders.Classify("1448-07-09_140000", now, now).Kind == VersionFolderKind.Ambiguous &&
              VersionFolders.Classify("1448-07-09_140000", now).Kind == VersionFolderKind.Ambiguous &&
              VersionFolders.Classify("1405-09-27_140000", now, now).Kind == VersionFolderKind.Ambiguous,
            "ヒジュラ暦・ペルシャ暦など古い西暦と紛らわしい世代フォルダは削除対象にしない");
        string[] normalNames = { "notes", "2026-12-18", "2026-02-30_000000", "2026-12-18_250000", "123-13-01_000000", "notes_140000" };
        Check(normalNames.All(n => VersionFolders.Classify(n, now, now).Kind == VersionFolderKind.NotVersionFolder),
            "日時として解釈できない通常のフォルダは世代フォルダとして扱わない");

        // 実際のバックアップでの整理と復元
        string src = D("lv_src"), dst = D("lv_dst");
        F(Path.Combine(src, "a.txt"), "before", DateTime.UtcNow.AddHours(-2));
        var opt = new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, UseShadowCopy = false };
        M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        F(Path.Combine(src, "a.txt"), "after", DateTime.UtcNow);

        string vroot = Path.Combine(dst, BackupManager.VersionsFolderName);
        string oldStandard = Path.Combine(vroot, "2000-01-01_000000");
        F(Path.Combine(oldStandard, "old.txt"), "old-standard");
        string jpLegacy = Path.Combine(vroot, "08-12-18_140000");
        F(Path.Combine(jpLegacy, "legacy.txt"), "from-japanese-era");
        string hebrewLegacy = Path.Combine(vroot, "תשפ״ז-ד׳-ח׳_140000");
        F(Path.Combine(hebrewLegacy, "hebrew.txt"), "from-hebrew-calendar");
        string hijri = Path.Combine(vroot, "1448-07-09_140000");
        F(Path.Combine(hijri, "hijri.txt"), "from-hijri");
        string thai = Path.Combine(vroot, "2569-12-18_140000");
        F(Path.Combine(thai, "thai.txt"), "from-thai");
        string normal = Path.Combine(vroot, "notes");
        F(Path.Combine(normal, "keep.txt"), "not-a-version");
        string invalid = Path.Combine(vroot, "2026-02-30_000000");
        F(Path.Combine(invalid, "x.txt"), "invalid-timestamp");

        var r = M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        Check(r.Errors == 0, $"旧形式の世代フォルダがあってもバックアップは成功する（エラー {r.Errors} 件）");
        Check(!Directory.Exists(oldStandard), "保持期間を過ぎた西暦の世代フォルダは従来どおり削除する");
        Check(Directory.Exists(jpLegacy) && File.ReadAllText(Path.Combine(jpLegacy, "legacy.txt")) == "from-japanese-era" &&
              Directory.Exists(hebrewLegacy) && File.ReadAllText(Path.Combine(hebrewLegacy, "hebrew.txt")) == "from-hebrew-calendar",
            "和暦・ヘブライ暦の旧形式の世代フォルダは削除しない");
        Check(Directory.Exists(hijri) && Directory.Exists(thai),
            "ヒジュラ暦・仏暦など日時を安全に確定できない世代フォルダは削除しない");
        Check(Directory.Exists(normal) && Directory.Exists(invalid),
            "世代フォルダではない通常のフォルダには触れない");

        var snaps = RestoreService.ListSnapshots(dst);
        Check(snaps.Count == 6 && snaps.Any(s => s.Root == jpLegacy && s.Label.Contains("08-12-18_140000")) &&
              snaps.Any(s => s.Root == hebrewLegacy && s.Label.Contains("תשפ״ז-ד׳-ח׳_140000")) &&
              snaps.Any(s => s.Root == hijri) && snaps.Any(s => s.Root == thai),
            $"旧形式・日時を確定できない世代フォルダも復元の一覧に表示する（{snaps.Count} 件）");
        Check(snaps.All(s => s.Root != normal && s.Root != invalid),
            "世代フォルダではない通常のフォルダは復元の一覧に出さない");

        var versions = RestoreService.FindVersionsOf(dst, "legacy.txt");
        Check(versions.Count == 1 && versions[0].Snapshot.Root == jpLegacy,
            "旧形式の世代フォルダ内のファイルも復元の版として一覧に出る");
        string target = D("lv_restore");
        var outcome = RestoreService.Restore(new[] { versions[0].File.FullName }, versions[0].Snapshot.Root, target,
            keepExisting: true, CancellationToken.None);
        Check(outcome.Files == 1 && outcome.Errors == 0 &&
              File.ReadAllText(Path.Combine(target, "legacy.txt")) == "from-japanese-era",
            "旧形式の世代フォルダからファイルを戻せる");
    }

    private static void PruneWhenHiddenFails()
    {
        string src = D("ph_src"), dst = D("ph_dst");
        F(Path.Combine(src, "a.txt"), "x");
        string vroot = Path.Combine(dst, BackupManager.VersionsFolderName);
        string old = Path.Combine(vroot, "2000-01-01_000000");
        F(Path.Combine(old, "old.txt"), "old");

        AddDeny(vroot, FileSystemRights.WriteAttributes);
        try
        {
            bool denied;
            try { File.SetAttributes(vroot, FileAttributes.Directory | FileAttributes.Hidden); denied = false; }
            catch (UnauthorizedAccessException) { denied = true; }
            if (!denied)
            {
                File.SetAttributes(vroot, FileAttributes.Directory);
                Console.WriteLine("SKIP  隠し属性の失敗を再現できない");
                return;
            }

            var r = M(new[] { (src, dst) }, options: new BackupOptions { KeepVersions = true, VersionRetentionDays = 30, UseShadowCopy = false })
                .ExecuteAllWithResult();
            Check(!Directory.Exists(old) && File.Exists(Path.Combine(dst, "a.txt")),
                "版フォルダを隠しにできなくても、保持期間を過ぎた版を削除する");
        }
        finally
        {
            RemoveDeny(vroot, FileSystemRights.WriteAttributes);
        }
    }

    private static void CopyFailureKeepsExisting()
    {
        var data = new byte[4 << 20];
        new Random(2).NextBytes(data);
        foreach (bool keepVersions in new[] { false, true })
        {
            string src = D($"cf_src_{keepVersions}"), dst = D($"cf_dst_{keepVersions}");
            File.WriteAllBytes(Path.Combine(src, "big.bin"), data);
            string existing = F(Path.Combine(dst, "big.bin"), "old-good-backup", DateTime.UtcNow.AddDays(-1));

            // 速さの上限で 4 秒かかるコピーを、途中で中止する
            using var cts = new CancellationTokenSource();
            var m = M(new[] { (src, dst) }, options: new BackupOptions
            {
                KeepVersions = keepVersions, MaxBytesPerSecond = 1 << 20, MaxDegreeOfParallelism = 1, UseShadowCopy = false,
            });
            var task = Task.Run(() => m.ExecuteAllWithResult(cts.Token));
            Thread.Sleep(1200);
            cts.Cancel();
            var r = task.Result;

            var leftovers = Directory.GetFiles(dst, "*", SearchOption.AllDirectories)
                .Where(f => !f.Equals(existing, StringComparison.OrdinalIgnoreCase)).ToList();
            Check(r.Cancelled && File.Exists(existing) && File.ReadAllText(existing) == "old-good-backup",
                $"コピー中に中止しても既存のバックアップはそのまま（世代管理 {(keepVersions ? "オン" : "オフ")}）");
            Check(leftovers.Count == 0, $"作りかけのファイルを残さない（{string.Join(", ", leftovers.Select(Path.GetFileName))}）");
        }
    }

    private static void VersionNotOverwritten()
    {
        var move = typeof(BackupManager).GetMethod("MoveToVersions", BindingFlags.NonPublic | BindingFlags.Static)!;
        string dir = D("vn");
        string current = F(Path.Combine(dir, "cur.txt"), "broken-partial");
        string version = F(Path.Combine(dir, "ver", "cur.txt"), "good-previous");
        bool moved = (bool)move.Invoke(null, new object[] { current, version })!;
        Check(!moved && File.ReadAllText(version) == "good-previous" && File.Exists(current),
            "既にある前の版を上書きしない（再接続後のやり直しで前の版を壊さない）");
    }

    private static void HiddenDestinationOverwrite()
    {
        foreach (long limit in new[] { 0L, 64L << 20 })
        {
            string src = D($"hd_src_{limit}"), dst = D($"hd_dst_{limit}");
            F(Path.Combine(src, "h.txt"), "new-content", DateTime.UtcNow);
            string target = F(Path.Combine(dst, "h.txt"), "old", DateTime.UtcNow.AddDays(-1));
            File.SetAttributes(target, FileAttributes.Hidden | FileAttributes.System);
            var r = M(new[] { (src, dst) }, options: new BackupOptions { KeepVersions = false, MaxBytesPerSecond = limit, UseShadowCopy = false })
                .ExecuteAllWithResult();
            Check(r.Errors == 0 && File.ReadAllText(target) == "new-content",
                $"隠し・システム属性のコピー先を上書きできる（速さの上限 {(limit > 0 ? "あり" : "なし")}, エラー {r.Errors} 件）");
        }

        string snap = D("hr_snap"), restoreTo = D("hr_target");
        F(Path.Combine(snap, "r.txt"), "from-backup");
        string current = F(Path.Combine(restoreTo, "r.txt"), "current");
        File.SetAttributes(current, FileAttributes.Hidden | FileAttributes.System);
        var outcome = RestoreService.Restore(new[] { Path.Combine(snap, "r.txt") }, snap, restoreTo, keepExisting: false, CancellationToken.None);
        Check(outcome.Errors == 0 && File.ReadAllText(current) == "from-backup", "復元で隠し・システム属性のファイルを上書きできる");
    }

    private static void LimiterAttributes()
    {
        string s = D("la_src"), d = D("la_dst");
        string offline = F(Path.Combine(s, "o.txt"), "data");
        File.SetAttributes(offline, FileAttributes.Offline | FileAttributes.Archive);
        string hidden = F(Path.Combine(s, "h.txt"), "data");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.ReadOnly);

        var limiter = new RateLimiter(64L << 20);
        limiter.Copy(offline, Path.Combine(d, "o.txt"), CancellationToken.None);
        limiter.Copy(hidden, Path.Combine(d, "h.txt"), CancellationToken.None);

        if ((File.GetAttributes(offline) & FileAttributes.Offline) != 0)
        {
            var a = File.GetAttributes(Path.Combine(d, "o.txt"));
            Check(File.ReadAllText(Path.Combine(d, "o.txt")) == "data" && !BackupManager.IsOnlineOnly(a),
                $"オフライン属性はコピー先に写さない（{a}）");
        }
        else
        {
            Console.WriteLine("SKIP  オフライン属性を付けられない");
        }
        var h = File.GetAttributes(Path.Combine(d, "h.txt"));
        Check((h & FileAttributes.Hidden) != 0 && (h & FileAttributes.ReadOnly) != 0, $"隠し・読み取り専用は写す（{h}）");
    }

    private static void SharedMutexReopen()
    {
        foreach (string prefix in new[] { "", @"Global\" })
        {
            string name = prefix + "FilesBackupTest_" + Guid.NewGuid().ToString("N");
            Exception? error = null;
            bool excluded = false;
            try
            {
                using var first = SharedMutex.Open(name);
                using var second = SharedMutex.Open(name);
                if (first.WaitOne(0))
                {
                    excluded = !Task.Run(() =>
                    {
                        using var other = SharedMutex.Open(name);
                        bool got = other.WaitOne(0);
                        if (got) other.ReleaseMutex();
                        return got;
                    }).Result;
                    first.ReleaseMutex();
                }
            }
            catch (Exception ex)
            {
                error = ex is AggregateException ae ? ae.InnerException : ex;
            }
            Check(error == null, $"既にあるミューテックスを標準権限でも開き直せる（{(prefix == "" ? "セッション内" : "Global")}: {error?.GetType().Name}）");
            Check(excluded, $"別のスレッドからは取得できない（{(prefix == "" ? "セッション内" : "Global")}）");
        }
        Check(SharedMutex.ScopedName("Lock").StartsWith(@"Global\Lock_") && SharedMutex.ScopedName("Lock") == SharedMutex.ScopedName("Lock"),
            "ロックの名前はデータフォルダごとに Global の名前にする");
    }

    private static void RunLockSameThread()
    {
        using (var held = RunLock.TryAcquire())
        {
            Check(held.Acquired, "ロックを取得");
            Check(RunLock.IsBackupRunning(), "同じスレッドから確かめても実行中");
            using var second = RunLock.TryAcquire();
            Check(!second.Acquired, "同じスレッドからもう一度は取得できない");
        }
        Check(!RunLock.IsBackupRunning(), "解放後は実行中でない");
        using var again = RunLock.TryAcquire();
        Check(again.Acquired, "解放後はもう一度取得できる");
    }

    private static void HistoryNotWiped()
    {
        var saved = Logger.LoadHistory();
        BackupResult Entry(int i) => new() { Timestamp = DateTime.Now.AddMinutes(i - 10), Trigger = "manual" };
        try
        {
            // 1. ウイルス対策ソフトなどが一時的に開いていて読めない
            Logger.SaveHistory(Enumerable.Range(0, 3).Select(Entry).ToList());
            var holder = new FileStream(AppPaths.HistoryPath, FileMode.Open, FileAccess.Read, FileShare.Delete);
            var release = Task.Run(() => { Thread.Sleep(500); holder.Dispose(); });
            Logger.AppendHistory(Entry(3));
            release.Wait();
            int count = Logger.LoadHistory().Count;
            Check(count == 4, $"一時的に読めなくても、過去の履歴を消さずに追記する（{count} 件）");

            // 2. 壊れた履歴は消さずに別名で残し、新しく記録する
            foreach (var f in Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*")) File.Delete(f);
            File.WriteAllText(AppPaths.HistoryPath, "[{ \"broken json");
            Logger.AppendHistory(Entry(4));
            var aside = Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*");
            Check(aside.Length == 1 && File.ReadAllText(aside[0]).Contains("broken json"), "壊れた履歴は別名で残す");
            Check(Logger.LoadHistory().Count == 1, "壊れた履歴の代わりに新しく記録する");
            foreach (var f in aside) File.Delete(f);
        }
        finally
        {
            Logger.SaveHistory(saved);
        }
    }

    private static void HistoryKeepsUsersAccess()
    {
        var saved = Logger.LoadHistory();
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        // 同じファイルのまま上書きしたことを確かめる目印（EnableMachineMode が付ける許可とは別の許可）
        var marker = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        BackupResult Entry(int i) => new() { Timestamp = DateTime.Now.AddMinutes(i - 10), Trigger = "manual" };
        List<FileSystemAccessRule> ExplicitRules() => new FileInfo(AppPaths.HistoryPath).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();
        bool Has(SecurityIdentifier sid, FileSystemRights rights) => ExplicitRules().Any(r =>
            r.AccessControlType == AccessControlType.Allow && sid.Equals(r.IdentityReference) && (r.FileSystemRights & rights) == rights);

        Logger.KeepHistoryFileInPlace = true;   // 管理者運用モードと同じ書き方
        try
        {
            // 1. 壊れた履歴を作り直しても、EnableMachineMode が付けた許可が残る
            foreach (var f in Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*")) File.Delete(f);
            File.WriteAllText(AppPaths.HistoryPath, "[{ \"broken json");
            var info = new FileInfo(AppPaths.HistoryPath);
            var security = info.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(marker, FileSystemRights.ReadData, AccessControlType.Allow));
            info.SetAccessControl(security);

            Logger.AppendHistory(Entry(0));
            var aside = Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*");
            Check(aside.Length == 1 && File.ReadAllText(aside[0]).Contains("broken json"), "管理者運用モードでも壊れた履歴は別名で残す");
            Check(Logger.LoadHistory().Count == 1, "管理者運用モードでも壊れた履歴の代わりに新しく記録する");
            Check(Has(users, FileSystemRights.Modify), "作り直した履歴ファイルに Users の変更の許可が残る");
            Check(Has(marker, FileSystemRights.ReadData), "履歴ファイルを置き換えずにその場で上書きする");
            Logger.AppendHistory(Entry(1));
            Check(Logger.LoadHistory().Count == 2, "作り直した後も続けて記録できる");

            // 2. 履歴ファイルが無くて新しく作った場合も、標準権限から書けるよう許可を付ける
            File.Delete(AppPaths.HistoryPath);
            Logger.AppendHistory(Entry(2));
            Check(Logger.LoadHistory().Count == 1 && Has(users, FileSystemRights.Modify), "新しく作った履歴ファイルにも Users の変更の許可を付ける");

            // 3. 以前の版で許可が消えていても、次に書いたときに付け直す
            security = new FileInfo(AppPaths.HistoryPath).GetAccessControl();
            security.PurgeAccessRules(users);
            new FileInfo(AppPaths.HistoryPath).SetAccessControl(security);
            Check(!Has(users, FileSystemRights.Modify), "（準備）Users の許可を外した");
            Logger.AppendHistory(Entry(3));
            Check(Logger.LoadHistory().Count == 2 && Has(users, FileSystemRights.Modify), "許可が消えた履歴ファイルに書くと付け直す");
            foreach (var f in aside) File.Delete(f);
        }
        finally
        {
            Logger.KeepHistoryFileInPlace = false;
            try { File.Delete(AppPaths.HistoryPath); } catch { }
            Logger.SaveHistory(saved);
        }
    }

    private static void HistoryCorruptAsideNotPiledUp()
    {
        var saved = Logger.LoadHistory();
        Logger.KeepHistoryFileInPlace = true;   // 管理者運用モードと同じ書き方
        try
        {
            foreach (var f in Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*")) File.Delete(f);
            File.WriteAllText(AppPaths.HistoryPath, "[{ \"broken json");
            // 読めるが上書きできない状態にする
            File.SetAttributes(AppPaths.HistoryPath, File.GetAttributes(AppPaths.HistoryPath) | FileAttributes.ReadOnly);

            for (int i = 0; i < 3; i++)
            {
                Logger.AppendHistory(new BackupResult { Timestamp = DateTime.Now, Trigger = "manual" });
                if (i < 2) Thread.Sleep(1100);   // 控えの名前は秒単位なので、別の名前になるよう間を空ける
            }
            Check(Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*").Length == 0, "上書きできない壊れた履歴に繰り返し追記しても控えが増えない");
            Check(File.ReadAllText(AppPaths.HistoryPath).Contains("broken json"), "上書きできない壊れた履歴はそのまま残す");
        }
        finally
        {
            Logger.KeepHistoryFileInPlace = false;
            try
            {
                File.SetAttributes(AppPaths.HistoryPath, File.GetAttributes(AppPaths.HistoryPath) & ~FileAttributes.ReadOnly);
                File.Delete(AppPaths.HistoryPath);
            }
            catch { }
            foreach (var f in Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*"))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
            }
            Logger.SaveHistory(saved);
        }
    }

    private static void HistoryCorruptAsideKeptOnPartialWrite()
    {
        var saved = Logger.LoadHistory();
        var originalWrite = Logger.WriteHistoryInPlace;
        const string broken = "[{ \"broken json that is long enough to be cut in the middle";
        Logger.KeepHistoryFileInPlace = true;   // 管理者運用モードと同じ書き方
        try
        {
            foreach (var f in Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*")) File.Delete(f);
            File.WriteAllText(AppPaths.HistoryPath, broken);

            // 書き込み可否の確認は通るが、書き込みの途中で失敗する（ディスク容量不足など）
            Logger.WriteHistoryInPlace = (path, json) =>
            {
                using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                stream.Write(System.Text.Encoding.UTF8.GetBytes(json[..Math.Min(5, json.Length)]));
                throw new IOException("There is not enough space on the disk.");
            };
            Logger.AppendHistory(new BackupResult { Timestamp = DateTime.Now, Trigger = "manual" });

            Check(!File.ReadAllText(AppPaths.HistoryPath).Contains("broken json"), "（準備）履歴ファイルが書き込みの途中で切り詰められた");
            var aside = Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*");
            Check(aside.Length == 1 && File.ReadAllText(aside[0]) == broken, "書き込みの途中で失敗したときは、壊れた履歴の控えを消さずに残す");

            // 書き込み自体を始められなかった場合（中身が控えと同じ）は、従来どおり控えを消す
            foreach (var f in aside) File.Delete(f);
            File.WriteAllText(AppPaths.HistoryPath, broken);
            Logger.WriteHistoryInPlace = (_, _) => throw new IOException("There is not enough space on the disk.");
            Logger.AppendHistory(new BackupResult { Timestamp = DateTime.Now, Trigger = "manual" });
            Check(File.ReadAllText(AppPaths.HistoryPath) == broken, "（準備）書き込みを始められず、壊れた履歴がそのまま残っている");
            Check(Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*").Length == 0, "壊れた履歴がそのまま残っているときは控えを消す");
        }
        finally
        {
            Logger.WriteHistoryInPlace = originalWrite;
            Logger.KeepHistoryFileInPlace = false;
            try { File.Delete(AppPaths.HistoryPath); } catch { }
            foreach (var f in Directory.GetFiles(AppPaths.DataDir, "history.corrupt-*"))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
            }
            Logger.SaveHistory(saved);
        }
    }

    private static bool Subst(char letter, string? target)
    {
        var p = Process.Start(new ProcessStartInfo("subst.exe", target == null ? $"{letter}: /D" : $"{letter}: \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        p.WaitForExit();
        return p.ExitCode == 0;
    }

    private static FileSystemAccessRule DenyRule(FileSystemRights rights) =>
        new(WindowsIdentity.GetCurrent().User!, rights, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);

    private static void AddDeny(string dir, FileSystemRights rights)
    {
        var info = new DirectoryInfo(dir);
        var security = info.GetAccessControl();
        security.AddAccessRule(DenyRule(rights));
        info.SetAccessControl(security);
    }

    private static void RemoveDeny(string dir, FileSystemRights rights)
    {
        var info = new DirectoryInfo(dir);
        var security = info.GetAccessControl();
        security.RemoveAccessRule(DenyRule(rights));
        info.SetAccessControl(security);
    }

    private static void Junction(string link, string target)
    {
        var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        p.WaitForExit();
    }

    private static void Cleanup()
    {
        try
        {
            // ジャンクションは中身を辿らずリンクだけ消す
            foreach (var dir in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories)
                         .Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0).ToList())
                Directory.Delete(dir);

            foreach (var f in Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            File.SetAttributes(_root, FileAttributes.Directory);

            Directory.Delete(_root, true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"(後片付けに失敗: {ex.Message} / {_root})");
        }
    }

    // ================= テスト =================

    private static void BasicAndIncremental()
    {
        string src = D("t1src"), dst = Path.Combine(_root, "t1dst");
        F(Path.Combine(src, "a.txt"));
        F(Path.Combine(src, "sub", "b.txt"));

        var r1 = M(new[] { (src, dst) }).ExecuteAllWithResult();
        Check(r1.FilesCopied == 2 && File.Exists(Path.Combine(dst, "sub", "b.txt")), $"初回 2件コピー（{r1.FilesCopied}）");

        var r2 = M(new[] { (src, dst) }).ExecuteAllWithResult();
        Check(r2.FilesCopied == 0 && r2.FilesSkipped == 2, $"2回目は差分なし（コピー {r2.FilesCopied}, スキップ {r2.FilesSkipped}）");
        Check(r2.TaskResults[0].FilesScanned == 2, "走査件数を記録");
    }

    private static void MissingSourceContinues()
    {
        string src = D("t2src"), dst = Path.Combine(_root, "t2dst");
        F(Path.Combine(src, "a.txt"));

        var r = M(new[] { (Path.Combine(_root, "no_such_dir"), Path.Combine(_root, "t2x")), (src, dst) }).ExecuteAllWithResult();
        Check(r.TaskResults[0].Status == "スキップ", $"存在しないコピー元はスキップ（{r.TaskResults[0].Status}）");
        Check(!Directory.Exists(Path.Combine(_root, "t2x")), "コピー先を作らない");
        Check(r.TaskResults[1].FilesCopied == 1, "後続のタスクは実行される");
    }

    private static void DestinationInsideSource()
    {
        string src = D("t3src");
        F(Path.Combine(src, "a.txt"));
        string inside = Path.Combine(src, "inside");

        var r = M(new[] { (src, inside) }).ExecuteAllWithResult();
        Check(r.TaskResults[0].Status == "スキップ" && r.Errors == 1, "スキップしてエラーとして記録");
        Check(!Directory.Exists(inside), "コピーしない");
        Check(BackupManager.FindConfigErrors(new[] { new BackupTask { Source = src, Destination = inside } }).Count == 1, "保存時チェックでも検出");

        string winDst = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "bk");
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        Check(BackupManager.FindConfigErrors(new[]
        {
            new BackupTask { Source = src, Destination = winDst },
            new BackupTask { Source = src, Destination = sysRoot },
        }).Count == 2, "Windows フォルダ・システムドライブ直下も検出");
        Check(BackupManager.FindConfigErrors(new[] { new BackupTask { Source = @"E:\", Destination = @"Z:\" } }).Count == 0,
            "ドライブ全体のコピー（E:\\ → Z:\\）は許可");
    }

    private static void JunctionsNotFollowed()
    {
        string src = D("t4src"), outside = D("t4outside"), dst = Path.Combine(_root, "t4dst");
        F(Path.Combine(src, "a.txt"));
        F(Path.Combine(outside, "o.txt"));
        Junction(Path.Combine(src, "link"), outside);

        M(new[] { (src, dst) }).ExecuteAllWithResult();
        Check(!File.Exists(Path.Combine(dst, "link", "o.txt")), "既定では辿らない");

        string dst2 = Path.Combine(_root, "t4dst2");
        M(new[] { (src, dst2) }, options: new BackupOptions { FollowReparsePoints = true }).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(dst2, "link", "o.txt")), "オプションで辿れる");
    }

    private static void IgnoreRules()
    {
        string src = D("t5src"), dst = Path.Combine(_root, "t5dst");
        F(Path.Combine(src, "keep.txt"));
        F(Path.Combine(src, "x.tmp"));
        F(Path.Combine(src, "y.TMP"));
        F(Path.Combine(src, "f.bak"));
        F(Path.Combine(src, "Cache", "c.txt"));
        F(Path.Combine(src, "deep", "Cache", "d.txt"));
        F(Path.Combine(src, ".git", "config"));
        F(Path.Combine(src, "node", ".git", "HEAD"));
        F(Path.Combine(src, "skipme", "s.txt"));
        F(Path.Combine(src, "skipfile.txt"));

        var ignore = new IgnoreConfig
        {
            Paths = { ".tmp", Path.Combine(src, "skipme"), Path.Combine(src, "skipfile.txt"), "**/Cache/**" },   // 旧形式の混在
            Extensions = { "bak" },
            FolderNames = { ".git" },
        };
        var normalized = ignore.Normalize();
        Check(normalized.Extensions.ToHashSet().SetEquals(new[] { ".tmp", ".bak" }) && normalized.Patterns.Count == 1 && normalized.Paths.Count == 2,
            "旧形式の Paths を種類ごとに振り分け");

        var r = M(new[] { (src, dst) }, ignore).ExecuteAllWithResult();
        var copied = Directory.Exists(dst)
            ? Directory.GetFiles(dst, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dst, f)).ToList()
            : new List<string>();
        Check(copied.Count == 1 && copied[0] == "keep.txt", $"keep.txt だけコピー（{string.Join(", ", copied)}）");
    }

    private static void HiddenSystemSkip()
    {
        string src = D("t6src"), dst = Path.Combine(_root, "t6dst");
        F(Path.Combine(src, "v.txt"));
        string hidden = F(Path.Combine(src, "h.txt"));
        File.SetAttributes(hidden, FileAttributes.Hidden);
        string hiddenDir = D(Path.Combine("t6src", "hd"));
        F(Path.Combine(hiddenDir, "in.txt"));
        File.SetAttributes(hiddenDir, FileAttributes.Directory | FileAttributes.Hidden);
        File.SetAttributes(src, FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System);   // ドライブ直下と同じ状態

        var r = M(new[] { (src, dst) }, options: new BackupOptions { SkipHiddenAndSystem = true }).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(dst, "v.txt")), "ルートが隠し属性でもコピーする");
        Check(!File.Exists(Path.Combine(dst, "h.txt")) && !Directory.Exists(Path.Combine(dst, "hd")), "隠しファイル・フォルダはスキップ");
        File.SetAttributes(src, FileAttributes.Directory);
    }

    private static void MirrorDeletesAndProtects()
    {
        string src = D("t7src"), dst = D("t7dst"), outside = D("t7outside");
        F(Path.Combine(src, "a.txt"), "new", DateTime.UtcNow);
        F(Path.Combine(src, "sub", "b.txt"));
        F(Path.Combine(dst, "a.txt"), "old", DateTime.UtcNow.AddHours(-1));
        F(Path.Combine(dst, "extra.txt"));
        F(Path.Combine(dst, "extraDir", "e1.txt"));
        F(Path.Combine(dst, "extraDir", "inner", "e2.txt"));
        F(Path.Combine(dst, "keep.tmp"));
        F(Path.Combine(dst, ".git", "config"));
        F(Path.Combine(outside, "precious.txt"));
        Junction(Path.Combine(dst, "linkInDst"), outside);

        var ignore = new IgnoreConfig { Extensions = { ".tmp" }, FolderNames = { ".git" } };
        var options = new BackupOptions { MirrorMode = true };

        var preview = M(new[] { (src, dst) }, ignore, options).ExecuteAllWithResult(dryRun: true);
        Check(preview.FilesDeleted == 3 && File.Exists(Path.Combine(dst, "extra.txt")), $"プレビューは削除予定だけ数える（{preview.FilesDeleted}件）");

        var r = M(new[] { (src, dst) }, ignore, options).ExecuteAllWithResult();
        Check(r.FilesDeleted == 3, $"不要ファイル3件を削除（{r.FilesDeleted}）");
        Check(!File.Exists(Path.Combine(dst, "extra.txt")) && !Directory.Exists(Path.Combine(dst, "extraDir")), "不要ファイルと空になったフォルダを削除");
        Check(File.ReadAllText(Path.Combine(dst, "a.txt")) == "new" && File.Exists(Path.Combine(dst, "sub", "b.txt")), "コピーは行われる");
        Check(File.Exists(Path.Combine(dst, "keep.tmp")) && File.Exists(Path.Combine(dst, ".git", "config")), "除外対象は削除しない");
        Check(File.Exists(Path.Combine(outside, "precious.txt")), "ジャンクションの先は削除しない");
    }

    private static void MirrorBlockedOnOverlap()
    {
        string srcA = D("t8a"), srcB = D("t8b"), shared = Path.Combine(_root, "t8shared");
        F(Path.Combine(srcA, "a1.txt"));
        F(Path.Combine(srcB, "b1.txt"));

        var tasks = new[] { (srcA, shared), (srcB, shared) };
        var conflicts = BackupManager.FindMirrorConflicts(
            tasks.Select(t => new BackupTask { Source = t.Item1, Destination = t.Item2 }).ToList(), out var blocked);
        Check(blocked.Count == 2 && conflicts.Count > 0, "重なりを検出");

        var r = M(tasks, options: new BackupOptions { MirrorMode = true }).ExecuteAllWithResult();
        Check(r.FilesDeleted == 0 && File.Exists(Path.Combine(shared, "a1.txt")) && File.Exists(Path.Combine(shared, "b1.txt")),
            "互いのファイルを削除しない");

        // D:\ → E:\ と E:\ → Z:\ のように、コピー先が他のコピー元と重なる場合も適用しない
        var chain = new List<BackupTask>
        {
            new() { Source = @"D:\", Destination = @"E:\" },
            new() { Source = @"E:\", Destination = @"Z:\" },
        };
        BackupManager.FindMirrorConflicts(chain, out var chainBlocked);
        Check(chainBlocked.SetEquals(new[] { 0 }), "コピー先が他の設定のコピー元（E:\\）になっている設定は除外");
    }

    private static void MirrorEmptySourceSafety()
    {
        string src = D("t9src"), dst = D("t9dst");
        F(Path.Combine(dst, "z.txt"));

        var r = M(new[] { (src, dst) }, options: new BackupOptions { MirrorMode = true }).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(dst, "z.txt")) && r.Errors >= 1, "コピー元が空なら削除せずエラーを記録");

        // コピー元に空のフォルダしか無い（ファイルが0件）場合も削除しない
        Directory.CreateDirectory(Path.Combine(src, "emptyA", "emptyB"));
        F(Path.Combine(dst, "old", "y.txt"));
        var opt = new BackupOptions { MirrorMode = true, KeepVersions = false, UseShadowCopy = false };
        var r2 = M(new[] { (src, dst) }, options: opt).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(dst, "z.txt")) && File.Exists(Path.Combine(dst, "old", "y.txt")) &&
              r2.FilesDeleted == 0 && r2.Errors >= 1,
            $"空のフォルダだけのコピー元ならミラー削除しない（削除 {r2.FilesDeleted} 件, エラー {r2.Errors} 件）");

        // サブフォルダの中に除外対象のファイルしか無い場合も、コピー対象は0件とみなす
        F(Path.Combine(src, "emptyA", "cache.tmp"), "t");
        F(Path.Combine(src, "skipme", "a.txt"), "t");
        var ignore = new IgnoreConfig { Extensions = { ".tmp" }, FolderNames = { "skipme" } };
        var r3 = M(new[] { (src, dst) }, ignore, opt).ExecuteAllWithResult();
        Check(File.Exists(Path.Combine(dst, "z.txt")) && File.Exists(Path.Combine(dst, "old", "y.txt")) && r3.FilesDeleted == 0,
            $"除外したファイルしか無ければサブフォルダの中でも削除しない（削除 {r3.FilesDeleted} 件）");

        // コピー対象のファイルが1件でもあれば、今までどおりミラー削除する
        F(Path.Combine(src, "emptyA", "emptyB", "real.txt"), "r");
        var r4 = M(new[] { (src, dst) }, ignore, opt).ExecuteAllWithResult();
        Check(!File.Exists(Path.Combine(dst, "z.txt")) && !Directory.Exists(Path.Combine(dst, "old")) &&
              File.Exists(Path.Combine(dst, "emptyA", "emptyB", "real.txt")) && r4.FilesDeleted == 2 && r4.Errors == 0,
            $"コピー対象のファイルが1件あればミラー削除する（削除 {r4.FilesDeleted} 件, エラー {r4.Errors} 件）");
    }

    private static void DryRun()
    {
        string src = D("t10src"), dst = Path.Combine(_root, "t10dst");
        for (int i = 0; i < 5; i++) F(Path.Combine(src, $"f{i}.txt"), new string('a', 100));

        int before = Logger.LoadHistory().Count;
        var r = M(new[] { (src, dst) }).ExecuteAllWithResult(dryRun: true);
        Check(r.FilesCopied == 5 && r.BytesCopied == 500, $"件数と容量を数える（{r.FilesCopied}件, {r.BytesCopied}B）");
        Check(!Directory.Exists(dst), "コピーしない");
        Check(Logger.LoadHistory().Count == before, "履歴に残さない");
    }

    private static void PauseResume()
    {
        string src = D("t11src"), dst = Path.Combine(_root, "t11dst");
        for (int i = 0; i < 50; i++) F(Path.Combine(src, $"f{i}.txt"));

        var m = M(new[] { (src, dst) });
        m.Pause();
        var task = Task.Run(() => m.ExecuteAllWithResult());
        Thread.Sleep(800);
        Check(!task.IsCompleted, "一時停止中は進まない");
        m.Resume();
        var r = task.Result;
        Check(r.FilesCopied == 50, $"再開後に完了（{r.FilesCopied}）");
    }

    private static void Cancel()
    {
        string src = D("t12src"), dst = Path.Combine(_root, "t12dst");
        for (int i = 0; i < 50; i++) F(Path.Combine(src, $"f{i}.txt"));

        var m = M(new[] { (src, dst), (src, Path.Combine(_root, "t12dst2")) });
        using var cts = new CancellationTokenSource();
        m.Pause();
        var task = Task.Run(() => m.ExecuteAllWithResult(cts.Token));
        Thread.Sleep(300);
        cts.Cancel();   // 一時停止中でも中止できる
        var r = task.Result;
        Check(r.Cancelled && r.TaskResults.All(t => t.Status == "中止"), "中止として記録");
        Check(!Directory.Exists(Path.Combine(_root, "t12dst2")), "以降のタスクは実行しない");
    }

    private static void HashCompare()
    {
        string src = D("t13src"), dst = Path.Combine(_root, "t13dst");
        for (int i = 0; i < 10; i++) F(Path.Combine(src, $"f{i}.txt"), $"content {i}");
        M(new[] { (src, dst) }).ExecuteAllWithResult();

        foreach (var f in Directory.GetFiles(src)) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(5));
        var r1 = M(new[] { (src, dst) }, options: new BackupOptions { CompareByHash = true }).ExecuteAllWithResult();
        Check(r1.FilesCopied == 0, $"時刻だけ新しく内容が同じならコピーしない（{r1.FilesCopied}）");

        F(Path.Combine(src, "f0.txt"), "changed!", DateTime.UtcNow.AddMinutes(10));
        var r2 = M(new[] { (src, dst) }, options: new BackupOptions { CompareByHash = true }).ExecuteAllWithResult();
        Check(r2.FilesCopied == 1, $"内容が変わったものだけコピー（{r2.FilesCopied}）");

        var r3 = M(new[] { (src, dst) }).ExecuteAllWithResult();
        Check(r3.FilesCopied == 9, $"ハッシュ比較なしなら時刻で判定（{r3.FilesCopied}）");
    }

    private static void TimestampTolerance()
    {
        string src = D("t14src"), dst = D("t14dst");
        var now = DateTime.UtcNow;
        F(Path.Combine(src, "near.txt"), "s", now);
        F(Path.Combine(dst, "near.txt"), "d", now.AddSeconds(-1));
        F(Path.Combine(src, "far.txt"), "s", now);
        F(Path.Combine(dst, "far.txt"), "d", now.AddSeconds(-5));

        var r = M(new[] { (src, dst) }).ExecuteAllWithResult();
        Check(File.ReadAllText(Path.Combine(dst, "near.txt")) == "d", "2秒以内の差はコピーしない");
        Check(File.ReadAllText(Path.Combine(dst, "far.txt")) == "s", "2秒を超える差はコピーする");
    }

    private static void ForcedExcludes()
    {
        var m = M(Array.Empty<(string, string)>());
        var matcher = (IgnoreMatcher)typeof(BackupManager).GetField("_matcher", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(m)!;
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        string pagefile = Path.Combine(sysRoot, "pagefile.sys");
        string svi = Path.Combine(sysRoot, "System Volume Information");
        Check(matcher.MatchesFileBeforeAttributes(pagefile, "pagefile.sys", ".sys") &&
              matcher.MatchesDirectoryBeforeAttributes(svi, "System Volume Information") &&
              matcher.IsPathOrAncestorExcluded(svi),
            "各ドライブ直下の pagefile.sys・System Volume Information を除外");
    }

    private static void FreeSpaceCheck()
    {
        var method = typeof(BackupManager).GetMethod("HasEnoughSpace", BindingFlags.NonPublic | BindingFlags.Static)!;
        object?[] enough = { _root, 0L, null };
        object?[] tooMuch = { _root, long.MaxValue / 4, null };
        Check((bool)method.Invoke(null, enough)! && (long)enough[2]! > 0, "必要量が空きより少なければ OK");
        Check(!(bool)method.Invoke(null, tooMuch)!, "必要量が空きを超えれば NG");

        // 世代管理（前の版を残す）では置き換えた旧ファイルが版のフォルダに残るため、ファイル全体の大きさが必要
        var versioned = new[]
        {
            new BackupManager.PlanItem("a.bin", "a.bin", 1000, 900),
            new BackupManager.PlanItem("b.bin", "b.bin", 2500, 2500),
        };
        Check(BackupManager.RequiredSpace(versioned, keepVersions: true, dop: 4) == 3500,
            $"世代管理ではファイル全体の大きさで判定する（{BackupManager.RequiredSpace(versioned, true, 4)}）");

        // 上書きでは置き換えで旧ファイルの分が解放されるため、差分量＋同時処理中の一時ファイル分で足りる
        const int chunkFiles = 1000;
        const long newSize = 100 * 1024, existingSize = newSize - 1024;
        var overwrite = Enumerable.Range(0, chunkFiles)
            .Select(i => new BackupManager.PlanItem($"{i}.bin", $"{i}.bin", newSize, existingSize))
            .ToArray();
        long overwriteNeeded = BackupManager.RequiredSpace(overwrite, keepVersions: false, dop: 4);
        Check(overwriteNeeded == chunkFiles * 1024L + 4 * existingSize,
            $"上書きは差分量と同時処理分だけで足りる（{overwriteNeeded}）");
        Check(overwriteNeeded < chunkFiles * newSize, "上書きの必要量はファイル全体の合計より小さい");
        Check(BackupManager.RequiredSpace(overwrite, keepVersions: false, dop: 1) == chunkFiles * 1024L + existingSize,
            "同時に処理する数が少なければ、一時ファイル分も少なく見積もる");

        // 新規（コピー先に無い）ファイルは、ファイル全体の大きさが必要
        var fresh = new[] { new BackupManager.PlanItem("c.bin", "c.bin", 1000) };
        Check(BackupManager.RequiredSpace(fresh, keepVersions: false, dop: 4) == 1000,
            "新規ファイルはファイル全体の大きさで判定する");

        // 縮むファイルは差し引き 0 とし、解放される分は当てにしない（一時ファイルの分だけ見込む）
        var shrunk = new[] { new BackupManager.PlanItem("d.bin", "d.bin", 500, 1000) };
        Check(BackupManager.RequiredSpace(shrunk, keepVersions: false, dop: 4) == 500,
            "縮むファイルは一時ファイル分だけを見込む");
    }

    private static void Validation()
    {
        string src = D("t15src");
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        char free = "BGIJKLMNOSTUVW".First(c => !used.Contains(c));

        var m = M(new[] { (Path.Combine(_root, "missing"), Path.Combine(_root, "t15ok")), (src, $"{free}:\\backup") });
        var report = m.Validate();
        Check(report.Warnings.Any(w => w.Contains("コピー元が見つかりません")), "コピー元が無ければ注意");
        Check(report.Errors.Any(e => e.Contains("コピー先に接続できません")), "コピー先のドライブが無ければエラー");
        Check(!report.Errors.Any(e => e.Contains("t15ok")), "書き込めるコピー先はエラーにしない");
    }

    private static void ConfigStoreRoundTrip()
    {
        Directory.CreateDirectory(AppPaths.ConfigDir);
        File.WriteAllText(AppPaths.IgnoreConfigPath,
            "{\"Paths\":[\".tmp\",\"F:\\\\steam\",\"**/Cache/**\"],\"FolderNames\":[\".git\"]}");
        var loaded = ConfigStore.LoadIgnore();
        Check(loaded.Extensions.SequenceEqual(new[] { ".tmp" }) && loaded.Paths.SequenceEqual(new[] { @"F:\steam" })
              && loaded.Patterns.Count == 1 && loaded.FolderNames.SequenceEqual(new[] { ".git" }),
            "旧形式の ignore_config.json を読み込める（FolderNames も保持）");

        ConfigStore.SaveIgnore(loaded);
        string raw = File.ReadAllText(AppPaths.IgnoreConfigPath);
        Check(raw.Contains("\"Extensions\"") && raw.Contains("\"FolderNames\"") && raw.Contains(".git"), "保存時に種類ごとに分けて書く");

        ConfigStore.SaveTasks(new List<BackupTask> { new() { Source = @"E:\", Destination = @"Z:\" } });
        ConfigStore.SaveOptions(new BackupOptions { MirrorMode = true, MaxDegreeOfParallelism = 3 });
        string export = Path.Combine(_root, "export.json");
        ConfigStore.Export(export);
        var bundle = ConfigStore.ReadBundle(export);
        Check(bundle.Tasks.Count == 1 && bundle.Options.MirrorMode && bundle.Options.MaxDegreeOfParallelism == 3
              && bundle.Ignore.FolderNames.Contains(".git"), "エクスポートしたものを読み込める");

        string bad = Path.Combine(_root, "bad.json");
        File.WriteAllText(bad, "{\"SchemaVersion\":1,\"Tasks\":[{\"Source\":\"E:\\\\data\",\"Destination\":\"E:\\\\data\\\\bk\"}]}");
        bool rejected = false;
        try { ConfigStore.ReadBundle(bad); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "危険な設定を含むファイルは読み込まない");

        string future = Path.Combine(_root, "future.json");
        File.WriteAllText(future, "{\"SchemaVersion\":99}");
        bool rejectedVersion = false;
        try { ConfigStore.ReadBundle(future); } catch (InvalidDataException) { rejectedVersion = true; }
        Check(rejectedVersion, "未対応のバージョンは読み込まない");
    }

    private static void Migration()
    {
        string legacyDir = AppPaths.LegacyConfigDir;
        bool createdLegacy = !Directory.Exists(legacyDir);
        try
        {
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "schedule_config.json"), "{\"Frequency\":\"毎週\",\"Time\":\"17:17:00\",\"DaysOfWeek\":[0,3]}");
            if (File.Exists(AppPaths.ScheduleConfigPath)) File.Delete(AppPaths.ScheduleConfigPath);

            AppPaths.MigrateLegacyConfig();
            var schedule = ConfigStore.LoadSchedule();
            Check(schedule != null && schedule.Frequency == "毎週", "旧保存先の設定をコピー");
            Check(File.Exists(Path.Combine(legacyDir, "schedule_config.json")), "旧ファイルは残す");
            Check(schedule!.RunWithHighestPrivileges == null && schedule.EffectiveHighest && schedule.AcPowerOnly,
                "旧設定は最高特権・AC電源のみ（以前の登録内容）として扱う");

            File.WriteAllText(Path.Combine(legacyDir, "schedule_config.json"), "{\"Frequency\":\"毎日\"}");
            AppPaths.MigrateLegacyConfig();
            Check(ConfigStore.LoadSchedule()!.Frequency == "毎週", "移行済みなら上書きしない");
        }
        finally
        {
            if (createdLegacy) Directory.Delete(legacyDir, true);
        }
    }

    private static void AppPathsMigration()
    {
        // 1. Microsoft Store 版への引き継ぎ（GitHub 版の保存先 → パッケージの保存先）
        string src = D("md_src"), dst = Path.Combine(_root, "md_dst");
        F(Path.Combine(src, "app_settings.json"), "{\"Language\":\"en\"}");
        F(Path.Combine(src, "history.json"), "[]");
        F(Path.Combine(src, "network_drives.json"), "{}");
        F(Path.Combine(src, "Logs", "alert_state.json"), "{\"LastAlertedRun\":null}");
        F(Path.Combine(src, "Config", "backup_config.json"), "[]");
        F(Path.Combine(src, "Config", "ignore_config.json"), "{}");
        F(Path.Combine(src, "Logs", "debug.txt"), "not copied");
        F(Path.Combine(src, "Config", "notes.txt"), "not copied");

        AppPaths.MigrateFromDesktopVersion(src, dst);
        Check(File.ReadAllText(Path.Combine(dst, "app_settings.json")) == "{\"Language\":\"en\"}" &&
              File.Exists(Path.Combine(dst, "history.json")) && File.Exists(Path.Combine(dst, "network_drives.json")) &&
              File.ReadAllText(Path.Combine(dst, "Logs", "alert_state.json")).Contains("LastAlertedRun") &&
              File.ReadAllText(Path.Combine(dst, "Config", "backup_config.json")) == "[]" &&
              File.ReadAllText(Path.Combine(dst, "Config", "ignore_config.json")) == "{}",
            "旧版の設定・履歴・ログ・ネットワーク割り当てを Config の JSON ごと引き継ぐ");
        Check(File.Exists(Path.Combine(src, "app_settings.json")) && File.Exists(Path.Combine(src, "Config", "backup_config.json")) &&
              !File.Exists(Path.Combine(dst, "Config", "notes.txt")) && !File.Exists(Path.Combine(dst, "Logs", "debug.txt")),
            "引き継ぎ後も元のファイルは残し、JSON 以外のファイルは引き継がない");

        // 引き継ぎ先に既に設定（app_settings.json または Config フォルダ）があれば何もしない
        string existing = Path.Combine(_root, "md_existing");
        F(Path.Combine(existing, "app_settings.json"), "{\"Language\":\"ja\"}");
        AppPaths.MigrateFromDesktopVersion(src, existing);
        Check(File.ReadAllText(Path.Combine(existing, "app_settings.json")) == "{\"Language\":\"ja\"}" &&
              !File.Exists(Path.Combine(existing, "history.json")) && !Directory.Exists(Path.Combine(existing, "Config")),
            "引き継ぎ先に既にアプリ設定があれば上書きも追加もしない");

        string existingConfig = Path.Combine(_root, "md_existing_config");
        F(Path.Combine(existingConfig, "Config", "backup_config.json"), "[]");
        AppPaths.MigrateFromDesktopVersion(src, existingConfig);
        Check(!File.Exists(Path.Combine(existingConfig, "app_settings.json")),
            "引き継ぎ先に既に Config フォルダがあれば引き継がない");

        // 2. 管理者運用モードの切り替え（通常 → 管理者運用モード → 通常）
        string userDir = D("mm_user"), machineDir = Path.Combine(_root, "mm_machine");
        var userScope = System.Security.Cryptography.DataProtectionScope.CurrentUser;
        ConfigStore.Write(Path.Combine(userDir, "Config", "alert_config.json"),
            new AlertConfig { EmailEnabled = true, SmtpHost = "smtp.example.test", SmtpPasswordProtected = Secrets.Protect("mail-pw", userScope) });
        ConfigStore.Write(Path.Combine(userDir, "Config", "archive_config.json"),
            new ArchiveConfig { Enabled = true, Folder = @"D:\arc", PasswordProtected = Secrets.Protect("zip-pw", userScope) });
        ConfigStore.Write(Path.Combine(userDir, "Config", "options_config.json"), new BackupOptions { MirrorMode = true });
        File.WriteAllText(Path.Combine(userDir, "history.json"), "[{\"Trigger\":\"manual\"}]");
        File.WriteAllText(Path.Combine(userDir, "network_drives.json"), "{\"Z\":\"\\\\nas\\\\share\"}");

        var enableLost = AppPaths.EnableMachineMode(userDir, machineDir);
        var alert = ConfigStore.Read<AlertConfig>(Path.Combine(machineDir, "Config", "alert_config.json"))!;
        var archive = ConfigStore.Read<ArchiveConfig>(Path.Combine(machineDir, "Config", "archive_config.json"))!;
        Check(enableLost.Count == 0 && IsMachineScoped(alert.SmtpPasswordProtected) && IsMachineScoped(archive.PasswordProtected) &&
              Secrets.Unprotect(alert.SmtpPasswordProtected) == "mail-pw" && Secrets.Unprotect(archive.PasswordProtected) == "zip-pw",
            "管理者運用モードへ切り替えると、パスワードを PC 単位で暗号化し直して引き継ぐ");
        Check(alert.EmailEnabled && alert.SmtpHost == "smtp.example.test" && archive.Enabled && archive.Folder == @"D:\arc" &&
              ConfigStore.Read<BackupOptions>(Path.Combine(machineDir, "Config", "options_config.json"))!.MirrorMode,
            "パスワード以外の設定も引き継ぐ");
        Check(File.Exists(Path.Combine(machineDir, "history.json")) && File.Exists(Path.Combine(machineDir, "Config", "network_drives.json")) &&
              File.Exists(Path.Combine(machineDir, "machine_mode.flag")) && Directory.Exists(Path.Combine(machineDir, "Logs")),
            "履歴・ネットワーク割り当て・印のファイルを引き継ぐ");
        Check(AppPaths.UsersCanModify(new FileInfo(Path.Combine(machineDir, "history.json")).GetAccessControl()),
            "管理者運用モードの履歴は標準ユーザーも書き込める");

        var disableLost = AppPaths.DisableMachineMode(userDir, machineDir);
        var userAlert = ConfigStore.Read<AlertConfig>(Path.Combine(userDir, "Config", "alert_config.json"))!;
        var userArchive = ConfigStore.Read<ArchiveConfig>(Path.Combine(userDir, "Config", "archive_config.json"))!;
        Check(disableLost.Count == 0 && !IsMachineScoped(userAlert.SmtpPasswordProtected) && !IsMachineScoped(userArchive.PasswordProtected) &&
              Secrets.Unprotect(userAlert.SmtpPasswordProtected) == "mail-pw" && Secrets.Unprotect(userArchive.PasswordProtected) == "zip-pw",
            "通常モードへ戻すと、パスワードをユーザー単位で暗号化し直して引き継ぐ");
        Check(!File.Exists(Path.Combine(machineDir, "machine_mode.flag")), "通常モードへ戻すと印のファイルを消す");

        // 復号できないパスワードは再入力が必要な項目として返し、もう片方は引き継ぐ
        ConfigStore.Write(Path.Combine(machineDir, "Config", "alert_config.json"),
            new AlertConfig { SmtpPasswordProtected = "!!not-base64!!" });
        var reentry = AppPaths.DisableMachineMode(userDir, machineDir);
        Check(reentry.Count == 1 && reentry[0] == L.T("通知メールの SMTP パスワード") &&
              ConfigStore.Read<AlertConfig>(Path.Combine(userDir, "Config", "alert_config.json"))!.SmtpPasswordProtected == "",
            "切り替えで復号できないパスワードは空にして再入力を求める");
        Check(Secrets.Unprotect(ConfigStore.Read<ArchiveConfig>(Path.Combine(userDir, "Config", "archive_config.json"))!.PasswordProtected) == "zip-pw",
            "もう片方の復号できるパスワードはそのまま引き継ぐ");
    }

    private static void MissedRunDetection()
    {
        var weekly = new ScheduleConfig { Frequency = "毎週", Time = new TimeSpan(17, 17, 0), DaysOfWeek = new() { DayOfWeek.Sunday, DayOfWeek.Wednesday } };
        var thursday = new DateTime(2026, 11, 26, 10, 0, 0);
        var wednesdayRun = new DateTime(2026, 11, 25, 17, 17, 0);
        var oldSave = new DateTime(2025, 8, 19);

        Check(SchedulerService.LastScheduledOccurrence(weekly, thursday) == wednesdayRun, "直近の予定（水曜 17:17）");

        var ran = new List<BackupResult> { new() { Timestamp = wednesdayRun.AddSeconds(18) } };
        Check(SchedulerService.FindMissedRun(weekly, ran, thursday, oldSave) == null, "実行済みなら知らせない");

        var notRan = new List<BackupResult> { new() { Timestamp = new DateTime(2026, 11, 22, 17, 17, 0) } };
        Check(SchedulerService.FindMissedRun(weekly, notRan, thursday, oldSave) == wednesdayRun, "実行されていなければ知らせる");
        Check(SchedulerService.FindMissedRun(weekly, notRan, thursday, thursday) == null, "予定の後に設定を保存したなら知らせない");
        Check(SchedulerService.FindMissedRun(weekly, notRan, wednesdayRun.AddMinutes(10), oldSave) == null, "予定時刻の直後は知らせない");

        var cancelled = new List<BackupResult> { new() { Timestamp = wednesdayRun.AddMinutes(1), Cancelled = true } };
        Check(SchedulerService.FindMissedRun(weekly, cancelled, thursday, oldSave) == wednesdayRun, "中止された実行は数えない");

        var daily = new ScheduleConfig { Frequency = "毎日", Time = new TimeSpan(3, 0, 0) };
        Check(SchedulerService.LastScheduledOccurrence(daily, new DateTime(2026, 11, 26, 2, 0, 0)) == new DateTime(2026, 11, 25, 3, 0, 0), "毎日：前日の予定");
        Check(SchedulerService.LastScheduledOccurrence(new ScheduleConfig { Frequency = "起動時" }, thursday) == null, "起動時は対象外");
    }

    private static void History()
    {
        // 先に実行したテストの結果に頼らず、この中で履歴を書いて確かめる
        Logger.AppendHistory(new BackupResult
        {
            Timestamp = DateTime.Now,
            Trigger = "manual",
            TaskResults = new() { new TaskResult { Source = "src", Destination = "dst", Status = "完了" } },
        });
        var history = Logger.LoadHistory();
        Check(history.Count > 0 && history.Last().Trigger == "manual" && history.Last().TaskResults.Count > 0, "実行結果を履歴に記録");

        var big = new BackupResult { Timestamp = DateTime.Now, ErrorMessages = Enumerable.Range(0, 5000).Select(i => $"err {i}").ToList(), Errors = 5000 };
        Logger.AppendHistory(big);
        var reloaded = Logger.LoadHistory().Last();
        Check(reloaded.Errors == 5000 && reloaded.ErrorMessages.Count == 100, $"エラー内容は先頭100件だけ保存（{reloaded.ErrorMessages.Count}）");

        // ログのフォルダが作れなくても、ログの書き込みは例外を出さない（バックアップを止めない）
        string logDir = AppPaths.LogDir, moved = logDir + "_moved";
        Directory.Move(logDir, moved);
        File.WriteAllText(logDir, "ログのフォルダと同じ名前のファイル");
        try
        {
            bool threw = false;
            try { Logger.Info("書けないログ"); Logger.Error("書けないログ", new Exception("x")); }
            catch { threw = true; }
            Check(!threw, "ログが書けなくても例外を出さない");
        }
        finally
        {
            File.Delete(logDir);
            Directory.Move(moved, logDir);
        }

        // 旧バージョンが書いた肥大化した履歴（エラー内容を全件保存）を整理する
        int count = Logger.LoadHistory().Count;
        var bloated = Logger.LoadHistory();
        bloated.Add(new BackupResult { Timestamp = DateTime.Now, Errors = 20000, ErrorMessages = Enumerable.Range(0, 20000).Select(i => $"old error {i} " + new string('x', 50)).ToList() });
        File.WriteAllText(AppPaths.HistoryPath, System.Text.Json.JsonSerializer.Serialize(bloated));
        long before = new FileInfo(AppPaths.HistoryPath).Length;
        Logger.CompactHistoryIfLarge(thresholdBytes: 100_000);
        long after = new FileInfo(AppPaths.HistoryPath).Length;
        var compacted = Logger.LoadHistory();
        Check(after < before / 10 && compacted.Count == count + 1 && compacted.Last().Errors == 20000,
            $"大きすぎる履歴を整理（{before / 1024} KB → {after / 1024} KB、件数と集計はそのまま）");
    }

    private static void AutoParallelAndClassification()
    {
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        var kind = DriveProbe.Detect(sysRoot);
        int dop = DriveProbe.SuggestParallelism(sysRoot, sysRoot, out string why);
        Check(dop is >= 1 and <= 4 && why.Contains("→"), $"ドライブの種類から並列数を決める（{DriveProbe.Label(kind)} → {dop}）");
        Check(DriveProbe.Detect(@"\\server\share\x") == DriveProbe.Kind.Network, "UNC パスはネットワーク");
        Check(DriveProbe.Detect(@"\\?\UNC\server\share\x") == DriveProbe.Kind.Network, "拡張 UNC パスはネットワーク");
        Check(DriveProbe.Detect(@"\\?\" + sysRoot) == kind, "拡張ローカルパスをネットワークと誤判定しない");

        Check(BackupManager.IsUnsupportedNameError(new IOException("x", unchecked((int)0x8007007B))), "ERROR_INVALID_NAME は使えない名前");
        Check(BackupManager.IsUnsupportedNameError(new IOException("x", unchecked((int)0x800700CE))), "ERROR_FILENAME_EXCED_RANGE は使えない名前");
        Check(BackupManager.IsUnsupportedNameError(new PathTooLongException()), "パスが長すぎるものは使えない名前");
        Check(!BackupManager.IsUnsupportedNameError(new IOException("x", unchecked((int)0x80070020))), "共有違反は別扱い");

        string src = D("t20src"), dst = Path.Combine(_root, "t20dst");
        for (int i = 0; i < 30; i++) F(Path.Combine(src, $"f{i}.bin"), new string('z', 1000));
        long lastPlanned = 0;
        var progress = new SyncProgress<BackupProgress>(p => lastPlanned = Math.Max(lastPlanned, p.BytesPlanned));
        var r = M(new[] { (src, dst) }).ExecuteAllWithResult(progress: progress);
        Check(r.FilesCopied == 30 && lastPlanned == 30_000, $"進捗にコピー予定量を含める（{lastPlanned}B）");
    }

    // 呼び出したスレッドでそのまま通知する（Progress<T> はスレッドプールに送るため、テストでは順序が読めない）
    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value) => action(value);
    }

    private static void AppSettingsRoundTrip()
    {
        var defaults = ConfigStore.LoadAppSettings();
        Check(defaults.StartWithWindows && defaults.Language == "auto", "既定は常駐・言語は自動");

        ConfigStore.SaveAppSettings(new AppSettings { StartWithWindows = false, Language = "en" });
        var loaded = ConfigStore.LoadAppSettings();
        Check(!loaded.StartWithWindows && loaded.Language == "en", "保存した内容を読み込める");
        Check(StartupRegistration.CommandFor(@"C:\Program Files\FilesBackup\FilesBackup.exe")
              == "\"C:\\Program Files\\FilesBackup\\FilesBackup.exe\" --tray", "自動起動のコマンド（トレイで起動）");

        // 削除した未使用プロパティを含む旧バージョンの JSON も、そのまま読み込める（未知の項目は無視される）
        File.WriteAllText(AppPaths.AppSettingsPath,
            "{\"StartWithWindows\":false,\"AutoCheckUpdates\":false,\"LastUpdateCheck\":\"2026-01-02T03:04:05Z\",\"SkippedVersion\":\"3.0.1\",\"Language\":\"en\"}");
        var legacy = ConfigStore.LoadAppSettings();
        Check(!legacy.StartWithWindows && legacy.Language == "en", "削除したプロパティを含む旧 app_settings.json も読み込める");
        ConfigStore.SaveAppSettings(legacy);
        string savedJson = File.ReadAllText(AppPaths.AppSettingsPath);
        Check(!savedJson.Contains("AutoCheckUpdates") && !savedJson.Contains("LastUpdateCheck") && !savedJson.Contains("SkippedVersion") &&
              ConfigStore.LoadAppSettings().Language == "en", "保存し直すと削除したプロパティは書き出されない");
    }

    private static void LanguageInit()
    {
        try
        {
            L.Init("en");
            Check(L.IsEnglish, "\"en\" は英語");
            L.Init("ja");
            Check(!L.IsEnglish, "\"ja\" は日本語");

            var saved = System.Globalization.CultureInfo.CurrentUICulture;
            try
            {
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-US");
                L.Init("auto");
                Check(L.IsEnglish, "\"auto\" は Windows の表示言語が日本語以外なら英語");
                System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ja-JP");
                L.Init(null);
                Check(!L.IsEnglish, "未設定は Windows の表示言語が日本語なら日本語");
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentUICulture = saved;
            }
        }
        finally
        {
            L.Set(english: false);
        }
    }

    /// <summary>packaging\Images の PNG の大きさが、Store の規格（基準の大きさ × 倍率、小数は四捨五入で切り上げ）と一致する</summary>
    private static void StoreImageSizes()
    {
        string? dir = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && dir == null; d = d.Parent)
        {
            string candidate = Path.Combine(d.FullName, "packaging", "Images");
            if (Directory.Exists(candidate)) dir = candidate;
        }
        if (dir == null) { Check(false, "packaging/Images が見つからない"); return; }

        var baseSizes = new Dictionary<string, (int W, int H)>
        {
            ["Square44x44Logo"] = (44, 44),
            ["Square150x150Logo"] = (150, 150),
            ["Wide310x150Logo"] = (310, 150),
            ["SmallTile"] = (71, 71),
            ["LargeTile"] = (310, 310),
            ["StoreLogo"] = (50, 50),
        };
        var pattern = new System.Text.RegularExpressions.Regex(@"^(?<name>\w+)\.scale-(?<scale>\d+)\.png$");
        int checkedCount = 0;
        var wrong = new List<string>();
        foreach (var file in Directory.GetFiles(dir, "*.scale-*.png"))
        {
            var m = pattern.Match(Path.GetFileName(file));
            if (!m.Success || !baseSizes.TryGetValue(m.Groups["name"].Value, out var b)) continue;
            int scale = int.Parse(m.Groups["scale"].Value);
            int Px(int v) => (int)Math.Round(v * scale / 100.0, MidpointRounding.AwayFromZero);

            // PNG の IHDR（先頭 8 バイトの署名の後ろ）から大きさを読む
            using var fs = File.OpenRead(file);
            var header = new byte[24];
            fs.ReadExactly(header, 0, 24);
            int w = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
            int h = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
            checkedCount++;
            if (w != Px(b.W) || h != Px(b.H)) wrong.Add($"{Path.GetFileName(file)} は {w}x{h}（規格 {Px(b.W)}x{Px(b.H)}）");
        }
        Check(checkedCount >= 30 && wrong.Count == 0, $"スケールごとの画像が規格の大きさ（{checkedCount} 枚。{string.Join(" / ", wrong)}）");
    }

    private static void RunLockWorks()
    {
        using (var held = RunLock.TryAcquire())
        {
            Check(held.Acquired, "ロックを取得");
            bool runningSeenFromOtherThread = Task.Run(RunLock.IsBackupRunning).Result;
            Check(runningSeenFromOtherThread, "他から見て実行中");

            // ミューテックスは（管理者権限で開ける場合は）同じスレッドからは再入できてしまう。画面では手動バックアップが
            // UI スレッドでロックを持つので、復元・暗号化アーカイブは別のスレッド（Task.Run の中）で取得し、
            // プロセス内の排他は実行中フラグでも行う。別のスレッドからは、権限にかかわらず取得できないことを確かめる
            bool acquiredOnWorker = Task.Run(() => { using var l = RunLock.TryAcquire(); return l.Acquired; }).Result;
            Check(!acquiredOnWorker, "別のスレッドからは取得できない（復元・アーカイブはバックアップと重ならない）");
        }
        Check(!Task.Run(RunLock.IsBackupRunning).Result, "解放後は実行中でない");
    }

    // ---- #21: 設定を保存すると「暗号化 ZIP でも保存する」が消える ----
    private static void TaskSaveKeepsAllFields()
    {
        var time = new TimeSpan(3, 30, 0);
        var tasks = new List<BackupTask>
        {
            new() { Source = @"C:\a", Destination = @"D:\a", Archive = true, ScheduledTime = time },
            new() { Source = @"C:\b", Destination = @"D:\b" },
            new() { Source = @"C:\a", Destination = @"D:\a", Archive = false },   // 重複は後のものを除く
            new() { Source = "", Destination = @"D:\c", Archive = true },            // 空は除く
            new() { Source = @"C:\d", Destination = @"C:\D", Archive = true },      // コピー元=コピー先は除く
        };

        var cleaned = ConfigStore.CleanTasks(tasks);
        Check(cleaned.Count == 2, $"空・重複・同一パスを除く（{cleaned.Count} 件）");
        Check(cleaned[0].Archive && !cleaned[1].Archive, "Archive を引き継ぐ（保存で false に戻らない）");
        Check(cleaned[0].ScheduledTime == time && cleaned[1].ScheduledTime == null, "ScheduledTime を引き継ぐ");
        Check(!ReferenceEquals(cleaned[0], tasks[0]), "元の一覧とは別のオブジェクトにする");

        // 実際に保存して読み直しても残る（他の設定を編集して保存しても、Archive: true の設定は消えない）
        var backup = ConfigStore.LoadTasks();
        try
        {
            ConfigStore.SaveTasks(cleaned);
            var loaded = ConfigStore.LoadTasks();
            Check(loaded.Count == 2 && loaded[0].Archive && loaded[0].ScheduledTime == time && !loaded[1].Archive,
                "保存して読み直しても Archive と ScheduledTime が残る");
            loaded[1].Destination = @"D:\b2";   // 別の設定を編集して保存する
            ConfigStore.SaveTasks(ConfigStore.CleanTasks(loaded));
            Check(ConfigStore.LoadTasks()[0].Archive, "別の設定を編集して保存しても、他の設定の Archive は false にならない");
        }
        finally
        {
            ConfigStore.SaveTasks(backup);
        }

        // 項目を増やしたときの取りこぼし防止：Clone は書き込める全プロパティを複製する
        var src = new BackupTask();
        foreach (var prop in typeof(BackupTask).GetProperties().Where(p => p.CanWrite))
        {
            object value = prop.PropertyType == typeof(string) ? "x"
                : prop.PropertyType == typeof(bool) ? true
                : prop.PropertyType == typeof(bool?) ? (object)true
                : prop.PropertyType == typeof(int?) ? (object)14
                : prop.PropertyType == typeof(long?) ? (object)(10L << 30)
                : prop.PropertyType == typeof(TimeSpan?) ? (object)time
                : throw new NotSupportedException($"BackupTask.{prop.Name} の型（{prop.PropertyType.Name}）のテストを追加してください");
            prop.SetValue(src, value);
        }
        var clone = src.Clone();
        var diff = typeof(BackupTask).GetProperties().Where(p => p.CanWrite && !Equals(p.GetValue(src), p.GetValue(clone))).Select(p => p.Name).ToList();
        Check(diff.Count == 0 && !ReferenceEquals(src, clone), $"Clone は全プロパティを複製する（差分: {string.Join(", ", diff)}）");
    }

    // ---- #29: 管理者運用モードの切り替えで、DPAPI のパスワードを切り替え後のスコープで暗号化し直す ----

    // DPAPI の暗号文には暗号化したスコープが記録されている（先頭から 40 バイト目のフラグの 0x4 が LocalMachine）
    private static bool IsMachineScoped(string protectedText)
    {
        var blob = Convert.FromBase64String(protectedText);
        return (BitConverter.ToUInt32(blob, 40) & 0x4) != 0;
    }

    private static void MachineModeSecretsMigration()
    {
        string dir = D("secret_mig");
        string alertPath = Path.Combine(dir, "alert_config.json");
        string archivePath = Path.Combine(dir, "archive_config.json");
        var user = System.Security.Cryptography.DataProtectionScope.CurrentUser;
        var machine = System.Security.Cryptography.DataProtectionScope.LocalMachine;

        string userSmtp = Secrets.Protect("smtp-pass", user);
        string userArc = Secrets.Protect("arc-pass", user);
        Check(!IsMachineScoped(userSmtp) && IsMachineScoped(Secrets.Protect("x", machine)), "（前提）暗号文からスコープを判定できる");

        // 通常 → 管理者運用モード（CurrentUser → LocalMachine）
        ConfigStore.Write(alertPath, new AlertConfig { EmailEnabled = true, SmtpHost = "smtp.example.test", SmtpPort = 2525, SmtpUser = "u", SmtpPasswordProtected = userSmtp, MailTo = "to@example.test" });
        ConfigStore.Write(archivePath, new ArchiveConfig { Enabled = true, Folder = @"D:\arc", IntervalDays = 3, Keep = 9, PasswordProtected = userArc });
        var lost = SecretsMigration.ReprotectConfigDir(dir, machine);
        var a = ConfigStore.Read<AlertConfig>(alertPath)!;
        var z = ConfigStore.Read<ArchiveConfig>(archivePath)!;
        Check(lost.Count == 0, $"復号できるパスワードは再入力不要（{string.Join(" / ", lost)}）");
        Check(IsMachineScoped(a.SmtpPasswordProtected) && IsMachineScoped(z.PasswordProtected), "切り替え後のスコープ（LocalMachine）で暗号化し直す");
        Check(Secrets.Unprotect(a.SmtpPasswordProtected) == "smtp-pass" && Secrets.Unprotect(z.PasswordProtected) == "arc-pass", "パスワードの中身は変わらない");
        Check(a.EmailEnabled && a.SmtpHost == "smtp.example.test" && a.SmtpPort == 2525 && a.SmtpUser == "u" && a.MailTo == "to@example.test" &&
              z.Enabled && z.Folder == @"D:\arc" && z.IntervalDays == 3 && z.Keep == 9, "パスワード以外の設定は変えない");

        // 管理者運用モード → 通常（LocalMachine → CurrentUser）。LocalMachine のまま残さない
        lost = SecretsMigration.ReprotectConfigDir(dir, user);
        a = ConfigStore.Read<AlertConfig>(alertPath)!;
        z = ConfigStore.Read<ArchiveConfig>(archivePath)!;
        Check(lost.Count == 0 && !IsMachineScoped(a.SmtpPasswordProtected) && !IsMachineScoped(z.PasswordProtected), "通常へ戻すときはユーザー単位（CurrentUser）に暗号化し直す");
        Check(Secrets.Unprotect(a.SmtpPasswordProtected) == "smtp-pass" && Secrets.Unprotect(z.PasswordProtected) == "arc-pass", "戻したあともパスワードの中身は同じ");

        // 復号できないパスワード（別のユーザー・別の PC で作られたなど）は、使えない暗号文を残さず、再入力が必要な項目として返す
        string garbage = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 });
        ConfigStore.Write(alertPath, new AlertConfig { SmtpPasswordProtected = garbage });
        ConfigStore.Write(archivePath, new ArchiveConfig { PasswordProtected = userArc });
        lost = SecretsMigration.ReprotectConfigDir(dir, machine);
        Check(lost.Count == 1 && lost[0] == L.T("通知メールの SMTP パスワード") && ConfigStore.Read<AlertConfig>(alertPath)!.SmtpPasswordProtected == "",
            "復号できない項目は空にして再入力を求める");
        Check(IsMachineScoped(ConfigStore.Read<ArchiveConfig>(archivePath)!.PasswordProtected), "復号できる項目は、他の項目が失敗しても移行する");

        ConfigStore.Write(archivePath, new ArchiveConfig { PasswordProtected = "!!not-base64!!" });
        lost = SecretsMigration.ReprotectConfigDir(dir, machine);
        Check(lost.Count == 1 && lost[0] == L.T("暗号化アーカイブのパスワード"), "暗号化アーカイブ側の復号失敗も報告する");

        // パスワード未設定・ファイルなし・壊れたファイル
        string empty = D("secret_mig_empty");
        Check(SecretsMigration.ReprotectConfigDir(empty, machine).Count == 0 && !File.Exists(Path.Combine(empty, "alert_config.json")), "設定ファイルが無ければ何もしない（作らない）");
        ConfigStore.Write(Path.Combine(empty, "alert_config.json"), new AlertConfig());
        ConfigStore.Write(Path.Combine(empty, "archive_config.json"), new ArchiveConfig());
        Check(SecretsMigration.ReprotectConfigDir(empty, machine).Count == 0 && ConfigStore.Read<AlertConfig>(Path.Combine(empty, "alert_config.json"))!.SmtpPasswordProtected == "",
            "パスワード未設定なら再入力は求めない");
        File.WriteAllText(Path.Combine(empty, "alert_config.json"), "{ broken");
        Check(SecretsMigration.ReprotectConfigDir(empty, machine).Count == 0, "壊れた設定ファイルでも例外にならない");

        // 壊れた設定ファイルがあっても、もう片方の設定のパスワードは移行する
        File.WriteAllText(Path.Combine(empty, "alert_config.json"), "{ broken");
        ConfigStore.Write(Path.Combine(empty, "archive_config.json"), new ArchiveConfig { PasswordProtected = userArc });
        lost = SecretsMigration.ReprotectConfigDir(empty, machine);
        var migratedArchive = ConfigStore.Read<ArchiveConfig>(Path.Combine(empty, "archive_config.json"))!;
        Check(lost.Count == 0 && IsMachineScoped(migratedArchive.PasswordProtected) && Secrets.Unprotect(migratedArchive.PasswordProtected) == "arc-pass",
            "壊れた設定ファイルがあっても、もう片方の設定のパスワードは移行する");

        // パスワードが未設定の設定ファイルは書き換えない
        string noPasswordPath = Path.Combine(empty, "alert_config.json");
        ConfigStore.Write(noPasswordPath, new AlertConfig { SmtpHost = "smtp.example.test" });
        var fixedTime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(noPasswordPath, fixedTime);
        lost = SecretsMigration.ReprotectConfigDir(empty, machine);
        Check(lost.Count == 0 && File.GetLastWriteTimeUtc(noPasswordPath) == fixedTime,
            "パスワードが未設定の設定ファイルは書き換えない");
    }

    private static void UnsavedInputGuardConfirm()
    {
        var guard = new UnsavedInputGuard();
        int asked = 0;
        bool Ask(bool answer) { asked++; return answer; }

        // 未保存の入力が無ければ、確認せずに切り替える
        bool mailDirty = false, archiveDirty = false;
        guard.Register(() => mailDirty);
        guard.Register(() => archiveDirty);
        Check(!guard.HasUnsavedInput && guard.ConfirmDiscard(() => Ask(false)) && asked == 0,
            "未保存の入力が無ければ確認せずに続行");

        // 未保存の入力があれば確認し、キャンセルなら中止・OK なら続行
        archiveDirty = true;
        Check(guard.HasUnsavedInput, "どちらかの画面に未保存の入力があれば検出");
        Check(!guard.ConfirmDiscard(() => Ask(false)) && asked == 1, "キャンセルなら切り替えない");
        Check(guard.ConfirmDiscard(() => Ask(true)) && asked == 2, "OK なら切り替える");

        // 捨てられた画面の確認は無視する（例外で止めない）
        var g2 = new UnsavedInputGuard();
        g2.Register(() => throw new ObjectDisposedException("input"));
        Check(!g2.HasUnsavedInput && g2.ConfirmDiscard(() => Ask(false)) && asked == 2, "捨てられた画面の確認は未保存とみなさない");
        g2.Register(() => true);
        Check(g2.HasUnsavedInput, "捨てられた画面の後に登録した確認も調べる");

        // 画面を作り直したら、古い画面の確認は残さない
        guard.Clear();
        Check(!guard.HasUnsavedInput && guard.ConfirmDiscard(() => Ask(false)) && asked == 2, "作り直した後は古い画面の入力を数えない");

        // 確認の文言は日本語・英語の両方がある
        const string key = "「通知」または「暗号化アーカイブ」に保存していない入力があります。テーマや言語を切り替えると、入力した内容は消えます。切り替えますか？";
        try
        {
            L.Set(english: true);
            Check(L.T(key).StartsWith("There are unsaved entries"), $"確認の文言の英訳（{L.T(key)}）");
        }
        finally
        {
            L.Set(english: false);
        }
        Check(L.T(key) == key, "日本語では日本語の文言");
    }

    private static void EnglishStrings()
    {
        var mismatches = L.FindPlaceholderMismatches();
        Check(mismatches.Count == 0, $"英語の埋め込み（{{0}} など）の数が日本語と同じ（{string.Join(" / ", mismatches)}）");
        Check(L.Count > 100, $"英語の対応表がある（{L.Count} 件）");

        string src = D("en_src");
        var task = new BackupTask { Source = src, Destination = Path.Combine(src, "inner") };
        try
        {
            L.Set(english: true);
            var errors = BackupManager.FindConfigErrors(new[] { task });
            Check(errors.Count == 1 && errors[0].StartsWith("The destination is inside the source: "), $"英語のときは処理の文言も英語（{string.Join(" / ", errors)}）");
        }
        finally
        {
            L.Set(english: false);
        }
        var ja = BackupManager.FindConfigErrors(new[] { task });
        Check(ja.Count == 1 && ja[0].StartsWith("コピー先がコピー元の配下になっています: "), "日本語に戻すと日本語の文言");

        // 同じ日本語に別の訳を後から上書きしない（設定の編集画面の「フォルダ」カードは複数形）
        try
        {
            L.Set(english: true);
            Check(L.T("フォルダ") == "Folders", $"「フォルダ」の訳を上書きしない（{L.T("フォルダ")}）");
            Check(L.T("ファイルを選択") == "Choose file", "「ファイルを選択」の訳");
        }
        finally
        {
            L.Set(english: false);
        }
    }

    // ================= #50 管理者から標準権限への再起動 =================

    /// <summary>実際には何も起動しない（UAC も出さない）IRestartPlatform</summary>
    private sealed class FakeRestartPlatform : IRestartPlatform
    {
        public bool IsElevated { get; set; } = true;
        public string? CurrentUserSid { get; set; } = "S-1-5-21-1";
        public bool IsDataDirOverridden { get; set; }
        public Func<ShellIdentity> Shell { get; set; } = () => new ShellIdentity("S-1-5-21-1", false);
        public Func<string, Task> ViaShell { get; set; } = _ => Task.CompletedTask;
        public Action OnLaunch { get; set; } = () => { };
        public List<(string Path, string Args, string Dir)> ShellLaunches { get; } = new();
        public List<(string Path, string Args, bool RunAs)> Launches { get; } = new();

        public ShellIdentity GetShellIdentity() => Shell();

        public Task LaunchViaShellAsync(string path, string arguments, string workingDirectory)
        {
            ShellLaunches.Add((path, arguments, workingDirectory));
            return ViaShell(arguments);
        }

        public void Launch(string path, string arguments, bool runAs)
        {
            Launches.Add((path, arguments, runAs));
            OnLaunch();
        }
    }

    private const string RestartExe = @"C:\Program Files\Files Backup\FilesBackup.exe";

    private static void RestartRoutes()
    {
        var timeout = TimeSpan.FromSeconds(5);
        static Task ChildStarts(string args) { RestartAck.SignalFromArgs(args.Split(' ')); return Task.CompletedTask; }

        // 管理者として再起動：シェルは使わない
        var p = new FakeRestartPlatform { IsElevated = false };
        Check(AppRestarter.Restart(p, RestartExe, elevated: true, timeout) == RestartMethod.Elevated &&
              p.Launches.SequenceEqual(new[] { (RestartExe, "--restart", true) }) && p.ShellLaunches.Count == 0, "管理者として再起動は runas で起動");

        // 標準権限から標準権限：これまでどおり直接起動
        p = new FakeRestartPlatform { IsElevated = false };
        Check(AppRestarter.Restart(p, RestartExe, elevated: false, timeout) == RestartMethod.Direct &&
              p.Launches.SequenceEqual(new[] { (RestartExe, "--restart", false) }) && p.ShellLaunches.Count == 0, "標準権限からの再起動は直接起動");

        // 管理者から標準権限：シェル経由だけで起動する
        p = new FakeRestartPlatform { ViaShell = ChildStarts };
        Check(AppRestarter.Restart(p, RestartExe, elevated: false, timeout) == RestartMethod.ViaShell &&
              p.ShellLaunches.Count == 1 && p.Launches.Count == 0, "管理者から標準権限へはシェル経由で1回だけ起動");
        var launched = p.ShellLaunches[0];
        Check(launched.Path == RestartExe && launched.Dir == @"C:\Program Files\Files Backup", "空白を含むパスと作業フォルダをそのまま渡す");
        Check(System.Text.RegularExpressions.Regex.IsMatch(launched.Args, "^--restart --restart-ack=[0-9a-f]{32}$"), $"再起動と合図の引数（{launched.Args}）");
    }

    private static void RestartFallbacks()
    {
        void Falls(string name, FakeRestartPlatform p, bool shellCalled, string reason, int timeoutMs = 200)
        {
            string log = Logger.GetLogPath();
            long before = File.Exists(log) ? File.ReadAllText(log).Length : 0;
            var method = AppRestarter.Restart(p, RestartExe, elevated: false, TimeSpan.FromMilliseconds(timeoutMs));
            string added = File.ReadAllText(Logger.GetLogPath())[(int)before..];
            Check(method == RestartMethod.FallbackDirect && p.ShellLaunches.Count == (shellCalled ? 1 : 0) &&
                  p.Launches.SequenceEqual(new[] { (RestartExe, "--restart", false) }), $"{name}：直接起動に1回だけ切り替える");
            Check(added.Contains("[WARN]") && added.Contains(reason), $"{name}：理由をログに残す（{added.Trim()}）");
        }

        Falls("保存先の差し替え中", new FakeRestartPlatform { IsDataDirOverridden = true }, false, "環境変数");
        Falls("シェルも管理者", new FakeRestartPlatform { Shell = () => new("S-1-5-21-1", true) }, false, "シェルも管理者");
        Falls("別のユーザーで昇格", new FakeRestartPlatform { Shell = () => new("S-1-5-21-2", false) }, false, "ユーザーと違います");
        Falls("シェルのユーザーが不明", new FakeRestartPlatform { CurrentUserSid = null, Shell = () => new(null, false) }, false, "ユーザーと違います");
        Falls("シェルを調べられない", new FakeRestartPlatform { Shell = () => throw new InvalidOperationException("シェルが動いていません") }, false, "シェルが動いていません");
        Falls("COM のエラー", new FakeRestartPlatform { ViaShell = _ => Task.FromException(new System.Runtime.InteropServices.COMException("RPC 失敗")) }, true, "RPC 失敗");
        Falls("シェルが応答しない", new FakeRestartPlatform { ViaShell = _ => new TaskCompletionSource().Task }, true, "応答しません");
        Falls("起動の合図が無い", new FakeRestartPlatform(), true, "確認できません");

        // 依頼がエラーになっても、子プロセスが起動していれば二重に起動しない
        var p = new FakeRestartPlatform
        {
            ViaShell = args =>
            {
                RestartAck.SignalFromArgs(args.Split(' '));
                return Task.FromException(new InvalidOperationException("切断"));
            },
        };
        Check(AppRestarter.Restart(p, RestartExe, elevated: false, TimeSpan.FromSeconds(5)) == RestartMethod.ViaShell && p.Launches.Count == 0,
              "エラーになっても起動の合図があれば直接起動しない");

        // 切り替えた後に遅れて起動した子プロセスは、終了する側になる
        p = new FakeRestartPlatform();
        AppRestarter.Restart(p, RestartExe, elevated: false, TimeSpan.FromMilliseconds(50));
        Check(!RestartAck.SignalFromArgs(p.ShellLaunches[0].Args.Split(' ')), "遅れて起動した子プロセスは続行しない");
        Check(RestartAck.SignalFromArgs(p.Launches[0].Args.Split(' ')), "直接起動した子プロセスは続行する");

        // 直接起動の失敗は呼び出し元に伝える（元のプロセスを終了させない）
        p = new FakeRestartPlatform { IsDataDirOverridden = true, OnLaunch = () => throw new System.ComponentModel.Win32Exception(2) };
        bool thrown = false;
        try { AppRestarter.Restart(p, RestartExe, elevated: false); }
        catch (System.ComponentModel.Win32Exception) { thrown = true; }
        Check(thrown, "切り替え後の起動にも失敗したら例外を伝える");
    }

    private static void RestartAckSignal()
    {
        using (var ack = new RestartAck())
        {
            Check(!ack.Wait(TimeSpan.Zero), "合図の前は待つ");
            Check(!RestartAck.SignalFromArgs(new[] { "app.exe", AppRestarter.AckArgPrefix + Guid.NewGuid().ToString("N") }) && !ack.Wait(TimeSpan.Zero),
                  "別の識別子では合図しない");
            Check(RestartAck.SignalFromArgs(new[] { "app.exe", AppRestarter.BuildArguments(ack.Id).Split(' ')[1] }) && ack.Wait(TimeSpan.Zero),
                  "同じ識別子で合図が届く");
        }
        Check(RestartAck.SignalFromArgs(new[] { "app.exe" }) && RestartAck.SignalFromArgs(new[] { "app.exe", "--tray" }), "合図の引数が無ければそのまま起動");
        Check(!RestartAck.SignalFromArgs(new[] { AppRestarter.AckArgPrefix }) && !RestartAck.SignalFromArgs(new[] { AppRestarter.AckArgPrefix + @"..\x" }),
              "識別子の形でない引数は受け付けない");

        // 実際のトークンの確認（読むだけ。何も起動しない）
        var real = new RestartPlatform();
        Check(real.CurrentUserSid?.StartsWith("S-1-") == true, "自分の SID を取得");
        try
        {
            var shell = real.GetShellIdentity();
            Check(shell.UserSid?.StartsWith("S-1-") == true, $"シェルのユーザーを取得（管理者: {shell.IsElevated}）");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Console.WriteLine($"  （シェルを確認できない環境のため省略: {ex.Message}）");
        }
    }
}
