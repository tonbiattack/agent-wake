# agent-wake — 製品・技術仕様 v0.2 (Draft)

> 2026-12-30: P0 調査（Issue #1）の結果を反映。評価は合成音声によるものが中心で、
> 実マイクの精度・遅延は Issue #2 で検証する（非マイクの実時間ストリームでは
> p95 0.648 秒を記録）。詳細は
> [P0 実現性調査](research/p0-feasibility.md) と
> [ADR-0001](adr/0001-windows-wake-and-agent-adapters.md)。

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

## 5. 設定例

以下は提案する YAML の例（実装前）。アプリ ID・ヘルスチェック・実行方法は実機調査で確定する。

```yaml
version: 1
listening:
  enabled: true
  device: default
  cooldown_ms: 3000
  feedback_sound: true
routes:
  - id: dots
    phrases: ["ハロードット", "Hey Dot"]
    target:
      type: app
      # Windows: ChatGPT desktop のパッケージアプリ ID。環境ごとに導入済みアプリから解決する。
      value: OpenAI.Codex_2p2nqsd0c76g0!App
    voice:
      # auto は検証済みの音声入力（ディクテーション）を優先し、なければ launch_only。
      # 通話は conversation を明示した場合だけ開始する。
      mode: auto
  - id: muse
    phrases: ["ハローミューズ", "Hey Muse"]
    target:
      type: app
      # Windows: Muse アプリ。P0 時点では音声開始を自動化しない。
      value: Facebook.Muse_8xx8rvfyw5nnt!App
    voice:
      mode: launch_only
```

- target: url / app（登録済み実行ファイル・アプリ識別子）。任意のシェル文字列実行は初期対象外。
  アプリ識別子は環境から解決し、見つからない場合は UI に理由を出す。
- voice.mode: auto / dictation / conversation / launch_only。auto は検証済みアダプタのみを使用し、
  なければ launch_only に降格。実行前後の状態確認が必須。
- フレーズの重複、無効な URL、未登録の実行先・モデルなどは保存時に検証する。しきい値は認識エンジンごとに設定する。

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

### エンジン選定（P0 の結果）

P0 では、Windows 11 実機で合成音声 54 本（対象 40、否定 14）を使い、次の 3 案を比較した。
詳細な数値・ライセンス・再現方法は [P0 実現性調査](research/p0-feasibility.md) にある。

- **採用: Windows Speech Recognizer（WSR）のクローズド文法**。Windows の `ja-JP` 音声認識
  コンポーネントを `System.Speech.Recognition.SpeechRecognitionEngine` から使う。対象 2 語だけの
  文法では、信頼度しきい値 0 のとき「ハロードット」18/20、「ハローミューズ」20/20、否定音声の
  誤起動 0/14 だった。しきい値を上げると想起率が下がるため、既定しきい値・実マイク精度・
  生活音の誤起動・実マイクの p95 は Issue #2 で決める。P0 の非マイク実時間ストリームでは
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
- 日本語 KWS が十分でない場合は VAD + ローカル短文 ASR と文字列照合を比較する。
  Whisper 等を常時回し続ける設計は、負荷を測定するまでは採用しない。
- コードと同梱モデルのライセンスを別々に確認し、無料・オフライン動作・再配布可能性を重視する。
  モデルの学習・配布を MVP の前提にしない。P0 ではモデルの重みをリポジトリに含めていない。

Windows は C# / .NET 10（Windows Desktop）で実装する（[ADR-0001](adr/0001-windows-wake-and-agent-adapters.md)）。
`System.Speech` と UI Automation を同じプロセスから扱えるためで、P0 の PowerShell スクリプトは
評価用であり製品実装ではない。配布は win-x64 の自己完結パッケージを基本とし、UI フレームワーク
と署名は後続で決める。Android は Kotlin / AudioRecord と対応するネイティブ推論ランタイムを候補とする。
プラットフォーム共通の設定形式・状態契約を優先し、同一実装言語は必須にしない。

## 7. 対象サービス統合

- Dots: Windows は ChatGPT desktop（パッケージアプリ）を起動し、UI Automation でサイドバーの
  dot を選んで Dots 画面の「音声入力」または「通話を開始」を操作する。P0 では既存ウィンドウで
  音声入力を開始できることを確認したが、冷起動から音声開始までの通し操作は Issue #3 で検証する。
  公式ディープリンク `codex://dots` は既存ウィンドウを Dots に遷移させなかったため、依存しない。
  Web 版 `https://chatgpt.com/dots` は未検証で、起動用のフォールバックとして扱う。Android は
  ChatGPT アプリ内の Dots 画面への遷移可否を調査（モバイル Web は前提にしない）。
- Muse: Windows は Muse アプリを起動するが、P0 では音声開始を自動化しない（launch-only）。
  WebView2 の画面が UI Automation に露出せず、初回の音声利用同意も必要だった。Android は
  Muse アプリ。公式 API・UIA・同意済みの自動化経路が確認できた場合に限り、別 ADR で音声開始を
  追加する。`https://muse.ai/` は Web 版の起動先候補だが、音声機能は未検証。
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
- 起動が OS から制限される状況では通知からの遷移にフォールバックし、ロック解除を要求する場合はユーザーが行う。
- Android バージョン、端末、省電力設定、通話・画面 OFF 時の挙動を比較する。
- Pixel 系の実機で動作検証後に対応 OS バージョン・電池消費・配布方式を決定する。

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
> だったが、実マイク・生活音・実マイクでの p95 は Issue #2、Dots の通し操作は
> Issue #3 で検証する。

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

- [P0 実現性調査（Issue #1 の結果と再現方法）](research/p0-feasibility.md)
- [ADR-0001: Windows のウェイク検出方式と Dots / Muse アダプタ](adr/0001-windows-wake-and-agent-adapters.md)
- [Dots / Muse 互換表](compatibility.md)
- [Windows Speech Recognizer (System.Speech)](https://learn.microsoft.com/dotnet/api/system.speech.recognition.speechrecognitionengine)
- [OpenAI — Getting started with your dot](https://help.openai.com/en/articles/20001530-getting-started-with-your-dot)
- [Meta — Muse](https://ai.meta.com/muse/)
- [openWakeWord](https://github.com/dscripka/openWakeWord)
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)
- [Porcupine](https://github.com/Picovoice/porcupine)
- [GPTWake（Android の参考実装。対象は通常の ChatGPT）](https://github.com/suddenBook/GPTWake)
- [Android — Foreground service types](https://developer.android.com/develop/background-work/services/fgs/service-types)
- [Android — Background activity launch restrictions](https://developer.android.com/guide/components/activities/secure-bal)
