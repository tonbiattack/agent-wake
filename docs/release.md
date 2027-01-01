# リリース準備

最終更新: 2027-01-01

**Android 0.2.0 の署名済み実験版 APK を GitHub Releases で公開している。** Windows は実マイク
検証が未完了のため未公開であり、以下の完了条件を満たすまで配布可能とは扱わない。

## 現在の状態

- Windows: アプリと CLI はビルド・自己完結パブリッシュできる。ユニットテスト 34/34。
  Dots の音声入力開始と Muse の起動を合成 WAV の CLI で確認。実マイクは未検証。
- Android: 署名済みリリース APK（0.2.0、versionCode 2、arm64-v8a、約 99 MB）を
  GitHub Releases で公開。ユニットテスト 11/11。エミュレータの WAV デバッグで
  日本語 2 フレーズと否定 WAV を確認。OPPO Reno7 A（Android 12）で Dots と Muse の
  実マイク起動（L1）を確認した。画面 OFF・ロック・電池消費は未検証。Android 14 以降の
  再起動後は、マイク FGS を `BOOT_COMPLETED` から開始できないため通知から手動で開始する。
- CI: `.github/workflows/ci.yml` に Windows と Android のテスト・ビルド、
  Windows の NuGet 脆弱性チェックを追加した。
- ライセンス: `LICENSE`、`THIRD_PARTY_NOTICES.md`、`licenses/` を追加した。
- 文書: README、仕様、互換表、ADR-0001、ADR-0002、検証記録、Windows / Android の
  利用手順を更新した。

## Windows の配布物を作る

```powershell
dotnet test AgentWake.slnx -c Release
dotnet publish src\AgentWake.App\AgentWake.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -o artifacts\windows\app
dotnet publish src\AgentWake.Cli\AgentWake.Cli.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -o artifacts\windows\cli
Copy-Item LICENSE,THIRD_PARTY_NOTICES.md artifacts\windows\
Copy-Item licenses artifacts\windows\licenses -Recurse
Compress-Archive artifacts\windows artifacts\agent-wake-windows-x64.zip
```

`AgentWake.App.exe` はトレイアプリ、`AgentWake.Cli.exe` は検証用 CLI。
自己完結の単一ファイルは各約 166 MB になる（2026-12-31 時点）。

## Android の配布物を作る

```powershell
cd android
.\gradlew.bat :app:testDebugUnitTest :app:assembleRelease -PagentWakeAbi=arm64-v8a
```

リリース署名はリポジトリ外の `~/.agent-wake/keystore.properties` と
`~/.agent-wake/agent-wake-release.jks` を使う。APK は
`app/build/outputs/apk/release/app-release.apk` に生成される。署名・ABI は
`apksigner verify` と `unzip -l` で確認する。デバッグ版とリリース版は署名が異なるため、
デバッグ版が入っている端末では先にアンインストールする。

GitHub Releases の `v0.2.0` に arm64-v8a の APK を添付する。Obtainium では
`https://github.com/tonbiattack/agent-wake` を追加し、`v0.2.0` の APK を選ぶ。
配布時は `LICENSE`、`THIRD_PARTY_NOTICES.md`、`licenses/` を併せて提供する。

## リリース前の必須確認

- [ ] Windows 実機のマイクで 2 フレーズを各 20 回測定し、正答数・相互誤起動・生活音の
      誤検出・p95 を記録する（[仕様](spec.md)）。
- [ ] Windows の Dots 冷起動から音声開始までを通しで確認する。
- [ ] Windows の設定画面・トレイ・自動起動を実機で確認する。
- [ ] Android を物理端末で確認する（電池、画面 OFF、ロック、着信、省電力、再起動）。
      実マイクでの Dots / Muse 起動（L1）は OPPO Reno7 A で確認済み。残りは未検証。
- [ ] Android の厳しい省電力設定下での待機継続と再起動後の自動再開を確認する。
      Android 14 以降の BOOT_COMPLETED ではマイク FGS を開始できないため、通知からの
      手動開始を仕様として確認する（エミュレータ API 36 では確認済み）。
- [x] Windows のコード署名、Android のリリース署名と配布サイズを決める。
      Windows は未署名、Android は arm64-v8a の署名済みリリース 0.2.0 を公開済み。
- [x] GitHub Actions の Windows / Android ジョブが成功することを確認する。
- [ ] 同梱依存のライセンス一覧を最終成果物と照合する。

## 既知の制約

- Windows の実マイク性能、Dots の冷起動、Muse の音声開始は未検証。
- Android は実マイクでの Dots / Muse 起動を OPPO Reno7 A で確認済みだが、画面 OFF・ロック・電池消費は未検証。Android 14 以降の再起動後は通知から手動で待機を開始する。Dots / Muse の Android 音声開始は未実装。
- Whisper tiny の常時待ち受け負荷と生活音での誤起動は未測定。
- Android は arm64-v8a のみ。Windows のコード署名、インストーラー、自動更新は未整備。
