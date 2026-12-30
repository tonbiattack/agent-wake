# P0 実現性調査: 日本語ウェイクワードと Dots / Muse 音声起動

- 調査日: 2026-12-30
- 対象: Issue #1
- 決定: [ADR-0001](../adr/0001-windows-wake-and-agent-adapters.md)
- アプリ互換表: [docs/compatibility.md](../compatibility.md)
- 評価コード: [experiments/windows-wake-probe/](../../experiments/windows-wake-probe/README.md)

## 結論（Go / No-Go）

**Windows MVP は条件付き Go。** 日本語のウェイク検出は Windows 標準の
Windows Speech Recognizer（以下 WSR）のクローズド文法を第一候補とする。
Dots は desktop アプリの UI Automation で dot を選び、通話または音声入力の
開始操作まで行えることを確認した（閉じた状態からの通しは未検証、条件 2）。
Muse は P0 では音声開始を自動化せず、launch-only とする。Android は今回判断しない。

条件は次のとおり。

1. WSR の精度評価は合成音声（TTS）によるオフライン評価であり、**実マイクの精度、
   既定しきい値、生活音での誤起動、実マイクでのフレーズ終了からルート確定までの
   p95 は未計測**。P0 では同じ TTS を実時間ペースで流した非マイクのストリーム評価で、
   フレーズ終了から認識イベントまで p95 0.648 秒（38/40 正解）を測ったが、これは
   マイク入力の遅延ではなく、ルート確定までの遅延でもない。Issue #2 で実マイク条件を
   測るまで、Windows のウェイク検出を「実機合格」とは呼ばない。
2. Dots は、アプリを閉じた状態から Dots を開いて音声開始する通し操作が未検証。
   Issue #3 で確認する。Dots の Web 版と Muse の Web 版も未検証。
3. 英語は `en-US` の音声認識コンポーネントが P0 環境になく、WSR では未評価。
   Moonshine Tiny EN は「Hey Muse」が 13/20 で目標 18/20 に届かなかった。
4. WSR が上記のゲートを満たさない場合、Porcupine（AccessKey・料金・再配布条件の
   確認が必要）を次候補として評価する。

## 評価環境

| 項目 | 値 |
|---|---|
| OS | Windows 11 Pro Build 26300 |
| CPU / RAM | Intel Core Ultra 7 265 / 31.5 GB |
| PowerShell | 7.6.11 |
| Python | 3.13.14（評価用 venv） |
| sherpa-onnx | 2.0.4 |
| 音声認識コンポーネント | Windows Speech Recognizer 8.0 (ja-JP)、`MS-1041-80-DESK` のみ |
| ChatGPT desktop | 26.1218.14179.0（MSIX `OpenAI.Codex`） |
| Muse | 7.19.0.0（MSIX `Facebook.Muse`）、WebView2 159.0.4402.78 |
| 音声 | Windows SAPI TTS。マイクは音声検出に使用していない |

WSR の結果は、この環境に `ja-JP` の音声認識コンポーネントが入っている場合の値である。
`en-US` の認識器は存在しなかった。Windows では音声認識の言語コンポーネントを
OS の機能として追加する必要があり、アプリにモデルを同梱する設計ではない。

## 評価方法

### 合成音声コーパス

`experiments/windows-wake-probe/make_tts.ps1` で、Windows の音声合成から
16 kHz・16 bit・mono の WAV を作る。内容はすべて合成音声であり、人間の音声ではない。

| 言語 | フレーズ | 試行 | 作り方 |
|---|---|---:|---|
| 日本語 | ハロードット、ハローミューズ | 各 20 | 4 話者（Haruka Desktop / Ayumi / Ichiro / Sayaka）× 速さ 5 段階（-2..2） |
| 英語 | Hey Dot、Hey Muse | 各 20 | Zira × 速さ 10 段階（-4..5）× 音量 2 段階（85, 100） |
| 否定 | 日本語 14、英語 6 | 20 | 近い言い方・無関係な文（例: 「こんにちは、ドット」「ハローワールド」「Hello Dot」） |

生成時のマニフェストは [results/tts-manifest.json](../../experiments/windows-wake-probe/results/tts-manifest.json)。
音声ファイル自体はリポジトリに含めない（生成可能）。ファイルパスは含まない。

### WSR の評価

