# ADR-0002: Android のローカルウェイク検出方式

- 状態: Accepted
- 日付: 2026-12-31
- 対象: Android 8.0 以上（minSdk 26）のプロトタイプ
- 関連: [仕様](../spec.md)、[ADR-0001](0001-windows-wake-and-agent-adapters.md)、[検証記録](../verification.md)、Issue #5 / #6 / #7

## 背景

Android では Windows の Windows Speech Recognizer を利用できない。待ち受けはローカルで完結させ、
常時クラウドへ音声を送らず、録音も保存しないことを前提に、日本語の短い呼びかけを認識する
軽量なエンジンを選ぶ必要があった。また、Dots / Muse の音声開始を自動化できるかは別問題であり、
検出方式の決定と混同しない。

P0 の Windows 結果は [ADR-0001](0001-windows-wake-and-agent-adapters.md) にある。Android では
次のモデルを合成音声と Android エミュレータの WAV 再生で比較した。WAV は 16 kHz / 16-bit / mono、
位置はリポジトリ外の一時ディレクトリである。

## 決定

1. **Kotlin + AudioRecord + エネルギー VAD** を使う。16 kHz / 16-bit / mono で取得し、無音区間を
   区切って発話単位の PCM を作る。Silero VAD は使わない。発話バッファは一時メモリのみに置き、
   既定で保存しない。
2. **sherpa-onnx 2.0.4 の OfflineRecognizer で Whisper tiny multilingual** を実行する。
   モデルは `tiny-encoder.int8.onnx`（12,937,772 bytes）、`tiny-decoder.int8.onnx`（89,855,401 bytes）、
   `tiny-tokens.txt`（816,730 bytes）で、言語は自動判定、タスクは `transcribe`、CPU 2 スレッド。
   モデルと AAR は Git に入れず、[build.gradle.kts](../../android/app/build.gradle.kts) の
   `downloadWhisperModels` / `downloadSherpaAar` が SHA-256 を検証して取得する。
3. **フレーズ照合は正規化 + レーベンシュタイン類似度**を使う。日本語・英語の空白や全角半角を
   正規化し、CJK を含む比較では空白を無視する。日本語はカタカナ→ひらがな、長音 `ー`→`う` の
   正規化も行い、Whisper の表記揺れ（例: 「ハロウドッドッ」）を吸収する。英語フレーズは最初の語が
   大きく異なる候補を除外し、"Hello, Muse." のような挨拶が "Hey Muse" に誤一致するのを抑える。
4. 既定の `confidenceThreshold` は **0.65**、`ambiguityMargin` は 0.10。`voice.mode` の既定は
   ルートごとに `launch_only` とし、音声開始アダプタはまだ実装しない。Dots の `auto` という
   設定例は P0 時点の設計であり、現行の Android は自動音声開始を確認していない。
5. **フォアグラウンドサービス**で待ち受けを維持し、マイク使用中を永続通知で表示する。
   ユーザーが UI から開始・停止し、権限拒否時は待ち受けを開始せず理由を表示する。
6. 対象アプリが音声入力を必要とする場合は、待ち受け側のマイクを停止・解放してから
   通知や Intent で対象アプリへ渡す。対象アプリのマイク使用を妨げることはしない。ただし
   対象アプリの音声開始コントロールを操作するアダプタは、この ADR では採用していない。

## 比較した候補

| 候補 | ライセンス | 結果 / 採用しなかった理由 |
|---|---|---|
| ReazonSpeech ja（sherpa-onnx） | Apache-2.0 | 合成音声の短い呼びかけで弱く、Android の WAV でも「っと」「ロ」「どう」のような途中結果になった。不採用 |
| Vosk small ja 0.22 | Apache-2.0 | 自由文では一部当たるが、文法制約では否定語から wake phrase を作りやすい。フレーズのトークン不足もあり、既定の日本語フレーズを安定して表せない。不採用 |
| Moonshine Tiny JA | Moonshine Community License（非商用条件あり） | 認識精度は比較的良好だったが、MIT の OSS と組み合わせて再配布する条件を満たさない。Android の開発用には一度使ったが、assets から削除した。不採用 |
| Whisper tiny multilingual + sherpa-onnx | MIT（Whisper）/ Apache-2.0（sherpa-onnx） | 採用。日本語・英語を同じモデルで扱え、再配布ライセンスも明確 |
| sherpa-onnx KWS（zh/en） | モデルによる | 日本語フレーズのトークンを持たず、日本語の KWS として使えなかった。不採用 |

