using System.Text.Encodings.Web;
using System.Text.Json;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>設定ファイルの読み書きと、設定のインポート/エクスポート</summary>
    public static class ConfigStore
    {
        private static readonly JsonSerializerOptions WriteOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // 日本語をエスケープせず読みやすく保存
        };

        private static readonly JsonSerializerOptions ReadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        // ---- 個別の設定 ----

        public static List<BackupTask> LoadTasks()
        {
            var tasks = Read<List<BackupTask>>(AppPaths.BackupConfigPath) ?? new();
            BackupTaskIds.Ensure(tasks);
            return tasks;
        }

        public static void SaveTasks(List<BackupTask> tasks)
        {
            AppPaths.EnsureConfigWritable(AppPaths.BackupConfigPath);   // 保存できないなら、渡された設定も書き換えない
            BackupTaskIds.Ensure(tasks);
            Write(AppPaths.BackupConfigPath, tasks);
        }

        /// <summary>
        /// 以前の版の設定に補った識別子を、ファイルにも残す（既にあれば何もしない）。
        /// スケジュールの対象を選んだ後で、コピー元・コピー先を変えても、同じ設定を指し続けるため
        /// </summary>
        public static void PersistTaskIds()
        {
            var saved = Read<List<BackupTask>>(AppPaths.BackupConfigPath);
            if (saved != null && saved.Any(t => t != null && string.IsNullOrWhiteSpace(t.Id)))
                SaveTasks(saved);
        }

        /// <summary>
        /// 保存する設定を整える。空の設定・コピー元とコピー先が同じもの・重複を除き、残りは全項目（Archive・ScheduledTime を含む）を複製する
        /// </summary>
        public static List<BackupTask> CleanTasks(IEnumerable<BackupTask> tasks)
        {
            var cleaned = new List<BackupTask>();
            foreach (var t in tasks)
            {
                if (string.IsNullOrWhiteSpace(t.Source) || string.IsNullOrWhiteSpace(t.Destination)) continue;
                if (string.Equals(t.Source, t.Destination, StringComparison.OrdinalIgnoreCase)) continue;
                if (cleaned.Any(c => c.Source.Equals(t.Source, StringComparison.OrdinalIgnoreCase) &&
                                     c.Destination.Equals(t.Destination, StringComparison.OrdinalIgnoreCase))) continue;
                cleaned.Add(t.Clone());
            }
            return cleaned;
        }

        public static IgnoreConfig LoadIgnore() =>
            (Read<IgnoreConfig>(AppPaths.IgnoreConfigPath) ?? new()).Normalize();

        public static void SaveIgnore(IgnoreConfig config) =>
            Write(AppPaths.IgnoreConfigPath, config.Normalize());

        /// <summary>スケジュールの設定。以前の版の形式（スケジュールが1つだけ）なら、読み込むときに移行する（ファイルは書き換えない）</summary>
        public static ScheduleConfig? LoadSchedule() =>
            Read<ScheduleConfig>(AppPaths.ScheduleConfigPath) is { } config ? ScheduleEntries.Normalize(config) : null;

        public static void SaveSchedule(ScheduleConfig config)
        {
            AppPaths.EnsureConfigWritable(AppPaths.ScheduleConfigPath);   // 保存できないなら、渡された設定も書き換えない
            // 最高特権を使えない版では、以前の版の設定（null・true）を引き継いでいても、実際の登録内容（標準権限）に合わせて残す
            if (!AppEdition.CanRunTaskHighest) config.RunWithHighestPrivileges = false;
            ScheduleEntries.Normalize(config);
            ScheduleEntries.WriteLegacyFields(config);
            Write(AppPaths.ScheduleConfigPath, config);
        }

        public static BackupOptions LoadOptions() =>
            Read<BackupOptions>(AppPaths.OptionsConfigPath) ?? new();

        public static void SaveOptions(BackupOptions options) =>
            Write(AppPaths.OptionsConfigPath, options);

        /// <summary>通知の設定（表示・判定用）。読めなければ既定の設定を返す</summary>
        public static AlertConfig LoadAlert()
        {
            try { return LoadAlertForUpdate(); }
            catch (Exception ex)
            {
                Logger.Warn(L.F("設定ファイルを読み込めませんでした: {0} - {1}", AppPaths.AlertConfigPath, ex.Message));
                return new();
            }
        }

        /// <summary>
        /// 通知の設定（変更して保存する用）。ファイルがあるのに（使用中・権限などで）読めなければ例外にする
        /// （空の設定を保存して、保存済みのパスワードなどを消さないため）
        /// </summary>
        public static AlertConfig LoadAlertForUpdate() =>
            ReadForUpdate<AlertConfig>(AppPaths.AlertConfigPath) ?? new();

        public static void SaveAlert(AlertConfig config) =>
            Write(AppPaths.AlertConfigPath, config);

        /// <summary>暗号化アーカイブの設定（表示・実行用）。読めなければ既定の設定（作らない）を返す</summary>
        public static ArchiveConfig LoadArchive()
        {
            try { return LoadArchiveForUpdate(); }
            catch (Exception ex)
            {
                Logger.Warn(L.F("設定ファイルを読み込めませんでした: {0} - {1}", AppPaths.ArchiveConfigPath, ex.Message));
                return new();
            }
        }

        /// <summary>
        /// 暗号化アーカイブの設定（変更して保存する用）。ファイルがあるのに（使用中・権限などで）読めなければ例外にする
        /// （空の設定を保存して、保存済みのパスワードを消さないため）
        /// </summary>
        public static ArchiveConfig LoadArchiveForUpdate() =>
            ReadForUpdate<ArchiveConfig>(AppPaths.ArchiveConfigPath) ?? new();

        public static void SaveArchive(ArchiveConfig config) =>
            Write(AppPaths.ArchiveConfigPath, config);

        public static AlertState LoadAlertState()
        {
            try { return Read<AlertState>(AppPaths.AlertStatePath) ?? new(); }
            catch { return new(); }
        }

        /// <summary>通知済みの状態を保存する。書けなければ例外（呼び出し側で、書けないままメールを送らないようにする）</summary>
        public static void SaveAlertState(AlertState state) =>
            Write(AppPaths.AlertStatePath, state);

        public static AppSettings LoadAppSettings()
        {
            try { return Read<AppSettings>(AppPaths.AppSettingsPath) ?? new(); }
            catch { return new(); }
        }

        public static void SaveAppSettings(AppSettings settings) =>
            Write(AppPaths.AppSettingsPath, settings);

        // ---- インポート/エクスポート ----

        public static SettingsBundle CreateBundle()
        {
            var schedule = LoadSchedule();
            // 以前の版は直下の値を読むので、Schedules だけを手で書き換えたファイルでも、内容を合わせて書き出す
            if (schedule != null) ScheduleEntries.WriteLegacyFields(schedule);
            return new()
            {
                // 以前の版が、読めないスケジュールを黙って落として取り込まないよう、必要なときだけ新しい形式にする
                SchemaVersion = schedule == null || ScheduleEntries.FitsLegacyFormat(schedule)
                    ? SettingsBundle.LegacySchemaVersion : SettingsBundle.CurrentSchemaVersion,
                ExportedAt = DateTime.Now,
                AppVersion = typeof(ConfigStore).Assembly.GetName().Version?.ToString() ?? "",
                Tasks = LoadTasks(),
                Ignore = LoadIgnore(),
                Schedule = schedule,
                Options = LoadOptions(),
            };
        }

        public static void Export(string path) => Write(path, CreateBundle());

        /// <summary>エクスポートファイルを読み込んで検証する（まだ保存はしない）</summary>
        public static SettingsBundle ReadBundle(string path)
        {
            var bundle = Read<SettingsBundle>(path)
                ?? throw new InvalidDataException(L.T("設定ファイルを読み込めませんでした。"));

            if (bundle.SchemaVersion < 1 || bundle.SchemaVersion > SettingsBundle.CurrentSchemaVersion)
                throw new InvalidDataException(L.F("対応していない形式のバージョンです（SchemaVersion: {0}）。", bundle.SchemaVersion));

            bundle.Tasks ??= new();
            bundle.Ignore = (bundle.Ignore ?? new()).Normalize();
            bundle.Options ??= new();

            if (bundle.Tasks.Any(t => t == null))
                throw new InvalidDataException(L.T("バックアップ設定に空の項目があります。"));

            var errors = BackupManager.FindConfigErrors(bundle.Tasks);
            if (errors.Count > 0)
                throw new InvalidDataException(L.T("危険な設定が含まれているため読み込めません。") + "\n" + string.Join("\n", errors));

            BackupTaskIds.Ensure(bundle.Tasks);
            if (bundle.Schedule != null)
            {
                ScheduleEntries.Normalize(bundle.Schedule);
                if (FindScheduleError(bundle.Schedule) is string scheduleError)
                    throw new InvalidDataException(L.T("スケジュールの設定が正しくないため読み込めません。") + "\n" + scheduleError);
            }

            return bundle;
        }

        /// <summary>画面で選べない（表示・登録で失敗する）スケジュールの値か。正しければ null。複数あるときは、どのスケジュールかも書く</summary>
        public static string? FindScheduleError(ScheduleConfig schedule)
        {
            var entries = ScheduleEntries.Of(schedule);
            foreach (var entry in entries)
            {
                // 無効なスケジュールは登録しないので、入力の途中（曜日が無いなど）でも構わない
                if (!entry.Enabled || ScheduleEntries.FindError(entry) is not string error) continue;
                return entries.Count > 1 ? L.F("{0}: {1}", ScheduleEntries.DisplayName(entry), error) : error;
            }
            return null;
        }

        /// <summary>検証済みの設定を保存する（スケジュールはタスク スケジューラへの登録を別途行う）</summary>
        public static void ApplyBundle(SettingsBundle bundle)
        {
            SaveTasks(bundle.Tasks);
            SaveIgnore(bundle.Ignore);
            SaveOptions(bundle.Options);
            if (bundle.Schedule != null)
                SaveSchedule(bundle.Schedule);
        }

        // ---- 共通 ----

        internal static T? Read<T>(string path) where T : class
        {
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), ReadOptions);
        }

        // 変更して保存するための読み込み。読み取りのエラーは例外にする（保存させない）。
        // 中身が JSON として壊れている場合（保存は一時ファイルからの置き換えなので、手で書き換えたときだけ起きる）は、
        // 読めるものが無いので既定の設定にする（例外にすると、画面から二度と保存できなくなるため）
        private static T? ReadForUpdate<T>(string path) where T : class
        {
            try
            {
                return ReadWithRetry<T>(path);
            }
            catch (JsonException ex)
            {
                Logger.Warn(L.F("設定ファイルを読み込めませんでした: {0} - {1}", path, ex.Message));
                return null;
            }
        }

        // 別のプロセスが保存している最中などの一時的な読み取りエラーは、少し待って読み直す
        private static T? ReadWithRetry<T>(string path) where T : class
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return Read<T>(path);
                }
                catch (IOException ex) when (attempt < 4 && ex is not FileNotFoundException and not DirectoryNotFoundException)
                {
                    Thread.Sleep(100 * attempt);
                }
            }
        }

        // 書き込み途中で落ちても壊れないよう、一時ファイルに書いてから置き換える。
        // 共有設定が読み取り専用なら、フォルダや一時ファイルを作る前に UnauthorizedAccessException にする
        internal static void Write<T>(string path, T value)
        {
            AppPaths.EnsureConfigWritable(path);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(value, WriteOptions));
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                // 失敗した場合に、一時ファイルが毎回別名で溜まらないようにする
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }
}