一括評価の `sapi_ja_eval.ps1` は、`ja-JP` の `SpeechRecognitionEngine` に
「ハロードット」「ハローミューズ」の 2 語だけの `Choices` 文法を読み込ませ、
日本語の WAV 54 本（対象 40、否定 14）を順に `Recognize()` する。実マイクも
リアルタイム入力を伴う認識も使わない。信頼度しきい値を 0 から 0.95 まで変えて、
対象ごとの正答・誤ルート・否定音声の誤起動を数える。

実時間ストリームの `wsr_realtime_eval.ps1` は、同じ 2 語文法と対象 40 本を使い、
16 kHz の PCM をリアルタイムのペースで `RecognizeAsync` に供給する。マイク・
スピーカーは使わない。各クリップの末尾に 1.0 秒の無音を付加し、最後に -40 dBFS を
超えた 20 ms フレームの終端を発話終了、そこから `SpeechRecognized` イベントまでの
時間を測った。38/40 が正解（取りこぼしは一括評価と同じ Sayaka の +1/+2）で、
正解 38 本の p95 は 0.648 秒（最小 0.518、中央値 0.588、最大 0.648）だった。
38 本すべてでイベントはストリーム終了前に発生した。この値は WSR の終端判定を
含むが、マイク入力の遅延ではなく、フレーズ終了からルート確定までの遅延でもない。

### sherpa-onnx の比較

`sherpa_sweep.py` は WAV をファイルから読み、`OfflineRecognizer` でデコードする。
VAD もストリーミングの端点検出も使わない。正規化（NFKC、小文字化、カタカナ→ひらがな、
記号と空白の除去）した正規フレーズが文字起こしに含まれるかを正解条件とする。
否定音声でフレーズが含まれたら誤起動、対象音声で別フレーズだけなら誤ルートと数える。
日本語 ReazonSpeech では、ホットワード再スコアも別途評価した。

**sherpa-onnx の比較はオフラインの一括デコード評価である。** 得られた `decode_seconds` や
`elapsed_sec` は音声ファイル処理時間であり、フレーズ終了からルート確定までの
待ち時間ではない。WSR の一括評価 `Recognize()` も WAV をリアルタイムより速く
処理する。実時間ストリームの WSR 評価は `wsr_realtime_eval.ps1` を別に使う。

## 結果: 音声認識エンジン

### 1. Windows Speech Recognizer（ja-JP、2 語のクローズド文法）

| 信頼度しきい値 | ハロードット | ハローミューズ | 相互誤ルート | 否定音声の誤起動 |
|---:|---:|---:|---:|---:|
| 0 | **18/20** | **20/20** | 0 | 0/14 |
| 0.5 | 15/20 | 20/20 | 0 | 0/14 |
| 0.7〜0.85 | 15/20 | 19/20 | 0 | 0/14 |
| 0.9 | 14/20 | 17/20 | 0 | 0/14 |
| 0.95 | 12/20 | 13/20 | 0 | 0/14 |

- しきい値 0 で目標（各 18/20 以上）を満たした。ただし `ハロードット` の
  18/20 には、Sayaka の速さ -2/-1/0 の低信頼度応答（0.388 / 0.476 / 0.433）が
  含まれる。しきい値を 0.5 に上げると 15/20 に下がる。
- 取りこぼしの 2 件は、Sayaka の速さ +1/+2 で結果が空（null）になったもの。
- 否定音声 14 本は、どのしきい値でも誤起動 0。ただし WSR の文法には
  「ハロードット」「ハローミューズ」しか入っていないため、否定側のテストは
  近い表現に対する耐性を見ているにすぎない。長い生活音・無関係な会話での誤起動は未計測。
- 文法の読み込みは 0.029 秒。54 本の一括処理は 0.231 秒、プロセス全体の RSS は
  102.9 MB、CPU 時間 0.312 秒だった。**これは PowerShell プロセス全体の値であり、
  認識器を常駐させたサービスの消費電力・CPU・メモリではない。**
- 詳細: [summary.json](../../experiments/windows-wake-probe/results/sapi-ja/summary.json)、
  [clips.csv](../../experiments/windows-wake-probe/results/sapi-ja/clips.csv)
- 実時間ストリーム（非マイク）: 38/40 正解、p95 0.648 秒、中央値 0.588 秒。
  詳細: [wsr-realtime/summary.json](../../experiments/windows-wake-probe/results/wsr-realtime/summary.json)、
  [clips.csv](../../experiments/windows-wake-probe/results/wsr-realtime/clips.csv)
