using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

internal static partial class Program
{
    private static void UnsavedRunGuard()
    {
        int promptCount = 0, savedTasks = 0, savedIgnore = 0, savedSchedule = 0;

        // 1. 未保存が無ければ確認せず続行
        bool ok = UnsavedInputGuard.ConfirmUnsavedBeforeRun(
            false, false, false,
            _ => { promptCount++; return UnsavedInputGuard.UnsavedPromptChoice.Cancel; },
            () => { savedTasks++; return true; },
            () => { savedIgnore++; return true; },
            () => { savedSchedule++; return true; });
        Check(ok && promptCount == 0 && UnsavedInputGuard.BuildUnsavedRunPrompt(false, false, false) == null,
            "未保存が無ければ確認せず続行する");

        // 2. 除外設定のみ未保存：「はい」で除外設定だけ保存して続行
        string? seenMsg = null;
        ok = UnsavedInputGuard.ConfirmUnsavedBeforeRun(
            false, true, false,
            msg => { seenMsg = msg; return UnsavedInputGuard.UnsavedPromptChoice.Save; },
            () => { savedTasks++; return true; },
            () => { savedIgnore++; return true; },
            () => { savedSchedule++; return true; });
        Check(ok && savedTasks == 0 && savedIgnore == 1 && savedSchedule == 0 &&
              seenMsg != null && seenMsg.Contains("除外設定"),
            "除外設定のみ未保存：「はい」で除外設定を保存して続行する");

        // 3. スケジュールのみ未保存：「いいえ」なら保存せず続行、「キャンセル」なら中止
        ok = UnsavedInputGuard.ConfirmUnsavedBeforeRun(
            false, false, true,
            msg => { seenMsg = msg; return UnsavedInputGuard.UnsavedPromptChoice.ContinueWithoutSaving; },
            () => { savedTasks++; return true; },
            () => { savedIgnore++; return true; },
            () => { savedSchedule++; return true; });
        Check(ok && savedSchedule == 0 && seenMsg != null && seenMsg.Contains("スケジュール"),
            "スケジュールのみ未保存：「いいえ」なら保存済みの設定で続行する");

        ok = UnsavedInputGuard.ConfirmUnsavedBeforeRun(
            false, false, true,
            _ => UnsavedInputGuard.UnsavedPromptChoice.Cancel,
            () => { savedTasks++; return true; },
            () => { savedIgnore++; return true; },
            () => { savedSchedule++; return true; });
        Check(!ok && savedSchedule == 0, "「キャンセル」なら続行しない");

        // 4. 複数未保存：すべての未保存項目を順に保存し、途中で失敗したら中止する
        savedTasks = savedIgnore = savedSchedule = 0;
        ok = UnsavedInputGuard.ConfirmUnsavedBeforeRun(
            true, true, true,
            msg => { seenMsg = msg; return UnsavedInputGuard.UnsavedPromptChoice.Save; },
            () => { savedTasks++; return true; },
            () => { savedIgnore++; return false; },
            () => { savedSchedule++; return true; });
        Check(!ok && savedTasks == 1 && savedIgnore == 1 && savedSchedule == 0 &&
              seenMsg != null && seenMsg.Contains("バックアップ設定") && seenMsg.Contains("除外設定") && seenMsg.Contains("スケジュール"),
            "複数未保存：途中で保存失敗したら後続を保存せず中止する");

        savedTasks = savedIgnore = savedSchedule = 0;
        ok = UnsavedInputGuard.ConfirmUnsavedBeforeRun(
            true, true, true,
            _ => UnsavedInputGuard.UnsavedPromptChoice.Save,
            () => { savedTasks++; return true; },
            () => { savedIgnore++; return true; },
            () => { savedSchedule++; return true; });
        Check(ok && savedTasks == 1 && savedIgnore == 1 && savedSchedule == 1,
            "複数未保存：すべて保存できれば続行する");

        // 5. 英語表示でも文言が正しく組み立てられる
        try
        {
            L.Set(english: true);
            string? enIgnore = UnsavedInputGuard.BuildUnsavedRunPrompt(false, true, false);
            string? enMulti = UnsavedInputGuard.BuildUnsavedRunPrompt(true, true, false);
            Check(enIgnore != null && enIgnore.Contains("exclusions") &&
                  enMulti != null && enMulti.Contains("Backup jobs") && enMulti.Contains("Exclusions"),
                "英語表示でも未保存確認の文言が正しく作られる");
        }
        finally
        {
            L.Set(english: false);
        }
    }

