using System.Diagnostics.CodeAnalysis;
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

        // 以前の版が作ったミューテックスを開いてから許可を足すまでを短くするため、先に調べておく
        private static readonly SecurityIdentifier? CurrentUser = GetCurrentUser();

        private static SecurityIdentifier? GetCurrentUser()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return identity.User;
            }
            catch { return null; }
        }

        /// <summary>
        /// 名前付きミューテックスを開く（無ければ作る）。開けなければ UnauthorizedAccessException。
        /// legacy は、以前の版と共有する名前のとき true（以前の版からも開けるアクセス許可で作る）
        /// </summary>
        public static Mutex Open(string name, bool legacy = false)
        {
            // MutexAcl.Create は既にあるミューテックスを全権限で開こうとするため、標準権限では必ず拒否される。
            // 先に、許可している権限だけで開く
            for (int attempt = 0; ; attempt++)
            {
                if (TryOpenExisting(name, legacy, out var existing))
                    return existing;

                try
                {
                    var mutex = MutexAcl.Create(false, name, out bool createdNew, CreateSecurity(legacy));
                    // 管理者権限では、直前に別のプロセスが作ったものを全権限で開けてしまうことがある
                    if (legacy && !createdNew) AllowCurrentUser(mutex);
                    return mutex;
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

        private static bool TryOpenExisting(string name, bool legacy, [NotNullWhen(true)] out Mutex? mutex)
        {
            if (legacy)
            {
                try
                {
                    if (!MutexAcl.TryOpenExisting(name, OpenRights | MutexRights.ReadPermissions | MutexRights.ChangePermissions, out mutex))
                        return false;
                    AllowCurrentUser(mutex);
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    // 許可を変えられない（昇格した以前の版や、別のユーザーが作った）。待機・解放の権限だけで開く
                }
            }
            return MutexAcl.TryOpenExisting(name, OpenRights, out mutex);
        }

        /// <summary>
        /// 以前の版が作ったミューテックスに、同じユーザーの全権限を足す。
        /// 以前の版が作ったままの許可では、こちらが開いている間に以前の版がハンドルを閉じて開き直すと拒否され、
        /// 履歴をロック無しで書いてしまう。別のユーザーに付いている許可を消さないよう、置き換えずに足すだけにする。
        /// 付けられなくても、このロック自体は使えるので続ける。
        /// 開いてから許可を足すまでのごく短い間に以前の版が閉じて開き直すと、その間は拒否される（開くのと許可を足すのを一度に行う方法は無い）
        /// </summary>
        private static void AllowCurrentUser(Mutex mutex)
        {
            if (CurrentUser is not { } user) return;
            try
            {
                var security = mutex.GetAccessControl();
                bool allowed = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                    .Cast<MutexAccessRule>()
                    .Any(r => r.AccessControlType == AccessControlType.Allow && user.Equals(r.IdentityReference) &&
                              (r.MutexRights & MutexRights.FullControl) == MutexRights.FullControl);
                if (allowed) return;

                security.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
                mutex.SetAccessControl(security);
            }
            catch { }
        }

        private static MutexSecurity CreateSecurity(bool legacy)
        {
            var security = new MutexSecurity();
            var users = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            security.AddAccessRule(new MutexAccessRule(users, OpenRights, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(admins, MutexRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new MutexAccessRule(system, MutexRights.FullControl, AccessControlType.Allow));

            // 以前の版は、既にあるミューテックスを全権限で開こうとする。履歴のロックは開けないとロック無しで続行してしまうので、
            // 以前の版と共有する名前では、同じユーザーに全権限を許可して、標準権限の以前の版も待てるようにする
            // （以前の版が先に作っていた場合は AllowCurrentUser で足す）。
            // 新しい版が開いていない間に、標準権限の以前の版が2つ以上重なった場合は、以前の版どうしの制限で排他にならない
            if (legacy && CurrentUser is { } user)
                security.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
            return security;
        }

        /// <summary>
        /// ロックの名前。今の名前（<see cref="ScopedName"/>）と、3.0.0 以前の版が使う名前（baseName そのもの。セッション内）の組。
        /// baseName は以前の版と共通なので変えないこと
        /// </summary>
        public static LockNames NamesFor(string baseName) =>
            NamesFor(baseName, ScopedName(baseName), AppPaths.IsOverridden);

        /// <summary>
        /// 保存先を差し替えて動かしているとき（テスト・画面写真の作成）は、以前の版の名前を使わない
        /// （以前の版の名前はデータフォルダを区別しないので、同じ PC で動いている本物のアプリのバックアップを止めてしまう）
        /// </summary>
        internal static LockNames NamesFor(string baseName, string scopedName, bool overridden) =>
            scopedName == baseName
                ? new(baseName, null, CurrentIsLegacy: true)   // データフォルダを決められず、以前の版と同じ名前になった
                : new(scopedName, overridden ? null : baseName);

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