- 実時間ストリーム評価ではレイテンシのみを測り、CPU/RAM と否定音声の誤起動は測っていない。

### 2. sherpa-onnx（ファイルの一括デコード）

| モデル | ライセンス | 日本語 ハロードット | 日本語 ハローミューズ | 英語 Hey Dot | 英語 Hey Muse | 否定音声の誤起動 |
|---|---|---:|---:|---:|---:|---:|
| ReazonSpeech ja（int8、ホットワードなし） | Apache-2.0 | 1/20 | 0/20 | — | — | 0/14 |
| ReazonSpeech ja（+ホットワード score 10） | Apache-2.0 | 10/20 | 14/20 | — | — | 0/14 |
| Moonshine Tiny EN（quantized） | MIT | — | — | 20/20 | 13/20 | 0/6 |
| Moonshine Tiny JA（quantized） | Moonshine Community License（非商用） | 11/20 | 9/20 | — | — | 0/14 |
| ReazonSpeech ja-en（int8） | 明示的ライセンス未確認 | 1/20 | 1/20 | 1/20 | 0/20 | 0/20 |

ホットワードのスコア別結果（ReazonSpeech ja、54 本）:

| スコア | なし | 3 | 5 | 7 | 10 |
|---|---:|---:|---:|---:|---:|
| ハロードット | 1/20 | 6/20 | 7/20 | 7/20 | 10/20 |
| ハローミューズ | 0/20 | 7/20 | 10/20 | 13/20 | 14/20 |

リソースと処理時間（一括処理、8 スレッド、ASR のみ）:

| モデル | 読み込み | 読み込み後 RSS | ピーク RSS | デコード時間の p95 |
|---|---:|---:|---:|---:|
| ReazonSpeech ja | 1.490 秒 | 301.6 MB | 339.8 MB | 0.0687 秒 |
| Moonshine Tiny EN | 0.402 秒 | 148.3 MB | 154.6 MB | 0.0205 秒 |
| Moonshine Tiny JA | 0.493 秒 | 177.4 MB | 183.4 MB | 0.0384 秒 |
| ReazonSpeech ja-en | 1.217 秒 | 199.1 MB | 238.1 MB | 0.0427 秒 |

- ReazonSpeech の日本語単一言語モデルは、合成音声では「ハロー」などの先頭が
  落ちやすく、ホットワードを上げても 14/20 に届かなかった。否定側の誤起動は
  0 だったが、対象の想起率が目標に足りない。
- Moonshine Tiny EN は「Hey Dot」は 20/20 だが、「Hey Muse」が 13/20。
  MIT で再配布しやすいが、日本語なし・英語の片方も目標未達なので、現時点の
  Windows の第一エンジンにはしない。
- Moonshine Tiny JA は非商用ライセンスであり、採用対象にしない。
  ReazonSpeech ja-en は日本語の短いフレーズで弱く、明示的なライセンスも
  確認できなかったため採用しない。
- Apache-2.0 の NeMo Haas ja v1.5 も比較候補としてダウンロードしたが、
  sherpa-onnx 2.0.4（PyPI 最新）で `vocab_size` メタデータ不足および
  `Cast` ノードの `mode` 入力不足になり、デコードを評価できなかった。
- VAD + ASR は初期探索でも試したが、合成音声では VAD 以前に ASR が先頭語を
  落とす例が多く、最終評価は直接デコードに統一した。VAD を追加した場合の
  実マイクでの遅延・誤検出は未評価である。

個別結果: [sherpa-reazonspeech-ja.json](../../experiments/windows-wake-probe/results/sherpa-reazonspeech-ja.json)、
[sherpa-reazonspeech-ja-hw10.json](../../experiments/windows-wake-probe/results/sherpa-reazonspeech-ja-hw10.json)、
[sherpa-moonshine-en.json](../../experiments/windows-wake-probe/results/sherpa-moonshine-en.json)、
[sherpa-moonshine-ja.json](../../experiments/windows-wake-probe/results/sherpa-moonshine-ja.json)、
[sherpa-reazonspeech-ja-en.json](../../experiments/windows-wake-probe/results/sherpa-reazonspeech-ja-en.json)
（ほかにスコア 3 / 5 / 7 の JSON がある）。

### 3. openWakeWord / Porcupine

