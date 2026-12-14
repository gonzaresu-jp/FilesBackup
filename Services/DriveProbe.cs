using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FilesBackup.Services
{
    /// <summary>
    /// ドライブの種類（SSD / HDD / ネットワーク）を調べ、並列コピー数の目安を決める。
    /// HDD はヘッドの移動が増えると遅くなるため 1、SSD・ネットワークは同時転送が効くため 4。
    /// </summary>
    public static class DriveProbe
    {
        public enum Kind { Unknown, Ssd, Hdd, Network }

        private const long CacheTtlMs = 60_000;
        private static readonly ConcurrentDictionary<char, (Kind Kind, long Ticks)> Cache = new();

        public static Kind Detect(string path)
        {
            try
            {
                // 拡張長パスプレフィックス（\\?\C:\... / \\?\UNC\...）を正しく判定する
                string normalized = path;
                if (normalized.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                    return Kind.Network;
                if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
                    normalized = normalized[4..];

                string? root = Path.GetPathRoot(Path.GetFullPath(normalized));
                if (string.IsNullOrEmpty(root)) return Kind.Unknown;
                if (root.StartsWith(@"\\")) return Kind.Network;

                char letter = char.ToUpperInvariant(root[0]);
                long now = Environment.TickCount64;
                if (Cache.TryGetValue(letter, out var hit) && now - hit.Ticks < CacheTtlMs)
                    return hit.Kind;

                var drive = new DriveInfo(root);
                Kind kind = drive.DriveType == DriveType.Network
                    ? Kind.Network
                    : QuerySeekPenalty(letter) switch
                    {
                        true => Kind.Hdd,
                        false => Kind.Ssd,
                        _ => Kind.Unknown,
                    };
                Cache[letter] = (kind, now);
                return kind;
            }
            catch
            {
                return Kind.Unknown;
            }
        }

        public static string Label(Kind kind) => kind switch
        {
            Kind.Ssd => "SSD",
            Kind.Hdd => "HDD",
            Kind.Network => L.T("ネットワーク"),
            _ => L.T("不明"),
        };

        /// <summary>コピー元とコピー先の種類から並列数を決める</summary>
        public static int SuggestParallelism(string src, string dst, out string reason)
        {
            var a = Detect(src);
            var b = Detect(dst);
            reason = $"{Label(a)} → {Label(b)}";

            if (a == Kind.Hdd || b == Kind.Hdd) return 1;
            if (a == Kind.Network || b == Kind.Network) return 4;
            if (a == Kind.Ssd && b == Kind.Ssd) return 4;
            return 2;
        }

        // ---- IOCTL_STORAGE_QUERY_PROPERTY（StorageDeviceSeekPenaltyProperty）----

        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
        private const int StorageDeviceSeekPenaltyProperty = 7;
        private const int PropertyStandardQuery = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_PROPERTY_QUERY
        {
            public int PropertyId;
            public int QueryType;
            public int AdditionalParameters;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
        {
            public uint Version;
            public uint Size;
            public byte IncursSeekPenalty;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint code,
            ref STORAGE_PROPERTY_QUERY input, int inputSize,
            out DEVICE_SEEK_PENALTY_DESCRIPTOR output, int outputSize,
            out uint returned, IntPtr overlapped);

        // 管理者権限なしで問い合わせられるよう、アクセス権 0 で開く
        private static bool? QuerySeekPenalty(char letter)
        {
            using var handle = CreateFile($@"\\.\{letter}:", 0, 3 /* 読み書き共有 */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            var query = new STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceSeekPenaltyProperty, QueryType = PropertyStandardQuery };
            bool ok = DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY,
                ref query, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                out var desc, Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(),
                out _, IntPtr.Zero);
            return ok ? desc.IncursSeekPenalty != 0 : null;
        }
    }
}
