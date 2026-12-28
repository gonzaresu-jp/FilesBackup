using FilesBackup.Services;

namespace EngineTests;

internal static partial class Program
{
    private static void RestoreFilterAndSortPure()
    {
        var t1 = new DateTime(2026, 1, 10, 9, 0, 0);
        var t2 = new DateTime(2026, 6, 20, 12, 0, 0);
        var t3 = new DateTime(2026, 12, 1, 18, 30, 0);

        var items = new List<RestoreEntry>
        {
            new(@"C:\b\zeta", "zeta", "zeta", IsDirectory: true, t1, 0, ""),
            new(@"C:\b\Alpha", "Alpha", "Alpha", IsDirectory: true, t3, 0, ""),
            new(@"C:\b\report.pdf", "report.pdf", "docs\\report.pdf", IsDirectory: false, t2, 5000, "PDF"),
            new(@"C:\b\Notes.TXT", "Notes.TXT", "Notes.TXT", IsDirectory: false, t3, 200, "TXT"),
            new(@"C:\b\readme", "readme", "docs\\sub\\readme", IsDirectory: false, t1, 1200, ""),
            new(@"C:\b\archive.zip", "archive.zip", "archive.zip", IsDirectory: false, t2, 99999, "ZIP"),
        };

        // 1. フィルタ（空・大文字小文字無視・部分一致・スラッシュ区切り両対応）
        Check(RestoreBrowser.Filter(items, "").Count == items.Count &&
              RestoreBrowser.Filter(items, "   ").Count == items.Count,
            "空または空白のみのクエリは全件を返す");

        var fCase = RestoreBrowser.Filter(items, "REPORT");
        Check(fCase.Count == 1 && fCase[0].Name == "report.pdf",
            "大文字小文字を区別せず部分一致する");

        var fPartial = RestoreBrowser.Filter(items, "es.");
        Check(fPartial.Count == 1 && fPartial[0].Name == "Notes.TXT",
            "ファイル名の中間の部分文字列で一致する");

        var fPathSlash = RestoreBrowser.Filter(items, "docs/sub");
        Check(fPathSlash.Count == 1 && fPathSlash[0].Name == "readme",
            "スラッシュ区切りの相対パス部分一致でも絞り込める");

        var fFolder = RestoreBrowser.Filter(items, "alp");
        Check(fFolder.Count == 1 && fFolder[0].IsDirectory && fFolder[0].Name == "Alpha",
            "フォルダ名も大文字小文字を区別せず絞り込める");

        Check(RestoreBrowser.Filter(items, "no-such-file").Count == 0,
            "一致しないクエリは空リストを返す");

        // 2. ソート（フォルダ優先を保ったまま 4 カラム × 昇順/降順）
        var nameAsc = RestoreBrowser.Sort(items, RestoreSortColumn.Name, ascending: true);
        Check(nameAsc[0].Name == "Alpha" && nameAsc[1].Name == "zeta" &&
              nameAsc.Skip(2).Select(x => x.DisplayPath).SequenceEqual(new[] { "archive.zip", "docs\\report.pdf", "docs\\sub\\readme", "Notes.TXT" }),
            "名前昇順：フォルダが先頭で、フォルダ・ファイルそれぞれ昇順になる");

        var nameDesc = RestoreBrowser.Sort(items, RestoreSortColumn.Name, ascending: false);
        Check(nameDesc[0].Name == "zeta" && nameDesc[1].Name == "Alpha" &&
              nameDesc.Skip(2).Select(x => x.DisplayPath).SequenceEqual(new[] { "Notes.TXT", "docs\\sub\\readme", "docs\\report.pdf", "archive.zip" }),
            "名前降順：フォルダ優先を保ったまま、フォルダ・ファイルそれぞれ降順になる");

        var modDesc = RestoreBrowser.Sort(items, RestoreSortColumn.Modified, ascending: false);
        Check(modDesc[0].Name == "Alpha" && modDesc[1].Name == "zeta" &&
              modDesc[2].Name == "Notes.TXT" && modDesc[^1].Name == "readme",
            "更新日時降順：フォルダ優先で新しい順に並ぶ");

        var modAsc = RestoreBrowser.Sort(items, RestoreSortColumn.Modified, ascending: true);
        Check(modAsc[0].Name == "zeta" && modAsc[1].Name == "Alpha" &&
              modAsc[2].Name == "readme" && modAsc[^1].Name == "Notes.TXT",
            "更新日時昇順：フォルダ優先で古い順に並ぶ");

        var sizeDesc = RestoreBrowser.Sort(items, RestoreSortColumn.Size, ascending: false);
        Check(sizeDesc[0].IsDirectory && sizeDesc[1].IsDirectory &&
              sizeDesc.Skip(2).Select(x => x.Name).SequenceEqual(new[] { "archive.zip", "report.pdf", "readme", "Notes.TXT" }),
            "サイズ降順：フォルダ優先で大きいファイルから並ぶ");

        var sizeAsc = RestoreBrowser.Sort(items, RestoreSortColumn.Size, ascending: true);
        Check(sizeAsc[0].IsDirectory && sizeAsc[1].IsDirectory &&
              sizeAsc.Skip(2).Select(x => x.Name).SequenceEqual(new[] { "Notes.TXT", "readme", "report.pdf", "archive.zip" }),
            "サイズ昇順：フォルダ優先で小さいファイルから並ぶ");

        var typeAsc = RestoreBrowser.Sort(items, RestoreSortColumn.Type, ascending: true);
        var typeDesc = RestoreBrowser.Sort(items, RestoreSortColumn.Type, ascending: false);
        Check(typeAsc[0].IsDirectory && typeAsc[1].IsDirectory &&
              typeDesc[0].IsDirectory && typeDesc[1].IsDirectory &&
              typeAsc.Skip(2).First().Name != typeDesc.Skip(2).First().Name,
            "種類ソート：昇順/降順が切り替わり、フォルダ優先を保つ");

        // foldersFirst = false の混在ソート
        var mixedDesc = RestoreBrowser.Sort(items, RestoreSortColumn.Modified, ascending: false, foldersFirst: false);
        Check(mixedDesc[0].LastWriteTime == t3 && mixedDesc[1].LastWriteTime == t3 &&
              mixedDesc[^1].LastWriteTime == t1,
            "foldersFirst=false ではフォルダとファイルを混在させて更新日時で並ぶ");

        // カラムクリックの次状態遷移
        var s1 = RestoreBrowser.NextSort(RestoreSortColumn.Name, true, RestoreSortColumn.Name);
        var s2 = RestoreBrowser.NextSort(s1.Column, s1.Ascending, RestoreSortColumn.Size);
        var s3 = RestoreBrowser.NextSort(s2.Column, s2.Ascending, RestoreSortColumn.Size);
        Check(s1 == (RestoreSortColumn.Name, false) &&
              s2 == (RestoreSortColumn.Size, true) &&
              s3 == (RestoreSortColumn.Size, false),
            "同じカラムクリックで昇順/降順を反転し、別カラムで昇順に切り替える");
    }

