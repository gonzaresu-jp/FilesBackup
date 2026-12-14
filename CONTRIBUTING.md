# コントリビューションについて

FilesBackup に興味を持ってくれてありがとうございます。
個人で作っている小さなプロジェクトなので、Issue や Pull Request は読みますが、
返信まで数日かかることがあります。

## バグ報告・要望

[Issue テンプレート](https://github.com/gonzaresu-jp/FilesBackup/issues/new/choose)
からお願いします。次の情報があると再現しやすくなります。

- FilesBackup のバージョン（「設定」→「バージョン情報」）
- Windows のバージョン
- コピー元・コピー先の種類（内蔵ドライブ / 外付け / NAS / OneDrive など）
- ミラーモードや世代管理などの設定、エラーメッセージ

ログやスクリーンショットを貼る場合は、**個人のファイル名やフォルダ名が
写っていないか**確認してください。必要なら伏せて構いません。

セキュリティ上の問題は公開 Issue ではなく、[SECURITY.md](SECURITY.md) の
手順で知らせてください。

## ビルドと動作確認

.NET 8 SDK が必要です（Windows 専用アプリです）。

```
dotnet build FilesBackup.csproj -c Release
dotnet run --project tests/EngineTests -c Release
```

`tests/EngineTests` は設定・ログ・履歴を一時フォルダに書き込むため、
実際の環境には影響しません。バックアップエンジン（`Services/`）を変更した
場合は、EngineTests に確認項目を足してください。

Microsoft Store 用のパッケージは `pwsh packaging\build-msix.ps1` で作れます
（`-Register` でこの PC に開発用として登録。Windows の開発者モードが必要です）。
リリースは `v*` のタグで `.github/workflows/store.yml` がパッケージを作り、
メンテナーが Partner Center から Microsoft Store に提出します。

## Pull Request

- 変更は小さく、1つの Pull Request に1つの話題でお願いします
- どう確認したか（EngineTests の結果、実機で試した設定など）を書いてください
- 動作が変わる場合は、README も同じ Pull Request で直してください
- ミラーモードの削除や世代管理など、**ファイルを消す動作**に触れる変更は、
  安全策（削除しない条件）が弱まっていないことを説明してください
- 貢献したコードは、このプロジェクトと同じ MIT ライセンスで提供されるものとします

## 名前とアイコン

コードは MIT ライセンスですが、「FilesBackup」の名前とアイコンは
ライセンスに含まれません。フォークや改変版を配布する場合は、
別の名前とアイコンを使ってください。
