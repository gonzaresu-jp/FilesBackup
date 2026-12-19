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
    }
}
