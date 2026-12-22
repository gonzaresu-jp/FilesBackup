using System.Runtime.InteropServices;

namespace FilesBackup.Services
{
    /// <summary>
    /// リパースポイントの種類（タグ）。リンク（ジャンクション・シンボリックリンク）と、
    /// データを持つ普通のフォルダ・ファイル（OneDrive などのクラウド・重複除去・WOF）を見分けるために使う
    /// </summary>
    public static class ReparseTags
    {
        /// <summary>ジャンクションと、フォルダにマウントしたボリューム（IO_REPARSE_TAG_MOUNT_POINT）</summary>
        public const uint MountPoint = 0xA0000003;

        // 別の場所を指すもの（シンボリックリンク・マウント ポイントなど）に付くビット（IsReparseTagNameSurrogate）
        private const uint NameSurrogateBit = 0x20000000;

        // データを持つ普通のフォルダ・ファイルとして扱うタグ（ntifs.h の IO_REPARSE_TAG_*）
        private static readonly HashSet<uint> DataTags = new()
        {
            0xC0000004, // HSM
            0x80000006, // HSM2
            0x80000007, // SIS
            0x80000013, // DEDUP（NTFS の重複除去）
            0x80000017, // WOF（CompactOS などの圧縮）
            0x8000001E, // STORAGE_SYNC（Azure File Sync）
            0x80000021, // ONEDRIVE（Windows 8.1 の OneDrive）
        };

        /// <summary>
        /// データを持つ普通のフォルダ・ファイルのタグか。クラウド フィルター（IO_REPARSE_TAG_CLOUD・CLOUD_1～F、
        /// OneDrive・iCloud などが使う）を含む。リンクや、知らない種類のタグは false
        /// </summary>
        public static bool IsDataTag(uint tag)
        {
            if ((tag & NameSurrogateBit) != 0) return false;
            if ((tag & 0xFFFF0FFF) == 0x9000001A) return true;   // CLOUD（0x9000001A）と CLOUD_1～F（0x9000101A～0x9000F01A）
            return DataTags.Contains(tag);
        }

        /// <summary>そのパスのリパースポイントのタグ。リパースポイントでない・調べられない場合は null</summary>
        public static uint? Get(string path)
        {
            try
            {
                using var handle = FindFirstFileExW(LongPath(path), 1 /* FindExInfoBasic */, out var data, 0 /* FindExSearchNameMatch */, IntPtr.Zero, 0);
                if (handle.IsInvalid) return null;
                if ((data.dwFileAttributes & (uint)FileAttributes.ReparsePoint) == 0) return null;
                return data.dwReserved0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
            {
                return null;
            }
        }

        // 長いパスでも調べられるように \\?\ を付ける
        private static string LongPath(string path)
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal)) return full;
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + full.Substring(2);
            return @"\\?\" + full;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Win32FindData
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;   // リパースポイントのタグ
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
        }

        private sealed class FindHandle : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
        {
            public FindHandle() : base(true) { }
            protected override bool ReleaseHandle() => FindClose(handle);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern FindHandle FindFirstFileExW(string fileName, int infoLevel, out Win32FindData findData,
                                                          int searchOp, IntPtr searchFilter, int additionalFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr handle);
    }
}
