using FilesBackup.Services;

namespace FilesBackup
{
    internal static class Program
    {
        // 以前の版と混在しても呼び出せるよう、今の名前と以前の版の名前の両方を使う（AppInstance を参照）
        private static readonly string[] PipeNames = AppInstance.PipeNames(System.Diagnostics.Process.GetCurrentProcess().SessionId);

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

            if (args.Length > 1 && args[1].Equals(AutoRunPolicy.AutoArg, StringComparison.OrdinalIgnoreCase))
                return RunAuto(AutoRunPolicy.ParseScheduleId(args));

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
                mutex = new Mutex(true, AppInstance.MutexName, out createdNew);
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
                        mutex = new Mutex(true, AppInstance.MutexName, out createdNew);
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

                if (!AppInstance.TrySendShow(PipeNames))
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

            AppInstance.Listen(PipeNames, () =>
            {
                // 画面がモーダルのダイアログを表示中でも待たないよう、送るだけにする
                if (_mainForm is { IsHandleCreated: true } form)
                    form.BeginInvoke(new Action(form.ShowWindow));
            });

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
        /// <param name="scheduleId">起動されたスケジュール。null は以前の版が登録したタスクで、有効な設定をすべて実行する</param>
        private static int RunAuto(string? scheduleId)
        {
            // スケジュールの指定が無ければ、実行中のバックアップが全設定を受け持つので飛ばす（以前の版と同じ）。
            // 指定があれば対象が違うことがあるので、終わるのを待ってから実行する
            using var runLock = scheduleId == null
                ? RunLock.TryAcquire()
                : AutoRunPolicy.WaitForRunLock(AutoRunPolicy.RunLockWait, TimeSpan.FromSeconds(5));
            if (!runLock.Acquired)
            {
                Logger.Warn("自動バックアップをスキップしました（別のバックアップが実行中です）");
                if (scheduleId == null) return 0;

                // 飛ばすと次の予定（毎月なら1か月先）まで実行されないので、終了コード 1 で再試行させ、知らせる
                string message = L.T("別のバックアップが終わらないため、開始できませんでした");
                AutoRunPolicy.TryRecordFailure(new TimeoutException(message), DateTime.Now, scheduleId);
                NotifyAutoRun(L.T("自動バックアップに失敗しました"), message, ToolTipIcon.Error);
                return 1;
            }

            int exitCode = 0;
            string title;
            string text;
            ToolTipIcon icon;

            try
            {
                Logger.Info("=== 自動バックアップ開始 ===");

                // 待っている間に設定が変わることがあるので、ロックを取ってから読む
                var tasks = ConfigStore.LoadTasks();
                var target = ScheduleTargets.Resolve(scheduleId, scheduleId == null ? null : ConfigStore.LoadSchedule(), tasks);
                if (target.Status == ScheduleTargets.Status.Disabled)
                {
                    Logger.Warn($"無効なスケジュールのため実行しませんでした: {scheduleId}");
                    return 0;
                }
                if (target.Status != ScheduleTargets.Status.Ok)
                    return ReportUnusableSchedule(scheduleId!, target.Status);
                if (target.MissingTasks > 0)
                    Logger.Warn($"スケジュールの対象のうち {target.MissingTasks} 件は、もう設定に無いため除きました: {target.Scope!.Name}");

                var manager = new BackupManager
                {
                    Tasks = tasks,
                    Options = ConfigStore.LoadOptions(),

                    // スリープ復帰直後や NAS の起動待ちで、ネットワークの共有にすぐつながらないことがあるので少し待つ
                    NetworkWait = TimeSpan.FromMinutes(10),

                    // 暗号化アーカイブ（間隔が来たときだけ作る）
                    Archive = ConfigStore.LoadArchive(),
                };
                manager.ApplyIgnore(ConfigStore.LoadIgnore());

                using var cts = new CancellationTokenSource();
                using var statusReporter = new BackupStatusReporter("auto", tasks.Count, cts);
                var result = manager.ExecuteAllWithResult(ct: cts.Token, progress: statusReporter, trigger: "auto", scope: target.Scope);
                int postponed = result.TaskResults.Count(t => t.Status == "延期");
                int failed = result.TaskResults.Count(t => AlertService.IsFailedStatus(t.Status) && t.Status != "延期");

                if (result.Cancelled)
                {
                    Logger.Warn("ユーザーからの要求により自動バックアップを中止しました");
                    title = L.T("バックアップを中止しました");
                    text = L.F("コピー: {0}件, スキップ: {1}件", result.FilesCopied, result.FilesSkipped);
                    if (result.Errors > 0) text += L.F(", エラー: {0}件", result.Errors);
                    icon = ToolTipIcon.Info;
                }
                else
                {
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
                AutoRunPolicy.TryRecordFailure(ex, DateTime.Now, scheduleId);
            }

            NotifyAutoRun(title, text, icon);
            return exitCode;
        }

        /// <summary>自動実行の結果を通知する。失敗・しばらく成功していないときは、内容をそちらにする（メールの設定があれば送る）</summary>
        private static void NotifyAutoRun(string title, string text, ToolTipIcon icon)
        {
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

            ShowAutoRunNotice(title, text, icon);
        }

        /// <summary>
        /// 登録済みのタスクのスケジュールが設定に無い・対象の設定が残っていないときは、何もバックアップされない。
        /// 気づけるよう、失敗として履歴に残して知らせる。やり直しても結果は同じなので、終了コードは 0（再試行させない）
        /// </summary>
        private static int ReportUnusableSchedule(string scheduleId, ScheduleTargets.Status status)
        {
            string message = status == ScheduleTargets.Status.NoTargets
                ? L.T("スケジュールの対象の設定が、すべて削除されています。「スケジュール」で対象を選び直して保存してください。")
                : L.T("起動されたスケジュールが設定にありません。「スケジュール」で内容を確認して、保存し直してください。");
            Logger.Error($"自動バックアップを実行できませんでした（スケジュール: {scheduleId}）: {message}");
            AutoRunPolicy.TryRecordFailure(new InvalidOperationException(message), DateTime.Now, scheduleId);
            NotifyAutoRun(L.T("自動バックアップに失敗しました"), message, ToolTipIcon.Error);
            return 0;
        }

        private static void ShowAutoRunNotice(string title, string text, ToolTipIcon icon)
        {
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
        }
    }
}
