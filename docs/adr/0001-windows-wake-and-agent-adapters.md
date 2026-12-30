# ADR-0001: Windows のウェイク検出方式と Dots / Muse アダプタ

- 状態: Accepted（Windows 実装済み。実マイクと Dots 冷起動の実機検証は未完了）
- 日付: 2026-12-30（更新: 2026-12-31）
- 対象: Windows 11 MVP
- 関連: `docs/research/p0-feasibility.md`、`docs/verification.md`、`docs/compatibility.md`、Issue #1 / #2 / #3 / #7

## 背景

agent-wake は、ローカルで待ち受けた呼びかけから Dots / Muse を起動し、検証済みの
場合だけ音声入力を開始する。Windows MVP では次の 4 点を P0 で決める必要があった。

1. 日本語の短い呼びかけを、モデルの再配布を前提にせず Windows 上で検出できる方式
2. Dots / Muse の音声入力を、認証情報や送信操作を迂回せず開始できる方式
3. 未検証の起動先でも安全に使えるフォールバック
4. Windows の実装言語と配布方式

P0 では Windows 11（Build 26300）、ChatGPT desktop 26.1218.14179.0、Muse 7.19.0.0 を
使用した。音声検出の判定には音声合成（TTS）の WAV を使い、実マイク・生活音・
実マイクでのフレーズ終了からの実遅延は未計測である。補助として TTS を実時間ペースで
流した非マイクのストリーム評価も行った。

## 決定

### 1. Windows のウェイク検出は Windows Speech Recognizer のクローズド文法を第一候補とする

- Windows に導入済みの `ja-JP` 音声認識コンポーネントを `System.Speech.Recognition`
  （`SpeechRecognitionEngine`）から使い、設定されたフレーズだけで構成した
  `Grammar` で聞く。アプリに音声認識モデルは同梱しない。
- P0 の合成音声 54 本（対象 40、否定 14）では、信頼度しきい値 0 で
  「ハロードット」18/20、「ハローミューズ」20/20、相互誤起動 0、否定音声の誤起動 0
  だった。しきい値を 0.5 にすると 15/20・20/20、0.9 にすると 14/20・17/20 となり、
  想起率と否定側の余裕はトレードオフになる。実装の既定しきい値は 0 だが、実マイクの測定で
  決めるというゲートは残る。
- 対象 40 本を実時間ペースのストリームで評価すると 38/40 正解、フレーズ終了から
  認識イベントまで p95 0.648 秒だった（末尾無音 1.0 秒付加、マイク入力ではない）。
  この値は終端判定を含むが、起動・フォーカス・音声入力開始までの遅延ではない。
- 対象の呼びかけ以外をこの文法は認識対象にしない。これは誤起動を抑える一方、
  フレーズを増やしたときの混同率は未検証である。任意フレーズ追加は文法の再構築として
  実装できるが、多数フレーズでの品質確認は未実施である。
- 認識器は言語ごとに分ける。日本語は `ja-JP`、英語は `en-US` の認識器が必要である。
  P0 の環境には `ja-JP` の `MS-1041-80-DESK` だけがあり、英語は認識器の追加後に再検証する。
- 認識器が使えない、または言語が未インストールの場合は、該当ルートを黙って
  別エンジンに切り替えず、UI で理由を出す。その状態では起動のみ（launch-only）に
  フォールバックする。

### 2. Windows の実装言語は C# / .NET とする

- `System.Speech` と UI Automation（`System.Windows.Automation`）を同じプロセスから
  扱えるため、Windows の検証用 CLI と MVP は C#（.NET 10、Windows Desktop）で実装する。
  P0 の PowerShell スクリプトは評価用であり、製品実装ではない。
- マイク入力は NAudio、発話区切りはエネルギー VAD、設定 UI は WinForms のトレイアプリで実装した
  （2026-12-31）。詳細は [Windows 版のドキュメント](../windows.md) を参照。
- 配布は win-x64 の自己完結パッケージ（または単一ファイル）を GitHub Releases で配布し、
  ソースビルドも可能にする。Windows の音声認識コンポーネントは OS の機能として
  利用し、追加モデルはリポジトリにも配布物にも入れない。コード署名は未実施。

### 3. エージェントアダプタ

#### Dots

- Windows では、パッケージ起動された ChatGPT desktop の UI Automation を使う。
  サイドバーの dot 項目から対象の Dots 画面へ移動し、画面内の
  「通話を開始」または「音声入力」を、実行時に取得した UI 要素の矩形から操作する。
  固定座標は持たない。
- 実行前に、対象ウィンドウ・Dots 画面・操作対象のコントロール名と有効状態を確認する。
  見つからない、ログイン画面である、UI 名が変わった、などの場合は launch-only にする。
- 公式の `codex://` / App URI は登録されていたが、既存ウィンドウを別の会話から
  Dots に遷移させることを P0 では確認できなかった。ディープリンクだけに依存しない。
  ブラウザ版 `https://chatgpt.com/dots` の音声操作も P0 では未検証であり、検証されるまで
  起動用のフォールバックとして扱う。
