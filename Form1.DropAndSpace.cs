using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    /// <summary>
    /// #75: ドラッグ＆ドロップ対応とコピー先空き容量の非同期表示
    /// </summary>
    public partial class Form1
    {
        private ThemedLabel lblTaskSpace = null!;
        private ThinProgress barTaskSpace = null!;
        private ThemedLabel lblOverviewSpace = null!;
        private ModernButton btnRefreshOverviewSpace = null!;

        private CancellationTokenSource? _taskSpaceCts;
        private int _taskSpaceGen;
        private CancellationTokenSource? _overviewSpaceCts;
        private int _overviewSpaceGen;

        private void CancelSpaceProbes()
        {
            _taskSpaceGen++;
            try { _taskSpaceCts?.Cancel(); } catch { }
            _taskSpaceCts?.Dispose();
            _taskSpaceCts = null;

            _overviewSpaceGen++;
            try { _overviewSpaceCts?.Cancel(); } catch { }
            _overviewSpaceCts?.Dispose();
            _overviewSpaceCts = null;
        }

        // ---- ドラッグ＆ドロップ ----

        private void EnableFolderDrop(ModernInput input, bool isDestination)
        {
            void OnDragEnter(object? s, DragEventArgs e)
            {
                if (TryGetFileDrop(e, out var files) &&
                    DropPathPolicy.Resolve(files, DropTargetKind.FolderOnly).Accepted)
                {
                    e.Effect = DragDropEffects.Copy;
                    input.BorderColor = Theme.Accent;
                }
                else
                {
                    e.Effect = DragDropEffects.None;
                }
            }

            void OnDragLeave(object? s, EventArgs e)
            {
                if (!input.IsDisposed)
                    input.BorderColor = input.Box.Focused ? Theme.Accent : Theme.InputBorder;
            }

            void OnDragDrop(object? s, DragEventArgs e)
            {
                if (!input.IsDisposed)
                    input.BorderColor = input.Box.Focused ? Theme.Accent : Theme.InputBorder;
                if (!TryGetFileDrop(e, out var files)) return;
                var resolved = DropPathPolicy.Resolve(files, DropTargetKind.FolderOnly);
                if (!resolved.Accepted || resolved.Paths.Count == 0) return;

                input.Value = resolved.Paths[0];
                UpdateTaskInfo();
                if (isDestination)
                    _ = RefreshTaskSpaceAsync();
            }

            foreach (Control target in new Control[] { input, input.Box })
            {
                target.AllowDrop = true;
                target.DragEnter += OnDragEnter;
                target.DragLeave += OnDragLeave;
                target.DragDrop += OnDragDrop;
            }
        }

        private void EnableIgnoreListDrop(params Control[] targets)
        {
            void OnDragEnter(object? s, DragEventArgs e)
            {
                if (TryGetFileDrop(e, out var files) &&
                    DropPathPolicy.Resolve(files, DropTargetKind.FileOrFolder).Accepted)
                {
                    e.Effect = DragDropEffects.Copy;
                }
                else
                {
                    e.Effect = DragDropEffects.None;
                }
            }

            void OnDragDrop(object? s, DragEventArgs e)
            {
                if (!TryGetFileDrop(e, out var files)) return;
                var resolved = DropPathPolicy.Resolve(files, DropTargetKind.FileOrFolder);
                if (!resolved.Accepted) return;

                var existingPaths = _ignore.Where(x => x.Kind == IgnoreRuleKind.Path).Select(x => x.Value);
                var toAdd = DropPathPolicy.FilterNewExclusionPaths(resolved.Paths, existingPaths);
                if (toAdd.Count == 0) return;

                foreach (var path in toAdd)
                    _ignore.Add(new IgnoreRuleEntry(IgnoreRuleKind.Path, path));
                MarkIgnoreDirty();
                FillIgnoreList();
                RefreshSide();
                UpdateIgnoreTestResult();
            }

            foreach (var target in targets)
            {
                target.AllowDrop = true;
                target.DragEnter += OnDragEnter;
                target.DragDrop += OnDragDrop;
            }
        }

        private static bool TryGetFileDrop(DragEventArgs e, out string[] files)
        {
            files = Array.Empty<string>();
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true) return false;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0) return false;
            files = dropped;
            return true;
        }

        // ---- 設定編集画面：コピー先の空き容量・総容量 ----

        private async Task RefreshTaskSpaceAsync()
        {
            if (!_uiBuilt || IsDisposed || lblTaskSpace == null || lblTaskSpace.IsDisposed || barTaskSpace == null || barTaskSpace.IsDisposed)
                return;

            int gen = ++_taskSpaceGen;
            try { _taskSpaceCts?.Cancel(); } catch { }
            _taskSpaceCts?.Dispose();
            _taskSpaceCts = new CancellationTokenSource();
            var token = _taskSpaceCts.Token;

            string path = (_taskIndex >= 0 && _taskIndex < _tasks.Count) ? _tasks[_taskIndex].Destination : "";
            if (string.IsNullOrWhiteSpace(path))
            {
                lblTaskSpace.Text = "";
                lblTaskSpace.Visible = false;
                barTaskSpace.Visible = false;
                return;
            }

            lblTaskSpace.OverrideColor = null;
            lblTaskSpace.ApplyTheme();
            lblTaskSpace.Text = L.T("コピー先の空き容量: 確認中...");
            lblTaskSpace.Visible = true;
            barTaskSpace.Visible = false;

            DestinationSpaceInfo info;
            try
            {
                info = await DestinationSpaceProbe.QueryAsync(path, DestinationSpaceProbe.DefaultTimeout, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                info = new DestinationSpaceInfo(DestinationSpaceStatus.Unavailable, path, -1, -1);
            }

            if (gen != _taskSpaceGen || !_uiBuilt || IsDisposed || lblTaskSpace.IsDisposed || barTaskSpace.IsDisposed)
                return;

            lblTaskSpace.OverrideColor = info.IsLowSpace ? Theme.Warning : null;
            lblTaskSpace.ApplyTheme();
            lblTaskSpace.Text = DestinationSpaceProbe.FormatSummary(info);
            lblTaskSpace.Visible = !string.IsNullOrEmpty(lblTaskSpace.Text);

            if (info.IsAvailable)
            {
                barTaskSpace.Indeterminate = false;
                barTaskSpace.Value = (float)info.UsedRatio;
                barTaskSpace.Visible = true;
            }
            else
            {
                barTaskSpace.Visible = false;
            }
        }

        // ---- 概要画面：コピー先の空き容量一覧 ----

        private Card BuildOverviewSpaceCard()
        {
            var card = new Card(L.T("コピー先の空き容量"), L.T("有効な設定のコピー先の空き容量・総容量を非同期で表示します"));
            lblOverviewSpace = Label(L.T("確認中..."), ThemedLabel.Style.Small, 24);
            btnRefreshOverviewSpace = Btn(L.T("再取得"), Glyph.Refresh, click: async (s, e) => await RefreshOverviewSpaceAsync());
            var row = new RowPanel { Height = S(38), BackColor = Theme.Card };
            row.AddLeft(btnRefreshOverviewSpace);
            card.Add(lblOverviewSpace, row);
            return card;
        }

        private async Task RefreshOverviewSpaceAsync()
        {
            if (!_uiBuilt || IsDisposed || lblOverviewSpace == null || lblOverviewSpace.IsDisposed)
                return;

            int gen = ++_overviewSpaceGen;
            try { _overviewSpaceCts?.Cancel(); } catch { }
            _overviewSpaceCts?.Dispose();
            _overviewSpaceCts = new CancellationTokenSource();
            var token = _overviewSpaceCts.Token;

            var destinations = DestinationSpaceProbe.CollectOverviewDestinations(_tasks);
            if (destinations.Count == 0)
            {
                lblOverviewSpace.OverrideColor = null;
                lblOverviewSpace.ApplyTheme();
                lblOverviewSpace.Text = L.T("有効なバックアップ設定のコピー先がありません。");
                lblOverviewSpace.Height = S(22);
                if (btnRefreshOverviewSpace != null && !btnRefreshOverviewSpace.IsDisposed)
                    btnRefreshOverviewSpace.Enabled = true;
                return;
            }

            lblOverviewSpace.OverrideColor = null;
            lblOverviewSpace.ApplyTheme();
            lblOverviewSpace.Text = L.T("コピー先の空き容量を確認中...");
            lblOverviewSpace.Height = S(22);

            if (btnRefreshOverviewSpace != null && !btnRefreshOverviewSpace.IsDisposed)
                btnRefreshOverviewSpace.Enabled = false;

            try
            {
                var tasks = destinations.Select(d => DestinationSpaceProbe.QueryAsync(d, DestinationSpaceProbe.DefaultTimeout, token)).ToArray();
                var results = await Task.WhenAll(tasks);

                if (gen != _overviewSpaceGen || !_uiBuilt || IsDisposed || lblOverviewSpace.IsDisposed)
                    return;

                var lines = new List<string>(results.Length);
                bool anyLow = false;
                for (int i = 0; i < destinations.Count; i++)
                {
                    if (results[i].IsLowSpace) anyLow = true;
                    lines.Add(DestinationSpaceProbe.FormatDestinationEntry(destinations[i], results[i]));
                }

                lblOverviewSpace.OverrideColor = anyLow ? Theme.Warning : null;
                lblOverviewSpace.ApplyTheme();
                lblOverviewSpace.Text = string.Join(Environment.NewLine, lines);
                lblOverviewSpace.Height = S(22 * Math.Max(1, lines.Count));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                if (gen != _overviewSpaceGen || !_uiBuilt || IsDisposed || lblOverviewSpace.IsDisposed)
                    return;
                lblOverviewSpace.Text = L.T("コピー先の空き容量: 取得できません");
                lblOverviewSpace.Height = S(22);
            }
            finally
            {
                if (gen == _overviewSpaceGen && btnRefreshOverviewSpace != null && !btnRefreshOverviewSpace.IsDisposed)
                    btnRefreshOverviewSpace.Enabled = true;
            }
        }
    }
}