    private static void IgnorePresetsApplyAndDedup()
    {
        Check(IgnorePresets.All.Count >= 2, $"定番プリセットが 2 種類以上ある（{IgnorePresets.All.Count} 種類）");
        Check(IgnorePresets.DevProject.Rules.Any(r => r.Kind == IgnoreRuleKind.FolderName && r.Value == ".git") &&
              IgnorePresets.DevProject.Rules.Any(r => r.Kind == IgnoreRuleKind.FolderName && r.Value == "node_modules") &&
              IgnorePresets.DevProject.Rules.Any(r => r.Kind == IgnoreRuleKind.FolderName && r.Value == "bin") &&
              IgnorePresets.DevProject.Rules.Any(r => r.Kind == IgnoreRuleKind.FolderName && r.Value == "obj") &&
              IgnorePresets.DevProject.Rules.Any(r => r.Kind == IgnoreRuleKind.FolderName && r.Value == "__pycache__"),
            "開発プロジェクト向けプリセットに主要フォルダが含まれる");
        Check(IgnorePresets.TempAndCache.Rules.Any(r => r.Kind == IgnoreRuleKind.Extension && r.Value == ".tmp") &&
              IgnorePresets.TempAndCache.Rules.Any(r => r.Kind == IgnoreRuleKind.Pattern && r.Value == "**/Cache/**"),
            "一時ファイル・キャッシュ向けプリセットに主要ルールが含まれる");

        // 空のリストに追加 → 2 回目は全件スキップ（重複なし）
        var list = new List<IgnoreRuleEntry>();
        var first = IgnorePresets.ApplyTo(list, IgnorePresets.DevProject);
        Check(first.AddedCount == IgnorePresets.DevProject.Rules.Count && first.SkippedCount == 0 &&
              list.Count == IgnorePresets.DevProject.Rules.Count,
            $"初回適用で全件追加される（{first.AddedCount} 件）");

        var second = IgnorePresets.ApplyTo(list, IgnorePresets.DevProject);
        Check(second.AddedCount == 0 && second.SkippedCount == IgnorePresets.DevProject.Rules.Count &&
              list.Count == IgnorePresets.DevProject.Rules.Count,
            "同じプリセットを再適用しても重複追加しない");

        // 大文字小文字や拡張子表記ゆれ・末尾スラッシュがあっても重複として除外
        var existing = new List<IgnoreRuleEntry>
        {
            new(IgnoreRuleKind.Extension, "TMP"),
            new(IgnoreRuleKind.FolderName, "cache\\"),
            new(IgnoreRuleKind.Pattern, "thumbs.db"),
        };
        var mixed = IgnorePresets.ApplyTo(existing, IgnorePresets.TempAndCache);
        Check(mixed.SkippedCount == 3 && mixed.AddedCount == IgnorePresets.TempAndCache.Rules.Count - 3,
            $"表記ゆれ（大文字小文字・ドット無し・末尾区切り）も重複としてスキップ（追加 {mixed.AddedCount}, スキップ {mixed.SkippedCount}）");

        // IgnoreConfig 経由の適用と Normalize 互換性
        var cfg = new IgnoreConfig();
        var r1 = IgnorePresets.ApplyTo(cfg, IgnorePresets.DevProject);
        var r2 = IgnorePresets.ApplyTo(cfg, IgnorePresets.TempAndCache);
        var normalized = cfg.Normalize();
        Check(r1.AddedCount > 0 && r2.AddedCount > 0 &&
              normalized.FolderNames.Contains(".git") &&
              normalized.Extensions.Contains(".tmp") &&
              normalized.Patterns.Contains("~$*") &&
              normalized.Patterns.Contains(".DS_Store"),
            "プリセットを IgnoreConfig へ適用して Normalize しても欠落しない");
    }

