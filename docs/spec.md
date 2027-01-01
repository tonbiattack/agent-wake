# agent-wake — 製品・技術仕様 v0.3 (Draft)

> 2026-12-31: Windows 実装と Android プロトタイプを反映。Windows の実マイクと Android の
> 画面 OFF・ロック・電池消費・再起動後の検証は未完了であり、成功したとは扱わない。
> 検証済みの範囲は
> [検証記録](verification.md) にまとめる。
> P0 調査（Issue #1）の結果は
> [P0 実現性調査](research/p0-feasibility.md) と
> [ADR-0001](adr/0001-windows-wake-and-agent-adapters.md) を参照。

## 1. 目的

「ハロードット」「ハローミューズ」のような任意の呼びかけで、指定した AI エージェントを開き、その場で音声入力または音声会話を始められる、ローカルファーストの汎用ランチャーを作る。サービスごとに音声起動機能を実装する必要をなくし、複数の AI を日常的に使い分けられるようにする。

対象は Windows 11 と Android。最初に Windows MVP を検証し、Android は実機での制約検証後に着手する。公式の各サービスとは独立した非公式 OSS とする。

## 2. ユーザーストーリー

- PC を操作せず「ハロードット」と話し、Dots を開いて依頼を音声入力したい。
- 「ハローミューズ」と呼べば Muse に切り替わり、音声入力を開始したい。
- 自分の好きなフレーズとアプリ／URL を追加し、DSH など他のツールにも使いたい。
- 音声の常時送信・録音保存を避け、いつでも待ち受けを停止したい。

## 3. スコープ

| 機能 | Windows MVP | 次段階 / Android |
|---|---|---|
| 日本語・英語の呼びかけ（まず 2 種類） | 必須（検出方式を検証） | 任意フレーズ登録・モデル追加 |
| 複数の起動先の振り分け | 必須 | 必須 |
| URL / 登録済みアプリの起動・既存画面へのフォーカス | 必須 | Android の Intent 等で実現可能な範囲 |
| 起動先の音声入力開始 | Dots/Muse 各々で実機検証、可能な方式を実装 | 実機・公式仕様に応じて対応 |
| 常駐、開始／停止、使用マイクの選択 | 必須 | 通知付きフォアグラウンドサービス等 |
| ロック画面・画面 OFF | 対象外 | 調査対象、解除や認証回避はしない |
| 自動送信、会話内容の保存、AI API の代替実装 | 対象外 | 初期リリース対象外 |

**起動のみ**と**音声開始まで成功**は別の対応レベルとして明示する。通常の ChatGPT 音声モードを開いても Dots の起動成功とはみなさない。

## 4. 体験・状態遷移

```mermaid
flowchart TD
    A[ローカルで呼びかけ待ち受け] --> B{登録フレーズを検出}
    B -->|Dots| C[Dotsを起動・フォーカス]
    B -->|Muse| D[Museを起動・フォーカス]
    B -->|その他| E[登録先を起動]
    C --> F[マイクを解放・対象画面を確認]
    D --> F
    E --> F
    F --> G{音声開始を検証済みか}
    G -->|Yes| H[音声入力・音声会話を開始]
    G -->|No| I[起動のみ・案内表示]
    H --> J[終了検知または手動再開]
    I --> J
    J --> A
```

- 起動前に検出音を鳴らす（任意）。連続検出の抑制、起動タイムアウト、曖昧な検出時の不実行を備える。
- アプリ起動中・音声入力中は待ち受けを停止し、対象のマイク使用を妨げない。終了が検証できない場合は手動再開。
- フレーズを言い終わった後の発話を取りこぼさないよう、準備完了を明示する。常時録音バッファの保存は行わない。
- ユーザーの操作より優先して勝手に認証・送信しない。ログインが必要なら案内して停止する。

## 5. 設定

設定は JSON（`config.json`、version 1）として保存する。以下は代表的な項目を示す例であり、
Windows と Android で対象アプリの値と既定値は異なる。とくに Android の対象アプリは
AUMID ではなくパッケージ名／Intent で扱い、`voice.mode` の既定は `launch_only` である。

