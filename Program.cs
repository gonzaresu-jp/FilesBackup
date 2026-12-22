using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using FilesBackup.Services;

namespace FilesBackup
{
    internal static class Program
    {
        private const string MutexName = "FilesBackupSingletonMutex";
        // 名前付きパイプはセッションをまたいで共有される。ウィンドウを1つにするミューテックスはセッションごとなので、
        // パイプもセッションごとの名前にする（別のユーザーが同時に起動しても、パイプを作れずに失敗し続けないように）
        private static readonly string PipeName = $"FilesBackupPipe_{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        private static readonly TimeSpan PipeReadTimeout = TimeSpan.FromSeconds(2);
        private const string ShowCommand = "SHOW";

        /// <summary>README 用の画面写真を保存して終了する（--screenshots フォルダ）</summary>
        private const string ScreenshotsArg = "--screenshots";

        [STAThread]
        static int Main()
        {
            string[] args = Environment.GetCommandLineArgs();

            // 標準権限に戻すためにシェル経由で起動された場合は、元のプロセスに起動できたことを知らせる。
            // 元のプロセスが待つのをやめていれば、別の方法で起動し直しているので、二重に起動しないよう終了する
            if (!RestartAck.SignalFromArgs(args)) return 0;

            // Microsoft Store 版の初回起動では、以前の版の設定・履歴を引き継ぐ
            AppPaths.MigrateFromDesktopVersion();

            // 表示する言語（日本語 / English）を決める
            L.Init(ConfigStore.LoadAppSettings().Language);

            // 旧バージョンの保存先（exe と同じフォルダの Config）から設定を移行する
            AppPaths.MigrateLegacyConfig();

            // 旧バージョンで肥大化した履歴ファイルを整理する（起動のたびに数百MBを読み込まないように）
            if (Logger.CompactHistoryIfLarge())
                MemoryTrimmer.Trim();   // 大きなファイルを読み込んだ分のメモリを返す

            if (args.Length > 1 && args[1].Equals("auto", StringComparison.OrdinalIgnoreCase))
                return RunAuto();

            if (args.Length > 2 && args[1].Equals(MakeIconArg, StringComparison.OrdinalIgnoreCase))
            {
                UI.Theme.SaveIconFile(args[2]);
                return 0;
            }

            if (args.Length > 2 && args[1].Equals(MakeStoreImagesArg, StringComparison.OrdinalIgnoreCase))
            {
                UI.Theme.SaveStoreImages(args[2]);
                return 0;
            }

            if (args.Length > 2 && args[1].Equals(ScreenshotsArg, StringComparison.OrdinalIgnoreCase))
            {
                ApplicationConfiguration.Initialize();
                Application.Run(new Form1(screenshotDir: args[2]));
                return 0;
            }

            bool createdNew;
            bool elevatedOtherRunning = false;
            bool restarting = args.Contains(AppRestarter.RestartArg, StringComparer.OrdinalIgnoreCase);
            Mutex? mutex = null;
            try
            {
                mutex = new Mutex(true, MutexName, out createdNew);
            }
            catch (UnauthorizedAccessException)
            {
                // 管理者権限で動いているインスタンスが作成したミューテックスは、標準権限からは開けない
                createdNew = false;
                elevatedOtherRunning = true;
            }

            // 管理者として動いているアプリから標準権限で再起動した場合（管理者運用モードの切り替えなど）は、
            // 元のプロセスが終わってミューテックスが消えるまで待ってから作り直す
            if (elevatedOtherRunning && restarting)
            {
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(300);
                    try
                    {
                        mutex = new Mutex(true, MutexName, out createdNew);
                        elevatedOtherRunning = false;
                        break;
                    }
                    catch (UnauthorizedAccessException) { }
                }
            }
            using var mutexGuard = mutex;

