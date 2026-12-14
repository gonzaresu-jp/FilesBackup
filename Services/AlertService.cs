using System.Net;
using System.Net.Mail;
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

        public record Health(Level Level, string Title, string Detail, DateTime? LastSuccess, BackupResult? LatestRun, bool Stale);

        public record Notice(string Title, string Body, bool Stale);

        private static readonly string[] FailedStatuses = { "延期", "エラー", "容量不足" };

        /// <summary>その回が失敗か（延期・エラー・容量不足の設定がある。オプションで個別のファイルのエラーも）</summary>
        public static bool IsFailed(BackupResult run, AlertConfig config)
        {
            if (run.Cancelled) return false;
            if (run.TaskResults.Any(t => FailedStatuses.Contains(t.Status))) return true;
            return config.AlertOnFileErrors && run.Errors > 0;
        }

        public static Health Evaluate(IReadOnlyList<BackupResult> history, AlertConfig config, DateTime now)
        {
            var runs = history.Where(h => !h.Cancelled).OrderBy(h => h.Timestamp).ToList();
            if (runs.Count == 0)
                return new Health(Level.Ok, L.T("まだ実行していません"), "", null, null, false);

            var latest = runs[^1];
            DateTime? lastSuccess = runs.LastOrDefault(r => !IsFailed(r, config))?.Timestamp;

            if (IsFailed(latest, config))
            {
                var bad = latest.TaskResults.Where(t => FailedStatuses.Contains(t.Status)).ToList();
                string detail = bad.Count > 0
                    ? string.Join("\n", bad.Select(t => $"・{t.Source} → {t.Destination}: {L.T(t.Status)}{(string.IsNullOrEmpty(t.Message) ? "" : L.F("（{0}）", Shorten(t.Message, 160)))}"))
                    : L.F("エラー {0:N0} 件", latest.Errors);
                return new Health(Level.Problem, L.F("{0:M/d HH:mm} のバックアップが失敗しました", latest.Timestamp), detail, lastSuccess, latest, false);
            }

            if (config.StaleAfterDays > 0)
            {
                DateTime since = lastSuccess ?? runs[0].Timestamp;
                if (now - since > TimeSpan.FromDays(config.StaleAfterDays))
                {
                    int days = (int)(now - since).TotalDays;
                    return new Health(Level.Problem, L.F("{0} 日間、バックアップが成功していません", days),
                        L.F("最後に成功: {0}", lastSuccess.HasValue ? lastSuccess.Value.ToString("yyyy/MM/dd HH:mm") : L.T("なし")) + "\n" +
                        L.T("PC の電源が切れていた、スケジュールが無効になっている、などが考えられます。"), lastSuccess, latest, true);
                }
            }

            return new Health(Level.Ok, L.T("正常"), "", lastSuccess, latest, false);
        }

        /// <summary>
        /// まだ知らせていない問題があれば Notice を返し、知らせたことを記録する。メールの設定があれば送る
        /// </summary>
        public static Notice? CheckAndRecord(bool sendEmail, DateTime? now = null)
        {
            var config = ConfigStore.LoadAlert();
            if (!config.NotifyOnFailure && !config.EmailEnabled) return null;

            DateTime t = now ?? DateTime.Now;
            var health = Evaluate(Logger.LoadHistory(), config, t);
            if (health.Level == Level.Ok) return null;

            var state = ConfigStore.LoadAlertState();
            if (health.Stale)
            {
                if (state.LastStaleAlert?.Date == t.Date) return null;
                state.LastStaleAlert = t;
            }
            else
            {
                if (health.LatestRun == null || state.LastAlertedRun == health.LatestRun.Timestamp) return null;
                state.LastAlertedRun = health.LatestRun.Timestamp;
            }
            ConfigStore.SaveAlertState(state);

            var notice = new Notice(health.Title, health.Detail, health.Stale);
            if (sendEmail && config.EmailEnabled)
            {
                try
                {
                    SendEmail(config, $"[FilesBackup] {health.Title}", BuildBody(health));
                    Logger.Info(L.F("失敗の通知メールを送信しました: {0}", config.MailTo));
                }
                catch (Exception ex)
                {
                    Logger.Error(L.T("通知メールを送信できませんでした"), ex);
                }
            }
            return config.NotifyOnFailure ? notice : null;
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

        public static void SendEmail(AlertConfig config, string subject, string body)
        {
            if (string.IsNullOrWhiteSpace(config.SmtpHost) || string.IsNullOrWhiteSpace(config.MailTo))
                throw new InvalidOperationException(L.T("SMTP サーバーと宛先を設定してください"));

            string from = string.IsNullOrWhiteSpace(config.MailFrom) ? config.SmtpUser : config.MailFrom;
            using var message = new MailMessage
            {
                From = new MailAddress(from),
                Subject = subject,
                Body = body,
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
            };
            foreach (var to in config.MailTo.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                message.To.Add(to);

            using var client = new SmtpClient(config.SmtpHost, config.SmtpPort)
            {
                EnableSsl = config.SmtpUseSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = 30_000,
            };
            if (!string.IsNullOrWhiteSpace(config.SmtpUser))
                client.Credentials = new NetworkCredential(config.SmtpUser, Secrets.Unprotect(config.SmtpPasswordProtected));
            client.Send(message);
        }

        private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";
    }
}
