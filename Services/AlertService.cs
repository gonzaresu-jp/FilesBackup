using System.Net;
using System.Net.Mail;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilesBackup.Models;

namespace FilesBackup.Services
{
    /// <summary>
    /// バックアップが止まっていることに気づけるようにする。
    /// 履歴から「直近の回が失敗した」「しばらく成功していない」を判定し、通知とメールを出す。
    /// 同じ失敗を何度も知らせないよう、知らせた回を alert_state.json に残す。
    /// </summary>
    public static class AlertService
    {
        public enum Level { Ok, Problem }

        /// <param name="LatestRun">知らせる対象の回（通知済みかを、この回の日時で判定する）</param>
        /// <param name="Carried">最新の回ではなく、それより前の回の、まだ解消していない失敗か</param>
        public record Health(Level Level, string Title, string Detail, DateTime? LastSuccess, BackupResult? LatestRun, bool Stale, bool Carried = false);

        public record Notice(string Title, string Body, bool Stale);

        private static readonly string[] FailedStatuses = { "延期", "エラー", "容量不足" };

        /// <summary>設定ごとの状態が、失敗として扱うもの（延期・エラー・容量不足）か</summary>
        public static bool IsFailedStatus(string status) => FailedStatuses.Contains(status);

        /// <summary>その回が失敗か（延期・エラー・容量不足の設定がある。オプションで個別のファイルのエラーも）</summary>
        public static bool IsFailed(BackupResult run, AlertConfig config)
        {
            if (run.Cancelled) return false;
            if (run.TaskResults.Any(t => FailedStatuses.Contains(t.Status))) return true;
            return config.AlertOnFileErrors && run.Errors > 0;
        }

        /// <summary>すべての設定が無効スキップだった回か（実行対象が1件も無かったため成功に数えない）</summary>
        public static bool IsAllDisabledSkip(BackupResult run) =>
            run.Errors == 0 &&
            run.TaskResults.Count > 0 &&
            run.TaskResults.All(t => t.Status == BackupManager.DisabledSkipStatus);

        /// <summary>バックアップを始める前に止まった回か（<see cref="AutoRunPolicy.CreateFailureRecord"/>。どの設定も実行していない）</summary>
        internal static bool IsNotStarted(BackupResult run) =>
            run.TaskResults.Count > 0 &&
            run.TaskResults.All(t => IsFailedStatus(t.Status) && string.IsNullOrEmpty(t.Destination));

        /// <summary>
        /// 後の回 later が、設定ごとの失敗 failure を解消したか。全体実行・スケジュールの実行なら、また失敗していても、
        /// その回の失敗として知らせるので引き継いだとみなす。単体実行の失敗は知らせないので、成功したときだけ解消とする
        /// </summary>
        internal static bool Supersedes(BackupResult later, TaskResult failure, bool countFileErrors) =>
            !later.Cancelled && later.TaskResults.Any(x =>
                SamePath(x.Source, failure.Source) && SamePath(x.Destination, failure.Destination) &&
                x.Status != BackupManager.DisabledSkipStatus &&
                (!later.SingleTask || !IsFailedStatus(x.Status) && !(countFileErrors && x.Errors > 0)));

        /// <summary>
        /// 「しばらく成功していない」とみなす日数。毎週・毎月だけのように、予定の間隔が設定した日数より長いときは、
        /// 予定どおりでも毎日知らせてしまうため、最も頻度の高いスケジュールの間隔まで延ばす
        /// </summary>
        private static int StaleThresholdDays(AlertConfig config, ScheduleConfig? schedule)
        {
            var enabled = schedule == null ? new() : ScheduleEntries.Of(schedule).Where(e => e.Enabled).ToList();
            if (enabled.Count == 0) return config.StaleAfterDays;
            return StaleThresholdDays(config, enabled.Min(e => ScheduleEntries.LongestGapDays(e) ?? 1));   // サインイン時は間隔が決まらないので延ばさない
        }

        private static int StaleThresholdDays(AlertConfig config, int gapDays) =>
            gapDays <= 1 ? config.StaleAfterDays : Math.Max(config.StaleAfterDays, gapDays + 1);