    private static void IgnoreMatcherTestPath()
    {
        string src = D("ign_test_src");
        string dst = Path.Combine(_root, "ign_test_dst");
        string blockedDir = Path.Combine(src, "blocked_dir");

        var cfg = new IgnoreConfig
        {
            Paths = { blockedDir },
            Extensions = { ".tmp" },
            Patterns = { "build/*.o", "**/Cache/**", "*.tar.gz", "~$*", ".DS_Store" },
            FolderNames = { ".git", "node_modules" },
        };

        var files = new[]
        {
            Path.Combine(src, "keep.txt"),
            Path.Combine(src, "notes.tmp"),
            Path.Combine(src, "blocked_dir", "inside.txt"),
            Path.Combine(src, "app", "node_modules", "pkg", "index.js"),
            Path.Combine(src, ".git", "config"),
            Path.Combine(src, "build", "main.o"),
            Path.Combine(src, "build", "main.c"),
            Path.Combine(src, "sub", "Cache", "data.bin"),
            Path.Combine(src, "archive.tar.gz"),
            Path.Combine(src, "~$draft.docx"),
            Path.Combine(src, ".DS_Store"),
        };
        foreach (var f in files) F(f, "data");

        // 実際の BackupManager でコピーした結果と、IgnoreMatcher.TestPath の判定が全ファイルで一致する
        M(new[] { (src, dst) }, cfg).ExecuteAllWithResult();
        var matcher = new IgnoreMatcher(cfg);
        bool allMatchProd = true;
        foreach (var f in files)
        {
            string rel = Path.GetRelativePath(src, f);
            bool copiedInProd = File.Exists(Path.Combine(dst, rel));
            var testResult = matcher.TestPath(f, sourceRoots: new[] { src });
            if (copiedInProd == testResult.IsExcluded)
            {
                allMatchProd = false;
                Console.WriteLine($"  不一致: {rel} prodCopied={copiedInProd} testExcluded={testResult.IsExcluded} ({testResult.Kind}:{testResult.MatchedRule})");
            }
        }
        Check(allMatchProd, "IgnoreMatcher.TestPath の結果が本番 BackupManager のコピー結果と全ファイルで一致する");

        // 各ルール種別と一致ルールの報告
        var rExt = matcher.TestPath(@"C:\work\a.TMP", isDirectory: false);
        Check(rExt.IsExcluded && rExt.Kind == IgnoreMatchKind.Extension && rExt.MatchedRule == ".tmp",
            $"拡張子一致のルール名を返す（{rExt.Kind}:{rExt.MatchedRule}）");

        var rFolder = matcher.TestPath(@"C:\work\app\node_modules\lodash\index.js", isDirectory: false);
        Check(rFolder.IsExcluded && rFolder.Kind == IgnoreMatchKind.FolderName && rFolder.MatchedRule == "node_modules",
            $"親フォルダ名一致のルール名を返す（{rFolder.Kind}:{rFolder.MatchedRule}）");

        var rPath = matcher.TestPath(Path.Combine(blockedDir, "sub", "deep.txt"));
        Check(rPath.IsExcluded && rPath.Kind == IgnoreMatchKind.Path && rPath.MatchedRule == blockedDir,
            $"親パス一致のルール名を返す（{rPath.Kind}:{rPath.MatchedRule}）");

        var rGlob = matcher.TestPath(@"C:\work\build\main.o", isDirectory: false, sourceRoots: new[] { @"C:\work" });
        Check(rGlob.IsExcluded && rGlob.Kind == IgnoreMatchKind.Pattern && rGlob.MatchedRule == "build/*.o",
            $"ワイルドカード一致のルール名を返す（{rGlob.Kind}:{rGlob.MatchedRule}）");

        var rForced = matcher.TestPath(@"C:\pagefile.sys", isDirectory: false);
        Check(rForced.IsExcluded && rForced.Kind == IgnoreMatchKind.AlwaysExcluded,
            $"強制除外（ドライブ直下の pagefile.sys）を判定できる（{rForced.Kind}:{rForced.MatchedRule}）");

        var rVer = matcher.TestPath($@"C:\backup\{BackupManager.VersionsFolderName}\2026-01-01\a.txt");
        Check(rVer.IsExcluded && rVer.Kind == IgnoreMatchKind.AlwaysExcluded,
            "世代フォルダ（.FilesBackup-versions）配下も強制除外として判定する");

        // フォルダ/ファイルの区別と未実在パス・引用符・相対パス・コピー元より上のフォルダ
        Check(!matcher.TestPath(@"C:\work\folder.tmp\").IsExcluded,
            "末尾区切りのフォルダは拡張子ルール（.tmp）に一致しない");
        Check(matcher.TestPath(@"C:\work\.git").IsExcluded,
            "未実在パスでもフォルダ名ルール（.git）に一致する");
        Check(matcher.TestPath("\"C:\\work\\a.tmp\"").IsExcluded,
            "引用符付きパス（エクスプローラーのパスのコピー）も判定できる");
        Check(matcher.TestPath(@"sub/node_modules/a.js").IsExcluded &&
              matcher.TestPath(@"build/main.o").IsExcluded &&
              !matcher.TestPath(@"src/main.cs").IsExcluded,
            "相対パスでも除外/対象を判定できる");

        var aboveSourceMatcher = new IgnoreMatcher(new IgnoreConfig { FolderNames = { "Cache" } });
        Check(!aboveSourceMatcher.TestPath(@"C:\Cache\myproj\keep.txt", isDirectory: false, sourceRoots: new[] { @"C:\Cache\myproj" }).IsExcluded &&
              aboveSourceMatcher.TestPath(@"C:\Cache\myproj\Cache\drop.txt", isDirectory: false, sourceRoots: new[] { @"C:\Cache\myproj" }).IsExcluded,
            "コピー元より上の親フォルダ名は除外せず、コピー元配下の同名フォルダだけ除外する");

        // 未保存の編集中ルール（メモリ上の IgnoreConfig）で即座に判定が変わる
        var draft = new IgnoreConfig();
        Check(!new IgnoreMatcher(draft).TestPath(@"D:\docs\draft.bak").IsExcluded, "ルール追加前は対象になる");
        IgnorePresets.ApplyTo(draft, IgnorePresets.TempAndCache);
        var afterDraft = new IgnoreMatcher(draft).TestPath(@"D:\docs\draft.bak");
        Check(afterDraft.IsExcluded && afterDraft.MatchedRule == ".bak", "未保存の編集中ルール追加後は即座に除外と判定される");

        // 入力途中の不正文字で例外を投げない
        Check(!matcher.TestPath("C:\\bad|path\0name").IsExcluded, "不正な文字を含んでも例外にならない");
    }

    private static void IgnoreMatcherRegressions()
    {
        // B1: ミラー削除保護 — コピー元がドライブ直下（例 E:\）、コピー先がサブフォルダ（例 Z:\bk）、
        // SkipHiddenAndSystem=false のときも、コピー先にあるドライブ直下システム項目相当は保護される
        var emptyMatcher = new IgnoreMatcher(new IgnoreConfig());
        string dstRoot = D("reg_b1_dst");
        var b1Items = new (string Name, bool IsDir)[]
        {
            ("$RECYCLE.BIN", true),
            ("System Volume Information", true),
            ("pagefile.sys", false),
            ("DumpStack.log", false),
            ("hiberfil.sys", false),
            ("swapfile.sys", false),
            ("DumpStack.log.tmp", false),
        };

        var mirrorMgr = M(Array.Empty<(string, string)>(), options: new BackupOptions { SkipHiddenAndSystem = false, UseShadowCopy = false });
        var isProtectedMethod = typeof(BackupManager).GetMethod("IsProtectedFromMirror", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        bool allProtectedMatcher = true;
        bool allProtectedManager = true;
        foreach (var (name, isDir) in b1Items)
        {
            string dstPath = Path.Combine(dstRoot, name);
            string srcEq = Path.Combine(@"E:\", name);
            if (!emptyMatcher.IsExcludedForMirror(dstPath, name, srcEq, isDir, @"E:\", dstRoot))
                allProtectedMatcher = false;

            FileSystemInfo fsi;
            if (isDir)
            {
                Directory.CreateDirectory(dstPath);
                fsi = new DirectoryInfo(dstPath);
            }
            else
            {
                F(dstPath, "sys");
                fsi = new FileInfo(dstPath);
            }
            if (!(bool)isProtectedMethod.Invoke(mirrorMgr, new object[] { fsi, srcEq, isDir })!)
                allProtectedManager = false;
        }
        Check(allProtectedMatcher && allProtectedManager,
            "B1: コピー元がドライブ直下のとき、コピー先サブフォルダのシステム項目（$RECYCLE.BIN / System Volume Information / pagefile.sys / DumpStack.log 等）がミラー削除から保護される");

        Check(!emptyMatcher.IsExcludedForMirror(Path.Combine(dstRoot, "sub", "pagefile.sys"), "pagefile.sys", @"E:\sub\pagefile.sys", false, @"E:\", dstRoot),
            "B1: ドライブ直下ではないサブフォルダ内の同名ファイルは強制保護しない");

        // B2: 世代フォルダ（.FilesBackup-versions）やその配下をコピー元にした既存設定がスキップされない
        string verSrcParent = D("reg_b2_parent");
        string verSrcRoot = Path.Combine(verSrcParent, BackupManager.VersionsFolderName);
        string verSrcStamp = Path.Combine(verSrcRoot, "2026-01-01_120000");
        F(Path.Combine(verSrcStamp, "doc.txt"), "older-version");

        Check(!emptyMatcher.IsPathOrAncestorExcluded(verSrcRoot) &&
              !emptyMatcher.IsPathOrAncestorExcluded(verSrcStamp),
            "B2: IsPathOrAncestorExcluded は世代フォルダ自体およびその配下を強制除外しない");
        Check(emptyMatcher.IsPathOrAncestorExcluded(@"C:\$RECYCLE.BIN") &&
              emptyMatcher.IsPathOrAncestorExcluded(@"C:\System Volume Information\sub"),
            "B2: ドライブ直下のシステム項目とその配下は引き続きコピー元除外として判定する");

        string verDst1 = Path.Combine(_root, "reg_b2_dst1");
        var resRoot = M(new[] { (verSrcRoot, verDst1) }).ExecuteAllWithResult();
        Check(resRoot.TaskResults.Count == 1 && resRoot.TaskResults[0].Status == "完了" &&
              resRoot.FilesCopied == 1 &&
              File.ReadAllText(Path.Combine(verDst1, "2026-01-01_120000", "doc.txt")) == "older-version",
            $"B2: 世代フォルダ自体をコピー元にしたバックアップがスキップされずコピーされる（status={resRoot.TaskResults[0].Status}, copied={resRoot.FilesCopied}）");

        string verDst2 = Path.Combine(_root, "reg_b2_dst2");
        var resStamp = M(new[] { (verSrcStamp, verDst2) }).ExecuteAllWithResult();
        Check(resStamp.TaskResults.Count == 1 && resStamp.TaskResults[0].Status == "完了" &&
              resStamp.FilesCopied == 1 &&
              File.ReadAllText(Path.Combine(verDst2, "doc.txt")) == "older-version",
            $"B2: 世代フォルダ内の日時フォルダをコピー元にしたバックアップがスキップされずコピーされる（status={resStamp.TaskResults[0].Status}, copied={resStamp.FilesCopied}）");

        string verArchDst = D("reg_b2_arch");
        var archMgr = M(new[] { (verSrcStamp, verDst2) });
        archMgr.Tasks[0].Archive = true;
        var archCfg = new ArchiveConfig
        {
            Enabled = true,
            Folder = verArchDst,
            PasswordProtected = Secrets.Protect("TestPass1234!"),
            Keep = 2,
        };
        var archOutcomes = archMgr.CreateArchivesNow(archCfg, CancellationToken.None);
        Check(archOutcomes.Count == 1 && archOutcomes[0].ZipPath != null && archOutcomes[0].Files == 1,
            $"B2: 世代フォルダ配下をコピー元にした暗号化アーカイブもスキップされず作成される（files={archOutcomes.FirstOrDefault()?.Files}）");

        // 明示的にパス除外していれば引き続きスキップする
        var explicitMatcher = new IgnoreMatcher(new IgnoreConfig { Paths = { verSrcRoot } });
        Check(explicitMatcher.IsPathOrAncestorExcluded(verSrcStamp),
            "B2: 世代フォルダを明示的にパス除外した場合は引き続き除外される");

        // B5: コピー元がドライブ全体（例 C:\）のとき、カレントフォルダが C:\ 以外でも TestPath が本番と同じ結果を返す
        string prevCwd = Environment.CurrentDirectory;
        string subCwdOnC = Path.Combine(Path.GetTempPath(), "fb_b5_cwd_" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(subCwdOnC);
        try
        {
            Environment.CurrentDirectory = subCwdOnC;
            string driveRoot = Path.GetPathRoot(subCwdOnC)!; // 通常 "C:\"
            var driveMatcher = new IgnoreMatcher(new IgnoreConfig
            {
                FolderNames = { "node_modules" },
                Patterns = { "build/*.o" },
            });

            var hitNode = driveMatcher.TestPath(Path.Combine(driveRoot, "work", "node_modules", "index.js"), isDirectory: false, sourceRoots: new[] { driveRoot });
            var hitGlob = driveMatcher.TestPath(Path.Combine(driveRoot, "build", "main.o"), isDirectory: false, sourceRoots: new[] { driveRoot });
            var keepFile = driveMatcher.TestPath(Path.Combine(driveRoot, "work", "keep.txt"), isDirectory: false, sourceRoots: new[] { driveRoot });

            Check(hitNode.IsExcluded && hitNode.Kind == IgnoreMatchKind.FolderName && hitNode.MatchedRule == "node_modules",
                $"B5: カレントがサブフォルダでもドライブ直下コピー元（{driveRoot}）配下のフォルダ名ルールが一致する（excluded={hitNode.IsExcluded}, kind={hitNode.Kind}）");
            Check(hitGlob.IsExcluded && hitGlob.Kind == IgnoreMatchKind.Pattern && hitGlob.MatchedRule == "build/*.o",
                $"B5: ドライブ直下コピー元（{driveRoot}）配下の相対パターンが一致する（excluded={hitGlob.IsExcluded}, kind={hitGlob.Kind}）");
            Check(!keepFile.IsExcluded,
                "B5: ドライブ直下コピー元配下の通常ファイルは対象になる");
        }
        finally
        {
            Environment.CurrentDirectory = prevCwd;
            try { Directory.Delete(subCwdOnC, recursive: true); } catch { }
        }

        // NB3: コピー元フォルダ自身の名前がフォルダ名ルールと一致しても、本番と同様にコピー元自体は除外しない
        var binMatcher = new IgnoreMatcher(new IgnoreConfig { FolderNames = { "bin" } });
        Check(!binMatcher.TestPath(@"C:\w\bin", isDirectory: true, sourceRoots: new[] { @"C:\w\bin" }).IsExcluded &&
              !binMatcher.TestPath(@"C:\w\bin\app.exe", isDirectory: false, sourceRoots: new[] { @"C:\w\bin" }).IsExcluded &&
              binMatcher.TestPath(@"C:\w\bin\bin\app.exe", isDirectory: false, sourceRoots: new[] { @"C:\w\bin" }).IsExcluded,
            "NB3: コピー元自身の名前がフォルダ名ルールと一致しても除外せず、配下の同名フォルダだけ除外する");

        // R1 (B1 残り): ネットワークドライブが共有内サブフォルダ（Y: → \\nas\share\sub）に割り当てられているとき、
        // コピー元側・コピー先側のどちらでもドライブ直下システム項目がミラー削除から保護され、コピー元でも除外される
        char y = UnusedDriveLetter();
        var mirrorNoSkipHidden = new BackupOptions { MirrorMode = true, KeepVersions = false, SkipHiddenAndSystem = false, UseShadowCopy = false };

        // 1) コピー元がサブフォルダ割り当て（実際の BackupManager でミラー実行）
        string r1SrcSub = D(Path.Combine("reg_r1_src_share", "sub"));
        string r1DstForSrc = D("reg_r1_dst_for_src");
        F(Path.Combine(r1SrcSub, "keep.txt"), "keep");
        F(Path.Combine(r1DstForSrc, "keep.txt"), "keep");
        F(Path.Combine(r1DstForSrc, "extra.txt"), "remove-me");
        F(Path.Combine(r1DstForSrc, "$RECYCLE.BIN", "bin.dat"), "bin");
        F(Path.Combine(r1DstForSrc, "System Volume Information", "svi.dat"), "svi");
        F(Path.Combine(r1DstForSrc, "pagefile.sys"), "pf");
        F(Path.Combine(r1DstForSrc, "hiberfil.sys"), "hf");
        F(Path.Combine(r1DstForSrc, "swapfile.sys"), "sf");
        F(Path.Combine(r1DstForSrc, "DumpStack.log"), "dl");
        F(Path.Combine(r1DstForSrc, "DumpStack.log.tmp"), "dlt");
        F(Path.Combine(r1DstForSrc, "nested", "pagefile.sys"), "nested-pf");

        WithMapping(y, null, new(Connected: r1SrcSub), () =>
        {
            var r = M(new[] { ($"{y}:\\", r1DstForSrc) }, options: mirrorNoSkipHidden).ExecuteAllWithResult();
            bool rootProtected =
                Directory.Exists(Path.Combine(r1DstForSrc, "$RECYCLE.BIN")) &&
                Directory.Exists(Path.Combine(r1DstForSrc, "System Volume Information")) &&
                File.Exists(Path.Combine(r1DstForSrc, "pagefile.sys")) &&
                File.Exists(Path.Combine(r1DstForSrc, "hiberfil.sys")) &&
                File.Exists(Path.Combine(r1DstForSrc, "swapfile.sys")) &&
                File.Exists(Path.Combine(r1DstForSrc, "DumpStack.log")) &&
                File.Exists(Path.Combine(r1DstForSrc, "DumpStack.log.tmp"));
            Check(r.TaskResults[0].Status == "完了" &&
                  File.Exists(Path.Combine(r1DstForSrc, "keep.txt")) &&
                  !File.Exists(Path.Combine(r1DstForSrc, "extra.txt")) &&
                  rootProtected &&
                  !File.Exists(Path.Combine(r1DstForSrc, "nested", "pagefile.sys")),
                "R1: コピー元がサブフォルダ割り当てドライブのとき、直下システム項目はミラー削除から保護され、配下の同名ファイルと不要ファイルは削除される");
        });

        // 2) コピー先がサブフォルダ割り当て（実際の BackupManager でミラー実行）
        string r1LocalSrc = D("reg_r1_local_src");
        string r1DstSub = D(Path.Combine("reg_r1_dst_share", "sub"));
        F(Path.Combine(r1LocalSrc, "keep.txt"), "keep");
        F(Path.Combine(r1DstSub, "keep.txt"), "keep");
        F(Path.Combine(r1DstSub, "extra.txt"), "remove-me");
        F(Path.Combine(r1DstSub, "$RECYCLE.BIN", "bin.dat"), "bin");
        F(Path.Combine(r1DstSub, "pagefile.sys"), "pf");
        F(Path.Combine(r1DstSub, "nested", "pagefile.sys"), "nested-pf");

        WithMapping(y, null, new(Connected: r1DstSub), () =>
        {
            var r = M(new[] { (r1LocalSrc, $"{y}:\\") }, options: mirrorNoSkipHidden).ExecuteAllWithResult();
            Check(r.TaskResults[0].Status == "完了" &&
                  File.Exists(Path.Combine(r1DstSub, "keep.txt")) &&
                  !File.Exists(Path.Combine(r1DstSub, "extra.txt")) &&
                  Directory.Exists(Path.Combine(r1DstSub, "$RECYCLE.BIN")) &&
                  File.Exists(Path.Combine(r1DstSub, "pagefile.sys")) &&
                  !File.Exists(Path.Combine(r1DstSub, "nested", "pagefile.sys")),
                "R1: コピー先がサブフォルダ割り当てドライブのとき、直下システム項目はミラー削除から保護され、配下の同名ファイルと不要ファイルは削除される");
        });

        // 3) サブフォルダ割り当てドライブでのコピー元除外・コピー元スキップ・パステスト一致
        string r1CopySrcSub = D(Path.Combine("reg_r1_copy_share", "sub"));
        string r1CopyDst = Path.Combine(_root, "reg_r1_copy_dst");
        F(Path.Combine(r1CopySrcSub, "keep.txt"), "keep");
        F(Path.Combine(r1CopySrcSub, "$RECYCLE.BIN", "bin.dat"), "bin");
        F(Path.Combine(r1CopySrcSub, "pagefile.sys"), "pf");
        F(Path.Combine(r1CopySrcSub, "nested", "pagefile.sys"), "nested-pf");

        WithMapping(y, null, new(Connected: r1CopySrcSub), () =>
        {
            var copyRes = M(new[] { ($"{y}:\\", r1CopyDst) }, options: new BackupOptions { SkipHiddenAndSystem = false, UseShadowCopy = false }).ExecuteAllWithResult();
            Check(copyRes.TaskResults[0].Status == "完了" &&
                  File.Exists(Path.Combine(r1CopyDst, "keep.txt")) &&
                  File.Exists(Path.Combine(r1CopyDst, "nested", "pagefile.sys")) &&
                  !Directory.Exists(Path.Combine(r1CopyDst, "$RECYCLE.BIN")) &&
                  !File.Exists(Path.Combine(r1CopyDst, "pagefile.sys")),
                "R1: サブフォルダ割り当てドライブ直下のシステム項目はコピー元でも除外され、配下の同名ファイルはコピーされる");

            var m = new IgnoreMatcher(new IgnoreConfig());
            Check(m.IsPathOrAncestorExcluded(Path.Combine(r1CopySrcSub, "$RECYCLE.BIN")) &&
                  m.IsPathOrAncestorExcluded(Path.Combine(r1CopySrcSub, "$RECYCLE.BIN", "inner")),
                "R1: サブフォルダ割り当てドライブ直下のシステム項目とその配下はコピー元スキップ対象になる");

            var tUnc = m.TestPath(Path.Combine(r1CopySrcSub, "pagefile.sys"), isDirectory: false);
            var tDrv = m.TestPath($@"{y}:\pagefile.sys", isDirectory: false);
            var tAnc = m.TestPath(Path.Combine(r1CopySrcSub, "$RECYCLE.BIN", "a.txt"), isDirectory: false);
            var tSub = m.TestPath(Path.Combine(r1CopySrcSub, "nested", "pagefile.sys"), isDirectory: false);
            Check(tUnc.IsExcluded && tUnc.Kind == IgnoreMatchKind.AlwaysExcluded &&
                  tDrv.IsExcluded && tDrv.Kind == IgnoreMatchKind.AlwaysExcluded &&
                  tAnc.IsExcluded && tAnc.Kind == IgnoreMatchKind.AlwaysExcluded &&
                  !tSub.IsExcluded,
                "R1: パステストでもサブフォルダ割り当てドライブ直下のシステム項目が強制除外と判定される");
        });

        // 4) UNC 共有サブフォルダ（\\nas\share\sub）での判定と NB-3（直下パス除外・ネットワークドライブ読み替え）
        WithMapping(y, null, new(Connected: @"\\nas\share\sub"), () =>
        {
            var m = new IgnoreMatcher(new IgnoreConfig());
            Check(m.IsExcludedForMirror(@"C:\bk\$RECYCLE.BIN", "$RECYCLE.BIN", @"\\nas\share\sub\$RECYCLE.BIN", true, @"\\nas\share\sub", @"C:\bk") &&
                  m.IsExcludedForMirror(@"\\nas\share\sub\pagefile.sys", "pagefile.sys", @"C:\src\pagefile.sys", false, @"C:\src", @"\\nas\share\sub") &&
                  !m.IsExcludedForMirror(@"C:\bk\deep\pagefile.sys", "pagefile.sys", @"\\nas\share\sub\deep\pagefile.sys", false, @"\\nas\share\sub", @"C:\bk") &&
                  m.TestPath(@"\\nas\share\sub\pagefile.sys", isDirectory: false).Kind == IgnoreMatchKind.AlwaysExcluded,
                "R1: UNC 共有サブフォルダ割り当て（\\\\nas\\share\\sub）でもミラー保護・パステストが一致する");
        });

        // NB-3: ドライブ/共有直下そのもののパス除外、およびネットワークドライブ解決後のワイルドカード・コピー元判定
        var rootPathMatcher = new IgnoreMatcher(new IgnoreConfig { Paths = { @"D:\", @"\\nas\share" } });
        var hitDriveRoot = rootPathMatcher.TestPath(@"D:\work\a.txt", isDirectory: false);
        var hitShareRoot = rootPathMatcher.TestPath(@"\\nas\share\work\a.txt", isDirectory: false);
        Check(hitDriveRoot.IsExcluded && hitDriveRoot.Kind == IgnoreMatchKind.Path &&
              hitShareRoot.IsExcluded && hitShareRoot.Kind == IgnoreMatchKind.Path,
            "NB-3: ドライブ直下や共有直下をパス除外すると、配下のファイルもパステストで除外と判定される");

        WithMapping(y, null, new(Connected: @"\\nas\share"), () =>
        {
            var globDrvMatcher = new IgnoreMatcher(new IgnoreConfig { Patterns = { $@"{y}:\w\*.bak" } });
            var globUncMatcher = new IgnoreMatcher(new IgnoreConfig { Patterns = { @"\\nas\share\w\*.bak" } });
            Check(!globDrvMatcher.TestPath($@"{y}:\w\a.bak", isDirectory: false).IsExcluded &&
                  globUncMatcher.TestPath($@"{y}:\w\a.bak", isDirectory: false).Kind == IgnoreMatchKind.Pattern,
                "NB-3: パステストはネットワークドライブを UNC に読み替えてワイルドカードを照合し、本番と一致する");

            var srcBinMatcher = new IgnoreMatcher(new IgnoreConfig { FolderNames = { "bin" } });
            string[] srcRoots = new[] { $@"{y}:\bin" };
            Check(!srcBinMatcher.TestPath(@"\\nas\share\bin\app.exe", isDirectory: false, sourceRoots: srcRoots).IsExcluded &&
                  srcBinMatcher.TestPath(@"\\nas\share\bin\bin\app.exe", isDirectory: false, sourceRoots: srcRoots).Kind == IgnoreMatchKind.FolderName,
                "NB-3: コピー元をドライブ文字で指定して UNC でテストしても、コピー元自身にはフォルダ名ルールを当てない");
        });

        // PR #79 r3 NB-1: 実行の途中でネットワークドライブ割り当てが外れても、ミラー削除保護（強制除外 7 項目）が維持され、
        // 消すべき不要ファイル・サブフォルダ内の同名ファイルは引き続き削除される
        string nb1Task1Src = D("reg_nb1_t1_src");
        string nb1Task1Dst = D("reg_nb1_t1_dst");
        string nb1Task2Src = D("reg_nb1_t2_src");
        string nb1DstSub = D(Path.Combine("reg_nb1_share", "sub"));
        F(Path.Combine(nb1Task1Src, "first.txt"), "first");
        F(Path.Combine(nb1Task2Src, "keep.txt"), "keep");
        F(Path.Combine(nb1DstSub, "keep.txt"), "keep");
        F(Path.Combine(nb1DstSub, "extra.txt"), "remove-me");
        F(Path.Combine(nb1DstSub, "$RECYCLE.BIN", "bin.dat"), "bin");
        F(Path.Combine(nb1DstSub, "System Volume Information", "svi.dat"), "svi");
        F(Path.Combine(nb1DstSub, "pagefile.sys"), "pf");
        F(Path.Combine(nb1DstSub, "hiberfil.sys"), "hf");
        F(Path.Combine(nb1DstSub, "swapfile.sys"), "sf");
        F(Path.Combine(nb1DstSub, "DumpStack.log"), "dl");
        F(Path.Combine(nb1DstSub, "DumpStack.log.tmp"), "dlt");
        F(Path.Combine(nb1DstSub, "nested", "pagefile.sys"), "nested-pf");

        WithMapping(y, null, new(Connected: nb1DstSub), () =>
        {
            bool dropped = false;
            var dropMidRun = new SyncProgress<BackupProgress>(_ =>
            {
                if (!dropped)
                {
                    dropped = true;
                    // 実行途中で割り当てが外れ、30 秒キャッシュも失効した状態を再現
                    NetworkPaths.Source = new FakeMappings();
                }
            });

            var mgr = M(new[]
            {
                (nb1Task1Src, nb1Task1Dst),
                (nb1Task2Src, nb1DstSub),
            }, options: mirrorNoSkipHidden);
            var res = mgr.ExecuteAllWithResult(progress: dropMidRun);

            bool all7Protected =
                Directory.Exists(Path.Combine(nb1DstSub, "$RECYCLE.BIN")) &&
                Directory.Exists(Path.Combine(nb1DstSub, "System Volume Information")) &&
                File.Exists(Path.Combine(nb1DstSub, "pagefile.sys")) &&
                File.Exists(Path.Combine(nb1DstSub, "hiberfil.sys")) &&
                File.Exists(Path.Combine(nb1DstSub, "swapfile.sys")) &&
                File.Exists(Path.Combine(nb1DstSub, "DumpStack.log")) &&
                File.Exists(Path.Combine(nb1DstSub, "DumpStack.log.tmp"));
            Check(dropped &&
                  res.TaskResults.Count == 2 &&
                  res.TaskResults[0].Status == "完了" &&
                  res.TaskResults[1].Status == "完了" &&
                  all7Protected &&
                  File.Exists(Path.Combine(nb1DstSub, "keep.txt")) &&
                  !File.Exists(Path.Combine(nb1DstSub, "extra.txt")) &&
                  !File.Exists(Path.Combine(nb1DstSub, "nested", "pagefile.sys")),
                "r3 NB-1: 実行途中でネットワークドライブ割り当てが外れても強制除外 7 項目はミラー削除から保護され、不要ファイルと配下同名ファイルは削除される");

            // 実行終了後の単体判定経路（パステスト等）では割り当てが外れているため強制除外しない
            var standalone = new IgnoreMatcher(new IgnoreConfig());
            Check(!standalone.TestPath(Path.Combine(nb1DstSub, "pagefile.sys"), isDirectory: false).IsExcluded,
                "r3 NB-1: 単体判定経路（スナップショット無し）では割り当て解除後に従来どおり強制除外しない");

            // 同じ BackupManager を割り当て解除後に再実行した場合は前回のスナップショットを引きずらない
            var resAfterDrop = mgr.ExecuteAllWithResult();
            Check(resAfterDrop.TaskResults[1].Status == "完了" &&
                  !File.Exists(Path.Combine(nb1DstSub, "pagefile.sys")) &&
                  File.Exists(Path.Combine(nb1DstSub, "keep.txt")),
                "r3 NB-1: 実行終了後はスナップショットが解除され、次回の実行には引きずらない");
        });

        // PR #79 r3 NB-1: スナップショット付きマッチャーは「保存した一覧 + 今の一覧」の合算で判定する
        WithMapping(y, null, new(Connected: @"\\nas\share\initial"), () =>
        {
            var captured = new IgnoreMatcher(new IgnoreConfig()).WithCapturedMappedRoots();
            // 実行途中で y: が外れ、別の割り当てが増えた状態を再現
            NetworkPaths.Source = new FakeMappings().Set(y, new(Connected: @"\\nas\share\added"));

            Check(captured.IsExcludedForMirror(@"\\nas\share\initial\pagefile.sys", "pagefile.sys", @"C:\src\pagefile.sys", false, @"C:\src", @"\\nas\share\initial") &&
                  captured.IsExcludedForMirror(@"\\nas\share\added\pagefile.sys", "pagefile.sys", @"C:\src\pagefile.sys", false, @"C:\src", @"\\nas\share\added") &&
                  !captured.IsExcludedForMirror(@"\\nas\share\initial\nested\pagefile.sys", "pagefile.sys", @"C:\src\nested\pagefile.sys", false, @"C:\src", @"\\nas\share\initial") &&
                  !captured.IsExcludedForMirror(@"\\nas\share\initial\extra.txt", "extra.txt", @"C:\src\extra.txt", false, @"C:\src", @"\\nas\share\initial"),
                "r3 NB-1: スナップショット付きマッチャーは「保存した一覧 + 今の一覧」の合算で強制除外し、配下同名・通常ファイルは保護しない");
        });

        // PR #79 r3 NB-2: 該当するコピー元が無いパステストで、割り当て先フォルダ名や相対ワイルドカードに誤一致しない
        WithMapping(y, null, new(Connected: @"\\nas\share\sub"), () =>
        {
            var folderMatcher = new IgnoreMatcher(new IgnoreConfig { FolderNames = { "sub" } });
            Check(!folderMatcher.TestPath($@"{y}:\a.txt", isDirectory: false).IsExcluded &&
                  !folderMatcher.TestPath($@"{y}:\", isDirectory: true).IsExcluded &&
                  folderMatcher.TestPath($@"{y}:\sub\a.txt", isDirectory: false).Kind == IgnoreMatchKind.FolderName &&
                  folderMatcher.TestPath($@"{y}:\a.txt", isDirectory: false, sourceRoots: new[] { @"\\nas\share" }).Kind == IgnoreMatchKind.FolderName,
                "r3 NB-2: 該当コピー元が無いパステストでは割り当て先フォルダ名（sub）で誤って除外表示せず、配下の同名フォルダや親コピー元では除外する");

            var relGlobMatcher = new IgnoreMatcher(new IgnoreConfig { Patterns = { "sub/*.txt" } });
            Check(!relGlobMatcher.TestPath($@"{y}:\a.txt", isDirectory: false).IsExcluded &&
                  relGlobMatcher.TestPath($@"{y}:\sub\a.txt", isDirectory: false).Kind == IgnoreMatchKind.Pattern,
                "r3 NB-2: 該当コピー元が無いパステストでは割り当て先フォルダ名を含む相対ワイルドカードに誤一致せず、配下では一致する");

            var absAndPathMatcher = new IgnoreMatcher(new IgnoreConfig
            {
                Paths = { $@"{y}:\" },
                Patterns = { @"\\nas\share\sub\*.txt" },
            });
            Check(absAndPathMatcher.TestPath($@"{y}:\a.txt", isDirectory: false).Kind == IgnoreMatchKind.Path &&
                  new IgnoreMatcher(new IgnoreConfig { Patterns = { @"\\nas\share\sub\*.txt" } }).TestPath($@"{y}:\a.txt", isDirectory: false).Kind == IgnoreMatchKind.Pattern &&
                  folderMatcher.TestPath($@"{y}:\pagefile.sys", isDirectory: false).Kind == IgnoreMatchKind.AlwaysExcluded,
                "r3 NB-2: 割り当て先へのパス除外・絶対ワイルドカード・強制除外は引き続き正しく除外する");
        });

        // PR #79 r3 NB-3: 表記ゆれ（大文字小文字・末尾の \）と登録済み未接続の割り当てに対する回帰テスト
        WithMapping(y, null, new(Connected: @"\\NAS\SHARE\SUB"), () =>
        {
            var m = new IgnoreMatcher(new IgnoreConfig());
            Check(m.IsExcludedForMirror(@"C:\bk\pagefile.sys", "pagefile.sys", @"\\nas\share\sub\pagefile.sys", false, @"\\nas\share\sub", @"C:\bk") &&
                  !m.IsExcludedForMirror(@"C:\bk\nested\pagefile.sys", "pagefile.sys", @"\\nas\share\sub\nested\pagefile.sys", false, @"\\nas\share\sub", @"C:\bk") &&
                  m.TestPath(@"\\nas\share\sub\pagefile.sys", isDirectory: false).Kind == IgnoreMatchKind.AlwaysExcluded,
                "r3 NB-3: 割り当て先の大文字小文字が異なっても強制除外が一致する");
        });

        WithMapping(y, null, new(Connected: @"\\nas\share\sub\"), () =>
        {
            var m = new IgnoreMatcher(new IgnoreConfig());
            Check(m.IsExcludedForMirror(@"C:\bk\pagefile.sys", "pagefile.sys", @"\\nas\share\sub\pagefile.sys", false, @"\\nas\share\sub", @"C:\bk") &&
                  m.TestPath($@"{y}:\pagefile.sys", isDirectory: false).Kind == IgnoreMatchKind.AlwaysExcluded &&
                  m.TestPath(@"\\nas\share\sub\pagefile.sys", isDirectory: false).Kind == IgnoreMatchKind.AlwaysExcluded,
                "r3 NB-3: 割り当て先の末尾に \\ が付いていても強制除外が一致する");
        });

        WithMapping(y, null, new(Persistent: @"\\nas\share\sub"), () =>
        {
            var m = new IgnoreMatcher(new IgnoreConfig());
            Check(m.IsExcludedForMirror(@"C:\bk\$RECYCLE.BIN", "$RECYCLE.BIN", @"\\nas\share\sub\$RECYCLE.BIN", true, @"\\nas\share\sub", @"C:\bk") &&
                  m.TestPath(@"\\nas\share\sub\pagefile.sys", isDirectory: false).Kind == IgnoreMatchKind.AlwaysExcluded,
                "r3 NB-3: Windows に登録済みで未接続の割り当てでも強制除外が一致する");
        });
    }
}