- **openWakeWord**: Apache-2.0。既存の学習済みモデルは英語向けで、日本語の既存モデルは
  見つからなかった。任意フレーズには独自モデルの学習・検証が必要で、MVP の前提には
  しない。P0 で精度評価はしていない。
- **Porcupine**: Apache-2.0 の SDK で、日本語のカスタムキーワードに対応する。利用には
  Picovoice の AccessKey が必要で、料金・無料枠・モデルの再配布条件は P0 で確定できな
  かった。P0 では動作を評価していない。WSR が実マイクで不足した場合の次候補とする。
- **Windows Speech Recognizer**: OS の機能。モデルを同梱せず、Windows の言語
  コンポーネントを使う。日本語の短いフレーズで最も良い結果だった。VoiceAttack も
  Windows の音声認識を使う製品だが、P0 では VoiceAttack 自体は操作していない。

## 既存ツールの調査

| ツール | 確認した内容 | P0 での扱い |
|---|---|---|
| VoiceAttack | Windows の音声コマンド／マクロ製品。有償。Windows の音声認識を利用する | 製品自体は未評価。今回の WSR 検証は土台の認識エンジンの評価であり、VoiceAttack の評価ではない |
| GPTWake | Android 向けの常時ウェイクワードの参考実装。端末のオンデバイス認識で通常の ChatGPT 音声を開く。GPT-Live を対象にする。ライセンスはリポジトリの表示上 NOASSERTION だが、README は Apache-2.0 を挙げ、日本語 Moonshine は別ライセンス | Windows では再利用しない。Android 調査の参考にする |
| OpenDive | MIT。ChatGPT / Gemini Live / ローカルモデルを使って PC を音声・テキストで操作する。ウェイクワード検出そのものではない | 今回の音声起動ランチャーとは目的が違うため、採用検討の対象外。未テスト |
| Voice-Control | 同名の製品・プロジェクトが複数あり、依頼で指されたものを一意に特定できなかった | 比較表に確定した項目として載せない。対象が分かれば追加評価する |
| 通常の ChatGPT 音声 | Dots 専用ではなく、通常の ChatGPT の音声会話 | Dots の成功とみなさない。P0 の Dots 検証は Dots 画面で行った |

## Dots / Muse の統合

詳細は [docs/compatibility.md](../compatibility.md)。

- **Dots（desktop）**: UI Automation でサイドバーの dot を選び、Dots 画面の
  「通話を開始」または「音声入力」を操作できた。通話開始は約 497ms で通話 UI に
  切り替わり、音声入力は録音 UI に切り替わった。送信操作はしていない。
  ボタンは UIA の Invoke に非対応なので、実行時に取得した矩形をクリックする。
  公式ディープリンク `codex://dots` は既存ウィンドウを Dots に遷移させなかった。
  冷起動から Dots 画面へ移動する処理と、Web 版は未検証。
- **Muse（desktop）**: メイン画面の WebView2 コンテンツは UIA に露出せず、
  マイクボタンを取得できない。クイックアクセスの通話ボタンは取得できるが、
  押すと初回同意ダイアログが出て、「後で」では通話が始まらなかった。
  手動クリックでは、マイク許可の初回同意後に音声入力の録音 UI が開いた。
  P0 では音声開始を自動化しない。launch-only。
- プライバシー: 自前の待ち受けは検出時に停止し、マイクを対象アプリへ明け渡す。
  Dots の通話を開始したテストでは、Dots が通常の音声機能としてマイク音声を
  処理した可能性がある。会話内容は文書化していない。自動送信・認証迂回・
  常時録音の保存は行わない。

## ライセンスと配布

| 対象 | ライセンス / 条件 | 配布時の扱い |
|---|---|---|
| agent-wake のコード | MIT（[LICENSE](../../LICENSE)） | リポジトリと配布物に MIT を表示 |
| Windows Speech Recognizer | Windows の OS 機能。モデルは再配布しない | 利用者の Windows に認識コンポーネントが必要。未導入時は UI で案内 |
| sherpa-onnx ランタイム | Apache-2.0 | 採用する場合のみ NOTICE を確認 |
| ReazonSpeech k2 v2 (ja) | Apache-2.0 | 採用する場合のみモデル条件を表示 |
| ReazonSpeech ja-en | 日本語版の親は Apache-2.0 だが、bilingual export の明示的ライセンスは未確認 | 採用しない |
| Moonshine 英語モデル | MIT | 採用する場合のみ条件を表示 |
| Moonshine 非英語モデル | Moonshine Community License（非商用） | 商用・通常配布の採用対象にしない |
| openWakeWord | Apache-2.0 | 採用する場合のみ条件を確認 |
| Porcupine | SDK は Apache-2.0。AccessKey、料金、モデル再配布条件が別途必要 | 採用前に条件を確認 |
| GPTWake | リポジトリ表示は NOASSERTION。README は Apache-2.0 とモデル別条件を記載 | コードを流用しない。参考にする場合もモデルごとに再確認 |

