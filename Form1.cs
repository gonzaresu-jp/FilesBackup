using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using FilesBackup.Models;
using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    public partial class Form1 : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string? pszSubIdList);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const string GitHubUrl = "https://github.com/gonzaresu-jp/FilesBackup";

        private static string[] IgnoreKindLabels => new[] { L.T("パス"), L.T("拡張子"), L.T("ワイルドカード"), L.T("フォルダ名") };

        // ---- 起動モード ----
        private readonly string? _screenshotDir;
        private bool _allowVisible;                 // false の間はウィンドウを出さない（トレイ常駐で起動したとき）
        private bool _uiBuilt;                      // 画面の部品を作ってあるか（トレイ常駐中は作らずメモリを節約する）
        private bool _trayHintShown;
        private Action? _balloonAction;             // 通知をクリックしたときの動作
        private readonly System.Windows.Forms.Timer _startupTimer = new() { Interval = 1500 };
        private readonly System.Windows.Forms.Timer _trimTimer = new() { Interval = 60 * 60 * 1000 };
        private readonly System.Windows.Forms.Timer _runUiTimer = new() { Interval = 1000 };
        private readonly System.Windows.Forms.Timer _externalPollTimer = new() { Interval = 2000 };

        // ---- アプリ設定 ----
        private AppSettings _appSettings = new();
        private ToggleSwitch tglStartup = null!;

        // ---- 骨組み ----
        private NavRail rail = null!;
        private SideList side = null!;
        private RoundedPanel surface = null!;
        private readonly Dictionary<string, Control> _views = new();
        private NotifyIcon trayIcon = null!;
        private ToolStripMenuItem trayCancelItem = null!;
        private readonly Icon _appIcon = Theme.CreateAppIcon();

        private string _page = "backup";
        private string _sideKey = "overview";

        // ---- データ（画面とは別に保持し、テーマ切替で画面を作り直しても消えない）----
        private List<BackupTask> _tasks = new();
        private List<IgnoreRuleEntry> _ignore = new();
        private BackupOptions _options = new();
        private ScheduleConfig _schedule = new();
        private List<BackupResult> _history = new();
        private SchedulerService.TaskStatusInfo? _taskStatus;
        private bool _tasksDirty, _ignoreDirty, _scheduleDirty;
        private bool _loading;
        private int _taskIndex = -1;

        // ---- 実行中 ----
        private bool _startingBackup;
        private bool _backupRunning;
        private bool _runningDryRun;
        private CancellationTokenSource? _cts;
        private BackupManager? _currentManager;
        private RunLock? _runLock;
        private readonly Stopwatch _totalRunWatch = new();
        private readonly Stopwatch _etaWatch = new();
        private string _etaTask = "";
        private BackupProgress? _lastManualProgress;
        private BackupRunStatus? _externalStatus;

        // ---- 上部の実行中バナー（どの画面を開いていても見える）----
        private Panel runBanner = null!;
        private ThinProgress bannerProgress = null!;
        private ThemedLabel lblBannerText = null!;

        // ---- 概要 ----
        private Card bannerUnsaved = null!;
        private ModernButton btnCheck = null!, btnPreview = null!, btnPause = null!, btnCancel = null!, btnStart = null!;
        private StackPanel runPanel = null!;
        private ThinProgress progress = null!;
        private ThemedLabel lblRunHeader = null!, lblRunMain = null!, lblRunFile = null!, lblRunBytes = null!;
        private StatTile tileLast = null!, tileCopied = null!, tileErrors = null!, tileNext = null!;
        private ToggleSwitch tglMirror = null!, tglHash = null!;
        private ComboBox cmbParallel = null!;

        // ---- 設定の編集 ----
        private PageHeader taskHeader = null!;
        private ModernInput inSrc = null!, inDst = null!;
        private ThemedLabel lblTaskWarn = null!, lblTaskInfo = null!, lblTaskLast = null!;
        private ModernButton btnTaskUp = null!, btnTaskDown = null!, btnTaskSave = null!;

        // ---- 履歴 ----
        private ListView lvHistory = null!;
        private PageHeader historyHeader = null!;

        // ---- スケジュール ----
        private PageHeader scheduleHeader = null!;
        private ThemedLabel lblFrequency = null!, lblScheduleStatus = null!, lblLegacyTask = null!;
        private Card bannerLegacyTask = null!, bannerScheduleUnsaved = null!;
        private ComboBox cmbHour = null!, cmbMinute = null!;
        private RowPanel rowTime = null!, rowDays = null!;
        private DayChips dayChips = null!;
        private ThemedLabel? lblHighestUnavailable;   // 最高特権を使えない版だけ
        private ToggleSwitch tglHighest = null!, tglAcOnly = null!, tglWake = null!, tglNotify = null!;
        private ModernButton btnSaveSchedule = null!, btnUnregisterSchedule = null!;

        // ---- 除外設定 ----
        private Card bannerIgnoreUnsaved = null!;
        private ComboBox cmbIgnoreKind = null!;
        private ModernInput inIgnore = null!, inIgnoreTest = null!;
        private ThemedLabel lblIgnoreHint = null!, lblPresetStatus = null!, lblIgnoreTestResult = null!;
        private IgnoreMatcher? _ignoreTestMatcher;
        private Card cardIgnoreList = null!;
        private ListBox lstIgnore = null!;
        private ToggleSwitch tglHidden = null!, tglLinks = null!, tglTaskArchive = null!;
        private ModernButton btnSaveIgnore = null!;

        // ---- 設定 ----
        private ToggleSwitch tglDark = null!, tglMachine = null!;

        public Form1(string? screenshotDir = null, bool startInTray = false)
        {
            _screenshotDir = screenshotDir;
            _allowVisible = !startInTray;
            _trayHintShown = startInTray;
            _appSettings = ConfigStore.LoadAppSettings();

            Theme.DetectSystem();
            Text = "FilesBackup";
            Icon = _appIcon;
            Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(1180), S(740));
            MinimumSize = new Size(S(1040), S(680));

            LoadData();
            InitializeTrayIcon();

            // トレイ常駐で起動したときは、ウィンドウを開くまで画面を作らない
            if (_allowVisible || _screenshotDir != null)
                BuildUi();

            Shown += Form1_Shown;

            if (_screenshotDir == null)
            {
                // ウィンドウを出さずに起動しても動くよう、起動後の処理はタイマーで行う
                if (!_allowVisible) CreateHandle();
                _startupTimer.Tick += StartupTimer_Tick;
                _startupTimer.Start();
                // 待機中に増えたメモリをときどき返す
                _trimTimer.Tick += (s, e) => { if (!Visible && !IsAnyBackupRunning) MemoryTrimmer.Trim(); };
                _trimTimer.Start();
                _runUiTimer.Tick += (s, e) => RefreshRunningPresentation();
                _externalPollTimer.Tick += (s, e) => PollExternalBackup();
                _externalPollTimer.Start();
                StartHealthMonitor();
                PollExternalBackup();
            }
        }

        // トレイ常駐で起動したときは、ShowWindow が呼ばれるまでウィンドウを出さない
        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(_allowVisible && value);
        }

        private int S(int v) => (int)Math.Round(v * DeviceDpi / 96f);

        /// <summary>この画面、または別プロセス（自動実行）でバックアップが実行中か</summary>
        private bool IsAnyBackupRunning => _backupRunning || _externalStatus != null;

        /// <summary>バックアップ・復元・暗号化アーカイブのどれかを実行中か（同時に実行しない。画面の作り直し・終了・再起動も止める）</summary>
        private bool IsBusy => _backupRunning || _startingBackup || _restoring || _archiving;

        /// <summary>実行中なら知らせて true を返す。backupMessage はバックアップの実行中に出す文言</summary>
        private bool BlockIfBusy(string backupMessage, MessageBoxIcon icon = MessageBoxIcon.Information)
        {
            if (_backupRunning || _startingBackup)
                MessageBox.Show(backupMessage, L.T("確認"), MessageBoxButtons.OK, icon);
            else if (_restoring || _archiving)
                MessageBox.Show(L.T("復元または暗号化アーカイブの作成中です。終わってから、もう一度お試しください。"), L.T("確認"), MessageBoxButtons.OK, icon);
            else
                return false;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;

            _startupTimer.Dispose();
            _trimTimer.Dispose();
            _runUiTimer.Dispose();
            _externalPollTimer.Dispose();
            _healthTimer.Dispose();
            CancelSpaceProbes();
            if (trayIcon != null)
            {
                var menu = trayIcon.ContextMenuStrip;
                trayIcon.Visible = false;
                trayIcon.Dispose();
                menu?.Dispose();
            }
            _restoreCts?.Dispose();
            DisposeRestoreBrowserResources();
            _runningIcon?.Dispose();
            _warnIcon?.Dispose();
            _appIcon.Dispose();
        }

        private static bool IsElevated
        {
            get
            {
                try
                {
                    using var id = WindowsIdentity.GetCurrent();
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch { return false; }
            }
        }

        // ================================================================
        // データ
        // ================================================================

        private void LoadData()
        {
            try { _tasks = ConfigStore.LoadTasks(); }
            catch (Exception ex) { ShowError(L.T("バックアップ設定の読み込みに失敗しました"), ex); }

            try { _options = ConfigStore.LoadOptions(); }
            catch (Exception ex) { ShowError(L.T("オプションの読み込みに失敗しました"), ex); }

            try
            {
                var ignore = ConfigStore.LoadIgnore();
                _ignore = IgnorePresets.ToEntries(ignore);
                _ignoreTestMatcher = null;
            }
            catch (Exception ex) { ShowError(L.T("除外設定の読み込みに失敗しました"), ex); }

            try
            {
                _schedule = ConfigStore.LoadSchedule() ?? new ScheduleConfig
                {
                    Frequency = "毎日",
                    Time = new TimeSpan(12, 0, 0),
                    RunWithHighestPrivileges = false,   // 新規は標準権限
                    AcPowerOnly = true,
                    NotifyMissedRuns = true,
                };
            }
            catch (Exception ex) { ShowError(L.T("スケジュールの読み込みに失敗しました"), ex); }

            _history = Logger.LoadHistory();
            _taskStatus = SchedulerService.GetStatus();
        }

        private static void ShowError(string message, Exception ex) =>
            MessageBox.Show($"{message}:\n{ex.Message}", L.T("エラー"), MessageBoxButtons.OK, MessageBoxIcon.Error);

        // ================================================================
        // 画面の組み立て（テーマ切替時も呼ぶ）
        // ================================================================

        private void BuildUi()
        {
            CancelSpaceProbes();
            SuspendLayout();
            foreach (Control c in Controls.Cast<Control>().ToList())
            {
                Controls.Remove(c);
                c.Dispose();
            }
            _views.Clear();
            _unsavedInput.Clear();

            BackColor = Theme.Side;
            ForeColor = Theme.Text;

            rail = new NavRail { Dock = DockStyle.Left, Width = S(76) };
            rail.Add("backup", Glyph.Home, L.T("バックアップ"));
            rail.Add("history", Glyph.History, L.T("履歴"));
            rail.Add("restore", Glyph.Sync, L.T("復元"));
            rail.Add("schedule", Glyph.Calendar, L.T("スケジュール"));
            rail.Add("ignore", Glyph.Filter, L.T("除外設定"));
            rail.Add("theme", Theme.IsDark ? Glyph.Sun : Glyph.Moon, Theme.IsDark ? L.T("ライトモードにする") : L.T("ダークモードにする"), bottom: true);
            rail.Add("settings", Glyph.Settings, L.T("設定"), bottom: true);
            rail.ItemClicked += Rail_ItemClicked;

            side = new SideList { Dock = DockStyle.Left, Width = S(292) };
            side.EntryClicked += Side_EntryClicked;

            var surfaceHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Side, Padding = new Padding(0, S(12), S(12), S(12)) };
            surface = new RoundedPanel { Dock = DockStyle.Fill, FillColor = Theme.Surface, BorderColor = Theme.SurfaceBorder, Radius = 18, Padding = new Padding(S(2)) };
            surfaceHost.Controls.Add(surface);

            // ドッキングは後から追加したものが先に配置される
            Controls.Add(surfaceHost);
            Controls.Add(side);
            Controls.Add(rail);

            AddView("overview", BuildOverview());
            AddView("task", BuildTaskEditor());
            AddView("history", BuildHistory());
            AddView("restore", BuildRestore());
            AddView("schedule", BuildSchedule());
            AddView("ignore", BuildIgnore());
            AddView("settings:general", BuildSettingsGeneral());
            AddView("settings:protection", BuildSettingsProtection());
            AddView("settings:notify", BuildSettingsNotify());
            AddView("settings:archive", BuildSettingsArchive());
            AddView("settings:storage", BuildSettingsStorage());
            AddView("settings:transfer", BuildSettingsTransfer());
            if (AppEdition.CanRestartElevated) AddView("settings:privilege", BuildSettingsPrivilege());
            AddView("settings:update", BuildSettingsUpdate());
            AddView("settings:about", BuildSettingsAbout());

            // どの画面を開いていてもバックアップ中と経過時間・進捗が分かる上部バナー
            runBanner = BuildRunningBanner();
            surface.Controls.Add(runBanner);
            runBanner.SendToBack();   // Dock.Top を Dock.Fill より先に配置する

            ResumeLayout(true);
            ApplyDwmDarkMode();
            _uiBuilt = true;

            UpdateTiles();
            SetRunningUi(IsAnyBackupRunning, _backupRunning && _runningDryRun);
            Navigate(_page, _sideKey);
            RefreshRunningPresentation();
        }

        /// <summary>
        /// トレイに隠したときに画面の部品を捨て、メモリを OS に返す（設定や未保存の変更はデータとして残る）。
        /// バックアップ・アップデート中は進捗を表示するため捨てない。
        /// </summary>
        private void ReleaseUiIfIdle()
        {
            if (!_uiBuilt || IsBusy || Visible || _screenshotDir != null) return;
            // 「通知」「暗号化アーカイブ」に保存していない入力（SMTP の設定・パスワードなど）があれば、消さないよう画面を残す
            if (_unsavedInput.HasUnsavedInput) return;

            CaptureScheduleUi();
            CancelSpaceProbes();
            SuspendLayout();
            foreach (Control c in Controls.Cast<Control>().ToList())
            {
                Controls.Remove(c);
                c.Dispose();
            }
            _views.Clear();
            _unsavedInput.Clear();
            _uiBuilt = false;
            ResumeLayout(false);

            MemoryTrimmer.Trim();
        }

        /// <summary>画面にある、保存していない入力の確認（「通知」「暗号化アーカイブ」の画面が登録する）</summary>
        private readonly UnsavedInputGuard _unsavedInput = new();

        /// <summary>
        /// テーマ・言語の切り替えは画面を作り直すため、保存していない入力（「通知」「暗号化アーカイブ」）は消える。
        /// その場合は確認し、切り替えてよければ true（入力が無ければ確認しない）
        /// </summary>
        private bool ConfirmDiscardUnsavedInput() =>
            _unsavedInput.ConfirmDiscard(() =>
                MessageBox.Show(L.T("「通知」または「暗号化アーカイブ」に保存していない入力があります。テーマや言語を切り替えると、入力した内容は消えます。切り替えますか？"),
                    L.T("確認"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);

        private void AddView(string key, Control view)
        {
            view.Dock = DockStyle.Fill;
            view.Visible = false;
            surface.Controls.Add(view);
            _views[key] = view;
        }

        private void ShowView(string key)
        {
            foreach (var (k, v) in _views)
                v.Visible = k == key;
            UpdateRunningBannerVisibility();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDwmDarkMode();
        }

        private void ApplyDwmDarkMode()
        {
            if (!IsHandleCreated) return;
            ApplyTitleBarColors(Handle);
        }

        // タイトルバーをアプリの配色に合わせる（Windows のアクセントカラーで青くならないように。Windows 11 のみ有効）
        private static void ApplyTitleBarColors(IntPtr handle)
        {
            try
            {
                int dark = Theme.IsDark ? 1 : 0;
                DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                int caption = ColorRef(Theme.Side);
                int text = ColorRef(Theme.Text);
                DwmSetWindowAttribute(handle, DWMWA_BORDER_COLOR, ref caption, sizeof(int));
                DwmSetWindowAttribute(handle, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
                DwmSetWindowAttribute(handle, DWMWA_TEXT_COLOR, ref text, sizeof(int));
            }
            catch { }
        }

        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;

        private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

        private static void DarkScrollbars(Control c)
        {
            try { SetWindowTheme(c.Handle, Theme.IsDark ? "DarkMode_Explorer" : "Explorer", null); } catch { }
        }

        // ---- 部品を作る補助 ----

        private StackPanel NewPage() => new()
        {
            AutoScroll = true,
            BackColor = Theme.Surface,
            Padding = new Padding(S(40), S(34), S(40), S(34)),
            Gap = 18,
        };

        private ModernButton Btn(string text, string glyph = "", ButtonKind kind = ButtonKind.Secondary, EventHandler? click = null)
        {
            var b = new ModernButton { Text = text, Glyph = glyph, Kind = kind, Height = S(38) };
            b.Width = b.PreferredWidth();
            if (click != null) b.Click += click;
            return b;
        }

        private ToggleSwitch Toggle(string text, string description = "")
        {
            var t = new ToggleSwitch { Text = text };
            if (!string.IsNullOrEmpty(description)) t.Description = description;
            else t.Height = S(30);
            return t;
        }

        private ThemedLabel Label(string text, ThemedLabel.Style style = ThemedLabel.Style.Body, int height = 22, int width = 0)
        {
            var l = new ThemedLabel(style) { Text = text, Height = S(height) };
            if (width > 0) l.Width = S(width);
            return l;
        }

        private ComboBox Combo(IEnumerable<string> items, int width)
        {
            var cb = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = S(26),
                Width = S(width),
                Font = Theme.Body,
                BackColor = Theme.Input,
                ForeColor = Theme.Text,
            };
            cb.Items.AddRange(items.Cast<object>().ToArray());
            cb.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                using (var brush = new SolidBrush(selected ? Theme.AccentSoft : Theme.Input))
                    e.Graphics.FillRectangle(brush, e.Bounds);
                var r = new Rectangle(e.Bounds.X + S(8), e.Bounds.Y, e.Bounds.Width - S(8), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, cb.Items[e.Index]?.ToString(), Theme.Body, r, Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine);
            };
            cb.HandleCreated += (s, e) => DarkScrollbars(cb);
            return cb;
        }

        /// <summary>ページ上部の見出し（タイトルと説明）</summary>
        private sealed class PageHeader : Panel
        {
            public ThemedLabel TitleLabel { get; }
            public ThemedLabel SubLabel { get; }

            public PageHeader(string title, string sub)
            {
                BackColor = Theme.Surface;
                TitleLabel = new ThemedLabel(ThemedLabel.Style.PageTitle) { Text = title };
                SubLabel = new ThemedLabel(ThemedLabel.Style.Muted) { Text = sub };
                Controls.Add(TitleLabel);
                Controls.Add(SubLabel);
                Height = ScaledHeight;
            }

            // 見出しと説明が収まる高さ（96dpi で 72）。150%・200% でも説明が切れないよう、表示倍率に合わせる
            private int ScaledHeight => (int)Math.Round(72 * DeviceDpi / 96f);

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                float k = DeviceDpi / 96f;
                TitleLabel.SetBounds(0, 0, Width, (int)(36 * k));
                SubLabel.SetBounds(0, (int)(40 * k), Width, (int)(24 * k));
                if (Height != ScaledHeight) Height = ScaledHeight;
            }
        }

        // ================================================================
        // ナビゲーション
        // ================================================================

        private void Rail_ItemClicked(object? sender, string key)
        {
            if (key == "theme")
            {
                ToggleTheme();
                return;
            }

            string sideKey = key switch
            {
                "backup" => "overview",
                "history" => "all",
                "restore" => _restoreTask >= 0 && _restoreTask < _tasks.Count ? $"task:{_restoreTask}" : FirstRestoreKey(),
                "schedule" => _schedule.Frequency,
                "ignore" => "all",
                "settings" => "general",
                _ => "",
            };
            Navigate(key, sideKey);
        }

        private void Navigate(string page, string? sideKey)
        {
            _page = page;
            rail.Selected = page;

            switch (page)
            {
                case "backup":
                    if (sideKey != null && sideKey.StartsWith("task:") && int.TryParse(sideKey[5..], out int index) && index < _tasks.Count)
                    {
                        _sideKey = sideKey;
                        LoadTaskEditor(index);
                        ShowView("task");
                    }
                    else
                    {
                        _sideKey = "overview";
                        _taskIndex = -1;
                        ShowView("overview");
                        _ = RefreshOverviewSpaceAsync();
                    }
                    break;

                case "history":
                    _sideKey = sideKey ?? "all";
                    FillHistory();
                    ShowView("history");
                    break;

                case "restore":
                {
                    _sideKey = sideKey ?? FirstRestoreKey();
                    ShowView("restore");
                    if (_sideKey.StartsWith("task:") && int.TryParse(_sideKey[5..], out int restoreIndex) && restoreIndex >= 0 && restoreIndex < _tasks.Count)
                    {
                        // 一覧を読み込んだ後に設定が変わっていれば（並べ替え・削除・編集）、読み込み直す
                        if (restoreIndex != _restoreTask || _restoreTarget == null || !_restoreTarget.Matches(_tasks) || lvRestore.Items.Count == 0)
                            _ = LoadRestoreTaskAsync(restoreIndex);
                    }
                    else
                    {
                        lblRestoreStatus.Text = L.T("左の一覧から、戻すバックアップを選んでください");
                    }
                    break;
                }

                case "schedule":
                    _sideKey = _schedule.Frequency;
                    LoadScheduleUi();
                    ShowView("schedule");
                    _ = RefreshTaskStatusAsync();   // 以前の版のアンインストールなど、アプリの外での変更を反映する
                    break;

                case "ignore":
                    _sideKey = sideKey ?? "all";
                    FillIgnoreList();
                    ShowView("ignore");
                    break;

                case "settings":
                    _sideKey = sideKey ?? "general";
                    if (!_views.ContainsKey("settings:" + _sideKey)) _sideKey = "general";
                    ShowView("settings:" + _sideKey);
                    break;
            }

            RefreshSide();
        }

        private void RefreshSide()
        {
            if (!_uiBuilt) return;
            switch (_page)
            {
                case "backup":
                {
                    var entries = new List<SideEntry>
                    {
                        SideEntry.Item("overview", Glyph.Home, L.T("概要"),
                            IsAnyBackupRunning ? L.T("実行中") : (_tasksDirty ? L.T("未保存") : ""),
                            countColor: IsAnyBackupRunning || _tasksDirty ? Theme.Accent : null),
                        SideEntry.Separator(),
                        SideEntry.Header(L.T("設定（上から順に実行）")),
                    };
                    for (int i = 0; i < _tasks.Count; i++)
                    {
                        var task = _tasks[i];
                        var (glyph, color) = TaskStatusGlyph(task);
                        entries.Add(new SideEntry
                        {
                            Key = $"task:{i}",
                            Glyph = glyph,
                            GlyphColor = color,
                            Text = ShortTaskLabel(task),
                            TextColor = task.Enabled ? null : Theme.TextMuted,
                            Count = task.Enabled ? $"{i + 1}" : L.T("無効"),
                            CountColor = task.Enabled ? null : Theme.TextMuted,
                            Tooltip = task.Enabled ? TaskLabel(task) : L.F("{0}（無効）", TaskLabel(task)),
                        });
                    }
                    entries.Add(SideEntry.Add("add-task", L.T("設定を追加")));
                    side.SetEntries(L.T("バックアップ"), entries, _sideKey);
                    break;
                }

                case "history":
                {
                    int auto = _history.Count(h => h.Trigger == "auto");
                    int manual = _history.Count(h => h.Trigger == "manual");
                    int ok = _history.Count(h => HistoryState(h) == "ok");
                    int warn = _history.Count(h => HistoryState(h) == "warn");
                    int cancel = _history.Count(h => h.Cancelled);
                    side.SetEntries(L.T("履歴"), new[]
                    {
                        SideEntry.Item("all", Glyph.History, L.T("すべて"), $"{_history.Count}"),
                        SideEntry.Item("auto", Glyph.Lightning, L.T("自動実行"), $"{auto}"),
                        SideEntry.Item("manual", Glyph.Person, L.T("手動実行"), $"{manual}"),
                        SideEntry.Separator(),
                        SideEntry.Header(L.T("結果")),
                        SideEntry.Item("ok", Glyph.Completed, L.T("完了"), $"{ok}", Theme.Success),
                        SideEntry.Item("warn", Glyph.Warning, L.T("要確認"), $"{warn}", Theme.Warning, warn > 0 ? Theme.Warning : null),
                        SideEntry.Item("cancel", Glyph.Stop, L.T("中止"), $"{cancel}"),
                    }, _sideKey);
                    break;
                }

                case "restore":
                    side.SetEntries(L.T("復元"), RestoreSideEntries(), _sideKey);
                    break;

                case "schedule":
                {
                    var st = _taskStatus;
                    side.SetEntries(L.T("スケジュール"), new[]
                    {
                        SideEntry.Header(L.T("実行頻度")),
                        SideEntry.Item("毎日", Glyph.Repeat, L.T("毎日"), _scheduleDirty && _schedule.Frequency == "毎日" ? L.T("未保存") : "", countColor: _scheduleDirty ? Theme.Accent : null),
                        SideEntry.Item("毎週", Glyph.Calendar, L.T("毎週"), _scheduleDirty && _schedule.Frequency == "毎週" ? L.T("未保存") : "", countColor: _scheduleDirty ? Theme.Accent : null),
                        SideEntry.Item("起動時", Glyph.Power, L.T("サインイン時"), _scheduleDirty && _schedule.Frequency == "起動時" ? L.T("未保存") : "", countColor: _scheduleDirty ? Theme.Accent : null),
                        SideEntry.Separator(),
                        SideEntry.Header(L.T("登録状況")),
                        SideEntry.Info(Glyph.Clock, L.T("次回"), st?.NextRun?.ToString("MM/dd HH:mm") ?? "—"),
                        SideEntry.Info(Glyph.History, L.T("前回"), st?.LastRun?.ToString("MM/dd HH:mm") ?? "—"),
                        SideEntry.Info(Glyph.Shield, L.T("権限"), st is { Exists: true } ? L.T(st.RunLevel) : L.T("未登録")),
                    }, _schedule.Frequency);
                    break;
                }

                case "ignore":
                {
                    int Count(IgnoreRuleKind k) => _ignore.Count(x => x.Kind == k);
                    side.SetEntries(L.T("除外設定"), new[]
                    {
                        SideEntry.Item("all", Glyph.Filter, L.T("すべて"), _ignoreDirty ? L.T("未保存") : $"{_ignore.Count}", countColor: _ignoreDirty ? Theme.Accent : null),
                        SideEntry.Separator(),
                        SideEntry.Header(L.T("種類")),
                        SideEntry.Item("Path", Glyph.Folder, L.T("パス"), $"{Count(IgnoreRuleKind.Path)}"),
                        SideEntry.Item("Extension", Glyph.Tag, L.T("拡張子"), $"{Count(IgnoreRuleKind.Extension)}"),
                        SideEntry.Item("Pattern", Glyph.CheckList, L.T("ワイルドカード"), $"{Count(IgnoreRuleKind.Pattern)}"),
                        SideEntry.Item("FolderName", Glyph.Document, L.T("フォルダ名"), $"{Count(IgnoreRuleKind.FolderName)}"),
                        SideEntry.Add("add-ignore", L.T("除外を追加")),
                    }, _sideKey);
                    break;
                }

                case "settings":
                {
                    var entries = new List<SideEntry>
                    {
                        SideEntry.Item("general", Glyph.Brush, L.T("一般")),
                        SideEntry.Item("update", Glyph.Download, L.T("アップデート"), ""),
                        SideEntry.Item("protection", Glyph.History, L.T("保護とネットワーク"), _options.KeepVersions ? "" : L.T("オフ")),
                        SideEntry.Item("notify", Glyph.Warning, L.T("通知"),
                            _health?.Level == AlertService.Level.Problem ? L.T("要確認") : "",
                            countColor: _health?.Level == AlertService.Level.Problem ? Theme.Warning : null),
                        SideEntry.Item("archive", Glyph.Shield, L.T("暗号化アーカイブ"), ConfigStore.LoadArchive().Enabled ? "" : L.T("オフ")),
                        SideEntry.Item("storage", Glyph.Storage, L.T("保存先"), AppPaths.IsMachineMode ? L.T("共通") : ""),
                        SideEntry.Item("transfer", Glyph.Export, L.T("インポート/エクスポート")),
                    };
                    if (AppEdition.CanRestartElevated)
                        entries.Add(SideEntry.Item("privilege", Glyph.Shield, L.T("実行権限"), IsElevated ? L.T("管理者") : ""));
                    entries.Add(SideEntry.Item("about", Glyph.Info, L.T("バージョン情報")));
                    side.SetEntries(L.T("設定"), entries, _sideKey);
                    break;
                }
            }
        }

        private void Side_EntryClicked(object? sender, string key)
        {
            switch (_page)
            {
                case "backup":
                    if (key == "add-task")
                    {
                        _tasks.Add(new BackupTask());
                        MarkTasksDirty();
                        Navigate("backup", $"task:{_tasks.Count - 1}");
                        inSrc.Box.Focus();
                    }
                    else
                    {
                        Navigate("backup", key);
                    }
                    break;

                case "history":
                    Navigate("history", key);
                    break;

                case "restore":
                    if (key.StartsWith("task:")) Navigate("restore", key);
                    break;

                case "schedule":
                    if (key is "毎日" or "毎週" or "起動時" && _schedule.Frequency != key)
                    {
                        _schedule.Frequency = key;
                        MarkScheduleDirty();
                        LoadScheduleUi();
                        RefreshSide();
                    }
                    break;

                case "ignore":
                    if (key == "add-ignore")
                    {
                        side.SelectedKey = _sideKey;
                        inIgnore.Box.Focus();
                    }
                    else
                    {
                        Navigate("ignore", key);
                        if (Enum.TryParse<IgnoreRuleKind>(key, out var kind))
                            cmbIgnoreKind.SelectedIndex = (int)kind;
                    }
                    break;

                case "settings":
                    Navigate("settings", key);
                    break;
            }
        }

        private void ToggleTheme()
        {
            if (BlockIfBusy(L.T("バックアップまたはアップデートの実行中は表示を切り替えられません。")) ||
                !ConfirmDiscardUnsavedInput())
            {
                // 実行中、または保存していない入力を残すために中止した場合は、
                // 「設定」→「一般」のダークモードのスイッチを、今の表示に戻す
                if (tglDark != null && !tglDark.IsDisposed && tglDark.Checked != Theme.IsDark) tglDark.Checked = Theme.IsDark;
                return;
            }
            CaptureScheduleUi();
            Theme.Set(!Theme.IsDark);
            BuildUi();
        }

        // ================================================================
        // 概要
        // ================================================================

        private Control BuildOverview()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("バックアップ"), L.T("設定を上から順に実行します。左の一覧から設定を選ぶと編集できます。")));

            // 未保存の変更
            bannerUnsaved = new Card { FillColor = Theme.AccentSoft, BorderColor = Theme.AccentSoft };
            var bannerRow = new RowPanel { Height = S(38), BackColor = Theme.AccentSoft };
            bannerRow.AddFill(Label(L.T("バックアップ設定に保存されていない変更があります。"), height: 24));
            bannerRow.AddRight(Btn(L.T("変更を保存"), Glyph.Save, ButtonKind.Primary, (s, e) => SaveTasks(showMessage: true)));
            bannerUnsaved.Body.BackColor = Theme.AccentSoft;
            bannerUnsaved.Add(bannerRow);
            bannerUnsaved.Visible = _tasksDirty;
            page.Controls.Add(bannerUnsaved);

            // 実行
            var run = new Card(L.T("実行"), L.T("「事前チェック」と「プレビュー」で、実行前に内容を確認できます"));
            btnCheck = Btn(L.T("事前チェック"), Glyph.CheckList, click: btnCheck_Click);
            btnPreview = Btn(L.T("プレビュー"), Glyph.Preview, click: async (s, e) => await RunBackupAsync(dryRun: true));
            btnPause = Btn(L.T("一時停止"), Glyph.Pause, click: btnPause_Click);
            btnCancel = Btn(L.IsEnglish ? "Cancel" : "中止", Glyph.Stop, ButtonKind.Danger, btnCancel_Click);
            btnStart = Btn(L.T("バックアップ開始"), Glyph.Play, ButtonKind.Primary, async (s, e) => await RunBackupAsync(dryRun: false));
            btnStart.Width = Math.Max(btnStart.Width, S(170));
            var runRow = new RowPanel { Height = S(40), BackColor = Theme.Card };
            runRow.AddLeft(btnCheck).AddLeft(btnPreview).AddRight(btnPause).AddRight(btnCancel).AddRight(btnStart);

            runPanel = new StackPanel { AutoHeight = true, Gap = 6, BackColor = Theme.Card, Visible = false, Padding = new Padding(0, S(6), 0, 0) };
            lblRunHeader = new ThemedLabel(ThemedLabel.Style.CardTitle) { Height = S(24), OverrideColor = Theme.Accent };
            lblRunHeader.ApplyTheme();
            progress = new ThinProgress { Height = S(8) };
            lblRunMain = Label("", height: 24);
            lblRunFile = Label("", ThemedLabel.Style.Small, 20);
            lblRunBytes = Label("", ThemedLabel.Style.Small, 20);
            runPanel.Controls.AddRange(new Control[] { lblRunHeader, progress, lblRunMain, lblRunFile, lblRunBytes });
            run.Add(runRow, runPanel, BuildPostBackupActionPanel());
            page.Controls.Add(run);

            // 数値のタイル
            var tiles = new ColumnsPanel { Height = S(100), BackColor = Theme.Surface };
            tileLast = new StatTile { Caption = L.T("最後の実行"), Glyph = Glyph.History };
            tileCopied = new StatTile { Caption = L.T("コピーしたファイル"), Glyph = Glyph.Sync };
            tileErrors = new StatTile { Caption = L.T("エラー"), Glyph = Glyph.Warning };
            tileNext = new StatTile { Caption = L.T("次回の予定"), Glyph = Glyph.Calendar };
            tiles.Controls.AddRange(new Control[] { tileLast, tileCopied, tileErrors, tileNext });
            page.Controls.Add(tiles);

            // オプション
            var opt = new Card(L.T("オプション"), L.T("手動実行とスケジュールによる自動実行の両方に適用されます（変更はすぐに保存されます）"));
            tglMirror = Toggle(L.T("ミラーモード"), L.T("コピー元に無いファイルをコピー先から削除します。他の設定とフォルダが重なる場合は適用しません"));
            tglHash = Toggle(L.T("ハッシュで内容を比較"), L.T("更新日時だけ新しく、内容が同じファイルはコピーしません（比較に時間がかかります）"));
            cmbParallel = Combo(new[] { L.T("自動") }.Concat(Enumerable.Range(1, 8).Select(i => i.ToString())), 110);
            var parallelRow = new RowPanel { Height = S(36), BackColor = Theme.Card };
            parallelRow.AddLeft(Label(L.T("並列コピー数"), width: 130));
            parallelRow.AddLeft(cmbParallel);
            parallelRow.AddFill(Label(L.T("自動：コピー元・コピー先のドライブの種類から決めます（HDD は 1、SSD・NAS は 4）"), ThemedLabel.Style.Small, 20));
            opt.Add(tglMirror, tglHash, parallelRow);
            page.Controls.Add(opt);

            page.Controls.Add(BuildOverviewSpaceCard());

            _loading = true;
            tglMirror.Checked = _options.MirrorMode;
            tglHash.Checked = _options.CompareByHash;
            cmbParallel.SelectedIndex = Math.Clamp(_options.MaxDegreeOfParallelism, 0, 8);
            _loading = false;

            tglMirror.CheckedChanged += tglMirror_CheckedChanged;
            tglHash.CheckedChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.CompareByHash = tglHash.Checked, () => tglHash.Checked = _options.CompareByHash);
            };
            cmbParallel.SelectedIndexChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.MaxDegreeOfParallelism = cmbParallel.SelectedIndex,
                    () => cmbParallel.SelectedIndex = Math.Clamp(_options.MaxDegreeOfParallelism, 0, 8));
            };

            return page;
        }

        private void UpdateTiles()
        {
            if (!_uiBuilt) return;
            var last = _history.LastOrDefault();
            if (last == null)
            {
                tileLast.Value = "—";
                tileLast.Sub = L.T("まだ実行していません");
                tileCopied.Value = "—";
                tileCopied.Sub = "";
                tileErrors.Value = "—";
                tileErrors.Sub = "";
                tileErrors.ValueColor = null;
            }
            else
            {
                tileLast.Value = last.Timestamp.ToString("MM/dd HH:mm");
                tileLast.Sub = $"{TriggerLabel(last.Trigger)} ・ {FormatDuration(last.Duration)}" + (last.Cancelled ? " ・ " + L.T("中止") : "");

                // 件数とエラーは、最後まで終わった実行の結果を出す
                var done = _history.LastOrDefault(h => !h.Cancelled) ?? last;
                tileCopied.Value = L.F("{0:N0} 件", done.FilesCopied);
                tileCopied.Sub = $"{FormatBytes(done.BytesCopied)} ・ {done.Timestamp:MM/dd}";
                int attention = done.TaskResults.Count(t => t.LowSpaceWarning || t.Status is "容量不足" or "エラー" or "延期" || (t.Status.StartsWith("スキップ") && t.Status != BackupManager.DisabledSkipStatus));
                tileErrors.Value = L.F("{0:N0} 件", done.Errors);
                tileErrors.ValueColor = done.Errors > 0 ? Theme.Danger : Theme.Success;
                tileErrors.Sub = attention > 0 ? L.F("要確認の設定 {0} 件", attention) : L.T("問題はありません");
            }

            tileNext.Value = _taskStatus?.NextRun?.ToString("MM/dd HH:mm") ?? "—";
            tileNext.Sub = _taskStatus is { Exists: true } ? ScheduleSummary(_schedule) : L.T("スケジュール未登録");
        }

        private void tglMirror_CheckedChanged(object? sender, EventArgs e)
        {
            if (_loading) return;

            if (tglMirror.Checked)
            {
                var previewOptions = _options.Clone();
                previewOptions.MirrorMode = true;
                var conflicts = BackupManager.FindMirrorConflicts(_tasks, previewOptions, out var blocked);
                var sb = new StringBuilder();
                sb.AppendLine(L.T("ミラーモードでは、コピー元に無いファイルをコピー先から削除します。"));
                sb.AppendLine(L.T("スケジュールによる自動実行にも適用されます。"));
                sb.AppendLine();
                sb.AppendLine(L.T("・他の設定とフォルダが重なる設定には適用しません"));
                sb.AppendLine(L.T("・除外設定に一致するファイルやリンクは削除しません"));
                if (conflicts.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(L.F("現在の設定のうち {0} 件には適用されません:", blocked.Count));
                    foreach (var c in conflicts) sb.AppendLine("　" + c);
                }
                sb.AppendLine();
                sb.Append(L.T("有効にしますか？"));

                if (MessageBox.Show(sb.ToString(), L.T("ミラーモード"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    _loading = true;
                    tglMirror.Checked = false;
                    _loading = false;
                    return;
                }
            }

            UpdateOptions(o => o.MirrorMode = tglMirror.Checked, () => tglMirror.Checked = _options.MirrorMode);
        }

        /// <summary>
        /// オプションを変えて保存する。保存に失敗したら、メモリ上のオプションを変更前に戻し、
        /// revertUi で画面の表示も戻す（画面・メモリ・ファイルの内容が食い違わないように）
        /// </summary>
        private void UpdateOptions(Action<BackupOptions> change, Action revertUi)
        {
            var before = _options.Clone();
            change(_options);
            try
            {
                ConfigStore.SaveOptions(_options);
                return;
            }
            catch (Exception ex)
            {
                _options = before;
                ShowSaveError(L.T("オプションの保存に失敗しました"), ex);
            }

            bool loading = _loading;
            _loading = true;
            try { revertUi(); }
            catch (ObjectDisposedException) { }
            finally { _loading = loading; }
        }

        private static void ShowSaveError(string message, Exception ex)
        {
            string hint = ex is UnauthorizedAccessException && AppPaths.IsMachineMode
                ? "\n\n" + (AppEdition.CanRestartElevated
                    ? L.T("管理者運用モードでは、設定の変更に管理者権限が必要です。「設定」→「実行権限」から管理者として再起動してください。")
                    : L.T("全ユーザー共通の設定（管理者運用モード）は、Microsoft Store 版からは変更できません。変更する場合は、「設定」→「保存先」で、このユーザーの保存先に切り替えてください。"))
                : "";
            MessageBox.Show($"{message}:\n{ex.Message}{hint}", L.T("エラー"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        // ================================================================
        // 設定の編集
        // ================================================================

        private Control BuildTaskEditor()
        {
            var page = NewPage();
            taskHeader = new PageHeader("", "");
            page.Controls.Add(taskHeader);

            var folders = new Card(L.T("フォルダ"), L.T("コピー元の中身を、コピー先に同じ構成でコピーします"));
            tglTaskEnabled = Toggle(L.T("この設定を有効にする"),
                L.T("オフにすると、全体実行・事前チェック・スケジュール自動実行でスキップします"));
            tglTaskEnabled.CheckedChanged += (s, e) =>
            {
                if (_loading || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;
                _tasks[_taskIndex].Enabled = tglTaskEnabled.Checked;
                MarkTasksDirty();
                UpdateTaskHeader();
                UpdateTaskWarning();
                UpdateArchiveTargets();
                RefreshSide();
            };
            inSrc = new ModernInput { Height = S(38), Placeholder = L.T(@"例: D:\Photos") };
            inDst = new ModernInput { Height = S(38), Placeholder = L.T(@"例: E:\Backup\Photos") };
            var rowSrc = new RowPanel { Height = S(40), BackColor = Theme.Card };
            rowSrc.AddFill(inSrc).AddRight(Btn(L.T("フォルダを選択"), Glyph.Folder, click: (s, e) => PickFolder(inSrc)));
            var rowDst = new RowPanel { Height = S(40), BackColor = Theme.Card };
            rowDst.AddFill(inDst).AddRight(Btn(L.T("フォルダを選択"), Glyph.Folder, click: (s, e) => PickFolder(inDst)));
            lblTaskSpace = Label("", ThemedLabel.Style.Small, 20);
            lblTaskSpace.Visible = false;
            barTaskSpace = new ThinProgress { Height = S(6), Visible = false };
            lblTaskWarn = Label("", height: 22);
            lblTaskInfo = Label("", ThemedLabel.Style.Small, 20);
            tglTaskArchive = Toggle(L.T("暗号化 ZIP でも保存する"),
                L.T("「設定」→「暗号化アーカイブ」の保存先に、このコピー元をパスワード付きの ZIP として定期的に保存します"));
            tglTaskArchive.CheckedChanged += (s, e) =>
            {
                if (_loading || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;
                _tasks[_taskIndex].Archive = tglTaskArchive.Checked;
                MarkTasksDirty();
                UpdateArchiveTargets();
            };
            folders.Add(tglTaskEnabled, Label(L.T("コピー元"), ThemedLabel.Style.Small, 20), rowSrc, Label(L.T("コピー先"), ThemedLabel.Style.Small, 20), rowDst, lblTaskSpace, barTaskSpace, lblTaskWarn, lblTaskInfo, tglTaskArchive);
            page.Controls.Add(folders);

            page.Controls.Add(BuildTaskOptionsCard());
            page.Controls.Add(BuildSingleTaskRunCard());

            var last = new Card(L.T("前回の結果"));
            lblTaskLast = Label("", height: 72);
            last.Add(lblTaskLast);
            page.Controls.Add(last);

            btnTaskUp = Btn(L.T("上へ"), Glyph.Up, click: (s, e) => MoveTask(-1));
            btnTaskDown = Btn(L.T("下へ"), Glyph.Down, click: (s, e) => MoveTask(+1));
            btnTaskSave = Btn(L.T("変更を保存"), Glyph.Save, ButtonKind.Primary, (s, e) => SaveTasks(showMessage: true));
            var actions = new RowPanel { Height = S(40), BackColor = Theme.Surface };
            actions.AddLeft(btnTaskUp).AddLeft(btnTaskDown).AddLeft(Btn(L.T("この設定を削除"), Glyph.Delete, ButtonKind.Danger, (s, e) => DeleteTask()))
                   .AddRight(btnTaskSave);
            page.Controls.Add(actions);

            inSrc.ValueChanged += (s, e) => OnTaskEdited(src: true);
            inDst.ValueChanged += (s, e) => OnTaskEdited(src: false);
            inSrc.Box.Leave += (s, e) => UpdateTaskInfo();
            inDst.Box.Leave += (s, e) => { UpdateTaskInfo(); _ = RefreshTaskSpaceAsync(); };
            EnableFolderDrop(inSrc, isDestination: false);
            EnableFolderDrop(inDst, isDestination: true);

            return page;
        }

        private void LoadTaskEditor(int index)
        {
            _taskIndex = index;
            var task = _tasks[index];
            _loading = true;
            tglTaskEnabled.Checked = task.Enabled;
            inSrc.Value = task.Source;
            inDst.Value = task.Destination;
            tglTaskArchive.Checked = task.Archive;
            LoadTaskOptionsEditor(task);
            _loading = false;

            UpdateTaskHeader();
            UpdateTaskWarning();
            UpdateTaskInfo();
            _ = RefreshTaskSpaceAsync();

            btnTaskUp.Enabled = index > 0;
            btnTaskDown.Enabled = index < _tasks.Count - 1;
            btnTaskSave.Highlighted = _tasksDirty;

            UpdateTaskLastResult(task);
        }

        private void UpdateTaskLastResult(BackupTask task)
        {
            if (lblTaskLast == null || lblTaskLast.IsDisposed) return;
            var result = LastResultFor(task);
            if (result == null)
            {
                lblTaskLast.Text = L.T("まだ実行されていません。");
            }
            else
            {
                var (h, t) = result.Value;
                var sb = new StringBuilder();
                sb.AppendLine(L.F("{0:yyyy/MM/dd HH:mm}（{1}）　{2}", h.Timestamp, TriggerLabel(h.Trigger), L.T(string.IsNullOrEmpty(t.Status) ? "完了" : t.Status)));
                sb.AppendLine(L.F("コピー {0:N0} 件（{1}） ・ スキップ {2:N0} 件 ・ 削除 {3:N0} 件 ・ エラー {4:N0} 件",
                    t.FilesCopied, FormatBytes(t.BytesCopied), t.FilesSkipped, t.FilesDeleted, t.Errors));
                if (!string.IsNullOrEmpty(t.Message)) sb.AppendLine(t.Message);
                lblTaskLast.Text = sb.ToString().TrimEnd();
            }
        }

        private void UpdateTaskHeader()
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            var task = _tasks[_taskIndex];
            taskHeader.TitleLabel.Text = string.IsNullOrWhiteSpace(task.Source) && string.IsNullOrWhiteSpace(task.Destination)
                ? L.T("新しい設定")
                : TaskLabel(task);
            taskHeader.SubLabel.Text = task.Enabled
                ? L.F("設定 {0} / {1}（上から順に実行します）", _taskIndex + 1, _tasks.Count)
                : L.F("設定 {0} / {1}（無効・全体実行ではスキップします）", _taskIndex + 1, _tasks.Count);
        }

        private void OnTaskEdited(bool src)
        {
            if (_loading || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            var task = _tasks[_taskIndex];
            if (src) task.Source = inSrc.Value.Trim();
            else
            {
                task.Destination = inDst.Value.Trim();
                if (string.IsNullOrWhiteSpace(task.Destination))
                    _ = RefreshTaskSpaceAsync();
            }
            MarkTasksDirty();
            UpdateTaskHeader();
            UpdateTaskWarning();
            RefreshSide();
        }

        private void UpdateTaskWarning()
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            var task = _tasks[_taskIndex];
            string message = "";
            Color? color = null;

            var errors = BackupManager.FindConfigErrors(new[] { task });
            if (errors.Count > 0)
            {
                message = "⚠ " + errors[0];
                color = Theme.Danger;
            }
            else if (!string.IsNullOrWhiteSpace(task.Source) && !SafeDirectoryExists(task.Source))
            {
                message = "⚠ " + L.T("コピー元が見つかりません（実行時はスキップします）");
                color = Theme.Warning;
            }
            else if (TaskOptionsResolver.Resolve(_options, task).MirrorMode)
            {
                BackupManager.FindMirrorConflicts(_tasks, _options, out var mirrorBlocked);
                if (mirrorBlocked.Contains(_taskIndex))
                {
                    message = L.T("他の設定またはコピー元とフォルダが重なるため、ミラーモード（削除）は適用されません");
                    color = Theme.Warning;
                }
            }

            lblTaskWarn.OverrideColor = color;
            lblTaskWarn.ApplyTheme();
            lblTaskWarn.Text = message;
            lblTaskWarn.Visible = message.Length > 0;
            UpdateTaskOptionsWarning();
        }

        private void UpdateTaskInfo()
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            var task = _tasks[_taskIndex];
            if (string.IsNullOrWhiteSpace(task.Source) || string.IsNullOrWhiteSpace(task.Destination))
            {
                lblTaskInfo.Text = "";
                lblTaskInfo.Visible = false;
                return;
            }

            int dop = DriveProbe.SuggestParallelism(task.Source, task.Destination, out string why);
            lblTaskInfo.Text = L.F("ドライブの種類: {0}（並列コピー数が「自動」のときは {1}）", why, dop);
            lblTaskInfo.Visible = true;
        }

        private static bool SafeDirectoryExists(string path)
        {
            try { return Directory.Exists(path); } catch { return false; }
        }

        private void PickFolder(ModernInput input)
        {
            using var dialog = new FolderBrowserDialog();
            if (!string.IsNullOrWhiteSpace(input.Value) && SafeDirectoryExists(input.Value))
                dialog.InitialDirectory = input.Value;
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                input.Value = dialog.SelectedPath;
                UpdateTaskInfo();
                if (ReferenceEquals(input, inDst))
                    _ = RefreshTaskSpaceAsync();
            }
        }

        private void MoveTask(int delta)
        {
            int to = _taskIndex + delta;
            if (_taskIndex < 0 || to < 0 || to >= _tasks.Count) return;
            (_tasks[_taskIndex], _tasks[to]) = (_tasks[to], _tasks[_taskIndex]);
            MarkTasksDirty();
            Navigate("backup", $"task:{to}");
        }

        private void DeleteTask()
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            var task = _tasks[_taskIndex];
            bool blank = string.IsNullOrWhiteSpace(task.Source) && string.IsNullOrWhiteSpace(task.Destination);
            if (!blank && MessageBox.Show(L.F("この設定を削除しますか？\n{0}\n\n（コピー済みのファイルは削除しません）", TaskLabel(task)), L.T("確認"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            _tasks.RemoveAt(_taskIndex);
            MarkTasksDirty();
            Navigate("backup", _tasks.Count == 0 ? "overview" : $"task:{Math.Min(_taskIndex, _tasks.Count - 1)}");
        }

        private void MarkTasksDirty()
        {
            _tasksDirty = true;
            bannerUnsaved.Visible = true;
            btnTaskSave.Highlighted = true;
            ResetRestoreView();   // 追加・削除・並べ替え・編集で、復元画面の設定の番号や内容がずれるため
        }

        /// <summary>バックアップ設定を保存する。成功したら true</summary>
        private bool SaveTasks(bool showMessage)
        {
            // 空の設定・重複・コピー元とコピー先が同じものは保存しない
            var cleaned = ConfigStore.CleanTasks(_tasks);

            var errors = BackupManager.FindConfigErrors(cleaned);
            if (errors.Count > 0)
            {
                MessageBox.Show(L.T("次の設定は危険なため保存できません。修正してください。") + "\n\n" + string.Join("\n", errors),
                    L.T("保存できません"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            try
            {
                ConfigStore.SaveTasks(cleaned);
            }
            catch (Exception ex)
            {
                ShowSaveError(L.T("設定の保存に失敗しました"), ex);
                return false;
            }

            bool removed = cleaned.Count != _tasks.Count;
            _tasks = cleaned;
            _tasksDirty = false;
            ResetRestoreView();   // 空の設定・重複を除いて番号がずれることがあるため
            bannerUnsaved.Visible = false;
            btnTaskSave.Highlighted = false;
            UpdateArchiveTargets();   // 「暗号化アーカイブ」の対象の表示を、保存した内容に合わせる

            if (_page == "backup")
            {
                if (_taskIndex >= _tasks.Count || removed && _sideKey.StartsWith("task:"))
                    Navigate("backup", "overview");
                else
                    Navigate("backup", _sideKey);
            }

            if (showMessage)
            {
                var conflicts = BackupManager.FindMirrorConflicts(_tasks, _options, out _);
                BackupManager.ResolveSharedVersionPolicies(_tasks, _options, out var versionConflicts, out _);
                string text = L.T("設定を保存しました。");
                if (removed) text += "\n" + L.T("（空の設定・重複した設定は保存しませんでした）");
                if (conflicts.Count > 0)
                    text += "\n\n" + L.T("次の設定にはミラーモード（削除）を適用しません:") + "\n" + string.Join("\n", conflicts);
                if (versionConflicts.Count > 0)
                    text += "\n\n" + string.Join("\n", versionConflicts);
                MessageBox.Show(text, L.T("完了"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return true;
        }

        // ================================================================
        // 実行
        // ================================================================

        private async void btnCheck_Click(object? sender, EventArgs e)
        {
            if (_backupRunning || _startingBackup) return;
            if (!ConfirmUnsavedTasks()) return;

            btnCheck.Enabled = false;
            try
            {
                var manager = CreateManager();
                var report = await Task.Run(manager.Validate);

                var sb = new StringBuilder();
                if (report.Errors.Count == 0 && report.Warnings.Count == 0)
                {
                    sb.AppendLine(L.T("問題は見つかりませんでした。"));
                }
                else
                {
                    if (report.Errors.Count > 0)
                    {
                        sb.AppendLine(L.T("【エラー】"));
                        foreach (var m in report.Errors) sb.AppendLine("・" + m);
                        sb.AppendLine();
                    }
                    if (report.Warnings.Count > 0)
                    {
                        sb.AppendLine(L.T("【注意】"));
                        foreach (var m in report.Warnings) sb.AppendLine("・" + m);
                    }
                }
                sb.AppendLine();
                sb.AppendLine(L.T("コピーされる件数や容量は「プレビュー」で確認できます。"));

                MessageBox.Show(sb.ToString(), L.T("事前チェック"), MessageBoxButtons.OK,
                    report.Errors.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                ShowError(L.T("事前チェックに失敗しました"), ex);
            }
            finally
            {
                if (btnCheck != null && !btnCheck.IsDisposed)
                    btnCheck.Enabled = !_backupRunning && !_startingBackup;
            }
        }

        private void btnPause_Click(object? sender, EventArgs e)
        {
            if (_currentManager == null) return;
            if (_currentManager.IsPaused)
            {
                _currentManager.Resume();
                btnPause.Text = L.T("一時停止");
                btnPause.Glyph = Glyph.Pause;
                _totalRunWatch.Start();
                _etaWatch.Start();
            }
            else
            {
                _currentManager.Pause();
                btnPause.Text = L.T("再開");
                btnPause.Glyph = Glyph.Play;
                _totalRunWatch.Stop();
                _etaWatch.Stop();
            }
            btnPause.Width = btnPause.PreferredWidth();
            btnPause.Parent?.PerformLayout();
            RefreshRunningPresentation();
        }

        private void btnCancel_Click(object? sender, EventArgs e)
        {
            if (_backupRunning && _cts != null)
            {
                var cts = _cts;
                if (MessageBox.Show(L.T("バックアップを中止しますか？（コピー済みのファイルはそのまま残ります）"), L.T("確認"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;

                // 確認している間にバックアップが終わった（または次の実行が始まった）ときは、何もしない
                if (!_backupRunning || !ReferenceEquals(_cts, cts)) return;
                _currentManager?.Resume();   // 一時停止中でも中止できるように
                cts.Cancel();
                if (!btnCancel.IsDisposed) btnCancel.Enabled = false;
                if (!lblRunMain.IsDisposed) lblRunMain.Text = L.T("中止しています...");
                return;
            }

            if (_externalStatus is { } ext)
            {
                if (MessageBox.Show(L.T("実行中の自動バックアップを中止しますか？（コピー済みのファイルはそのまま残ります）"), L.T("確認"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;

                if (_externalStatus == null || _externalStatus.ProcessId != ext.ProcessId) return;
                if (!BackupStatusStore.RequestCancel(ext.ProcessId))
                {
                    MessageBox.Show(L.T("中止の要求を送れませんでした。しばらく待ってからもう一度お試しください。"), L.T("エラー"),
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _externalStatus.CancelRequested = true;
                if (!btnCancel.IsDisposed) btnCancel.Enabled = false;
                RefreshRunningPresentation();
            }
        }

        private static BackupManager CreateManager()
        {
            var manager = new BackupManager
            {
                Tasks = ConfigStore.LoadTasks(),
                Options = ConfigStore.LoadOptions(),
            };
            manager.ApplyIgnore(ConfigStore.LoadIgnore());
            return manager;
        }

        // 画面の変更が未保存なら、保存するか確認する。続行してよければ true
        private bool ConfirmUnsavedTasks() =>
            UnsavedInputGuard.ConfirmUnsavedBeforeRun(
                _tasksDirty,
                _ignoreDirty,
                _scheduleDirty,
                message =>
                {
                    var answer = MessageBox.Show(message, L.T("確認"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    return answer switch
                    {
                        DialogResult.Yes => UnsavedInputGuard.UnsavedPromptChoice.Save,
                        DialogResult.No => UnsavedInputGuard.UnsavedPromptChoice.ContinueWithoutSaving,
                        _ => UnsavedInputGuard.UnsavedPromptChoice.Cancel,
                    };
                },
                () => SaveTasks(showMessage: false),
                () => SaveIgnore(showMessage: false),
                () => SaveSchedule(showMessage: false));

        /// <summary>復元・暗号化アーカイブの作成中は、バックアップを始めない（同じコピー先を同時に読み書きしないように）</summary>
        private bool BlockIfRestoringOrArchiving()
        {
            if (!_restoring && !_archiving) return false;
            MessageBox.Show(L.T("復元または暗号化アーカイブの作成中は、バックアップを開始できません。終わってから、もう一度お試しください。"),
                L.T("実行中"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        private void SetStartButtonsEnabled(bool enabled)
        {
            if (btnStart == null || btnStart.IsDisposed) return;
            btnStart.Enabled = enabled;
            btnPreview.Enabled = enabled;
            btnCheck.Enabled = enabled;
            SetTaskRunButtonsEnabled(enabled);
        }

        private async Task RunBackupAsync(bool dryRun, int? targetTaskIndex = null, bool skipUnsavedCheck = false)
        {
            if (_backupRunning || _startingBackup) return;
            if (BlockIfRestoringOrArchiving()) return;
            if (!skipUnsavedCheck && !ConfirmUnsavedTasks()) return;
            // 確認している間に（トレイのメニューなどから）別の処理が始まっていないか、もう一度確かめる
            if (_backupRunning || _startingBackup || BlockIfRestoringOrArchiving()) return;

            // 事前検証（await）中にボタン連打やトレイ起動で二重起動・同一スレッド Mutex 再入が起きないよう先にロックする
            _startingBackup = true;
            SetStartButtonsEnabled(false);

            RunLock? runLock = null;
            BackupManager manager;
            try
            {
                // 自動実行と重ならないようにする（取得したUIスレッドで解放する）
                runLock = RunLock.TryAcquire();
                if (!runLock.Acquired)
                {
                    runLock.Dispose();
                    runLock = null;
                    MessageBox.Show(L.T("別のバックアップ（スケジュールによる自動実行など）が実行中です。終わってから実行してください。"),
                        L.T("実行中"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                manager = CreateManager();

                if (!dryRun)
                {
                    var report = await Task.Run(() => manager.Validate(targetTaskIndex));
                    if (report.Errors.Count > 0)
                    {
                        var answer = MessageBox.Show(
                            L.T("次の問題があります。") + "\n\n" + string.Join("\n", report.Errors.Select(m => "・" + m)) +
                            "\n\n" + L.T("このまま実行しますか？（問題のある設定はスキップまたはエラーになります）"),
                            L.T("確認"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (answer != DialogResult.Yes)
                        {
                            runLock.Dispose();
                            runLock = null;
                            return;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                runLock?.Dispose();
                runLock = null;
                ShowError(L.T("設定の読み込みに失敗しました"), ex);
                return;
            }
            finally
            {
                _startingBackup = false;
                if (runLock == null)
                    SetStartButtonsEnabled(!_backupRunning);
            }

            // ここから _backupRunning = true までの間に await を入れないこと
            // （_startingBackup が下りた後に隙間ができ、二重に開始できてしまう）
            _runLock = runLock;
            _backupRunning = true;
            _runningDryRun = dryRun;
            _externalStatus = null;
            _cts = new CancellationTokenSource();
            _currentManager = manager;
            _etaTask = "";
            _lastManualProgress = null;
            _totalRunWatch.Restart();
            _etaWatch.Restart();
            _runUiTimer.Start();
            SetRunningUi(true, dryRun);
            RefreshSide();
            RefreshRunningPresentation();

            var progressReporter = new Progress<BackupProgress>(UpdateProgressUi);
            var token = _cts.Token;
            BackupResult? result = null;
            bool backupException = false;

            try
            {
                result = await Task.Run(() => manager.ExecuteAllWithResult(token, progressReporter, dryRun, "manual", targetTaskIndex));
            }
            catch (Exception ex)
            {
                backupException = true;
                ShowError(L.T("バックアップ中にエラーが発生しました"), ex);
            }
            finally
            {
                _backupRunning = false;
                _currentManager = null;
                _cts.Dispose();
                _cts = null;
                _runLock?.Dispose();
                _runLock = null;
                _lastManualProgress = null;
                _totalRunWatch.Reset();
                _etaWatch.Reset();
                if (!IsAnyBackupRunning) _runUiTimer.Stop();
                SetRunningUi(IsAnyBackupRunning, false);
                RefreshSide();
                RefreshRunningPresentation();
            }

            if (result != null && !dryRun)
            {
                _history = Logger.LoadHistory();
                UpdateTiles();
                RefreshSide();
                _ = CheckHealthAsync();
                if (_page == "backup" && _sideKey == "overview")
                    _ = RefreshOverviewSpaceAsync();
            }

            await HandlePostBackupCompletionAsync(result, dryRun, backupException);

            // バックアップで使ったメモリを返す（ウィンドウを閉じていれば画面も捨てる）
            if (Visible) MemoryTrimmer.Trim(workingSet: false);
            else ReleaseUiIfIdle();
        }

        private Panel BuildRunningBanner()
        {
            var host = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(58),
                BackColor = Theme.AccentSoft,
                Padding = new Padding(S(24), S(8), S(24), S(8)),
                Visible = false,
            };
            host.Paint += (s, e) =>
            {
                using var pen = new Pen(Theme.Separator);
                e.Graphics.DrawLine(pen, 0, host.Height - 1, host.Width, host.Height - 1);
            };

            var row = new RowPanel { Dock = DockStyle.Top, Height = S(30), BackColor = Theme.AccentSoft };
            lblBannerText = new ThemedLabel(ThemedLabel.Style.Body) { Height = S(26), OverrideColor = Theme.Text };
            lblBannerText.ApplyTheme();
            var btnShow = Btn(L.T("詳細を見る"), Glyph.Home, click: (s, e) => Navigate("backup", "overview"));
            btnShow.Height = S(28);
            btnShow.Width = btnShow.PreferredWidth();
            row.AddRight(btnShow).AddFill(lblBannerText);

            var barHost = new Panel { Dock = DockStyle.Bottom, Height = S(8), BackColor = Theme.AccentSoft };
            bannerProgress = new ThinProgress { Dock = DockStyle.Fill, Height = S(6) };
            barHost.Controls.Add(bannerProgress);

            host.Controls.Add(barHost);
            host.Controls.Add(row);
            return host;
        }

        private void UpdateRunningBannerVisibility()
        {
            if (!_uiBuilt || runBanner == null || runBanner.IsDisposed) return;
            bool show = IsAnyBackupRunning && !(_page == "backup" && _sideKey == "overview");
            if (runBanner.Visible != show)
                runBanner.Visible = show;
        }

        private void SetRunningUi(bool running, bool dryRun)
        {
            if (trayCancelItem != null)
                trayCancelItem.Enabled = running && !(_externalStatus?.CancelRequested ?? false);

            if (btnStart == null || btnStart.IsDisposed) return;

            bool externalOnly = !_backupRunning && _externalStatus != null;

            btnStart.Enabled = !running;
            btnPreview.Enabled = !running;
            btnCheck.Enabled = !running;
            SetTaskRunButtonsEnabled(!running);
            btnPause.Enabled = _backupRunning;
            btnCancel.Enabled = running && !(externalOnly && (_externalStatus?.CancelRequested ?? false));
            btnPause.Text = _currentManager is { IsPaused: true } ? L.T("再開") : L.T("一時停止");
            btnPause.Glyph = _currentManager is { IsPaused: true } ? Glyph.Play : Glyph.Pause;
            btnPause.Width = btnPause.PreferredWidth();

            btnStart.Text = externalOnly
                ? L.T("自動実行中...")
                : (running && !dryRun ? L.T("実行中...") : L.T("バックアップ開始"));
            btnStart.Width = Math.Max(btnStart.PreferredWidth(), S(170));
            btnPreview.Text = running && dryRun ? L.T("プレビュー中...") : L.T("プレビュー");
            btnPreview.Width = btnPreview.PreferredWidth();
            btnStart.Parent?.PerformLayout();

            runPanel.Visible = running;
            UpdateRunningBannerVisibility();

            if (running)
            {
                if (_lastManualProgress == null && _externalStatus == null)
                {
                    progress.Indeterminate = true;
                    bannerProgress.Indeterminate = true;
                    lblRunHeader.Text = dryRun ? L.T("プレビュー中") : L.T("バックアップ中");
                    lblRunMain.Text = L.T("準備中...");
                    lblRunFile.Text = "";
                    lblRunBytes.Text = "";
                }
            }
            else
            {
                progress.Indeterminate = false;
                bannerProgress.Indeterminate = false;
            }

            UpdatePostBackupActionUi(running, dryRun);
        }

        private void UpdateProgressUi(BackupProgress p)
        {
            if (!_backupRunning) return;

            if (p.TaskLabel != _etaTask)
            {
                _etaTask = p.TaskLabel;
                _etaWatch.Restart();
            }
            _lastManualProgress = p;
            RefreshRunningPresentation();
        }

        /// <summary>別プロセス（タスク スケジューラ）で動く自動バックアップの進捗を監視する</summary>
        private void PollExternalBackup()
        {
            if (IsDisposed || _backupRunning) return;

            bool hadExternal = _externalStatus != null;
            // 待機中は File.Exists だけで抜ける（メモリ・ロック取得の負荷をかけない）
            if (!hadExternal && !File.Exists(AppPaths.RunningStatusPath))
                return;

            var status = BackupStatusStore.TryReadActive(ignoreProcessId: Environment.ProcessId);
            if (status != null)
            {
                _externalStatus = status;
                if (!hadExternal)
                {
                    _externalPollTimer.Interval = 1000;
                    _runUiTimer.Start();
                    SetRunningUi(true, status.DryRun);
                    RefreshSide();
                }
                else if (btnCancel != null && !btnCancel.IsDisposed)
                {
                    btnCancel.Enabled = !status.CancelRequested;
                    if (trayCancelItem != null) trayCancelItem.Enabled = !status.CancelRequested;
                }
                RefreshRunningPresentation();
            }
            else if (hadExternal)
            {
                _externalStatus = null;
                _externalPollTimer.Interval = 2000;
                if (!_backupRunning) _runUiTimer.Stop();
                SetRunningUi(false, false);

                if (_uiBuilt)
                {
                    _history = Logger.LoadHistory();
                    UpdateTiles();
                    RefreshSide();
                    if (_page == "history") FillHistory();
                    else if (_page == "backup" && _taskIndex >= 0 && _taskIndex < _tasks.Count)
                        UpdateTaskLastResult(_tasks[_taskIndex]);
                }

                RefreshRunningPresentation();
                _ = CheckHealthAsync();
                _ = RefreshTaskStatusAsync();
            }
        }

        /// <summary>概要パネル・上部バナー・ウィンドウタイトル・トレイアイコンの実行中表示を最新の状態と経過時間で更新する</summary>
        private void RefreshRunningPresentation()
        {
            if (IsDisposed) return;

            if (!IsAnyBackupRunning)
            {
                if (Text != "FilesBackup") Text = "FilesBackup";
                RestoreIdleTrayIcon();
                UpdateRunningBannerVisibility();
                return;
            }

            bool isExternal = !_backupRunning && _externalStatus != null;
            bool dryRun = !isExternal && _runningDryRun;
            bool paused = !isExternal && _currentManager is { IsPaused: true };
            bool cancelling = isExternal
                ? (_externalStatus?.CancelRequested ?? false)
                : (_cts?.IsCancellationRequested ?? false);

            BackupPhase phase;
            string taskLabel;
            int taskIndex, taskCount, scanned, estimatedTotal, copied, deleted, errors;
            long bytesCopied, bytesPlanned;
            string current;
            TimeSpan totalElapsed, taskElapsed;

            if (isExternal)
            {
                var ext = _externalStatus!;
                phase = ext.Phase;
                taskLabel = ext.TaskLabel;
                taskIndex = ext.TaskIndex;
                taskCount = ext.TaskCount;
                scanned = ext.Scanned;
                estimatedTotal = ext.EstimatedTotal;
                copied = ext.Copied;
                bytesCopied = ext.BytesCopied;
                bytesPlanned = ext.BytesPlanned;
                deleted = ext.Deleted;
                errors = ext.Errors;
                current = ext.Current;
                var nowUtc = DateTime.UtcNow;
                totalElapsed = ext.StartedAtUtc > DateTime.MinValue ? nowUtc - ext.StartedAtUtc : TimeSpan.Zero;
                taskElapsed = ext.TaskStartedAtUtc > DateTime.MinValue ? nowUtc - ext.TaskStartedAtUtc : totalElapsed;
            }
            else if (_lastManualProgress is { } p)
            {
                phase = p.Phase;
                taskLabel = p.TaskLabel;
                taskIndex = p.TaskIndex;
                taskCount = p.TaskCount;
                scanned = p.Scanned;
                estimatedTotal = p.EstimatedTotal;
                copied = p.Copied;
                bytesCopied = p.BytesCopied;
                bytesPlanned = p.BytesPlanned;
                deleted = p.Deleted;
                errors = p.Errors;
                current = p.Current;
                totalElapsed = _totalRunWatch.Elapsed;
                taskElapsed = _etaWatch.Elapsed;
            }
            else
            {
                phase = BackupPhase.Scanning;
                taskLabel = "";
                taskIndex = 0;
                taskCount = _tasks.Count;
                scanned = estimatedTotal = copied = deleted = errors = 0;
                bytesCopied = bytesPlanned = 0;
                current = L.T("準備中...");
                totalElapsed = _totalRunWatch.Elapsed;
                taskElapsed = _etaWatch.Elapsed;
            }

            string elapsedText = FormatElapsed(totalElapsed);
            float? fraction = null;
            int? percent = null;
            string etaShort = "";
            if (estimatedTotal > 0 && scanned > 0)
            {
                float f = Math.Min(0.99f, (float)scanned / estimatedTotal);
                fraction = f;
                percent = Math.Clamp((int)Math.Floor(f * 100), 0, 99);
                if (!paused && f > 0.02f && taskElapsed.TotalSeconds > 5)
                {
                    var remaining = TimeSpan.FromSeconds(taskElapsed.TotalSeconds * (1 - f) / f);
                    etaShort = FormatEta(remaining);
                }
            }

            string stateTitle = cancelling
                ? (isExternal ? L.T("中止を要求しています...") : L.T("中止しています..."))
                : paused
                    ? L.T("一時停止中")
                    : isExternal
                        ? L.T("自動バックアップ実行中")
                        : dryRun ? L.T("プレビュー中") : L.T("バックアップ中");

            string shortState = paused
                ? L.T("一時停止中")
                : isExternal
                    ? L.T("自動バックアップ中")
                    : dryRun ? L.T("プレビュー中") : L.T("バックアップ中");

            string taskProgress = taskIndex > 0 && taskCount > 0 ? $" ({taskIndex}/{taskCount})" : "";
            string pctText = percent.HasValue ? $"　{percent.Value}%" : "";
            string etaHeader = etaShort.Length > 0 ? "　" + L.F("残り {0}", etaShort) : "";

            // ウィンドウタイトルとトレイアイコンを更新
            Text = percent.HasValue
                ? L.F("FilesBackup - {0} {1}%（{2}）", shortState, percent.Value, elapsedText)
                : L.F("FilesBackup - {0}（{1}）", shortState, elapsedText);
            ApplyTrayRunningState(shortState, percent, elapsedText);

            if (!_uiBuilt || lblRunMain == null || lblRunMain.IsDisposed) return;

            // 進捗バー
            if (fraction.HasValue)
            {
                progress.Indeterminate = false;
                progress.Value = fraction.Value;
                bannerProgress.Indeterminate = false;
                bannerProgress.Value = fraction.Value;
            }
            else
            {
                progress.Indeterminate = true;
                bannerProgress.Indeterminate = true;
            }

            // 概要パネル
            lblRunHeader.Text = $"{stateTitle}{taskProgress}{pctText}　{L.F("経過 {0}", elapsedText)}{etaHeader}";

            if (string.IsNullOrEmpty(taskLabel))
            {
                lblRunMain.Text = current;
                lblRunFile.Text = "";
                lblRunBytes.Text = "";
            }
            else
            {
                string phaseLabel = phase switch
                {
                    BackupPhase.Scanning => L.T("確認中"),
                    BackupPhase.Copying => L.T("コピー中"),
                    BackupPhase.Mirroring => L.T("ミラー削除中"),
                    _ => ""
                };
                string total = estimatedTotal > 0 ? L.F(" / 約{0:N0}", estimatedTotal) : "";
                lblRunMain.Text = L.F("{0}: {1}　確認済み {2:N0}{3} 件{4}", phaseLabel, taskLabel, scanned, total, "");
                lblRunFile.Text = string.IsNullOrEmpty(current) ? "" : current;
                string copiedLabel = dryRun ? L.T("コピー予定") : L.T("コピー済み");
                string planned = !dryRun && bytesPlanned > bytesCopied ? L.F(" / 予定 {0}", FormatBytes(bytesPlanned)) : "";
                lblRunBytes.Text = L.F("{0}: {1:N0} 件（{2}{3}）", copiedLabel, copied, FormatBytes(bytesCopied), planned) +
                                   (deleted > 0 ? L.F("　{0}: {1:N0} 件", dryRun ? L.T("削除予定") : L.T("削除"), deleted) : "") +
                                   (errors > 0 ? L.F("　エラー: {0:N0} 件", errors) : "");
            }

            // 上部の常時表示バナー
            string bannerTask = string.IsNullOrEmpty(taskLabel) ? "" : $" — {taskLabel}";
            string bannerErr = errors > 0 ? L.F("　エラー: {0:N0} 件", errors) : "";
            lblBannerText.Text = $"{stateTitle}{taskProgress}{bannerTask}{pctText}　{L.F("経過 {0}", elapsedText)}{bannerErr}";
            UpdateRunningBannerVisibility();
        }

        private static string FormatElapsed(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            int totalHours = (int)t.TotalHours;
            return totalHours > 0
                ? $"{totalHours:00}:{t.Minutes:00}:{t.Seconds:00}"
                : $"{t.Minutes:00}:{t.Seconds:00}";
        }

        private static string FormatEta(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return L.T("1分未満");
            if (t.TotalHours < 1) return L.F("約{0}分", (int)Math.Ceiling(t.TotalMinutes));
            return L.F("約{0}時間{1}分", (int)t.TotalHours, t.Minutes);
        }

        private async Task ShowResultAsync(BackupResult result, bool dryRun, string? extraNote = null, bool showBalloon = true)
        {
            var sb = new StringBuilder();
            if (dryRun)
                sb.AppendLine(result.Cancelled ? L.T("プレビューを中止しました。") : L.T("プレビュー結果（実際にはコピー・削除していません）"));
            else
                sb.AppendLine(result.Cancelled ? L.T("バックアップを中止しました。") : L.T("バックアップが完了しました。"));
            sb.AppendLine();

            string copyLabel = dryRun ? L.T("コピー予定") : L.T("コピー");
            string deleteLabel = dryRun ? L.T("削除予定") : L.T("削除");

            foreach (var t in result.TaskResults)
            {
                sb.AppendLine($"■ {t.Source} → {t.Destination}　[{L.T(t.Status)}]");
                if (t.FilesScanned > 0 || t.FilesCopied > 0)
                {
                    sb.Append(L.F("　{0}: {1:N0} 件（{2}）　スキップ: {3:N0} 件", copyLabel, t.FilesCopied, FormatBytes(t.BytesCopied), t.FilesSkipped));
                    if (t.FilesDeleted > 0) sb.Append(L.F("　{0}: {1:N0} 件", deleteLabel, t.FilesDeleted));
                    if (t.Errors > 0) sb.Append(L.F("　エラー: {0:N0} 件", t.Errors));
                    sb.AppendLine();
                }
                if (!string.IsNullOrEmpty(t.Message))
                    sb.AppendLine($"　{t.Message}");
            }

            if (dryRun)
            {
                sb.AppendLine();
                // 接続できなかった（延期した）コピー先や無効スキップのコピー先は問い合わせない。
                // NAS の応答待ちで画面が固まらないよう、空き容量は別のスレッドで取得し、応答が無ければ待たずに表示する
                var targets = DestinationSpaceProbe.CollectPreviewSpaceTargets(result.TaskResults);

                if (targets.Count > 0)
                {
                    var query = Task.Run(() => targets.Select(x => (x.Root, Free: NetworkPaths.GetFreeSpace(x.Path))).ToList());
                    if (await Task.WhenAny(query, Task.Delay(TimeSpan.FromSeconds(5))) == query && query.IsCompletedSuccessfully)
                    {
                        foreach (var (root, free) in query.Result)
                            if (free >= 0) sb.AppendLine(L.F("空き容量 {0}: {1}", root, FormatBytes(free)));
                    }
                    else
                    {
                        sb.AppendLine(L.T("空き容量: コピー先から応答が無いため確認できませんでした"));
                    }
                    if (IsDisposed) return;
                }
            }

            sb.AppendLine();
            sb.AppendLine(L.F("所要時間: {0}", FormatDuration(result.Duration)));
            if (result.Errors > 0)
                sb.AppendLine(L.F("エラー: {0:N0} 件（「履歴」の詳細またはログで確認できます）", result.Errors));
            if (!string.IsNullOrEmpty(extraNote))
                sb.AppendLine(extraNote);

            bool warn = result.Errors > 0 || result.Cancelled;
            if (!dryRun && !warn && showBalloon)
                trayIcon.ShowBalloonTip(5000, L.T("バックアップ完了"), L.F("コピー: {0:N0}件 / スキップ: {1:N0}件", result.FilesCopied, result.FilesSkipped), ToolTipIcon.Info);

            ShowBackupResultDialog(
                dryRun ? L.T("プレビュー") : (warn ? L.T("完了（確認が必要な項目あり）") : L.T("完了")),
                sb.ToString(),
                result);
        }

        // ================================================================
        // 履歴
        // ================================================================

        private Control BuildHistory()
        {
            var view = new Panel { BackColor = Theme.Surface, Padding = new Padding(S(40), S(34), S(40), S(34)) };

            historyHeader = new PageHeader(L.T("履歴"), L.T("行をダブルクリックすると、設定ごとの結果とエラー内容を表示します")) { Dock = DockStyle.Top, Height = S(72) };

            var buttons = new RowPanel { Dock = DockStyle.Top, Height = S(44), BackColor = Theme.Surface };
            buttons.AddLeft(Btn(L.T("ログを開く"), Glyph.Document, click: (s, e) => OpenLatestLog()));
            buttons.AddLeft(Btn(L.T("ログフォルダを開く"), Glyph.Folder, click: (s, e) => OpenFolder(AppPaths.LogDir)));
            buttons.AddRight(Btn(L.T("履歴をクリア"), Glyph.Delete, ButtonKind.Danger, (s, e) => ClearHistory()));

            var spacer = new Panel { Dock = DockStyle.Top, Height = S(14), BackColor = Theme.Surface };

            var listHost = new RoundedPanel { Dock = DockStyle.Fill, FillColor = Theme.Card, BorderColor = Theme.CardBorder, Radius = 14, Padding = new Padding(S(10)) };
            var historyRowImages = new ImageList { ImageSize = new Size(1, S(30)) };
            lvHistory = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                OwnerDraw = true,
                SmallImageList = historyRowImages,
            };
            lvHistory.Disposed += (s, e) => historyRowImages.Dispose();
            lvHistory.Columns.Add(L.T("日時"), S(128));
            lvHistory.Columns.Add(L.T("種別"), S(60));
            lvHistory.Columns.Add(L.T("所要時間"), S(80));
            lvHistory.Columns.Add(L.T("コピー"), S(64), HorizontalAlignment.Right);
            lvHistory.Columns.Add(L.T("スキップ"), S(84), HorizontalAlignment.Right);
            lvHistory.Columns.Add(L.T("削除"), S(60), HorizontalAlignment.Right);
            lvHistory.Columns.Add(L.T("エラー"), S(52), HorizontalAlignment.Right);
            lvHistory.Columns.Add(L.T("コピー量"), S(84), HorizontalAlignment.Right);
            lvHistory.Columns.Add(L.T("状態"), S(110));
            lvHistory.DrawColumnHeader += ListView_DrawColumnHeader;
            lvHistory.DrawItem += (s, e) => e.DrawDefault = true;
            lvHistory.DrawSubItem += (s, e) => e.DrawDefault = true;
            lvHistory.Resize += (s, e) => { if (lvHistory.Columns.Count > 0) lvHistory.Columns[^1].Width = -2; };
            lvHistory.DoubleClick += lvHistory_DoubleClick;
            lvHistory.HandleCreated += (s, e) => DarkScrollbars(lvHistory);
            listHost.Controls.Add(lvHistory);

            view.Controls.Add(listHost);
            view.Controls.Add(spacer);
            view.Controls.Add(buttons);
            view.Controls.Add(historyHeader);
            return view;
        }

        private void ListView_DrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var brush = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(brush, e.Bounds);
            using (var pen = new Pen(Theme.Separator))
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                        (e.Header?.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", Theme.Small, Rectangle.Inflate(e.Bounds, -S(6), 0), Theme.TextMuted, flags);
        }

        private static string HistoryState(BackupResult h) => HistoryDisplay.HistoryState(h);

        private void FillHistory()
        {
            IEnumerable<BackupResult> items = _history.AsEnumerable().Reverse();
            items = _sideKey switch
            {
                "auto" => items.Where(h => h.Trigger == "auto"),
                "manual" => items.Where(h => h.Trigger == "manual"),
                "ok" => items.Where(h => HistoryState(h) == "ok"),
                "warn" => items.Where(h => HistoryState(h) == "warn"),
                "cancel" => items.Where(h => h.Cancelled),
                _ => items,
            };

            historyHeader.TitleLabel.Text = _sideKey switch
            {
                "auto" => L.T("履歴：自動実行"),
                "manual" => L.T("履歴：手動実行"),
                "ok" => L.T("履歴：完了"),
                "warn" => L.T("履歴：要確認"),
                "cancel" => L.T("履歴：中止"),
                _ => L.T("履歴"),
            };

            lvHistory.BeginUpdate();
            try
            {
                lvHistory.Items.Clear();
                foreach (var h in items)
                {
                    var item = new ListViewItem(h.Timestamp.ToString("yyyy/MM/dd HH:mm")) { Tag = h };
                    item.SubItems.Add(TriggerLabel(h.Trigger));
                    item.SubItems.Add(FormatDuration(h.Duration));
                    item.SubItems.Add($"{h.FilesCopied:N0}");
                    item.SubItems.Add($"{h.FilesSkipped:N0}");
                    item.SubItems.Add($"{h.FilesDeleted:N0}");
                    item.SubItems.Add($"{h.Errors:N0}");
                    item.SubItems.Add(FormatBytes(h.BytesCopied));
                    item.SubItems.Add(SummaryStatus(h));
                    if (HistoryState(h) != "ok") item.ForeColor = h.Cancelled ? Theme.TextMuted : Theme.Danger;
                    lvHistory.Items.Add(item);
                }
            }
            finally
            {
                lvHistory.EndUpdate();
            }
        }

        private static string SummaryStatus(BackupResult h) => HistoryDisplay.SummaryStatus(h);

        private void lvHistory_DoubleClick(object? sender, EventArgs e)
        {
            if (lvHistory.SelectedItems.Count == 0 || lvHistory.SelectedItems[0].Tag is not BackupResult h) return;

            var sb = new StringBuilder();
            sb.AppendLine(L.F("日時: {0:yyyy/MM/dd HH:mm:ss}（{1}）", h.Timestamp, TriggerLabel(h.Trigger)));
            sb.AppendLine(L.F("所要時間: {0}", FormatDuration(h.Duration)));
            sb.AppendLine(L.F("コピー: {0:N0} 件（{1}）　スキップ: {2:N0} 件　削除: {3:N0} 件　エラー: {4:N0} 件", h.FilesCopied, FormatBytes(h.BytesCopied), h.FilesSkipped, h.FilesDeleted, h.Errors));
            if (h.Cancelled) sb.AppendLine(L.T("※ 途中で中止されました"));
            sb.AppendLine();

            if (h.TaskResults.Count > 0)
            {
                sb.AppendLine(L.T("【設定ごとの結果】"));
                foreach (var t in h.TaskResults)
                {
                    sb.AppendLine($"■ {t.Source} → {t.Destination}　{(string.IsNullOrEmpty(t.Status) ? "" : $"[{L.T(t.Status)}]")}");
                    sb.AppendLine(L.F("　コピー {0:N0} 件（{1}）／スキップ {2:N0} 件／削除 {3:N0} 件／エラー {4:N0} 件", t.FilesCopied, FormatBytes(t.BytesCopied), t.FilesSkipped, t.FilesDeleted, t.Errors));
                    if (!string.IsNullOrEmpty(t.Message)) sb.AppendLine($"　{t.Message}");
                }
                sb.AppendLine();
            }

            if (h.ErrorMessages.Count > 0)
            {
                sb.AppendLine(L.F("【エラー内容】（先頭 {0:N0} 件）", h.ErrorMessages.Count));
                foreach (var m in h.ErrorMessages) sb.AppendLine(m);
            }

            ShowHistoryDetailDialog(h, sb.ToString());
        }

        private void ClearHistory()
        {
            if (MessageBox.Show(L.T("履歴を全て削除しますか？"), L.T("確認"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Logger.SaveHistory(new List<BackupResult>());
            _history = Logger.LoadHistory();
            FillHistory();
            UpdateTiles();
            RefreshSide();
        }

        private static void OpenLatestLog()
        {
            string logPath = Logger.GetLogPath();
            if (!File.Exists(logPath) && Directory.Exists(AppPaths.LogDir))
                logPath = new DirectoryInfo(AppPaths.LogDir).GetFiles("*.log").OrderByDescending(f => f.LastWriteTime).FirstOrDefault()?.FullName ?? "";

            if (File.Exists(logPath))
            {
                var psi = new ProcessStartInfo("notepad.exe");
                psi.ArgumentList.Add(logPath);
                Process.Start(psi);
            }
            else
                MessageBox.Show(L.T("ログファイルがありません。"), "FilesBackup", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ================================================================
        // スケジュール
        // ================================================================

        private Control BuildSchedule()
        {
            var page = NewPage();
            scheduleHeader = new PageHeader(L.T("スケジュール"), L.T("Windows のタスク スケジューラに登録して、自動でバックアップします"));
            page.Controls.Add(scheduleHeader);

            // 以前の版のタスクが残っている間は、開くたびに見えるよう、いちばん上に出し続ける
            bannerLegacyTask = new Card(L.T("以前の版のタスクが残っています")) { FillColor = Theme.DangerSoft, BorderColor = Theme.DangerSoft };
            bannerLegacyTask.Body.BackColor = Theme.DangerSoft;
            lblLegacyTask = Label("", height: 100);
            lblLegacyTask.SizeChanged += (s, e) => FitLegacyTaskLabel();
            bannerLegacyTask.Add(lblLegacyTask);
            bannerLegacyTask.Visible = false;
            page.Controls.Add(bannerLegacyTask);

            bannerScheduleUnsaved = new Card { FillColor = Theme.AccentSoft, BorderColor = Theme.AccentSoft };
            var bannerScheduleRow = new RowPanel { Height = S(38), BackColor = Theme.AccentSoft };
            bannerScheduleRow.AddFill(Label(L.T("スケジュールに保存されていない変更があります。"), height: 24));
            bannerScheduleRow.AddRight(Btn(L.T("変更を保存"), Glyph.Save, ButtonKind.Primary, (s, e) => SaveSchedule(showMessage: true)));
            bannerScheduleUnsaved.Body.BackColor = Theme.AccentSoft;
            bannerScheduleUnsaved.Add(bannerScheduleRow);
            bannerScheduleUnsaved.Visible = _scheduleDirty;
            page.Controls.Add(bannerScheduleUnsaved);

            var timing = new Card(L.T("実行のタイミング"), L.T("実行頻度は左の一覧で選びます"));
            lblFrequency = Label("", ThemedLabel.Style.Body, 24);
            cmbHour = Combo(Enumerable.Range(0, 24).Select(h => h.ToString("00")), 80);
            cmbMinute = Combo(Enumerable.Range(0, 60).Select(m => m.ToString("00")), 80);
            rowTime = new RowPanel { Height = S(38), BackColor = Theme.Card };
            var colon = Label(":", width: 14);
            colon.AutoEllipsis = false;
            colon.TextAlign = ContentAlignment.MiddleCenter;
            rowTime.AddLeft(Label(L.T("時刻"), width: 60)).AddLeft(cmbHour).AddLeft(colon).AddLeft(cmbMinute);
            dayChips = new DayChips { Height = S(40), Width = S(7 * 48) };
            rowDays = new RowPanel { Height = S(44), BackColor = Theme.Card };
            rowDays.AddLeft(Label(L.T("曜日"), width: 60)).AddLeft(dayChips);
            timing.Add(lblFrequency, rowTime, rowDays);
            page.Controls.Add(timing);

            var conditions = new Card(L.T("実行の条件"));
            tglHighest = Toggle(L.T("最高特権で実行する"), L.T("管理者権限が必要なフォルダがある場合だけオンにします（登録に管理者権限が必要）"));
            tglAcOnly = Toggle(L.T("AC電源に接続している時だけ実行する"));
            tglWake = Toggle(L.T("スリープ中なら、スリープを解除して実行する"));
            tglNotify = Toggle(L.T("予定の実行が行われていなければ知らせる"), L.T("PC の電源が切れていた場合などに、アプリを開いたときに今すぐ実行するか確認します"));
            // 最高特権を使えない版ではスイッチを出さず、以前の設定で指定されているときだけ理由を知らせる
            if (AppEdition.CanRunTaskHighest)
            {
                conditions.Add(tglHighest);
            }
            else
            {
                lblHighestUnavailable = Label(L.T("以前の設定の「最高特権で実行する」は、Microsoft Store 版では使えません。標準権限で実行するので、管理者権限が必要なフォルダはバックアップできません"),
                    ThemedLabel.Style.Small, 40);
                conditions.Add(lblHighestUnavailable);
            }
            conditions.Add(tglAcOnly, tglWake, tglNotify);
            page.Controls.Add(conditions);

            btnSaveSchedule = Btn(L.T("スケジュールを保存"), Glyph.Save, ButtonKind.Primary, (s, e) => SaveSchedule(showMessage: true));
            btnUnregisterSchedule = Btn(L.T("スケジュールを解除"), Glyph.Delete, ButtonKind.Danger, (s, e) => UnregisterSchedule());
            var actions = new RowPanel { Height = S(40), BackColor = Theme.Surface };
            actions.AddRight(btnSaveSchedule);
            actions.AddLeft(btnUnregisterSchedule);
            page.Controls.Add(actions);

            var status = new Card(L.T("登録状況"));
            lblScheduleStatus = Label("", ThemedLabel.Style.Body, AppEdition.CanRunTaskHighest ? 74 : 96);   // Store 版は最高特権の案内の分だけ高くする
            status.Add(lblScheduleStatus);
            page.Controls.Add(status);

            EventHandler dirty = (s, e) => { if (!_loading) { CaptureScheduleUi(); MarkScheduleDirty(); } };
            cmbHour.SelectedIndexChanged += dirty;
            cmbMinute.SelectedIndexChanged += dirty;
            dayChips.SelectionChanged += dirty;
            tglHighest.CheckedChanged += dirty;
            tglAcOnly.CheckedChanged += dirty;
            tglWake.CheckedChanged += dirty;
            tglNotify.CheckedChanged += dirty;

            return page;
        }

        private void LoadScheduleUi()
        {
            _loading = true;
            try
            {
                lblFrequency.Text = _schedule.Frequency switch
                {
                    "毎週" => L.T("毎週、選んだ曜日に実行します"),
                    "起動時" => L.T("サインイン時に実行します"),
                    _ => L.T("毎日、決まった時刻に実行します"),
                };
                cmbHour.SelectedIndex = Math.Clamp(_schedule.Time.Hours, 0, 23);
                cmbMinute.SelectedIndex = Math.Clamp(_schedule.Time.Minutes, 0, 59);
                rowTime.Enabled = _schedule.Frequency != "起動時";
                rowDays.Visible = _schedule.Frequency == "毎週";
                dayChips.SetSelected(_schedule.DaysOfWeek ?? new List<DayOfWeek>());
                tglHighest.Checked = _schedule.EffectiveHighest;
                tglAcOnly.Checked = _schedule.AcPowerOnly;
                tglWake.Checked = _schedule.WakeToRun;
                tglNotify.Checked = _schedule.NotifyMissedRuns;
                btnSaveSchedule.Highlighted = _scheduleDirty;
                if (bannerScheduleUnsaved != null && !bannerScheduleUnsaved.IsDisposed)
                    bannerScheduleUnsaved.Visible = _scheduleDirty;
                UpdateScheduleStatus();
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>画面の内容を _schedule に書き戻す（テーマ切替で画面を作り直す前にも呼ぶ）</summary>
        private void CaptureScheduleUi()
        {
            if (cmbHour == null || cmbHour.IsDisposed || cmbHour.SelectedIndex < 0) return;
            _schedule.Time = new TimeSpan(cmbHour.SelectedIndex, Math.Max(0, cmbMinute.SelectedIndex), 0);
            _schedule.DaysOfWeek = _schedule.Frequency == "毎週" ? dayChips.Selected.OrderBy(d => d).ToList() : null;
            // 最高特権を使えない版では、保存するまで以前の設定の値を残す（ConfigStore.SaveSchedule で false にする）
            if (AppEdition.CanRunTaskHighest) _schedule.RunWithHighestPrivileges = tglHighest.Checked;
            _schedule.AcPowerOnly = tglAcOnly.Checked;
            _schedule.WakeToRun = tglWake.Checked;
            _schedule.NotifyMissedRuns = tglNotify.Checked;
        }

        private void MarkScheduleDirty()
        {
            _scheduleDirty = true;
            if (bannerScheduleUnsaved != null && !bannerScheduleUnsaved.IsDisposed) bannerScheduleUnsaved.Visible = true;
            if (btnSaveSchedule != null && !btnSaveSchedule.IsDisposed) btnSaveSchedule.Highlighted = true;
            if (_page == "schedule") RefreshSide();
        }

        private bool SaveSchedule(bool showMessage = true)
        {
            CaptureScheduleUi();
            if (_schedule.Frequency == "毎週" && (_schedule.DaysOfWeek == null || _schedule.DaysOfWeek.Count == 0))
            {
                MessageBox.Show(L.T("曜日を1つ以上選んでください。"), L.T("入力エラー"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return RegisterSchedule(_schedule, showMessage: showMessage);
        }

        private bool RegisterSchedule(ScheduleConfig config, bool showMessage, bool overwriteOtherUsersTask = false)
        {
            try
            {
                // パッケージ版は、アプリ実行エイリアスを通してタスクから起動する。無効にされていると、登録しても実行できない
                if (!PackageInfo.LaunchPathExists)
                {
                    MessageBox.Show(AliasMissingMessage(), L.T("スケジュールを登録できません"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }

                // 共通の設定が読み取り専用なら、登録する前にやめる（タスクだけが新しい内容で登録されないように）
                AppPaths.EnsureConfigWritable(AppPaths.ScheduleConfigPath);

                SchedulerService.Register(config, PackageInfo.LaunchPath, overwriteOtherUsersTask);
                ConfigStore.SaveSchedule(config);
                _scheduleDirty = false;
                RefreshScheduleStatus();
                string done = L.T("スケジュールを保存し、タスクに登録しました。");
                if (_taskStatus != null && SchedulerService.LegacyTaskWarning(_taskStatus) is string legacyWarning)
                    MessageBox.Show(done + "\n\n" + legacyWarning, L.T("以前の版のタスクが残っています"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else if (showMessage)
                    MessageBox.Show(done, L.T("完了"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (SchedulerService.TaskOwnedByOtherUserException ex)
            {
                // タスク名はユーザーごとに異なるが、同じ名前のタスクを別のユーザーが手動で作っている場合がある。
                // 上書きすると、そのユーザーの自動バックアップは止まる
                var answer = MessageBox.Show(
                    L.F("この PC には、別のユーザー（{0}）が登録した自動バックアップのタスクがあります。\n上書きすると、そのユーザーの自動バックアップは動かなくなります。\n\n上書きして登録しますか？", ex.Owner),
                    L.T("別のユーザーのタスクがあります"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                return answer == DialogResult.Yes && RegisterSchedule(config, showMessage, overwriteOtherUsersTask: true);
            }
            catch (UnauthorizedAccessException) when (!AppEdition.CanRestartElevated)
            {
                try { ConfigStore.SaveSchedule(config); _scheduleDirty = false; }
                catch (Exception saveError)
                {
                    ShowSaveError(L.T("スケジュールの保存に失敗しました"), saveError);
                    return false;
                }

                // 以前の版が管理者として登録したタスクは、標準権限では置き換えられない
                MessageBox.Show(
                    L.F("設定は保存しましたが、タスク スケジューラに登録できませんでした。\n以前の版が管理者として登録したタスクが残っていると、Microsoft Store 版からは置き換えられません。\n\nWindows の「タスク スケジューラ」を管理者として開き、次のタスクを削除してから、「スケジュールを保存」をもう一度押してください。\n\n{0}", SchedulerService.TaskName),
                    L.T("スケジュールを登録できません"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            catch (UnauthorizedAccessException) when (!IsElevated)
            {
                // 最高特権での登録や、管理者が登録した既存タスクの置き換えには管理者権限が必要
                bool saved = false;
                try { ConfigStore.SaveSchedule(config); _scheduleDirty = false; saved = true; } catch { }

                string saveNote = saved
                    ? L.T("設定は保存しました。管理者としてアプリを再起動しますか？\n再起動後に「スケジュールを保存」をもう一度押してください。")
                    : L.T("管理者運用モードのため設定の保存にも管理者権限が必要です。管理者としてアプリを再起動しますか？\n再起動後にスケジュールを設定し直して「スケジュールを保存」を押してください。");
                var answer = MessageBox.Show(
                    L.T("タスク スケジューラへの登録に管理者権限が必要です。\n") +
                    L.T("（「最高特権で実行する」がオンの場合や、以前のバージョンが管理者として登録したタスクを置き換える場合）\n\n") +
                    saveNote,
                    L.T("管理者権限が必要です"), MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (answer == DialogResult.Yes)
                    RestartApp(elevated: true);
                return false;
            }
            catch (Exception ex)
            {
                ShowSaveError(L.T("スケジュールの保存に失敗しました"), ex);
                return false;
            }
            finally
            {
                RefreshScheduleStatus();
            }
        }

        private static string AliasMissingMessage() =>
            L.T("アプリ実行エイリアスが見つかりません。\nWindows の「設定」→「アプリ」→「詳細設定」→「アプリ実行エイリアス」で FilesBackup をオンにしてから、もう一度お試しください。\n（別のアカウントで管理者として昇格して開いている場合は、普段のアカウントでアプリを開いて操作してください）") +
            "\n\n" + PackageInfo.AliasPath;

        /// <summary>登録状況の表示を、タスク スケジューラの現在の状態に更新する</summary>
        private void RefreshScheduleStatus()
        {
            _taskStatus = SchedulerService.GetStatus();
            if (bannerScheduleUnsaved != null && !bannerScheduleUnsaved.IsDisposed) bannerScheduleUnsaved.Visible = _scheduleDirty;
            if (btnSaveSchedule != null && !btnSaveSchedule.IsDisposed) btnSaveSchedule.Highlighted = _scheduleDirty;
            UpdateScheduleStatus();
            UpdateTiles();
            if (_page == "schedule") RefreshSide();
        }

        /// <summary>スケジュールを解除する（タスク スケジューラから自動実行のタスクを削除する。設定は残る）</summary>
        private void UnregisterSchedule()
        {
            try
            {
                var status = SchedulerService.GetStatus();
                if (!string.IsNullOrEmpty(status.Error))
                {
                    ShowError(L.T("スケジュールを解除できませんでした"), new InvalidOperationException(status.Error));
                    return;
                }
                if (!status.Exists)
                {
                    MessageBox.Show(L.T("タスク スケジューラには登録されていません。"), L.T("確認"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                string message = L.F("タスク スケジューラの自動実行（{0}）を削除します。\n時刻などの設定は残るので、「スケジュールを保存」でもう一度登録できます。", status.TaskName ?? SchedulerService.TaskName);
                if (!string.IsNullOrEmpty(status.OtherUserOwner))
                    message += "\n\n" + L.F("※ 別のユーザー（{0}）が登録したタスクです。削除すると、そのユーザーの自動バックアップも動かなくなります。", status.OtherUserOwner);
                if (MessageBox.Show(message, L.T("スケジュールを解除"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;

                SchedulerService.Unregister();
                MessageBox.Show(L.T("スケジュールを解除しました。"), L.T("完了"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (UnauthorizedAccessException) when (!AppEdition.CanRestartElevated)
            {
                MessageBox.Show(
                    L.F("このタスクは管理者として登録されているため、Microsoft Store 版からは削除できません。\nWindows の「タスク スケジューラ」を管理者として開き、次のタスクを削除してください。\n\n{0}", SchedulerService.GetStatus().TaskName ?? SchedulerService.TaskName),
                    L.T("スケジュールを解除できませんでした"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (UnauthorizedAccessException) when (!IsElevated)
            {
                // 管理者が登録したタスクの削除には管理者権限が必要
                var answer = MessageBox.Show(
                    L.T("タスクの削除に管理者権限が必要です。管理者としてアプリを再起動しますか？\n再起動後に「スケジュールを解除」をもう一度押してください。"),
                    L.T("管理者権限が必要です"), MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (answer == DialogResult.Yes)
                    RestartApp(elevated: true);
            }
            catch (Exception ex)
            {
                ShowError(L.T("スケジュールを解除できませんでした"), ex);
            }
            finally
            {
                RefreshScheduleStatus();
            }
        }

        private void UpdateScheduleStatus()
        {
            if (lblScheduleStatus == null || lblScheduleStatus.IsDisposed) return;
            if (lblHighestUnavailable != null) lblHighestUnavailable.Visible = _schedule.RequestsHighest;
            var sb = new StringBuilder();
            var status = _taskStatus ?? SchedulerService.GetStatus();

            string? legacyWarning = SchedulerService.LegacyTaskWarning(status);
            lblLegacyTask.Text = legacyWarning ?? "";
            FitLegacyTaskLabel();
            bannerLegacyTask.Visible = legacyWarning != null;

            if (!string.IsNullOrEmpty(status.Error))
                sb.AppendLine(L.F("タスクの状態を取得できませんでした（{0}）", status.Error));
            else if (!status.Exists)
                sb.AppendLine(L.T("タスク スケジューラに未登録です。「スケジュールを保存」で登録されます。"));
            else
            {
                sb.AppendLine(L.F("登録済み（{0}）　次回: {1}　前回: {2}", L.T(status.RunLevel), FormatDate(status.NextRun), FormatDate(status.LastRun)));
                foreach (string note in SchedulerService.StatusNotes(status))
                    sb.AppendLine(note);
            }
            if (!PackageInfo.LaunchPathExists)
                sb.AppendLine(L.T("※ アプリ実行エイリアスが見つかりません。Windows の「設定」→「アプリ」→「詳細設定」→「アプリ実行エイリアス」で FilesBackup をオンにしてください"));

            var last = _history.LastOrDefault();
            if (last != null)
                sb.AppendLine(L.F("最後のバックアップ: {0:yyyy/MM/dd HH:mm}（{1}、コピー {2:N0} 件、エラー {3:N0} 件）", last.Timestamp, TriggerLabel(last.Trigger), last.FilesCopied, last.Errors));

            lblScheduleStatus.Text = sb.ToString().TrimEnd();
            if (btnUnregisterSchedule != null && !btnUnregisterSchedule.IsDisposed)
                btnUnregisterSchedule.Enabled = status.Exists || !string.IsNullOrEmpty(status.Error);
        }

        /// <summary>警告の全文が見えるように、文言と幅に合わせて高さを決める</summary>
        private void FitLegacyTaskLabel()
        {
            if (lblLegacyTask.IsDisposed || lblLegacyTask.Text.Length == 0) return;
            int height = TextRenderer.MeasureText(lblLegacyTask.Text, lblLegacyTask.Font, new Size(lblLegacyTask.Width, int.MaxValue),
                TextFormatFlags.WordBreak).Height + S(6);
            if (lblLegacyTask.Height != height) lblLegacyTask.Height = height;
        }

        private static string ScheduleSummary(ScheduleConfig s)
        {
            string time = $"{s.Time.Hours:00}:{s.Time.Minutes:00}";
            return s.Frequency switch
            {
                "毎週" => L.F("毎週 {0} {1}", string.Join(L.IsEnglish ? ", " : "・", (s.DaysOfWeek ?? new()).OrderBy(d => d).Select(DayName)), time),
                "起動時" => L.T("サインイン時"),
                _ => L.F("毎日 {0}", time),
            };
        }

        /// <summary>曜日の短い名前（英語では Sun・Mon …）。手で書き換えた設定などの範囲外の値は "?"</summary>
        private static string DayName(DayOfWeek d) =>
            !Enum.IsDefined(d) ? "?" :
            L.IsEnglish ? System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[(int)d] : "日月火水木金土"[(int)d].ToString();

        private static string FormatDate(DateTime? value) => value?.ToString("yyyy/MM/dd HH:mm") ?? "—";

        // ================================================================
        // 除外設定
        // ================================================================

        private Control BuildIgnore()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("除外設定"), L.T("コピーしないファイルやフォルダを指定します")));

            bannerIgnoreUnsaved = new Card { FillColor = Theme.AccentSoft, BorderColor = Theme.AccentSoft };
            var bannerIgnoreRow = new RowPanel { Height = S(38), BackColor = Theme.AccentSoft };
            bannerIgnoreRow.AddFill(Label(L.T("除外設定に保存されていない変更があります。"), height: 24));
            bannerIgnoreRow.AddRight(Btn(L.T("変更を保存"), Glyph.Save, ButtonKind.Primary, (s, e) => SaveIgnore(showMessage: true)));
            bannerIgnoreUnsaved.Body.BackColor = Theme.AccentSoft;
            bannerIgnoreUnsaved.Add(bannerIgnoreRow);
            bannerIgnoreUnsaved.Visible = _ignoreDirty;
            page.Controls.Add(bannerIgnoreUnsaved);

            var add = new Card(L.T("除外を追加"));
            cmbIgnoreKind = Combo(IgnoreKindLabels.Select(L.T), 150);
            inIgnore = new ModernInput { Height = S(38) };
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddLeft(cmbIgnoreKind).AddFill(inIgnore).AddRight(Btn(L.T("追加"), Glyph.Add, ButtonKind.Primary, (s, e) => AddIgnoreFromInput()));
            var row2 = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row2.AddLeft(Btn(L.T("ファイルを選択"), Glyph.OpenFile, click: (s, e) => PickIgnoreFile()));
            // 「フォルダを選択」は他の画面では Browse と訳すが、ここは「ファイルを選択」と並ぶので訳し分ける
            row2.AddLeft(Btn(L.IsEnglish ? "Choose folder" : "フォルダを選択", Glyph.Folder, click: (s, e) => PickIgnoreFolder()));
            lblIgnoreHint = Label("", ThemedLabel.Style.Small, 20);
            add.Add(row, row2, lblIgnoreHint);
            page.Controls.Add(add);

            var presets = new Card(L.T("定番プリセット"), L.T("よく使われる除外ルールをまとめて追加します（既にある項目は重複して追加しません）"));
            var presetRow = new RowPanel { Height = S(40), BackColor = Theme.Card };
            foreach (var preset in IgnorePresets.All)
            {
                var p = preset;
                presetRow.AddLeft(Btn(L.T(p.NameJa), Glyph.Add, click: (s, e) => ApplyIgnorePreset(p)));
            }
            lblPresetStatus = Label("", ThemedLabel.Style.Small, 20);
            presets.Add(presetRow, lblPresetStatus);
            page.Controls.Add(presets);

            var testCard = new Card(L.T("パスをテスト"), L.T("任意のファイルやフォルダのパスを入力すると、編集中のルールで除外されるかすぐに確認できます（隠し/システム属性・リンクによる除外は判定に含みません）"));
            inIgnoreTest = new ModernInput { Height = S(38), Placeholder = L.T(@"例: C:\work\app\node_modules\index.js、D:\docs\temp.tmp") };
            lblIgnoreTestResult = Label(L.T("パスを入力すると判定結果を表示します"), ThemedLabel.Style.Small, 22);
            inIgnoreTest.ValueChanged += (s, e) => UpdateIgnoreTestResult();
            testCard.Add(inIgnoreTest, lblIgnoreTestResult);
            page.Controls.Add(testCard);

            cardIgnoreList = new Card(L.T("すべて"));
            lstIgnore = new ListBox
            {
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = S(38),
                Height = S(38 * 7 + 4),
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                IntegralHeight = false,
                SelectionMode = SelectionMode.MultiExtended,
            };
            lstIgnore.DrawItem += lstIgnore_DrawItem;
            lstIgnore.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelectedIgnore(); };
            lstIgnore.HandleCreated += (s, e) => DarkScrollbars(lstIgnore);
            var listActions = new RowPanel { Height = S(40), BackColor = Theme.Card };
            listActions.AddFill(Label(L.T("Delete キーでも削除できます（ファイル・フォルダのドラッグ＆ドロップで追加）"), ThemedLabel.Style.Small, 20));
            listActions.AddRight(Btn(L.T("選択した項目を削除"), Glyph.Delete, ButtonKind.Danger, (s, e) => RemoveSelectedIgnore()));
            cardIgnoreList.Add(lstIgnore, listActions);
            EnableIgnoreListDrop(lstIgnore, cardIgnoreList, cardIgnoreList.Body);
            page.Controls.Add(cardIgnoreList);

            btnSaveIgnore = Btn(L.T("除外設定を保存"), Glyph.Save, ButtonKind.Primary, (s, e) => SaveIgnore(showMessage: true));
            btnSaveIgnore.Highlighted = _ignoreDirty;
            var actions = new RowPanel { Height = S(40), BackColor = Theme.Surface };
            actions.AddRight(btnSaveIgnore);
            page.Controls.Add(actions);

            var opt = new Card(L.T("オプション"), L.T("手動実行と自動実行の両方に適用されます（変更はすぐに保存されます）"));
            tglHidden = Toggle(L.T("隠し/システム属性のファイル・フォルダを除外する"));
            tglLinks = Toggle(L.T("ジャンクション/シンボリックリンクを辿る"), L.T("通常はオフにしてください。リンク先の意図しない範囲までコピーする恐れがあります"));
            opt.Add(tglHidden, tglLinks,
                Label(L.T("各ドライブ直下の System Volume Information・$RECYCLE.BIN・pagefile.sys などは常に除外します"), ThemedLabel.Style.Small, 20));
            page.Controls.Add(opt);

            _loading = true;
            tglHidden.Checked = _options.SkipHiddenAndSystem;
            tglLinks.Checked = _options.FollowReparsePoints;
            cmbIgnoreKind.SelectedIndex = 0;
            _loading = false;

            tglHidden.CheckedChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.SkipHiddenAndSystem = tglHidden.Checked, () => tglHidden.Checked = _options.SkipHiddenAndSystem);
            };
            tglLinks.CheckedChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.FollowReparsePoints = tglLinks.Checked, () => tglLinks.Checked = _options.FollowReparsePoints);
            };
            cmbIgnoreKind.SelectedIndexChanged += (s, e) => UpdateIgnoreHint();
            inIgnore.Box.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { AddIgnoreFromInput(); e.SuppressKeyPress = true; } };
            UpdateIgnoreHint();

            return page;
        }

        private void UpdateIgnoreHint()
        {
            var kind = (IgnoreRuleKind)Math.Max(0, cmbIgnoreKind.SelectedIndex);
            (lblIgnoreHint.Text, inIgnore.Placeholder) = kind switch
            {
                IgnoreRuleKind.Path => (L.T("そのファイル、またはそのフォルダと配下すべてを除外します"), L.T(@"例: F:\steam")),
                IgnoreRuleKind.Extension => (L.T("その拡張子のファイルを除外します"), L.T("例: .tmp")),
                IgnoreRuleKind.Pattern => (L.T("* は区切り内の任意の文字、** はフォルダをまたぐ任意の文字、? は1文字"), L.T("例: **/Cache/**")),
                _ => (L.T("どこにあっても、この名前のフォルダを除外します"), L.T("例: .git、node_modules")),
            };
        }

        private void ApplyIgnorePreset(IgnorePreset preset)
        {
            var result = IgnorePresets.ApplyTo(_ignore, preset);
            if (result.AddedCount == 0)
            {
                if (lblPresetStatus != null && !lblPresetStatus.IsDisposed)
                    lblPresetStatus.Text = L.F("「{0}」の項目はすべて既に追加されています。", L.T(preset.NameJa));
                return;
            }

            MarkIgnoreDirty();
            FillIgnoreList();
            RefreshSide();
            UpdateIgnoreTestResult();
            if (lblPresetStatus != null && !lblPresetStatus.IsDisposed)
            {
                lblPresetStatus.Text = result.SkippedCount > 0
                    ? L.F("「{0}」から {1} 件を追加しました（重複 {2} 件はスキップ）", L.T(preset.NameJa), result.AddedCount, result.SkippedCount)
                    : L.F("「{0}」から {1} 件を追加しました", L.T(preset.NameJa), result.AddedCount);
            }
        }

        private void UpdateIgnoreTestResult()
        {
            if (inIgnoreTest == null || inIgnoreTest.IsDisposed || lblIgnoreTestResult == null || lblIgnoreTestResult.IsDisposed)
                return;

            string input = inIgnoreTest.Value.Trim();
            if (string.IsNullOrEmpty(input))
            {
                lblIgnoreTestResult.OverrideColor = null;
                lblIgnoreTestResult.ApplyTheme();
                lblIgnoreTestResult.Text = L.T("パスを入力すると判定結果を表示します");
                return;
            }

            _ignoreTestMatcher ??= new IgnoreMatcher(IgnorePresets.FromEntries(_ignore));
            var match = _ignoreTestMatcher.TestPath(input, sourceRoots: _tasks.Select(t => t.Source));
            if (match.IsExcluded)
            {
                lblIgnoreTestResult.OverrideColor = Theme.Warning;
                lblIgnoreTestResult.ApplyTheme();
                string kind = match.Kind switch
                {
                    IgnoreMatchKind.Path => L.T("パス"),
                    IgnoreMatchKind.Extension => L.T("拡張子"),
                    IgnoreMatchKind.Pattern => L.T("ワイルドカード"),
                    IgnoreMatchKind.FolderName => L.T("フォルダ名"),
                    _ => L.T("強制除外"),
                };
                lblIgnoreTestResult.Text = L.F("除外される（一致したルール: {0}「{1}」）", kind, match.MatchedRule);
            }
            else
            {
                lblIgnoreTestResult.OverrideColor = Theme.Success;
                lblIgnoreTestResult.ApplyTheme();
                lblIgnoreTestResult.Text = L.T("対象になる（どの除外ルールにも一致しません）");
            }
        }

        private void FillIgnoreList()
        {
            IEnumerable<IgnoreRuleEntry> items = _ignore;
            string title = L.T("すべて");
            if (Enum.TryParse<IgnoreRuleKind>(_sideKey, out var kind))
            {
                items = items.Where(x => x.Kind == kind);
                title = L.T(IgnoreKindLabels[(int)kind]);
            }

            var list = items.ToList();
            cardIgnoreList.SetTitle(L.F("{0}（{1} 件）", title, list.Count));
            lstIgnore.BeginUpdate();
            lstIgnore.Items.Clear();
            foreach (var x in list) lstIgnore.Items.Add(x);
            lstIgnore.EndUpdate();
        }

        private void lstIgnore_DrawItem(object? sender, DrawItemEventArgs e)
        {
            var g = e.Graphics;
            using (var back = new SolidBrush(Theme.Card)) g.FillRectangle(back, e.Bounds);
            if (e.Index < 0 || lstIgnore.Items[e.Index] is not IgnoreRuleEntry item) return;

            var rowRect = new RectangleF(e.Bounds.X + 0.5f, e.Bounds.Y + S(2) + 0.5f, e.Bounds.Width - S(4) - 1, e.Bounds.Height - S(4) - 1);
            if ((e.State & DrawItemState.Selected) != 0)
                Theme.FillRound(g, Theme.SideSelected, rowRect, S(8), Theme.SideSelectedBorder);

            string glyph = item.Kind switch
            {
                IgnoreRuleKind.Path => Glyph.Folder,
                IgnoreRuleKind.Extension => Glyph.Tag,
                IgnoreRuleKind.Pattern => Glyph.CheckList,
                _ => Glyph.Document,
            };
            Theme.DrawGlyph(g, glyph, 11.5f, Theme.Text, new Rectangle(e.Bounds.X + S(10), e.Bounds.Y, S(24), e.Bounds.Height));

            string kindLabel = L.T(IgnoreKindLabels[(int)item.Kind]);
            int kindWidth = TextRenderer.MeasureText(kindLabel, Theme.Small).Width;
            TextRenderer.DrawText(g, item.Value, Theme.Body,
                new Rectangle(e.Bounds.X + S(44), e.Bounds.Y, e.Bounds.Width - S(44) - kindWidth - S(24), e.Bounds.Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.PathEllipsis | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, kindLabel, Theme.Small,
                new Rectangle(e.Bounds.Right - kindWidth - S(16), e.Bounds.Y, kindWidth + S(4), e.Bounds.Height), Theme.TextMuted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.SingleLine);
        }

        private void AddIgnoreFromInput()
        {
            string value = inIgnore.Value.Trim();
            var kind = (IgnoreRuleKind)Math.Max(0, cmbIgnoreKind.SelectedIndex);
            if (string.IsNullOrEmpty(value)) return;

            switch (kind)
            {
                case IgnoreRuleKind.Extension:
                    if (value.IndexOfAny(new[] { '\\', '/', '*', '?', ':' }) >= 0 && !IgnoreConfig.IsExtension(value))
                    {
                        MessageBox.Show(L.T("拡張子を入力してください（例 .tmp）"), L.T("入力エラー"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    value = IgnoreConfig.NormalizeExtension(value);
                    if (value.IndexOf('.', 1) >= 0)
                    {
                        // ".tar.gz" のような複合拡張子は、保存時と同じくワイルドカード（*.tar.gz）として追加する
                        kind = IgnoreRuleKind.Pattern;
                        value = "*" + value;
                    }
                    break;

                case IgnoreRuleKind.Pattern:
                    if (!IgnoreConfig.IsPattern(value))
                    {
                        MessageBox.Show(L.T("* または ? を含むパターンを入力してください（例 **/Cache/**、F:\\work\\*.bak）"), L.T("入力エラー"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (IgnoreConfig.IsExtension(value))
                    {
                        kind = IgnoreRuleKind.Extension;   // "*.tmp" は拡張子として扱う
                        value = IgnoreConfig.NormalizeExtension(value);
                    }
                    break;

                case IgnoreRuleKind.FolderName:
                    value = value.Trim('\\', '/');
                    if (value.IndexOfAny(new[] { '\\', '/', '*', '?', ':' }) >= 0)
                    {
                        MessageBox.Show(L.T("フォルダ名だけを入力してください（例 .git、node_modules）"), L.T("入力エラー"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    break;

                default:
                    if (IgnoreConfig.IsPattern(value))
                    {
                        MessageBox.Show(L.T("パスに * や ? は使えません。ワイルドカードを使う場合は種類を「ワイルドカード」にしてください。"), L.T("入力エラー"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    break;
            }

            if (AddIgnoreItem(new IgnoreRuleEntry(kind, value)))
                inIgnore.Value = "";
        }

        private bool AddIgnoreItem(IgnoreRuleEntry item)
        {
            if (_ignore.Any(x => x.Kind == item.Kind && string.Equals(x.Value, item.Value, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(L.T("既に追加されています。"), L.T("重複"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            _ignore.Add(item);
            MarkIgnoreDirty();
            FillIgnoreList();
            RefreshSide();
            UpdateIgnoreTestResult();
            return true;
        }

        private void PickIgnoreFile()
        {
            using var dlg = new OpenFileDialog();
            if (dlg.ShowDialog(this) == DialogResult.OK)
                AddIgnoreItem(new IgnoreRuleEntry(IgnoreRuleKind.Path, dlg.FileName));
        }

        private void PickIgnoreFolder()
        {
            using var dlg = new FolderBrowserDialog();
            if (dlg.ShowDialog(this) == DialogResult.OK)
                AddIgnoreItem(new IgnoreRuleEntry(IgnoreRuleKind.Path, dlg.SelectedPath));
        }

        private void RemoveSelectedIgnore()
        {
            var selected = lstIgnore.SelectedItems.OfType<IgnoreRuleEntry>().ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(L.T("削除する項目を選択してください。"), "FilesBackup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            foreach (var item in selected) _ignore.Remove(item);
            MarkIgnoreDirty();
            FillIgnoreList();
            RefreshSide();
            UpdateIgnoreTestResult();
        }

        private void MarkIgnoreDirty()
        {
            _ignoreDirty = true;
            _ignoreTestMatcher = null;
            if (bannerIgnoreUnsaved != null && !bannerIgnoreUnsaved.IsDisposed) bannerIgnoreUnsaved.Visible = true;
            if (btnSaveIgnore != null && !btnSaveIgnore.IsDisposed) btnSaveIgnore.Highlighted = true;
        }

        private bool SaveIgnore(bool showMessage = true)
        {
            var config = IgnorePresets.FromEntries(_ignore);

            try
            {
                ConfigStore.SaveIgnore(config);
                _ignoreDirty = false;
                if (bannerIgnoreUnsaved != null && !bannerIgnoreUnsaved.IsDisposed) bannerIgnoreUnsaved.Visible = false;
                if (btnSaveIgnore != null && !btnSaveIgnore.IsDisposed) btnSaveIgnore.Highlighted = false;
                if (_page == "ignore") RefreshSide();
                if (showMessage)
                    MessageBox.Show(L.T("除外設定を保存しました。"), L.T("完了"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                ShowSaveError(L.T("除外設定の保存に失敗しました"), ex);
                return false;
            }
        }

        // ================================================================
        // 設定
        // ================================================================

        private Control BuildSettingsGeneral()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("一般"), L.T("起動と見た目の設定です")));

            var startup = new Card(L.T("起動と常駐"));
            tglStartup = Toggle(L.T("Windows のサインイン時に起動して、タスクトレイに常駐する"),
                L.T("ウィンドウは出さずにトレイで待機します。アイコンをクリックすると開きます"));
            tglStartup.Checked = _appSettings.StartWithWindows;
            var startupToggle = tglStartup;
            startupToggle.CheckedChanged += async (s, e) =>
            {
                if (_loading) return;
                bool wanted = startupToggle.Checked;
                if (!AppPaths.IsOverridden)
                {
                    // Windows への登録（Microsoft Store 版は StartupTask）は UI スレッドを止めないよう、待つ間はスイッチを無効にする
                    startupToggle.Enabled = false;
                    try
                    {
                        await StartupRegistration.ApplyAsync(wanted, PackageInfo.LaunchPath);
                    }
                    catch (Exception ex)
                    {
                        // 登録できなければ、スイッチと設定を元に戻す（表示・設定・Windows の状態を食い違わせない）
                        if (!startupToggle.IsDisposed)
                        {
                            _loading = true;
                            try { startupToggle.Checked = !wanted; } finally { _loading = false; }
                        }
                        ShowError(L.T("自動起動の設定に失敗しました"), ex);
                        return;
                    }
                    finally
                    {
                        if (!startupToggle.IsDisposed) startupToggle.Enabled = true;
                    }
                }
                _appSettings.StartWithWindows = wanted;
                TrySaveAppSettings(showError: true);
            };
            startup.Add(tglStartup,
                Label(L.T("ウィンドウを閉じたり最小化したりしても、終了せずにタスクトレイに常駐します（終了はトレイのメニューから）"),
                    ThemedLabel.Style.Small, 20));
            page.Controls.Add(startup);

            var card = new Card(L.T("テーマ"));
            tglDark = Toggle(L.T("ダークモード"), L.T("左下のボタンでも切り替えられます（起動時は Windows の設定に合わせます）"));
            tglDark.Checked = Theme.IsDark;
            tglDark.CheckedChanged += (s, e) => { if (tglDark.Checked != Theme.IsDark) BeginInvoke(ToggleTheme); };
            card.Add(tglDark);
            page.Controls.Add(card);

            // 言語（Language）は、どちらの言語でも読めるように両方で書く
            var language = new Card("言語 / Language");
            var cmbLanguage = Combo(new[] { "自動（Windows に合わせる） / Auto", "日本語", "English" }, 300);
            string[] languageValues = { L.Auto, L.Japanese, L.English };
            int langIndex = Array.IndexOf(languageValues, _appSettings.Language);
            cmbLanguage.SelectedIndex = langIndex >= 0 ? langIndex : 0;
            cmbLanguage.SelectedIndexChanged += (s, e) =>
            {
                if (cmbLanguage.SelectedIndex < 0 || languageValues[cmbLanguage.SelectedIndex] == _appSettings.Language) return;
                // 実行中は切り替えない。選択を元に戻し、設定も保存しない（次回の起動で言語が変わらないように）
                if (BlockIfBusy(L.T("バックアップまたはアップデートの実行中は表示を切り替えられません。")))
                {
                    int current = Array.IndexOf(languageValues, _appSettings.Language);
                    cmbLanguage.SelectedIndex = current >= 0 ? current : 0;
                    return;
                }
                // 保存していない入力が消えるのを止めた場合も、選択を元に戻し、設定も保存しない
                if (!ConfirmDiscardUnsavedInput())
                {
                    int current = Array.IndexOf(languageValues, _appSettings.Language);
                    cmbLanguage.SelectedIndex = current >= 0 ? current : 0;
                    return;
                }
                _appSettings.Language = languageValues[cmbLanguage.SelectedIndex];
                TrySaveAppSettings(showError: true);
                BeginInvoke(ApplyLanguage);
            };
            language.Add(cmbLanguage);
            page.Controls.Add(language);
            return page;
        }

        private Control BuildSettingsUpdate()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("アップデート"), L.F("今のバージョン: {0}", AppVersion)));

            var card = new Card(L.T("Microsoft Store"), L.T("新しいバージョンは Microsoft Store から自動で配信されます"));
            card.Add(Label(L.T("Microsoft Store アプリの「ライブラリ」で、更新を今すぐ確認することもできます。"), ThemedLabel.Style.Small, 20));
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddLeft(Btn(L.T("Microsoft Store で開く"), Glyph.Download, click: (s, e) => OpenStorePage()));
            card.Add(row);
            page.Controls.Add(card);
            return page;
        }

        /// <summary>アプリのバージョン（例 3.0.0）</summary>
        internal static string AppVersion
        {
            get
            {
                var v = typeof(Form1).Assembly.GetName().Version ?? new Version(0, 0, 0);
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        /// <summary>Microsoft Store のこのアプリのページを開く（Store アプリが無ければブラウザで開く）</summary>
        private void OpenStorePage()
        {
            try { Process.Start(new ProcessStartInfo(PackageInfo.StoreAppUri) { UseShellExecute = true }); }
            catch
            {
                try { Process.Start(new ProcessStartInfo(PackageInfo.StoreWebUrl) { UseShellExecute = true }); }
                catch (Exception ex) { ShowError(L.T("Microsoft Store を開けませんでした"), ex); }
            }
        }

        private static readonly int[] RetentionChoices = { 7, 14, 30, 60, 90, 180, 365 };

        // 前の版の容量の上限（0 は上限なし）
        private static readonly long[] VersionLimitChoices = { 0, 10L << 30, 50L << 30, 100L << 30, 200L << 30, 500L << 30, 1L << 40, 2L << 40 };

        private static readonly int[] ScrubChoices = { 0, 7, 14, 30, 90 };
        private static readonly long[] SpeedChoices = { 0, 1L << 20, 5L << 20, 10L << 20, 25L << 20, 50L << 20, 100L << 20 };

        private Control BuildSettingsProtection()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("保護とネットワーク"), L.T("手動実行とスケジュールによる自動実行の両方に適用されます（変更はすぐに保存されます）")));

            // 世代管理
            var versions = new Card(L.T("前の版を残す（世代管理）"),
                L.T("コピー元のファイルが壊れたり、ランサムウェアで暗号化されたりしても、上書きされる前の版から戻せます"));
            var tglVersions = Toggle(L.T("上書き・削除する前のファイルを残す"),
                L.F("コピー先の {0}\\日時\\ に移します（隠しフォルダ）。ミラーモードで削除するファイルも、ここに移します", BackupManager.VersionsFolderName));
            var cmbRetention = Combo(RetentionChoices.Select(d => L.F("{0} 日", d)), 110);
            var retentionRow = new RowPanel { Height = S(36), BackColor = Theme.Card };
            retentionRow.AddLeft(Label(L.T("保持する期間"), width: 120));
            retentionRow.AddLeft(cmbRetention);
            retentionRow.AddFill(Label(L.T("これより古い版は、次のバックアップのときに削除します"), ThemedLabel.Style.Small, 20));
            // 設定ファイルで直接指定した、選択肢に無い値も「上限なし」に見せずそのまま表示する
            long[] versionLimits = VersionLimitChoices.Append(Math.Max(0, _options.MaxVersionBytes)).Distinct().Order().ToArray();
            var cmbVersionLimit = Combo(versionLimits.Select(b => b == 0 ? L.T("上限なし") : FormatBytes(b)), 110);
            var limitRow = new RowPanel { Height = S(36), BackColor = Theme.Card };
            limitRow.AddLeft(Label(L.T("容量の上限"), width: 120));
            limitRow.AddLeft(cmbVersionLimit);
            limitRow.AddFill(Label(L.T("超えたら古い版から削除します（コピー先ごと。最新の版は残します）"), ThemedLabel.Style.Small, 20));
            versions.Add(tglVersions, retentionRow, limitRow,
                Label(L.T("上限より大きいファイルは、上書きするときに前の版を残しません。上限なしでは、保持期間だけで整理します"), ThemedLabel.Style.Small, 20));
            page.Controls.Add(versions);

            // ネットワークドライブ
            var network = new Card(L.T("ネットワークドライブ（NAS）"),
                AppEdition.CanRunTaskHighest
                    ? L.T("Z: などの割り当てを覚えておき、管理者権限の自動実行でも \\\\サーバー\\共有 として使います")
                    : L.T("Z: などの割り当てを覚えておき、自動実行でも \\\\サーバー\\共有 として使います"));
            var lblDrives = Label("", ThemedLabel.Style.Small, 20);
            void ShowDrives()
            {
                var map = NetworkPaths.Remembered;
                lblDrives.Text = map.Count == 0
                    ? L.T("覚えているネットワークドライブはありません")
                    : L.T("覚えている割り当て: ") + string.Join(L.T("、"), map.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}: = {kv.Value}"));
                lblDrives.Height = S(20 * Math.Max(1, (lblDrives.Text.Length + 79) / 80));
            }
            var driveRow = new RowPanel { Height = S(40), BackColor = Theme.Card };
            driveRow.AddLeft(Btn(L.T("割り当てを読み込み直す"), Glyph.Refresh, click: async (s, e) =>
            {
                if (s is Control button) button.Enabled = false;
                try
                {
                    await System.Threading.Tasks.Task.Run(NetworkPaths.Remember);
                    if (!lblDrives.IsDisposed) ShowDrives();
                }
                catch (Exception ex)
                {
                    if (!lblDrives.IsDisposed) lblDrives.Text = L.F("割り当てを読み込めませんでした: {0}", ex.Message);
                }
                finally
                {
                    if (s is Control button2 && !button2.IsDisposed) button2.Enabled = true;
                }
            }));
            var tglNames = Toggle(L.T("NAS で使えない名前を、使える名前に変えて保存する"),
                L.T("長すぎる名前や末尾のピリオドなど。名前の先頭を残して ~識別子 を付けます（ログに記録）"));
            network.Add(lblDrives, driveRow, tglNames,
                Label(L.T("接続できない場合は、ファイルごとのエラーにせず「延期」にします。スケジュール実行では最大 10 分、接続を待ちます"), ThemedLabel.Style.Small, 20),
                Label(L.T("認証が必要な NAS は、Windows の「資格情報マネージャー」にユーザー名とパスワードを登録してください"), ThemedLabel.Style.Small, 20));
            page.Controls.Add(network);

            // クラウドの同期フォルダ
            var cloud = new Card(L.T("OneDrive・Google ドライブ"),
                L.T("「オンラインのみ」のファイル（クラウドにだけあり、PC にはまだ無いファイル）の扱いです"));
            var tglOnline = Toggle(L.T("オンラインのみのファイルもダウンロードしてコピーする"),
                L.T("オフ（おすすめ）：スキップします。オン：読むたびにダウンロードが始まるので、ディスクと回線を大量に使うことがあります"));
            cloud.Add(tglOnline);
            page.Controls.Add(cloud);

            // 使用中のファイル
            var locked = new Card(L.T("使用中のファイル"), L.T("Outlook のデータファイルや開いたままの Excel など、ほかのアプリがロックしているファイルです"));
            var tglShadow = Toggle(L.T("使用中のファイルを、スナップショット（ボリューム シャドウ コピー）から読む"),
                L.T("管理者権限で動くとき（スケジュールの自動実行は最高特権）だけ使えます。ロックされたファイルに出会ったときに作り、終わったら削除します"));
            if (AppEdition.CanUseShadowCopy) locked.Add(tglShadow);
            else locked.Add(Label(L.T("ロックされていて読めないファイルはコピーせず、件数を結果に表示します。使用しているアプリを閉じてから実行してください"), ThemedLabel.Style.Small, 20));
            page.Controls.Add(locked);

            // 検証
            var verify = new Card(L.T("コピーの確認"));
            var tglVerify = Toggle(L.T("コピーした後に、内容が一致するか確かめる"),
                L.T("コピー元とコピー先を読み直して SHA-256 で比べます。確実になりますが、コピーにかかる時間が増えます"));
            var cmbScrub = Combo(ScrubChoices.Select(n => n == 0 ? L.T("しない") : L.F("{0} 回で一巡", n)), 150);
            var scrubRow = new RowPanel { Height = S(36), BackColor = Theme.Card };
            scrubRow.AddLeft(Label(L.T("保存先の定期検証"), width: 140));
            scrubRow.AddLeft(cmbScrub);
            scrubRow.AddFill(Label(L.T("実行のたびに一部のファイルを読み直し、保存後に壊れていないか確かめます（違えばコピーし直す）"), ThemedLabel.Style.Small, 20));
            verify.Add(tglVerify, scrubRow);
            page.Controls.Add(verify);

            // 速さ
            var speed = new Card(L.T("コピーの速さ"), L.T("Wi-Fi 経由の NAS などで、回線を使い切らないように上限を決められます"));
            var cmbSpeed = Combo(SpeedChoices.Select(b => b == 0 ? L.T("上限なし") : L.F("{0} MB/秒", b / (1024 * 1024))), 130);
            var speedRow = new RowPanel { Height = S(36), BackColor = Theme.Card };
            speedRow.AddLeft(Label(L.T("速さの上限"), width: 140));
            speedRow.AddLeft(cmbSpeed);
            speedRow.AddFill(Label(L.T("すべてのコピーの合計の速さです"), ThemedLabel.Style.Small, 20));
            speed.Add(speedRow);
            page.Controls.Add(speed);

            _loading = true;
            tglVersions.Checked = _options.KeepVersions;
            int idx = Array.IndexOf(RetentionChoices, _options.VersionRetentionDays);
            cmbRetention.SelectedIndex = idx >= 0 ? idx : Array.IndexOf(RetentionChoices, 30);
            cmbRetention.Enabled = _options.KeepVersions;
            cmbVersionLimit.SelectedIndex = Array.IndexOf(versionLimits, Math.Max(0, _options.MaxVersionBytes));
            cmbVersionLimit.Enabled = _options.KeepVersions;
            tglNames.Checked = _options.FixUnsupportedNames;
            tglOnline.Checked = _options.DownloadOnlineOnlyFiles;
            tglVerify.Checked = _options.VerifyAfterCopy;
            tglShadow.Checked = _options.UseShadowCopy;
            int scrubIdx = Array.IndexOf(ScrubChoices, _options.ScrubCycle);
            cmbScrub.SelectedIndex = scrubIdx >= 0 ? scrubIdx : 0;
            int speedIdx = Array.IndexOf(SpeedChoices, _options.MaxBytesPerSecond);
            cmbSpeed.SelectedIndex = speedIdx >= 0 ? speedIdx : 0;
            ShowDrives();
            _loading = false;

            static int IndexOr(int index, int fallback) => index >= 0 ? index : fallback;
            tglShadow.CheckedChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.UseShadowCopy = tglShadow.Checked, () => tglShadow.Checked = _options.UseShadowCopy);
            };
            cmbScrub.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbScrub.SelectedIndex < 0) return;
                UpdateOptions(o => o.ScrubCycle = ScrubChoices[cmbScrub.SelectedIndex],
                    () => cmbScrub.SelectedIndex = IndexOr(Array.IndexOf(ScrubChoices, _options.ScrubCycle), 0));
            };
            cmbSpeed.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbSpeed.SelectedIndex < 0) return;
                UpdateOptions(o => o.MaxBytesPerSecond = SpeedChoices[cmbSpeed.SelectedIndex],
                    () => cmbSpeed.SelectedIndex = IndexOr(Array.IndexOf(SpeedChoices, _options.MaxBytesPerSecond), 0));
            };

            tglVersions.CheckedChanged += (s, e) =>
            {
                if (_loading) return;
                UpdateOptions(o => o.KeepVersions = tglVersions.Checked, () => tglVersions.Checked = _options.KeepVersions);
                cmbRetention.Enabled = _options.KeepVersions;
                cmbVersionLimit.Enabled = _options.KeepVersions;
                RefreshSide();
            };
            cmbVersionLimit.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbVersionLimit.SelectedIndex < 0) return;
                UpdateOptions(o => o.MaxVersionBytes = versionLimits[cmbVersionLimit.SelectedIndex],
                    () => cmbVersionLimit.SelectedIndex = IndexOr(Array.IndexOf(versionLimits, Math.Max(0, _options.MaxVersionBytes)), 0));
            };
            cmbRetention.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbRetention.SelectedIndex < 0) return;
                UpdateOptions(o => o.VersionRetentionDays = RetentionChoices[cmbRetention.SelectedIndex],
                    () => cmbRetention.SelectedIndex = IndexOr(Array.IndexOf(RetentionChoices, _options.VersionRetentionDays), Array.IndexOf(RetentionChoices, 30)));
            };
            tglNames.CheckedChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.FixUnsupportedNames = tglNames.Checked, () => tglNames.Checked = _options.FixUnsupportedNames);
            };
            tglOnline.CheckedChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.DownloadOnlineOnlyFiles = tglOnline.Checked, () => tglOnline.Checked = _options.DownloadOnlineOnlyFiles);
            };
            tglVerify.CheckedChanged += (s, e) =>
            {
                if (!_loading) UpdateOptions(o => o.VerifyAfterCopy = tglVerify.Checked, () => tglVerify.Checked = _options.VerifyAfterCopy);
            };

            return page;
        }

        private Control BuildSettingsStorage()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("保存先"), L.T("設定・ログ・履歴の保存場所です")));

            var card = new Card(L.T("保存先のフォルダ"));
            var path = new ModernInput { Height = S(38), ReadOnly = true, Value = AppPaths.DataDir };
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddFill(path).AddRight(Btn(L.T("フォルダを開く"), Glyph.Folder, click: (s, e) => OpenFolder(AppPaths.DataDir)));
            card.Add(row, Label(!AppPaths.IsMachineMode
                ? L.T("ユーザーごとの保存先を使っています。")
                : AppEdition.CanSwitchMachineMode
                    ? L.T("管理者運用モード：全ユーザー共通の保存先を使っています。設定の変更には管理者権限が必要です。")
                    : L.T("管理者運用モード：全ユーザー共通の保存先を使っています。Microsoft Store 版からは設定を変更できません。"), ThemedLabel.Style.Small, 20));
            page.Controls.Add(card);

            if (!AppEdition.CanSwitchMachineMode)
            {
                // 新しく有効にはできない。すでに有効な PC では、ユーザーごとの保存先へ移ることだけができる
                if (AppPaths.IsMachineMode)
                {
                    var leave = new Card(L.T("管理者運用モード"), L.T("共通の設定をコピーして、このユーザーの保存先に切り替えると、設定を変更できるようになります（管理者権限は不要です）"));
                    var leaveRow = new RowPanel { Height = S(40), BackColor = Theme.Card };
                    leaveRow.AddLeft(Btn(L.T("このユーザーの保存先に切り替える"), Glyph.Storage, click: (s, e) => LeaveMachineMode()));
                    leave.Add(leaveRow, Label(L.T("共通の設定（%ProgramData%\\FilesBackup）は変更も削除もしません。ほかのユーザーには影響しません"), ThemedLabel.Style.Small, 20));
                    page.Controls.Add(leave);
                }
                return page;
            }

            var machine = new Card(L.T("管理者運用モード"), L.T("PC の管理者が設定を管理し、全ユーザーで共通の設定を使う場合に使います"));
            tglMachine = Toggle(L.T("全ユーザー共通の保存先（%ProgramData%\\FilesBackup）を使う"), L.T("切り替えには管理者権限が必要です。切り替え後にアプリを再起動します"));
            tglMachine.Checked = AppPaths.IsMachineMode;
            tglMachine.CheckedChanged += tglMachine_CheckedChanged;
            machine.Add(tglMachine);
            page.Controls.Add(machine);
            return page;
        }

        /// <summary>Microsoft Store 版で、このユーザーだけ共通の設定（管理者運用モード）の使用をやめて再起動する</summary>
        private void LeaveMachineMode()
        {
            if (BlockIfBusy(L.T("バックアップ実行中は再起動できません。"))) return;
            // 共通の設定には保存できないので、未保存の変更は破棄してよいかだけを確かめる
            if (!ConfirmDiscardChanges()) return;
            if (!PackageInfo.LaunchPathExists)
            {
                MessageBox.Show(AliasMissingMessage(), L.T("再起動できませんでした"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (MessageBox.Show(
                    L.F("共通の設定をこのユーザーの保存先（{0}）にコピーし、以後はそちらを使います。このユーザーの保存先に以前の設定が残っている場合は、共通の設定で置き換えます。\n共通の設定は、そのまま残ります。\n\n切り替えてアプリを再起動しますか？", AppPaths.UserDataDir),
                    L.T("管理者運用モード"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            List<string> needReentry;
            try { needReentry = AppPaths.LeaveMachineMode(); }
            catch (Exception ex)
            {
                ShowError(L.T("切り替えに失敗しました"), ex);
                return;
            }
            WarnPasswordsToReenter(needReentry);
            RestartApp(elevated: false);
        }

        /// <summary>暗号化し直せなかった（別のユーザーが作ったなど）パスワードは空にしてあるので、再入力してもらう</summary>
        private static void WarnPasswordsToReenter(List<string> needReentry)
        {
            if (needReentry.Count > 0)
                MessageBox.Show(L.F("次のパスワードは引き継げませんでした。再起動後に「設定」で入力し直してください。\n\n{0}", string.Join("\n", needReentry)),
                    L.T("管理者運用モード"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void tglMachine_CheckedChanged(object? sender, EventArgs e)
        {
            if (_loading || tglMachine.Checked == AppPaths.IsMachineMode) return;

            void Revert()
            {
                _loading = true;
                tglMachine.Checked = AppPaths.IsMachineMode;
                _loading = false;
            }

            if (BlockIfBusy(L.T("バックアップの実行中や、保存していない変更があるときは切り替えられません。")))
            {
                Revert();
                return;
            }
            if (_tasksDirty || _ignoreDirty || _scheduleDirty)
            {
                MessageBox.Show(L.T("バックアップの実行中や、保存していない変更があるときは切り替えられません。"), L.T("確認"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                Revert();
                return;
            }

            if (!IsElevated)
            {
                Revert();
                if (MessageBox.Show(L.T("切り替えには管理者権限が必要です。管理者としてアプリを再起動しますか？"), L.T("管理者権限が必要です"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    RestartApp(elevated: true);
                return;
            }

            string message = tglMachine.Checked
                ? L.T("現在の設定と履歴を %ProgramData%\\FilesBackup にコピーし、全ユーザー共通の設定に切り替えます。\n以後、設定の変更には管理者権限が必要です。\n\n切り替えてアプリを再起動しますか？")
                : L.T("共通の設定を、このユーザーの保存先（%LocalAppData%\\FilesBackup）にコピーして戻します。\n\n切り替えてアプリを再起動しますか？");
            if (MessageBox.Show(message, L.T("管理者運用モード"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                Revert();
                return;
            }

            List<string> needReentry;
            try
            {
                needReentry = tglMachine.Checked ? AppPaths.EnableMachineMode() : AppPaths.DisableMachineMode();
            }
            catch (Exception ex)
            {
                Revert();
                ShowError(L.T("切り替えに失敗しました"), ex);
                return;
            }

            WarnPasswordsToReenter(needReentry);
            RestartApp(elevated: false);
        }

        private Control BuildSettingsTransfer()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("インポート/エクスポート"), L.T("すべての設定を1つの JSON ファイルにまとめて保存・読み込みします")));

            var card = new Card(L.T("設定ファイル"), L.T("バックアップ・除外・スケジュール・オプションの設定が対象です（履歴は含みません）"));
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddLeft(Btn(L.T("設定をエクスポート"), Glyph.Export, click: (s, e) => ExportSettings()));
            row.AddLeft(Btn(L.T("設定をインポート"), Glyph.Import, click: (s, e) => ImportSettings()));
            card.Add(row, Label(L.T("ファイルの形式は README の「インポート/エクスポートの形式」に記載しています"), ThemedLabel.Style.Small, 20));
            page.Controls.Add(card);
            return page;
        }

        private Control BuildSettingsPrivilege()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("実行権限"), L.T("通常は管理者権限なしで動きます")));

            bool elevated = IsElevated;
            var card = new Card(L.T("現在の権限"));
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddFill(Label(elevated ? L.T("管理者として実行しています") : L.T("標準ユーザーとして実行しています"), height: 24));
            var restart = Btn(L.T("管理者として再起動"), Glyph.Admin, click: (s, e) => ConfirmAndRestartElevated());
            restart.Enabled = !elevated;
            row.AddRight(restart);
            card.Add(row, Label(L.T("管理者権限が必要なフォルダのバックアップ、最高特権でのスケジュール登録、管理者運用モードの切り替えに使います"),
                ThemedLabel.Style.Small, 20));
            page.Controls.Add(card);
            return page;
        }

        private const string KofiUrl = "https://ko-fi.com/T2F6280SIU";

        private Control BuildSettingsAbout()
        {
            var page = NewPage();
            page.Controls.Add(new PageHeader(L.T("バージョン情報"), "FilesBackup"));

            var version = typeof(Form1).Assembly.GetName().Version;
            var card = new Card("FilesBackup");
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddFill(Label(L.F("バージョン {0}", version?.ToString(3)), height: 24));
            row.AddRight(Btn(L.T("GitHub を開く"), Glyph.Link, click: (s, e) => OpenUrl(GitHubUrl)));
            row.AddRight(Btn(L.T("Ko-fi で支援する"), Glyph.Link, click: (s, e) => OpenUrl(KofiUrl)));
            card.Add(row,
                Label(L.F("設定・ログ・履歴: {0}", AppPaths.DataDir), ThemedLabel.Style.Small, 20),
                Label(L.F("実行ファイル: {0}", Application.ExecutablePath), ThemedLabel.Style.Small, 20));
            page.Controls.Add(card);
            return page;
        }

        private static void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowError(L.T("フォルダを開けませんでした"), ex);
            }
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { ShowError(L.T("開けませんでした"), ex); }
        }

        private void ExportSettings()
        {
            if (_tasksDirty || _scheduleDirty || _ignoreDirty)
            {
                MessageBox.Show(L.T("保存されていない変更があります。各ページで保存してからエクスポートしてください。"), L.T("確認"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using var dlg = new SaveFileDialog
            {
                Filter = L.T("JSON ファイル (*.json)|*.json"),
                FileName = $"FilesBackup_settings_{DateTime.Now:yyyyMMdd}.json",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                ConfigStore.Export(dlg.FileName);
                MessageBox.Show(L.F("設定をエクスポートしました。\n{0}", dlg.FileName), L.T("完了"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                ShowError(L.T("エクスポートに失敗しました"), ex);
            }
        }

        private void ImportSettings()
        {
            if (BlockIfBusy(L.T("バックアップ実行中はインポートできません。"))) return;

            using var dlg = new OpenFileDialog { Filter = L.T("JSON ファイル (*.json)|*.json|すべてのファイル (*.*)|*.*") };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            SettingsBundle bundle;
            try
            {
                bundle = ConfigStore.ReadBundle(dlg.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.T("読み込めませんでした。\n\n") + ex.Message, L.T("インポート"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int ignoreCount = bundle.Ignore.Paths.Count + bundle.Ignore.Extensions.Count + bundle.Ignore.Patterns.Count + bundle.Ignore.FolderNames.Count;
            int mirrorOnOverrides = bundle.Tasks.Count(t => t.MirrorMode == true);
            int mirrorOffOverrides = bundle.Tasks.Count(t => t.MirrorMode == false);
            string mirrorSummary = bundle.Options.MirrorMode
                ? (mirrorOffOverrides > 0 ? L.F("有効（個別に無効: {0} 件）", mirrorOffOverrides) : L.T("有効"))
                : (mirrorOnOverrides > 0 ? L.F("無効（個別に有効: {0} 件）", mirrorOnOverrides) : L.T("無効"));
            string summary =
                L.T("次の設定で、現在の設定を上書きします。よろしいですか？\n\n") +
                L.F("・バックアップ設定: {0} 件\n", bundle.Tasks.Count) +
                L.F("・除外設定: {0} 件\n", ignoreCount) +
                L.F("・スケジュール: {0}\n", bundle.Schedule == null ? L.T("含まれていません（現在の設定のまま）") : ScheduleSummary(bundle.Schedule)) +
                L.F("・ミラーモード: {0}\n", mirrorSummary) +
                L.F("（エクスポート日時: {0:yyyy/MM/dd HH:mm}）", bundle.ExportedAt);

            if (MessageBox.Show(summary, L.T("インポート"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            // 確認している間に（トレイのメニューなどから）バックアップが始まっていれば、上書きしない
            if (BlockIfBusy(L.T("バックアップ実行中はインポートできません。"))) return;

            try
            {
                ConfigStore.ApplyBundle(bundle);
            }
            catch (Exception ex)
            {
                ShowSaveError(L.T("インポートに失敗しました"), ex);
                return;
            }

            _tasksDirty = _ignoreDirty = _scheduleDirty = false;
            LoadData();
            ResetRestoreView();   // 設定が入れ替わったので、復元画面は読み込み直す
            BuildUi();

            if (bundle.Schedule != null &&
                MessageBox.Show(L.T("読み込んだスケジュールをタスク スケジューラに登録しますか？"), L.T("インポート"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                RegisterSchedule(_schedule, showMessage: true);
            }
            else
            {
                MessageBox.Show(L.T("インポートしました。"), L.T("完了"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ConfirmAndRestartElevated()
        {
            if (ConfirmDiscardChanges()) RestartApp(elevated: true);
        }

        private bool ConfirmDiscardChanges() =>
            !(_tasksDirty || _ignoreDirty || _scheduleDirty) ||
            MessageBox.Show(L.T("保存されていない変更があります。保存せずに再起動しますか？"), L.T("確認"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

        private bool _restarting;

        /// <summary>
        /// アプリを再起動する。elevated: false なら標準権限で起動し直す
        /// （管理者として動いているときはシェル経由で標準権限に戻す。戻せなければ管理者のまま再起動し、理由をログに残す）
        /// </summary>
        private void RestartApp(bool elevated)
        {
            if (elevated && !AppEdition.CanRestartElevated) return;   // 画面に導線は無いが、UAC の確認を出さないことを保証する
            if (_restarting) return;   // 起動の確認を待っている間の二重の操作
            if (BlockIfBusy(L.T("バックアップ実行中は再起動できません。"))) return;

            if (!PackageInfo.LaunchPathExists)
            {
                MessageBox.Show(AliasMissingMessage(), L.T("再起動できませんでした"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _restarting = true;
            UseWaitCursor = true;
            try
            {
                AppRestarter.Restart(new RestartPlatform(), PackageInfo.LaunchPath, elevated);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return;   // UAC の確認で「いいえ」が選ばれた
            }
            catch (Exception ex)
            {
                ShowError(L.T("再起動できませんでした"), ex);
                return;
            }
            finally
            {
                UseWaitCursor = false;
                _restarting = false;
            }

            trayIcon.Visible = false;
            trayIcon.Dispose();
            Environment.Exit(0);
        }

        // ================================================================
        // トレイ・起動時・終了時
        // ================================================================

        /// <summary>言語を切り替えて、画面とトレイのメニューを作り直す</summary>
        private void ApplyLanguage()
        {
            if (BlockIfBusy(L.T("バックアップまたはアップデートの実行中は表示を切り替えられません。"))) return;
            L.Init(_appSettings.Language);
            var oldMenu = trayIcon.ContextMenuStrip;
            trayIcon.ContextMenuStrip = BuildTrayMenu();
            oldMenu?.Dispose();
            CaptureScheduleUi();
            BuildUi();
            Navigate("settings", "general");

            // 前の言語で作った表示（トレイの警告の文言・スケジュールの登録状況）も作り直す
            if (_health != null)
            {
                try
                {
                    var alert = ConfigStore.LoadAlert();
                    ApplyHealth(AlertService.Evaluate(_history, alert, DateTime.Now), alert.NotifyOnFailure);
                }
                catch (Exception ex) { Logger.Warn($"言語の切り替え後に状態を更新できませんでした: {ex.Message}"); }
            }
            _ = RefreshTaskStatusAsync();
        }

        private void InitializeTrayIcon()
        {
            trayIcon = new NotifyIcon
            {
                Icon = _appIcon,
                ContextMenuStrip = BuildTrayMenu(),
                Text = "FilesBackup",
                Visible = _screenshotDir == null,
            };
            trayIcon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
            trayIcon.BalloonTipClicked += (s, e) =>
            {
                var action = _balloonAction;
                _balloonAction = null;
                (action ?? ShowWindow)();
            };
            trayIcon.BalloonTipClosed += (s, e) => _balloonAction = null;
        }

        private ContextMenuStrip BuildTrayMenu()
        {
            var menu = new ContextMenuStrip { Font = Theme.Body };
            menu.Items.Add(L.T("開く"), null, (s, e) => ShowWindow());
            menu.Items.Add(L.T("今すぐバックアップ"), null, async (s, e) =>
            {
                ShowWindow();
                Navigate("backup", "overview");
                await RunBackupAsync(dryRun: false);
            });
            trayCancelItem = new ToolStripMenuItem(L.T("バックアップを中止"), null, (s, e) =>
            {
                if (_backupRunning)
                {
                    _currentManager?.Resume();
                    _cts?.Cancel();
                }
                else if (_externalStatus is { CancelRequested: false } ext)
                {
                    if (BackupStatusStore.RequestCancel(ext.ProcessId))
                    {
                        ext.CancelRequested = true;
                        if (btnCancel != null && !btnCancel.IsDisposed) btnCancel.Enabled = false;
                        trayCancelItem.Enabled = false;
                        RefreshRunningPresentation();
                    }
                }
            }) { Enabled = IsAnyBackupRunning && !(_externalStatus?.CancelRequested ?? false) };
            menu.Items.Add(trayCancelItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(L.T("終了"), null, (s, e) => ExitApp());
            return menu;
        }

        private void ShowBalloon(string title, string text, ToolTipIcon icon, Action? onClick = null)
        {
            if (_screenshotDir != null) return;
            _balloonAction = onClick;
            trayIcon.ShowBalloonTip(8000, title, text, icon);
        }

        public void ShowWindow()
        {
            _allowVisible = true;
            // 常駐中に自動バックアップが実行された場合も、開いたときに最新の履歴と予定を反映する
            // （タスク スケジューラへの問い合わせは時間がかかることがあるので、表示してから別のスレッドで行う）
            if (!_backupRunning)
                _history = Logger.LoadHistory();

            if (!_uiBuilt)
            {
                BuildUi();
            }
            else if (!_backupRunning)
            {
                UpdateTiles();
                RefreshSide();
                if (_page == "history") FillHistory();
                else if (_page == "schedule") UpdateScheduleStatus();
                else if (_page == "backup" && _taskIndex >= 0 && _taskIndex < _tasks.Count)
                    UpdateTaskLastResult(_tasks[_taskIndex]);
            }

            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            BringToFront();
            Activate();

            PollExternalBackup();
            RefreshRunningPresentation();

            if (!_backupRunning)
                _ = RefreshTaskStatusAsync();
        }

        /// <summary>スケジュールの登録状況を取得し直して、表示に反映する</summary>
        private async Task RefreshTaskStatusAsync()
        {
            try
            {
                var status = await Task.Run(() => SchedulerService.GetStatus());
                if (IsDisposed) return;
                _taskStatus = status;
                if (!_uiBuilt) return;
                UpdateTiles();
                if (_page == "schedule")
                {
                    UpdateScheduleStatus();
                    RefreshSide();
                }
            }
            catch { }
        }

        // トレイに隠す（初回だけ、トレイで動いていることを知らせる）
        private void HideToTray()
        {
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                ShowBalloon("FilesBackup", L.T("タスクトレイで動いています。アイコンをクリックすると開きます。"), ToolTipIcon.Info);
            }

            // 閉じるボタンの処理が終わってから画面を捨てる
            BeginInvoke(ReleaseUiIfIdle);
        }

        private void ExitApp()
        {
            if (IsBusy)
            {
                ShowWindow();
                BlockIfBusy(L.T("バックアップ実行中です。中止してから終了してください。"), MessageBoxIcon.Warning);
                return;
            }
            if ((_tasksDirty || _ignoreDirty || _scheduleDirty) &&
                MessageBox.Show(L.T("保存されていない変更があります。保存せずに終了しますか？"), L.T("確認"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                ShowWindow();
                return;
            }
            trayIcon.Visible = false;
            trayIcon.Dispose();
            Environment.Exit(0);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized && _screenshotDir == null)
                HideToTray();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_screenshotDir != null) return;

            // Windows のシャットダウン・ログオフや強制終了の要求はブロックせず終了する。
            // ApplicationExitCall もバックアップ中かどうかを確かめずに終了する。このアプリ自身は Environment.Exit で
            // 終了するので今は来ないが、Application.Exit() を使う場合はバックアップ中でないことを確かめてから呼ぶこと
            if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing or CloseReason.ApplicationExitCall)
            {
                trayIcon.Visible = false;
                return;
            }

            if (_backupRunning || _startingBackup)
            {
                MessageBox.Show(L.T("バックアップ実行中です。完了または中止してから閉じてください。"), L.T("確認"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
                return;
            }

            if (_tasksDirty || _scheduleDirty || _ignoreDirty)
            {
                if (MessageBox.Show(L.T("保存されていない変更があります。保存せずに閉じますか？"), L.T("確認"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No)
                {
                    e.Cancel = true;
                    return;
                }
            }

            // ウィンドウを閉じてもトレイに常駐する
            e.Cancel = true;
            HideToTray();
        }

        private async void Form1_Shown(object? sender, EventArgs e)
        {
            if (_screenshotDir != null)
                await CaptureScreenshotsAsync(_screenshotDir);
        }

        // 起動直後に1回だけ行う処理（ウィンドウを出していなくても動く）
        private async void StartupTimer_Tick(object? sender, EventArgs e)
        {
            _startupTimer.Stop();

            // サインイン時の自動起動を設定に合わせる（保存先を差し替えたテスト実行では、PC の設定に触れない）
            if (!AppPaths.IsOverridden)
            {
                try { await StartupRegistration.ApplyAsync(_appSettings.StartWithWindows, PackageInfo.LaunchPath); }
                catch (Exception ex) { Logger.Error("自動起動の登録に失敗しました", ex); }
            }

            // ネットワークドライブの割り当てを覚えておく（管理者権限のスケジュール実行では割り当てが見えないため）
            await System.Threading.Tasks.Task.Run(NetworkPaths.Remember);

            await CheckMissedRunAsync();

            // 失敗・しばらく成功していない状態なら、トレイのアイコンを警告表示にして知らせる
            await CheckHealthAsync();

            // 起動時の処理で使ったメモリを返す（トレイ常駐で待機するだけなので）
            if (!Visible) MemoryTrimmer.Trim();
        }

        // 予定の実行が行われていなければ知らせる（PC の電源が切れていた等）
        private async Task CheckMissedRunAsync()
        {
            try
            {
                var cfg = ConfigStore.LoadSchedule();
                if (cfg == null || !cfg.NotifyMissedRuns) return;

                // タスクが登録されていなければ「予定」は無い（スケジュールを解除した・まだ登録していない）
                var taskStatus = await System.Threading.Tasks.Task.Run(() => SchedulerService.GetStatus());
                if (!taskStatus.Exists) return;

                DateTime savedAt = File.GetLastWriteTime(AppPaths.ScheduleConfigPath);
                var missed = SchedulerService.FindMissedRun(cfg, _history, DateTime.Now, savedAt);
                if (missed == null || RunLock.IsBackupRunning()) return;

                async void RunNow()
                {
                    ShowWindow();
                    Navigate("backup", "overview");
                    await RunBackupAsync(dryRun: false);
                }

                if (!Visible)
                {
                    // トレイ常駐中は通知で知らせ、クリックされたら実行する
                    ShowBalloon(L.T("予定のバックアップが実行されていません"),
                        L.F("{0:MM/dd HH:mm} の予定が実行されていません。クリックすると今すぐ実行します。", missed),
                        ToolTipIcon.Warning, RunNow);
                    return;
                }

                if (MessageBox.Show(L.F("{0:yyyy/MM/dd HH:mm} に予定されていたバックアップが実行されていません。\n今すぐ実行しますか？", missed),
                        L.T("予定のバックアップ"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    Navigate("backup", "overview");
                    await RunBackupAsync(dryRun: false);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("予定実行の確認に失敗しました", ex);
            }
        }

        private void TrySaveAppSettings(bool showError = false)
        {
            try { ConfigStore.SaveAppSettings(_appSettings); }
            catch (Exception ex)
            {
                Logger.Warn($"アプリ設定の保存に失敗しました: {ex.Message}");
                if (showError) ShowSaveError(L.T("アプリの設定の保存に失敗しました（次回の起動では元の設定に戻ります）"), ex);
            }
        }

        // ---- README 用の画面写真（--screenshots <フォルダ>）----

        private async Task CaptureScreenshotsAsync(string dir)
        {
            Directory.CreateDirectory(dir);
            var shots = new (string Page, string Key, string File)[]
            {
                ("backup", "overview", "backup.png"),
                ("backup", "task:0", "task.png"),
                ("schedule", "", "schedule.png"),
                ("ignore", "all", "ignore.png"),
                ("history", "all", "history.png"),
                ("settings", "storage", "settings.png"),
                ("settings", "protection", "protection.png"),
                ("restore", "task:0", "restore.png"),
                ("settings", "notify", "notify.png"),
                ("settings", "archive", "archive.png"),
            };

            Theme.Set(false);
            BuildUi();
            foreach (var shot in shots)
            {
                Navigate(shot.Page, shot.Key);
                if (shot.Page == "restore") await Task.Delay(1500);   // 一覧は別のスレッドで読み込む
                await SaveWindowImageAsync(Path.Combine(dir, shot.File));
            }

            Theme.Set(true);
            BuildUi();
            Navigate("backup", "overview");
            await SaveWindowImageAsync(Path.Combine(dir, "backup_dark.png"));

            Environment.Exit(0);
        }

        private async Task SaveWindowImageAsync(string path)
        {
            Refresh();
            await Task.Delay(400);
            Refresh();

            using var bmp = new Bitmap(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                PrintWindow(Handle, hdc, 2 /* PW_RENDERFULLCONTENT */);
                g.ReleaseHdc(hdc);
            }
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }

        // ================================================================
        // 書式・補助
        // ================================================================

        /// <summary>一覧用の短い表示（ドライブ直下はそのまま、それ以外は最後のフォルダ名）</summary>
        private static string ShortTaskLabel(BackupTask t)
        {
            static string Short(string p)
            {
                if (string.IsNullOrWhiteSpace(p)) return L.T("（未設定）");
                string trimmed = p.TrimEnd('\\', '/');
                if (trimmed.Length <= 2) return p;   // "E:\" など
                string name = Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(name) ? p : name;
            }
            return $"{Short(t.Source)} → {Short(t.Destination)}";
        }

        private static string TaskLabel(BackupTask t)
        {
            string src = string.IsNullOrWhiteSpace(t.Source) ? L.T("（未設定）") : t.Source;
            string dst = string.IsNullOrWhiteSpace(t.Destination) ? L.T("（未設定）") : t.Destination;
            return $"{src} → {dst}";
        }

        private (BackupResult, TaskResult)? LastResultFor(BackupTask task) =>
            HistoryDisplay.FindLastExecutedResult(_history, task);

        private (string Glyph, Color? Color) TaskStatusGlyph(BackupTask task)
        {
            if (!task.Enabled)
                return (Glyph.Circle, Theme.TextMuted);

            if (string.IsNullOrWhiteSpace(task.Source) || string.IsNullOrWhiteSpace(task.Destination))
                return (Glyph.Circle, Theme.TextMuted);

            var last = LastResultFor(task);
            if (last == null) return (Glyph.Circle, Theme.TextMuted);

            var t = last.Value.Item2;
            if (t.Status is "容量不足" or "エラー" or "延期" || t.Status.StartsWith("スキップ") || t.Errors > 0)
                return (Glyph.Warning, Theme.Warning);
            if (t.Status == "中止")
                return (Glyph.Stop, Theme.TextMuted);
            return (Glyph.Completed, Theme.Success);
        }

        private static string TriggerLabel(string? trigger) => trigger switch
        {
            "auto" => L.T("自動"),
            "manual" => L.T("手動"),
            _ => "—",   // 旧バージョンの履歴には種別が無い
        };

        private static string FormatBytes(long bytes) => BackupManager.FormatBytes(bytes);

        private static string FormatDuration(TimeSpan d)
        {
            if (d.TotalHours >= 1) return L.F("{0}時間{1}分", (int)d.TotalHours, d.Minutes);
            if (d.TotalMinutes >= 1) return L.F("{0}分{1}秒", d.Minutes, d.Seconds);
            return L.F("{0:F1}秒", d.TotalSeconds);
        }
    }
}
