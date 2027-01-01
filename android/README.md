# Android アプリ（実験版）

Agent Wake の Android 実装（Kotlin / AudioRecord / sherpa-onnx + Whisper tiny multilingual）。
署名済みの実験版 APK を GitHub Releases で配布する。OPPO Reno7 A（Android 12）で Dots / Muse の
実マイク起動（L1）を確認した。Android 14 以降は再起動時にマイク用フォアグラウンドサービスを
自動開始できないため、通知から待機を開始する。画面 OFF・ロック・電池消費は未検証である。

## 必要なもの

- JDK 21
- Android SDK（compileSdk / targetSdk 36、minSdk 26）
- Android エミュレータまたは端末
- 初回ビルド時のネットワーク（モデルと sherpa-onnx AAR を取得する）

## ビルド

```powershell
cd android
.\gradlew.bat :app:testDebugUnitTest :app:assembleDebug
```

ビルドは次のアセットを GitHub Releases から取得し、SHA-256 を検証する。リポジトリには
含めない。

- `sherpa-onnx-2.0.4.aar`（`app/libs/`）
- `sherpa-onnx-whisper-tiny.tar.bz2` から展開する
  `tiny-encoder.int8.onnx`、`tiny-decoder.int8.onnx`、`tiny-tokens.txt`
  （`app/src/main/assets/models/`）

APK は `app/build/outputs/apk/debug/app-debug.apk` に生成される。モデルと AAR を同梱するため
arm64-v8a のデバッグ APK は約 145 MB、リリース APK は約 99 MB ある。

## インストール（Obtainium / GitHub Releases）

1. Obtainium に `https://github.com/tonbiattack/agent-wake` を追加する。
2. `v0.2.0` の `arm64-v8a` APK を選ぶ。
3. デバッグ版が入っている場合は署名が異なるため、先にアンインストールする。

リリース APK は `app/build/outputs/apk/release/app-release.apk` に生成される。

## エミュレータへのインストールと起動

```powershell
adb install -r android\app\build\outputs\apk\debug\app-debug.apk
adb shell pm grant com.tonbiattack.agentwake android.permission.RECORD_AUDIO
adb shell pm grant com.tonbiattack.agentwake android.permission.POST_NOTIFICATIONS
adb shell am start -n com.tonbiattack.agentwake/.MainActivity
```

Android 13 以上では通知権限も必要。`pm clear` 後に権限が消えるため、再インストールや
データ消去の後は再度付与する。

## 使い方

1. 「マイク権限を確認」でマイク権限を付与する。
2. 「待機を開始」でフォアグラウンドサービスを開始する。通知に待機中とマイク使用中が表示される。
3. 設定されたフレーズ（既定: 「ハロードット」「ハローミューズ」）を話す。
4. 対象アプリが登録されていれば、そのアプリまたは URL を開く。Dots / Muse は現時点で
   起動のみで、音声入力の開始は自動化しない。
5. 「停止」で待機を終了する。

設定はアプリの `files/config.json` に JSON で保存される。既定の `confidenceThreshold` は 0.65。
マイク、しきい値、フレーズ、起動先は `Config.kt` のスキーマに従う。設定の検証に失敗した
場合は待機を開始しない。

## 音声認識

- 16 kHz / 16-bit / mono の入力をエネルギー VAD で発話単位に区切る。
- 発話全体を Whisper tiny multilingual に渡す。2 回目の VAD は使わない（短い日本語の
  呼びかけが途中で切られるのを避けるため）。
- フレーズ照合は正規化とレーベンシュタイン類似度を使う。日本語は空白を無視し、
  カタカナ→ひらがな・長音 `ー`→`う` の正規化で Whisper の表記揺れを吸収する。
  英語は先頭語の類似度も確認する。
- モデルは端末内で推論し、音声を外部へ送信しない。録音を保存しない。

## 検証済みの範囲

- Android ユニットテスト 11/11
- エミュレータ（API 36）でフォアグラウンドサービス、マイク使用中の通知、開始・停止
- エミュレータで WAV デバッグ: 日本語 2 フレーズの認識、否定 1 件と英語の否定 3 件の拒否
- アプリを開いたときの自動待機開始、および Android 16 の再起動後に表示される
  「待機の開始が必要です」通知（マイク FGS を BOOT_COMPLETED から開始できないため）
- 署名済みリリース APK（0.2.0、arm64-v8a、約 99 MB）のビルドと署名検証
- OPPO Reno7 A（Android 12）で Dots（`com.openai.chatgpt`）と Muse（`com.facebook.aura`）の
  実マイク入力による起動（L1、launch-only）を確認
- 詳細な結果とコマンドは [docs/verification.md](../docs/verification.md)

## 未検証・制限

- 実マイクでの認識は 1 回の起動確認のみ。複数回の精度・遅延・生活音での誤起動は未計測。
  WAV デバッグの時間はエンジン初期化を含み、定常状態の遅延ではない。
- **画面 OFF、ロック、着信、省電力、電池消費は未検証**。OPPO Reno7 A では
  ロック画面のため `WakeService` の再試験ができず、画面 OFF 後にサービスが消えた原因も
  未確定（ColorOS のフリーズログはあるが、原因未特定）。再起動後の自動待機開始は
  Android 14 以降 OS がマイク FGS の開始を拒否するため、通知からの手動開始にフォールバックする。
- Dots / Muse の Android 実アプリでの画面遷移と音声開始は未実装・未検証。現行実装は
  launch-only と通知フォールバックのみ。
- リリース APK は arm64-v8a のみで、物理端末でのリリース署名版のインストールは未検証。
  デバッグ版とリリース版は署名が異なるため、デバッグ版を入れている端末では先に
  アンインストールする。

## ライセンス

アプリ本体は MIT。同梱する Whisper（MIT）、sherpa-onnx（Apache-2.0）、ONNX Runtime（MIT）、
Kotlin standard library（Apache-2.0）の表示は
[THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) と `licenses/` を参照。
