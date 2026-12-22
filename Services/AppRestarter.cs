using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FilesBackup.Services
{
    /// <summary>デスクトップのシェル（Explorer）を動かしているユーザーと権限</summary>
    public sealed record ShellIdentity(string? UserSid, bool IsElevated);

    /// <summary>再起動の結果（どの方法で起動したか）</summary>
    public enum RestartMethod
    {
        /// <summary>UAC の確認を経て管理者として起動した</summary>
        Elevated,

        /// <summary>自分と同じ権限で直接起動した</summary>
        Direct,

        /// <summary>シェル経由で標準権限に戻して起動した</summary>
        ViaShell,

        /// <summary>標準権限に戻せなかったため、直接起動した（管理者のまま）</summary>
        FallbackDirect,
    }

    /// <summary>再起動で使う Windows の機能（テストで差し替える）</summary>
    public interface IRestartPlatform
    {
        /// <summary>このプロセスが管理者として動いているか</summary>
        bool IsElevated { get; }

        /// <summary>このプロセスのユーザーの SID</summary>
        string? CurrentUserSid { get; }

        /// <summary>保存先を環境変数で差し替えて動かしているか</summary>
        bool IsDataDirOverridden { get; }

        /// <summary>シェルのユーザーと権限。シェルが動いていない・調べられないときは例外</summary>
        ShellIdentity GetShellIdentity();

        /// <summary>シェルに起動を依頼する。依頼が終わると完了し、依頼できなければ例外で終わる（起動できたかは分からない）</summary>
        Task LaunchViaShellAsync(string path, string arguments, string workingDirectory);

        /// <summary>このプロセスから起動する。runAs なら管理者として（UAC の確認が出る）</summary>
        void Launch(string path, string arguments, bool runAs);
    }

    /// <summary>
    /// アプリ自身の再起動。
    /// 管理者として動いているプロセスから普通に起動した子プロセスは、昇格したトークンを引き継いで管理者のままになる。
    /// 標準権限に戻すときは、標準権限で動いているシェル（Explorer）に起動を依頼する。
    /// 依頼できない・起動を確認できないときは、理由をログに残して従来どおり直接起動する。
    /// </summary>
    public static class AppRestarter
    {
        /// <summary>アプリ自身による再起動（管理者として再起動・保存先の切り替え）で起動されたことを示す引数</summary>
        public const string RestartArg = "--restart";

        /// <summary>シェル経由で起動した子プロセスが、起動したことを元のプロセスに知らせるための引数（後ろに識別子が付く）</summary>
        public const string AckArgPrefix = "--restart-ack=";

        /// <summary>シェルへの依頼と、子プロセスの起動の確認を待つ時間の合計</summary>
        internal static readonly TimeSpan DefaultShellTimeout = TimeSpan.FromSeconds(15);

        /// <summary>
        /// 再起動用の引数。渡すのは再起動の目印だけで、今の引数（--tray など）は引き継がない
        /// （利用者の操作による再起動なので、ウィンドウを表示して起動する）
        /// </summary>
        internal static string BuildArguments(string? ackId = null) =>
            ackId == null ? RestartArg : $"{RestartArg} {AckArgPrefix}{ackId}";

        /// <summary>
        /// 新しいプロセスを起動する。成功したら、呼び出し元はすぐに終了すること。
        /// 直接の起動に失敗した場合（UAC の確認で「いいえ」が選ばれた場合を含む）は例外になる
        /// </summary>
        public static RestartMethod Restart(IRestartPlatform platform, string path, bool elevated, TimeSpan? shellTimeout = null)
        {
            if (elevated)
            {
                platform.Launch(path, BuildArguments(), runAs: true);
                return RestartMethod.Elevated;
            }

            if (!platform.IsElevated)
            {
                platform.Launch(path, BuildArguments(), runAs: false);
                return RestartMethod.Direct;
            }

            string? reason;
            try
            {
                reason = ReasonShellUnusable(platform)
                         ?? TryLaunchViaShell(platform, path, shellTimeout ?? DefaultShellTimeout);
            }
            catch (Exception ex)
            {
                reason = $"{ex.GetType().Name}: {ex.Message}";
            }

            if (reason == null) return RestartMethod.ViaShell;

            Logger.Warn($"標準権限での再起動ができないため、管理者のまま再起動します（{reason}）");
            platform.Launch(path, BuildArguments(), runAs: false);
            return RestartMethod.FallbackDirect;
        }

        /// <summary>シェル経由の起動では標準権限の自分に戻れない理由（戻れるなら null）</summary>
        internal static string? ReasonShellUnusable(IRestartPlatform platform)
        {
            // シェルから起動したプロセスには、このプロセスの環境変数が渡らない。差し替えた保存先ではなく実際の設定を開いてしまう
            if (platform.IsDataDirOverridden) return "保存先を環境変数で差し替えています";

            var shell = platform.GetShellIdentity();

            // UAC が無効、または組み込みの Administrator でサインインしている
            if (shell.IsElevated) return "シェルも管理者として動いています";

            // 標準ユーザーの画面で、別の管理者アカウントを使って昇格している。
            // 実行エイリアスや設定の保存先はユーザーごとなので、別のユーザーとして起動し直さない
            if (shell.UserSid == null || !string.Equals(shell.UserSid, platform.CurrentUserSid, StringComparison.OrdinalIgnoreCase))
                return "シェルのユーザーが、このアプリを実行しているユーザーと違います";

            return null;
        }

        /// <summary>シェルに起動を依頼し、子プロセスが起動するまで待つ。失敗したら理由を返す（成功なら null）</summary>
        private static string? TryLaunchViaShell(IRestartPlatform platform, string path, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            using var ack = new RestartAck();

            var launch = platform.LaunchViaShellAsync(path, BuildArguments(ack.Id), Path.GetDirectoryName(path) ?? "");
            string? reason = null;
            try
            {
                if (!launch.Wait(timeout)) reason = "シェルが応答しません";
            }
            catch (AggregateException ex)
            {
                var inner = ex.GetBaseException();
                reason = $"シェルに起動を依頼できません: {inner.Message}";
            }

            // シェルの ShellExecute は起動の失敗を返さないので、子プロセスからの合図で確かめる。
            // 依頼がエラーや時間切れになっていても、起動はできていることがあるので最後に確認する
            var remaining = reason == null ? timeout - watch.Elapsed : TimeSpan.Zero;
            if (ack.Wait(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero)) return null;

            return reason ?? "シェル経由での起動を確認できません";
        }
    }

    /// <summary>
    /// シェル経由で起動した子プロセスが動き始めたことを、元のプロセスに知らせる名前付きイベント。
    /// 元のプロセスが待つのをやめるとイベントは消えるので、遅れて起動した子プロセスは自分が不要になったと分かる
    /// （直接起動した方と二重に起動しない）。
    /// </summary>
    public sealed class RestartAck : IDisposable
    {
        private const EventWaitHandleRights ChildRights = EventWaitHandleRights.Synchronize | EventWaitHandleRights.Modify;

        private readonly EventWaitHandle _event;

        /// <summary>子プロセスに引数で渡す識別子</summary>
        public string Id { get; } = Guid.NewGuid().ToString("N");

        public RestartAck()
        {
            // 既定のセキュリティでは、管理者のプロセスが作ったイベントを標準権限の子プロセスが開けない
            using var identity = WindowsIdentity.GetCurrent();
            var security = new EventWaitHandleSecurity();
            security.AddAccessRule(new EventWaitHandleAccessRule(
                identity.User ?? throw new InvalidOperationException("ユーザーの SID を取得できません"),
                ChildRights, AccessControlType.Allow));
            _event = EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, NameFor(Id), out _, security);
        }

        // 起動元と子プロセスは同じセッションで動く
        private static string NameFor(string id) => $@"Local\FilesBackupRestartAck_{id}";

        public bool Wait(TimeSpan timeout) => _event.WaitOne(timeout);

        public void Dispose() => _event.Dispose();

        /// <summary>
        /// 子プロセスが起動直後に呼ぶ。続けて起動してよければ true。
        /// 合図を求められているのに元のプロセスが待っていなければ false（元のプロセスが別の方法で起動しているので、終了する）
        /// </summary>
        public static bool SignalFromArgs(IEnumerable<string> args)
        {
            string? arg = args.FirstOrDefault(a => a.StartsWith(AppRestarter.AckArgPrefix, StringComparison.OrdinalIgnoreCase));
            if (arg == null) return true;

            // 引数で任意の名前のイベントを操作できないよう、識別子の形を確かめる
            if (!Guid.TryParseExact(arg[AppRestarter.AckArgPrefix.Length..], "N", out var id)) return false;

            try
            {
                if (!EventWaitHandleAcl.TryOpenExisting(NameFor(id.ToString("N")), ChildRights, out var handle)) return false;
                using (handle) return handle.Set();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return false;   // 合図できなければ、元のプロセスは直接起動に切り替える
            }
        }
    }
}
