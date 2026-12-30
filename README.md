# agent-wake

Wake your AI agents with your voice — a local-first, configurable wake-word launcher for Windows and Android.

> **Status: planning / feasibility research.** No executable release yet. Unofficial project; not affiliated with OpenAI or Meta.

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

## Roadmap

- Windows 11 first: local wake-word detection, multi-agent routing, application launch, and verified voice-input integration.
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

Code and model licensing will be decided before distribution.