```json
{
  "version": 1,
  "listening": {
    "enabled": true,
    "device": "default",
    "cooldownMs": 3000,
    "confidenceThreshold": 0.65,
    "ambiguityMargin": 0.1,
    "feedbackSound": true
  },
  "microphone": {
    "frameMs": 20,
    "rmsThreshold": 0.01,
    "speechStartFrames": 3,
    "silenceMs": 300,
    "preRollMs": 200,
    "minSpeechMs": 200,
    "maxSpeechMs": 8000,
    "trailingSilenceMs": 300,
    "releaseDelayMs": 250
  },
  "routes": [
    {
      "id": "dots",
      "culture": "ja-JP",
      "phrases": [
        { "text": "ハロードット", "culture": "ja-JP" },
        { "text": "Hey Dot", "culture": "en-US" }
      ],
      "target": {
        "type": "app",
        "value": "OpenAI.Codex_2p2nqsd0c76g0!App"
      },
      "voice": { "mode": "auto" }
    }
  ],
  "behavior": {
    "startListeningOnStartup": true,
    "launchTimeoutSeconds": 15,
    "dotTimeoutSeconds": 10,
    "dotPollMilliseconds": 250
  }
}
```

- `listening.confidenceThreshold` の既定は Windows の WSR で 0、Android の Whisper で 0.65。
  エンジンごとに意味が異なるため、同じ値が同じ精度を意味するわけではない。
- target: url / app。Windows の app は登録済み AUMID または実行ファイル、Android は
  パッケージ名または URL。任意のシェル文字列実行は対象外。
- `voice.mode`: auto / dictation / conversation / launch_only。auto は検証済みアダプタのみを
  使用し、なければ launch_only に降格する。Windows の Dots では `dictation` / `conversation`
  を実装済みだが、Android は launch_only のみ。
- フレーズの重複、無効な URL、未登録の実行先などは保存時に検証する。設定値の範囲は
  Windows の `ConfigValidator` と Android の `Config.kt` で制限する。
- 既定の設定ファイルは Windows が `%LOCALAPPDATA%\agent-wake\config.json`、Android が
  アプリの `files/config.json`。

## 6. 音声検出・アーキテクチャ

```text
MicrophoneSource -> WakeDetector -> RouteResolver -> LaunchAdapter
                         |                              |
                         +---------- StateMachine ------+
                                         |
                                   VoiceAdapter / UI
```

| コンポーネント | 責務 |
|---|---|
| MicrophoneSource | 選択したマイクから PCM 取得、切断・復旧、排他処理 |
| WakeDetector | 音声フレーズ検出とスコア通知。録音保存なし |
| RouteResolver | フレーズと起動先の一致判定・重複防止 |
| LaunchAdapter | OS ごとの起動・フォーカス・タイムアウト |
| VoiceAdapter | 対象固有の音声入力／会話開始、成功判定とフォールバック |
| StateMachine | listening / launching / dictating / paused / error、マイクの引き渡し |
| Settings/UI | フレーズ・起動先・マイク・感度設定、稼働状態、停止 |

### エンジン選定（P0 の結果と実装）

P0 では、Windows 11 実機で合成音声 54 本（対象 40、否定 14）を使い、次の候補を比較した。
詳細な数値・ライセンス・再現方法は [P0 実現性調査](research/p0-feasibility.md) にある。

- **採用: Windows Speech Recognizer（WSR）のクローズド文法**。Windows の `ja-JP` 音声認識
  コンポーネントを `System.Speech.Recognition.SpeechRecognitionEngine` から使う。対象 2 語だけの
  文法では、信頼度しきい値 0 のとき「ハロードット」18/20、「ハローミューズ」20/20、否定音声の
  誤起動 0/14 だった。しきい値を上げると想起率が下がるため、実装の既定値は 0 だが、実マイク精度・
  生活音の誤起動・実マイクの p95 は未検証のまま残る。P0 の非マイク実時間ストリームでは
  38/40 正解、p95 0.648 秒だった。音声認識モデルは同梱せず、OS の言語
  コンポーネントを利用する。
