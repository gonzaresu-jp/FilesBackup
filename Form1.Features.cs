using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using FilesBackup.Models;
using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    /// <summary>
    /// 2.5.0 で追加した画面と常駐中の処理：失敗の通知（トレイの警告表示・メール）、復元、暗号化アーカイブ
    /// </summary>
    public partial class Form1
    {
        // ================================================================
        // 失敗の通知（トレイの警告表示）
        // ================================================================

        private readonly System.Windows.Forms.Timer _healthTimer = new() { Interval = 10 * 60 * 1000 };
        private Icon? _warnIcon;
        private Icon? _runningIcon;
        private bool _healthChecking;
        private AlertService.Health? _health;
        private bool _showHealthWarning;

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private void StartHealthMonitor()
        {
            _healthTimer.Tick += async (s, e) => await CheckHealthAsync();
            _healthTimer.Start();
        }

        /// <summary>履歴から状態を確かめ、トレイのアイコンを切り替える。まだ知らせていない問題があれば通知する</summary>
        private async Task CheckHealthAsync()
        {
            if (_healthChecking || _screenshotDir != null) return;
            _healthChecking = true;
            try
            {
                var (health, notice, config) = await Task.Run(() =>
                {
                    var n = AlertService.CheckAndRecord(sendEmail: true);
                    var cfg = ConfigStore.LoadAlert();
                    var h = AlertService.EvaluateSaved(Logger.LoadHistory(), cfg, DateTime.Now);
                    return (h, n, cfg);
                });
                if (IsDisposed) return;

                ApplyHealth(health, config.NotifyOnFailure);
                if (notice != null)
                {
                    string body = notice.Body.Length > 200 ? notice.Body[..200] + "…" : notice.Body;
                    ShowBalloon(notice.Title, body, ToolTipIcon.Warning, () =>
                    {
                        ShowWindow();
                        Navigate("history", "warn");
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Error("バックアップの状態を確認できませんでした", ex);
            }
            finally
            {
                _healthChecking = false;
                if (!Visible && !_backupRunning) MemoryTrimmer.Trim();   // 常駐中に履歴を読んだ分のメモリを返す
            }
        }

        private void ApplyHealth(AlertService.Health health, bool showWarning)
        {
            _health = health;
            _showHealthWarning = showWarning;
            if (trayIcon == null) return;

            if (!IsAnyBackupRunning)
            {
                bool problem = showWarning && health.Level == AlertService.Level.Problem;
                trayIcon.Icon = problem ? (_warnIcon ??= CreateWarningIcon()) : _appIcon;
                string text = problem ? L.F("FilesBackup - 要確認: {0}", health.Title) : "FilesBackup";
                trayIcon.Text = text.Length > 63 ? text[..62] + "…" : text;
            }
            if (_uiBuilt && _page == "settings") RefreshSide();
        }

        private void ApplyTrayRunningState(string shortState, int? percent, string elapsedText)
        {
            if (trayIcon == null) return;
            trayIcon.Icon = _runningIcon ??= CreateRunningIcon();
            string text = percent.HasValue
                ? L.F("FilesBackup - {0} {1}%（{2}）", shortState, percent.Value, elapsedText)
                : L.F("FilesBackup - {0}（{1}）", shortState, elapsedText);
            trayIcon.Text = text.Length > 63 ? text[..62] + "…" : text;
        }

        private void RestoreIdleTrayIcon()
        {
            if (trayIcon == null) return;
            if (_health != null)
            {
                ApplyHealth(_health, _showHealthWarning);
            }
            else
            {
                trayIcon.Icon = _appIcon;
                trayIcon.Text = "FilesBackup";
            }
        }

        /// <summary>アプリのアイコンの右下に、実行中を示す印を付けたアイコン</summary>
        private Icon CreateRunningIcon()
        {
            const int size = 32;
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var baseIcon = new Icon(_appIcon, size, size))
                    g.DrawIcon(baseIcon, new Rectangle(0, 0, size, size));
                var badge = new Rectangle(15, 15, 17, 17);
                using (var fill = new SolidBrush(Color.FromArgb(0, 120, 212)))
                    g.FillEllipse(fill, badge);
                using (var pen = new Pen(Color.White, 1.5f))
                    g.DrawEllipse(pen, badge);
                // 小さな再生マーク（▶）
                var tri = new PointF[] { new(21.5f, 19.5f), new(21.5f, 27.5f), new(27.5f, 23.5f) };
                g.FillPolygon(Brushes.White, tri);
            }

            IntPtr h = bmp.GetHicon();
            try
            {
                using var temp = Icon.FromHandle(h);
                return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(h);
            }
        }

        /// <summary>アプリのアイコンの右下に、警告の印を付けたアイコン</summary>
        private Icon CreateWarningIcon()
        {
            const int size = 32;
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var baseIcon = new Icon(_appIcon, size, size))
                    g.DrawIcon(baseIcon, new Rectangle(0, 0, size, size));
                var badge = new Rectangle(15, 15, 17, 17);
                using (var fill = new SolidBrush(Color.FromArgb(232, 128, 0)))
                    g.FillEllipse(fill, badge);
                using (var pen = new Pen(Color.White, 1.5f))
                    g.DrawEllipse(pen, badge);
                using var font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("!", font, Brushes.White, new RectangleF(badge.X, badge.Y + 0.5f, badge.Width, badge.Height), sf);
            }

            IntPtr h = bmp.GetHicon();
            try
            {
                using var temp = Icon.FromHandle(h);
                return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(h);
            }
        }

        // ================================================================
        // 設定：通知
        // ================================================================

        private static readonly int[] StaleChoices = { 0, 1, 2, 3, 7, 14 };

        private Control BuildSettingsNotify()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("通知"), L.T("バックアップが失敗したときや、しばらく成功していないときに知らせます")));
            var cfg = ConfigStore.LoadAlert();

            var basic = new Card(L.T("失敗の通知"), L.T("常駐中のアプリと、スケジュールの自動実行の両方が確かめます"));
            var tglNotify = Toggle(L.T("失敗・延期したときに Windows の通知を出す"),
                L.T("トレイのアイコンにも警告の印を付けます。問題が解決する（次の回が成功する）まで印は消えません"));
            var cmbStale = Combo(StaleChoices.Select(d => d == 0 ? L.T("知らせない") : d == 1 ? L.T("1 日") : L.F("{0} 日", d)), 130);
            var staleRow = new RowPanel { Height = S(36), BackColor = Theme.Card };
            staleRow.AddLeft(Label(L.T("成功していない期間"), width: 150));
            staleRow.AddLeft(cmbStale);
            staleRow.AddFill(Label(L.T("この期間、1回も成功しなければ知らせます（PC の電源が切れていた場合など）"), ThemedLabel.Style.Small, 20));
            var tglFileErrors = Toggle(L.T("ファイル単位のエラーがある回も、失敗として知らせる"),
                L.T("使用中のファイル・NAS で使えない名前など。オフ（おすすめ）では、延期・容量不足・設定ごとのエラーだけ知らせます"));
            var lblHealth = Label("", ThemedLabel.Style.Small, 40);
            basic.Add(tglNotify, staleRow, tglFileErrors, lblHealth);
            page.Controls.Add(basic);

            var mail = new Card(L.T("メールでも知らせる"), L.T("PC から離れていても気づけるように、SMTP でメールを送ります"));
            var tglMail = Toggle(L.T("失敗したときにメールを送る"));
            ModernInput Input(string placeholder, string value) => new() { Height = S(36), Placeholder = placeholder, Value = value };
            var inHost = Input(L.T("例: smtp.gmail.com"), cfg.SmtpHost);
            var inPort = Input("587", cfg.SmtpPort.ToString());
            var tglSsl = Toggle(L.T("暗号化して送る（SSL/TLS）"), L.T("ポート 465 は接続の最初から SSL/TLS、587 などそのほかのポートは STARTTLS で暗号化します"));
            var inUser = Input(L.T("ユーザー名（多くはメールアドレス）"), cfg.SmtpUser);
            var inPass = Input(string.IsNullOrEmpty(cfg.SmtpPasswordProtected) ? L.T("パスワード") : L.T("（保存済み。変える場合だけ入力）"), "");
            inPass.Box.UseSystemPasswordChar = true;
            var inFrom = Input(L.T("送信元（メールアドレス。空ならユーザー名）"), cfg.MailFrom);
            var inTo = Input(L.T("宛先（複数はカンマ区切り）"), cfg.MailTo);

            RowPanel Row(string label, Control input, int labelWidth = 120)
            {
                var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
                row.AddLeft(Label(label, width: labelWidth));
                row.AddFill(input);
                return row;
            }
            var hostRow = new RowPanel { Height = S(40), BackColor = Theme.Card };
            hostRow.AddLeft(Label(L.T("SMTP サーバー"), width: 120));
            inPort.Width = S(80);
            hostRow.AddRight(inPort);
            hostRow.AddRight(Label(L.T("ポート"), width: 50));
            hostRow.AddFill(inHost);

            var lblMail = Label("", ThemedLabel.Style.Small, 20);
            var mailButtons = new RowPanel { Height = S(40), BackColor = Theme.Card };
            AlertConfig Collect()
            {
                var c = ConfigStore.LoadAlertForUpdate();
                c.NotifyOnFailure = tglNotify.Checked;
                c.StaleAfterDays = StaleChoices[Math.Max(0, cmbStale.SelectedIndex)];
                c.AlertOnFileErrors = tglFileErrors.Checked;
                c.EmailEnabled = tglMail.Checked;
                c.SmtpHost = inHost.Value.Trim();
                c.SmtpPort = int.TryParse(inPort.Value.Trim(), out int port) && port is > 0 and < 65536 ? port : 587;
                c.SmtpUseSsl = tglSsl.Checked;
                c.SmtpUser = inUser.Value.Trim();
                if (inPass.Value.Length > 0) c.SmtpPasswordProtected = Secrets.Protect(inPass.Value);
                c.MailFrom = inFrom.Value.Trim();
                c.MailTo = inTo.Value.Trim();
                return c;
            }
            // トレイに隠したときに画面を捨てると、保存していない入力が消えるので、その間は捨てない（ReleaseUiIfIdle）。
            // 読み込んだ直後・保存した直後の画面の値と比べる
            (string Host, string Port, bool Ssl, string User, string From, string To) MailInputs() =>
                (inHost.Value.Trim(), inPort.Value.Trim(), tglSsl.Checked, inUser.Value.Trim(), inFrom.Value.Trim(), inTo.Value.Trim());
            (string, string, bool, string, string, string)? mailBaseline = null;
            _unsavedInput.Register(() =>
                !inHost.IsDisposed && mailBaseline is { } b && (inPass.Value.Length > 0 || !b.Equals(MailInputs())));

            bool Save(bool showMessage)
            {
                try
                {
                    var c = Collect();
                    ConfigStore.SaveAlert(c);
                    mailBaseline = MailInputs();
                    inPass.Value = "";
                    inPass.Placeholder = string.IsNullOrEmpty(c.SmtpPasswordProtected) ? L.T("パスワード") : L.T("（保存済み。変える場合だけ入力）");
                    if (showMessage) lblMail.Text = L.T("保存しました");
                    _ = CheckHealthAsync();
                    return true;
                }
                catch (Exception ex)
                {
                    ShowSaveError(L.T("通知の設定の保存に失敗しました"), ex);
                    return false;
                }
            }
            mailButtons.AddLeft(Btn(L.T("メールの設定を保存"), Glyph.Save, ButtonKind.Primary, (s, e) => Save(showMessage: true)));
            ModernButton? btnTestMail = null;
            btnTestMail = Btn(L.T("テストメールを送る"), Glyph.Play, click: async (s, e) =>
            {
                // 送信中は押せないようにする（連打で何通も送らないように）
                if (btnTestMail == null || !btnTestMail.Enabled) return;
                if (!Save(showMessage: false)) return;
                btnTestMail.Enabled = false;
                lblMail.Text = L.T("送信しています…");
                string text;
                try
                {
                    var c = ConfigStore.LoadAlert();
                    await Task.Run(() => AlertService.SendEmail(c, L.T("[FilesBackup] テストメール"),
                        L.F("FilesBackup からのテストメールです。\nPC: {0}\n送信日時: {1:yyyy/MM/dd HH:mm}", Environment.MachineName, DateTime.Now)));
                    text = L.F("送信しました: {0}", c.MailTo);
                }
                catch (Exception ex)
                {
                    text = L.F("送信できませんでした: {0}", ex.GetBaseException().Message);
                }
                if (!lblMail.IsDisposed) lblMail.Text = text;
                if (!btnTestMail.IsDisposed) btnTestMail.Enabled = true;
            });
            mailButtons.AddLeft(btnTestMail);
            mail.Add(tglMail, hostRow, tglSsl, Row(L.T("ユーザー名"), inUser), Row(L.T("パスワード"), inPass), Row(L.T("送信元"), inFrom), Row(L.T("宛先"), inTo),
                mailButtons, lblMail,
                Label(L.T("Gmail は「アプリ パスワード」を作って入力してください（2段階認証が必要）。パスワードは Windows の機能（DPAPI）で暗号化して保存します"),
                      ThemedLabel.Style.Small, 40));
            page.Controls.Add(mail);

            _loading = true;
            tglNotify.Checked = cfg.NotifyOnFailure;
            int idx = Array.IndexOf(StaleChoices, cfg.StaleAfterDays);
            cmbStale.SelectedIndex = idx >= 0 ? idx : Array.IndexOf(StaleChoices, 3);
            tglFileErrors.Checked = cfg.AlertOnFileErrors;
            tglMail.Checked = cfg.EmailEnabled;
            tglSsl.Checked = cfg.SmtpUseSsl;
            _loading = false;

            void ShowHealth()
            {
                var h = _health ?? AlertService.EvaluateSaved(_history, cfg, DateTime.Now);
                lblHealth.Text = h.Level == AlertService.Level.Ok
                    ? L.F("現在の状態: 正常（最後に成功: {0}）", h.LastSuccess.HasValue ? h.LastSuccess.Value.ToString("yyyy/MM/dd HH:mm") : L.T("なし"))
                    : L.F("現在の状態: 要確認 - {0}", h.Title);
            }
            ShowHealth();
            mailBaseline = MailInputs();
            page.VisibleChanged += (s, e) => { if (page.Visible) ShowHealth(); };

            tglNotify.CheckedChanged += (s, e) => { if (!_loading) Save(false); };
            cmbStale.SelectedIndexChanged += (s, e) => { if (!_loading) Save(false); };
            tglFileErrors.CheckedChanged += (s, e) => { if (!_loading) Save(false); };
            tglMail.CheckedChanged += (s, e) => { if (!_loading) Save(false); };

            return page;
        }

        // ================================================================
        // 設定：暗号化アーカイブ
        // ================================================================

        private static readonly int[] ArchiveIntervalChoices = { 1, 3, 7, 14, 30 };
        private static readonly int[] ArchiveKeepChoices = { 1, 2, 3, 4, 8, 12 };
        private ThemedLabel? lblArchiveTargets;
        private bool _archiving;

        private Control BuildSettingsArchive()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("暗号化アーカイブ"),
                L.T("選んだコピー元を、パスワード付きの ZIP（AES-256）に定期的にまとめます。クラウドや持ち出し用のディスクに置く場合に")));
            var cfg = ConfigStore.LoadArchive();

            var card = new Card(L.T("暗号化 ZIP を作る"), L.T("通常のバックアップ（コピー）に加えて作ります。自動実行のときに、間隔が来ていれば作ります"));
            var tglEnabled = Toggle(L.T("暗号化アーカイブを作る"));
            var inFolder = new ModernInput { Height = S(38), Placeholder = L.T(@"例: C:\Users\you\OneDrive\Backup"), Value = cfg.Folder };
            var folderRow = new RowPanel { Height = S(40), BackColor = Theme.Card };
            folderRow.AddFill(inFolder).AddRight(Btn(L.T("フォルダを選択"), Glyph.Folder, click: (s, e) =>
            {
                using var dialog = new FolderBrowserDialog();
                if (dialog.ShowDialog(this) == DialogResult.OK) inFolder.Value = dialog.SelectedPath;
            }));
            var cmbInterval = Combo(ArchiveIntervalChoices.Select(d => d == 1 ? L.T("1 日ごと") : L.F("{0} 日ごと", d)), 120);
            var cmbKeep = Combo(ArchiveKeepChoices.Select(n => n == 1 ? L.T("1 世代") : L.F("{0} 世代", n)), 110);
            var optRow = new RowPanel { Height = S(36), BackColor = Theme.Card };
            optRow.AddLeft(Label(L.T("作る間隔"), width: 80)).AddLeft(cmbInterval).AddLeft(Label("", width: 24))
                  .AddLeft(Label(L.T("残す数"), width: 64)).AddLeft(cmbKeep);
            var inPass = new ModernInput { Height = S(36), Placeholder = string.IsNullOrEmpty(cfg.PasswordProtected) ? L.T("パスワード（8 文字以上）") : L.T("（保存済み。変える場合だけ入力）") };
            var inPass2 = new ModernInput { Height = S(36), Placeholder = L.T("確認のため、もう一度") };
            inPass.Box.UseSystemPasswordChar = true;
            inPass2.Box.UseSystemPasswordChar = true;
            var passRow = new RowPanel { Height = S(40), BackColor = Theme.Card };
            inPass2.Width = S(260);
            passRow.AddLeft(Label(L.T("パスワード"), width: 90)).AddRight(inPass2).AddFill(inPass);
            lblArchiveTargets = Label("", ThemedLabel.Style.Small, 40);
            var lblStatus = Label("", ThemedLabel.Style.Small, 40);

            var buttons = new RowPanel { Height = S(40), BackColor = Theme.Card };
            buttons.AddLeft(Btn(L.T("保存"), Glyph.Save, ButtonKind.Primary, (s, e) => Save(showMessage: true)));
            buttons.AddLeft(Btn(L.T("今すぐ作成"), Glyph.Play, click: async (s, e) => await CreateArchivesNowAsync(lblStatus)));
            buttons.AddLeft(Btn(L.T("保存先を開く"), Glyph.Folder, click: (s, e) =>
            {
                var c = ConfigStore.LoadArchive();
                if (!string.IsNullOrWhiteSpace(c.Folder)) OpenFolder(NetworkPaths.Resolve(c.Folder));
            }));

            card.Add(tglEnabled, Label(L.T("ZIP を作るフォルダ"), ThemedLabel.Style.Small, 20), folderRow, optRow, passRow, buttons, lblStatus, lblArchiveTargets,
                Label(L.T("パスワードを忘れると、誰にも開けません。別の場所に控えてください。ZIP は 7-Zip など AES に対応したソフトで開けます（Windows 標準の機能では開けません）"),
                      ThemedLabel.Style.Small, 40));
            page.Controls.Add(card);

            // トレイに隠したときに画面を捨てると、保存していない入力が消えるので、その間は捨てない（ReleaseUiIfIdle）。
            // 読み込んだ直後・保存した直後の画面の値と比べる（保存されている値が選択肢に無い場合も、開いただけでは未保存にしない）
            (bool Enabled, string Folder, int Interval, int Keep) ArchiveInputs() =>
                (tglEnabled.Checked, inFolder.Value.Trim(), cmbInterval.SelectedIndex, cmbKeep.SelectedIndex);
            (bool, string, int, int)? archiveBaseline = null;
            _unsavedInput.Register(() =>
                !inFolder.IsDisposed && archiveBaseline is { } b &&
                (inPass.Value.Length > 0 || inPass2.Value.Length > 0 || !b.Equals(ArchiveInputs())));

            void Save(bool showMessage)
            {
                if (inPass.Value.Length > 0 || inPass2.Value.Length > 0)
                {
                    if (inPass.Value != inPass2.Value)
                    {
                        lblStatus.Text = L.T("2つのパスワードが一致しません");
                        return;
                    }
                    if (inPass.Value.Length < 8)
                    {
                        lblStatus.Text = L.T("パスワードは 8 文字以上にしてください");
                        return;
                    }
                }
                try
                {
                    var c = ConfigStore.LoadArchiveForUpdate();
                    c.Enabled = tglEnabled.Checked;
                    c.Folder = inFolder.Value.Trim();
                    c.IntervalDays = ArchiveIntervalChoices[Math.Max(0, cmbInterval.SelectedIndex)];
                    c.Keep = ArchiveKeepChoices[Math.Max(0, cmbKeep.SelectedIndex)];
                    if (inPass.Value.Length > 0) c.PasswordProtected = Secrets.Protect(inPass.Value);
                    if (c.Enabled && string.IsNullOrEmpty(c.PasswordProtected))
                    {
                        lblStatus.Text = L.T("パスワードを設定してください");
                        return;
                    }
                    ConfigStore.SaveArchive(c);
                    archiveBaseline = ArchiveInputs();
                    inPass.Value = inPass2.Value = "";
                    inPass.Placeholder = string.IsNullOrEmpty(c.PasswordProtected) ? L.T("パスワード（8 文字以上）") : L.T("（保存済み。変える場合だけ入力）");
                    if (showMessage) lblStatus.Text = L.T("保存しました");
                    RefreshSide();
                }
                catch (Exception ex)
                {
                    ShowSaveError(L.T("暗号化アーカイブの設定の保存に失敗しました"), ex);
                }
            }

            _loading = true;
            tglEnabled.Checked = cfg.Enabled;
            int i1 = Array.IndexOf(ArchiveIntervalChoices, cfg.IntervalDays);
            cmbInterval.SelectedIndex = i1 >= 0 ? i1 : Array.IndexOf(ArchiveIntervalChoices, 7);
            int i2 = Array.IndexOf(ArchiveKeepChoices, cfg.Keep);
            cmbKeep.SelectedIndex = i2 >= 0 ? i2 : Array.IndexOf(ArchiveKeepChoices, 4);
            _loading = false;
            UpdateArchiveTargets();
            archiveBaseline = ArchiveInputs();
            page.VisibleChanged += (s, e) => { if (page.Visible) UpdateArchiveTargets(); };

            return page;
        }

        private void UpdateArchiveTargets()
        {
            if (lblArchiveTargets == null || lblArchiveTargets.IsDisposed) return;
            var targets = _tasks.Where(t => t.Enabled && t.Archive).ToList();
            lblArchiveTargets.Text = targets.Count == 0
                ? L.T("対象のコピー元がありません。「バックアップ」で設定を開き、「暗号化 ZIP でも保存する」をオンにしてください")
                : L.T("対象: ") + string.Join(L.T("、"), targets.Select(t => t.Source));
        }

        private async Task CreateArchivesNowAsync(ThemedLabel status)
        {
            if (IsBusy)
            {
                status.Text = L.T("バックアップ・復元・暗号化アーカイブの作成の実行中は作成できません");
                return;
            }
            if (_tasksDirty)
            {
                status.Text = L.T("保存されていない設定の変更があります。先に「バックアップ」で保存してください");
                return;
            }
            if (_ignoreDirty)
            {
                status.Text = L.T("保存されていない除外設定の変更があります。先に「除外設定」で保存してください");
                return;
            }

            var cfg = ConfigStore.LoadArchive();
            if (string.IsNullOrWhiteSpace(cfg.Folder) || string.IsNullOrEmpty(cfg.PasswordProtected))
            {
                status.Text = L.T("保存先とパスワードを設定して保存してください");
                return;
            }
            if (!_tasks.Any(t => t.Enabled && t.Archive))
            {
                status.Text = L.T("対象のコピー元がありません");
                return;
            }

            _archiving = true;
            status.Text = L.T("作成しています…");
            var progress = new Progress<string>(s => { if (!status.IsDisposed) status.Text = s; });
            string text;
            int lines = 2;
            try
            {
                // ロックはスレッドに紐づくので、取得と解放を同じスレッド（Task.Run の中）で行う。
                // UI スレッドで取得すると、UI スレッドで実行中の手動バックアップと再入して排他にならない
                var outcomes = await Task.Run(() =>
                {
                    using var runLock = RunLock.TryAcquire();
                    if (!runLock.Acquired) throw new InvalidOperationException(L.T("別のバックアップが実行中です"));
                    var manager = CreateManager();
                    return manager.CreateArchivesNow(cfg, CancellationToken.None, progress);
                });
                text = outcomes.Count == 0 ? L.T("作成するものがありませんでした") : string.Join("\n", outcomes.Select(o => o.Message));
                lines = Math.Max(2, outcomes.Count + 1);
            }
            catch (Exception ex)
            {
                text = L.F("作成できませんでした: {0}", ex.Message);
            }
            finally
            {
                _archiving = false;
            }

            if (!status.IsDisposed)
            {
                status.Text = text;
                status.Height = S(20 * lines);
            }
            if (!Visible) ReleaseUiIfIdle();   // 作成中にトレイに隠していれば、画面を捨ててメモリを返す
        }

        // ================================================================
        // 復元
        // ================================================================

        private ComboBox cmbRestoreSnapshot = null!;
        private ModernInput inRestoreSearch = null!;
        private ToggleSwitch tglRestoreRecursive = null!, tglRestoreFlatVersion = null!;
        private RowPanel rowRestoreVersionMode = null!;
        private ModernButton btnRestoreSearchCancel = null!;
        private ListView lvRestore = null!;
        private ThemedLabel lblRestorePath = null!, lblRestoreStatus = null!;
        private ModernButton btnRestoreOriginal = null!, btnRestoreElsewhere = null!, btnRestoreVersions = null!, btnRestoreCancel = null!;
        private enum RestoreSearchMode { None, CurrentDir, Recursive, FlatVersion }

        private List<RestoreService.Snapshot> _snapshots = new();
        private List<RestoreEntry> _restoreAllEntries = new();
        private List<RestoreEntry>? _restoreSearchEntries;
        private RestoreSearchMode _restoreSearchMode = RestoreSearchMode.None;
        private bool _restoreDirLimitReached, _restoreSearchLimitReached;
        private int _restoreDirInaccessible, _restoreSearchInaccessible;
        private bool _restoreDirLoading;
        private bool _restoreFlatVersionMode = true;
        private bool _restoreIsVersionSnapshot;
        private RestoreSortColumn _restoreSortColumn = RestoreSortColumn.Name;
        private bool _restoreSortAscending = true;
        private int _restoreTask = -1;                          // 左の一覧で選んでいる設定の番号
        private RestoreService.RestoreTarget? _restoreTarget;   // 一覧を読み込んだ設定（戻す直前に今の設定と照らし合わせる）
        private string _restoreDir = "";
        private string _restoreListRoot = "";                   // 今、一覧に出している項目の時点のフォルダ
        private string _restoreDirRoot = "";                    // 開いている（読み込み中を含む）フォルダの時点のフォルダ
        private int _restoreGen, _restoreDirGen, _restoreSearchGen; // 読み込み・検索のたびに増やし、古い結果を捨てる
        private CancellationTokenSource? _restoreCts, _restoreDirCts, _restoreSearchCts;
        private System.Windows.Forms.Timer? _restoreSearchDebounce, _restoreFilterDebounce;
        private bool _restoring;
        private const int MaxRestoreListItems = 20_000;
        private const int RestoreFilterDebounceThreshold = 200;

        private void DisposeRestoreBrowserResources()
        {
            _restoreSearchDebounce?.Stop();
            _restoreSearchDebounce?.Dispose();
            _restoreSearchDebounce = null;
            _restoreFilterDebounce?.Stop();
            _restoreFilterDebounce?.Dispose();
            _restoreFilterDebounce = null;
            CancelRestoreDirLoad();
            CancelRestoreSearch();
        }

        private void CancelRestoreDirLoad()
        {
            var cts = _restoreDirCts;
            _restoreDirCts = null;
            _restoreDirLoading = false;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private void CancelRestoreSearch()
        {
            var cts = _restoreSearchCts;
            _restoreSearchCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private void CancelRestoreSearchOrDirLoad()
        {
            if (_restoreSearchCts != null) CancelRestoreSearch();
            else CancelRestoreDirLoad();
        }

        /// <summary>復元画面の部品が使えるか（トレイに隠して画面を捨てた後や、作り直した後の古い読み込みでは使わない）</summary>
        private bool RestoreUiAlive =>
            _uiBuilt && !IsDisposed && lvRestore != null && !lvRestore.IsDisposed && !cmbRestoreSnapshot.IsDisposed && !lblRestoreStatus.IsDisposed;

        /// <summary>
        /// 設定の一覧が変わったとき（追加・削除・並べ替え・編集・保存・インポート）に、復元画面の読み込み結果を捨てる。
        /// 古い一覧のまま、別の設定のコピー元へ戻してしまわないように。次に復元画面を開いたときに読み込み直す
        /// </summary>
        private void ResetRestoreView()
        {
            _restoreGen++;
            _restoreDirGen++;
            _restoreSearchGen++;
            CancelRestoreDirLoad();
            CancelRestoreSearch();
            _restoreSearchDebounce?.Stop();
            _restoreFilterDebounce?.Stop();
            _restoreTask = -1;
            _restoreTarget = null;
            _snapshots = new();
            _restoreAllEntries = new();
            _restoreSearchEntries = null;
            _restoreSearchMode = RestoreSearchMode.None;
            _restoreDirLimitReached = false;
            _restoreSearchLimitReached = false;
            _restoreDirInaccessible = 0;
            _restoreSearchInaccessible = 0;
            _restoreIsVersionSnapshot = false;
            _restoreDir = "";
            _restoreDirRoot = "";
            _restoreListRoot = "";
            if (!RestoreUiAlive) return;
            ClearRestoreList();
            lblRestoreStatus.Text = "";
        }

        private void ClearRestoreList()
        {
            bool loading = _loading;
            _loading = true;
            try
            {
                cmbRestoreSnapshot.Items.Clear();
                if (inRestoreSearch != null && !inRestoreSearch.IsDisposed) inRestoreSearch.Value = "";
                if (rowRestoreVersionMode != null && !rowRestoreVersionMode.IsDisposed) rowRestoreVersionMode.Visible = false;
                if (btnRestoreSearchCancel != null && !btnRestoreSearchCancel.IsDisposed) btnRestoreSearchCancel.Visible = false;
            }
            finally { _loading = loading; }
            _restoreAllEntries = new();
            _restoreSearchEntries = null;
            _restoreSearchMode = RestoreSearchMode.None;
            lvRestore.Items.Clear();
            lblRestorePath.Text = "";
            UpdateRestoreButtons();
        }

        private Control BuildRestore()
        {
            // 画面を作り直したので、前の画面への読み込みの結果は捨てる
            _restoreGen++;
            _restoreDirGen++;
            _restoreSearchGen++;
            DisposeRestoreBrowserResources();
            _restoreTarget = null;
            _snapshots = new();
            _restoreAllEntries = new();
            _restoreSearchEntries = null;
            _restoreSearchMode = RestoreSearchMode.None;
            _restoreDirLimitReached = false;
            _restoreSearchLimitReached = false;
            _restoreDirInaccessible = 0;
            _restoreSearchInaccessible = 0;
            _restoreIsVersionSnapshot = false;
            _restoreDir = "";
            _restoreDirRoot = "";
            _restoreListRoot = "";

            var view = new Panel { BackColor = Theme.Surface, Padding = new Padding(S(40), S(34), S(40), S(34)) };
            var header = new PageHeader(L.T("復元"), L.T("バックアップ（今の状態、または世代管理で残した前の版）から、ファイルやフォルダを戻します")) { Dock = DockStyle.Top, Height = S(72) };

            cmbRestoreSnapshot = Combo(Array.Empty<string>(), 300);
            cmbRestoreSnapshot.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbRestoreSnapshot.SelectedIndex < 0 || cmbRestoreSnapshot.SelectedIndex >= _snapshots.Count) return;
                // 前の時点の一覧を残したままにしない（読み込み中に古い項目を開いたり戻したりしないように）
                CancelRestoreDirLoad();
                CancelRestoreSearch();
                _restoreSearchDebounce?.Stop();
                _restoreFilterDebounce?.Stop();
                _restoreListRoot = "";
                _restoreAllEntries = new();
                _restoreSearchEntries = null;
                _restoreSearchMode = RestoreSearchMode.None;
                _restoreDirInaccessible = 0;
                _restoreSearchInaccessible = 0;
                _restoreIsVersionSnapshot = cmbRestoreSnapshot.SelectedIndex > 0;
                if (rowRestoreVersionMode != null && !rowRestoreVersionMode.IsDisposed)
                    rowRestoreVersionMode.Visible = _restoreIsVersionSnapshot;
                ClearRestoreSearchInput();
                lvRestore.Items.Clear();
                UpdateRestoreButtons();
                string snapshotRoot = _snapshots[cmbRestoreSnapshot.SelectedIndex].Root;
                if (_restoreIsVersionSnapshot && _restoreFlatVersionMode)
                    _ = OpenRestoreVersionFlatAsync(snapshotRoot);
                else
                    _ = OpenRestoreDirAsync(snapshotRoot, snapshotRoot);
            };
            var top = new RowPanel { Dock = DockStyle.Top, Height = S(44), BackColor = Theme.Surface };
            top.AddLeft(Label(L.T("時点"), width: L.IsEnglish ? 52 : 44)).AddLeft(cmbRestoreSnapshot)
               .AddLeft(Btn(L.T("上のフォルダへ"), Glyph.Up, click: (s, e) => GoRestoreUp()))
               .AddLeft(Btn(L.T("読み込み直す"), Glyph.Refresh, click: async (s, e) => await LoadRestoreTaskAsync(_restoreTask)));

            inRestoreSearch = new ModernInput { Height = S(36), Placeholder = L.T("ファイル・フォルダ名で絞り込み") };
            tglRestoreRecursive = Toggle(L.T("配下のフォルダも検索"));
            tglRestoreRecursive.Width = S(L.IsEnglish ? 185 : 205);
            btnRestoreSearchCancel = Btn(L.T("検索中止"), Glyph.Stop, ButtonKind.Danger, (s, e) => CancelRestoreSearchOrDirLoad());
            btnRestoreSearchCancel.Visible = false;
            var searchRow = new RowPanel { Dock = DockStyle.Top, Height = S(42), BackColor = Theme.Surface };
            searchRow.AddFill(inRestoreSearch).AddRight(btnRestoreSearchCancel).AddRight(tglRestoreRecursive);

            _restoreSearchDebounce = new System.Windows.Forms.Timer { Interval = 250 };
            _restoreSearchDebounce.Tick += (s, e) =>
            {
                _restoreSearchDebounce?.Stop();
                if (!RestoreUiAlive || _restoreDirLoading || _restoreListRoot.Length == 0) return;
                string q = inRestoreSearch.Value.Trim();
                if (NeedsAsyncRestoreSearch(q))
                    _ = RunRestoreSearchAsync(q, CurrentAsyncSearchMode());
            };
            _restoreFilterDebounce = new System.Windows.Forms.Timer { Interval = 150 };
            _restoreFilterDebounce.Tick += (s, e) =>
            {
                _restoreFilterDebounce?.Stop();
                if (!RestoreUiAlive || _restoreDirLoading || _restoreListRoot.Length == 0) return;
                RenderRestoreList();
            };
            inRestoreSearch.ValueChanged += (s, e) => { if (!_loading) OnRestoreSearchChanged(); };
            tglRestoreRecursive.CheckedChanged += (s, e) => { if (!_loading) OnRestoreSearchChanged(); };

            tglRestoreFlatVersion = Toggle(L.T("変更ファイル一覧を直接表示"));
            tglRestoreFlatVersion.Checked = _restoreFlatVersionMode;
            tglRestoreFlatVersion.Width = S(L.IsEnglish ? 240 : 240);
            tglRestoreFlatVersion.CheckedChanged += (s, e) =>
            {
                if (_loading) return;
                _restoreFlatVersionMode = tglRestoreFlatVersion.Checked;
                if (!_restoreIsVersionSnapshot || _restoreDirRoot.Length == 0) return;
                CancelRestoreDirLoad();
                CancelRestoreSearch();
                _restoreSearchDebounce?.Stop();
                _restoreFilterDebounce?.Stop();
                _restoreListRoot = "";
                _restoreAllEntries = new();
                _restoreSearchEntries = null;
                _restoreSearchMode = RestoreSearchMode.None;
                _restoreDirLimitReached = false;
                _restoreDirInaccessible = 0;
                _restoreSearchInaccessible = 0;
                lvRestore.Items.Clear();
                UpdateRestoreButtons();
                if (_restoreFlatVersionMode)
                    _ = OpenRestoreVersionFlatAsync(_restoreDirRoot);
                else
                    _ = OpenRestoreDirAsync(_restoreDirRoot, _restoreDirRoot);
            };
            rowRestoreVersionMode = new RowPanel { Dock = DockStyle.Top, Height = S(34), BackColor = Theme.Surface, Visible = false };
            rowRestoreVersionMode.AddLeft(tglRestoreFlatVersion);

            lblRestorePath = new ThemedLabel(ThemedLabel.Style.Small) { Dock = DockStyle.Top, Height = S(26) };

            var listHost = new RoundedPanel { Dock = DockStyle.Fill, FillColor = Theme.Card, BorderColor = Theme.CardBorder, Radius = 14, Padding = new Padding(S(10)) };
            var rowImages = new ImageList { ImageSize = new Size(1, S(28)) };
            lvRestore = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = true,
                BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Clickable,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                OwnerDraw = true,
                SmallImageList = rowImages,
            };
            lvRestore.Disposed += (s, e) => rowImages.Dispose();
            lvRestore.Columns.Add(L.T("名前"), S(360));
            lvRestore.Columns.Add(L.T("更新日時"), S(140));
            lvRestore.Columns.Add(L.T("サイズ"), S(90), HorizontalAlignment.Right);
            lvRestore.Columns.Add(L.T("種類"), S(80));
            lvRestore.DrawColumnHeader += lvRestore_DrawColumnHeader;
            lvRestore.DrawItem += (s, e) => e.DrawDefault = true;
            lvRestore.DrawSubItem += (s, e) => e.DrawDefault = true;
            lvRestore.ColumnClick += lvRestore_ColumnClick;
            lvRestore.Resize += (s, e) => { if (lvRestore.Columns.Count > 0) lvRestore.Columns[^1].Width = -2; };
            lvRestore.DoubleClick += (s, e) =>
            {
                // 開くフォルダは、一覧に出している時点のフォルダの中として扱う
                if (_restoreListRoot.Length > 0 && lvRestore.SelectedItems.Count == 1 &&
                    lvRestore.SelectedItems[0].Tag is RestoreEntry { IsDirectory: true } d)
                {
                    ClearRestoreSearchInput();
                    _restoreSearchEntries = null;
                    _restoreSearchMode = RestoreSearchMode.None;
                    _ = OpenRestoreDirAsync(d.FullPath, _restoreListRoot);
                }
            };
            lvRestore.SelectedIndexChanged += (s, e) => UpdateRestoreButtons();
            DarkScrollbars(lvRestore);
            listHost.Controls.Add(lvRestore);

            btnRestoreOriginal = Btn(L.T("元の場所に戻す"), Glyph.Sync, ButtonKind.Primary, async (s, e) => await RestoreSelectedAsync(toOriginal: true));
            btnRestoreElsewhere = Btn(L.T("別のフォルダに戻す"), Glyph.Folder, click: async (s, e) => await RestoreSelectedAsync(toOriginal: false));
            btnRestoreVersions = Btn(L.T("このファイルの版"), Glyph.History, click: async (s, e) => await ShowFileVersionsAsync());
            btnRestoreCancel = Btn(L.IsEnglish ? "Cancel" : "中止", Glyph.Stop, ButtonKind.Danger, (s, e) => _restoreCts?.Cancel());
            btnRestoreCancel.Visible = false;
            var bottom = new RowPanel { Dock = DockStyle.Bottom, Height = S(52), BackColor = Theme.Surface, Padding = new Padding(0, S(12), 0, 0) };
            bottom.AddLeft(btnRestoreOriginal).AddLeft(btnRestoreElsewhere).AddLeft(btnRestoreVersions).AddRight(btnRestoreCancel);
            lblRestoreStatus = new ThemedLabel(ThemedLabel.Style.Small) { Dock = DockStyle.Bottom, Height = S(26) };

            var spacer = new Panel { Dock = DockStyle.Top, Height = S(8), BackColor = Theme.Surface };

            // ドッキングは後から追加したものが先に配置される
            view.Controls.Add(listHost);
            view.Controls.Add(spacer);
            view.Controls.Add(lblRestorePath);
            view.Controls.Add(rowRestoreVersionMode);
            view.Controls.Add(searchRow);
            view.Controls.Add(top);
            view.Controls.Add(header);
            view.Controls.Add(lblRestoreStatus);
            view.Controls.Add(bottom);
            UpdateRestoreButtons();
            return view;
        }

        private void ClearRestoreSearchInput()
        {
            if (inRestoreSearch == null || inRestoreSearch.IsDisposed) return;
            bool loading = _loading;
            _loading = true;
            try { inRestoreSearch.Value = ""; }
            finally { _loading = loading; }
        }

        private void lvRestore_DrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var brush = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(brush, e.Bounds);
            using (var pen = new Pen(Theme.Separator))
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            bool active = e.ColumnIndex == (int)_restoreSortColumn;
            bool rightAlign = e.Header?.TextAlign == HorizontalAlignment.Right;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                        (rightAlign ? TextFormatFlags.Right : TextFormatFlags.Left);

            var textRect = Rectangle.Inflate(e.Bounds, -S(6), 0);
            if (active)
            {
                int iconW = S(16);
                if (rightAlign)
                {
                    textRect = new Rectangle(textRect.X, textRect.Y, Math.Max(0, textRect.Width - iconW), textRect.Height);
                    Theme.DrawGlyph(e.Graphics, _restoreSortAscending ? Glyph.Up : Glyph.Down, 8.5f, Theme.Accent,
                        new Rectangle(e.Bounds.Right - iconW - S(4), e.Bounds.Y, iconW, e.Bounds.Height));
                }
                else
                {
                    string title = e.Header?.Text ?? "";
                    int textW = Math.Min(textRect.Width - iconW, TextRenderer.MeasureText(title, Theme.Small).Width);
                    textRect = new Rectangle(textRect.X, textRect.Y, Math.Max(0, textRect.Width - iconW), textRect.Height);
                    Theme.DrawGlyph(e.Graphics, _restoreSortAscending ? Glyph.Up : Glyph.Down, 8.5f, Theme.Accent,
                        new Rectangle(textRect.X + Math.Max(0, textW) + S(2), e.Bounds.Y, iconW, e.Bounds.Height));
                }
            }

            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", Theme.Small, textRect, active ? Theme.Text : Theme.TextMuted, flags);
        }

        private void lvRestore_ColumnClick(object? sender, ColumnClickEventArgs e)
        {
            if (e.Column < 0 || e.Column > 3) return;
            var clicked = (RestoreSortColumn)e.Column;
            (_restoreSortColumn, _restoreSortAscending) = RestoreBrowser.NextSort(_restoreSortColumn, _restoreSortAscending, clicked);
            if (!_restoreDirLoading && _restoreListRoot.Length > 0 && _restoreSearchCts == null && _restoreSearchDebounce?.Enabled != true)
                RenderRestoreList();
            lvRestore.Invalidate();
        }

        private bool NeedsAsyncRestoreSearch(string query)
        {
            if (query.Length == 0) return false;
            bool inFlatVersion = _restoreIsVersionSnapshot && _restoreFlatVersionMode;
            if (inFlatVersion) return _restoreDirLimitReached;
            if (tglRestoreRecursive.Checked) return true;
            return _restoreDirLimitReached;
        }

        private RestoreSearchMode CurrentAsyncSearchMode()
        {
            bool inFlatVersion = _restoreIsVersionSnapshot && _restoreFlatVersionMode;
            if (inFlatVersion) return RestoreSearchMode.FlatVersion;
            return tglRestoreRecursive.Checked ? RestoreSearchMode.Recursive : RestoreSearchMode.CurrentDir;
        }

        private void OnRestoreSearchChanged()
        {
            _restoreSearchDebounce?.Stop();
            _restoreFilterDebounce?.Stop();
            if (!RestoreUiAlive) return;

            // 検索欄の変更では進行中の検索だけを中止する（フォルダ・変更ファイル一覧の読み込み自体は中止しない）
            _restoreSearchGen++;
            CancelRestoreSearch();
            _restoreSearchEntries = null;
            _restoreSearchMode = RestoreSearchMode.None;
            _restoreSearchLimitReached = false;
            _restoreSearchInaccessible = 0;

            // 読み込み中なら入力を保持したまま完了時の反映に任せる（別フォルダの古い一覧を再描画しない）
            if (_restoreDirLoading || _restoreListRoot.Length == 0)
                return;

            btnRestoreSearchCancel.Visible = false;
            btnRestoreSearchCancel.Parent?.PerformLayout();

            string query = inRestoreSearch.Value.Trim();
            if (NeedsAsyncRestoreSearch(query))
            {
                // 配下検索や上限超過フォルダの検索は、連続入力をまとめて非同期実行する
                _restoreSearchDebounce?.Start();
                return;
            }

            if (_restoreAllEntries.Count > RestoreFilterDebounceThreshold && _restoreFilterDebounce != null)
            {
                // 件数が多いフォルダの即時フィルタは遅延実行し、1 文字ごとの再構築で UI が止まらないようにする
                _restoreFilterDebounce.Start();
                return;
            }

            RenderRestoreList();
        }

        private void ApplyRestoreAfterDirLoaded()
        {
            string query = inRestoreSearch.Value.Trim();
            if (NeedsAsyncRestoreSearch(query))
            {
                _restoreSearchEntries = null;
                _restoreSearchMode = RestoreSearchMode.None;
                _restoreSearchLimitReached = false;
                _restoreSearchInaccessible = 0;
                lvRestore.Items.Clear();
                UpdateRestoreButtons();
                _ = RunRestoreSearchAsync(query, CurrentAsyncSearchMode());
                return;
            }

            RenderRestoreList();
        }

        private async Task RunRestoreSearchAsync(string query, RestoreSearchMode mode)
        {
            if (!RestoreUiAlive || _restoreDirLoading || _restoreListRoot.Length == 0 || _restoreDir.Length == 0 || query.Length == 0) return;

            int loadGen = _restoreGen, dirGen = _restoreDirGen, searchGen = ++_restoreSearchGen;
            CancelRestoreSearch();
            using var cts = new CancellationTokenSource();
            _restoreSearchCts = cts;
            string searchBase = _restoreDir;
            string listRoot = _restoreListRoot;

            btnRestoreSearchCancel.Visible = true;
            btnRestoreSearchCancel.Parent?.PerformLayout();
            SetRestoreStatus(mode switch
            {
                RestoreSearchMode.Recursive => L.T("配下のフォルダを検索しています…"),
                RestoreSearchMode.FlatVersion => L.T("変更ファイルを検索しています…"),
                _ => L.T("このフォルダを検索しています…"),
            });

            RestoreListResult? result = null;
            string? error = null;
            bool cancelled = false;
            try
            {
                var token = cts.Token;
                result = mode switch
                {
                    RestoreSearchMode.Recursive => await Task.Run(() => RestoreBrowser.SearchRecursive(searchBase, listRoot, query, MaxRestoreListItems, token), token),
                    RestoreSearchMode.FlatVersion => await Task.Run(() => RestoreBrowser.SearchRecursive(listRoot, listRoot, query, MaxRestoreListItems, token, includeDirectories: false), token),
                    _ => await Task.Run(() => RestoreBrowser.SearchDirectory(searchBase, listRoot, query, MaxRestoreListItems, token), token),
                };
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_restoreSearchCts, cts))
                    _restoreSearchCts = null;
            }

            if (loadGen != _restoreGen || dirGen != _restoreDirGen || searchGen != _restoreSearchGen || !RestoreUiAlive)
                return;

            btnRestoreSearchCancel.Visible = false;
            btnRestoreSearchCancel.Parent?.PerformLayout();
            if (cancelled)
            {
                SetRestoreStatus(L.T("検索を中止しました"));
                return;
            }
            if (error != null || result == null)
            {
                SetRestoreStatus(L.F("検索できませんでした: {0}", error ?? ""));
                return;
            }

            _restoreSearchEntries = result.Entries;
            _restoreSearchMode = mode;
            _restoreSearchLimitReached = result.LimitReached;
            _restoreSearchInaccessible = result.InaccessibleCount;
            RenderRestoreList();
        }

        private string FirstRestoreKey()
        {
            int i = _tasks.FindIndex(t => !string.IsNullOrWhiteSpace(t.Destination));
            return i >= 0 ? $"task:{i}" : "";
        }

        private List<SideEntry> RestoreSideEntries()
        {
            var entries = new List<SideEntry> { SideEntry.Header(L.T("戻すバックアップを選ぶ")) };
            for (int i = 0; i < _tasks.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(_tasks[i].Destination)) continue;
                entries.Add(new SideEntry
                {
                    Key = $"task:{i}",
                    Glyph = Glyph.Drive,
                    Text = ShortTaskLabel(_tasks[i]),
                    Tooltip = TaskLabel(_tasks[i]),
                });
            }
            if (entries.Count == 1)
                entries.Add(SideEntry.Info(Glyph.Info, L.T("設定がありません"), ""));
            return entries;
        }

        private async Task LoadRestoreTaskAsync(int index)
        {
            if (index < 0 || index >= _tasks.Count || !RestoreUiAlive) return;
            int gen = ++_restoreGen;
            _restoreDirGen++;
            _restoreSearchGen++;
            CancelRestoreDirLoad();
            CancelRestoreSearch();
            _restoreSearchDebounce?.Stop();
            _restoreFilterDebounce?.Stop();
            var task = _tasks[index];
            var target = new RestoreService.RestoreTarget(index, task.Source, task.Destination);
            _restoreTask = index;
            _restoreTarget = null;
            _snapshots = new();
            _restoreDirInaccessible = 0;
            _restoreSearchInaccessible = 0;
            _restoreIsVersionSnapshot = false;
            _restoreDir = "";
            _restoreDirRoot = "";
            _restoreListRoot = "";
            ClearRestoreList();
            lblRestoreStatus.Text = L.T("読み込んでいます…");

            // 結果はいったんローカル変数で受け取り、別の設定に切り替わっていない・画面を作り直していないことを確かめてから反映する
            List<RestoreService.Snapshot> snapshots;
            string? error = null;
            try
            {
                snapshots = await Task.Run(() => RestoreService.ListSnapshots(target.Destination));
            }
            catch (Exception ex)
            {
                snapshots = new();
                error = ex.Message;
            }
            if (gen != _restoreGen || !RestoreUiAlive) return;

            _restoreTarget = target;
            _snapshots = snapshots;
            if (error != null)
            {
                lblRestoreStatus.Text = L.F("コピー先を読めません: {0}", error);
                UpdateRestoreButtons();
                return;
            }

            bool loading = _loading;
            _loading = true;
            try
            {
                foreach (var snap in snapshots) cmbRestoreSnapshot.Items.Add(snap.Label);
                if (snapshots.Count > 0) cmbRestoreSnapshot.SelectedIndex = 0;
            }
            finally
            {
                _loading = loading;
            }

            if (snapshots.Count > 0)
                await OpenRestoreDirAsync(snapshots[0].Root, snapshots[0].Root);
        }

        /// <summary>世代フォルダ内の変更ファイルを、中間フォルダを辿らず一覧に出す</summary>
        private async Task OpenRestoreVersionFlatAsync(string root)
        {
            if (!RestoreUiAlive || root.Length == 0) return;
            int loadGen = _restoreGen, dirGen = ++_restoreDirGen;
            _restoreSearchGen++;
            _restoreSearchDebounce?.Stop();
            _restoreFilterDebounce?.Stop();
            CancelRestoreDirLoad();
            CancelRestoreSearch();
            using var cts = new CancellationTokenSource();
            _restoreDirCts = cts;
            _restoreDirLoading = true;

            _restoreDir = root;
            _restoreDirRoot = root;
            _restoreListRoot = "";
            _restoreAllEntries = new();
            _restoreSearchEntries = null;
            _restoreSearchMode = RestoreSearchMode.None;
            _restoreDirLimitReached = false;
            _restoreSearchLimitReached = false;
            _restoreDirInaccessible = 0;
            _restoreSearchInaccessible = 0;
            lvRestore.Items.Clear();
            UpdateRestoreButtons();
            lblRestorePath.Text = L.F("{0}（変更ファイル一覧）", root);
            btnRestoreSearchCancel.Visible = true;
            btnRestoreSearchCancel.Parent?.PerformLayout();
            lblRestoreStatus.Text = L.T("変更ファイルを読み込んでいます…");

            RestoreListResult? result = null;
            string? error = null;
            bool cancelled = false;
            try
            {
                var token = cts.Token;
                result = await Task.Run(() => RestoreBrowser.ListVersionChangedFiles(root, MaxRestoreListItems, token), token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_restoreDirCts, cts))
                {
                    _restoreDirCts = null;
                    _restoreDirLoading = false;
                }
            }

            if (loadGen != _restoreGen || dirGen != _restoreDirGen || !RestoreUiAlive) return;

            btnRestoreSearchCancel.Visible = false;
            btnRestoreSearchCancel.Parent?.PerformLayout();
            if (cancelled)
            {
                _restoreListRoot = "";
                _restoreAllEntries = new();
                _restoreDirLimitReached = false;
                _restoreDirInaccessible = 0;
                lvRestore.Items.Clear();
                SetRestoreStatus(L.T("読み込みを中止しました"));
                UpdateRestoreButtons();
                return;
            }
            if (error != null || result == null)
            {
                _restoreListRoot = "";
                _restoreAllEntries = new();
                lvRestore.Items.Clear();
                lblRestoreStatus.Text = L.F("フォルダを読めません: {0}", error ?? "");
                UpdateRestoreButtons();
                return;
            }

            _restoreListRoot = root;
            _restoreAllEntries = result.Entries;
            _restoreDirLimitReached = result.LimitReached;
            _restoreDirInaccessible = result.InaccessibleCount;
            ApplyRestoreAfterDirLoaded();
        }

        /// <summary>root（時点のフォルダ）の中の dir を一覧に出す。root は、一覧の項目を戻すときの時点のフォルダになる</summary>
        private async Task OpenRestoreDirAsync(string dir, string root)
        {
            if (!RestoreUiAlive || root.Length == 0 || !BackupManager.IsSameOrInside(dir, root)) return;
            int loadGen = _restoreGen, dirGen = ++_restoreDirGen;
            _restoreSearchGen++;
            _restoreSearchDebounce?.Stop();
            _restoreFilterDebounce?.Stop();
            CancelRestoreDirLoad();
            CancelRestoreSearch();
            using var cts = new CancellationTokenSource();
            _restoreDirCts = cts;
            _restoreDirLoading = true;

            _restoreDir = dir;
            _restoreDirRoot = root;
            _restoreSearchEntries = null;
            _restoreSearchMode = RestoreSearchMode.None;
            _restoreSearchLimitReached = false;
            _restoreDirInaccessible = 0;
            _restoreSearchInaccessible = 0;
            btnRestoreSearchCancel.Visible = false;
            btnRestoreSearchCancel.Parent?.PerformLayout();
            string rel = Path.GetRelativePath(root, dir);
            lblRestorePath.Text = rel == "." ? $"{root}" : $"{root}  ›  {rel.Replace("\\", "  ›  ")}";
            lblRestoreStatus.Text = L.T("読み込んでいます…");

            RestoreListResult? result = null;
            string? error = null;
            try
            {
                var token = cts.Token;
                result = await Task.Run(() => RestoreBrowser.ListDirectory(dir, root, MaxRestoreListItems, token), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_restoreDirCts, cts))
                {
                    _restoreDirCts = null;
                    _restoreDirLoading = false;
                }
            }
            // 読み込んでいる間に、別のフォルダ・時点・設定を開いた、または画面を捨てた・作り直した場合は反映しない
            if (loadGen != _restoreGen || dirGen != _restoreDirGen || !RestoreUiAlive) return;

            if (error != null || result == null)
            {
                _restoreListRoot = "";
                _restoreAllEntries = new();
                lvRestore.Items.Clear();
                lblRestoreStatus.Text = L.F("フォルダを読めません: {0}", error ?? "");
                UpdateRestoreButtons();
                return;
            }

            // 一覧の項目がどの時点のものかを覚えておく（戻すときは、時点の選択ではなく、一覧の時点を使う）
            _restoreListRoot = root;
            _restoreAllEntries = result.Entries;
            _restoreDirLimitReached = result.LimitReached;
            _restoreDirInaccessible = result.InaccessibleCount;
            ApplyRestoreAfterDirLoaded();
        }

        private void RenderRestoreList()
        {
            if (!RestoreUiAlive) return;

            bool hasSearchEntries = _restoreSearchEntries != null;
            bool inFlatVersion = _restoreIsVersionSnapshot && _restoreFlatVersionMode && _restoreSearchMode != RestoreSearchMode.Recursive;
            string query = inRestoreSearch.Value.Trim();

            IEnumerable<RestoreEntry> source = hasSearchEntries ? _restoreSearchEntries! : _restoreAllEntries;
            List<RestoreEntry> filtered = (!hasSearchEntries && query.Length > 0)
                ? RestoreBrowser.Filter(source, query)
                : source.ToList();
            List<RestoreEntry> sorted = RestoreBrowser.Sort(filtered, _restoreSortColumn, _restoreSortAscending, foldersFirst: true);

            lvRestore.BeginUpdate();
            try
            {
                lvRestore.Items.Clear();
                if (sorted.Count > 0)
                {
                    var items = new ListViewItem[sorted.Count];
                    for (int i = 0; i < sorted.Count; i++)
                    {
                        var e = sorted[i];
                        var item = new ListViewItem(e.DisplayPath) { Tag = e };
                        item.SubItems.Add(e.LastWriteTime == DateTime.MinValue ? "—" : e.LastWriteTime.ToString("yyyy/MM/dd HH:mm"));
                        item.SubItems.Add(e.IsDirectory ? "" : FormatBytes(e.Size));
                        item.SubItems.Add(RestoreBrowser.DisplayType(e));
                        items[i] = item;
                    }
                    lvRestore.Items.AddRange(items);
                }
            }
            finally
            {
                lvRestore.EndUpdate();
            }

            int files = sorted.Count(e => !e.IsDirectory), dirs = sorted.Count - files;
            if (hasSearchEntries && _restoreSearchMode == RestoreSearchMode.Recursive)
            {
                string status = L.F("配下検索の結果: フォルダ {0:N0} 個、ファイル {1:N0} 個", dirs, files);
                if (_restoreSearchLimitReached)
                    status += L.F("（上限 {0:N0} 件に達したため検索を打ち切りました）", MaxRestoreListItems);
                if (_restoreSearchInaccessible > 0)
                    status += L.F("（読めないフォルダ {0:N0} 件をスキップ）", _restoreSearchInaccessible);
                lblRestoreStatus.Text = status;
            }
            else if (hasSearchEntries && _restoreSearchMode == RestoreSearchMode.CurrentDir)
            {
                string status = L.F("絞り込み結果: フォルダ {0:N0} 個、ファイル {1:N0} 個", dirs, files);
                if (_restoreSearchLimitReached)
                    status += L.F("（上限 {0:N0} 件に達したため検索を打ち切りました）", MaxRestoreListItems);
                lblRestoreStatus.Text = status;
            }
            else if (hasSearchEntries && _restoreSearchMode == RestoreSearchMode.FlatVersion)
            {
                string status = L.F("変更ファイル（検索結果）: {0:N0} 個", files);
                if (_restoreSearchLimitReached)
                    status += L.F("（上限 {0:N0} 件に達したため検索を打ち切りました）", MaxRestoreListItems);
                if (_restoreSearchInaccessible > 0)
                    status += L.F("（読めないフォルダ {0:N0} 件をスキップ）", _restoreSearchInaccessible);
                lblRestoreStatus.Text = status;
            }
            else if (inFlatVersion)
            {
                string status = query.Length > 0
                    ? L.F("変更ファイル（絞り込み）: {0:N0} / {1:N0} 個", sorted.Count, _restoreAllEntries.Count)
                    : L.F("この版の変更ファイル: {0:N0} 個", files);
                if (_restoreDirLimitReached)
                    status += L.F("（上限 {0:N0} 件まで表示）", MaxRestoreListItems);
                if (_restoreDirInaccessible > 0)
                    status += L.F("（読めないフォルダ {0:N0} 件をスキップ）", _restoreDirInaccessible);
                lblRestoreStatus.Text = status;
            }
            else if (query.Length > 0)
            {
                string status = L.F("絞り込み結果: フォルダ {0:N0} 個、ファイル {1:N0} 個（全 {2:N0} 件中）", dirs, files, _restoreAllEntries.Count);
                if (_restoreDirLimitReached)
                    status += L.F("（上限 {0:N0} 件まで表示）", MaxRestoreListItems);
                lblRestoreStatus.Text = status;
            }
            else
            {
                lblRestoreStatus.Text = L.F("フォルダ {0:N0} 個、ファイル {1:N0} 個", dirs, files) +
                                        (_restoreDirLimitReached ? L.F("（先頭の {0:N0} 個だけ表示。フォルダごと戻すとすべて戻します）", MaxRestoreListItems) : "") +
                                        L.T("。フォルダはダブルクリックで開きます。Ctrl / Shift で複数選べます");
            }

            UpdateRestoreButtons();
        }

        private void GoRestoreUp()
        {
            string root = _restoreDirRoot;
            if (_restoreDir.Length == 0 || root.Length == 0) return;
            if (_restoreIsVersionSnapshot && _restoreFlatVersionMode)
            {
                if (tglRestoreFlatVersion != null && !tglRestoreFlatVersion.IsDisposed)
                    tglRestoreFlatVersion.Checked = false;
                return;
            }
            if (string.Equals(Path.GetFullPath(_restoreDir).TrimEnd('\\'), Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            string? parent = Path.GetDirectoryName(Path.GetFullPath(_restoreDir).TrimEnd('\\'));
            if (parent != null)
            {
                ClearRestoreSearchInput();
                _restoreSearchEntries = null;
                _restoreSearchMode = RestoreSearchMode.None;
                _ = OpenRestoreDirAsync(parent, root);
            }
        }

        private void UpdateRestoreButtons()
        {
            if (lvRestore == null || lvRestore.IsDisposed) return;
            int n = lvRestore.SelectedItems.Count;
            bool canRestore = !_restoring && n > 0 && _restoreTarget != null && _restoreListRoot.Length > 0;
            btnRestoreOriginal.Enabled = canRestore;
            btnRestoreElsewhere.Enabled = canRestore;
            btnRestoreVersions.Enabled = canRestore && n == 1 && lvRestore.SelectedItems[0].Tag is RestoreEntry { IsDirectory: false };
            btnRestoreCancel.Visible = _restoring;
        }

        private void SetRestoreStatus(string text)
        {
            if (lblRestoreStatus != null && !lblRestoreStatus.IsDisposed) lblRestoreStatus.Text = text;
        }

        /// <summary>
        /// 一覧を読み込んだ設定が、今も同じ位置に同じ内容であるか確かめる。
        /// 並べ替え・削除・編集で変わっていれば、戻さずに一覧を読み込み直す（別の設定のコピー元へ戻さないように）
        /// </summary>
        private bool EnsureRestoreTargetCurrent([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out RestoreService.RestoreTarget? target)
        {
            target = _restoreTarget;
            if (target != null && target.Matches(_tasks)) return true;

            MessageBox.Show(L.T("バックアップ設定が変わったため、一覧を読み込み直します。戻すものを、もう一度選んでください。"),
                L.T("復元"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            ResetRestoreView();
            if (_uiBuilt && _page == "restore") Navigate("restore", null);
            target = null;
            return false;
        }

        private async Task RestoreSelectedAsync(bool toOriginal)
        {
            if (!RestoreUiAlive || _restoring || lvRestore.SelectedItems.Count == 0) return;
            if (!EnsureRestoreTargetCurrent(out var target)) return;
            var items = lvRestore.SelectedItems.Cast<ListViewItem>().Select(i => ((RestoreEntry)i.Tag!).FullPath).ToList();
            await RunRestoreAsync(items, _restoreListRoot, target, toOriginal);
        }

        /// <summary>復元を始めてよいか（バックアップ・暗号化アーカイブの作成と同時に行わない）。だめなら知らせて false</summary>
        private bool CanStartRestore()
        {
            if (!_backupRunning && !_startingBackup && !_archiving) return true;
            MessageBox.Show(L.T("バックアップまたは暗号化アーカイブの作成中は戻せません。終わってからもう一度お試しください。"),
                L.T("確認"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        private async Task RunRestoreAsync(List<string> items, string snapshotRoot, RestoreService.RestoreTarget restoreTarget, bool toOriginal)
        {
            if (_restoring || snapshotRoot.Length == 0) return;
            if (!CanStartRestore()) return;

            // 時点のフォルダは、読み込んだ設定のコピー先の中のはず。違えば（設定が変わった・読み込みが食い違った）戻さない
            if (!restoreTarget.Matches(_tasks) || !RestoreService.SnapshotBelongsTo(snapshotRoot, restoreTarget.Destination))
            {
                MessageBox.Show(L.T("バックアップ設定が変わったため、一覧を読み込み直します。戻すものを、もう一度選んでください。"),
                    L.T("復元"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                ResetRestoreView();
                if (_uiBuilt && _page == "restore") Navigate("restore", null);
                return;
            }

            string target;
            if (toOriginal)
            {
                // バックアップは保存済みの設定で作られている。画面で編集しただけ（未保存）のコピー元は、
                // このバックアップの「元の場所」とは限らないので戻さない
                bool saved;
                try { saved = restoreTarget.IsSaved(ConfigStore.LoadTasks()); }
                catch (Exception ex) { Logger.Warn($"保存済みのバックアップ設定を読めませんでした: {ex.Message}"); saved = false; }
                if (!saved)
                {
                    MessageBox.Show(L.T("この設定には保存されていない変更があるため、元の場所に戻せません。「バックアップ」で変更を保存するか取り消してから、もう一度お試しください（「別のフォルダに戻す」は使えます）。"),
                        L.T("元の場所に戻す"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                target = restoreTarget.Source;
                string what = items.Count == 1 ? Path.GetFileName(items[0]) : L.F("{0} 個の項目", items.Count);
                var answer = MessageBox.Show(
                    L.F("{0} を元の場所に戻します。\n\n戻す先: {1}\n\n" +
                    "戻す先に同じ名前のファイルがある場合は、上書きせずに「名前 (復元前 日時)」に名前を変えて残します。\n" +
                    "NAS 向けに名前を変換して保存したファイル（~識別子 付き）は、変換後の名前で戻ります。\n\n続けますか？", what, target),
                    L.T("元の場所に戻す"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (answer != DialogResult.OK) return;
            }
            else
            {
                using var dialog = new FolderBrowserDialog { Description = L.T("戻す先のフォルダを選んでください") };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                target = dialog.SelectedPath;
            }

            // 確認している間に（トレイのメニューなどから）バックアップが始まった、設定が変わった場合は戻さない
            if (_restoring || !CanStartRestore()) return;
            if (!restoreTarget.Matches(_tasks))
            {
                MessageBox.Show(L.T("バックアップ設定が変わったため、一覧を読み込み直します。戻すものを、もう一度選んでください。"),
                    L.T("復元"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                ResetRestoreView();
                if (_uiBuilt && _page == "restore") Navigate("restore", null);
                return;
            }

            _restoring = true;
            _restoreCts = new CancellationTokenSource();
            UpdateRestoreButtons();
            var progress = new Progress<string>(rel => SetRestoreStatus(L.F("戻しています: {0}", rel)));
            try
            {
                var token = _restoreCts.Token;
                // スケジュールによる自動実行（別のプロセス）とも重ならないようにする。
                // ロックはスレッドに紐づくので、取得と解放を同じスレッド（Task.Run の中）で行う
                var outcome = await Task.Run(() =>
                {
                    using var runLock = RunLock.TryAcquire();
                    if (!runLock.Acquired) return null;
                    return RestoreService.Restore(items, snapshotRoot, target, keepExisting: true, token, progress);
                });
                if (outcome == null)
                {
                    string busy = L.T("別のバックアップ（スケジュールによる自動実行など）が実行中のため、戻せませんでした。終わってからもう一度お試しください。");
                    SetRestoreStatus(busy);
                    MessageBox.Show(busy, L.T("復元"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                string summary = L.F("{0:N0} 個のファイルを戻しました（{1}）", outcome.Files, FormatBytes(outcome.Bytes)) +
                                 (outcome.Renamed > 0 ? L.F("。既にあった {0:N0} 個は名前を変えて残しました", outcome.Renamed) : "") +
                                 (outcome.SkippedLinks > 0 ? L.F("。リンク（ジャンクションなど）{0:N0} 個は戻さずにスキップしました", outcome.SkippedLinks) : "") +
                                 (outcome.Errors > 0 ? L.F("。エラー {0:N0} 件", outcome.Errors) : "");
                SetRestoreStatus(summary);
                if (outcome.Errors > 0)
                    MessageBox.Show(L.T("一部を戻せませんでした:\n\n") + string.Join("\n", outcome.ErrorMessages.Take(15)) +
                                    (outcome.ErrorMessages.Count > 15 ? L.T("\n…（詳しくはログを確認してください）") : ""),
                        L.T("復元"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else if (MessageBox.Show(L.F("{0}。\n\n戻した先のフォルダを開きますか？", summary), L.T("復元"),
                             MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    OpenFolder(NetworkPaths.Resolve(target));
            }
            catch (OperationCanceledException)
            {
                SetRestoreStatus(L.T("中止しました（それまでに戻したファイルはそのまま残っています）"));
            }
            catch (Exception ex)
            {
                SetRestoreStatus(L.F("戻せませんでした: {0}", ex.Message));
                ShowError(L.T("復元に失敗しました"), ex);
            }
            finally
            {
                _restoring = false;
                _restoreCts?.Dispose();
                _restoreCts = null;
                UpdateRestoreButtons();
            }

            if (!Visible) ReleaseUiIfIdle();   // 戻している間にトレイに隠していれば、画面を捨ててメモリを返す
        }

        /// <summary>選んだファイルの、今のバックアップと前の版の一覧を出し、選んだ版を戻す</summary>
        private async Task ShowFileVersionsAsync()
        {
            if (!RestoreUiAlive || _restoring || lvRestore.SelectedItems.Count != 1 || lvRestore.SelectedItems[0].Tag is not RestoreEntry { IsDirectory: false } file) return;
            if (!EnsureRestoreTargetCurrent(out var restoreTarget)) return;
            string listRoot = _restoreListRoot;
            if (listRoot.Length == 0) return;
            int gen = _restoreGen;
            string rel = Path.GetRelativePath(listRoot, file.FullPath);

            // NAS では版を探すのに時間がかかるので、UI スレッドを止めずに探す
            btnRestoreVersions.Enabled = false;
            SetRestoreStatus(L.T("読み込んでいます…"));
            List<(RestoreService.Snapshot Snapshot, FileInfo File)> versions;
            try
            {
                versions = await Task.Run(() => RestoreService.FindVersionsOf(restoreTarget.Destination, rel));
            }
            catch (Exception ex)
            {
                if (gen == _restoreGen && RestoreUiAlive)
                {
                    SetRestoreStatus(L.F("版を読めません: {0}", ex.Message));
                    UpdateRestoreButtons();
                }
                return;
            }
            if (gen != _restoreGen || !RestoreUiAlive) return;
            SetRestoreStatus("");
            UpdateRestoreButtons();

            using var dialog = new Form
            {
                Text = L.F("{0} の版", file.Name),
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(S(640), S(380)),
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                Icon = _appIcon,
                Padding = new Padding(S(14)),
            };
            var list = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
            };
            list.Columns.Add(L.T("時点"), S(220));
            list.Columns.Add(L.T("ファイルの更新日時"), S(160));
            list.Columns.Add(L.T("サイズ"), S(100), HorizontalAlignment.Right);
            foreach (var (snap, f) in versions)
            {
                var item = new ListViewItem(snap.Label) { Tag = (snap, f) };
                item.SubItems.Add(f.LastWriteTime.ToString("yyyy/MM/dd HH:mm:ss"));
                item.SubItems.Add(FormatBytes(f.Length));
                list.Items.Add(item);
            }
            if (list.Items.Count > 0) list.Items[0].Selected = true;

            var buttons = new RowPanel { Dock = DockStyle.Bottom, Height = S(50), BackColor = Theme.Surface, Padding = new Padding(0, S(10), 0, 0) };
            (RestoreService.Snapshot Snap, FileInfo File)? chosen = null;
            bool toOriginal = true;
            buttons.AddLeft(Btn(L.T("この版を元の場所に戻す"), Glyph.Sync, ButtonKind.Primary, (s, e) =>
            {
                if (list.SelectedItems.Count == 1) { chosen = ((RestoreService.Snapshot, FileInfo))list.SelectedItems[0].Tag!; toOriginal = true; dialog.Close(); }
            }));
            buttons.AddLeft(Btn(L.T("別のフォルダに戻す"), Glyph.Folder, click: (s, e) =>
            {
                if (list.SelectedItems.Count == 1) { chosen = ((RestoreService.Snapshot, FileInfo))list.SelectedItems[0].Tag!; toOriginal = false; dialog.Close(); }
            }));
            buttons.AddRight(Btn(L.T("閉じる"), Glyph.Cancel, click: (s, e) => dialog.Close()));
            var note = new ThemedLabel(ThemedLabel.Style.Small)
            {
                Dock = DockStyle.Top,
                Height = S(44),
                Text = L.F("{0}\n「○○ より前の版」は、その日時のバックアップで上書き・削除される前の内容です", rel),
            };
            dialog.Controls.Add(list);
            dialog.Controls.Add(note);
            dialog.Controls.Add(buttons);
            dialog.ShowDialog(this);

            if (chosen is { } c)
                await RunRestoreAsync(new List<string> { c.File.FullName }, c.Snap.Root, restoreTarget, toOriginal);
        }

    }
}
