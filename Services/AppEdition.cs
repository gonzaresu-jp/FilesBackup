namespace FilesBackup.Services
{
    /// <summary>
    /// 配布形態（Microsoft Store 版かどうか）で使えなくなる機能の判定。出し分けは必ずここを通す。
    /// Store 版は制限付き機能 allowElevation を使わないので、管理者権限への昇格と、昇格が前提の機能は使えない。
    /// パッケージ化していない版は、すべての機能を使える。
    /// </summary>
    public static class AppEdition
    {
        /// <summary>テストで判定を差し替える（null なら実際のパッケージの状態）</summary>
        internal static bool? IsStoreOverride = null;

        /// <summary>Microsoft Store 版（MSIX パッケージ）か</summary>
        public static bool IsStore => IsStoreOverride ?? PackageInfo.IsPackaged;

        /// <summary>管理者として再起動できるか</summary>
        public static bool CanRestartElevated => !IsStore;

        /// <summary>スケジュールのタスクを最高特権で登録できるか</summary>
        public static bool CanRunTaskHighest => !IsStore;

        /// <summary>使用中のファイルを、ボリューム シャドウ コピー（管理者権限が必要）から読めるか</summary>
        public static bool CanUseShadowCopy => !IsStore;

        /// <summary>
        /// 管理者運用モード（%ProgramData% の共有設定）を切り替えられるか。
        /// Store 版では有効にできない。すでに有効な PC では、共有設定を読み取り、ユーザー単位の保存先へ移ることだけができる
        /// （<see cref="AppPaths.LeaveMachineMode()"/>）。共有設定への保存は <see cref="AppPaths.EnsureConfigWritable"/> で断る
        /// </summary>
        public static bool CanSwitchMachineMode => !IsStore;
    }
}
