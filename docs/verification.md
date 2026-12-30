# 検証記録

最終更新: 2026-12-31

この文書は、実装した内容をどの環境でどこまで確認したかを記録する。未実施の項目は
「未検証」と明記し、成功として扱わない。個人の会話、音声、認証情報は保存しない。

## 環境

- Windows 11 Pro Build 26300、.NET SDK 10.0.405
- Windows の音声認識: `MS-1041-80-DESK`（ja-JP）のみ。en-US は未導入
- Android: `emulator-5554`（AVD `muse36`、Android 16 / API 36、x86_64）
- 物理 Android 端末: なし
- Dots: ChatGPT desktop 26.1218.14179.0（Windows）
- Muse: 7.19.0.0（Windows）

## Windows

### 自動テスト

```powershell
dotnet test AgentWake.slnx -c Release
```

結果: **34/34 成功**。設定検証、ルート解決、フレーズ正規化、VAD の判定、状態遷移を対象とする。

### P0 の合成音声（参考）

P0 の WSR クローズド文法では、合成音声 54 本（対象 40、否定 14）で
「ハロードット」18/20、「ハローミューズ」20/20、否定の誤起動 0/14 だった。
非マイクの実時間ストリームは 38/40 正解、p95 0.648 秒だった。詳細は
[P0 実現性調査](research/p0-feasibility.md) にある。これは実マイクの検証ではない。

### CLI の実機確認（合成音声 WAV）

Windows の `C:\apps` 配下は低整合性ラベルになっており、そこから起動した apphost では
`System.Speech` が音声認識エンジンを利用できない。製品の配置先である
`%LOCALAPPDATA%\Programs\...` 相当の通常の場所にコピーして実行した。

```powershell
agent-wake-cli phrase --wav <wake-dot.wav> --config <config.json>
agent-wake-cli phrase --wav <wake-muse.wav> --config <config.json>
```

- Dots: `success=True`、`voiceStarted=True`（既存の ChatGPT ウィンドウで Dots 画面の
  音声入力コントロールを操作）。送信は行っていない。
- Muse: `success=True`、`voiceStarted=False`（アプリの起動・フォーカスのみ）。
- 冷起動からの Dots 音声開始、実マイク、生活音、実マイクの p95 は未検証。

## Android

### ビルドとユニットテスト

```powershell
cd android
.\gradlew.bat :app:testDebugUnitTest :app:assembleDebug
```

結果: **9/9 成功**、デバッグ APK を生成（約 311 MB）。モデルと AAR は Git に含めず、
ビルド時に GitHub Releases から取得し、SHA-256 を検証する。モデルが無い状態で
`downloadWhisperModels` がダウンロード・展開することを確認した。

### エミュレータでの WAV デバッグ

デバッグ用の WAV をアプリの `files/` に置き、次のように起動する。

```powershell
adb -s emulator-5554 push <wake.wav> /data/local/tmp/wake.wav
adb -s emulator-5554 shell "run-as com.tonbiattack.agentwake cp /data/local/tmp/wake.wav files/wake.wav"
adb -s emulator-5554 shell am start -n com.tonbiattack.agentwake/.MainActivity --es debug_wav wake.wav
```

`pm clear` 後はマイク権限が消えるため、必要なら次を実行する。

```powershell
adb -s emulator-5554 shell pm grant com.tonbiattack.agentwake android.permission.RECORD_AUDIO
adb -s emulator-5554 shell pm grant com.tonbiattack.agentwake android.permission.POST_NOTIFICATIONS
```

既定の `confidenceThreshold=0.65` での結果:

| 入力 | 認識結果 | ルート | 時間 |
|---|---|---|---:|
| `wake-dot.wav` | 「ハロードっと」 | dots | 1,776 ms |
| `wake-muse.wav` | 「ハローミューズ」 | muse | 1,043 ms |
| `neg-hello-dot.wav` | 「どうぞ」 | なし | 988 ms |
| `neg_en_hello_muse` | "Hello, Muse." | なし | 1,599 ms |
| `neg_en_hello_dot` | "Hello Dot." | なし | 1,090 ms |
| `neg_en_time` | "What time is it?" | なし | 1,076 ms |

時間はエンジン初期化を含む WAV デバッグの値であり、常時待ち受けの定常遅延ではない。

### サービスと UI

- フォアグラウンドサービス、マイク使用中の通知、開始・停止はエミュレータで確認した。
- ステータス表示の重複を修正し、`停止中` / `停止しました。`、`待機中` / `(マイク使用中)` の
  表示になることを確認した。
- **実マイク、物理 Pixel、画面 OFF、ロック、電池消費、着信、省電力、再起動後の挙動は未検証**。
- エミュレータに Dots / Muse が無いため、Android での対象アプリ起動・音声開始は未検証。
  現行の Android アダプタは launch-only と通知フォールバックのみ。

## ライセンス確認

- Whisper: MIT（`licenses/whisper-MIT.txt`）
- sherpa-onnx: Apache-2.0（`licenses/sherpa-onnx-Apache-2.0.txt`）
- ONNX Runtime: MIT（`licenses/onnxruntime-MIT.txt`）
- NAudio: MIT（`licenses/NAudio-MIT.txt`）
- .NET runtime: MIT（`licenses/dotnet-runtime-MIT.txt`）

第三者の表記は [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) にまとめる。
Android の APK と Windows の配布物を作る前に、実際に同梱される依存の一覧とライセンスを
再確認する。
