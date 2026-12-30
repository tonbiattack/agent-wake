# リリース準備

最終更新: 2026-12-31

**リリース候補はまだ公開していない。** Windows の実マイク検証と Android の物理端末検証が
未完了であり、以下の完了条件を満たすまで配布可能とは扱わない。

## 現在の状態

- Windows: アプリと CLI はビルド・自己完結パブリッシュできる。ユニットテスト 34/34。
  Dots の音声入力開始と Muse の起動を合成 WAV の CLI で確認。実マイクは未検証。
- Android: デバッグ APK はビルドできる。ユニットテスト 9/9。エミュレータの WAV デバッグで
  日本語 2 フレーズと否定 WAV を確認。物理端末は未検証。APK は約 311 MB。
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
.\gradlew.bat :app:testDebugUnitTest :app:assembleDebug
```

現在の APK はデバッグ署名で、リリース署名・難読化・モデルの分割は未実施。配布時は
`LICENSE`、`THIRD_PARTY_NOTICES.md`、`licenses/` を併せて提供する。

## リリース前の必須確認

- [ ] Windows 実機のマイクで 2 フレーズを各 20 回測定し、正答数・相互誤起動・生活音の
      誤検出・p95 を記録する（[仕様](spec.md)）。
- [ ] Windows の Dots 冷起動から音声開始までを通しで確認する。
- [ ] Windows の設定画面・トレイ・自動起動を実機で確認する。
- [ ] Android を物理 Pixel で確認する（電池、画面 OFF、ロック、着信、省電力、再起動）。
- [ ] Android に Dots / Muse を導入し、起動と手動音声開始の導線を確認する。
- [ ] Windows のコード署名、Android のリリース署名と配布サイズを決める。
- [ ] GitHub Actions の Windows / Android ジョブが成功することを確認する。
- [ ] 同梱依存のライセンス一覧を最終成果物と照合する。

## 既知の制約

- Windows の実マイク性能、Dots の冷起動、Muse の音声開始は未検証。
- Android はエミュレータのみ。Dots / Muse の Android 音声開始は未実装。
- Whisper tiny の常時待ち受け負荷と生活音での誤起動は未測定。
- コード署名、インストーラー、自動更新、リリースノートは未整備。
