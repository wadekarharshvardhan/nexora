<div align="center">
  <img src="src/Nexora.App/Assets/logo.png" alt="Nexora Logo" width="88" height="88" />
  <h1>Nexora</h1>
  <p><strong>Local-First Windows Desktop Assistant for Real-Time Interview Preparation, Live Transcription &amp; Grounded Technical Assistance</strong></p>

  <p>
    <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" />
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20WPF-0078D4?style=flat-square" alt="Windows WPF" />
    <img src="https://img.shields.io/badge/Speech-Silero%20VAD%20%2B%20Whisper%20Vulkan-1F7BE0?style=flat-square" alt="Silero VAD + Whisper" />
    <img src="https://img.shields.io/badge/License-MIT-22C785?style=flat-square" alt="MIT License" />
  </p>
</div>

---

## Executive Overview

**Nexora** is a free, open-source, single-process Windows desktop application engineered for technical interview preparation, mock practice sessions, and permitted live assistance. Designed around strict **local-first privacy** and **low-latency streaming**, Nexora captures audio cleanly from separate hardware sources, transcribes speech locally on GPU or CPU, and streams structured, concise answers grounded in your configured engineering context.

### Core Product Principles

- **100% Free & Open Source (MIT):** Zero subscriptions, credits, paywalls, ads, usage limits, telemetry, or forced cloud accounts.
- **Local-First Architecture:** Audio capture, voice activity detection, transcription, and SQLite persistence execute locally on your PC. External LLM providers run only when explicitly selected and opted in by the user.
- **Transparent Recording by Design:** Audio capture starts exclusively from explicit user action after a first-session consent reminder, displays a persistent high-visibility **RECORDING** badge and elapsed timer, and supports a dedicated **Practice-only** mode.
- **Honest Source Separation:** Microphone and system loopback audio are processed as two independent streams labeled `Mic` and `System`—never assumed to identify speaker roles automatically.
- **Grounded & Concise Delivery:** System prompts enforce strict grounding, present-tense explanations, and short optimal $O(n)$ Python snippets for coding tasks rather than fabricated claims.

---

## Product Showcase

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="screenshots/1.png" alt="Nexora Main Workspace & Floating Control Dock" />
      <p align="center"><strong>1. Main Workspace &amp; Floating Control Dock</strong><br/>Clean dark-glass interface with quick prompts, Answer/Analyze/Chat modes, theme switching, and live status footer.</p>
    </td>
    <td width="50%" valign="top">
      <img src="screenshots/4.png" alt="Nexora Live Recording & Code Output" />
      <p align="center"><strong>2. Live Capture &amp; Syntax-Highlighted Answers</strong><br/>Visible red <code>RECORDING</code> status pill, live <code>System</code> transcript bar, and formatted Python code blocks with one-click copy.</p>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="screenshots/2.png" alt="Nexora AI Provider Settings" />
      <p align="center"><strong>3. Flexible AI Provider Configuration</strong><br/>Switch cleanly between G4F (<code>g4f.dev</code>), OpenRouter (<code>LiquidAI: LFM3-1.7B</code>), and local Ollama (<code>qwen2.5-coder:1.5b</code>) with DPAPI-encrypted keys.</p>
    </td>
    <td width="50%" valign="top">
      <img src="screenshots/3.png" alt="Nexora Audio & Multilingual Speech Settings" />
      <p align="center"><strong>4. WASAPI Audio &amp; Multilingual Speech</strong><br/>Independent microphone and loopback device pickers, WAV export diagnostics, local data wipe, and English / Hindi / Marathi selection.</p>
    </td>
  </tr>
</table>

---

## What We Built

| Capability | Engineering Implementation |
| --- | --- |
| **Dual-Stream WASAPI Capture** | Captures microphone (`WasapiCapture`) and system output (`WasapiLoopbackCapture`) independently via NAudio, resampling all audio to 16 kHz mono 16-bit PCM with real-time RMS metering, disconnect recovery, and WAV export diagnostics. |
| **Neural VAD & GPU-Accelerated STT** | Combines local **Silero VAD** (`32 ms` frames, `1024 ms` pre-roll buffer, `768 ms` hangover) with **Whisper.net (`Vulkan` GPU + CPU fallback)** using `ggml-large-v3-turbo-q5_0.bin` for English, Hindi (`hi`), Marathi (`mr`), and auto-detect transcription with SHA-256 model verification. |
| **Bounded Concurrent Pipeline** | Connects `Audio -> VAD -> STT -> Question Detector -> LLM -> UI` via bounded `System.Threading.Channels` with silence-frame shedding, system-audio STT priority, per-job watchdog timeouts, and cancellation of superseded questions. |
| **Multi-Provider AI Routing** | Supports local **Ollama** (`/api/chat` with tuned temperature & context window), **G4F** (`https://g4f.space/v1` or local `http://localhost:1337/v1`), **OpenRouter**, and **Groq** through a shared SSE streaming client hardened with Polly retries and stream idle timeouts. |
| **Resilient Desktop Experience** | WPF MVVM architecture with `Dark`, `Light`, and `High Contrast` resource dictionaries, structural diffing for flicker-free streaming Markdown/tables/code rendering, smooth mouse-wheel damping, and a collapsible live transcript drawer. |
| **Encrypted Local Persistence** | SQLite (`WAL` + foreign keys) with versioned embedded SQL migrations, pre-migration DB backups, Windows DPAPI (`CurrentUser`) secret encryption, and one-click `Clear Local Data`. |
| **Document & Hybrid Retrieval Modules** | Dedicated libraries for PDF text extraction (`PdfPig`), heading-based section parsing, chunking, SQLite FTS5 keyword search, and Ollama vector cosine similarity retrieval. |