- **保留: sherpa-onnx の VAD + 短文 ASR / KWS**。日本語の既定 KWS モデルはなく、
  ReazonSpeech ja（Apache-2.0）と Moonshine Tiny EN（MIT）を直接デコードで評価した。
  ReazonSpeech ja は合成音声で最大 14/20、Moonshine EN は「Hey Dot」20/20・
  「Hey Muse」13/20 で、今回の条件では目標に届かなかった。Android や、より良いモデルが
  利用できる場合の代替として保持する。Moonshine の非英語モデルは非商用ライセンスなので
  採用対象にしない。
- **保留: Porcupine**。日本語のカスタムキーワードに対応するが、AccessKey・料金・再配布条件の
  確認と実機評価がまだである。WSR が実マイクで目標を満たさない場合の次候補とする。
- **不採用（現時点）: openWakeWord**。既存の学習済みモデルは英語中心で、日本語の任意
  フレーズには学習が必要になる。MVP の前提にはしない。
- **Android の実装: Whisper tiny multilingual + sherpa-onnx**。Kotlin / AudioRecord の
  16 kHz モノラル入力とエネルギー VAD で発話を切り出し、Whisper を CPU 2 スレッドで
  デコードする。正規化とレーベンシュタイン類似度でフレーズを照合し、既定の類似度の
  しきい値は 0.65。ReazonSpeech ja、Vosk、Moonshine Tiny JA、日本語 KWS との比較と
  ライセンス判断は [ADR-0002](adr/0002-android-wake-engine.md) に記録した。実機の
  実マイク入力での起動は確認したが、複数回の精度・電池・画面 OFF は未検証。
- コードと同梱モデルのライセンスを別々に確認し、無料・オフライン動作・再配布可能性を重視する。
  モデルの学習・配布を MVP の前提にしない。P0 ではモデルの重みをリポジトリに含めていない。
  現在は Android のビルド時に Whisper モデルを取得し、APK に同梱する。

Windows は C# / .NET 10（Windows Desktop）で実装する（[ADR-0001](adr/0001-windows-wake-and-agent-adapters.md)）。
`System.Speech` と UI Automation を同じプロセスから扱えるためで、P0 の PowerShell スクリプトは
評価用であり製品実装ではない。Windows の実装は `src/AgentWake.*` にあり、UI は WinForms の
トレイアプリ、検証用 CLI、Core ライブラリに分かれる。配布は win-x64 の自己完結パッケージを
基本とし、コード署名は未実施。Android は Kotlin / AudioRecord と sherpa-onnx のネイティブ
推論ランタイムを使い、実装は `android/` にある。プラットフォーム共通の設定形式・状態契約を
優先し、同一実装言語は必須にしない。

## 7. 対象サービス統合

- Dots: Windows は ChatGPT desktop（パッケージアプリ）を起動し、UI Automation でサイドバーの
  dot を選んで Dots 画面の「音声入力」または「通話を開始」を操作する。実装は `TargetActivator` にあり、
  合成 WAV の CLI で既存ウィンドウの音声入力開始を確認した。冷起動から音声開始までの通し操作は
  未検証である。公式ディープリンク `codex://dots` は既存ウィンドウを Dots に遷移させなかったため、
  依存しない。Web 版 `https://chatgpt.com/dots` は未検証で、起動用のフォールバックとして扱う。
  Android は起動のみで、Dots 画面への遷移と音声開始は未実装・未検証（OPPO Reno7 A で実マイクによる起動は確認）。
- Muse: Windows はアプリを起動・フォーカスするが、音声開始は自動化しない（launch-only）。
  WebView2 の画面が UI Automation に露出せず、初回の音声利用同意も必要だった。Android も
  同様に launch-only。公式 API・UIA・同意済みの自動化経路が確認できた場合に限り、別 ADR で
  音声開始を追加する。`https://muse.ai/` は Web 版の起動先候補だが、音声機能は未検証。
