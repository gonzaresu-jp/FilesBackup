using Microsoft.Win32;

namespace FilesBackup.Services
{
    /// <summary>
    /// Windows のサインイン時に、タスクトレイに常駐した状態で起動する。
    /// Microsoft Store 版はマニフェストの StartupTask を使う（レジストリの Run には書かない）。
    /// パッケージにせず動かすとき（開発中など）は HKCU\...\Run を使う。
    /// </summary>
    public static class StartupRegistration
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "FilesBackup";
        public const string TrayArg = "--tray";

        public static string CommandFor(string exePath) => $"\"{exePath}\" {TrayArg}";

        /// <summary>
        /// 設定に合わせて登録・解除する（同じ内容なら何もしない）。
        /// Microsoft Store 版の StartupTask は WinRT の非同期処理なので、UI スレッドで完了を待たずに await する
        /// </summary>
        public static Task ApplyAsync(bool enabled, string exePath)
        {
            if (PackageInfo.IsPackaged)
                return Task.Run(() => ApplyStartupTaskAsync(enabled));

            ApplyRunKey(enabled, exePath);
            return Task.CompletedTask;
        }

        private static void ApplyRunKey(bool enabled, string exePath)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);

            if (enabled)
            {
                string command = CommandFor(exePath);
                if (!string.Equals(key.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase))
                    key.SetValue(ValueName, command);
            }
            else if (key.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }

        // スレッドプールで動かす（ApplyAsync の Task.Run）ので、WinRT の処理の続きも UI スレッドには戻らない
        private static async Task ApplyStartupTaskAsync(bool enabled)
        {
            var task = await Windows.ApplicationModel.StartupTask.GetAsync(PackageInfo.StartupTaskId);
            var state = task.State;
            if (enabled)
            {
                if (state is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy)
                    return;
                if (state == Windows.ApplicationModel.StartupTaskState.Disabled)
                    state = await task.RequestEnableAsync();
                if (state is Windows.ApplicationModel.StartupTaskState.DisabledByUser or Windows.ApplicationModel.StartupTaskState.DisabledByPolicy)
                    throw new InvalidOperationException(L.T("Windows の設定で自動起動がオフになっています。「設定」→「アプリ」→「スタートアップ」で FilesBackup をオンにしてください。"));
            }
            else if (state == Windows.ApplicationModel.StartupTaskState.Enabled)
            {
                task.Disable();
            }
        }
    }
}
