# windows-wake-probe

Issue #1 の再現用スクリプトと結果。**評価用の使い捨てコードであり、製品実装ではない。**
実マイクの評価ではない。Windows SAPI TTS の WAV を一括処理した結果と、同じ WAV を
実時間ペースで流したストリーム遅延の結果である。

詳細な結果と解釈は [docs/research/p0-feasibility.md](../../docs/research/p0-feasibility.md) を参照。

## ファイル

| ファイル | 内容 |
|---|---|
| `make_tts.ps1` | Windows SAPI TTS で 16 kHz mono の合成音声コーパスを作る。日本語 4 話者×5 速度、英語 1 話者×10 速度×2 音量、否定 20 本 |
| `sapi_ja_eval.ps1` | WSR (ja-JP) に 2 語のクローズド文法を読み込み、日本語 WAV 54 本を一括評価 |
| `wsr_realtime_eval.ps1` | WSR (ja-JP) に 2 語の文法を読み込み、日本語の対象 40 本を実時間ペースのストリームで評価し、フレーズ終了から認識イベントまでの p95 を測る（マイクなし） |
| `sherpa_sweep.py` | sherpa-onnx の ASR 候補を WAV で直接デコードし、フレーズ一致・誤起動・リソースを記録 |
| `requirements.txt` | `sherpa_sweep.py` の Python 依存 |
| `results/tts-manifest.json` | 合成音声の生成条件（WAV は含まない） |
| `results/sapi-ja/` | WSR の結果（summary、clips） |
| `results/wsr-realtime/` | WSR の非マイク実時間ストリーム評価の結果（summary、clips） |
| `results/sherpa-*.json` | sherpa-onnx の結果。`*.clips.csv` にクリップ単位の文字起こし |

`data/tts/` は WAV の生成先で `.gitignore` の対象。

## 実行

Windows 11 で、リポジトリのルートから実行する。WSR 評価には `ja-JP` の
音声認識コンポーネントと、音声合成に使う日本語音声が必要。

```powershell
pwsh experiments/windows-wake-probe/make_tts.ps1

# 既定の出力先 results/sapi-ja を上書きするので、再現時は -OutputDir で退避する
pwsh experiments/windows-wake-probe/sapi_ja_eval.ps1 `
  -OutputDir C:\temp\sapi-ja-repro

# 非マイクの実時間ストリーム評価。既定の出力先 results/wsr-realtime を上書きする
pwsh experiments/windows-wake-probe/wsr_realtime_eval.ps1 `
  -OutputDir C:\temp\wsr-realtime-repro
```

`results/tts-manifest.json` は生成したコーパスの条件を残したスナップショットで、
WAV は含まない。WAV も必要なので `make_tts.ps1` を実行して `data/tts/` に
作り直す。`sapi_ja_eval.ps1` の既定のマニフェストは `data/tts/manifest.json` である。

Python 側:

```powershell
uv venv .venv
uv pip install -r experiments/windows-wake-probe/requirements.txt
.venv\Scripts\python.exe experiments\windows-wake-probe\sherpa_sweep.py `
  --model reazonspeech-ja `
  --models-dir C:\models `
  --tts-dir experiments\windows-wake-probe\data\tts `
  --output C:\temp\reazonspeech-ja.json
```

ホットワードを有効にする場合は `--hotwords-score 10` を追加する。`--model` は
`reazonspeech-ja`、`reazonspeech-ja-en`、`moonshine-en`、`moonshine-ja` から選ぶ。

## モデルの取得元

以下は P0 でダウンロードしたモデル。リポジトリには含めていない。
`--models-dir` には、tar.bz2 を展開したディレクトリを置く。

| ディレクトリ | ライセンス | 取得元 |
|---|---|---|
| `sherpa-onnx-zipformer-ja-reazonspeech-2024-08-01` | Apache-2.0（ReazonSpeech k2 v2） | <https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-zipformer-ja-reazonspeech-2024-08-01.tar.bz2> |
| `sherpa-onnx-zipformer-ja-en-reazonspeech-2025-01-17` | 明示的ライセンス未確認（日本語版の親は Apache-2.0） | <https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-zipformer-ja-en-reazonspeech-2025-01-17.tar.bz2> |
| `sherpa-onnx-moonshine-tiny-en-quantized-2026-02-27` | MIT | <https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-moonshine-tiny-en-quantized-2026-02-27.tar.bz2> |
| `sherpa-onnx-moonshine-tiny-ja-quantized-2026-02-27` | Moonshine Community License（非商用） | <https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-moonshine-tiny-ja-quantized-2026-02-27.tar.bz2> |

各モデルのアーカイブに含まれる `LICENSE` を確認すること。特に Moonshine の
非英語モデルは非商用であり、この評価以外の用途で使用しない。ReazonSpeech ja-en は
P0 ではライセンスを確定できず、採用対象から外している。

## 結果

- WSR 一括（信頼度しきい値 0）: 「ハロードット」18/20、「ハローミューズ」20/20、否定音声の
  誤起動 0/14。詳細は `results/sapi-ja/`。
- WSR 非マイク実時間ストリーム: 対象 40 本中 38/40 正解、フレーズ終了から認識イベントまで
  p95 0.648 秒（末尾無音 1.0 秒付加、38 本すべてイベントはストリーム終了前）。詳細は
  `results/wsr-realtime/`。
- sherpa-onnx の各モデル: 一括デコードの結果を `results/sherpa-*.json` に保存した。

## 結果の限界

- 音声はすべて合成音声で、人間の声・アクセント・雑音・部屋の反響を含まない。
- WSR の文法は 2 語だけのクローズド文法であり、一般の音声認識精度ではない。
- `decode_seconds` / `elapsed_sec` は一括処理の時間で、フレーズ終了からの遅延ではない。
  `wsr_realtime_eval.ps1` の遅延はファイル入力を実時間ペースで流した非マイクの値で、
  実マイクの遅延やルート確定までの遅延ではない。
- RSS は評価プロセス全体の値で、常駐サービスや消費電力の測定ではない。
- 結果は Windows 11 Build 26300 時点の音声認識コンポーネントとモデルに依存する。