- `voice.mode: auto` は「検証済みの音声入力（ディクテーション）」を優先し、
  利用できなければ launch-only にする。通話を始めるのは、設定で
  `voice.mode: conversation` を選んだときだけとする。通話は音声をその場で送るため、
  待ち受けからの既定動作にはしない。
- ディクテーション開始後は、送信操作を agent-wake が代行しない。入力内容の確認と
  送信はユーザーが行う。

#### Muse

- P0 では音声開始の自動化を採用しない。Muse の WebView2 コンテンツは UI Automation
  に表示されず、初回の音声利用同意も必要だった。これは「起動のみ」とし、音声開始は
  ユーザーが画面で行う。launch-only の対象として設定には残す。
- 将来、公式 API・利用可能な UI 要素・初回同意済みの明確な経路が確認できた場合に、
  別 ADR で音声開始対応を追加する。グローバルホットキーでクイックアクセスを開く操作は
  音声開始の証拠とはしない。

### 4. プライバシーとマイクの受け渡し

- 自前の待ち受けがコマンドを検出したら、検出器を止めてマイクを解放してから
  対象を起動・フォーカスする。対象の音声入力が始まったことを UI または
  対象固有のアダプタで確認する。
- 待ち受け音声の保存、常時クラウド送信、ログへの会話内容記録は行わない。
  対象アプリに渡った後の音声は、そのアプリの通常の権限とデータ処理に従う。
- 認証の迂回、自動ログイン、自動送信、管理者権限の要求はしない。
- 初回同意・マイク権限・ログインが必要な場合は、UI でユーザーに操作を促して停止する。

### 5. 未達時の代替

- WSR が実マイクで目標を満たさない、または実マイクの p95 が目標を超える場合は、
  Porcupine（日本語カスタムキーワード。AccessKey と料金・再配布条件の確認が必要）を
  次候補として評価する。
- sherpa-onnx の VAD + 短文 ASR は、今回の合成音声条件では目標想起率に届かなかった。
  ただしオープンモデルで再配布しやすいので、Android や、より良い日本語モデルが
  利用できる場合の代替として保持する。
- openWakeWord は日本語の既存モデルがなく、独自モデル学習を MVP の前提にしないため、
  現時点の採用対象から外す。

## 結果

- 日本語の Windows ウェイク検出は、WSR のクローズド文法で実装した。
  実装は 34/34 のユニットテストに成功し、合成 WAV の CLI で Dots の音声入力開始と
  Muse の起動を確認した。ただし実マイク精度、生活音の誤起動、実マイクの p95 は未計測であり、
  「実機で合格」とは呼ばない。P0 の非マイク実時間ストリームでは 38/40 正解、p95 0.648 秒だった。
- Dots は UIA アダプタを実装し、既存ウィンドウで音声入力開始を確認した。冷起動〜音声開始の
  通しは未検証。Muse は launch-only で、CLI から起動できることを確認した。
- Windows MVP は実装済みだが、リリース判定は **条件付き** のままである。実マイク検証と
  Dots の冷起動検証が残っており、Issue #7 の完了条件を満たすまで配布可能とは断定しない。

## 比較した代替案

| 案 | 採用しなかった理由 |
|---|---|
| openWakeWord | 既存の学習済みモデルは英語中心。日本語の任意フレーズには学習が必要で、MVP の前提にしない |
| Porcupine | 日本語のカスタムキーワードは候補。AccessKey、料金、再配布条件を確認しておらず、WSR より先に検証する根拠がない |
| sherpa-onnx KWS / VAD+ASR | 日本語 KWS の既定モデルがない。VAD+ASR の合成音声テストは目標に届かなかった。Android / 代替候補として保持 |
| Windows の通常音声認識をそのまま使う | 任意フレーズのコマンドとして閉じた文法にした方が、ルート判定と誤起動制御が明確になる |
| VoiceAttack をベースにする | Windows の音声認識を利用する既存製品だが、有償・クローズドで、状態管理とアダプタを内包する今回の構造には合わない。P0 では製品自体は未評価 |
| GPTWake を Windows に移植 | Android の常時待ち受けの参考になるが、Windows のアプリ起動・音声入力アダプタは別物。参考実装としてのみ利用 |

## 参考

- [Windows Speech Recognition (System.Speech)](https://learn.microsoft.com/dotnet/api/system.speech.recognition.speechrecognitionengine)
- [openWakeWord](https://github.com/dscripka/openWakeWord)
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)
- [Porcupine](https://github.com/Picovoice/porcupine)
- [VoiceAttack](https://www.voiceattack.com/)
- [GPTWake](https://github.com/suddenBook/GPTWake)
- [OpenDive](https://github.com/elreco/opendive)
- [OpenAI: Getting started with your dot](https://help.openai.com/en/articles/20001530-getting-started-with-your-dot)
- [Meta Muse](https://ai.meta.com/muse/)