    private static void RestoreSearchAndVersionFlat()
    {
        string snap = D("rb_snap");
        F(Path.Combine(snap, "root.txt"), "root");
        F(Path.Combine(snap, "docs", "2026", "Report_Q1.pdf"), "q1");
        F(Path.Combine(snap, "docs", "2026", "notes.txt"), "notes");
        F(Path.Combine(snap, "src", "app", "ReportGen.cs"), "code");
        F(Path.Combine(snap, BackupManager.VersionsFolderName, "2026-01-01_000000", "Report_old.pdf"), "old");

        // 1. 現在フォルダの一覧では .FilesBackup-versions を含めない
        var rootList = RestoreBrowser.ListDirectory(snap, snap, maxItems: 100);
        Check(!rootList.LimitReached &&
              rootList.Entries.Any(e => e.IsDirectory && e.Name == "docs") &&
              rootList.Entries.Any(e => !e.IsDirectory && e.Name == "root.txt") &&
              !rootList.Entries.Any(e => e.Name == BackupManager.VersionsFolderName),
            "現在フォルダの一覧は .FilesBackup-versions を除外して列挙する");

        // 2. 配下検索（大文字小文字無視・部分一致・世代フォルダ除外）
        var search = RestoreBrowser.SearchRecursive(snap, snap, "report", maxItems: 100, CancellationToken.None);
        Check(!search.LimitReached && search.Entries.Count == 2 &&
              search.Entries.Any(e => e.DisplayPath == Path.Combine("docs", "2026", "Report_Q1.pdf")) &&
              search.Entries.Any(e => e.DisplayPath == Path.Combine("src", "app", "ReportGen.cs")),
            $"配下検索がサブフォルダ内のファイルを相対パス付きで見つけ、世代フォルダは除外する（{search.Entries.Count} 件）");

        // 3. 件数上限に達したとき LimitReached = true となり上限件数で打ち切る
        var limited = RestoreBrowser.SearchRecursive(snap, snap, "", maxItems: 2, CancellationToken.None);
        Check(limited.LimitReached && limited.Entries.Count == 2,
            $"配下検索が上限（2 件）に達したら打ち切って LimitReached を返す（{limited.Entries.Count} 件, limit={limited.LimitReached}）");

        // 4. キャンセル要求で即座に OperationCanceledException を投げる
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            bool cancelled = false;
            try { RestoreBrowser.SearchRecursive(snap, snap, "report", maxItems: 100, cts.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "配下検索はキャンセルに即応する");
        }

        // 5. 循環ジャンクションがあっても無限ループしない
        string loopLink = Path.Combine(snap, "src", "loop");
        Junction(loopLink, snap);
        try
        {
            var safeSearch = RestoreBrowser.SearchRecursive(snap, snap, "root.txt", maxItems: 100, CancellationToken.None);
            Check(safeSearch.Entries.Count == 1 && !safeSearch.LimitReached,
                "循環ジャンクションを辿らず安全に配下検索を完了する");
        }
        finally
        {
            if (Directory.Exists(loopLink)) Directory.Delete(loopLink);
        }

        // 6. 世代フォルダの変更ファイル一覧（空の中間フォルダをスキップして変更ファイルだけを直接表示）
        string verRoot = D("rb_version");
        F(Path.Combine(verRoot, "a", "b", "c", "changed1.txt"), "v1");
        F(Path.Combine(verRoot, "x", "y", "changed2.txt"), "v2");
        var flat = RestoreBrowser.ListVersionChangedFiles(verRoot, maxItems: 100, CancellationToken.None);
        Check(!flat.LimitReached && flat.Entries.Count == 2 && flat.Entries.All(e => !e.IsDirectory) &&
              flat.Entries.Any(e => e.DisplayPath == Path.Combine("a", "b", "c", "changed1.txt")) &&
              flat.Entries.Any(e => e.DisplayPath == Path.Combine("x", "y", "changed2.txt")),
            "世代フォルダの変更ファイル一覧が中間フォルダを挟まず全変更ファイルを返す");

        // 変更ファイル一覧から選んだファイルをそのまま RestoreService.Restore で元の相対位置に復元できる
        string restoreOut = D("rb_restore_out");
        var outcome = RestoreService.Restore(
            flat.Entries.Select(e => e.FullPath),
            verRoot,
            restoreOut,
            keepExisting: true,
            CancellationToken.None);
        Check(outcome.Files == 2 && outcome.Errors == 0 &&
              File.ReadAllText(Path.Combine(restoreOut, "a", "b", "c", "changed1.txt")) == "v1" &&
              File.ReadAllText(Path.Combine(restoreOut, "x", "y", "changed2.txt")) == "v2",
            "変更ファイル一覧の項目を RestoreService.Restore で元の階層構造のまま復元できる");

        // 7. B4: 上限超フォルダでも SearchDirectory が列挙しながら照合して後ろのファイルを見つける
        string bigDir = D("rb_bigdir");
        for (int i = 0; i < 40; i++)
            F(Path.Combine(bigDir, $"item_{i:D4}.txt"), "x");
        F(Path.Combine(bigDir, "zzz-target.txt"), "found");
        Directory.CreateDirectory(Path.Combine(bigDir, BackupManager.VersionsFolderName));

        var cappedList = RestoreBrowser.ListDirectory(bigDir, bigDir, maxItems: 10);
        Check(cappedList.LimitReached && cappedList.Entries.Count == 10 &&
              !cappedList.Entries.Any(e => e.Name == "zzz-target.txt"),
            "B4 前提: 上限（10 件）に達した通常一覧には後ろの zzz-target.txt が含まれない");

        var foundTail = RestoreBrowser.SearchDirectory(bigDir, bigDir, "zzz-target", maxItems: 10, CancellationToken.None);
        Check(!foundTail.LimitReached && foundTail.Entries.Count == 1 && foundTail.Entries[0].Name == "zzz-target.txt",
            $"B4: 上限超フォルダでも SearchDirectory で後ろのファイル zzz-target.txt を見つけられる（count={foundTail.Entries.Count}, limit={foundTail.LimitReached}）");

        var cappedMatches = RestoreBrowser.SearchDirectory(bigDir, bigDir, "item_", maxItems: 5, CancellationToken.None);
        Check(cappedMatches.LimitReached && cappedMatches.Entries.Count == 5,
            $"B4: SearchDirectory は一致件数に対して上限（5 件）を適用する（count={cappedMatches.Entries.Count}, limit={cappedMatches.LimitReached}）");

        var skipVer = RestoreBrowser.SearchDirectory(bigDir, bigDir, BackupManager.VersionsFolderName, maxItems: 10, CancellationToken.None);
        Check(skipVer.Entries.Count == 0,
            "B4: SearchDirectory もスナップショット直下の .FilesBackup-versions を除外する");

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            bool dirSearchCancelled = false;
            try { RestoreBrowser.SearchDirectory(bigDir, bigDir, "item_", maxItems: 10, cts.Token); }
            catch (OperationCanceledException) { dirSearchCancelled = true; }
            Check(dirSearchCancelled, "B4: SearchDirectory はキャンセルに即応する");
        }

        // 8. NB5: 起点のフォルダが存在しないときは「0 件（スキップ 1）」にせず例外を投げる
        string missingDir = Path.Combine(_root, "rb_does_not_exist");
        bool flatThrew = false, recThrew = false;
        try { RestoreBrowser.ListVersionChangedFiles(missingDir, maxItems: 100, CancellationToken.None); }
        catch (IOException) { flatThrew = true; }
        try { RestoreBrowser.SearchRecursive(missingDir, missingDir, "a", maxItems: 100, CancellationToken.None); }
        catch (IOException) { recThrew = true; }
        Check(flatThrew && recThrew, "NB5: 起点フォルダが存在しない場合は例外を投げ、読めないフォルダのエラーとして扱える");
    }
}
