using System.Runtime.InteropServices;
using System.Text;

namespace FilesBackup.Services
{
    /// <summary>
    /// Microsoft Store 版（MSIX パッケージ）として動いているかと、パッケージで動くときに使う場所。
    /// パッケージの exe は C:\Program Files\WindowsApps\... にあり、更新のたびに場所が変わるので、
    /// 自分を起動し直すときやスケジュールのタスクには、アプリの実行エイリアス（%LocalAppData%\Microsoft\WindowsApps\FilesBackup.exe）を使う。
    /// </summary>
    public static class PackageInfo
    {
        /// <summary>Microsoft Store の製品 ID</summary>
        public const string StoreProductId = "9N6W6DR7ND6F";

        /// <summary>Microsoft Store アプリでこのアプリのページを開く URI</summary>
        public const string StoreAppUri = "ms-windows-store://pdp/?productid=" + StoreProductId;

        /// <summary>ブラウザで開く Microsoft Store のページ</summary>
        public const string StoreWebUrl = "https://apps.microsoft.com/detail/" + StoreProductId;

        /// <summary>マニフェストの StartupTask の TaskId</summary>
        public const string StartupTaskId = "FilesBackupStartup";

        private const int AppModelErrorNoPackage = 15700;
        private const int ErrorInsufficientBuffer = 122;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder? name);

        /// <summary>パッケージ ファミリ名（パッケージで動いていなければ null）</summary>
        public static readonly string? FamilyName = ReadFamilyName();

        /// <summary>Microsoft Store 版（MSIX パッケージ）として動いているか</summary>
        public static bool IsPackaged => FamilyName != null;

        private static string? ReadFamilyName()
        {
            try
            {
                int length = 0;
                int rc = GetCurrentPackageFamilyName(ref length, null);
                if (rc == AppModelErrorNoPackage || rc != ErrorInsufficientBuffer) return null;
                var sb = new StringBuilder(length);
                return GetCurrentPackageFamilyName(ref length, sb) == 0 ? sb.ToString() : null;
            }
            catch
            {
                return null;   // Windows 7 など API が無い環境
            }
        }

        /// <summary>パッケージ専用のデータフォルダ（%LocalAppData%\Packages\ファミリ名\LocalState）</summary>
        public static string? LocalStateDir => FamilyName == null ? null : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", FamilyName, "LocalState");

        /// <summary>アプリの実行エイリアス（パッケージのアプリをパッケージとして起動できる）</summary>
        public static string AliasPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "FilesBackup.exe");

        /// <summary>自分を起動するときに使うパス（パッケージなら実行エイリアス、そうでなければ exe そのもの）</summary>
        public static string LaunchPath => IsPackaged
            ? AliasPath
            : Environment.ProcessPath ?? System.Windows.Forms.Application.ExecutablePath;

        /// <summary>
        /// <see cref="LaunchPath"/> が実在するか。パッケージ版では、Windows の設定で「アプリ実行エイリアス」がオフになっていたり、
        /// 別のアカウントで管理者として昇格して動いている（そのアカウントの %LocalAppData% にエイリアスが無い）と false になる。
        /// </summary>
        public static bool LaunchPathExists => !IsPackaged || File.Exists(AliasPath);

        /// <summary>サインイン時の自動起動（StartupTask）で起動されたか</summary>
        public static bool LaunchedByStartupTask()
        {
            if (!IsPackaged) return false;
            try
            {
                var args = Windows.ApplicationModel.AppInstance.GetActivatedEventArgs();
                return args?.Kind == Windows.ApplicationModel.Activation.ActivationKind.StartupTask;
            }
            catch
            {
                return false;
            }
        }
    }
}
