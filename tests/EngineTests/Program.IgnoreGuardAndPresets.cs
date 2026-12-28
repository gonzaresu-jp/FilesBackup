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
}