        /// <summary>保存済みのスケジュールとバックアップ設定も使って判定する</summary>
        public static Health EvaluateSaved(IReadOnlyList<BackupResult> history, AlertConfig config, DateTime now)
        {
            ScheduleConfig? schedule = null;
            List<BackupTask>? tasks = null;
            try
            {
                schedule = ConfigStore.LoadSchedule();
                tasks = ConfigStore.LoadTasks();
            }
            catch (Exception ex)
            {
                // 設定を読めなくても、履歴だけで判定する
                Logger.Warn(L.F("設定ファイルを読み込めませんでした: {0} - {1}", AppPaths.ConfigDir, ex.Message));
            }
            return Evaluate(history, config, now, schedule, tasks);
        }

        /// <summary>
        /// 履歴から状態を判定する。スケジュールを分けていると、直近の回だけでは、別のスケジュールの失敗や停止が隠れるため、
        /// 前の回の解消していない失敗と、スケジュールごとの停止も調べる（schedule・tasks は、もう無いものを除くのに使う）
        /// </summary>
        public static Health Evaluate(IReadOnlyList<BackupResult> history, AlertConfig config, DateTime now,
                                      ScheduleConfig? schedule = null, IReadOnlyList<BackupTask>? tasks = null)
        {
            // 単体実行は別設定の失敗や全体の最終成功を上書きしないよう、全体実行のみを対象にする
            var runs = history.Where(h => !h.Cancelled && !h.SingleTask).OrderBy(h => h.Timestamp).ToList();
            if (runs.Count == 0)
                return new Health(Level.Ok, L.T("まだ実行していません"), "", null, null, false);

            var latest = runs[^1];
            bool latestFailed = IsFailed(latest, config);
            DateTime? lastSuccess = runs.LastOrDefault(r => !IsFailed(r, config) && !IsAllDisabledSkip(r))?.Timestamp;

            if (config.StaleAfterDays > 0)
            {
                // 直近が成功なら、最後の成功から数える。直近が失敗でも、その後まったく実行されないまま期間が過ぎたら
                // 「成功していない」に移る（失敗は1回知らせて終わりにせず、止まったままなら毎日知らせ直す）。
                // 失敗しながらも実行が続いているあいだは、回ごとの失敗の通知に任せる
                DateTime since = latestFailed ? latest.Timestamp : (lastSuccess ?? runs[0].Timestamp);
                if (now - since > TimeSpan.FromDays(StaleThresholdDays(config, schedule)))
                {
                    DateTime successSince = lastSuccess ?? runs[0].Timestamp;
                    int days = (int)(now - successSince).TotalDays;
                    string detail = L.F("最後に成功: {0}", lastSuccess.HasValue ? lastSuccess.Value.ToString("yyyy/MM/dd HH:mm") : L.T("なし")) + "\n";
                    if (latestFailed)
                        detail += L.F("最後の実行（{0:M/d HH:mm}）は失敗しました。", latest.Timestamp) + "\n";
                    detail += L.T("PC の電源が切れていた、スケジュールが無効になっている、などが考えられます。");
                    return new Health(Level.Problem, L.F("{0} 日間、バックアップが成功していません", days), detail, lastSuccess, latest, true);
                }
            }

            var open = FindOpenFailures(history, latest, config, schedule, tasks);
            string openDetail = string.Join("\n", open.Select(f => $"{DescribeFailure(f.Task)}{L.F("（{0:M/d HH:mm}）", f.Run.Timestamp)}"));

            if (latestFailed)
            {
                var bad = latest.TaskResults.Where(t => FailedStatuses.Contains(t.Status)).ToList();
                string detail = bad.Count > 0
                    ? string.Join("\n", bad.Select(DescribeFailure))
                    : L.F("エラー {0:N0} 件", latest.Errors);
                if (open.Count > 0)
                    detail += "\n" + L.T("前の回から解消していない失敗:") + "\n" + openDetail;
                return new Health(Level.Problem, L.F("{0:M/d HH:mm} のバックアップが失敗しました", latest.Timestamp), detail, lastSuccess, latest, false);
            }

            // 失敗を1回知らせたまま止まっているスケジュールも毎日知らせるよう、解消していない失敗より先に調べる
            if (FindStoppedSchedule(runs, config, schedule, now) is { } stopped)
            {
                string detail = L.F("最後の実行: {0:yyyy/MM/dd HH:mm}", stopped.Last.Timestamp) + "\n" +
                                L.T("PC の電源が切れていた、スケジュールが無効になっている、などが考えられます。");
                if (open.Count > 0)
                    detail += "\n" + L.T("前の回から解消していない失敗:") + "\n" + openDetail;
                return new Health(Level.Problem,
                    L.F("スケジュール「{0}」が {1} 日間実行されていません", ScheduleEntries.DisplayName(stopped.Entry), (int)(now - stopped.Last.Timestamp).TotalDays),
                    detail, lastSuccess, stopped.Last, true);
            }

            // 直近の回は成功していても、その回の対象でなかった設定の失敗は解消していない
            if (open.Count > 0)
            {
                var run = open.MaxBy(f => f.Run.Timestamp).Run;
                return new Health(Level.Problem, L.F("{0:M/d HH:mm} のバックアップが失敗しました", run.Timestamp), openDetail, lastSuccess, run, false, Carried: true);
            }

            // 成功していても、次回に保存先が満杯になりそうなら、失敗する前に知らせる（回ごとに1回）
            var lowSpace = latest.TaskResults.Where(t => t.LowSpaceWarning).ToList();
            if (lowSpace.Count > 0)
            {
                string detail = string.Join("\n", lowSpace.Select(t => $"・{t.Source} → {t.Destination}: {Shorten(t.Message, 160)}"));
                return new Health(Level.Problem, L.T("保存先の空き容量が残りわずかです"), detail, lastSuccess, latest, false);
            }

            return new Health(Level.Ok, L.T("正常"), "", lastSuccess, latest, false);
        }

