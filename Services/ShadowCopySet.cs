using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace FilesBackup.Services
{
    /// <summary>
    /// 使用中（ロック中）のファイルを読むための、ボリューム シャドウ コピー（スナップショット）。
    /// ロックされたファイルに出会ったときに、そのドライブのスナップショットを1回だけ作り、
    /// 以降はそこから読む。実行の終わりに Dispose でスナップショットを削除する。
    /// 作成には管理者権限が必要（スケジュールの自動実行は最高特権で動く）。
    /// </summary>
    public sealed class ShadowCopySet : IDisposable
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, string?> _devices = new(StringComparer.OrdinalIgnoreCase);   // ボリューム → スナップショットのデバイス（作れなければ null）
        private readonly List<string> _ids = new();
        private bool _disposed;

        /// <summary>作ったスナップショットの数</summary>
        public int Created { get { lock (_gate) return _ids.Count; } }

        public static bool IsElevated
        {
            get
            {
                try
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch { return false; }
            }
        }

        /// <summary>
        /// path をスナップショット上のパスに読み替える。スナップショットを作れない（ネットワーク上・権限が無い・
        /// 失敗した）場合は null
        /// </summary>
        public string? Map(string path)
        {
            string? full = LocalPath(path);
            if (full == null) return null;   // ネットワーク上のファイルは対象外

            string? volume = GetVolumeRoot(full);
            if (volume == null) return null;

            string? device;
            lock (_gate)
            {
                if (_disposed) return null;
                if (!_devices.TryGetValue(volume, out device))
                {
                    device = Create(volume);
                    _devices[volume] = device;
                }
            }
            return device == null ? null : MapToDevice(full, volume, device);
        }

        /// <summary>
        /// スナップショットの対象にするローカルのフルパス。拡張長のパス（\\?\C:\…、\\.\C:\…）は C:\… に直す。
        /// ネットワーク上（\\server\share、\\?\UNC\…）や、その他のデバイスのパスは null
        /// </summary>
        public static string? LocalPath(string path)
        {
            string full = Path.GetFullPath(path);
            if ((full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal)) &&
                full.Length >= 7 && char.IsAsciiLetter(full[4]) && full[5] == ':' && full[6] == '\\')
                return full.Substring(4);
            return full.StartsWith(@"\\", StringComparison.Ordinal) ? null : full;
        }

        /// <summary>
        /// 固定ディスクのボリュームか。ボリュームのパスはドライブ直下（C:\）のほか、
        /// フォルダにマウントしたボリューム（C:\Mounts\Data\）もある（DriveInfo はドライブ直下しか受け付けない）
        /// </summary>
        public static bool IsFixedVolume(string volumeRoot)
        {
            string root = volumeRoot.EndsWith('\\') ? volumeRoot : volumeRoot + "\\";
            return GetDriveType(root) == DriveFixed;
        }

        private const uint DriveFixed = 3;   // DRIVE_FIXED

        /// <summary>ボリュームの先頭（C:\ など）を、スナップショットのデバイスに置き換える</summary>
        public static string MapToDevice(string fullPath, string volumeRoot, string device)
        {
            string rest = fullPath.Substring(volumeRoot.Length).TrimStart('\\');
            return device.TrimEnd('\\') + "\\" + rest;
        }

        private string? Create(string volume)
        {
            if (!IsElevated)
            {
                Logger.Warn(L.F("使用中のファイルがありますが、管理者権限ではないためスナップショットを作れません: {0}", volume));
                return null;
            }

            try
            {
                if (!IsFixedVolume(volume))
                {
                    Logger.Warn(L.F("スナップショットを作れないドライブです（固定ディスクではありません）: {0}", volume));
                    return null;
                }

                using var shadowClass = new ManagementClass(@"\\.\root\cimv2", "Win32_ShadowCopy", null);
                using var inParams = shadowClass.GetMethodParameters("Create");
                inParams["Volume"] = volume;
                inParams["Context"] = "ClientAccessible";
                using var outParams = shadowClass.InvokeMethod("Create", inParams, null);
                uint code = Convert.ToUInt32(outParams["ReturnValue"]);
                string id = outParams["ShadowID"] as string ?? "";
                if (code != 0 || id.Length == 0)
                {
                    Logger.Warn(L.F("スナップショットの作成に失敗しました（コード {0}）: {1}", code, volume));
                    return null;
                }

                _ids.Add(id);
                using var shadow = new ManagementObject($@"\\.\root\cimv2:Win32_ShadowCopy.ID='{id}'");
                shadow.Get();
                string device = shadow["DeviceObject"] as string ?? "";
                if (device.Length == 0) return null;

                Logger.Info(L.F("使用中のファイルを読むため、スナップショットを作成しました: {0} ({1})", volume, device));
                return device;
            }
            catch (Exception ex)
            {
                Logger.Warn(L.F("スナップショットを作成できませんでした: {0} - {1}", volume, ex.Message));
                return null;
            }
        }

        private static string? GetVolumeRoot(string fullPath)
        {
            var sb = new StringBuilder(1024);
            if (GetVolumePathName(fullPath, sb, (uint)sb.Capacity))
                return sb.ToString();
            return Path.GetPathRoot(fullPath);
        }

        public void Dispose()
        {
            List<string> ids;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                ids = new List<string>(_ids);
            }

            foreach (var id in ids)
            {
                try
                {
                    using var shadow = new ManagementObject($@"\\.\root\cimv2:Win32_ShadowCopy.ID='{id}'");
                    shadow.Delete();
                }
                catch (Exception ex)
                {
                    Logger.Warn(L.F("スナップショットを削除できませんでした（{0}）: {1}", id, ex.Message));
                }
            }
            if (ids.Count > 0)
                Logger.Info(L.F("スナップショットを削除しました（{0} 件）", ids.Count));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDriveTypeW")]
        private static extern uint GetDriveType(string rootPathName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumePathName(string lpszFileName, StringBuilder lpszVolumePathName, uint cchBufferLength);
    }
}
