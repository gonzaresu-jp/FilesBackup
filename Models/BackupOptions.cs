namespace FilesBackup.Models
{
    /// <summary>バックアップ動作のオプション（options_config.json）。手動実行・自動実行の両方に適用される。</summary>
    public class BackupOptions
    {
        /// <summary>コピー先にあってコピー元に無いファイルを削除する</summary>
        public bool MirrorMode { get; set; } = false;

        /// <summary>隠し/システム属性のファイル・フォルダをスキップする（タスクのルート自体は対象外）</summary>
        public bool SkipHiddenAndSystem { get; set; } = false;

        /// <summary>ジャンクション/シンボリックリンクを辿る（既定は辿らない）</summary>
        public bool FollowReparsePoints { get; set; } = false;

        /// <summary>時刻だけ新しく内容が同じファイルはコピーしない（SHA-256 で比較）</summary>
        public bool CompareByHash { get; set; } = false;

        /// <summary>並列コピー数。0 は自動（コピー元・コピー先のドライブの種類から決める：HDD は 1、SSD・NAS は 4）</summary>
        public int MaxDegreeOfParallelism { get; set; } = 0;

        /// <summary>
        /// 世代管理：上書き・削除する前のファイルを、コピー先の .FilesBackup-versions\日時\ に移して残す。
        /// 元ファイルが壊れたり暗号化されたりしても、前の版から戻せる
        /// </summary>
        public bool KeepVersions { get; set; } = true;

        /// <summary>残した版を保持する日数（これより古い版は自動で削除する）</summary>
        public int VersionRetentionDays { get; set; } = 30;

        /// <summary>
        /// 前の版の合計の上限（バイト。コピー先のフォルダごと）。0 は上限なし（保持期間だけで整理する）。
        /// 超えたら古い世代から削除する（最新の世代は残す）。これより大きいファイルは、上書きのときに前の版を残さない
        /// </summary>
        public long MaxVersionBytes { get; set; } = 0;

        /// <summary>
        /// OneDrive・Google ドライブなどの「オンラインのみ」のファイルもダウンロードしてコピーする。
        /// 既定はスキップ（読むたびにダウンロードが始まり、ディスクと回線を大量に使うため）
        /// </summary>
        public bool DownloadOnlineOnlyFiles { get; set; } = false;

        /// <summary>NAS などで使えない名前（長すぎる名前・末尾のピリオドなど）を、使える名前に変えて保存する</summary>
        public bool FixUnsupportedNames { get; set; } = true;

        /// <summary>コピーした後に、コピー元とコピー先の内容（SHA-256）が一致するか確かめる</summary>
        public bool VerifyAfterCopy { get; set; } = false;

        /// <summary>
        /// 使用中（ロック中）のファイルを、ボリューム シャドウ コピー（スナップショット）から読む。
        /// 管理者権限で動いているとき（スケジュールの自動実行など）だけ使える。Microsoft Store 版では値によらず使わない
        /// </summary>
        public bool UseShadowCopy { get; set; } = true;

        /// <summary>コピーの速さの上限（バイト/秒）。0 は上限なし。Wi-Fi 経由の NAS などで回線を使い切らないため</summary>
        public long MaxBytesPerSecond { get; set; } = 0;

        /// <summary>
        /// 保存先の定期検証：実行ごとにおよそ 1/N のファイルを読み直し、コピー元と内容が一致するか確かめる
        /// （N 回の実行で一巡する）。一致しなければコピーし直す。0 は検証しない
        /// </summary>
        public int ScrubCycle { get; set; } = 0;

        /// <summary>複製（保存に失敗したときに、変更前の内容に戻すため）</summary>
        public BackupOptions Clone() => (BackupOptions)MemberwiseClone();
    }
}
