# セキュリティポリシー

## サポート対象

セキュリティ修正は、Microsoft Store で配布している最新のバージョンに対してのみ行います。
更新は Microsoft Store から自動で配信されます。古いバージョンを使っている場合は、
Microsoft Store アプリの「ライブラリ」から更新してください。

| バージョン | サポート |
| --- | --- |
| Microsoft Store の最新バージョン | ○ |
| それ以前（GitHub Releases で配布していた 2.6.0 までの版を含む） | × |

## 脆弱性の報告

セキュリティ上の問題を見つけた場合は、公開 Issue には書かず、
GitHub の
[Private vulnerability reporting](https://github.com/gonzaresu-jp/FilesBackup/security/advisories/new)
から非公開で知らせてください。

報告には、再現手順、影響を受けるバージョン、想定される影響を
書いてもらえると助かります。個人のファイル名やパスが含まれる場合は
伏せて構いません。

個人プロジェクトのため、確認と修正には時間がかかることがあります。
修正版を公開するまでは、詳細の公開を控えてください。

## 設計上の前提

- アプリが通信するのは、利用者が設定したコピー先（NAS など）へのコピーと、
  設定した場合の通知メールの送信（利用者が設定した SMTP サーバー）だけです。
  設定・ログ・履歴やバックアップ対象のファイルが開発者へ送信されることはありません
  （[プライバシーポリシー](docs/privacy-policy.md)）
- アプリ自身は更新ファイルをダウンロードしません。更新は Microsoft Store が配信します
- インストールは、必ず
  [Microsoft Store のページ](https://apps.microsoft.com/detail/9N6W6DR7ND6F)
  から行ってください。ほかの場所で配布されている FilesBackup は、
  このプロジェクトが作ったものではありません
