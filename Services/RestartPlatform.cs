using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace FilesBackup.Services
{
    /// <summary><see cref="IRestartPlatform"/> の実装（トークンの確認と、Explorer の COM を使った起動）</summary>
    public sealed class RestartPlatform : IRestartPlatform
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint TokenDuplicate = 0x0002;
        private const uint TokenQuery = 0x0008;

        private static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        private const int CsidlDesktop = 0;
        private const int SwcDesktop = 8;           // ShellWindowTypeConstants.SWC_DESKTOP
        private const int SwfoNeedDispatch = 1;     // ShellWindowFindWindowOptions.SWFO_NEEDDISPATCH
        private const int SwShowNormal = 1;

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

        public bool IsElevated => ShadowCopySet.IsElevated;

        public string? CurrentUserSid
        {
            get
            {
                using var identity = WindowsIdentity.GetCurrent();
                return identity.User?.Value;
            }
        }

        public bool IsDataDirOverridden => AppPaths.IsOverridden;

        public ShellIdentity GetShellIdentity()
        {
            IntPtr hwnd = GetShellWindow();
            if (hwnd == IntPtr.Zero) throw new InvalidOperationException("シェルが動いていません");
            if (GetWindowThreadProcessId(hwnd, out uint pid) == 0) throw new Win32Exception();

            using var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (process.IsInvalid) throw new Win32Exception();

            // IsInRole は内部でトークンを複製する
            if (!OpenProcessToken(process, TokenQuery | TokenDuplicate, out var token))
            {
                var error = new Win32Exception();
                token.Dispose();
                throw error;
            }
            using (token)
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            {
                return new ShellIdentity(identity.User?.Value,
                    new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
            }
        }

        public Task LaunchViaShellAsync(string path, string arguments, string workingDirectory)
        {
            // シェルの COM は STA で使う。Explorer が応答しなくても画面のスレッドが止まり続けないよう、別のスレッドで呼ぶ
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    ShellExecuteFromDesktop(path, arguments, workingDirectory);
                    completion.SetResult();
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            })
            { IsBackground = true, Name = "RestartViaShell" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }

        /// <summary>
        /// デスクトップのウィンドウ（Explorer のプロセスにある）から Shell.Application を取り出し、その ShellExecute を呼ぶ。
        /// このプロセスで Shell.Application を作ると自分の権限で起動されるため、必ずデスクトップから取り出す
        /// </summary>
        private static void ShellExecuteFromDesktop(string path, string arguments, string workingDirectory)
        {
            object? windows = null, desktop = null, view = null, shell = null;
            try
            {
                var type = Type.GetTypeFromCLSID(ShellWindowsClsid, throwOnError: true)!;
                windows = Activator.CreateInstance(type) ?? throw new InvalidOperationException("ShellWindows を作成できません");

                // FindWindowSW(場所, ルート, 種類, out ウィンドウ, オプション)
                var findArgs = new object?[] { CsidlDesktop, null, SwcDesktop, 0, SwfoNeedDispatch };
                var byRef = new ParameterModifier(findArgs.Length);
                byRef[3] = true;
                desktop = Invoke(windows, "FindWindowSW", BindingFlags.InvokeMethod, findArgs, new[] { byRef })
                          ?? throw new InvalidOperationException("デスクトップのウィンドウが見つかりません");
                view = Invoke(desktop, "Document", BindingFlags.GetProperty)
                       ?? throw new InvalidOperationException("デスクトップの表示を取得できません");
                shell = Invoke(view, "Application", BindingFlags.GetProperty)
                        ?? throw new InvalidOperationException("シェルのオブジェクトを取得できません");

                Invoke(shell, "ShellExecute", BindingFlags.InvokeMethod,
                    new object?[] { path, arguments, workingDirectory, "open", SwShowNormal });
            }
            finally
            {
                Release(shell);
                Release(view);
                Release(desktop);
                Release(windows);
            }
        }

        private static object? Invoke(object target, string member, BindingFlags kind, object?[]? args = null, ParameterModifier[]? modifiers = null)
        {
            try
            {
                return target.GetType().InvokeMember(member, kind, null, target, args, modifiers, null, null);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private static void Release(object? o)
        {
            if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }

        public void Launch(string path, string arguments, bool runAs)
        {
            var psi = new ProcessStartInfo(path, arguments) { UseShellExecute = true };
            if (runAs) psi.Verb = "runas";
            using var process = Process.Start(psi);
        }
    }
}
