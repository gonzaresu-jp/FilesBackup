# プライバシーポリシー / Privacy Policy

[日本語](#日本語) | [English](#english)

## 日本語

施行日：2026年12月14日

このプライバシーポリシーは、Windows 用バックアップソフト「FilesBackup」（以下「本アプリ」）での情報の扱いについて説明するものです。

### 収集する情報

本アプリは、個人情報を収集しません。
利用状況の計測（テレメトリ）、アクセス解析、広告、クラッシュレポートの自動送信は行いません。
本アプリから開発者へデータが送信されることはありません。

### 通信を行う場合

本アプリがネットワークを使うのは、次の場合だけです。

- **バックアップのコピー**：利用者が設定したコピー元・コピー先（NAS などのネットワーク上の共有フォルダを含む）との間でファイルをコピーするとき
- **失敗の通知メール**：利用者が通知メールを設定した場合に、利用者が設定した SMTP サーバーを通してメールを送るとき。
  SMTP のパスワードは、利用者の PC に Windows の DPAPI で暗号化して保存し、設定のエクスポートにも含めません
- **リンクを開くとき**：利用者が Microsoft Store のページ、GitHub、Ko-fi へのリンクを押したときに、既定のブラウザ（または Microsoft Store アプリ）でそのページを開くとき。
  開いた先での情報の扱いは、それぞれのサービスのプライバシーポリシーに従います

### 保存する情報

設定、ログ、実行の履歴は、すべて利用者の PC の中に保存します。
バックアップ対象のファイルは、利用者が設定したコピー先にだけコピーします。
これらが開発者や第三者へ送信されることはありません。

アプリをアンインストールすると、Microsoft Store 版のデータフォルダ（設定・ログ・履歴）は Windows によって削除されます。
管理者運用モードで使っていた場合の `%ProgramData%\FilesBackup` は残るため、不要であれば削除してください。

### 第三者への提供

本アプリは情報を収集しないため、第三者へ提供する情報もありません。

### このポリシーの変更

内容を変更する場合は、このページを更新し、施行日を改めます。

### お問い合わせ

ご質問は [GitHub Issues](https://github.com/gonzaresu-jp/FilesBackup/issues) からお願いします。

## English

Effective date: December 14, 2026

This privacy policy explains how FilesBackup, a backup app for Windows ("the app"), handles information.

### Information we collect

The app does not collect any personal data.
It has no telemetry, analytics, advertising or automatic crash reporting.
The app never sends any data to the developer.

### When the app uses the network

The app uses the network only in the following cases:

- **Backing up**: when it copies files between the sources and destinations you configure (including shared folders on a network, such as a NAS)
- **Failure notification email**: if you set up email notifications, it sends email through the SMTP server you configure.
  The SMTP password is stored on your PC, encrypted with Windows DPAPI, and is not included in exported settings
- **Opening links**: when you click a link to the Microsoft Store page, GitHub or Ko-fi, the page opens in your default browser (or the Microsoft Store app).
  Those services handle information according to their own privacy policies

### Information stored

Settings, logs and run history are all stored on your PC.
The files you back up are copied only to the destinations you configure.
None of this is sent to the developer or to any third party.

When you uninstall the app, Windows deletes the Microsoft Store version's data folder (settings, logs and history).
If you used administrator mode, `%ProgramData%\FilesBackup` is left in place; delete it if you no longer need it.

### Sharing with third parties

Because the app collects no information, it shares none with third parties.

### Changes to this policy

If this policy changes, this page will be updated along with its effective date.

### Contact

Please send questions through [GitHub Issues](https://github.com/gonzaresu-jp/FilesBackup/issues).
