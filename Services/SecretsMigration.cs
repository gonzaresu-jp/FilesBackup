using System.Security.Cryptography;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>
    /// 管理者運用モードの切り替えで設定ファイルを別の保存先へコピーしたあと、
    /// 設定に含まれる DPAPI の暗号化パスワードを、切り替え後のスコープで暗号化し直す。
    /// 通常は CurrentUser（作ったユーザーだけが復号できる）、管理者運用モードは LocalMachine（この PC の誰でも復号できる）。
    /// そのままコピーすると、管理者運用モードでは作ったユーザー以外（自動実行のアカウントなど）が復号できず、
    /// 通常モードへ戻したあとは LocalMachine のまま残ってしまう。
    /// </summary>
    public static class SecretsMigration
    {
        /// <summary>
        /// configDir にある alert_config.json・archive_config.json のパスワードを、to のスコープで暗号化し直して保存する。
        /// 復号できなかったパスワード（別のユーザーが作ったなど）は、使えない暗号文を残さず空にして、
        /// 再入力が必要な項目の名前（表示用）を返す。ファイルが無い・パスワードが未設定の項目は何もしない。
        /// </summary>
        public static List<string> ReprotectConfigDir(string configDir, DataProtectionScope to)
        {
            var needReentry = new List<string>();

            string alertPath = Path.Combine(configDir, "alert_config.json");
            var alert = TryRead<AlertConfig>(alertPath);
            if (alert != null)
            {
                var r = Reprotect(alert.SmtpPasswordProtected, to);
                if (r.Lost) needReentry.Add(L.T("通知メールの SMTP パスワード"));
                if (r.Value != alert.SmtpPasswordProtected)
                {
                    alert.SmtpPasswordProtected = r.Value;
                    ConfigStore.Write(alertPath, alert);
                }
            }

            string archivePath = Path.Combine(configDir, "archive_config.json");
            var archive = TryRead<ArchiveConfig>(archivePath);
            if (archive != null)
            {
                var r = Reprotect(archive.PasswordProtected, to);
                if (r.Lost) needReentry.Add(L.T("暗号化アーカイブのパスワード"));
                if (r.Value != archive.PasswordProtected)
                {
                    archive.PasswordProtected = r.Value;
                    ConfigStore.Write(archivePath, archive);
                }
            }

            return needReentry;
        }

        private static (string Value, bool Lost) Reprotect(string protectedText, DataProtectionScope to)
        {
            if (string.IsNullOrEmpty(protectedText)) return (protectedText ?? "", false);
            if (!Secrets.TryUnprotect(protectedText, out var plain)) return ("", true);
            return (Secrets.Protect(plain, to), false);
        }

        // 読めない（壊れた）設定ファイルは、アプリも読めず使えないので、移行の対象にしない
        private static T? TryRead<T>(string path) where T : class
        {
            try { return ConfigStore.Read<T>(path); }
            catch (Exception ex)
            {
                Logger.Error(L.F("設定を読み込めませんでした（パスワードの移行をスキップします）: {0}", path), ex);
                return null;
            }
        }
    }
}
