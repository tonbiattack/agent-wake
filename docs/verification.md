# 検証記録

最終更新: 2027-01-01

この文書は、実装した内容をどの環境でどこまで確認したかを記録する。未実施の項目は
「未検証」と明記し、成功として扱わない。個人の会話、音声、認証情報は保存しない。

## 環境

- Windows 11 Pro Build 26300、.NET SDK 10.0.405
- Windows の音声認識: `MS-1041-80-DESK`（ja-JP）のみ。en-US は未導入
- Android: `emulator-5554`（AVD `muse36`、Android 16 / API 36、x86_64）
- 物理 Android 端末: OPPO Reno7 A（`A201OP`、Android 12 / API 31、ColorOS、ADB serial `a23fc5bc`）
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

結果: **11/11 成功**、arm64-v8a のデバッグ APK を生成（約 145 MB）。モデルと AAR は Git に含めず、
ビルド時に GitHub Releases から取得し、SHA-256 を検証する。モデルが無い状態で
`downloadWhisperModels` がダウンロード・展開することを確認した。

2027-01-01 に署名済みリリース APK 0.2.0（versionCode 2、arm64-v8a、98,803,221 bytes）を
ビルドした。`apksigner verify` は APK Signature Scheme v2 で成功し、署名証明書の SHA-256 は
`5fc9f8a978f0c7a6c9ee473b667b7ad2551483a765308b5aa424946f20304614`。物理端末への
リリース署名版のインストールは未検証。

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
- アプリを開いたときに設定どおり待機を自動開始する（`state=Listening`）ことを確認した。
- **画面 OFF、ロック、電池消費、着信、省電力は未検証**。
  物理端末（OPPO Reno7 A）での実マイク確認は下記「OPPO Reno7 A での確認」を参照。
- エミュレータに Dots / Muse が無いため、Android での対象アプリ起動・音声開始は未検証。
  現行の Android アダプタは launch-only と通知フォールバックのみ。

### 再起動後の待機開始（Android 16 エミュレータ）

- `adb reboot` 後、`BOOT_COMPLETED` の配信が約 2 分遅れて届いた。`BootReceiver` は
  `boot start deferred: microphone foreground service is not allowed from BOOT_COMPLETED on API 36`
  を記録し、マイク用フォアグラウンドサービスは開始しなかった。Android 14 以降では
  `BOOT_COMPLETED` から `foregroundServiceType="microphone"` を開始できないため、これは
  OS の制限に従った動作である。
- 代わりに通知 `Agent Wake — 待機の開始が必要です`（本文「端末の起動後は、この通知をタップして
  待機を開始してください。」）が投稿された。通知をタップすると `MainActivity` が前面に来て、
  `WakeService` が `state=Listening` で開始した。
- Android 12 の OPPO Reno7 A では、この再起動後のフォールバックを再検証していない。
  Android 14 以降の端末では、再起動後に通知から 1 回タップする必要がある。

### OPPO Reno7 A での確認

- 実機には Dots（`com.openai.chatgpt`）と Muse（`com.facebook.aura`、versionName
  21.0.0.28.138）がインストールされていた。Muse の Android パッケージはエミュレータで
  想定していた `com.facebook.muse` ではないため、`Config.kt` の既定値と
  `AndroidManifest.xml` の `<queries>` を `com.facebook.aura` に修正した。
- 修正版 APK（デバッグ）を実機へ `adb install -r` した。ユニットテストは現在 11/11 成功。
- `debug_route` デバッグフックで、Dots は `com.openai.chatgpt/.MainActivity` が前面に
  来ること、Muse は `com.facebook.aura` の起動に成功することを確認した（L1）。
- **実マイク入力（2026-12-31）**: 待機中に端末のマイクへ向けて発話し、Dots と Muse の
  実マイク起動を確認した。どちらも launch-only で、音声開始は対象画面で手動操作する。
  - Muse: 16:26 に「ハローミューズ」の発話で `com.facebook.aura` の起動を確認。
  - Dots: 22:41:47 の発話（durationMs=1340、speechMs=520）を Whisper が
    「ハロードと」と認識し、類似度 0.833 で `dots` に解決、22:41:48 に
    `com.openai.chatgpt/.MainActivity` が前面に来た。起動後は `Paused`
    （「Dots を開きました。音声操作はアプリ内で手動で行ってください。」）になった。
  - 22:41:13 の別の発話は「하로우도 또」と誤認識されてルートなしになった。
- **照合の修正**: 実機で Whisper が長音を母音かなで書き、末尾に促音が付く
  「ハロウドッドッ」のような表記を返すケースがあったため、`RecognitionText.comparisonKey`
  でカタカナをひらがなへ、長音 `ー` を `う` へ畳み込むようにした。`ハロウドッドッ` が
  `ハロードット` に一致する単体テストを追加し、`testDebugUnitTest` と `assembleDebug` が
  成功した。この修正は 22:26 にビルドした APK を実機へ入れ直して確認した。
- **未検証**: 画面 OFF・ロック中の待機継続、電池消費、着信、省電力。実機はロック画面のため
  `WakeService` の開始・停止を再試験できていない。ColorOS の `OplusHansManager` が
  バックグラウンドの agent-wake をフリーズしたログがあり、画面 OFF 後にサービスが消えた
  原因は切り分け中。旧実装では再起動後にアプリが自動起動せず、`WakeService` も動いて
  いなかった。その後 Android 14 以降向けに `BootReceiver` と通知フォールバックを追加したが、
  OPPO Reno7 A での再起動後の再検証は未実施。Android での Dots 画面への遷移と
  アプリ内音声開始は未実装。実マイクでの精度・遅延の複数回計測も未実施。
- デバッグ用の WAV はアプリの `files/` に置いた検証用ファイルで、リポジトリには含めない。

## ライセンス確認

- Whisper: MIT（`licenses/whisper-MIT.txt`）
- sherpa-onnx: Apache-2.0（`licenses/sherpa-onnx-Apache-2.0.txt`）
- ONNX Runtime: MIT（`licenses/onnxruntime-MIT.txt`）
- NAudio: MIT（`licenses/NAudio-MIT.txt`）
- .NET runtime: MIT（`licenses/dotnet-runtime-MIT.txt`）

第三者の表記は [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) にまとめる。
Android の APK と Windows の配布物を作る前に、実際に同梱される依存の一覧とライセンスを
再確認する。
