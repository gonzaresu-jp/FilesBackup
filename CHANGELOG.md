# 変更履歴

FilesBackup の主な変更を記録します。形式は
[Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) に寄せています。
ダウンロードは [GitHub Releases](https://github.com/gonzaresu-jp/FilesBackup/releases)
から行ってください。

## [Unreleased]

### 追加

- MIT ライセンス（`LICENSE`）を明記
- push / Pull Request でビルドと EngineTests を実行する CI
- Dependabot（GitHub Actions / NuGet）、セキュリティワークフロー、
  Issue / Pull Request テンプレート、CONTRIBUTING / SECURITY
- Ko-fi への寄付導線（Sponsor ボタン）

## [2.4.0] - 2026-11-26

### 追加

- ネットワークドライブ（NAS）対応：`Z:` などの割り当てを UNC パスに
  読み替えてコピーし、接続できない設定はエラーではなく「延期」にする
  （スケジュール実行は最大10分、実行中の切断は最大5分待って再開）
- 世代管理：上書き・ミラー削除の前のファイルを
  `.FilesBackup-versions\日時\` に保持期間（既定30日）残す
- NAS で使えない名前（長すぎる名前、末尾のピリオドや空白、使えない文字）を
  決定的な名前に変換して保存
- OneDrive / Google ドライブの「オンラインのみ」ファイルを既定でスキップ
- コピー後に SHA-256 で内容を確認するオプション（既定はオフ）
- 設定ページ「保護とネットワーク」

## [2.3.0] - 2026-11-26

### 追加

- Inno Setup インストーラー（`FilesBackup-Setup.exe`）。
  「すべてのユーザー」と「自分だけ」のどちらでも入れられ、
  Windows のアプリ一覧からアンインストールできる
- アンインストール時に、サインイン時の自動起動とスケジュールタスクを
  このインストールを指している場合だけ削除
- 自動アップデートが、インストーラーで入れた場合はインストーラー経由、
  それ以外は zip 経由で更新するようになった。SHA-256 の照合は必須

## [2.2.0] - 2026-11-26

### 変更

- タスクトレイ常駐時のメモリ使用量を削減（実測で待機中 69 MB → 7 MB 程度）。
  常駐中は画面を作らず、閉じたら画面を捨ててメモリを OS に返す

### 追加

- アプリのアイコン、タスクトレイ常駐（サインイン時に起動、通知、トレイメニュー）
- GitHub Releases からの自動アップデート（SHA-256 検証つき）
- タグを push するとテスト・ビルド・インストーラー作成・公開まで行う
  Release ワークフロー

※ 2.1.0 / 2.0.0 は単独では公開しておらず、上記の内容に含まれます。

## [2.0.0] - 2026-11-26（未公開、2.2.0 に含む）

### 追加

- 画面の刷新（アイコンバー・一覧・カード、ライト/ダークテーマ）
- 事前チェック、プレビュー（ドライラン）、一時停止／再開／中止、進捗表示
- ミラーモードの安全策（重なる設定・除外対象・空のコピー元では削除しない）
- 除外設定の分離（パス／拡張子／ワイルドカード／フォルダ名）
- スケジュールのオプション（最高特権、AC電源時のみ、スリープ解除、
  失敗時の再試行、実行漏れの通知）
- 設定の保存先を `%LocalAppData%\FilesBackup` に移し、旧保存先から自動移行。
  管理者運用モード（`%ProgramData%`）にも対応
- 設定のインポート／エクスポート、実行履歴の詳細表示
- バックアップエンジンの動作確認（`tests/EngineTests`）

### 修正

- 空き容量の確認がコピー元全体の容量と比べていたため、大きなドライブ同士の
  バックアップが毎回スキップされていた問題
- 除外設定の保存でフォルダ名の除外が消える問題、週次スケジュールの曜日が
  ずれる問題など

## [0.0.1] - 2025-08-18

- 初回公開。フォルダの差分コピー、タスク スケジューラへの登録、除外設定

[Unreleased]: https://github.com/gonzaresu-jp/FilesBackup/compare/v2.4.0...HEAD
[2.4.0]: https://github.com/gonzaresu-jp/FilesBackup/compare/v2.3.0...v2.4.0
[2.3.0]: https://github.com/gonzaresu-jp/FilesBackup/compare/v2.2.0...v2.3.0
[2.2.0]: https://github.com/gonzaresu-jp/FilesBackup/compare/v0.0.1...v2.2.0
[0.0.1]: https://github.com/gonzaresu-jp/FilesBackup/releases/tag/v0.0.1