        private static string DescribeFailure(TaskResult t) =>
            $"・{(string.IsNullOrEmpty(t.Destination) ? t.Source : $"{t.Source} → {t.Destination}")}: {L.T(t.Status)}{(string.IsNullOrEmpty(t.Message) ? "" : L.F("（{0}）", Shorten(t.Message, 160)))}";

        /// <summary>
        /// 最新の回（latest）より前の回の失敗のうち、まだ解消していないもの。次のどれかがあれば解消したとみなす。
        /// 全設定の実行／同じスケジュールの実行（どちらも、始める前に止まった回は除く）／その設定を含む実行（<see cref="Supersedes"/>）。
        /// 全設定の実行だけの履歴では、最新の回がすべてを解消するので、必ず空になる
        /// </summary>
        private static List<(BackupResult Run, TaskResult Task)> FindOpenFailures(IReadOnlyList<BackupResult> history, BackupResult latest,
            AlertConfig config, ScheduleConfig? schedule, IReadOnlyList<BackupTask>? tasks)
        {
            var open = new List<(BackupResult, TaskResult)>();
            if (!latest.Partial) return open;

            var ordered = history.Where(h => !h.Cancelled).OrderBy(h => h.Timestamp).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                var run = ordered[i];
                if (run.SingleTask || ReferenceEquals(run, latest) || !IsFailed(run, config)) continue;

                // もう無い・無効にしたスケジュールの失敗は、次の実行が来ないので、いつまでも残さない
                // （スケジュールの指定が欠けた起動の記録も同じ）
                if (schedule != null && run.Partial &&
                    !ScheduleEntries.Of(schedule).Any(e => e.Enabled && run.ScheduleIds?.Contains(e.Id) == true)) continue;

                var later = ordered.Skip(i + 1).ToList();
                if (later.Any(r => !r.SingleTask && !IsNotStarted(r) && (!r.Partial || SharesSchedule(r, run)))) continue;

                foreach (var t in run.TaskResults)
                {
                    bool failed = FailedStatuses.Contains(t.Status) || config.AlertOnFileErrors && t.Errors > 0;
                    if (!failed) continue;
                    if (string.IsNullOrEmpty(t.Destination))
                    {
                        // 始める前に止まった記録。全設定の実行なら、次の回が始まれば解消している。
                        // スケジュールの実行なら、そのスケジュールが次に始まるまで残す（同じものが続くときは最後の1件だけ）
                        if (run.Partial && !later.Any(r => IsNotStarted(r) && SharesSchedule(r, run))) open.Add((run, t));
                        continue;
                    }
                    if (tasks != null && !tasks.Any(x => x is { Enabled: true } && SamePath(x.Source, t.Source))) continue;
                    if (later.Any(r => Supersedes(r, t, config.AlertOnFileErrors))) continue;
                    open.Add((run, t));
                }
            }
            return open;
        }

