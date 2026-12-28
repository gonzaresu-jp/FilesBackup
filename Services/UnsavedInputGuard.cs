namespace FilesBackup.Services
{
    /// <summary>
    /// 画面にある、保存していない入力の確認（「通知」「暗号化アーカイブ」の画面が登録する）。
    /// トレイに隠したときに画面を捨てない判定（#34）と、テーマ・言語の切り替えで画面を作り直す前の確認に使う。
    /// </summary>
    public sealed class UnsavedInputGuard
    {
        private readonly List<Func<bool>> _checks = new();

        public void Register(Func<bool> check) => _checks.Add(check);

        /// <summary>画面を作り直す・捨てるときに呼ぶ（古い画面の確認を残さない）</summary>
        public void Clear() => _checks.Clear();

        /// <summary>保存していない入力が1つでもあれば true（捨てられた画面の確認は無視する）</summary>
        public bool HasUnsavedInput
        {
            get
            {
                foreach (var check in _checks)
                {
                    try { if (check()) return true; }
                    catch (ObjectDisposedException) { }
                }
                return false;
            }
        }

        /// <summary>
        /// 保存していない入力が消える操作を続けてよいか。入力が無ければ確認せずに true、
        /// あれば <paramref name="confirm"/>（確認のダイアログ）の答えを返す
        /// </summary>
        public bool ConfirmDiscard(Func<bool> confirm) => !HasUnsavedInput || confirm();

        /// <summary>バックアップ/プレビュー実行前の未保存確認に対するユーザーの選択</summary>
        public enum UnsavedPromptChoice { Save, ContinueWithoutSaving, Cancel }

        /// <summary>
        /// 未保存の変更がある設定（バックアップ設定・除外設定・スケジュール）を案内する確認メッセージを組み立てる。
        /// 未保存が1つも無ければ null を返す
        /// </summary>
        public static string? BuildUnsavedRunPrompt(bool tasksDirty, bool ignoreDirty, bool scheduleDirty)
        {
            if (!tasksDirty && !ignoreDirty && !scheduleDirty) return null;

            if (tasksDirty && !ignoreDirty && !scheduleDirty)
                return L.T("バックアップ設定の変更が保存されていません。保存してから続けますか？\n（「いいえ」は保存済みの設定で続けます）");
            if (!tasksDirty && ignoreDirty && !scheduleDirty)
                return L.T("除外設定の変更が保存されていません。保存してから続けますか？\n（「いいえ」は保存済みの設定で続けます）");
            if (!tasksDirty && !ignoreDirty && scheduleDirty)
                return L.T("スケジュールの変更が保存されていません。保存してから続けますか？\n（「いいえ」は保存済みの設定で続けます）");

            var names = new List<string>(3);
            if (tasksDirty) names.Add(L.T("バックアップ設定"));
            if (ignoreDirty) names.Add(L.T("除外設定"));
            if (scheduleDirty) names.Add(L.T("スケジュール"));
            string joined = string.Join(L.IsEnglish ? ", " : "・", names);
            return L.F("{0} の変更が保存されていません。保存してから続けますか？\n（「いいえ」は保存済みの設定で続けます）", joined);
        }

        /// <summary>
        /// 実行前の未保存確認フロー。未保存が無ければ確認せず true。
        /// 「はい」なら未保存の各設定を順に保存し、1つでも失敗したら false（中止）を返す。
        /// </summary>
        public static bool ConfirmUnsavedBeforeRun(
            bool tasksDirty,
            bool ignoreDirty,
            bool scheduleDirty,
            Func<string, UnsavedPromptChoice> prompt,
            Func<bool> saveTasks,
            Func<bool> saveIgnore,
            Func<bool> saveSchedule)
        {
            string? message = BuildUnsavedRunPrompt(tasksDirty, ignoreDirty, scheduleDirty);
            if (message == null) return true;

            var choice = prompt(message);
            if (choice == UnsavedPromptChoice.Cancel) return false;
            if (choice == UnsavedPromptChoice.ContinueWithoutSaving) return true;

            if (tasksDirty && !saveTasks()) return false;
            if (ignoreDirty && !saveIgnore()) return false;
            if (scheduleDirty && !saveSchedule()) return false;
            return true;
        }
    }
}