P0 の合成音声による比較では、Whisper を同じ WAV 80 本（対象）で評価したとき、類似度 0.65 で
73/80、否定 1 件の誤一致、0.7 で 66/80、誤一致 0 件だった。この評価は VAD を含まない
オフライン文字起こしであり、実マイクの性能ではない。

## 検証（2027-01-01 時点）

- Android ユニットテスト: 11/11 成功（設定の検証、ルーター、VAD 判定、Whisper 用の既定値、
  再起動時の FGS 開始可否を含む）。
- エミュレータ（`emulator-5554`、AVD `muse36`、Android 16 / API 36）での WAV デバッグ:
  - `wake-dot.wav` → 「ハロードっと」 / route dots / 1,776 ms
  - `wake-muse.wav` → 「ハローミューズ」 / route muse / 1,043 ms
  - `neg-hello-dot.wav` → 「どうぞ」 / ルートなし / 988 ms
  - `neg_en_hello_muse` → "Hello, Muse." / ルートなし / 1,599 ms
  - `neg_en_hello_dot` → "Hello Dot." / ルートなし / 1,090 ms
  - `neg_en_time` → "What time is it?" / ルートなし / 1,076 ms
- 上記の時間はエンジン初期化を含む WAV デバッグの値であり、常時待ち受けの定常遅延ではない。
- エミュレータでフォアグラウンドサービス、マイク使用中の通知、開始・停止、タイトルバーの
  重複表示修正、アプリ起動時の自動待機開始を確認した。エミュレータには Dots / Muse が
  インストールされていない。
- Android 16 エミュレータで再起動すると、`BootReceiver` は
  `boot start deferred: microphone foreground service is not allowed from BOOT_COMPLETED on API 36`
  を記録し、マイク FGS を開始せず「待機の開始が必要です」通知を表示した。通知タップで
  `MainActivity` が開き、`WakeService` が `state=Listening` になった。
- OPPO Reno7 A（Android 12 / API 31、ColorOS）で、Dots（`com.openai.chatgpt`）と
  Muse（`com.facebook.aura`、versionName 21.0.0.28.138）の起動（L1）を確認した。
  Muse の Android パッケージは当初想定の `com.facebook.muse` ではなく `com.facebook.aura`
  だったため、既定値と `<queries>` を修正した。
- **実マイク入力での起動（2026-12-31）**: 待機中の実機に発話し、Muse は「ハローミューズ」で
  16:26 に起動、Dots は「ハロードット」で 22:41 に起動した。Dots の認識結果は「ハロードと」、
  類似度 0.833 で `dots` に解決され、`com.openai.chatgpt/.MainActivity` が前面に来た。
  どちらも launch-only で、音声開始は対象画面での手動操作のみ。複数回の精度・遅延・生活音での
  誤起動は未計測。
- 実機で Whisper が「ハロウドッドッ」のように長音を母音かなで書き、末尾に促音を付ける表記を
  返すケースがあったため、照合にカタカナ→ひらがな、長音 `ー`→`う` の正規化を追加した。
  これに伴い照合の単体テストを追加し、`testDebugUnitTest` と `assembleDebug` が成功した。
- arm64-v8a のデバッグ APK は約 145 MB、署名済みリリース APK は約 99 MB。モデルと AAR を
  同梱しているため、今後のサイズ削減は別途検討する。

## 未解決の制約

- 物理端末での電池消費、画面 OFF、ロック、着信、省電力設定、再起動後の挙動は未測定。
  OPPO Reno7 A で画面 OFF 後に `WakeService` が消えた事象の原因は未確定。旧実装では
  再起動後にアプリが自動起動せず `WakeService` も動いていなかった。Android 14 以降向けの
  通知フォールバックは追加済みだが、OPPO での再起動後の再検証は未実施。
- Dots / Muse の Android アプリ内の Dots 画面への遷移と音声開始は、実機でも未確認。
  現行実装は launch-only と通知フォールバックだけを行う。
- Whisper tiny の常時待ち受け負荷、VAD の誤分割、実際の生活音での誤起動は未測定。
- リリース配布前に、Whisper モデルの由来・ライセンス表示、sherpa-onnx と ONNX Runtime の
  NOTICE、Android ネイティブライブラリの同梱条件を確認する。

## 参考

- [Whisper](https://github.com/openai/whisper)（MIT）
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)（Apache-2.0）
- [sherpa-onnx releases](https://github.com/k2-fsa/sherpa-onnx/releases)
- [Android: Foreground service types](https://developer.android.com/develop/background-work/services/fgs/service-types)
- [Android: Background activity launch restrictions](https://developer.android.com/guide/components/activities/secure-bal)