        private static bool SharesSchedule(BackupResult a, BackupResult b) =>
            a.ScheduleIds != null && b.ScheduleIds != null && a.ScheduleIds.Intersect(b.ScheduleIds).Any();

        private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// スケジュールが複数あるとき、止まっているものを探す（ほかのスケジュールの成功で、停止が隠れないように）。
        /// 毎月などは設定した日数より間隔が空くので、予定の最大の間隔より長く空いたときだけ知らせる
        /// </summary>
        private static (ScheduleEntry Entry, BackupResult Last)? FindStoppedSchedule(IReadOnlyList<BackupResult> runs, AlertConfig config,
            ScheduleConfig? schedule, DateTime now)
        {
            if (config.StaleAfterDays <= 0 || schedule == null) return null;
            var enabled = ScheduleEntries.Of(schedule).Where(e => e.Enabled).ToList();
            if (enabled.Count < 2) return null;   // 1つだけなら、全体の判定で足りる

            foreach (var entry in enabled)
            {
                if (ScheduleEntries.LongestGapDays(entry) is not int gap) continue;
                var last = runs.LastOrDefault(r => (!r.Partial || r.ScheduleIds?.Contains(entry.Id) == true) && !IsAllDisabledSkip(r));
                if (last != null && now - last.Timestamp > TimeSpan.FromDays(StaleThresholdDays(config, gap)))
                    return (entry, last);
            }
            return null;
        }

        /// <summary>メールの送信に失敗したあと、同じ通知を再送するまでの間隔（接続できない間に何度も試さない）</summary>
        public static readonly TimeSpan EmailRetryInterval = TimeSpan.FromMinutes(30);

        /// <summary>
        /// 通知の状態ファイルを更新するときの排他（名前付きミューテックス）の名前。
        /// 実行中・履歴のロックと同じく、データフォルダごとの名前にする（管理者運用モードでは別のセッションのプロセスとも共有し、二重に送らない）
        /// </summary>
        private static string? _stateLockName;
        internal static string StateLockName => _stateLockName ??= SharedMutex.ScopedName("FilesBackupAlertStateLock");

        /// <summary>メールの送信処理（テストで差し替える）</summary>
        internal static Action<AlertConfig, string, string> EmailSender = SendEmail;

        // このプロセスで知らせた印。状態ファイルに書けない場合に、同じ通知を 10 分ごとに繰り返さないための控え
        private static readonly AlertState Session = new();
        private static readonly object SessionLock = new();

        internal static void ResetSessionForTests()
        {
            lock (SessionLock)
            {
                Session.LastAlertedRun = Session.LastStaleAlert = null;
                Session.LastEmailedRun = Session.LastStaleEmail = Session.LastEmailFailure = null;
            }
        }

        /// <summary>
        /// まだ知らせていない問題があれば Notice を返し、知らせたことを記録する。メールの設定があれば送る。
        /// Windows の通知とメールは別々に記録する。メールは、送れたときだけ「送信済み」にする
        /// （ネットワークが戻っていない・SMTP が一時的に使えないときに、通知が失われないように）。
        /// 常駐アプリと自動実行が同時に判定しても二重に送らないよう、状態ファイルの読み書きは排他にする。
        /// </summary>
        public static Notice? CheckAndRecord(bool sendEmail, DateTime? now = null) =>
            CheckAndRecord(sendEmail, now, lockWait: TimeSpan.FromSeconds(5));

