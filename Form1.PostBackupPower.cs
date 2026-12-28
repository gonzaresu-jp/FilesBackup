using FilesBackup.Models;
using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    /// <summary>
    /// 手動バックアップ完了後のスリープ／シャットダウン UI と猶予カウントダウン（issue #74 提案2）。
    /// 開始前および実行中に選択でき、成功完了時のみカウントダウン（キャンセル可能）の後に実行する。
    /// </summary>
    public partial class Form1
    {
        private PostBackupAction _postBackupAction = PostBackupAction.None;
        private ComboBox cmbPostAction = null!;

        private Control BuildPostBackupActionPanel()
        {
            var panel = new StackPanel
            {
                AutoHeight = true,
                Gap = 4,
                BackColor = Theme.Card,
                Padding = new Padding(0, S(6), 0, 0),
            };

            cmbPostAction = Combo(new[]
            {
                L.T("何もしない"),
                L.T("完了後にスリープする"),
                L.T("完了後にシャットダウンする（未保存の作業が失われる恐れあり）"),
            }, 420);
            cmbPostAction.SelectedIndex = (int)_postBackupAction;
            cmbPostAction.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbPostAction.SelectedIndex < 0) return;
                _postBackupAction = (PostBackupAction)cmbPostAction.SelectedIndex;
            };

            var row = new RowPanel { Height = S(36), BackColor = Theme.Card };
            row.AddLeft(Label(L.T("完了後の動作"), width: L.IsEnglish ? 130 : 110));
            row.AddFill(cmbPostAction);

            var hint = Label(
                L.T("手動バックアップがエラーなく完了したときだけ実行します（エラー・中止・一部失敗時は実行しません。実行前に 30 秒の猶予があります）"),
                ThemedLabel.Style.Small,
                20);

            panel.Controls.AddRange(new Control[] { row, hint });
            return panel;
        }

        private void UpdatePostBackupActionUi(bool running, bool dryRun)
        {
            if (cmbPostAction == null || cmbPostAction.IsDisposed) return;
            // プレビュー中だけ無効にし、開始前と手動バックアップ実行中はいつでも変更・解除できる
            cmbPostAction.Enabled = !(running && dryRun);
        }

        private void ResetPostBackupAction()
        {
            _postBackupAction = PostBackupAction.None;
            if (cmbPostAction == null || cmbPostAction.IsDisposed) return;
            bool loading = _loading;
            _loading = true;
            try { cmbPostAction.SelectedIndex = 0; }
            finally { _loading = loading; }
        }

        private async Task HandlePostBackupCompletionAsync(BackupResult? result, bool dryRun, bool exceptionOccurred)
        {
            var requestedAction = _postBackupAction;
            if (!dryRun)
                ResetPostBackupAction();

            var decision = PostBackupPower.Evaluate(requestedAction, result, dryRun, exceptionOccurred);

            if (decision.ShouldExecute && result != null)
            {
                trayIcon.ShowBalloonTip(5000, L.T("バックアップ完了"),
                    L.F("コピー: {0:N0}件 / スキップ: {1:N0}件", result.FilesCopied, result.FilesSkipped),
                    ToolTipIcon.Info);

                bool confirmed = ShowPowerCountdownDialog(decision.Action, result, PostBackupPower.DefaultCountdownSeconds);
                if (!confirmed)
                {
                    Logger.Info(L.T("完了後の電源操作をキャンセルしました"));
                    return;
                }

                string actionName = decision.Action == PostBackupAction.Shutdown ? L.T("シャットダウン") : L.T("スリープ");
                Logger.Info(L.F("バックアップ成功完了後の電源操作を実行します: {0}", actionName));
                try
                {
                    PostBackupPower.Execute(decision, new WindowsPowerActionPlatform());
                }
                catch (Exception ex)
                {
                    Logger.Error(L.F("完了後の電源操作（{0}）に失敗しました", actionName), ex);
                    ShowError(L.F("完了後の電源操作（{0}）に失敗しました", actionName), ex);
                }
                return;
            }

            string? skipNote = (!dryRun && requestedAction != PostBackupAction.None) ? decision.SkipReason : null;
            if (!string.IsNullOrEmpty(skipNote))
                Logger.Info(L.F("完了後の電源操作を見送りました: {0}", skipNote));

            if (result != null)
            {
                await ShowResultAsync(result, dryRun, extraNote: skipNote);
            }
            else if (!string.IsNullOrEmpty(skipNote))
            {
                MessageBox.Show(skipNote, L.T("完了後の動作"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        /// <summary>
        /// 電源操作の実行前にカウントダウンを表示し、キャンセルまたは即時実行を選べるようにする。
        /// タイムアウトまたは即時実行で true、キャンセルで false。
        /// </summary>
        private bool ShowPowerCountdownDialog(PostBackupAction action, BackupResult result, int countdownSeconds)
        {
            int totalSeconds = Math.Max(1, countdownSeconds);
            int remaining = totalSeconds;
            bool isShutdown = action == PostBackupAction.Shutdown;

            using var dialog = new Form
            {
                Text = isShutdown ? L.T("完了後のシャットダウン") : L.T("完了後のスリープ"),
                ClientSize = new Size(S(500), S(230)),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = Visible ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = !Visible,
                TopMost = !Visible,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                Icon = _appIcon,
                Padding = new Padding(S(24), S(20), S(24), S(20)),
            };

            var stack = new StackPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.Surface,
                Gap = 12,
            };

            var lblMessage = new ThemedLabel(ThemedLabel.Style.Body) { Height = S(56) };
            var lblSummary = new ThemedLabel(ThemedLabel.Style.Small)
            {
                Height = S(22),
                Text = L.F("コピー: {0:N0} 件（{1}） / スキップ: {2:N0} 件 / 所要時間: {3}",
                    result.FilesCopied, FormatBytes(result.BytesCopied), result.FilesSkipped, FormatDuration(result.Duration)),
            };
            var bar = new ThinProgress { Height = S(6), Value = 1f };

            void RefreshCountdown()
            {
                lblMessage.Text = isShutdown
                    ? L.F("バックアップが完了しました。あと {0} 秒で PC をシャットダウンします。\nほかのアプリで保存していない作業は失われる恐れがあります。", remaining)
                    : L.F("バックアップが完了しました。あと {0} 秒で PC をスリープします。", remaining);
                bar.Value = Math.Clamp((float)remaining / totalSeconds, 0f, 1f);
            }
            RefreshCountdown();

            var btnAbort = Btn(L.T("キャンセル"), Glyph.Cancel, ButtonKind.Primary, (s, e) =>
            {
                dialog.DialogResult = DialogResult.Cancel;
                dialog.Close();
            });
            var btnNow = Btn(
                isShutdown ? L.T("今すぐシャットダウン") : L.T("今すぐスリープ"),
                Glyph.Power,
                isShutdown ? ButtonKind.Danger : ButtonKind.Secondary,
                (s, e) =>
                {
                    dialog.DialogResult = DialogResult.OK;
                    dialog.Close();
                });

            var buttons = new RowPanel { Height = S(40), BackColor = Theme.Surface };
            buttons.AddRight(btnAbort);
            buttons.AddRight(btnNow);

            stack.Controls.AddRange(new Control[] { lblMessage, lblSummary, bar, buttons });
            dialog.Controls.Add(stack);
            dialog.CancelButton = btnAbort;

            using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (s, e) =>
            {
                remaining--;
                if (remaining <= 0)
                {
                    timer.Stop();
                    dialog.DialogResult = DialogResult.OK;
                    dialog.Close();
                    return;
                }
                RefreshCountdown();
            };

            dialog.HandleCreated += (s, e) => ApplyTitleBarColors(dialog.Handle);
            dialog.Shown += (s, e) =>
            {
                btnAbort.Focus();
                timer.Start();
            };
            dialog.FormClosed += (s, e) => timer.Stop();

            return dialog.ShowDialog(Visible ? this : null) == DialogResult.OK;
        }
    }
}