- 起動方式の優先順は公式 URL / Deep Link / ショートカット、OS 標準のアプリ起動、
  ユーザーが有効にした画面操作の順。画面操作は対象ウィンドウとコントロールが確認できる
  場合のみ。座標固定や非公開 API に依存しない。P0 では Dots の Web 音声操作が未検証のため、
  検証済みのアプリ経路を優先する。
- ネイティブの音声モードが提供されない場合、ローカル音声文字起こしで対象の入力欄にテキストを入力する方式を別途検討する。入力確定と送信は別扱いで、送信はユーザー操作とする。
- 音声開始やアプリ終了を判定できない場合は、対応なし・起動のみ・手動再開等を UI で説明する。
- アプリ更新で動作が変わるため、検証 OS・アプリバージョン・対応レベルを互換表に記録する。
  最新の結果は [docs/compatibility.md](compatibility.md)。

## 8. Windows / Android 固有要件

### Windows 11
- 通常ユーザー権限で常駐トレイ・明示的な停止を提供。ログオン時の自動起動はオプトイン。
- Windows のマイク権限、無効デバイス、スリープ復帰、USB/Bluetooth マイク切替を取り扱う。
- 実行ファイル / URL 起動は OS の API を利用し、未許可のコマンドや管理者権限要求を行わない。
- 二重起動を防止。Windows 上での実測なしに配布可能と断定しない。

### Android
- ユーザーが画面上で開始したマイク用フォアグラウンドサービスと永続通知を基本案とする。マイク権限・サービス種別・背景からの Activity 起動制限を確認する。
- 現行実装は Kotlin / AudioRecord、エネルギー VAD、Whisper tiny multilingual（sherpa-onnx）、
  ローカル推論、launch-only の対象アプリ起動、通知フォールバックを持つ。フォアグラウンド
  サービス、開始・停止、マイク使用中の通知はエミュレータで確認した。
- Android 14 以降は `BOOT_COMPLETED` からマイク用フォアグラウンドサービスを開始できない。
  起動後の自動待機は OS が許可する場合のみ試み、許可されない場合は「待機の開始が必要です」
  通知を表示してユーザーのタップで開始する。エミュレータ API 36 で確認済み。
- OPPO Reno7 A（Android 12）で Dots（`com.openai.chatgpt`）と Muse（`com.facebook.aura`）の
  実マイク入力による起動（L1）は確認した。Dots 画面への遷移と音声開始は未実装・未検証。
- 起動が OS から制限される状況では通知からの遷移にフォールバックし、ロック解除を要求する場合はユーザーが行う。
- Android バージョン、端末、省電力設定、通話・画面 OFF 時の挙動を比較する。
- Pixel 系の実機で動作検証後に対応 OS バージョン・電池消費・配布方式を決定する。
  OPPO Reno7 A で実マイクによる起動は確認したが、画面 OFF・ロック・電池消費・再起動後の
  挙動は未検証である。Android 14 以降の再起動後の通知フォールバックはエミュレータ API 36
  で確認した。

## 9. プライバシー / セキュリティ

- ウェイクワード検出はローカル処理。待ち受け音声の録音保存・外部送信・テレメトリは既定で行わない。
- 検出後、対象アプリへの音声引き渡しはそのアプリの通常の権限とデータ処理に従う（agent-wake がクラウドアプリの音声処理を保証するものではない）。
- 常時マイク利用を可視化。待ち受け停止、権限拒否時の安全な停止、誤作動時の停止を保証する。
- 設定例・ログ・Issue に認証情報、個別アカウント ID、個人の会話内容を載せない。API キーを採用する場合は OS の安全な資格情報管理を使う。
- OSS 公開前に依存ライブラリ・モデルの利用条件、第三者商標、配布ライセンスを確認する。

## 10. MVP 完了条件（目標値）

