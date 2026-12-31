using FilesBackup.Models;
using FilesBackup.Services;
using FilesBackup.UI;

namespace FilesBackup
{
    /// <summary>
    /// #74 提案3: 複数のスケジュールの編集（一覧・追加・削除、実行のタイミング、対象の設定）。
    /// 登録・解除・登録状況の表示は Form1.cs の「スケジュール」にある
    /// </summary>
    public partial class Form1
    {
        private static readonly string[] FrequencyKeys = { ScheduleEntries.Daily, ScheduleEntries.Weekly, ScheduleEntries.Monthly, ScheduleEntries.Logon };

        private int _scheduleIndex;             // 編集中のスケジュール
        private int _scheduleUiIndex = -1;      // 画面に読み込んだスケジュール（まだ読み込んでいなければ -1）

        private ToggleSwitch tglScheduleEnabled = null!;
        private ModernInput inScheduleName = null!;
        private ComboBox cmbFrequency = null!, cmbTargets = null!;
        private StackPanel timesPanel = null!, targetsPanel = null!;
        private readonly List<(RowPanel Row, ComboBox Hour, ComboBox Minute, ModernButton Remove)> _timeRows = new();
        private readonly List<(ToggleSwitch Toggle, string TaskId)> _targetToggles = new();
        private int _timeCount;                 // 表示している時刻の行の数（行は使い回す）
        private RowPanel rowFrequency = null!, rowAddTime = null!, rowMonthDays = null!;
        private MonthDayChips monthChips = null!;
        private ThemedLabel lblMonthNote = null!, lblTargetsNote = null!;
        private ModernButton btnDeleteSchedule = null!;

        private List<ScheduleEntry> Schedules => (_schedule.Schedules is { Count: > 0 } ? _schedule : ScheduleEntries.Normalize(_schedule)).Schedules!;

        private ScheduleEntry CurrentSchedule
        {
            get
            {
                _scheduleIndex = Math.Clamp(_scheduleIndex, 0, Schedules.Count - 1);
                return Schedules[_scheduleIndex];
            }
        }

        private string ScheduleSideKey => $"schedule:{Math.Clamp(_scheduleIndex, 0, Schedules.Count - 1)}";

        // ---- 組み立て ----

        private Card BuildScheduleIdentityCard()
        {
            var card = new Card(L.T("スケジュール"), L.T("左の一覧で選んだスケジュールを編集します。変更は「スケジュールを保存」で反映します"));
            tglScheduleEnabled = Toggle(L.T("このスケジュールを有効にする"));
            inScheduleName = new ModernInput { Height = S(38), Placeholder = L.T("例: NAS へ週2回（空欄なら時刻を表示）") };
            var row = new RowPanel { Height = S(40), BackColor = Theme.Card };
            row.AddLeft(Label(L.T("名前"), width: 60)).AddFill(inScheduleName);
            card.Add(tglScheduleEnabled, row);

            tglScheduleEnabled.CheckedChanged += OnScheduleEdited;
            inScheduleName.ValueChanged += OnScheduleEdited;
            return card;
        }

