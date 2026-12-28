using FilesBackup.Models;

namespace FilesBackup.Services
{
    public enum IgnoreRuleKind { Path, Extension, Pattern, FolderName }

    public sealed record IgnoreRuleEntry(IgnoreRuleKind Kind, string Value);

    public sealed record IgnorePreset(
        string Id,
        string NameJa,
        string DescriptionJa,
        IReadOnlyList<IgnoreRuleEntry> Rules);

    public sealed record PresetApplyResult(
        int AddedCount,
        int SkippedCount,
        IReadOnlyList<IgnoreRuleEntry> AddedEntries);

    /// <summary>
    /// 除外設定の定番プリセット定義と、重複排除つきの適用処理。
    /// </summary>
    public static class IgnorePresets
    {
        public const string DevProjectId = "dev";
        public const string TempCacheId = "temp-cache";
        public const string LogsDumpId = "logs-dump";

        public static readonly IgnorePreset DevProject = new(
            DevProjectId,
            "開発プロジェクト",
            ".git・node_modules・bin・obj・__pycache__ などの生成物や管理フォルダ",
            new IgnoreRuleEntry[]
            {
                new(IgnoreRuleKind.FolderName, ".git"),
                new(IgnoreRuleKind.FolderName, "node_modules"),
                new(IgnoreRuleKind.FolderName, "bin"),
                new(IgnoreRuleKind.FolderName, "obj"),
                new(IgnoreRuleKind.FolderName, "__pycache__"),
                new(IgnoreRuleKind.FolderName, ".venv"),
                new(IgnoreRuleKind.FolderName, ".vs"),
                new(IgnoreRuleKind.FolderName, ".idea"),
                new(IgnoreRuleKind.FolderName, "target"),
                new(IgnoreRuleKind.FolderName, "dist"),
                new(IgnoreRuleKind.FolderName, ".next"),
                new(IgnoreRuleKind.Extension, ".pyc"),
            });

        public static readonly IgnorePreset TempAndCache = new(
            TempCacheId,
            "一時ファイル・キャッシュ",
            ".tmp・.bak・~$*・Cache などの一時ファイルやキャッシュ",
            new IgnoreRuleEntry[]
            {
                new(IgnoreRuleKind.Extension, ".tmp"),
                new(IgnoreRuleKind.Extension, ".temp"),
                new(IgnoreRuleKind.Extension, ".bak"),
                new(IgnoreRuleKind.Extension, ".crdownload"),
                new(IgnoreRuleKind.Extension, ".part"),
                new(IgnoreRuleKind.Pattern, "~$*"),
                new(IgnoreRuleKind.Pattern, "**/Cache/**"),
                new(IgnoreRuleKind.Pattern, "Thumbs.db"),
                new(IgnoreRuleKind.Pattern, ".DS_Store"),
                new(IgnoreRuleKind.FolderName, "Temp"),
                new(IgnoreRuleKind.FolderName, "Cache"),
                new(IgnoreRuleKind.FolderName, "Caches"),
            });

        public static readonly IgnorePreset LogsAndDumps = new(
            LogsDumpId,
            "ログ・クラッシュダンプ",
            ".log・.dmp などのログファイルやダンプファイル",
            new IgnoreRuleEntry[]
            {
                new(IgnoreRuleKind.Extension, ".log"),
                new(IgnoreRuleKind.Extension, ".dmp"),
                new(IgnoreRuleKind.Extension, ".hdmp"),
                new(IgnoreRuleKind.Extension, ".mdmp"),
                new(IgnoreRuleKind.Pattern, "**/logs/**"),
            });

        public static IReadOnlyList<IgnorePreset> All { get; } = new[]
        {
            DevProject,
            TempAndCache,
            LogsAndDumps,
        };

        /// <summary>一覧へプリセットを追加する。同じ種類・同じ値（大文字小文字無視・正規化済み）は重複として追加しない</summary>
        public static PresetApplyResult ApplyTo(IList<IgnoreRuleEntry> target, IgnorePreset preset)
        {
            ArgumentNullException.ThrowIfNull(target);
            ArgumentNullException.ThrowIfNull(preset);

            var existing = new HashSet<(IgnoreRuleKind Kind, string NormalizedValue)>();
            foreach (var item in target)
                existing.Add((item.Kind, NormalizeEntryValue(item.Kind, item.Value)));

            var added = new List<IgnoreRuleEntry>();
            int skipped = 0;

            foreach (var rule in preset.Rules)
            {
                string norm = NormalizeEntryValue(rule.Kind, rule.Value);
                if (string.IsNullOrEmpty(norm)) continue;

                if (existing.Add((rule.Kind, norm)))
                {
                    var entry = new IgnoreRuleEntry(rule.Kind, rule.Kind == IgnoreRuleKind.Extension ? norm : rule.Value.Trim());
                    target.Add(entry);
                    added.Add(entry);
                }
                else
                {
                    skipped++;
                }
            }

            return new PresetApplyResult(added.Count, skipped, added);
        }

        /// <summary>IgnoreConfig へプリセットを追加する（重複は追加しない）</summary>
        public static PresetApplyResult ApplyTo(IgnoreConfig config, IgnorePreset preset)
        {
            ArgumentNullException.ThrowIfNull(config);
            var entries = ToEntries(config);
            var result = ApplyTo(entries, preset);
            if (result.AddedCount > 0)
            {
                var updated = FromEntries(entries);
                config.Paths = updated.Paths;
                config.Extensions = updated.Extensions;
                config.Patterns = updated.Patterns;
                config.FolderNames = updated.FolderNames;
            }
            return result;
        }

        public static List<IgnoreRuleEntry> ToEntries(IgnoreConfig config)
        {
            var normalized = (config ?? new IgnoreConfig()).Normalize();
            return normalized.Paths.Select(p => new IgnoreRuleEntry(IgnoreRuleKind.Path, p))
                .Concat(normalized.Extensions.Select(x => new IgnoreRuleEntry(IgnoreRuleKind.Extension, x)))
                .Concat(normalized.Patterns.Select(x => new IgnoreRuleEntry(IgnoreRuleKind.Pattern, x)))
                .Concat(normalized.FolderNames.Select(x => new IgnoreRuleEntry(IgnoreRuleKind.FolderName, x)))
                .ToList();
        }

        public static IgnoreConfig FromEntries(IEnumerable<IgnoreRuleEntry> entries)
        {
            var list = entries.ToList();
            return new IgnoreConfig
            {
                Paths = list.Where(x => x.Kind == IgnoreRuleKind.Path).Select(x => x.Value).ToList(),
                Extensions = list.Where(x => x.Kind == IgnoreRuleKind.Extension).Select(x => x.Value).ToList(),
                Patterns = list.Where(x => x.Kind == IgnoreRuleKind.Pattern).Select(x => x.Value).ToList(),
                FolderNames = list.Where(x => x.Kind == IgnoreRuleKind.FolderName).Select(x => x.Value).ToList(),
            };
        }

        private static string NormalizeEntryValue(IgnoreRuleKind kind, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string trimmed = value.Trim();
            return kind switch
            {
                IgnoreRuleKind.Extension => IgnoreConfig.NormalizeExtension(trimmed).ToLowerInvariant(),
                IgnoreRuleKind.FolderName => trimmed.Trim('\\', '/').ToLowerInvariant(),
                _ => trimmed.ToLowerInvariant(),
            };
        }
    }
}