> P0（2026-12-30）では、合成音声条件で WSR が「ハロードット」18/20・
> 「ハローミューズ」20/20（信頼度しきい値 0、否定 0/14）を記録した。これは実マイク
> 条件の合格ではない。非マイクの実時間ストリームでは 38/40 正解・p95 0.648 秒
> だった。
>
> 2027-01-01 の実装時点では Windows 34/34・Android 11/11 のユニットテストが成功し、
> Windows の合成 WAV CLI で Dots の音声入力開始、Muse の起動を確認した。Android は
> エミュレータの WAV デバッグで日本語 2 フレーズを認識し、否定 WAV を拒否した。
> OPPO Reno7 A で Dots / Muse の実マイク起動（L1）を確認し、Android 14 以降の再起動後の
> 通知フォールバックをエミュレータ API 36 で確認した。
> **Windows の実マイク、生活音、実マイクの p95、Dots の冷起動、Android の複数回の実マイク計測・
> 画面 OFF・ロック・電池消費・音声開始は未検証**であり、以下の完了条件を
> 満たしたとはまだ言えない。

- Windows 11 実機で異なる 2 フレーズを認識し、Dots / Muse の正しい画面を開く。
- 片方ずつ静かな環境で 20 回呼びかけ、各 18 回以上正しく検出、相互誤起動 0 回を目標とする。生活音・無関係な会話を含む 1 時間の誤検出件数も記録する。
- フレーズ終了からルート確定まで p95 1.5 秒以内を目標とする。対象アプリ表示完了時間は別計測。CPU、RAM、電池消費は実測して採否を決める。
- 音声対応は各サービス別に検証結果を記録。少なくとも一方の音声入力開始を Windows MVP の目標とし、両方できなければ未達理由・手動フォールバックを明記し次の判断を行う。P0 の時点では Dots が音声入力（ディクテーション）と通話の開始まで到達し、Muse は launch-only である。
- マイク競合時、アプリ未起動・未ログイン、ネットワーク切断、誤検出、設定不備、停止と再開を確認する。
- シークレット、音声ファイル、個人情報を含まない状態で GitHub に実装、テスト、README、互換表を掲載する。

## 11. 開発順序

1. 技術スパイク：日本語ウェイクワード精度、ライセンス、Dots/Muse 音声開始可否、Android 制約を確認し Go/No-Go を判断。
2. Windows ローカル検出と設定ルーティング、マイク状態管理。
3. Windows の起動・音声統合（Dots / Muse）と互換表。
4. トレイ・設定 UI・自動起動オプションなど日常利用機能。
5. Windows 統合テスト・配布準備。
6. Android の技術スパイクの結果に基づいて Android MVP を実装。

## 12. 参考

- [検証記録（実装後に確認した範囲）](verification.md)
- [Windows 版のビルドと使い方](windows.md)
- [Android プロトタイプ](../android/README.md)
- [ADR-0002: Android のローカルウェイク検出方式](adr/0002-android-wake-engine.md)
- [P0 実現性調査（Issue #1 の結果と再現方法）](research/p0-feasibility.md)
- [ADR-0001: Windows のウェイク検出方式と Dots / Muse アダプタ](adr/0001-windows-wake-and-agent-adapters.md)
- [Dots / Muse 互換表](compatibility.md)
- [第三者ソフトウェアとモデル](../THIRD_PARTY_NOTICES.md)
- [Windows Speech Recognizer (System.Speech)](https://learn.microsoft.com/dotnet/api/system.speech.recognition.speechrecognitionengine)
- [OpenAI — Getting started with your dot](https://help.openai.com/en/articles/20001530-getting-started-with-your-dot)
- [Meta — Muse](https://ai.meta.com/muse/)
- [openWakeWord](https://github.com/dscripka/openWakeWord)
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)
- [Porcupine](https://github.com/Picovoice/porcupine)
- [GPTWake（Android の参考実装。対象は通常の ChatGPT）](https://github.com/suddenBook/GPTWake)
- [Android — Foreground service types](https://developer.android.com/develop/background-work/services/fgs/service-types)
- [Android — Background activity launch restrictions](https://developer.android.com/guide/components/activities/secure-bal)
