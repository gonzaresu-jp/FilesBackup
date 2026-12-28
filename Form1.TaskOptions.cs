using FilesBackup.Models;
using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    /// <summary>
    /// 設定編集画面の「個別オプション」カード（issue #74 提案1）。
    /// 未指定（null）の項目は全体設定を継承し、必要な設定だけミラー・世代管理・ハッシュ比較を個別に上書きできる。
    /// </summary>
    public partial class Form1
    {
        private ComboBox cmbTaskMirror = null!;
        private ComboBox cmbTaskKeepVersions = null!;
        private ComboBox cmbTaskRetention = null!;
        private ComboBox cmbTaskVersionLimit = null!;
        private ComboBox cmbTaskHash = null!;
        private ThemedLabel lblTaskOptionsWarn = null!;
        private ModernButton btnTaskResetOptions = null!;
        private int[] _taskRetentionValues = Array.Empty<int>();
        private long[] _taskVersionLimitValues = Array.Empty<long>();

        private Card BuildTaskOptionsCard()
        {
            var card = new Card(
                L.T("個別オプション"),
                L.T("この設定だけ全体設定と違う動作にしたい項目を変更します（「全体設定に従う」の項目は全体設定を継承します）"));

            int labelWidth = L.IsEnglish ? 190 : 170;
            int comboWidth = L.IsEnglish ? 310 : 240;

            cmbTaskMirror = Combo(Array.Empty<string>(), comboWidth);
            cmbTaskKeepVersions = Combo(Array.Empty<string>(), comboWidth);
            cmbTaskRetention = Combo(Array.Empty<string>(), comboWidth);
            cmbTaskVersionLimit = Combo(Array.Empty<string>(), comboWidth);
            cmbTaskHash = Combo(Array.Empty<string>(), comboWidth);

            RowPanel OptionRow(string caption, Control control, string hint)
            {
                var row = new RowPanel { Height = S(36), BackColor = Theme.Card };
                row.AddLeft(Label(caption, width: labelWidth));
                row.AddLeft(control);
                if (!string.IsNullOrEmpty(hint))
                    row.AddFill(Label(hint, ThemedLabel.Style.Small, 20));
                return row;
            }

            btnTaskResetOptions = Btn(L.T("すべて全体設定に戻す"), Glyph.Refresh, click: (s, e) => ResetTaskOptionOverrides());
            var resetRow = new RowPanel { Height = S(38), BackColor = Theme.Card };
            resetRow.AddLeft(btnTaskResetOptions);

            lblTaskOptionsWarn = Label("", height: 38);
            lblTaskOptionsWarn.Visible = false;
            lblTaskOptionsWarn.SizeChanged += (s, e) => FitTaskOptionsWarnLabel();

            card.Add(
                OptionRow(L.T("ミラーモード"), cmbTaskMirror, L.T("コピー元に無いファイルをコピー先から削除します")),
                OptionRow(L.T("前の版を残す（世代管理）"), cmbTaskKeepVersions, L.T("上書き・削除する前のファイルを残します")),
                OptionRow(L.T("保持する期間"), cmbTaskRetention, L.T("世代管理が有効なときに古い版を削除する日数")),
                OptionRow(L.T("容量の上限"), cmbTaskVersionLimit, L.T("世代管理が有効なときのコピー先ごとの合計上限")),
                OptionRow(L.T("ハッシュで内容を比較"), cmbTaskHash, L.T("更新日時だけ新しく内容が同じファイルをスキップします")),
                lblTaskOptionsWarn,
                resetRow);

            cmbTaskMirror.SelectedIndexChanged += (s, e) => OnTaskMirrorOptionChanged();
            cmbTaskKeepVersions.SelectedIndexChanged += (s, e) =>
            {
                OnTaskBoolOptionChanged(cmbTaskKeepVersions, (t, v) => t.KeepVersions = v, refreshWarning: true);
                UpdateTaskVersionDependentControls();
            };
            cmbTaskRetention.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;
                int idx = cmbTaskRetention.SelectedIndex;
                _tasks[_taskIndex].VersionRetentionDays = idx <= 0 ? null : _taskRetentionValues[idx - 1];
                MarkTasksDirty();
                UpdateTaskOptionsResetButton();
                UpdateTaskWarning();
            };
            cmbTaskVersionLimit.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;
                int idx = cmbTaskVersionLimit.SelectedIndex;
                _tasks[_taskIndex].MaxVersionBytes = idx <= 0 ? null : _taskVersionLimitValues[idx - 1];
                MarkTasksDirty();
                UpdateTaskOptionsResetButton();
                UpdateTaskWarning();
            };
            cmbTaskHash.SelectedIndexChanged += (s, e) => OnTaskBoolOptionChanged(cmbTaskHash, (t, v) => t.CompareByHash = v, refreshWarning: false);

            return card;
        }

        private bool ConfirmEnableMirrorMode(int taskIndex)
        {
            var previewTasks = _tasks.Select(t => t.Clone()).ToList();
            previewTasks[taskIndex].MirrorMode = true;
            BackupManager.FindMirrorConflicts(previewTasks, _options, out var blocked);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine(L.T("ミラーモードでは、コピー元に無いファイルをコピー先から削除します。"));
            sb.AppendLine(L.T("スケジュールによる自動実行にも適用されます。"));
            sb.AppendLine();
            sb.AppendLine(L.T("・他の設定とフォルダが重なる設定には適用しません"));
            sb.AppendLine(L.T("・除外設定に一致するファイルやリンクは削除しません"));
            if (blocked.Contains(taskIndex))
            {
                sb.AppendLine();
                sb.AppendLine(L.T("他の設定またはコピー元とフォルダが重なるため、ミラーモード（削除）は適用されません"));
            }
            sb.AppendLine();
            sb.Append(L.T("有効にしますか？"));

            return MessageBox.Show(sb.ToString(), L.T("ミラーモード"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        private void OnTaskMirrorOptionChanged()
        {
            if (_loading || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            var task = _tasks[_taskIndex];
            bool? prev = task.MirrorMode;
            bool? next = cmbTaskMirror.SelectedIndex switch
            {
                1 => true,
                2 => false,
                _ => null,
            };

            bool prevEffective = prev ?? _options.MirrorMode;
            bool nextEffective = next ?? _options.MirrorMode;
            if (!prevEffective && nextEffective && !ConfirmEnableMirrorMode(_taskIndex))
            {
                bool loading = _loading;
                _loading = true;
                try
                {
                    cmbTaskMirror.SelectedIndex = prev switch
                    {
                        true => 1,
                        false => 2,
                        null => 0,
                    };
                }
                finally { _loading = loading; }
                return;
            }

            OnTaskBoolOptionChanged(cmbTaskMirror, (t, v) => t.MirrorMode = v, refreshWarning: true);
        }

        private void UpdateTaskOptionsWarning()
        {
            if (lblTaskOptionsWarn == null || lblTaskOptionsWarn.IsDisposed || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;

            BackupManager.ResolveSharedVersionPolicies(_tasks, _options, out _, out var taskWarnings);
            if (taskWarnings.TryGetValue(_taskIndex, out var warn) && !string.IsNullOrEmpty(warn))
            {
                lblTaskOptionsWarn.OverrideColor = Theme.Warning;
                lblTaskOptionsWarn.ApplyTheme();
                lblTaskOptionsWarn.Text = "⚠ " + warn;
                lblTaskOptionsWarn.Visible = true;
                FitTaskOptionsWarnLabel();
            }
            else
            {
                lblTaskOptionsWarn.Text = "";
                lblTaskOptionsWarn.Visible = false;
            }

            lblTaskOptionsWarn.Parent?.PerformLayout();
            lblTaskOptionsWarn.Parent?.Parent?.PerformLayout();
            lblTaskOptionsWarn.Parent?.Parent?.Parent?.PerformLayout();
        }

        /// <summary>警告の全文が途中で切れないように、文言と幅に合わせて高さを決める</summary>
        private void FitTaskOptionsWarnLabel()
        {
            if (lblTaskOptionsWarn == null || lblTaskOptionsWarn.IsDisposed || !lblTaskOptionsWarn.Visible || lblTaskOptionsWarn.Text.Length == 0)
                return;
            int width = lblTaskOptionsWarn.Width > 0 ? lblTaskOptionsWarn.Width : S(480);
            int height = TextRenderer.MeasureText(
                lblTaskOptionsWarn.Text,
                lblTaskOptionsWarn.Font,
                new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak).Height + S(8);
            height = Math.Max(height, S(38));
            if (lblTaskOptionsWarn.Height != height)
            {
                lblTaskOptionsWarn.Height = height;
                lblTaskOptionsWarn.Parent?.PerformLayout();
                lblTaskOptionsWarn.Parent?.Parent?.PerformLayout();
                lblTaskOptionsWarn.Parent?.Parent?.Parent?.PerformLayout();
            }
        }

        private void OnTaskBoolOptionChanged(ComboBox combo, Action<BackupTask, bool?> assign, bool refreshWarning)
        {
            if (_loading || _taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            bool? value = combo.SelectedIndex switch
            {
                1 => true,
                2 => false,
                _ => null,
            };
            assign(_tasks[_taskIndex], value);
            MarkTasksDirty();
            UpdateTaskOptionsResetButton();
            if (refreshWarning) UpdateTaskWarning();
        }

        private void LoadTaskOptionsEditor(BackupTask task)
        {
            if (cmbTaskMirror == null || cmbTaskMirror.IsDisposed) return;

            string OnOff(bool v) => v ? L.T("オン") : L.T("オフ");
            string Inherit(string current) => L.F("全体設定に従う（現在: {0}）", current);

            void PopulateBoolCombo(ComboBox cb, bool globalValue, bool? overrideValue)
            {
                cb.Items.Clear();
                cb.Items.Add(Inherit(OnOff(globalValue)));
                cb.Items.Add(L.T("個別に設定：オン"));
                cb.Items.Add(L.T("個別に設定：オフ"));
                cb.SelectedIndex = overrideValue switch
                {
                    true => 1,
                    false => 2,
                    null => 0,
                };
            }

            PopulateBoolCombo(cmbTaskMirror, _options.MirrorMode, task.MirrorMode);
            PopulateBoolCombo(cmbTaskKeepVersions, _options.KeepVersions, task.KeepVersions);
            PopulateBoolCombo(cmbTaskHash, _options.CompareByHash, task.CompareByHash);

            // 保持日数（設定ファイルで直接指定された値も失わないよう選択肢に含める）
            var retentions = RetentionChoices.AsEnumerable();
            if (task.VersionRetentionDays is { } customDays)
                retentions = retentions.Append(Math.Max(1, customDays));
            _taskRetentionValues = retentions.Distinct().Order().ToArray();

            cmbTaskRetention.Items.Clear();
            cmbTaskRetention.Items.Add(Inherit(L.F("{0} 日", Math.Max(1, _options.VersionRetentionDays))));
            foreach (int d in _taskRetentionValues)
                cmbTaskRetention.Items.Add(L.F("個別に設定：{0} 日", d));
            cmbTaskRetention.SelectedIndex = task.VersionRetentionDays is { } days
                ? Array.IndexOf(_taskRetentionValues, Math.Max(1, days)) + 1
                : 0;

            // 容量の上限（0 = 上限なし。設定ファイルで直接指定された値も選択肢に含める）
            var limits = VersionLimitChoices.AsEnumerable();
            if (task.MaxVersionBytes is { } customLimit)
                limits = limits.Append(Math.Max(0, customLimit));
            _taskVersionLimitValues = limits.Distinct().Order().ToArray();

            string LimitText(long bytes) => bytes <= 0 ? L.T("上限なし") : FormatBytes(bytes);
            cmbTaskVersionLimit.Items.Clear();
            cmbTaskVersionLimit.Items.Add(Inherit(LimitText(_options.MaxVersionBytes)));
            foreach (long b in _taskVersionLimitValues)
                cmbTaskVersionLimit.Items.Add(L.F("個別に設定：{0}", LimitText(b)));
            cmbTaskVersionLimit.SelectedIndex = task.MaxVersionBytes is { } lim
                ? Array.IndexOf(_taskVersionLimitValues, Math.Max(0, lim)) + 1
                : 0;

            UpdateTaskVersionDependentControls();
            UpdateTaskOptionsResetButton();
        }

        private void UpdateTaskVersionDependentControls()
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count || cmbTaskRetention == null || cmbTaskRetention.IsDisposed) return;
            bool effectiveKeep = TaskOptionsResolver.Resolve(_options, _tasks[_taskIndex]).KeepVersions;
            cmbTaskRetention.Enabled = effectiveKeep;
            cmbTaskVersionLimit.Enabled = effectiveKeep;
        }

        private void UpdateTaskOptionsResetButton()
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count || btnTaskResetOptions == null || btnTaskResetOptions.IsDisposed) return;
            btnTaskResetOptions.Enabled = TaskOptionsResolver.HasOverrides(_tasks[_taskIndex]);
        }

        private void ResetTaskOptionOverrides()
        {
            if (_taskIndex < 0 || _taskIndex >= _tasks.Count) return;
            var task = _tasks[_taskIndex];
            if (!TaskOptionsResolver.HasOverrides(task)) return;

            bool prevEffectiveMirror = task.MirrorMode ?? _options.MirrorMode;
            if (!prevEffectiveMirror && _options.MirrorMode && !ConfirmEnableMirrorMode(_taskIndex))
                return;

            task.MirrorMode = null;
            task.KeepVersions = null;
            task.VersionRetentionDays = null;
            task.MaxVersionBytes = null;
            task.CompareByHash = null;

            bool loading = _loading;
            _loading = true;
            try { LoadTaskOptionsEditor(task); }
            finally { _loading = loading; }

            MarkTasksDirty();
            UpdateTaskWarning();
        }
    }
}
