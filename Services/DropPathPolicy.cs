namespace FilesBackup.Services
{
    /// <summary>ドラッグ＆ドロップの受け入れ対象の種類</summary>
    public enum DropTargetKind
    {
        /// <summary>フォルダのみ受け入れ（コピー元・コピー先入力欄：先頭の有効なフォルダ1件を採用）</summary>
        FolderOnly,
        /// <summary>フォルダ・ファイル両方を受け入れ（除外設定リスト：有効な全件を追加）</summary>
        FileOrFolder,
    }

    /// <summary>ドラッグ＆ドロップの判定結果</summary>
    public readonly record struct DropResolution(bool Accepted, IReadOnlyList<string> Paths);

    /// <summary>
    /// エクスプローラーからのドラッグ＆ドロップの受け付け判定と対象パス抽出（純粋関数としてテスト可能）。
    /// </summary>
    public static class DropPathPolicy
    {
        public static DropResolution Resolve(IEnumerable<string>? rawPaths, DropTargetKind target) =>
            Resolve(rawPaths, target, SafeDirectoryExists, SafeFileExists);

        internal static DropResolution Resolve(
            IEnumerable<string>? rawPaths,
            DropTargetKind target,
            Func<string, bool> directoryExists,
            Func<string, bool> fileExists)
        {
            if (rawPaths == null)
                return new DropResolution(false, Array.Empty<string>());

            var accepted = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in rawPaths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string path = raw.Trim();
                if (!seen.Add(path)) continue;

                bool isDir = directoryExists(path);
                if (target == DropTargetKind.FolderOnly)
                {
                    if (isDir)
                    {
                        accepted.Add(path);
                        break; // コピー元・コピー先は単一パス入力のため、先頭の有効なフォルダ1件を採用する
                    }
                }
                else
                {
                    if (isDir || fileExists(path))
                        accepted.Add(path);
                }
            }

            return new DropResolution(accepted.Count > 0, accepted);
        }

        /// <summary>
        /// ドロップされたパスのうち、既存の除外パス一覧にまだ含まれていないものだけを重複なく抽出する。
        /// </summary>
        public static IReadOnlyList<string> FilterNewExclusionPaths(
            IEnumerable<string> droppedPaths,
            IEnumerable<string> existingPaths)
        {
            ArgumentNullException.ThrowIfNull(droppedPaths);
            ArgumentNullException.ThrowIfNull(existingPaths);

            var existing = new HashSet<string>(existingPaths, StringComparer.OrdinalIgnoreCase);
            var added = new List<string>();
            foreach (var path in droppedPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                string trimmed = path.Trim();
                if (existing.Add(trimmed))
                    added.Add(trimmed);
            }
            return added;
        }

        private static bool SafeDirectoryExists(string path)
        {
            try { return Directory.Exists(path); }
            catch { return false; }
        }

        private static bool SafeFileExists(string path)
        {
            try { return File.Exists(path); }
            catch { return false; }
        }
    }
}
