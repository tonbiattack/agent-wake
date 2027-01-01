# agent-wake

Wake your AI agents with your voice — a local-first, configurable wake-word launcher for Windows and Android.

> **Status: experimental Android release 0.2.0 (GitHub Releases / Obtainium) and Windows implementation. No signed Windows release yet.** Unofficial project; not affiliated with OpenAI or Meta. The Windows results use synthesized speech; real-microphone accuracy and latency remain unverified. On Android, launch of Dots and Muse with live-microphone input was verified on an OPPO Reno7 A. Android 14+ blocks a microphone foreground service from starting at boot, so a notification asks the user to tap to start; battery, screen-off, lock-screen, and physical-device reboot behavior remain partly unverified.

## Concept

```mermaid
flowchart LR
    A["Hey Dot / ハロードット"] --> C[agent-wake]
    B["Hey Muse / ハローミューズ"] --> C
    C --> D[Dots]
    C --> E[Muse]
    C --> F[Other registered apps]
    D --> G[Voice input if supported]
    E --> G
    F --> G
```

Say a configured phrase, launch the matching agent, then start voice input where a verified integration permits it. Wake-word detection runs locally; no continuous cloud audio stream or recording storage by agent-wake.

## P0 findings (Windows 11)

- **Wake detection:** Windows Speech Recognizer 8.0 (ja-JP) with a closed phrase grammar was the strongest tested candidate. On 54 synthesized clips, it recognized 18/20 "ハロードット" and 20/20 "ハローミューズ" at confidence threshold 0, with 0/14 false wakes. Raising the threshold improved noise rejection at the cost of recall.
- **Latency (synthetic stream):** Streaming the 40 Japanese target clips through the same recognizer at real-time pace gave 38/40 correct and a p95 of 648 ms from phrase end to recognition event. The stream appended 1.0 s of trailing silence, and all 38 recognition events fired before the stream ended. This includes the recognizer's end-of-phrase detection and is not live-microphone or end-to-end route latency; those remain unverified.
- **Dots (desktop):** The installed ChatGPT desktop app exposes its Dots screen through UI Automation. Selecting a dot and starting a call or dictation was demonstrated; a cold-start launch-to-voice end-to-end run was not.
- **Muse (desktop):** Its WebView2 content is not exposed to UI Automation. P0 supports launch only; voice start remains manual.
- **Decision:** Conditional Go for the Windows MVP was the P0 conclusion. Implementation followed in issues #2–#4. Live-microphone verification and Dots cold-start launch-to-voice remain open; Muse stays launch-only.

Full evidence: [P0 feasibility report](docs/research/p0-feasibility.md) · [ADR-0001](docs/adr/0001-windows-wake-and-agent-adapters.md) · [compatibility table](docs/compatibility.md) · [reproduction scripts](experiments/windows-wake-probe/README.md).

## Implementation

### Windows

- C# / .NET 10 Windows Desktop tray app and CLI.
- Windows Speech Recognizer closed grammar plus NAudio microphone capture and energy VAD.
- JSON settings, configurable phrases and targets, Dots UI Automation voice start, Muse launch-only, opt-in logon autostart.
- 34/34 unit tests pass. Real-microphone and cold-start end-to-end verification is still pending.

See [Windows setup and usage](docs/windows.md).

### Android

- Kotlin foreground service with AudioRecord, energy VAD, and Whisper tiny multilingual via sherpa-onnx.
- Local-only recognition, launch-only target adapters, notification fallback, and explicit stop.
- 11/11 unit tests pass. Emulator WAV tests recognize the two Japanese phrases and reject the tested negative clips.
- On an OPPO Reno7 A (Android 12), live-microphone launch of Dots (`com.openai.chatgpt`) and Muse (`com.facebook.aura`) was verified at L1. The app starts listening when opened and keeps a foreground service. After a reboot on Android 14+, it posts a notification to start listening because a microphone foreground service cannot start from `BOOT_COMPLETED`. Screen-off, lock-screen, battery, and repeated live-microphone measurements remain unverified; in-app voice start is not implemented.
- **Install:** add `https://github.com/tonbiattack/agent-wake` to Obtainium and install the `arm64-v8a` APK from the `v0.2.0` release. Uninstall any debug build first because its signature differs.

See [Android prototype](android/README.md) and [ADR-0002](docs/adr/0002-android-wake-engine.md).

Verification details: [docs/verification.md](docs/verification.md). Third-party notices: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Release preparation and remaining gates: [docs/release.md](docs/release.md).

## Roadmap

- Windows: complete real-microphone validation, Dots cold-start verification, and release preparation.
- Android: complete multi-run live-microphone accuracy and latency measurement, measure battery/background restrictions, and verify real Dots/Muse screens and voice start.
- Launch-only fallback when voice startup is unavailable. Dots-specific support and locked-screen behavior are not guaranteed.

## Development

Full Japanese specification: [docs/spec.md](docs/spec.md).

| Order | Issue |
|---|---|
| 1 — start here | [#1](https://github.com/tonbiattack/agent-wake/issues/1) Feasibility: Japanese wake words and agent integrations |
| 2 | [#2](https://github.com/tonbiattack/agent-wake/issues/2) Windows detection and routing |
| 3 | [#3](https://github.com/tonbiattack/agent-wake/issues/3) Windows launch and voice adapters |
| 4 | [#4](https://github.com/tonbiattack/agent-wake/issues/4) Windows tray and settings |
| 5 — independent research | [#5](https://github.com/tonbiattack/agent-wake/issues/5) Android feasibility |
| 6 — after #5 | [#6](https://github.com/tonbiattack/agent-wake/issues/6) Android MVP |
| 7 — after Windows implementation | [#7](https://github.com/tonbiattack/agent-wake/issues/7) Windows verification and release preparation |

## Privacy

Local detection, explicit microphone controls, no unattended message submission, no authentication bypass. After handing audio to a target agent, that service's own privacy terms apply.

## License

MIT — see [LICENSE](LICENSE). Third-party software and model licenses are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
