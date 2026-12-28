using FilesBackup.Models;
using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    /// <summary>
    /// #70: 設定ごとの有効/無効切替と単体実行・単体プレビューの UI 処理
    /// </summary>
    public partial class Form1
    {
        private ToggleSwitch tglTaskEnabled = null!;
        private ModernButton btnTaskPreview = null!, btnTaskRun = null!;

        private Card BuildSingleTaskRunCard()
        {
            var card = new Card(L.T("この設定だけ実行"), L.T("ほかの設定は実行せず、この設定だけを対象にします"));
            btnTaskPreview = Btn(L.T("この設定だけプレビュー"), Glyph.Preview, click: async (s, e) => await RunSingleTaskAsync(dryRun: true));
            btnTaskRun = Btn(L.T("この設定だけ実行"), Glyph.Play, ButtonKind.Primary, click: async (s, e) => await RunSingleTaskAsync(dryRun: false));
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddLeft(btnTaskPreview).AddLeft(btnTaskRun);
            card.Add(row);
            return card;
        }

        private void SetTaskRunButtonsEnabled(bool enabled)
        {
            if (btnTaskPreview != null && !btnTaskPreview.IsDisposed) btnTaskPreview.Enabled = enabled;
            if (btnTaskRun != null && !btnTaskRun.IsDisposed) btnTaskRun.Enabled = enabled;
        }

        private async Task RunSingleTaskAsync(bool dryRun)
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            if (_backupRunning || _startingBackup) return;
            if (BlockIfRestoringOrArchiving()) return;

            var snapshot = _tasks[_taskIndex].Clone();
            int preferredIndex = _taskIndex;

            if (!ConfirmUnsavedTasks()) return;
            if (_backupRunning || _startingBackup || BlockIfRestoringOrArchiving()) return;

            List<BackupTask> savedTasks;
            try
            {
                savedTasks = ConfigStore.LoadTasks();
            }
            catch (Exception ex)
            {
                ShowError(L.T("設定の読み込みに失敗しました"), ex);
                return;
            }

            int resolvedIndex = BackupTaskSelection.FindTaskIndex(savedTasks, snapshot, preferredIndex);
            if (resolvedIndex < 0)
            {
                MessageBox.Show(
                    L.T("この設定は保存されていないため実行できません。コピー元とコピー先を入力して「変更を保存」してください。"),
                    L.T("確認"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!savedTasks[resolvedIndex].Enabled)
            {
                string prompt = dryRun
                    ? L.T("この設定は無効になっています。このまま、この設定だけプレビューを実行しますか？")
                    : L.T("この設定は無効になっています。このまま、この設定だけバックアップを実行しますか？");
                if (MessageBox.Show(prompt, L.T("確認"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
            }

            // 進捗表示・一時停止・中止は概要画面にあるため切り替えてから実行する
            Navigate("backup", "overview");
            await RunBackupAsync(dryRun: dryRun, targetTaskIndex: resolvedIndex, skipUnsavedCheck: true);
        }
    }
}