        private Card BuildScheduleTimingCard()
        {
            var card = new Card(L.T("実行のタイミング"));
            cmbFrequency = Combo(new[] { L.T("毎日"), L.T("毎週"), L.T("毎月"), L.T("サインイン時") }, 140);
            lblFrequency = Label("", ThemedLabel.Style.Small, 20);
            rowFrequency = new RowPanel { Height = S(38), BackColor = Theme.Card };
            rowFrequency.AddLeft(Label(L.T("頻度"), width: 60)).AddLeft(cmbFrequency).AddFill(lblFrequency);

            dayChips = new DayChips { Height = S(40), Width = S(7 * 48) };
            rowDays = new RowPanel { Height = S(44), BackColor = Theme.Card };
            rowDays.AddLeft(Label(L.T("曜日"), width: 60)).AddLeft(dayChips);

            monthChips = new MonthDayChips();
            monthChips.Size = monthChips.PreferredChipsSize;
            rowMonthDays = new RowPanel { Height = monthChips.Height, BackColor = Theme.Card };
            rowMonthDays.AddLeft(Label(L.T("日付"), width: 60)).AddLeft(monthChips);
            lblMonthNote = Label(L.T("29～31 日は、その日が無い月には実行しません。毎月の最後の日に実行するときは「月末」を選びます"), ThemedLabel.Style.Small, 20);

            timesPanel = new StackPanel { AutoHeight = true, Gap = 8, BackColor = Theme.Card };
            _timeRows.Clear();
            _timeCount = 0;
            rowAddTime = new RowPanel { Height = S(38), BackColor = Theme.Card };
            rowAddTime.AddLeft(Label("", width: 60)).AddLeft(Btn(L.T("時刻を追加"), Glyph.Add, click: (s, e) => AddScheduleTime()));

            card.Add(rowFrequency, rowDays, rowMonthDays, lblMonthNote, timesPanel, rowAddTime);

            cmbFrequency.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbFrequency.SelectedIndex < 0) return;
                CurrentSchedule.Frequency = FrequencyKeys[cmbFrequency.SelectedIndex];
                UpdateScheduleTimingRows();
                OnScheduleEdited(s, e);
            };
            dayChips.SelectionChanged += OnScheduleEdited;
            monthChips.SelectionChanged += OnScheduleEdited;
            return card;
        }

        private Card BuildScheduleTargetsCard()
        {
            var card = new Card(L.T("対象の設定"), L.T("このスケジュールで実行するバックアップ設定を選びます（無効な設定は実行しません）"));
            cmbTargets = Combo(new[] { L.T("すべての設定（後から追加した設定も含む）"), L.T("選んだ設定だけ") }, L.IsEnglish ? 380 : 320);
            var row = new RowPanel { Height = S(38), BackColor = Theme.Card };
            row.AddLeft(cmbTargets);
            targetsPanel = new StackPanel { AutoHeight = true, Gap = 6, BackColor = Theme.Card };
            lblTargetsNote = Label("", height: 38);
            lblTargetsNote.SizeChanged += (s, e) => FitTargetsNote();
            card.Add(row, targetsPanel, lblTargetsNote);

            cmbTargets.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || cmbTargets.SelectedIndex < 0) return;
                // 「選んだ設定だけ」に変えたときは、いま実行している設定をすべて選んだ状態から始める
                CurrentSchedule.TaskIds = cmbTargets.SelectedIndex == 0 ? null
                    : SelectableTasks().Where(t => t.Enabled).Select(t => t.Id!).ToList();
                LoadScheduleTargets();
                OnScheduleEdited(s, e);
            };
            return card;
        }

        /// <summary>対象に選べる設定（入力の途中で空のものは除く）</summary>
        private IEnumerable<BackupTask> SelectableTasks()
        {
            BackupTaskIds.Ensure(_tasks);
            return _tasks.Where(t => !string.IsNullOrWhiteSpace(t.Source) && !string.IsNullOrWhiteSpace(t.Destination));
        }

        // ---- 画面への読み込みと書き戻し ----

        private void LoadScheduleEntryUi()
        {
            var entry = CurrentSchedule;
            bool loading = _loading;
            _loading = true;
            try
            {
                tglScheduleEnabled.Checked = entry.Enabled;
                inScheduleName.Value = entry.Name;
                cmbFrequency.SelectedIndex = Math.Max(0, Array.IndexOf(FrequencyKeys, entry.Frequency));
                dayChips.SetSelected(entry.DaysOfWeek ?? new());
                monthChips.SetSelected(entry.DaysOfMonth ?? new(), entry.LastDayOfMonth);
                ShowScheduleTimes(entry.Times.Count > 0 ? entry.Times : new List<TimeSpan> { new(12, 0, 0) });
                LoadScheduleTargets();
                UpdateScheduleTimingRows();
                btnDeleteSchedule.Enabled = Schedules.Count > 1;
                _scheduleUiIndex = _scheduleIndex;
            }
            finally
            {
                _loading = loading;
            }
        }

        /// <summary>画面の内容を、編集中のスケジュールに書き戻す</summary>
        private void CaptureScheduleEntryUi()
        {
            if (_scheduleUiIndex < 0 || _scheduleUiIndex >= Schedules.Count || cmbFrequency.IsDisposed) return;
            var entry = Schedules[_scheduleUiIndex];
            entry.Enabled = tglScheduleEnabled.Checked;
            entry.Name = inScheduleName.Value.Trim();
            // 手で書き換えて使えない頻度になっていたときは、画面に出している頻度にする
            if (cmbFrequency.SelectedIndex >= 0) entry.Frequency = FrequencyKeys[cmbFrequency.SelectedIndex];
            entry.DaysOfWeek = entry.Frequency == ScheduleEntries.Weekly ? dayChips.Selected.Order().ToList() : null;
            entry.DaysOfMonth = entry.Frequency == ScheduleEntries.Monthly ? monthChips.SelectedDays.ToList() : null;
            entry.LastDayOfMonth = entry.Frequency == ScheduleEntries.Monthly && monthChips.LastDaySelected;
            entry.Times = _timeRows.Take(_timeCount)
                .Select(r => new TimeSpan(Math.Max(0, r.Hour.SelectedIndex), Math.Max(0, r.Minute.SelectedIndex), 0)).ToList();
            if (entry.TaskIds != null)
                entry.TaskIds = _targetToggles.Where(t => t.Toggle.Checked).Select(t => t.TaskId).ToList();
        }

        private void OnScheduleEdited(object? sender, EventArgs e)
        {
            if (_loading) return;
            CaptureScheduleUi();
            MarkScheduleDirty();
            UpdateScheduleTargetsNote();
        }

        // ---- 時刻 ----

        private void ShowScheduleTimes(IReadOnlyList<TimeSpan> times)
        {
            bool loading = _loading;
            _loading = true;
            try
            {
                _timeCount = Math.Min(times.Count, ScheduleEntries.MaxTimes);
                while (_timeRows.Count < _timeCount) AddTimeRow();
                for (int i = 0; i < _timeRows.Count; i++)
                {
                    var row = _timeRows[i];
                    row.Row.Visible = i < _timeCount;
                    if (i >= _timeCount) continue;
                    row.Hour.SelectedIndex = Math.Clamp(times[i].Hours, 0, 23);
                    row.Minute.SelectedIndex = Math.Clamp(times[i].Minutes, 0, 59);
                    row.Remove.Visible = _timeCount > 1;
                }
                UpdateScheduleTimingRows();
            }
            finally
            {
                _loading = loading;
            }
        }

        private void AddTimeRow()
        {
            int index = _timeRows.Count;
            var hour = Combo(Enumerable.Range(0, 24).Select(h => h.ToString("00")), 80);
            var minute = Combo(Enumerable.Range(0, 60).Select(m => m.ToString("00")), 80);
            var colon = Label(":", width: 14);
            colon.AutoEllipsis = false;
            colon.TextAlign = ContentAlignment.MiddleCenter;
            var remove = Btn(L.T("時刻を削除"), Glyph.Delete, click: (s, e) => RemoveScheduleTime(index));
            var row = new RowPanel { Height = S(38), BackColor = Theme.Card };
            row.AddLeft(Label(index == 0 ? L.T("時刻") : "", width: 60)).AddLeft(hour).AddLeft(colon).AddLeft(minute).AddLeft(remove);
            hour.SelectedIndexChanged += OnScheduleEdited;
            minute.SelectedIndexChanged += OnScheduleEdited;
            timesPanel.Controls.Add(row);
            _timeRows.Add((row, hour, minute, remove));
        }

        private void AddScheduleTime()
        {
            CaptureScheduleUi();
            var times = CurrentSchedule.Times.ToList();
            if (times.Count >= ScheduleEntries.MaxTimes) return;

            // まだ使っていない時刻（最後の時刻の1時間後から探す）
            var next = times.Count > 0 ? times[^1] : new TimeSpan(11, 0, 0);
            do next = TimeSpan.FromMinutes((next.TotalMinutes + 60) % (24 * 60));
            while (times.Contains(next) && next != times[^1]);
            times.Add(next);
            ShowScheduleTimes(times);
            OnScheduleEdited(this, EventArgs.Empty);
        }

        private void RemoveScheduleTime(int index)
        {
            CaptureScheduleUi();
            var times = CurrentSchedule.Times.ToList();
            if (index >= times.Count || times.Count <= 1) return;
            times.RemoveAt(index);
            ShowScheduleTimes(times);
            OnScheduleEdited(this, EventArgs.Empty);
        }

        /// <summary>頻度に合わせて、使う入力だけを出す</summary>
        private void UpdateScheduleTimingRows()
        {
            string frequency = CurrentSchedule.Frequency;
            lblFrequency.Text = frequency switch
            {
                ScheduleEntries.Weekly => L.T("毎週、選んだ曜日に実行します"),
                ScheduleEntries.Monthly => L.T("毎月、選んだ日に実行します"),
                ScheduleEntries.Logon => L.T("サインイン時に実行します"),
                _ => L.T("毎日、決まった時刻に実行します"),
            };
            // Visible は親が隠れていると false を返すので、読み戻さずに計算した値を使う
            bool timed = frequency != ScheduleEntries.Logon;
            rowDays.Visible = frequency == ScheduleEntries.Weekly;
            rowMonthDays.Visible = frequency == ScheduleEntries.Monthly;
            lblMonthNote.Visible = frequency == ScheduleEntries.Monthly;
            timesPanel.Visible = timed;
            rowAddTime.Visible = timed && _timeCount < ScheduleEntries.MaxTimes;
            KeepOrder(rowFrequency, rowDays, rowMonthDays, lblMonthNote, timesPanel, rowAddTime);
            KeepOrder(_timeRows.Select(r => (Control)r.Row).ToArray());
            timesPanel.PerformLayout();
            RelayoutCard(timesPanel);
        }

        /// <summary>
        /// 並び順を決めた順に戻す。隠していたコントロールを初めて表示すると、Windows 側の重なり順に合わせて
        /// Controls の順番が変わり、StackPanel の並びが入れ替わることがあるため
        /// </summary>
        private static void KeepOrder(params Control[] controls)
        {
            for (int i = 0; i < controls.Length; i++)
                if (controls[i].Parent is { } parent && parent.Controls.GetChildIndex(controls[i]) != i)
                    parent.Controls.SetChildIndex(controls[i], i);
        }

        /// <summary>中身の高さが変わったカードと、その下のカードの位置を直す</summary>
        private static void RelayoutCard(Control content)
        {
            for (var c = content.Parent; c != null; c = c.Parent)
            {
                c.PerformLayout();
                if (c is StackPanel { AutoScroll: true }) break;
            }
        }

        // ---- 対象の設定 ----

        private void LoadScheduleTargets()
        {
            var entry = CurrentSchedule;
            bool loading = _loading;
            _loading = true;
            try
            {
                cmbTargets.SelectedIndex = entry.TaskIds == null ? 0 : 1;
                foreach (Control c in targetsPanel.Controls.Cast<Control>().ToList())
                {
                    targetsPanel.Controls.Remove(c);
                    c.Dispose();
                }
                _targetToggles.Clear();
                if (entry.TaskIds != null)
                {
                    foreach (var task in SelectableTasks())
                    {
                        var toggle = Toggle(task.Enabled ? TaskLabel(task) : L.F("{0}（無効）", TaskLabel(task)));
                        toggle.Checked = entry.TaskIds.Contains(task.Id!);
                        toggle.CheckedChanged += OnScheduleEdited;
                        targetsPanel.Controls.Add(toggle);
                        _targetToggles.Add((toggle, task.Id!));
                    }
                }
                targetsPanel.Visible = _targetToggles.Count > 0;
                targetsPanel.PerformLayout();
            }
            finally
            {
                _loading = loading;
            }
            UpdateScheduleTargetsNote();
        }

        /// <summary>対象が無い・どのスケジュールにも入っていない設定があることを知らせる</summary>
        private void UpdateScheduleTargetsNote()
        {
            if (lblTargetsNote == null || lblTargetsNote.IsDisposed) return;
            string note = "";
            if (CurrentSchedule.TaskIds != null && !_targetToggles.Any(t => t.Toggle.Checked))
                note = "⚠ " + L.T("対象の設定が選ばれていません。1つ以上選んでください。");
            else if (UncoveredTasksNote() is string uncovered)
                note = "⚠ " + uncovered;

            lblTargetsNote.OverrideColor = Theme.Warning;
            lblTargetsNote.ApplyTheme();
            lblTargetsNote.Text = note;
            lblTargetsNote.Visible = note.Length > 0;
            FitTargetsNote();
            RelayoutCard(targetsPanel);
        }

        private string? UncoveredTasksNote()
        {
            var uncovered = ScheduleTargets.Uncovered(_schedule, _tasks);
            return uncovered.Count == 0 ? null :
                L.F("どの有効なスケジュールの対象にもなっていない設定があります（自動ではバックアップされません）: {0}",
                    string.Join(L.IsEnglish ? ", " : "、", uncovered.Select(TaskLabel)));
        }

        /// <summary>バックアップ設定の削除・追加・入れ替えで、スケジュールの対象が合わなくなっているときの案内（無ければ null）</summary>
        private string? ScheduleCoverageNote()
        {
            var empty = ScheduleTargets.WithoutTargets(_schedule, _tasks);
            string? note = empty.Count == 0 ? null :
                L.F("対象の設定が残っていないスケジュールがあります。「スケジュール」で対象を選び直してください: {0}",
                    string.Join(L.IsEnglish ? ", " : "、", empty.Select(ScheduleEntries.DisplayName)));
            return UncoveredTasksNote() is not string uncovered ? note : note == null ? uncovered : note + "\n" + uncovered;
        }

        private void FitTargetsNote()
        {
            if (lblTargetsNote.IsDisposed || lblTargetsNote.Text.Length == 0) return;
            int height = TextRenderer.MeasureText(lblTargetsNote.Text, lblTargetsNote.Font, new Size(lblTargetsNote.Width, int.MaxValue),
                TextFormatFlags.WordBreak).Height + S(6);
            if (lblTargetsNote.Height != height) lblTargetsNote.Height = height;
        }

        // ---- 一覧 ----

        private IEnumerable<SideEntry> ScheduleSideEntries()
        {
            yield return SideEntry.Header(L.T("スケジュール"));
            for (int i = 0; i < Schedules.Count; i++)
            {
                var entry = Schedules[i];
                bool unsaved = _scheduleDirty && i == _scheduleIndex;
                yield return new SideEntry
                {
                    Key = $"schedule:{i}",
                    Glyph = entry.Frequency switch
                    {
                        ScheduleEntries.Weekly or ScheduleEntries.Monthly => Glyph.Calendar,
                        ScheduleEntries.Logon => Glyph.Power,
                        _ => Glyph.Repeat,
                    },
                    Text = ScheduleEntries.DisplayName(entry),
                    TextColor = entry.Enabled ? null : Theme.TextMuted,
                    Count = unsaved ? L.T("未保存") : entry.Enabled ? "" : L.T("無効"),
                    CountColor = unsaved ? Theme.Accent : Theme.TextMuted,
                    Tooltip = ScheduleEntries.Summary(entry),
                };
            }
            yield return SideEntry.Add("add-schedule", L.T("スケジュールを追加"));
        }

        private void AddSchedule()
        {
            CaptureScheduleUi();
            Schedules.Add(new ScheduleEntry { Id = ScheduleEntries.NewId(), Times = { new TimeSpan(12, 0, 0) } });
            _scheduleIndex = Schedules.Count - 1;
            MarkScheduleDirty();
            Navigate("schedule", ScheduleSideKey);
            inScheduleName.Box.Focus();
        }

        private void DeleteSchedule()
        {
            if (Schedules.Count <= 1) return;
            if (MessageBox.Show(L.F("このスケジュールを削除しますか？\n{0}\n\n（「スケジュールを保存」を押すと反映します。バックアップ設定とコピー済みのファイルは削除しません）", ScheduleEntries.DisplayName(CurrentSchedule)),
                    L.T("確認"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            Schedules.RemoveAt(_scheduleIndex);
            _scheduleUiIndex = -1;   // 削除したスケジュールの入力を、次のスケジュールに書き戻さない
            _scheduleIndex = Math.Min(_scheduleIndex, Schedules.Count - 1);
            MarkScheduleDirty();
            Navigate("schedule", ScheduleSideKey);
        }

        // ---- 保存する前の確認 ----

        /// <summary>スケジュールの内容を確かめる。誤りがあれば、そのスケジュールを開いて知らせる</summary>
        private bool ValidateSchedules()
        {
            string? error = null;
            int index = Schedules.FindIndex(e => e.Enabled && (error = ScheduleEntries.FindError(e)) != null);
            if (index < 0 && !Schedules.Any(e => e.Enabled))
                error = L.T("有効なスケジュールがありません。自動実行をやめるときは「スケジュールを解除」を使ってください。");
            if (error == null) return true;

            if (index >= 0)
            {
                _scheduleIndex = index;
                if (Schedules.Count > 1) error = $"{ScheduleEntries.DisplayName(Schedules[index])}\n{error}";
                Navigate("schedule", ScheduleSideKey);
            }
            MessageBox.Show(error, L.T("入力エラー"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        /// <summary>
        /// もう無い設定を、すべてのスケジュールの対象から除く（設定を削除しても、開いていないスケジュールの対象には残っている）。
        /// 画面で削除しただけでまだ保存していない設定は、削除をやめることもあるので残す
        /// </summary>
        private bool RemoveMissingTargets()
        {
            try
            {
                var known = ConfigStore.LoadTasks().Select(t => t.Id!).Concat(SelectableTasks().Select(t => t.Id!));
                ScheduleTargets.RemoveMissing(_schedule, known.ToHashSet(StringComparer.Ordinal));
                return true;
            }
            catch (Exception ex)
            {
                ShowSaveError(L.T("スケジュールの保存に失敗しました"), ex);
                return false;
            }
        }

        /// <summary>
        /// 対象に選んだ設定が保存されているようにする。保存していない設定を対象にしたまま登録すると、自動実行のときに見つからない
        /// </summary>
        private bool EnsureScheduleTargetsSaved()
        {
            var targets = Schedules.Where(e => e.Enabled && e.TaskIds != null).SelectMany(e => e.TaskIds!).ToHashSet();
            if (targets.Count == 0) return true;
            try
            {
                ConfigStore.PersistTaskIds();
                var saved = ConfigStore.LoadTasks().Select(t => t.Id!).ToHashSet();
                if (targets.IsSubsetOf(saved)) return true;
            }
            catch (Exception ex)
            {
                ShowSaveError(L.T("設定の保存に失敗しました"), ex);
                return false;
            }

            if (MessageBox.Show(L.T("対象に選んだバックアップ設定が、まだ保存されていません。バックアップ設定も保存しますか？"), L.T("確認"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes || !SaveTasks(showMessage: false))
                return false;

            // 重複した設定などは保存されないので、対象からも除いて、確かめ直す
            ScheduleTargets.RemoveMissing(_schedule, _tasks.Select(t => t.Id!).ToHashSet(StringComparer.Ordinal));
            if (_scheduleUiIndex >= 0) LoadScheduleTargets();
            return ValidateSchedules();
        }
    }
}