---

## Technology Stack

| Layer | Technologies & Packages |
| --- | --- |
| **Runtime & Desktop UI** | C# / `.NET 10` (`net10.0` & `net10.0-windows`), WPF, `CommunityToolkit.Mvvm` (`8.4.2`), `Microsoft.Extensions.Hosting` (`10.0.5`) |
| **Audio Capture** | `NAudio` (`3.3.0`) WASAPI & WASAPI Loopback, custom PCM16 resampler |
| **Speech & VAD** | `Microsoft.ML.OnnxRuntime` (`1.32.0`) with Silero VAD (`silero_vad.onnx`), `Whisper.net` (`1.9.1`), `Whisper.net.Runtime` (`1.9.1`), `Whisper.net.Runtime.Vulkan` (`1.9.1`) |
| **AI & Resilience** | Local Ollama, G4F (`g4f.space/v1`), OpenRouter, Groq OpenAI-compatible SSE client, `Polly` (`8.9.1`), `System.Security.Cryptography.ProtectedData` (`10.0.5`) |
| **Data & Documents** | `Microsoft.Data.Sqlite` (`11.0.1`), `Dapper` (`2.1.100`), `PdfPig` (`0.1.16`), SQLite FTS5 |
| **Logging & Quality** | `Serilog` (`4.4.2`), `Serilog.Sinks.File` (`8.0.0`), `xUnit`, `NSubstitute`, `FluentAssertions` |

---

## Solution Architecture

All modules communicate through abstractions defined in `Nexora.Core` so UI, hardware, speech, and LLM implementations remain cleanly decoupled:

```text
nexora/
├── src/
│   ├── Nexora.Core         # Domain models, repository/AI/speech interfaces, bounded SessionPipeline
│   ├── Nexora.App          # WPF desktop shell, MVVM ViewModels, themes, behaviors, DI host
│   ├── Nexora.Audio        # NAudio WASAPI mic & loopback sources, PCM16 resampler, RMS & WAV export
│   ├── Nexora.Speech       # Silero VAD (ONNX), Whisper.net STT, multilingual question detection, SHA-256 downloader
│   ├── Nexora.Ai           # Ollama, G4F, OpenRouter, Groq providers, DPAPI secrets, prompt builder
│   ├── Nexora.Data         # SQLite WAL/FK repositories, versioned migrations, pre-migration backup
│   ├── Nexora.Documents    # PdfPig document extractor, section parser, file-hash cache
│   └── Nexora.Retrieval    # Text chunker, SQLite FTS5 search, Ollama embeddings & hybrid scoring
├── tests/                  # Dedicated xUnit + NSubstitute + FluentAssertions test suite per module
├── screenshots/            # Application UI & feature screenshots (1.png – 4.png)
└── .github/workflows/ci.yml
```

---

## Getting Started

### Prerequisites

- **OS:** Windows 10 or Windows 11 (x64)
- **SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/)
- **Optional Local LLM:** [Ollama](https://ollama.com/) running locally (for example `ollama pull qwen2.5-coder:1.5b`)

### Build, Test & Run

```powershell
git clone https://github.com/wadekarharshvardhan/nexora.git
cd nexora

dotnet restore
dotnet build Nexora.sln
dotnet test Nexora.sln
dotnet run --project src/Nexora.App/Nexora.App.csproj
```

### First-Time Setup in the App

1. **Speech Models (Local Audio Transcription):** Open **Setup → Audio & Speech**, choose your preferred language (`Auto-detect (English / Hindi / Marathi)`, `Hindi`, `Marathi`, or `English`), and click **Download & Verify Speech Models** to install and SHA-256 verify Silero VAD and `ggml-large-v3-turbo-q5_0.bin`.
2. **AI Provider:** Open **Setup → AI Provider** and pick **G4F (`g4f.dev`)**, **OpenRouter**, or **Ollama (Local)**. Any pasted API key is encrypted locally via Windows DPAPI—never stored in plaintext or written to logs.
3. **Privacy & Diagnostics:** Operational logs are written to `%LocalAppData%\Nexora\logs` (transcripts and document contents are never logged). Database state and sessions live in `%LocalAppData%\Nexora\nexora.db` and can be erased anytime via **Setup → Audio & Speech → Clear Local Data**.

---

## License & Governance

- Licensed under the [MIT License](LICENSE).
- See [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md), and [SECURITY.md](SECURITY.md) for contribution and security reporting guidelines.
