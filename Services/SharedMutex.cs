using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace FilesBackup.Services
{
    /// <summary>
    /// 権限の違うプロセスの間でも使える名前付きミューテックス。
    /// 既定のセキュリティで作ると、最高特権で動く自動実行が作ったミューテックスを標準権限の画面が開けず、
    /// 排他が効かなくなる。そこで、サインインしているユーザーなら待機・解放できるようにして作る。
    /// </summary>
    public static class SharedMutex
    {
        // 既にあるミューテックスを開くときに求める権限（作るときに、サインインしているユーザーへ許可している範囲）
        private const MutexRights OpenRights = MutexRights.Synchronize | MutexRights.Modify;

        /// <summary>名前付きミューテックスを開く（無ければ作る）。開けなければ UnauthorizedAccessException</summary>
        public static Mutex Open(string name)
        {
            // MutexAcl.Create は既にあるミューテックスを全権限で開こうとするため、標準権限では必ず拒否される。
            // 先に、許可している権限だけで開く
            for (int attempt = 0; ; attempt++)
            {
                if (MutexAcl.TryOpenExisting(name, OpenRights, out var existing))
                    return existing;

                try
                {
                    return MutexAcl.Create(false, name, out _, CreateSecurity());
                }
                catch (UnauthorizedAccessException) when (attempt < 2)
                {
                    // 開こうとした直後に、別のプロセスが作った。もう一度開く
                }
                catch (UnauthorizedAccessException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not WaitHandleCannotBeOpenedException)
                {
                    // セキュリティを指定できない環境では、既定のセキュリティで作る
                    return new Mutex(false, name);
                }
            }
        }

        private static MutexSecurity CreateSecurity()
        {
            var security = new MutexSecurity();
            var users = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            security.AddAccessRule(new MutexAccessRule(users, OpenRights, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(admins, MutexRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(system, MutexRights.FullControl, AccessControlType.Allow));
            return security;
        }

        /// <summary>
        /// 同じデータフォルダ（設定・履歴）を使うプロセスで共有するロックの名前。
        /// 管理者運用モードでは、別のセッション（ユーザーの切り替え・リモート デスクトップ）のプロセスとも共有するよう Global にする。
        /// データフォルダが違えば（ユーザーごとの設定）別のロックになり、互いに待たない
        /// </summary>
        public static string ScopedName(string baseName)
        {
            try
            {
                string dir = Path.GetFullPath(AppPaths.DataDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .ToUpperInvariant();
                string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dir)))[..16];
                return $@"Global\{baseName}_{hash}";
            }
            catch
            {
                return baseName;   // データフォルダを決められない場合は、セッション内のロックにする
            }
        }
    }
}
