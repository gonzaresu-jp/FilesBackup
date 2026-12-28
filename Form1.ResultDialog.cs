using System.Diagnostics;
using System.Runtime.InteropServices;
using FilesBackup.Models;
using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    public partial class Form1
    {
        private sealed record ResultDialogOptions(
            DateTime? LogDate = null,
            string? OpenLogButtonText = null,
            IReadOnlyList<FolderErrorCount>? ErrorFolders = null,
            IReadOnlyList<string>? BackupSources = null,
            IReadOnlyList<BackupErrorDetail>? ErrorDetails = null);

        private sealed class ErrorFolderOption
        {
            public FolderErrorCount Entry { get; }
            public ErrorFolderOption(FolderErrorCount entry) => Entry = entry;
            public override string ToString() => L.F("{0}（{1:N0} 件）", Entry.Folder, Entry.Count);
        }

        /// <summary>手動バックアップ完了・プレビュー結果の専用ダイアログを表示する</summary>
        private void ShowBackupResultDialog(string title, string bodyText, BackupResult result)
        {
            var backupSources = CollectBackupSources(result);
            var summary = ResultDetailHelper.AnalyzeErrors(result);
            var excludableFolders = ResultDetailHelper.SelectExcludableFolders(result, backupSources);
            string displayText = ResultDetailHelper.ComposeDisplayText(bodyText, result, summary);
            DateTime logDate = result.Timestamp != default ? result.Timestamp : DateTime.Now;

            ShowResultTextDialog(title, displayText, new ResultDialogOptions(
                LogDate: logDate,
                OpenLogButtonText: L.T("ログを開く"),
                ErrorFolders: excludableFolders,
                BackupSources: backupSources,
                ErrorDetails: result.ErrorDetails));
        }

        /// <summary>履歴の詳細ダイアログを表示する（該当日ログ・全文コピー・エラー集計・除外追加付き）</summary>
        private void ShowHistoryDetailDialog(BackupResult historyEntry, string bodyText)
        {
            var backupSources = CollectBackupSources(historyEntry);
            var summary = ResultDetailHelper.AnalyzeErrors(historyEntry);
            var excludableFolders = ResultDetailHelper.SelectExcludableFolders(historyEntry, backupSources);
            string displayText = ResultDetailHelper.ComposeDisplayText(bodyText, historyEntry, summary);

            ShowResultTextDialog(L.T("履歴の詳細"), displayText, new ResultDialogOptions(
                LogDate: historyEntry.Timestamp,
                OpenLogButtonText: L.T("この日のログを開く"),
                ErrorFolders: excludableFolders,
                BackupSources: backupSources,
                ErrorDetails: historyEntry.ErrorDetails));
        }

        /// <summary>現在のバックアップ設定と結果内のタスクからコピー元パス一覧を集める</summary>
        private List<string> CollectBackupSources(BackupResult? result)
        {
            var sources = new List<string>();
            foreach (var t in _tasks)
                if (!string.IsNullOrWhiteSpace(t.Source))
                    sources.Add(t.Source);
            if (result?.TaskResults != null)
            {
                foreach (var tr in result.TaskResults)
                    if (!string.IsNullOrWhiteSpace(tr.Source))
                        sources.Add(tr.Source);
            }
            return sources;
        }

        /// <summary>
        /// スクロール可能なテキスト表示ダイアログ（全文コピー・該当日ログを開く・エラーフォルダの除外追加に対応）。
        /// </summary>
        private void ShowResultTextDialog(string title, string text, ResultDialogOptions? options = null)
        {
            string normalizedText = (text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            bool ownerHidden = !Visible || WindowState == FormWindowState.Minimized;

            using var dialog = new Form
            {
                Text = title,
                Size = new Size(S(900), S(600)),
                MinimumSize = new Size(S(560), S(400)),
                StartPosition = ownerHidden ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                BackColor = Theme.Surface,
                Font = Theme.Body,
                MinimizeBox = false,
                ShowInTaskbar = ownerHidden,
                Icon = _appIcon,
                Padding = new Padding(S(16)),
            };

            var textHost = new RoundedPanel
            {
                Dock = DockStyle.Fill,
                FillColor = Theme.Card,
                BorderColor = Theme.CardBorder,
                Radius = 10,
                Padding = new Padding(S(12)),
            };

            var box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Text = normalizedText,
                BackColor = Theme.Card,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.None,
            };
            box.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.A)
                {
                    box.SelectAll();
                    e.SuppressKeyPress = true;
                }
            };
            textHost.Controls.Add(box);

            // ---- 下部アクションバー（全文コピー・ログを開く・閉じる）----
            var actionBar = new RowPanel { Dock = DockStyle.Bottom, Height = S(42), BackColor = Theme.Surface };

            System.Windows.Forms.Timer? copyResetTimer = null;
            var btnCopy = Btn(L.T("全文コピー"), Glyph.Copy, ButtonKind.Secondary);
            int copyNormalWidth = btnCopy.Width;
            btnCopy.Click += (s, e) =>
            {
                if (!TryCopyToClipboard(box.Text))
                {
                    MessageBox.Show(dialog, L.T("クリップボードにコピーできませんでした。もう一度お試しください。"),
                        "FilesBackup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                btnCopy.Text = L.T("コピーしました");
                btnCopy.Glyph = Glyph.CheckMark;
                btnCopy.Width = Math.Max(copyNormalWidth, btnCopy.PreferredWidth());
                actionBar.PerformLayout();

                copyResetTimer ??= new System.Windows.Forms.Timer { Interval = 2000 };
                copyResetTimer.Stop();
                copyResetTimer.Tick -= CopyTimerTick;
                copyResetTimer.Tick += CopyTimerTick;
                copyResetTimer.Start();
            };

            void CopyTimerTick(object? sender, EventArgs args)
            {
                copyResetTimer?.Stop();
                if (btnCopy.IsDisposed) return;
                btnCopy.Text = L.T("全文コピー");
                btnCopy.Glyph = Glyph.Copy;
                btnCopy.Width = copyNormalWidth;
                actionBar.PerformLayout();
            }

            actionBar.AddLeft(btnCopy);

            if (options?.LogDate is DateTime logDate)
            {
                string logLabel = string.IsNullOrEmpty(options.OpenLogButtonText)
                    ? L.T("ログを開く")
                    : options.OpenLogButtonText;
                actionBar.AddLeft(Btn(logLabel, Glyph.Document, ButtonKind.Secondary,
                    (s, e) => OpenLogForDate(dialog, logDate)));
            }

            var btnClose = Btn(L.T("閉じる"), kind: ButtonKind.Primary);
            btnClose.DialogResult = DialogResult.OK;
            btnClose.Click += (s, e) => dialog.Close();
            actionBar.AddRight(btnClose);
            dialog.CancelButton = btnClose;

            // ---- エラーフォルダを除外設定に追加する導線 ----
            RoundedPanel? excludePanel = null;
            var selectableFolders = options?.ErrorFolders?
                .Take(ResultDetailHelper.MaxSelectableFolders)
                .ToList();

            if (selectableFolders is { Count: > 0 })
            {
                excludePanel = new RoundedPanel
                {
                    Dock = DockStyle.Bottom,
                    FillColor = Theme.Card,
                    BorderColor = Theme.CardBorder,
                    Radius = 10,
                    Padding = new Padding(S(14), S(10), S(14), S(10)),
                    Height = S(112),
                };

                var lblExcludeTitle = Label(L.T("エラーが発生したフォルダを除外設定に追加"), ThemedLabel.Style.Small, height: 20);
                lblExcludeTitle.Dock = DockStyle.Top;

                var lblExcludeStatus = Label("", ThemedLabel.Style.Small, height: 20);
                lblExcludeStatus.Dock = DockStyle.Bottom;

                var cmbFolders = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    FlatStyle = FlatStyle.Flat,
                    DrawMode = DrawMode.OwnerDrawFixed,
                    ItemHeight = S(26),
                    Font = Theme.Body,
                    BackColor = Theme.Input,
                    ForeColor = Theme.Text,
                };
                foreach (var entry in selectableFolders)
                    cmbFolders.Items.Add(new ErrorFolderOption(entry));
                cmbFolders.SelectedIndex = 0;
                cmbFolders.DrawItem += (s, e) =>
                {
                    if (e.Index < 0) return;
                    bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
                    using (var brush = new SolidBrush(selected ? Theme.AccentSoft : Theme.Input))
                        e.Graphics.FillRectangle(brush, e.Bounds);
                    var r = new Rectangle(e.Bounds.X + S(8), e.Bounds.Y, e.Bounds.Width - S(12), e.Bounds.Height);
                    TextRenderer.DrawText(e.Graphics, cmbFolders.Items[e.Index]?.ToString(), Theme.Body, r, Theme.Text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.PathEllipsis | TextFormatFlags.SingleLine);
                };
                cmbFolders.HandleCreated += (s, e) => DarkScrollbars(cmbFolders);

                var btnExclude = Btn(L.T("除外設定に追加"), Glyph.Filter, ButtonKind.Secondary);

                void RefreshExcludeStatus(string? customStatus = null, bool isAccent = false)
                {
                    if (cmbFolders.SelectedItem is not ErrorFolderOption opt)
                    {
                        btnExclude.Enabled = false;
                        lblExcludeStatus.Text = "";
                        return;
                    }

                    var eval = EvaluateFolderExclusionAgainstCurrentIgnore(opt.Entry.Folder, options?.BackupSources);
                    btnExclude.Enabled = eval.Added;

                    if (!string.IsNullOrEmpty(customStatus))
                    {
                        lblExcludeStatus.ForeColor = isAccent ? Theme.Accent : Theme.TextMuted;
                        lblExcludeStatus.Text = customStatus;
                        return;
                    }

                    lblExcludeStatus.ForeColor = Theme.TextMuted;
                    lblExcludeStatus.Text = FormatExclusionStatusHint(eval);
                }

                cmbFolders.SelectedIndexChanged += (s, e) => RefreshExcludeStatus();

                btnExclude.Click += (s, e) =>
                {
                    if (cmbFolders.SelectedItem is not ErrorFolderOption opt) return;
                    var res = TryAddFolderToIgnoreFromResult(opt.Entry.Folder, options?.BackupSources);
                    if (res.Added)
                    {
                        RefreshExcludeStatus(
                            L.F("除外設定に追加しました（未保存です。「除外設定」画面で保存してください）: {0}", res.NormalizedPath),
                            isAccent: true);
                    }
                    else
                    {
                        RefreshExcludeStatus(FormatExclusionStatusHint(res), isAccent: false);
                    }
                };

                // テキスト内の行（エラー一覧やサマリー行）を選択・クリックしたら、そのフォルダを自動で選択する
                void SyncFolderFromTextSelection()
                {
                    string? folder = TryExtractFolderFromTextBoxSelection(box, options?.ErrorDetails);
                    if (string.IsNullOrEmpty(folder)) return;
                    for (int i = 0; i < cmbFolders.Items.Count; i++)
                    {
                        if (cmbFolders.Items[i] is ErrorFolderOption opt &&
                            string.Equals(opt.Entry.Folder, folder, StringComparison.OrdinalIgnoreCase))
                        {
                            if (cmbFolders.SelectedIndex != i)
                                cmbFolders.SelectedIndex = i;
                            break;
                        }
                    }
                }
                box.MouseUp += (s, e) => SyncFolderFromTextSelection();
                box.KeyUp += (s, e) => SyncFolderFromTextSelection();

                var excludeRow = new RowPanel { Dock = DockStyle.Fill, Height = S(38), BackColor = Theme.Card };
                excludeRow.AddFill(cmbFolders).AddRight(btnExclude);

                excludePanel.Controls.Add(excludeRow);
                excludePanel.Controls.Add(lblExcludeStatus);
                excludePanel.Controls.Add(lblExcludeTitle);

                RefreshExcludeStatus();
            }

            // WinForms の Dock レイアウトは後から追加したコントロールほど外側に配置される
            dialog.Controls.Add(textHost);
            dialog.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = S(10), BackColor = Theme.Surface });
            if (excludePanel != null)
            {
                dialog.Controls.Add(excludePanel);
                dialog.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = S(10), BackColor = Theme.Surface });
            }
            dialog.Controls.Add(actionBar);

            dialog.HandleCreated += (s, e) => ApplyTitleBarColors(dialog.Handle);
            box.HandleCreated += (s, e) => DarkScrollbars(box);
            dialog.Shown += (s, e) => { box.SelectionStart = 0; box.SelectionLength = 0; };
            dialog.FormClosed += (s, e) => { copyResetTimer?.Stop(); copyResetTimer?.Dispose(); };

            dialog.ShowDialog(this);
        }

        private ExclusionAddResult EvaluateFolderExclusionAgainstCurrentIgnore(
            string folder,
            IEnumerable<string>? additionalBackupSources = null)
        {
            var paths = _ignore.Where(x => x.Kind == IgnoreRuleKind.Path).Select(x => x.Value);
            var folderNames = _ignore.Where(x => x.Kind == IgnoreRuleKind.FolderName).Select(x => x.Value);
            var sources = _tasks.Select(t => t.Source).Where(s => !string.IsNullOrWhiteSpace(s));
            if (additionalBackupSources != null)
                sources = sources.Concat(additionalBackupSources);
            return ResultDetailHelper.EvaluateFolderExclusion(paths, folderNames, folder, sources);
        }

        private ExclusionAddResult TryAddFolderToIgnoreFromResult(
            string folder,
            IEnumerable<string>? additionalBackupSources = null)
        {
            var eval = EvaluateFolderExclusionAgainstCurrentIgnore(folder, additionalBackupSources);
            if (!eval.Added) return eval;

            _ignore.Add(new IgnoreRuleEntry(IgnoreRuleKind.Path, eval.NormalizedPath));
            MarkIgnoreDirty();
            if (_page == "ignore")
            {
                FillIgnoreList();
                RefreshSide();
                UpdateIgnoreTestResult();
            }
            return eval;
        }

        private static string FormatExclusionStatusHint(ExclusionAddResult eval) => eval.Status switch
        {
            ExclusionAddStatus.AlreadyExcludedExact =>
                L.T("このフォルダは既に除外設定に含まれています。"),
            ExclusionAddStatus.AlreadyExcludedByParent =>
                L.F("親フォルダ（{0}）が既に除外設定に含まれています。", eval.MatchedRule ?? ""),
            ExclusionAddStatus.AlreadyExcludedByFolderName =>
                L.F("フォルダ名ルール（{0}）で既に除外されています。", eval.MatchedRule ?? ""),
            ExclusionAddStatus.ContainsBackupSource =>
                L.F("バックアップのコピー元（{0}）自体またはその上位フォルダのため、除外設定に追加できません。", eval.MatchedRule ?? ""),
            ExclusionAddStatus.InvalidPath =>
                L.T("このパスは除外設定に追加できません。"),
            _ => L.T("追加すると除外設定が未保存状態になります。「除外設定」画面で保存してください。"),
        };

        private static string? TryExtractFolderFromTextBoxSelection(
            TextBox box,
            IReadOnlyList<BackupErrorDetail>? errorDetails = null)
        {
            if (box.IsDisposed || string.IsNullOrEmpty(box.Text)) return null;

            string candidate = box.SelectionLength > 0
                ? box.SelectedText
                : GetLineAtCaret(box);

            if (string.IsNullOrWhiteSpace(candidate)) return null;
            int newline = candidate.IndexOfAny(new[] { '\r', '\n' });
            if (newline >= 0) candidate = candidate[..newline];

            if (errorDetails != null)
            {
                string trimmed = candidate.Trim();
                foreach (var detail in errorDetails)
                {
                    if (!string.IsNullOrEmpty(detail.Folder) &&
                        string.Equals(detail.Message.Trim(), trimmed, StringComparison.Ordinal))
                        return detail.Folder;
                }
            }

            return ResultDetailHelper.TryExtractFolder(candidate);
        }

        private static string GetLineAtCaret(TextBox box)
        {
            int lineIndex = box.GetLineFromCharIndex(box.SelectionStart);
            var lines = box.Lines;
            return lineIndex >= 0 && lineIndex < lines.Length ? lines[lineIndex] : "";
        }

        private static bool TryCopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch (ExternalException) when (attempt < 2)
                {
                    Thread.Sleep(40);
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        private static void OpenLogForDate(IWin32Window owner, DateTime date)
        {
            var lookup = ResultDetailHelper.ResolveLogForDate(AppPaths.LogDir, date);
            if (!lookup.Exists)
            {
                MessageBox.Show(owner, ResultDetailHelper.FormatMissingLogMessage(lookup),
                    "FilesBackup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                var psi = new ProcessStartInfo("notepad.exe");
                psi.ArgumentList.Add(lookup.Path);
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, L.F("ログファイルを開けませんでした: {0}", ex.Message),
                    "FilesBackup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
