using System.Security.Cryptography;
using System.Text;

namespace FilesBackup.Services
{
    /// <summary>
    /// パスワードを Windows の DPAPI で暗号化して保存する。
    /// 通常はユーザーごと（同じユーザーでしか復号できない）。管理者運用モードでは、自動実行と画面で
    /// ユーザーが違うことがあるので PC ごとにする（設定ファイル自体は管理者だけが書き込める）。
    /// </summary>
    public static class Secrets
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FilesBackup.Secrets.v1");

        private static DataProtectionScope Scope =>
            AppPaths.IsMachineMode ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser;

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, Scope);
            return Convert.ToBase64String(data);
        }

        /// <summary>復号する。復号できなければ（別のユーザー・別の PC で作られたなど）空文字</summary>
        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText)) return "";
            try
            {
                byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, Scope);
                return Encoding.UTF8.GetString(data);
            }
            catch
            {
                return "";
            }
        }
    }
}
