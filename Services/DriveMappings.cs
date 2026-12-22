using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FilesBackup.Services
{
    /// <summary>あるドライブ文字について、今の Windows から分かること</summary>
    /// <param name="Connected">このプロセスから見えていて、つながっている割り当て（\\server\share）</param>
    /// <param name="Persistent">Windows に登録されている「サインイン時に再接続」の割り当て（今つながっているとは限らない）</param>
    /// <param name="UserSession">管理者権限のプロセスのとき、同じユーザーの標準権限側（エクスプローラーなど）で今つながっている割り当て</param>
    /// <param name="InUse">このプロセスから見て、その文字のドライブがある（ローカル・外付け・subst など）</param>
    /// <param name="LocalVolumeRegistered">Windows がその文字をローカル/外付けのボリュームに割り当てている（外してあっても残る）</param>
    public sealed record DriveMappingEvidence(
        string? Connected = null,
        string? Persistent = null,
        string? UserSession = null,
        bool InUse = false,
        bool LocalVolumeRegistered = false);

    /// <summary>ドライブ文字の今の状態を調べる（テストで差し替えられるように分ける）</summary>
    public interface IDriveMappingSource
    {
        DriveMappingEvidence Query(char letter);
    }

    public enum DriveMappingState
    {
        /// <summary>読み替えない（ローカルドライブ、または割り当てが無い）</summary>
        Literal,
        /// <summary>UNC パスに読み替える</summary>
        Mapped,
        /// <summary>行き先を決められないので使わない</summary>
        Blocked,
    }

    public enum DriveMappingConflict
    {
        None,
        /// <summary>覚えている割り当てを、今の Windows の状態で確かめられない</summary>
        Unconfirmed,
        /// <summary>覚えている割り当てと、今の Windows の割り当てが違う</summary>
        Mismatch,
        /// <summary>その文字は、ローカル/外付けのドライブにも使われている</summary>
        LocalDrive,
    }

    /// <summary>ドライブ文字の行き先の判定。Candidates は、行き先かもしれない UNC（決められないときに重なりの確認で使う）</summary>
    public sealed record DriveMappingDecision(
        DriveMappingState State,
        string? Unc,
        DriveMappingConflict Conflict,
        IReadOnlyList<string> Candidates)
    {
        /// <summary>
        /// 覚えている割り当て（remembered）と今の状態から、行き先を決める。
        /// 覚えている割り当ては古いことがあるので、それだけを根拠にしない。食い違うとき・確かめられないときは Blocked にする（#49）
        /// </summary>
        public static DriveMappingDecision Decide(DriveMappingEvidence now, string? remembered)
        {
            // 今つながっている割り当てがあれば、覚えているものに関係なくそれを使う
            if (now.Connected != null) return Mapped(now.Connected);

            var candidates = new[] { now.UserSession, now.Persistent, remembered }
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            DriveMappingDecision Blocked(DriveMappingConflict conflict) => new(DriveMappingState.Blocked, null, conflict, candidates);

            if (now.InUse)
            {
                // ローカルドライブがある。ただし、利用者の画面では同じ文字が NAS なら、どちらのことか決められない
                return now.UserSession != null ? Blocked(DriveMappingConflict.LocalDrive) : Literal;
            }

            if (candidates.Count == 0) return Literal;

            if (now.UserSession != null)
            {
                // 標準権限側の割り当ては確認にだけ使う。覚えていない行き先をここから採ると、管理者運用モードで
                // 標準権限のプロセスが、最高特権の自動実行のバックアップ先を差し替えられてしまう
                string? known = remembered ?? now.Persistent;
                if (known == null) return Blocked(DriveMappingConflict.Unconfirmed);
                return Same(now.UserSession, known) ? Mapped(known) : Blocked(DriveMappingConflict.Mismatch);
            }

            // NAS に使っていた文字を外付けドライブに転用し、そのドライブを外している場合など
            if (now.LocalVolumeRegistered) return Blocked(DriveMappingConflict.LocalDrive);
            if (now.Persistent == null) return Blocked(DriveMappingConflict.Unconfirmed);
            return remembered == null || Same(now.Persistent, remembered)
                ? Mapped(now.Persistent)
                : Blocked(DriveMappingConflict.Mismatch);
        }

        private static readonly DriveMappingDecision Literal =
            new(DriveMappingState.Literal, null, DriveMappingConflict.None, Array.Empty<string>());

        private static DriveMappingDecision Mapped(string unc) =>
            new(DriveMappingState.Mapped, unc, DriveMappingConflict.None, new[] { unc });

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>実際の Windows に問い合わせる。ネットワークへの接続は行わない（NAS の応答を待たない）</summary>
    public sealed class WindowsDriveMappingSource : IDriveMappingSource
    {
        private const int NoError = 0;
        private const int ErrorConnectionUnavail = 1201;   // 割り当ての登録はあるが、今はつながっていない

        public DriveMappingEvidence Query(char letter)
        {
            var (connected, persistent) = QueryConnection(letter);
            if (connected != null) return new DriveMappingEvidence(Connected: connected);

            persistent ??= QueryPersistent(letter);
            return new DriveMappingEvidence(
                Persistent: persistent,
                UserSession: QueryUserSession(letter),
                InUse: IsInUse(letter, persistent != null),
                LocalVolumeRegistered: IsLocalVolumeRegistered(letter));
        }

        private static string? Clean(string? unc)
        {
            string? s = unc?.TrimEnd('\\');
            return s is { Length: > 2 } && NetworkPaths.IsUnc(s) ? s : null;
        }

        private static (string? Connected, string? Persistent) QueryConnection(char letter)
        {
            try
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                int rc = WNetGetConnection($"{letter}:", sb, ref len);
                if (rc == NoError) return (Clean(sb.ToString()), null);
                if (rc == ErrorConnectionUnavail) return (null, Clean(sb.ToString()));
            }
            catch { }
            return (null, null);
        }

        private static string? QueryPersistent(char letter)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey($@"Network\{letter}");
                return Clean(key?.GetValue("RemotePath") as string);
            }
            catch
            {
                return null;
            }
        }

        // カードリーダーのようにメディアが無くてフォルダを開けない場合も「使用中」とみなすため、フォルダの有無ではなく種類で調べる
        private static bool IsInUse(char letter, bool hasPersistentMapping)
        {
            try
            {
                return new DriveInfo($"{letter}:\\").DriveType switch
                {
                    DriveType.NoRootDirectory or DriveType.Unknown => false,
                    // 切断中の割り当ては「ネットワーク」と返ることがある。登録があるなら、それを確かめて使う
                    DriveType.Network => !hasPersistentMapping,
                    _ => true,
                };
            }
            catch
            {
                return false;
            }
        }

        private static bool IsLocalVolumeRegistered(char letter)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\MountedDevices");
                return key?.GetValue($@"\DosDevices\{letter}:") != null;
            }
            catch
            {
                return true;   // 調べられなければ、覚えている割り当てを使わない側に倒す
            }
        }

        // ---- 標準権限側のサインインの割り当て（UAC で昇格したプロセスからは、通常の方法では見えない）----

        private static string? QueryUserSession(char letter)
        {
            try
            {
                return LimitedLogonId() is { } id ? MappingOfLogon(id, letter) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>昇格したプロセスなら、同じユーザーの標準権限側のサインインの ID。昇格していなければ null</summary>
        private static long? LimitedLogonId()
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out IntPtr token)) return null;
            try
            {
                if (!GetTokenInformation(token, TokenElevationType, out int type, sizeof(int), out _) || type != ElevationTypeFull)
                    return null;
                if (!GetTokenInformation(token, TokenLinkedToken, out IntPtr linked, IntPtr.Size, out _)) return null;
                try { return LogonId(linked); }
                finally { CloseHandle(linked); }
            }
            finally
            {
                CloseHandle(token);
            }
        }

        /// <summary>このプロセスのサインインの ID</summary>
        internal static long CurrentLogonId()
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out IntPtr token)) throw new Win32Exception();
            try { return LogonId(token) ?? throw new Win32Exception(); }
            finally { CloseHandle(token); }
        }

        private static long? LogonId(IntPtr token) =>
            GetTokenInformation(token, TokenStatistics, out TOKEN_STATISTICS stats, Marshal.SizeOf<TOKEN_STATISTICS>(), out _)
                ? stats.AuthenticationId
                : null;

        /// <summary>指定したサインインで、その文字がつながっているネットワークの場所（無い・読めないときは null）</summary>
        internal static string? MappingOfLogon(long logonId, char letter)
        {
            string name = $@"\Sessions\0\DosDevices\{(uint)(logonId >> 32):x8}-{(uint)logonId:x8}\{letter}:";
            IntPtr buffer = Marshal.StringToHGlobalUni(name);
            IntPtr namePtr = Marshal.AllocHGlobal(Marshal.SizeOf<UNICODE_STRING>());
            IntPtr target = IntPtr.Zero;
            try
            {
                Marshal.StructureToPtr(new UNICODE_STRING
                {
                    Length = (ushort)(name.Length * 2),
                    MaximumLength = (ushort)(name.Length * 2 + 2),
                    Buffer = buffer,
                }, namePtr, false);
                var attributes = new OBJECT_ATTRIBUTES
                {
                    Length = Marshal.SizeOf<OBJECT_ATTRIBUTES>(),
                    ObjectName = namePtr,
                    Attributes = ObjCaseInsensitive,
                };
                if (NtOpenSymbolicLinkObject(out IntPtr link, SymbolicLinkQuery, ref attributes) < 0) return null;
                try
                {
                    const int size = 4096;
                    target = Marshal.AllocHGlobal(size);
                    var text = new UNICODE_STRING { Length = 0, MaximumLength = size, Buffer = target };
                    if (NtQuerySymbolicLinkObject(link, ref text, out _) < 0) return null;
                    return ParseDeviceTarget(Marshal.PtrToStringUni(target, text.Length / 2));
                }
                finally
                {
                    CloseHandle(link);
                }
            }
            finally
            {
                if (target != IntPtr.Zero) Marshal.FreeHGlobal(target);
                Marshal.FreeHGlobal(namePtr);
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>\Device\LanmanRedirector\;Z:000000000001f3a2\server\share → \\server\share（ネットワークでなければ null）</summary>
        internal static string? ParseDeviceTarget(string target)
        {
            var m = Regex.Match(target, @"^\\Device\\.*\\;[A-Za-z]:[0-9A-Fa-f]+\\(?<path>[^\\]+\\.+)$", RegexOptions.CultureInvariant);
            return m.Success ? Clean(@"\\" + m.Groups["path"].Value) : null;
        }

        private const uint TokenQuery = 0x0008;
        private const int TokenStatistics = 10;
        private const int TokenElevationType = 18;
        private const int TokenLinkedToken = 19;
        private const int ElevationTypeFull = 2;
        private const uint SymbolicLinkQuery = 0x0001;
        private const uint ObjCaseInsensitive = 0x40;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TOKEN_STATISTICS
        {
            public long TokenId;
            public long AuthenticationId;
            public long ExpirationTime;
            public int TokenType;
            public int ImpersonationLevel;
            public int DynamicCharged;
            public int DynamicAvailable;
            public int GroupCount;
            public int PrivilegeCount;
            public long ModifiedId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OBJECT_ATTRIBUTES
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out IntPtr info, int length, out int returned);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out TOKEN_STATISTICS info, int length, out int returned);

        [DllImport("ntdll.dll")]
        private static extern int NtOpenSymbolicLinkObject(out IntPtr link, uint access, ref OBJECT_ATTRIBUTES attributes);

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySymbolicLinkObject(IntPtr link, ref UNICODE_STRING target, out int returned);
    }
}
