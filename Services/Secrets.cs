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

        public static string Protect(string plain) => Protect(plain, Scope);

        /// <summary>スコープを指定して暗号化する（管理者運用モードの切り替えで、切り替え後のスコープに作り直すために使う）</summary>
        public static string Protect(string plain, DataProtectionScope scope)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, scope);
            return Convert.ToBase64String(data);
        }

        /// <summary>復号する。復号できなければ（別のユーザー・別の PC で作られたなど）空文字</summary>
        public static string Unprotect(string protectedText) =>
            TryUnprotect(protectedText, out var plain) ? plain : "";

        /// <summary>
        /// 復号する。復号できなければ false。空の入力は「パスワード無し」として true（空文字）を返す。
        /// DPAPI は暗号化したときのスコープを暗号文に記録しているので、復号時のスコープの指定は結果に影響しない
        /// （CurrentUser の暗号文は作ったユーザーだけ、LocalMachine の暗号文はこの PC の誰でも復号できる）
        /// </summary>
        public static bool TryUnprotect(string protectedText, out string plain)
        {
            plain = "";
            if (string.IsNullOrEmpty(protectedText)) return true;
            try
            {
                byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, Scope);
                plain = Encoding.UTF8.GetString(data);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
