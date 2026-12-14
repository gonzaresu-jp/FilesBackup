using System.Security.AccessControl;
using System.Security.Principal;

namespace FilesBackup.Services
{
    /// <summary>
    /// 権限の違うプロセスの間でも使える名前付きミューテックス。
    /// 既定のセキュリティで作ると、最高特権で動く自動実行が作ったミューテックスを標準権限の画面が開けず、
    /// 排他が効かなくなる。そこで、サインインしているユーザーなら待機・解放できるようにして作る。
    /// </summary>
    public static class SharedMutex
    {
        /// <summary>名前付きミューテックスを開く（無ければ作る）。開けなければ UnauthorizedAccessException</summary>
        public static Mutex Open(string name)
        {
            try
            {
                var security = new MutexSecurity();
                var users = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
                var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                security.AddAccessRule(new MutexAccessRule(users, MutexRights.Synchronize | MutexRights.Modify, AccessControlType.Allow));
                security.AddAccessRule(new MutexAccessRule(admins, MutexRights.FullControl, AccessControlType.Allow));
                security.AddAccessRule(new MutexAccessRule(system, MutexRights.FullControl, AccessControlType.Allow));
                return MutexAcl.Create(false, name, out _, security);
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch
            {
                // セキュリティを指定できない環境では、既定のセキュリティで作る
                return new Mutex(false, name);
            }
        }
    }
}
