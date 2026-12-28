using System.ComponentModel;
using System.Runtime.InteropServices;
using FilesBackup.Models;
using Microsoft.Win32.SafeHandles;

namespace FilesBackup.Services
{
    /// <summary>手動バックアップ完了後の電源操作</summary>
    public enum PostBackupAction
    {
        /// <summary>何もしない</summary>
        None = 0,

        /// <summary>PC をスリープする</summary>
        Sleep = 1,

        /// <summary>PC をシャットダウンする（未保存の作業が失われる恐れあり）</summary>
        Shutdown = 2,
    }

    /// <summary>完了後の電源操作を実行するかどうかの判定結果</summary>
    public sealed record PowerActionDecision(bool ShouldExecute, PostBackupAction Action, string? SkipReason);

    /// <summary>Windows の電源操作の実行口（テストで差し替える）</summary>
    public interface IPowerActionPlatform
    {
        void Sleep();
        void Shutdown();
    }

    /// <summary>
    /// 手動バックアップ完了後のスリープ／シャットダウンの実行可否判定と実行。
    /// 安全策として、エラー終了・中止・一部失敗（延期・容量不足・スキップ・ファイル単位エラー）・プレビュー・自動実行時は実行しない。
    /// </summary>
    public static class PostBackupPower
    {
        /// <summary>実行前のキャンセル可能なカウントダウン秒数</summary>
        public const int DefaultCountdownSeconds = 30;

        /// <summary>
        /// 電源操作を実行してよいか判定する純粋関数。
        /// すべての設定がエラー 0 件の「完了」で終わった手動バックアップのときだけ実行を許可する。
        /// </summary>
        public static PowerActionDecision Evaluate(
            PostBackupAction action,
            BackupResult? result,
            bool dryRun = false,
            bool exceptionOccurred = false)
        {
            if (action == PostBackupAction.None)
                return new PowerActionDecision(false, PostBackupAction.None, null);

            if (dryRun)
                return new PowerActionDecision(false, PostBackupAction.None,
                    L.T("プレビュー実行のため、完了後の電源操作は行いません。"));

            if (exceptionOccurred || result == null)
                return new PowerActionDecision(false, PostBackupAction.None,
                    L.T("エラーで終了したため、完了後の電源操作は行いません。"));

            if (string.Equals(result.Trigger, "auto", StringComparison.OrdinalIgnoreCase))
                return new PowerActionDecision(false, PostBackupAction.None,
                    L.T("自動実行では完了後の電源操作は行いません。"));

            if (result.Cancelled || result.TaskResults.Any(t => t.Status == "中止"))
                return new PowerActionDecision(false, PostBackupAction.None,
                    L.T("バックアップが中止されたため、完了後の電源操作は行いません。"));

            if (result.Errors > 0 || result.TaskResults.Any(t => t.Errors > 0))
                return new PowerActionDecision(false, PostBackupAction.None,
                    L.T("エラーが発生したため、完了後の電源操作は行いません。"));

            if (result.TaskResults.Count == 0)
                return new PowerActionDecision(false, PostBackupAction.None,
                    L.T("実行されたバックアップ設定が無いため、完了後の電源操作は行いません。"));

            if (result.TaskResults.Any(t => t.Status != "完了"))
                return new PowerActionDecision(false, PostBackupAction.None,
                    L.T("一部またはすべての設定が正常に完了しなかったため、完了後の電源操作は行いません。"));

            return new PowerActionDecision(true, action, null);
        }