        internal static Notice? CheckAndRecord(bool sendEmail, DateTime? now, TimeSpan lockWait)
        {
            var config = ConfigStore.LoadAlert();
            if (!config.NotifyOnFailure && !config.EmailEnabled) return null;

            DateTime t = now ?? DateTime.Now;
            var health = EvaluateSaved(Logger.LoadHistory(), config, t);
            if (health.Level == Level.Ok) return null;
            if (!health.Stale && health.LatestRun == null) return null;

            using var gate = StateGate.Enter(lockWait);
            if (!gate.Acquired)
                return null;   // 別のプロセスが通知の処理中。次の確認で改めて判定する

            var state = LoadState();
            bool desktopDue;
            lock (SessionLock)
            {
                desktopDue = config.NotifyOnFailure && !DesktopNotified(state, health, t) && !DesktopNotified(Session, health, t);
                bool emailDue = sendEmail && config.EmailEnabled &&
                                !EmailSent(state, health, t) && !EmailSent(Session, health, t) &&
                                !RecentEmailFailure(state, t) && !RecentEmailFailure(Session, t);
                if (!desktopDue && !emailDue) return null;

                if (desktopDue)
                {
                    MarkDesktop(state, health, t);
                    MarkDesktop(Session, health, t);
                }

                if (emailDue)
                {
                    // 状態を書けないまま送ると、次の確認でも「未送信」に見えて同じメールを送り続けてしまう。
                    // 先に書けることを確かめ、書けなければ送らない
                    if (!TrySaveState(state))
                    {
                        Session.LastEmailFailure = t;
                        Logger.Warn(L.T("通知の状態を保存できないため、通知メールを送信しませんでした"));
                    }
                    else
                    {
                        try
                        {
                            EmailSender(config, $"[FilesBackup] {health.Title}", BuildBody(health));
                            MarkEmail(state, health, t);
                            MarkEmail(Session, health, t);
                            state.LastEmailFailure = null;
                            Logger.Info(L.F("失敗の通知メールを送信しました: {0}", config.MailTo));
                        }
                        catch (Exception ex)
                        {
                            state.LastEmailFailure = t;
                            Session.LastEmailFailure = t;
                            Logger.Error(L.T("通知メールを送信できませんでした"), ex);
                        }
                    }
                }

                TrySaveState(state);
            }

            return desktopDue ? new Notice(health.Title, health.Detail, health.Stale) : null;
        }

        // ---- 通知済みの記録（Windows の通知とメールは別々。「しばらく成功していない」は日ごと、失敗は回ごと） ----

        private static bool DesktopNotified(AlertState s, Health h, DateTime t) =>
            h.Stale ? s.LastStaleAlert?.Date == t.Date : Notified(s.LastAlertedRun, h);

        private static bool EmailSent(AlertState s, Health h, DateTime t) =>
            h.Stale ? s.LastStaleEmail?.Date == t.Date : Notified(s.LastEmailedRun, h);

        // 前の回の失敗は、その後の別の失敗を知らせたときに一緒に載せている。後の失敗だけが解消しても、もう一度は知らせない
        private static bool Notified(DateTime? last, Health h) =>
            last == h.LatestRun?.Timestamp || h.Carried && last > h.LatestRun?.Timestamp;

        private static bool RecentEmailFailure(AlertState s, DateTime t) =>
            s.LastEmailFailure is { } failed && t >= failed && t - failed < EmailRetryInterval;

        private static void MarkDesktop(AlertState s, Health h, DateTime t)
        {
            if (h.Stale) s.LastStaleAlert = t; else s.LastAlertedRun = h.LatestRun!.Timestamp;
        }

        private static void MarkEmail(AlertState s, Health h, DateTime t)
        {
            if (h.Stale) s.LastStaleEmail = t; else s.LastEmailedRun = h.LatestRun!.Timestamp;
        }

