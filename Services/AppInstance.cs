using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace FilesBackup.Services
{
    /// <summary>
    /// 画面のアプリをセッションごとに1つにするための名前と、起動済みのアプリに「ウィンドウを表示して」と伝える名前付きパイプ。
    /// 更新の途中で以前の版と混在しても呼び出せるよう、パイプは今の名前と以前の版の名前の両方で待ち受け、両方へ送信を試みる。
    /// </summary>
    public static class AppInstance
    {
        /// <summary>ウィンドウを1つにするミューテックス（セッションごと）。以前の版と共通なので変えないこと</summary>
        public const string MutexName = "FilesBackupSingletonMutex";

        /// <summary>3.0.0 以前の版のパイプの名前（PC 全体で1つ）</summary>
        public const string LegacyPipeName = "FilesBackupPipe";

        private const string ShowCommand = "SHOW";
        private static readonly TimeSpan PipeReadTimeout = TimeSpan.FromSeconds(2);

        /// <summary>
        /// 使うパイプの名前（先に試す順）。名前付きパイプはセッションをまたいで共有されるので、今の名前はセッションごとにする
        /// （別のユーザーが同時に起動しても、パイプを作れずに失敗し続けないように）
        /// </summary>
        public static string[] PipeNames(int sessionId) => new[] { $"{LegacyPipeName}_{sessionId}", LegacyPipeName };

        /// <summary>起動済みのアプリに、ウィンドウを表示するよう伝える。名前を順に試し、どれか1つに送れたら true</summary>
        public static bool TrySendShow(IEnumerable<string> pipeNames, int timeoutMs = 1000)
        {
            foreach (string name in pipeNames)
            {
                try
                {
                    // 以前の版の名前は PC 全体で共有なので、相手が別のプロセスでもこちらの権限を使えないようにしておく
                    using var client = new NamedPipeClientStream(".", name, PipeDirection.Out,
                        PipeOptions.None, TokenImpersonationLevel.Identification);
                    client.Connect(timeoutMs);
                    using var writer = new StreamWriter(client) { AutoFlush = true };
                    writer.WriteLine(ShowCommand);
                    return true;
                }
                catch
                {
                    // この名前では待ち受けていない（版が違う・別のユーザーのもの）。次の名前を試す
                }
            }
            return false;
        }

        /// <summary>
        /// 2つ目の起動から「ウィンドウを表示して」を受け取る（名前ごとに別のスレッドで待つ）。
        /// 以前の版の名前は別のユーザーのアプリが使っていて作れないことがあるが、今の名前の待ち受けには影響しない
        /// </summary>
        public static void Listen(IEnumerable<string> pipeNames, Action onShow)
        {
            foreach (string name in pipeNames)
                new Thread(() => ServerLoop(name, onShow)) { IsBackground = true }.Start();
        }

        /// <summary>接続できるのは同じユーザーのみ。受け付けるのは短い "SHOW" だけで、それ以外は読み捨てる</summary>
        private static void ServerLoop(string pipeName, Action onShow)
        {
            int failures = 0;
            while (true)
            {
                try
                {
                    using var server = CreateServer(pipeName);
                    server.WaitForConnection();
                    failures = 0;

                    // 長い入力でメモリを使われないよう、先頭の数文字だけ読む。送ってこない接続で待ち続けないよう、時間を区切る
                    var buffer = new byte[16];
                    int read = 0;
                    using (var cts = new CancellationTokenSource(PipeReadTimeout))
                    {
                        try
                        {
                            while (read < buffer.Length)
                            {
                                int n = server.ReadAsync(buffer.AsMemory(read), cts.Token).AsTask().GetAwaiter().GetResult();
                                if (n == 0) break;
                                read += n;
                                if (Array.IndexOf(buffer, (byte)'\n', 0, read) >= 0) break;
                            }
                        }
                        catch (OperationCanceledException) { }
                    }
                    string command = Encoding.UTF8.GetString(buffer, 0, read).Trim().TrimStart('\uFEFF');

                    if (command == ShowCommand) onShow();
                }
                catch
                {
                    // 1回の失敗でサーバーを止めない（次の接続を待つ）。続けて失敗する場合は間隔を広げる
                    failures++;
                    Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(30_000, 500 * (1 << Math.Min(failures - 1, 6)))));
                }
            }
        }

        private static NamedPipeServerStream CreateServer(string pipeName)
        {
            try
            {
                var security = new PipeSecurity();
                var user = WindowsIdentity.GetCurrent().User;
                if (user != null)
                {
                    security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
                    return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                }
            }
            catch { }

            return new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
    }
}
