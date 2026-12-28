using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace FilesBackup.Services
{
    /// <summary>
    /// 設定・ログ・履歴の保存先。
    ///  - 通常：ユーザー単位の %LocalAppData%\FilesBackup
    ///    （Microsoft Store 版はパッケージ専用の %LocalAppData%\Packages\ファミリ名\LocalState）
    ///  - 管理者運用モード：全ユーザー共通の %ProgramData%\FilesBackup（設定の変更には管理者権限が必要）
    ///    Microsoft Store 版は昇格できないため、新しく有効にはできない。すでに有効な PC では共有設定を読み取って動き、
    ///    ユーザーごとに <see cref="LeaveMachineMode()"/> で通常の保存先へ移れる（共有設定には触れない）
    /// 以前は exe と同じフォルダ（例: C:\Program Files\FilesBackup\Config）に保存していたため、起動時に移行する。
    /// </summary>
    public static class AppPaths
    {
        /// <summary>パッケージにしていない版（GitHub で配布していた版）の保存先</summary>
        public static readonly string DesktopUserDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FilesBackup");

        public static readonly string UserDataDir = PackageInfo.LocalStateDir ?? DesktopUserDataDir;

        public static readonly string MachineDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FilesBackup");

        /// <summary>このファイルがあれば管理者運用モード</summary>
        public static readonly string MachineModeFlagPath = Path.Combine(MachineDataDir, "machine_mode.flag");

        /// <summary>
        /// Microsoft Store 版で、このユーザーが管理者運用モードの共有設定の使用をやめた印。
        /// <see cref="MachineModeFlagPath"/> は管理者しか消せず、ほかのユーザーも使っているので、そちらは残してこれで区別する
        /// </summary>
        private const string LeftMachineModeFlagName = "left_machine_mode.flag";

        private static readonly string? OverrideDir =
            Environment.GetEnvironmentVariable("FILESBACKUP_DATA_DIR") is { Length: > 0 } d ? d : null;

        /// <summary>保存先を差し替えて動かしている（テスト・画面写真の作成）。この場合はレジストリなど PC 全体の設定に触れない</summary>
        public static bool IsOverridden => OverrideDir != null;

        /// <summary>管理者運用モードか（起動時に決まる。切り替えたらアプリを再起動する）</summary>
        public static bool IsMachineMode => MachineModeOverride ?? StartedInMachineMode;

        private static readonly bool StartedInMachineMode = OverrideDir == null && ResolveMachineMode(UserDataDir, MachineDataDir);

        /// <summary>テストで判定を差し替える（null なら実際の状態）。保存先（<see cref="DataDir"/>）は変わらない</summary>
        internal static bool? MachineModeOverride = null;

        /// <summary>
        /// Config の設定が読み取り専用か。管理者運用モードを切り替えられない版（Store 版）が、共有設定を読み取って動いているとき。
        /// %ProgramData% の既定の権限では、標準ユーザーでも Config に無いファイルを新しく作れてしまい、
        /// 管理者として動いていれば上書きもできるので、権限には頼らずアプリ側で保存を断る
        /// </summary>
        public static bool IsConfigReadOnly => IsMachineMode && !AppEdition.CanSwitchMachineMode;

        /// <summary>
        /// 設定の保存先として書き込んでよいか確かめる。読み取り専用の Config の中なら <see cref="UnauthorizedAccessException"/>。
        /// フォルダや一時ファイルを作る前に呼ぶ。Config の外（履歴・ログ・ユーザーごとの保存先）は対象外
        /// </summary>
        public static void EnsureConfigWritable(string path)
        {
            if (IsConfigReadOnly && IsInConfigDir(path))
                throw new UnauthorizedAccessException(L.F("全ユーザー共通の設定は読み取り専用のため、保存できません: {0}", path));
        }

        private static bool IsInConfigDir(string path)
        {
            string config = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ConfigDir));
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return full.Equals(config, StringComparison.OrdinalIgnoreCase) ||
                   full.StartsWith(config + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 管理者運用モードの印があるか。印があっても、Store 版でこのユーザーが使用をやめていれば false
        /// （やめた印は Store 版だけが見る。パッケージ化していない版の動作は変えない）
        /// </summary>
        internal static bool ResolveMachineMode(string userDataDir, string machineDataDir) =>
            File.Exists(Path.Combine(machineDataDir, "machine_mode.flag")) &&
            (AppEdition.CanSwitchMachineMode || !File.Exists(Path.Combine(userDataDir, LeftMachineModeFlagName)));

        // 環境変数 FILESBACKUP_DATA_DIR で差し替え可能（テストで実際の設定・履歴を汚さないため）
        public static readonly string DataDir = OverrideDir ?? (StartedInMachineMode ? MachineDataDir : UserDataDir);

        public static readonly string ConfigDir = Path.Combine(DataDir, "Config");
        public static readonly string LogDir = Path.Combine(DataDir, "Logs");
        public static readonly string HistoryPath = Path.Combine(DataDir, "history.json");

        /// <summary>旧バージョンの保存先（exe と同じフォルダの Config）</summary>
        public static readonly string LegacyConfigDir = Path.Combine(AppContext.BaseDirectory, "Config");

        public static string BackupConfigPath => Path.Combine(ConfigDir, "backup_config.json");
        public static string IgnoreConfigPath => Path.Combine(ConfigDir, "ignore_config.json");
        public static string ScheduleConfigPath => Path.Combine(ConfigDir, "schedule_config.json");
        public static string OptionsConfigPath => Path.Combine(ConfigDir, "options_config.json");
        public static string AlertConfigPath => Path.Combine(ConfigDir, "alert_config.json");
        public static string ArchiveConfigPath => Path.Combine(ConfigDir, "archive_config.json");

        /// <summary>通知済みの状態（自動実行と画面の両方が書くので、管理者運用モードでも書き込める Logs に置く）</summary>
        public static string AlertStatePath => Path.Combine(LogDir, "alert_state.json");

        /// <summary>実行中のバックアップの進捗（自動実行と常駐画面の間で共有するため、標準ユーザーも書ける Logs に置く）</summary>
        public static string RunningStatusPath => Path.Combine(LogDir, "running_status.json");

        /// <summary>画面から自動バックアップへの中止要求（対象プロセスの PID を書く）</summary>
        public static string CancelRequestPath => Path.Combine(LogDir, "cancel_request.flag");

        /// <summary>アプリ自体の設定（常駐・更新）は、管理者運用モードでもユーザーごとに保存する</summary>
        public static string AppSettingsPath => Path.Combine(OverrideDir ?? UserDataDir, "app_settings.json");

        /// <summary>
        /// ネットワークドライブの割り当て（Z: → \\server\share）の控え。
        /// 実行時のコピー元・コピー先を決める情報なので、管理者運用モードでは設定と同じく
        /// 管理者だけが書き込める Config 配下に置く（標準ユーザーが書き換えて、最高特権の自動実行の
        /// バックアップ先を自分の共有に差し替えられないようにする）。
        /// 共有設定が読み取り専用のとき（<see cref="IsConfigReadOnly"/>）は、控えも保存しない
        /// </summary>
        public static string NetworkDrivesPath => IsMachineMode
            ? Path.Combine(ConfigDir, "network_drives.json")
            : Path.Combine(DataDir, "network_drives.json");

        private static readonly string[] LegacyFiles =
        {
            "backup_config.json",
            "ignore_config.json",
            "schedule_config.json",
        };

        private static readonly string[] ConfigFiles = LegacyFiles.Concat(new[] { "options_config.json", "alert_config.json", "archive_config.json" }).ToArray();

        /// <summary>
        /// 旧保存先の設定を新しい保存先へコピーする（新しい側に既にあるファイルは上書きしない）。
        /// 旧ファイルは念のため残す。
        /// </summary>
        /// <summary>
        /// Microsoft Store 版を初めて起動したとき、GitHub で配布していた版の設定・履歴
        /// （%LocalAppData%\FilesBackup）を引き継ぐ。元のファイルはそのまま残す
        /// </summary>
        public static void MigrateFromDesktopVersion()
        {
            if (!PackageInfo.IsPackaged || IsOverridden) return;
            MigrateFromDesktopVersion(DesktopUserDataDir, UserDataDir);
        }

        // テストからも、実際の保存先に触れずに同じ手順を確かめられるように分ける
        internal static void MigrateFromDesktopVersion(string desktopDir, string userDir)
        {
            try
            {
                if (!Directory.Exists(desktopDir) ||
                    File.Exists(Path.Combine(userDir, "app_settings.json")) ||
                    Directory.Exists(Path.Combine(userDir, "Config")))
                    return;

                CopyIfMissing(Path.Combine(desktopDir, "app_settings.json"), Path.Combine(userDir, "app_settings.json"));
                CopyIfMissing(Path.Combine(desktopDir, "history.json"), Path.Combine(userDir, "history.json"));
                CopyIfMissing(Path.Combine(desktopDir, "network_drives.json"), Path.Combine(userDir, "network_drives.json"));
                CopyIfMissing(Path.Combine(desktopDir, "Logs", "alert_state.json"), Path.Combine(userDir, "Logs", "alert_state.json"));
                string oldConfig = Path.Combine(desktopDir, "Config");
                if (Directory.Exists(oldConfig))
                    foreach (var file in Directory.GetFiles(oldConfig, "*.json"))
                        CopyIfMissing(file, Path.Combine(userDir, "Config", Path.GetFileName(file)));

                Logger.Info(L.F("以前の版の設定と履歴を引き継ぎました: {0} → {1}", desktopDir, userDir));
            }
            catch (Exception ex)
            {
                Logger.Error(L.T("以前の版の設定の引き継ぎに失敗しました"), ex);
            }
        }

        private static void CopyIfMissing(string from, string to)
        {
            if (!File.Exists(from) || File.Exists(to)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to);
        }

        public static void MigrateLegacyConfig()
        {
            if (IsConfigReadOnly) return;   // 共有設定には何も追加しない
            try
            {
                if (!Directory.Exists(LegacyConfigDir))
                    return;

                if (string.Equals(Path.GetFullPath(LegacyConfigDir).TrimEnd('\\'),
                                  Path.GetFullPath(ConfigDir).TrimEnd('\\'),
                                  StringComparison.OrdinalIgnoreCase))
                    return;

                Directory.CreateDirectory(ConfigDir);
                foreach (var name in LegacyFiles)
                {
                    string legacy = Path.Combine(LegacyConfigDir, name);
                    string current = Path.Combine(ConfigDir, name);
                    if (File.Exists(legacy) && !File.Exists(current))
                    {
                        File.Copy(legacy, current);
                        Logger.Info(L.F("設定を移行しました: {0} → {1}", legacy, current));
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error(L.T("設定の移行に失敗しました"), ex);
            }
        }

        /// <summary>
        /// 管理者運用モードにする（管理者権限が必要）。
        /// 今のユーザーの設定と履歴を %ProgramData% にコピーし、ログと履歴は標準権限の自動実行からも書けるようにする。
        /// 設定内のパスワード（DPAPI）は、この PC 共通（LocalMachine）で暗号化し直す。
        /// 戻り値は、復号できず再入力が必要なパスワード（表示用の名前）。
        /// </summary>
        public static List<string> EnableMachineMode() => EnableMachineMode(UserDataDir, MachineDataDir);

        // テストからも、実際の %ProgramData% に触れずに同じ手順を確かめられるように分ける
        internal static List<string> EnableMachineMode(string userDataDir, string machineDataDir)
        {
            string machineConfig = Path.Combine(machineDataDir, "Config");
            string machineLogs = Path.Combine(machineDataDir, "Logs");
            string machineHistory = Path.Combine(machineDataDir, "history.json");
            // 設定と同じ扱い（管理者だけが書き込める）
            string machineNetworkDrives = Path.Combine(machineConfig, "network_drives.json");

            Directory.CreateDirectory(machineConfig);
            Directory.CreateDirectory(machineLogs);

            string userConfig = Path.Combine(userDataDir, "Config");
            foreach (var name in ConfigFiles)
            {
                string from = Path.Combine(userConfig, name);
                if (File.Exists(from))
                    File.Copy(from, Path.Combine(machineConfig, name), overwrite: true);
            }

            // 通知メール・暗号化アーカイブのパスワードは、ユーザー単位（CurrentUser）の暗号化のままだと
            // 自動実行など別のアカウントから復号できないので、コピーした側を PC 単位（LocalMachine）に作り直す
            var needReentry = SecretsMigration.ReprotectConfigDir(machineConfig, DataProtectionScope.LocalMachine);

            string userHistory = Path.Combine(userDataDir, "history.json");
            if (!File.Exists(machineHistory))
            {
                if (File.Exists(userHistory)) File.Copy(userHistory, machineHistory);
                else File.WriteAllText(machineHistory, "[]");
            }

            string userNetworkDrives = Path.Combine(userDataDir, "network_drives.json");
            if (!File.Exists(machineNetworkDrives) && File.Exists(userNetworkDrives))
                File.Copy(userNetworkDrives, machineNetworkDrives);

            // 設定とネットワークドライブの控えは管理者だけが変更できる（%ProgramData% の既定の権限のまま）。
            // ログと履歴は、標準権限で動く自動実行からも書き込めるようにする。
            var dirSecurity = new DirectoryInfo(machineLogs).GetAccessControl();
            dirSecurity.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(machineLogs).SetAccessControl(dirSecurity);

            AllowUsersToModifyFile(machineHistory);

            File.WriteAllText(Path.Combine(machineDataDir, "machine_mode.flag"), L.T("FilesBackup の設定・ログ・履歴をこのフォルダに保存します。このファイルを削除すると、ユーザー単位の保存先に戻ります。"));
            return needReentry;
        }

        private static readonly SecurityIdentifier UsersSid = new(WellKnownSidType.BuiltinUsersSid, null);

        /// <summary>
        /// ファイルを標準ユーザー（Users）も変更できるようにする（管理者運用モードの履歴。EnableMachineMode と同じ許可）。
        /// 既に許可されていれば何もしない。ファイルの所有者か管理者でなければ付けられない（例外になる）
        /// </summary>
        public static void AllowUsersToModifyFile(string path)
        {
            var info = new FileInfo(path);
            var security = info.GetAccessControl();
            if (UsersCanModify(security)) return;
            security.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.Modify, AccessControlType.Allow));
            info.SetAccessControl(security);
        }

        /// <summary>Users に変更の許可があるか（明示・継承のどちらでもよい）</summary>
        public static bool UsersCanModify(FileSystemSecurity security) =>
            security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(r => r.AccessControlType == AccessControlType.Allow &&
                          UsersSid.Equals(r.IdentityReference) &&
                          (r.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify);

        /// <summary>
        /// 管理者運用モードをやめる（管理者権限が必要）。共通の設定を今のユーザーの保存先にコピーして戻す。
        /// 設定内のパスワード（DPAPI）は、今のユーザー（CurrentUser）で暗号化し直す。
        /// 戻り値は、復号できず再入力が必要なパスワード（表示用の名前）。
        /// </summary>
        public static List<string> DisableMachineMode() => DisableMachineMode(UserDataDir, MachineDataDir);

        internal static List<string> DisableMachineMode(string userDataDir, string machineDataDir)
        {
            string machineConfig = Path.Combine(machineDataDir, "Config");
            string userConfig = Path.Combine(userDataDir, "Config");
            Directory.CreateDirectory(userConfig);

            foreach (var name in ConfigFiles)
            {
                string from = Path.Combine(machineConfig, name);
                if (File.Exists(from))
                    File.Copy(from, Path.Combine(userConfig, name), overwrite: true);
            }

            // PC 単位（LocalMachine）のままだと、この PC の誰でも復号できてしまうので、ユーザー単位に作り直す
            var needReentry = SecretsMigration.ReprotectConfigDir(userConfig, DataProtectionScope.CurrentUser);

            File.Delete(Path.Combine(machineDataDir, "machine_mode.flag"));
            return needReentry;
        }

        /// <summary>
        /// Microsoft Store 版で、このユーザーだけ管理者運用モードをやめる（管理者権限は不要）。
        /// 共有設定を今のユーザーの保存先にコピーし、パスワードを今のユーザーで暗号化し直してから、やめた印を付ける。
        /// %ProgramData% 側は読み取るだけで、変更も削除もしない（ほかのユーザーやほかの版は、そのまま使い続けられる）。
        /// 共有設定を読めなければ例外にし、印を付けない（空の設定に切り替わらないようにする）。
        /// 履歴とネットワークドライブの控えは、ユーザー側に無いときだけコピーする。
        /// 戻り値は、復号できず再入力が必要なパスワード（表示用の名前）。
        /// </summary>
        public static List<string> LeaveMachineMode() => LeaveMachineMode(UserDataDir, MachineDataDir);

        internal static List<string> LeaveMachineMode(string userDataDir, string machineDataDir)
        {
            string machineConfig = Path.Combine(machineDataDir, "Config");
            string userConfig = Path.Combine(userDataDir, "Config");

            // File.Exists は読む権限が無いときも false を返すので、一覧を取って確かめる（権限が無ければ例外になる）
            HashSet<string> shared;
            try { shared = Directory.GetFiles(machineConfig, "*.json").Select(p => Path.GetFileName(p)).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch (DirectoryNotFoundException) { shared = new(); }   // 印だけが残っていて、共有設定が無い

            Directory.CreateDirectory(userConfig);
            foreach (var name in ConfigFiles.Where(shared.Contains))
                File.Copy(Path.Combine(machineConfig, name), Path.Combine(userConfig, name), overwrite: true);

            var needReentry = SecretsMigration.ReprotectConfigDir(userConfig, DataProtectionScope.CurrentUser);

            CopyIfMissing(Path.Combine(machineConfig, "network_drives.json"), Path.Combine(userDataDir, "network_drives.json"));
            CopyIfMissing(Path.Combine(machineDataDir, "history.json"), Path.Combine(userDataDir, "history.json"));

            File.WriteAllText(Path.Combine(userDataDir, LeftMachineModeFlagName),
                L.T("このユーザーは、管理者運用モードの共通の設定を使わず、このフォルダの設定を使います。このファイルを削除すると、共通の設定に戻ります。"));
            return needReentry;
        }
    }
}