            // アプリ自身が再起動した場合は、元のプロセスが終了するのを待ってから起動する
            if (!createdNew && !elevatedOtherRunning && mutex != null && restarting)
            {
                try { createdNew = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
                catch (AbandonedMutexException) { createdNew = true; }
            }

            // サインイン時の自動起動（Store 版は StartupTask で起動される。引数は渡せない）
            bool startInTray = args.Contains(StartupRegistration.TrayArg, StringComparer.OrdinalIgnoreCase) ||
                               PackageInfo.LaunchedByStartupTask();

            if (!createdNew)
            {
                // サインイン時の自動起動で、すでに起動していれば何もしない
                if (startInTray) return 0;

                try
                {
                    using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                    client.Connect(1000);
                    using var writer = new StreamWriter(client) { AutoFlush = true };
                    writer.WriteLine(ShowCommand);
                }
                catch
                {
                    string message = elevatedOtherRunning
                        ? L.T("既に管理者権限で起動しています。タスクトレイのアイコンから開いてください。")
                        : L.T("既に実行されていますが、ウィンドウの呼び出しに失敗しました。");
                    MessageBox.Show(message, "FilesBackup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }

            if (restarting)
                Logger.Info($"アプリを再起動しました（権限: {(ShadowCopySet.IsElevated ? "管理者" : "標準")}）");

            var pipeThread = new Thread(PipeServerLoop) { IsBackground = true };
            pipeThread.Start();

            ApplicationConfiguration.Initialize();
            _mainForm = new Form1(startInTray: startInTray);
            Application.Run(_mainForm);
            return 0;
        }

        /// <summary>exe 用のアイコンファイルを書き出して終了する（--make-icon 保存先.ico）</summary>
        private const string MakeIconArg = "--make-icon";

        /// <summary>Microsoft Store のパッケージ用の画像を書き出して終了する（--make-store-images 保存先フォルダ）</summary>
        private const string MakeStoreImagesArg = "--make-store-images";

        private static volatile Form1? _mainForm;

        /// <summary>
        /// タスク スケジューラからの自動実行。
        /// 利用者が不在でも止まらないよう、メッセージボックスは出さず通知とログだけにする。
        /// 失敗時は終了コード 1 を返し、タスク スケジューラの再試行に任せる。
        /// </summary>
        private static int RunAuto()
        {
            using var runLock = RunLock.TryAcquire();
            if (!runLock.Acquired)
            {
                Logger.Warn("自動バックアップをスキップしました（別のバックアップが実行中です）");
                return 0;
            }

            int exitCode = 0;
            string title;
            string text;
            ToolTipIcon icon;

            try
            {
                Logger.Info("=== 自動バックアップ開始 ===");

                var manager = new BackupManager
                {
                    Tasks = ConfigStore.LoadTasks(),
                    Options = ConfigStore.LoadOptions(),

                    // スリープ復帰直後や NAS の起動待ちで、ネットワークの共有にすぐつながらないことがあるので少し待つ
                    NetworkWait = TimeSpan.FromMinutes(10),

                    // 暗号化アーカイブ（間隔が来たときだけ作る）
                    Archive = ConfigStore.LoadArchive(),
                };
                manager.ApplyIgnore(ConfigStore.LoadIgnore());

                var result = manager.ExecuteAllWithResult(trigger: "auto");
                int postponed = result.TaskResults.Count(t => t.Status == "延期");
                int failed = result.TaskResults.Count(t => AlertService.IsFailedStatus(t.Status) && t.Status != "延期");

                title = L.T("バックアップ完了");
                text = L.F("コピー: {0}件, スキップ: {1}件", result.FilesCopied, result.FilesSkipped);
                if (result.FilesDeleted > 0) text += L.F(", 削除: {0}件", result.FilesDeleted);
                if (result.Errors > 0) text += L.F(", エラー: {0}件", result.Errors);
                icon = result.Errors > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info;

                if (postponed > 0)
                {
                    // 接続できなかった設定がある。終了コード 1 でタスク スケジューラに失敗として残す
                    title = L.T("一部のバックアップを延期しました");
                    text = L.F("接続できない保存先があります（{0}件）。", postponed) + text;
                    icon = ToolTipIcon.Warning;
                }
                else if (failed > 0)
                {
                    title = L.T("バックアップに失敗した設定があります");
                    text = L.F("エラー・容量不足の設定があります（{0}件）。", failed) + text;
                    icon = ToolTipIcon.Warning;
                }

                // 延期・エラー・容量不足があれば終了コード 1。タスク スケジューラに失敗として残し、再試行させる
                exitCode = AutoRunPolicy.ExitCodeFor(result);

                Logger.Info("=== 自動バックアップ終了 ===");
            }
            catch (Exception ex)
            {
                Logger.Error("自動バックアップに失敗しました", ex);
                title = L.T("自動バックアップに失敗しました");
                text = ex.Message;
                icon = ToolTipIcon.Error;
                exitCode = 1;

                // 履歴に残さないと、下の失敗の確認が前回の成功を見て「正常」と判断し、メールも出ない
                AutoRunPolicy.TryRecordFailure(ex, DateTime.Now);
            }

            // 失敗・しばらく成功していないときは、通知の内容をそちらにする（メールの設定があれば送る）
            try
            {
                var notice = AlertService.CheckAndRecord(sendEmail: true);
                if (notice != null)
                {
                    title = notice.Title;
                    text = notice.Body;
                    icon = ToolTipIcon.Warning;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("失敗の通知を確認できませんでした", ex);
            }

            try
            {
                using var appIcon = UI.Theme.CreateAppIcon();
                using var notifyIcon = new NotifyIcon
                {
                    Icon = appIcon,
                    Visible = true,
                    BalloonTipTitle = title,
                    BalloonTipText = text.Length > 250 ? text[..250] : text,
                    BalloonTipIcon = icon,
                };
                notifyIcon.ShowBalloonTip(5000);
                Thread.Sleep(3000);
            }
            catch { }

            return exitCode;
        }

        /// <summary>
        /// 2つ目の起動から「ウィンドウを表示して」を受け取る。
        /// 接続できるのは同じユーザーのみ。受け付けるのは短い "SHOW" だけで、それ以外は読み捨てる。
        /// </summary>
        private static void PipeServerLoop()
        {
            int failures = 0;
            while (true)
            {
                try
                {
                    using var server = CreatePipeServer();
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
                    string command = System.Text.Encoding.UTF8.GetString(buffer, 0, read).Trim().TrimStart('﻿');

                    // 画面がモーダルのダイアログを表示中でも待たないよう、送るだけにする
                    if (command == ShowCommand && _mainForm is { IsHandleCreated: true } form)
                        form.BeginInvoke(new Action(form.ShowWindow));
                }
                catch
                {
                    // 1回の失敗でサーバーを止めない（次の接続を待つ）。続けて失敗する場合は間隔を広げる
                    failures++;
                    Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(30_000, 500 * (1 << Math.Min(failures - 1, 6)))));
                }
            }
        }

        private static NamedPipeServerStream CreatePipeServer()
        {
            try
            {
                var security = new PipeSecurity();
                var user = WindowsIdentity.GetCurrent().User;
                if (user != null)
                {
                    security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
                    return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                }
            }
            catch { }

            return new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }
    }
}