        private static AlertState LoadState()
        {
            var state = ConfigStore.LoadAlertState();

            // 以前の版の状態ファイルは、通知とメールを区別していない。送信済みだったとみなし、
            // 更新した直後に同じ失敗のメールをもう一度送らないようにする
            if (state.StateVersion < AlertState.CurrentVersion)
            {
                state.LastEmailedRun ??= state.LastAlertedRun;
                state.LastStaleEmail ??= state.LastStaleAlert;
                state.StateVersion = AlertState.CurrentVersion;
            }
            return state;
        }

        private static bool TrySaveState(AlertState state)
        {
            try
            {
                ConfigStore.SaveAlertState(state);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warn(L.F("通知の状態を保存できませんでした: {0}", ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 通知の状態ファイルを、常駐アプリと自動実行（別のプロセス）が同時に更新しないための排他。
        /// 取れなかった場合は、別のプロセスが処理中なのでこの回は何もしない。
        /// </summary>
        private sealed class StateGate : IDisposable
        {
            private Mutex? _mutex;
            public bool Acquired { get; private set; }

            public static StateGate Enter(TimeSpan wait)
            {
                var gate = new StateGate();
                try
                {
                    gate._mutex = SharedMutex.Open(StateLockName);
                    try { gate.Acquired = gate._mutex.WaitOne(wait); }
                    catch (AbandonedMutexException) { gate.Acquired = true; }   // 前のプロセスが排他を持ったまま終了した
                }
                catch (UnauthorizedAccessException)
                {
                    // 既に作られている排他を開けない（RunLock と同じ）＝別のプロセスが使っている。この回は譲る
                    gate._mutex?.Dispose();
                    gate._mutex = null;
                    gate.Acquired = false;
                }
                return gate;
            }

            public void Dispose()
            {
                if (_mutex == null) return;
                if (Acquired)
                {
                    try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
                }
                _mutex.Dispose();
            }
        }

        public static string BuildBody(Health health)
        {
            var sb = new StringBuilder();
            sb.AppendLine(health.Title);
            sb.AppendLine();
            if (!string.IsNullOrEmpty(health.Detail)) { sb.AppendLine(health.Detail); sb.AppendLine(); }
            sb.AppendLine($"PC: {Environment.MachineName}");
            sb.AppendLine(L.F("最後に成功: {0}", health.LastSuccess.HasValue ? health.LastSuccess.Value.ToString("yyyy/MM/dd HH:mm") : L.T("なし")));
            sb.AppendLine();
            sb.AppendLine(L.T("詳しくは FilesBackup の「履歴」またはログを確認してください。"));
            sb.AppendLine(L.F("ログ: {0}", AppPaths.LogDir));
            return sb.ToString();
        }

        /// <summary>メールの送信（接続から完了まで）の制限時間</summary>
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

        /// <summary>SMTP サーバーとの通信を暗号化する方式</summary>
        internal enum SmtpSecurity
        {
            /// <summary>暗号化しない</summary>
            None,
            /// <summary>平文で接続してから TLS に切り替える（587 など）</summary>
            StartTls,
            /// <summary>接続の最初から TLS（465）</summary>
            ImplicitTls,
        }

        /// <summary>ポートと「暗号化して送る」から方式を決める。組み合わせが不正なら InvalidOperationException</summary>
        internal static SmtpSecurity ResolveSecurity(AlertConfig config)
        {
            if (config.SmtpPort is < 1 or > 65535)
                throw new InvalidOperationException(L.F("SMTP のポート番号は 1〜65535 で指定してください（{0}）", config.SmtpPort));
            if (config.SmtpPort == ImplicitTlsPort)
            {
                if (!config.SmtpUseSsl)
                    throw new InvalidOperationException(L.T("ポート 465 は SSL/TLS での接続専用です。「暗号化して送る」をオンにするか、別のポートを指定してください"));
                return SmtpSecurity.ImplicitTls;
            }
            return config.SmtpUseSsl ? SmtpSecurity.StartTls : SmtpSecurity.None;
        }

        private const int ImplicitTlsPort = 465;

        public static void SendEmail(AlertConfig config, string subject, string body) =>
            SendEmail(config, subject, body, ResolveSecurity(config));

        /// <param name="chainPolicy">最初から TLS で接続するときの、証明書の信頼の設定（テスト用。null なら Windows の信頼済みルート）</param>
        internal static void SendEmail(AlertConfig config, string subject, string body, SmtpSecurity security,
            X509ChainPolicy? chainPolicy = null, TimeSpan? timeout = null)
        {
            // 接続する前に、設定の誤りを分かりやすいメッセージで返す
            using var message = BuildMessage(config, subject, body);
            string password = ResolvePassword(config);
            var credentials = string.IsNullOrWhiteSpace(config.SmtpUser) ? null : new NetworkCredential(config.SmtpUser, password);
            string host = config.SmtpHost.Trim();
            TimeSpan limit = timeout ?? SendTimeout;

            if (security == SmtpSecurity.ImplicitTls)
            {
                // SmtpClient は、最初から TLS で接続する方式に対応していない
                new ImplicitTlsSmtpClient(host, config.SmtpPort, limit, chainPolicy).Send(message, credentials);
                return;
            }

            using var client = new SmtpClient(host, config.SmtpPort)
            {
                EnableSsl = security == SmtpSecurity.StartTls,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = (int)limit.TotalMilliseconds,
            };
            if (credentials != null)
                client.Credentials = credentials;
            client.Send(message);
        }

        /// <summary>
        /// 送信するメールを組み立てる。設定に誤りがあれば InvalidOperationException（メッセージはそのまま画面に出せる）。
        /// </summary>
        internal static MailMessage BuildMessage(AlertConfig config, string subject, string body)
        {
            if (string.IsNullOrWhiteSpace(config.SmtpHost) || string.IsNullOrWhiteSpace(config.MailTo))
                throw new InvalidOperationException(L.T("SMTP サーバーと宛先を設定してください"));

            ResolveSecurity(config);   // ポートと暗号化方式の誤り

            // 送信元は「送信元」、空ならユーザー名。認証なしのサーバーや、ユーザー名がメールアドレスでないサービスでは「送信元」が必要
            string from = string.IsNullOrWhiteSpace(config.MailFrom) ? config.SmtpUser : config.MailFrom;
            if (string.IsNullOrWhiteSpace(from))
                throw new InvalidOperationException(L.T("「送信元」にメールアドレスを設定してください"));
            if (!MailAddress.TryCreate(from.Trim(), out var fromAddress))
                throw new InvalidOperationException(L.F("送信元がメールアドレスの形式ではありません: {0}\n「送信元」にメールアドレスを設定してください", from));

            var recipients = new List<MailAddress>();
            foreach (var to in config.MailTo.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!MailAddress.TryCreate(to, out var address))
                    throw new InvalidOperationException(L.F("宛先がメールアドレスの形式ではありません: {0}", to));
                recipients.Add(address);
            }
            if (recipients.Count == 0)
                throw new InvalidOperationException(L.T("SMTP サーバーと宛先を設定してください"));

            var message = new MailMessage
            {
                From = fromAddress,
                Subject = subject,
                Body = body,
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
            };
            foreach (var address in recipients)
                message.To.Add(address);
            return message;
        }

        /// <summary>
        /// 保存してあるパスワードを復号する。パスワードが保存されているのに復号できないとき
        /// （別のユーザー・別の PC で保存したなど）は、空のパスワードで認証を試みず、原因が分かるエラーにする。
        /// </summary>
        internal static string ResolvePassword(AlertConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.SmtpUser)) return "";
            string password = Secrets.Unprotect(config.SmtpPasswordProtected);
            if (!string.IsNullOrEmpty(config.SmtpPasswordProtected) && password.Length == 0)
                throw new InvalidOperationException(L.T("保存されている SMTP のパスワードを復号できません（別のユーザーや別の PC で保存した可能性があります）。パスワードを入力し直して保存してください"));
            return password;
        }

        private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }
}
