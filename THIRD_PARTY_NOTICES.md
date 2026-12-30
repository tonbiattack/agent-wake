# 第三者のソフトウェアとモデル

agent-wake は次のソフトウェアとモデルを利用または同梱する。ライセンス全文は
`licenses/` に置く。表記はリリース物を作るたびに、実際の同梱物と照合して更新する。

## Windows

| コンポーネント | 用途 | ライセンス | ライセンス全文 |
|---|---|---|---|
| NAudio | マイク入力（WaveInEvent） | MIT（Copyright 2008-2026 Mark Heath） | [NAudio-MIT.txt](licenses/NAudio-MIT.txt) |
| .NET runtime / Windows Desktop | 実行環境、WinForms、System.Speech | MIT（.NET Foundation and Contributors） | [dotnet-runtime-MIT.txt](licenses/dotnet-runtime-MIT.txt) |
| .NET third-party notices | .NET runtime に含まれる第三者コード | 各ライセンス | [dotnet-THIRD-PARTY-NOTICES.txt](licenses/dotnet-THIRD-PARTY-NOTICES.txt) |

Windows の音声認識は OS の Windows Speech Recognizer を利用する。agent-wake は
Windows の認識モデルを再配布しない。Windows の実機で別途取得した認識コンポーネントには
それぞれの提供元の条件が適用される。

## Android

| コンポーネント | 用途 | ライセンス | ライセンス全文 |
|---|---|---|---|
| sherpa-onnx 2.0.4 | オフライン音声認識と VAD インターフェース | Apache-2.0 | [sherpa-onnx-Apache-2.0.txt](licenses/sherpa-onnx-Apache-2.0.txt) |
| ONNX Runtime | sherpa-onnx の推論バックエンド（AAR に同梱） | MIT | [onnxruntime-MIT.txt](licenses/onnxruntime-MIT.txt) |
| Whisper tiny multilingual | 音声認識モデル（sherpa-onnx 形式） | MIT（Copyright (c) 2022 OpenAI） | [whisper-MIT.txt](licenses/whisper-MIT.txt) |
| Kotlin standard library | Kotlin ランタイム | Apache-2.0 | [kotlin-Apache-2.0.txt](licenses/kotlin-Apache-2.0.txt) |

Whisper モデルと sherpa-onnx の AAR はリポジトリに含めず、ビルド時に取得する。
Android の APK はモデルと AAR を同梱するため、ライセンスと著作権表示を APK の配布時に
併せて提供する必要がある。

## 採用したモデルの由来

- Whisper tiny multilingual: OpenAI Whisper (MIT) を sherpa-onnx プロジェクトが
  ONNX 形式へ変換したもの。取得元は sherpa-onnx の `asr-models` リリース。
- `tiny-encoder.int8.onnx` / `tiny-decoder.int8.onnx` / `tiny-tokens.txt` の SHA-256 は
  `android/app/build.gradle.kts` に記録している。

## 参考

- [NAudio](https://github.com/naudio/NAudio)
- [.NET](https://github.com/dotnet/runtime)
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)
- [ONNX Runtime](https://github.com/microsoft/onnxruntime)
- [Whisper](https://github.com/openai/whisper)
- [Kotlin](https://github.com/JetBrains/kotlin)