        /// <summary>判定結果に従って電源操作を実行する。実行した場合 true、見送った場合 false</summary>
        public static bool Execute(PowerActionDecision decision, IPowerActionPlatform platform)
        {
            if (decision == null || !decision.ShouldExecute || decision.Action == PostBackupAction.None)
                return false;

            switch (decision.Action)
            {
                case PostBackupAction.Sleep:
                    platform.Sleep();
                    return true;
                case PostBackupAction.Shutdown:
                    platform.Shutdown();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 実行直前の安全確認（他のバックアップや処理が始まっていないか）を通過した場合だけ電源操作を実行する。
        /// 実行した場合 true、見送った場合 false。
        /// </summary>
        public static bool ExecuteIfIdle(PowerActionDecision decision, IPowerActionPlatform platform, Func<bool> canExecuteNow)
        {
            if (decision == null || !decision.ShouldExecute || decision.Action == PostBackupAction.None)
                return false;
            if (!canExecuteNow())
                return false;
            return Execute(decision, platform);
        }
    }

    /// <summary>
    /// Windows API によるスリープ／シャットダウンの実行実装。
    /// Microsoft Store 版（MSIX / runFullTrust、allowElevation なし）でも、サインイン中ユーザーの中整合性トークンには
    /// Windows 既定で SeShutdownPrivilege が含まれているため、昇格なしで実行可能（グループ ポリシーで制限されている環境ではエラーを返す）。
    /// シャットダウンは EWX_FORCE を付けず通常の終了要求を送る。
    /// </summary>
    public sealed class WindowsPowerActionPlatform : IPowerActionPlatform
    {
        private const string SeShutdownName = "SeShutdownPrivilege";
        private const uint TokenAdjustPrivileges = 0x0020;
        private const uint TokenQuery = 0x0008;
        private const uint SePrivilegeEnabled = 0x00000002;
        private const int ErrorNotAllAssigned = 1300;

        private const uint EwxShutdown = 0x00000001;
        private const uint EwxPowerOff = 0x00000008;
        private const uint ShtdnReasonMajorApplication = 0x00040000;
        private const uint ShtdnReasonMinorOther = 0x00000000;
        private const uint ShtdnReasonFlagPlanned = 0x80000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LuidAndAttributes
        {
            public Luid Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public LuidAndAttributes Privileges;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out SafeAccessTokenHandle tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out Luid lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AdjustTokenPrivileges(
            SafeAccessTokenHandle tokenHandle,
            [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
            ref TokenPrivileges newState,
            uint bufferLength,
            IntPtr previousState,
            IntPtr returnLength);

        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetSuspendState(
            [MarshalAs(UnmanagedType.Bool)] bool hibernate,
            [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
            [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

        public void Sleep()
        {
            TryEnableShutdownPrivilege(out _);
            if (!SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, L.F("スリープを開始できませんでした（エラーコード: {0}）", err));
            }
        }

        public void Shutdown()
        {
            if (!TryEnableShutdownPrivilege(out int privError))
            {
                throw new Win32Exception(privError,
                    L.F("シャットダウンの権限を有効にできませんでした（エラーコード: {0}）。PC のポリシー等で制限されている可能性があります。", privError));
            }

            if (!ExitWindowsEx(EwxShutdown | EwxPowerOff, ShtdnReasonMajorApplication | ShtdnReasonMinorOther | ShtdnReasonFlagPlanned))
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, L.F("シャットダウンを開始できませんでした（エラーコード: {0}）", err));
            }
        }

        private static bool TryEnableShutdownPrivilege(out int errorCode)
        {
            errorCode = 0;
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
            {
                errorCode = Marshal.GetLastWin32Error();
                return false;
            }

            using (token)
            {
                if (!LookupPrivilegeValue(null, SeShutdownName, out var luid))
                {
                    errorCode = Marshal.GetLastWin32Error();
                    return false;
                }

                var tp = new TokenPrivileges
                {
                    PrivilegeCount = 1,
                    Privileges = new LuidAndAttributes
                    {
                        Luid = luid,
                        Attributes = SePrivilegeEnabled,
                    },
                };

                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                {
                    errorCode = Marshal.GetLastWin32Error();
                    return false;
                }

                int lastErr = Marshal.GetLastWin32Error();
                if (lastErr == ErrorNotAllAssigned || lastErr != 0)
                {
                    errorCode = lastErr;
                    return false;
                }
                return true;
            }
        }
    }
}
