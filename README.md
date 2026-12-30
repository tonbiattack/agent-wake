# agent-wake

Wake your AI agents with your voice — a local-first, configurable wake-word launcher for Windows and Android.

> **Status: Windows P0 feasibility complete (conditional Go). No executable release yet.** Unofficial project; not affiliated with OpenAI or Meta. The P0 results use synthesized speech; real-microphone accuracy and latency are still unverified.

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
- **Latency (synthetic stream):** Streaming the 40 Japanese target clips through the same recognizer at real-time pace gave 38/40 correct and a p95 of 648 ms from phrase end to recognition event. The stream appended 1.0 s of trailing silence, and all 38 recognition events fired before the stream ended. This includes the recognizer's end-of-phrase detection and is not live-microphone or end-to-end route latency; those remain for issue #2.
- **Dots (desktop):** The installed ChatGPT desktop app exposes its Dots screen through UI Automation. Selecting a dot and starting a call or dictation was demonstrated; a cold-start launch-to-voice end-to-end run was not.
- **Muse (desktop):** Its WebView2 content is not exposed to UI Automation. P0 supports launch only; voice start remains manual.
- **Decision:** Conditional Go for the Windows MVP, gated by issue #2 (live detection) and issue #3 (Dots end-to-end adapter). Muse stays launch-only.

Full evidence: [P0 feasibility report](docs/research/p0-feasibility.md) · [ADR-0001](docs/adr/0001-windows-wake-and-agent-adapters.md) · [compatibility table](docs/compatibility.md) · [reproduction scripts](experiments/windows-wake-probe/README.md).

## Roadmap

- Windows 11 first: live wake-word validation, multi-agent routing, application launch, and verified voice-input integration.
- Android next: microphone foreground service, device compatibility, battery usage and background launch restrictions.
- Launch-only fallback when voice startup is unavailable. Dots-specific support and locked-screen behavior are not guaranteed.

## Development

Full Japanese specification: [docs/spec.md](docs/spec.md).

| Order | Issue |
|---|---|
| 1 — start here | [#1](../../issues/1) Feasibility: Japanese wake words and agent integrations |
| 2 | [#2](../../issues/2) Windows detection and routing |
| 3 | [#3](../../issues/3) Windows launch and voice adapters |
| 4 | [#4](../../issues/4) Windows tray and settings |
| 5 — independent research | [#5](../../issues/5) Android feasibility |
| 6 — after #5 | [#6](../../issues/6) Android MVP |
| 7 — after Windows implementation | [#7](../../issues/7) Windows verification and release preparation |

## Privacy

Local detection, explicit microphone controls, no unattended message submission, no authentication bypass. After handing audio to a target agent, that service's own privacy terms apply.

## License

MIT — see [LICENSE](LICENSE).