モデルの重みは P0 のリポジトリにも成果物にも含めていない。P0 の結果には、
モデルのダウンロードとライセンス確認を利用者が別途行う前提のものがある。

## 再現方法

Windows 11 の `ja-JP` 音声認識コンポーネントがある環境で、リポジトリのルートから
実行する。

```powershell
# 1. 合成音声コーパスを作る（既定: experiments/windows-wake-probe/data/tts）
pwsh experiments/windows-wake-probe/make_tts.ps1

# 2. WSR の一括評価（出力先は既定で experiments/windows-wake-probe/results/sapi-ja）
pwsh experiments/windows-wake-probe/sapi_ja_eval.ps1

# 3. WSR の非マイク実時間ストリーム評価（出力先は既定で .../results/wsr-realtime）
pwsh experiments/windows-wake-probe/wsr_realtime_eval.ps1
```

WSR の一括評価は、WAV をリアルタイムより速く処理するため実マイクの遅延評価には
ならない。実時間ストリーム評価はファイル入力を実時間ペースで認識器に渡すが、
マイク・スピーカーは使わない。実マイクで Issue #2 の p95 を測る場合は、同じ文法を
`SetInputToDefaultAudioDevice()` と `RecognizeAsync` で動かす実装が別途必要である。

sherpa-onnx の評価は、モデルを sherpa-onnx のリリースから取得し、展開した
ディレクトリを指定する。

```powershell
uv venv .venv
uv pip install -r experiments/windows-wake-probe/requirements.txt
.venv\Scripts\python.exe experiments/windows-wake-probe/sherpa_sweep.py `
  --model reazonspeech-ja `
  --models-dir C:\path\to\models `
  --tts-dir experiments/windows-wake-probe/data/tts `
  --output C:\path\to\out.json
```

使用したモデルのディレクトリ名は、`sherpa_sweep.py` の `MODELS` にある。
`experiments/windows-wake-probe/README.md` に、モデルの取得元と各モデルの
ライセンス上の注意をまとめた。

## 未検証・残作業

- **Issue #2**: WSR を実マイク・実時間で動かし、2 フレーズ各 20 回、生活音での
  誤起動、実マイクでのフレーズ終了からルート確定までの p95、CPU/RAM を測る。
  P0 では非マイクの実時間ストリームで 38/40 正解・p95 0.648 秒を記録したが、
  これは実マイク条件の検証を置き換えない。しきい値、追加フレーズ、マイク切替、
  無音・騒音時の挙動を決める。言語コンポーネントが未導入の環境での UI も確認する。
- **Issue #3**: Dots を閉じた状態から開き、Dots 画面を確認して音声を開始する
  通しのアダプタを実装・検証する。UIA の変化、ログイン、複数 dot、英語 UI を確認する。
  Muse は launch-only のままにする。Dots / Muse の Web 版が使えるかも別途確認する。
- **Issue #4 / #7**: 設定 UI、トレイ、言語コンポーネントの案内、アプリ更新時の
  再検証。英語ルートは `en-US` 認識器を入れて再評価する。
- **未評価の既存手段**: VoiceAttack 本体、Porcupine、openWakeWord の日本語学習、
  Android 実機、VAD を含む音声検出の実マイク性能。

## 参照

- [Windows Speech Recognition (System.Speech)](https://learn.microsoft.com/dotnet/api/system.speech.recognition.speechrecognitionengine)
- [openWakeWord](https://github.com/dscripka/openWakeWord)
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)
- [Porcupine](https://github.com/Picovoice/porcupine)
- [VoiceAttack](https://www.voiceattack.com/)
- [GPTWake](https://github.com/suddenBook/GPTWake)
- [OpenDive](https://github.com/elreco/opendive)
- [OpenAI: Getting started with your dot](https://help.openai.com/en/articles/20001530-getting-started-with-your-dot)
- [Meta Muse](https://ai.meta.com/muse/)
