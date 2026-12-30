# Windows 版

Windows 11 用の常駐ウェイクワードランチャー。Windows Speech Recognizer（WSR）の
クローズド文法で待ち受け、設定したフレーズから Dots / Muse / URL / アプリを起動する。
**実マイクでの検証は未完了**であり、これは検証用の実装である。

## ビルド

```powershell
dotnet build AgentWake.slnx -c Release
dotnet test AgentWake.slnx -c Release
```

.NET SDK 10 が必要。実行ファイルは `src/AgentWake.App/bin/Release/net10.0-windows/`、
CLI は `src/AgentWake.Cli/bin/Release/net10.0-windows/` に生成される。

自己完結の配布物を作る場合:

```powershell
dotnet publish src\AgentWake.App\AgentWake.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true
```

## 起動と設定

- トレイアプリ: `AgentWake.App.exe`（`--config <path>` で設定ファイルを指定可能）
- トレイメニュー: `待ち受け開始` / `停止` / `設定...` / `ログオン時に自動起動` / `終了`
- 設定ファイル: 既定は `%LOCALAPPDATA%\agent-wake\config.json`。無ければ既定値で作成する
- 設定 UI の「設定...」から、待ち受け、マイク、感度、フレーズ、起動先、タイムアウト、
  自動起動を変更できる。保存時に検証し、不正な設定では待ち受けを開始しない

### CLI

```powershell
# 設定ファイルを検証
AgentWake.Cli.exe validate --config config.json

# 設定の雛形を作成
AgentWake.Cli.exe init --config config.json

# 利用可能な認識器 / マイク
AgentWake.Cli.exe recognizers
AgentWake.Cli.exe devices

# WAV を検出・ルーティングだけ通す（アプリは起動しない）
AgentWake.Cli.exe replay --wav wake.wav --config config.json

# WAV を実際の起動アダプタまで通す（実機確認用）
AgentWake.Cli.exe phrase --wav wake.wav --config config.json

# 実マイクで待ち受け（Ctrl+C で停止）
AgentWake.Cli.exe run --config config.json
```

## 設定項目

JSON の形は [AppConfig.cs](../src/AgentWake.Core/Configuration/AppConfig.cs) と
[設定例](spec.md) を参照。主な項目:

- `listening.device`: `"default"` または `devices` で表示される番号
- `listening.confidenceThreshold`: WSR の信頼度の下限（0〜1）。Windows の既定は 0
- `listening.ambiguityMargin`: 上位 2 ルートの信頼度差がこれ未満なら曖昧として起動しない
- `listening.cooldownMs`: 連続起動を抑える時間
- `microphone`: VAD のフレーム長、RMS しきい値、無音時間、前後バッファ
- `routes[].phrases[].culture`: フレーズごとの言語（省略時はルートの `culture`）
- `routes[].voice.mode`: `auto` / `dictation` / `conversation` / `launch_only`
- `behavior.startListeningOnStartup`: 起動時の待ち受け開始

## Dots / Muse

- Dots: 既存の ChatGPT ウィンドウの UI Automation で Dots 画面へ移動し、音声入力
  （`auto` / `dictation`）または通話（`conversation`）のボタンを操作する。
  画面やボタンが見つからない場合は launch-only。送信は代行しない。
- Muse: 起動・フォーカスのみ（launch-only）。音声入力は Muse の画面で手動で行う。
- 冷起動からの Dots 音声開始、未ログイン、英語 UI、更新後の互換性は未検証。
- 詳細は [互換表](compatibility.md) と [ADR-0001](adr/0001-windows-wake-and-agent-adapters.md)。

## トラブルシューティング

- **認識器が見つからない**: `AgentWake.Cli.exe recognizers` を実行する。Windows の
  言語設定で日本語の音声認識が入っているか確認する。日本語フレーズには ja-JP が必要。
  英語フレーズを使う場合は en-US の認識器も必要。
- **`Speech Recognition is not available on this system`**: `C:\apps` のような低整合性の
  場所から apphost を起動していないか確認する。通常のユーザー権限のフォルダ
  （例: `%LOCALAPPDATA%\Programs\agent-wake`）へ置いて起動する。
- **マイクが見つからない / 権限がない**: Windows のプライバシー設定でマイクアクセスを
  許可し、`AgentWake.Cli.exe devices` でデバイスを確認する。
- **自動起動を解除したい**: トレイメニューの「ログオン時に自動起動」をオフにする。
  レジストリの `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` の `AgentWake` を
  削除してもよい。
- **設定を読み込めない**: 起動時に設定エラーが表示され、待ち受けは開始されない。
  `AgentWake.Cli.exe validate --config <path>` で原因を確認する。
- **二重起動**: 既に起動している場合はメッセージを表示して終了する。

## 制約

- 実マイク、生活音、実マイクの p95、Dots の冷起動、Muse の音声開始は未検証。
- コード署名、インストーラー、自動更新は未実装。
- 実機での UI（トレイ・設定画面）の手動確認は限定的である。
