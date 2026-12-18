using System.Text.RegularExpressions;

namespace FilesBackup.Models
{
    /// <summary>
    /// 除外設定（ignore_config.json）。種類ごとに独立したリストで保持する。
    /// 旧形式（Paths に拡張子やワイルドカードが混在）は <see cref="Normalize"/> で自動的に振り分ける。
    /// </summary>
    public class IgnoreConfig
    {
        /// <summary>絶対パス（ファイルまたはフォルダ）。フォルダは配下も含めて除外する。例: F:\steam</summary>
        public List<string> Paths { get; set; } = new();

        /// <summary>拡張子。例: .tmp</summary>
        public List<string> Extensions { get; set; } = new();

        /// <summary>
        /// ワイルドカード。* は区切り内、** は区切りをまたぐ、? は1文字。例: **/Cache/**。
        /// ドライブや \\server から始まらないもの（*.bak、Cache/**、build/*.o）は、どのフォルダの配下にあっても一致する
        /// </summary>
        public List<string> Patterns { get; set; } = new();

        /// <summary>どこにあっても除外するフォルダ名。例: .git, node_modules</summary>
        public List<string> FolderNames { get; set; } = new();

        public static bool IsExtension(string entry) =>
            Regex.IsMatch(entry.Trim(), @"^\*?\.[^\\/*?:.]+$");

        public static bool IsPattern(string entry) =>
            entry.IndexOfAny(new[] { '*', '?' }) >= 0;

        public static string NormalizeExtension(string entry)
        {
            string e = entry.Trim().TrimStart('*').ToLowerInvariant();
            return e.StartsWith('.') ? e : "." + e;
        }

        /// <summary>各リストを種類ごとに振り分け直し、空要素と重複を取り除いたコピーを返す</summary>
        public IgnoreConfig Normalize()
        {
            var result = new IgnoreConfig();
            var cmp = StringComparer.OrdinalIgnoreCase;

            // Extensions に書かれたものは "bak" のようにドットが無くても拡張子として扱う
            foreach (var raw in Extensions ?? new())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string e = raw.Trim();
                if (e.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || (IsPattern(e) && !IsExtension(e))) continue;
                string ext = NormalizeExtension(e);
                if (ext.Length <= 1) continue;
                if (ext.IndexOf('.', 1) >= 0)
                {
                    // ".tar.gz" のような複合拡張子は Path.GetExtension と一致しないためパターンとして扱う
                    string pattern = "*" + ext;
                    if (!result.Patterns.Contains(pattern, cmp)) result.Patterns.Add(pattern);
                    continue;
                }
                if (!result.Extensions.Contains(ext, cmp)) result.Extensions.Add(ext);
            }

            // Paths は中身を見て振り分ける（旧形式では Paths に拡張子やワイルドカードが混在していた）
            foreach (var raw in Paths ?? new())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string e = raw.Trim();

                if (IsExtension(e))
                    AddExtension(result, NormalizeExtension(e));
                else if (IsPattern(e) || !Path.IsPathFullyQualified(e))
                    AddPattern(result, e);   // 相対パス（Cache\Temp など）は、実行中のフォルダ基準のパスにせずワイルドカードとして扱う
                else if (!result.Paths.Contains(e, cmp))
                    result.Paths.Add(e);
            }

            // Patterns に書いたものはワイルドカードのまま扱う。".env" や ".DS_Store" のようなドットファイルの名前、
            // ワイルドカードの無い相対パス（Cache/Temp）も、拡張子やパスに変えない。
            // "*.tmp" だけは拡張子と同じ意味なので拡張子にする（画面での追加と同じ）
            foreach (var raw in Patterns ?? new())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string e = raw.Trim();

                if (e.StartsWith('*') && IsExtension(e))
                    AddExtension(result, NormalizeExtension(e));
                else if (!IsPattern(e) && Path.IsPathFullyQualified(e))
                {
                    // ワイルドカードの無い絶対パスは、これまでどおりパスとして扱う（ネットワークドライブの UNC パスでも一致させるため）
                    if (!result.Paths.Contains(e, cmp)) result.Paths.Add(e);
                }
                else
                    AddPattern(result, e);
            }

            foreach (var raw in FolderNames ?? new())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string name = raw.Trim().Trim('\\', '/');
                if (!result.FolderNames.Contains(name, cmp)) result.FolderNames.Add(name);
            }

            return result;
        }

        private static void AddExtension(IgnoreConfig config, string ext)
        {
            if (!config.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) config.Extensions.Add(ext);
        }

        private static void AddPattern(IgnoreConfig config, string pattern)
        {
            if (!config.Patterns.Contains(pattern, StringComparer.OrdinalIgnoreCase)) config.Patterns.Add(pattern);
        }
    }
}
