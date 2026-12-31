<div align="center">
  <img src="src/Nexora.App/Assets/logo.png" alt="Nexora Logo" width="88" height="88" />
  <h1>Nexora</h1>
  <p><strong>Local-first Windows desktop assistant for real-time interview prep, live transcription, and grounded technical answers.</strong></p>

  <p>
    <a href="#tech-stack"><img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" /></a>
    <a href="#getting-started"><img src="https://img.shields.io/badge/Windows-10%20%7C%2011%20WPF-0078D6?style=for-the-badge&logo=windows&logoColor=white" alt="Windows WPF" /></a>
    <a href="#how-it-works"><img src="https://img.shields.io/badge/Speech-Whisper%20Vulkan%20%2B%20Silero-1F7BE0?style=for-the-badge&logo=onnx&logoColor=white" alt="Whisper + Silero VAD" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-22C785?style=for-the-badge" alt="MIT License" /></a>
  </p>

  <p>
    <a href="#preview">Preview</a> •
    <a href="#why-nexora">Why Nexora</a> •
    <a href="#how-it-works">How It Works</a> •
    <a href="#tech-stack">Tech Stack</a> •
    <a href="#architecture">Architecture</a> •
    <a href="#getting-started">Getting Started</a>
  </p>
</div>

<br />

<p align="center">
  <img src="screenshots/4.png" alt="Nexora live recording and syntax-highlighted code output" width="92%" />
</p>

---

## About the Project

**Nexora** is an open-source, single-process Windows desktop application built for technical interview practice, mock sessions, and permitted live assistance.

Instead of pushing your microphone audio to a third-party cloud, Nexora runs **dual-stream audio capture, voice activity detection, GPU-accelerated speech-to-text, and SQLite storage locally on your machine**. When a question is detected, it streams concise, grounded answers (with syntax-highlighted Python snippets for coding problems) from either a local Ollama model or your chosen cloud provider.

> [!NOTE]
> **100% Free & Local-First:** Zero subscriptions, credits, ads, telemetry, or forced accounts. External LLM APIs are called only when explicitly selected and opted in by you.

---

## Preview

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="screenshots/1.png" alt="Nexora Main Workspace & Floating Control Dock" />
      <p align="center"><strong>Main Workspace &amp; Control Dock</strong><br/>Dark-glass UI with quick prompts, Answer / Analyze / Chat modes, theme switching, and live status footer.</p>
    </td>
    <td width="50%" valign="top">
      <img src="screenshots/2.png" alt="Nexora AI Provider Settings" />
      <p align="center"><strong>AI Provider Routing</strong><br/>Switch between G4F (<code>g4f.dev</code>), OpenRouter (<code>LiquidAI: LFM3-1.7B</code>), and local Ollama (<code>qwen2.5-coder:1.5b</code>) with in-app model pulling and DPAPI-encrypted keys.</p>
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center">
      <img src="screenshots/3.png" alt="Nexora Audio & Multilingual Speech Settings" width="56%" />
      <p><strong>WASAPI Audio &amp; Multilingual Speech</strong><br/>Independent mic and loopback pickers, WAV export diagnostics, one-click local data wipe, and English / Hindi / Marathi language selection.</p>
    </td>
  </tr>
</table>

---

## Why Nexora?

- **Transparent Recording by Design:** Capture starts only from explicit user action after a first-session consent reminder, keeps a visible red **`RECORDING`** badge and timer on screen, and includes a Practice-only mode.
- **Independent Hardware Streams:** Captures `WasapiCapture` (mic) and `WasapiLoopbackCapture` (system audio) separately, resampled to 16 kHz mono 16-bit PCM with real-time RMS metering and disconnect recovery—never assuming who is speaking.
- **Built for Low Latency:** Connects audio, VAD, STT, question detection, LLM streaming, and UI updates through bounded `System.Threading.Channels` with silence shedding, watchdog timeouts, and cancellation of superseded requests.
- **Multilingual Local Speech:** Runs `ggml-large-v3-turbo-q5_0.bin` on Vulkan GPU (with CPU fallback) supporting **English**, **Hindi (`hi`)**, **Marathi (`mr`)**, and **Auto-detect**.
- **Grounded, Concise Output:** System prompts keep conceptual answers crisp and coding answers in short, optimal $O(n)$ Python with structural block diffing for smooth, flicker-free Markdown, tables, and syntax-highlighted code.

---

## How It Works

```mermaid
flowchart LR
    A["Mic & System Audio<br/>(NAudio WASAPI · 16 kHz PCM)"] --> B["Silero VAD (ONNX)<br/>32 ms frames · 1024 ms pre-roll"]
    B --> C["Whisper.net STT<br/>Vulkan GPU / CPU · EN / HI / MR"]
    C --> D["Question Detector<br/>Multi-language + Context Gate"]
    D --> E["AI Router<br/>Ollama · G4F · OpenRouter · Groq"]
    E --> F["WPF MVVM UI<br/>Flicker-Free Markdown &amp; Code"]
```

---

## Tech Stack

<div align="center">

### Core Platform & UI
[![.NET 10](https://img.shields.io/badge/.NET_10-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![C#](https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white)](https://learn.microsoft.com/en-us/dotnet/csharp/)
[![Windows WPF](https://img.shields.io/badge/WPF_Desktop-0078D6?style=for-the-badge&logo=windows&logoColor=white)](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/)
[![MVVM](https://img.shields.io/badge/CommunityToolkit.Mvvm_8.4.2-1F7BE0?style=for-the-badge&logo=dotnet&logoColor=white)](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/mvvm/)

### Audio, Speech & Machine Learning
[![ONNX Runtime](https://img.shields.io/badge/ONNX_Runtime_1.32-005CED?style=for-the-badge&logo=onnx&logoColor=white)](https://onnxruntime.ai/)
[![Whisper.net](https://img.shields.io/badge/Whisper.net_1.9.1-0B4FB3?style=for-the-badge&logo=openai&logoColor=white)](https://github.com/sandrohanea/whisper.net)
[![Vulkan GPU](https://img.shields.io/badge/Vulkan_GPU_Runtime-AC162C?style=for-the-badge&logo=vulkan&logoColor=white)](https://www.vulkan.org/)
[![NAudio](https://img.shields.io/badge/NAudio_3.3_WASAPI-171F2E?style=for-the-badge&logo=audacity&logoColor=white)](https://github.com/naudio/NAudio)

### Language Models, Data & Resilience
[![Ollama](https://img.shields.io/badge/Ollama_Local-111827?style=for-the-badge&logo=ollama&logoColor=white)](https://ollama.com/)
[![SQLite](https://img.shields.io/badge/SQLite_11.0_%2B_FTS5-003B57?style=for-the-badge&logo=sqlite&logoColor=white)](https://www.sqlite.org/)
[![Polly](https://img.shields.io/badge/Polly_8.9_Resilience-1F7BE0?style=for-the-badge&logo=dotnet&logoColor=white)](https://github.com/App-vNext/Polly)
[![Serilog](https://img.shields.io/badge/Serilog_4.4-090E1A?style=for-the-badge&logo=serilog&logoColor=white)](https://serilog.net/)

</div>

<br />

| Layer | Technologies & Verified Packages | Purpose |
| :--- | :--- | :--- |
| **Desktop & Hosting** | `.NET 10` (`net10.0-windows`), `WPF`, `CommunityToolkit.Mvvm 8.4.2`, `Microsoft.Extensions.Hosting 10.0.5` | Modular MVVM desktop shell, dependency injection, dark/light/high-contrast themes |
| **Audio Engine** | `NAudio 3.3.0` (`WasapiCapture` & `WasapiLoopbackCapture`) | Separate dual-stream capture, 16 kHz mono PCM16 resampling, RMS meters, WAV export |
| **VAD & Speech-to-Text** | `Microsoft.ML.OnnxRuntime 1.32.0`, `Silero VAD`, `Whisper.net 1.9.1` + `Runtime.Vulkan 1.9.1` | 32 ms frame VAD with pre-roll & hangover; GPU-accelerated multilingual transcription (`EN`/`HI`/`MR`) |
| **AI & Routing** | `Ollama` (`/api/chat`, `/api/tags`, `/api/pull`), `G4F`, `OpenRouter`, `Groq`, `Polly 8.9.1` | In-app Ollama model catalog & pulling, SSE streaming with idle timeouts & retry disposal |
| **Security & Storage** | `Microsoft.Data.Sqlite 11.0.1`, `Dapper 2.1.100`, `ProtectedData 10.0.5` (Windows DPAPI) | WAL-mode SQLite with versioned migrations, pre-migration backups, encrypted local keys |
| **Docs, Retrieval & Logs** | `PdfPig 0.1.16`, SQLite FTS5, `Serilog 4.4.2` | PDF parsing, chunked hybrid retrieval, rotating diagnostic logs (`%LocalAppData%\Nexora\logs`) |
| **Testing & CI** | `xUnit`, `NSubstitute`, `FluentAssertions`, GitHub Actions | Isolated unit/integration suite per module + automated CI restore, build & test |

---

## Architecture

<details>
<summary><strong>Explore Solution Layout (8 Modules + Per-Module Test Projects)</strong></summary>

```text
nexora/
├── src/
│   ├── Nexora.Core         # Domain models, module interfaces, bounded SessionPipeline
│   ├── Nexora.App          # WPF desktop shell, MVVM ViewModels, ResourceDictionaries, behaviors
│   ├── Nexora.Audio        # NAudio WASAPI mic & loopback capture, PCM16 resampler, RMS & WAV export
│   ├── Nexora.Speech       # Silero VAD (ONNX), Whisper.net STT, EN/HI/MR question detector, SHA-256 downloader
│   ├── Nexora.Ai           # Ollama (+ model puller), G4F, OpenRouter, Groq, DPAPI secrets, prompt builder
│   ├── Nexora.Data         # SQLite WAL/FK repositories, embedded SQL migrations, backup & wipe
│   ├── Nexora.Documents    # PdfPig PDF extractor, section parser, file-hash cache
│   └── Nexora.Retrieval    # Text chunker, SQLite FTS5 search, Ollama vector similarity
├── tests/                  # xUnit + NSubstitute + FluentAssertions tests (1 test project per module)
├── screenshots/            # Application UI & feature screenshots (1.png – 4.png)
├── publish/                # Self-contained Windows release output (gitignored; contains Nexora.App.exe)
└── .github/workflows/ci.yml
```

</details>

---

## Getting Started

### Option 1 — Run the Standalone Windows Executable

Publish or run the self-contained `win-x64` release build (no `.NET SDK` required on the target PC):

```powershell
dotnet publish src/Nexora.App/Nexora.App.csproj -c Release -r win-x64 --self-contained true -o publish
.\publish\Nexora.App.exe
```

### Option 2 — Build & Run from Source

**Prerequisites:** Windows 10/11 (x64) and the [.NET 10 SDK](https://dotnet.microsoft.com/) *(optional: [Ollama](https://ollama.com/) for local LLM inference)*.

```powershell
git clone https://github.com/wadekarharshvardhan/nexora.git
cd nexora

dotnet restore
dotnet build Nexora.sln
dotnet test Nexora.sln
dotnet run --project src/Nexora.App/Nexora.App.csproj
```

### First-Time Setup Inside Nexora

1. **Local Speech Models:** Open **Setup → Audio & Speech**, choose your preferred speech language (`Auto-detect (English / Hindi / Marathi)`, `Hindi`, `Marathi`, or `English`), and click **Download & Verify Speech Models** to install and SHA-256 verify Silero VAD and `ggml-large-v3-turbo-q5_0.bin`.
2. **AI Provider:** Open **Setup → AI Provider** and select **Ollama (Local)** (auto-detects installed tags and includes an in-app **Pull Model** downloader), **G4F (`g4f.dev`)**, or **OpenRouter**. API keys are encrypted locally with Windows DPAPI.
3. **Privacy Controls:** Diagnostic logs live in `%LocalAppData%\Nexora\logs` (transcripts and document contents are never logged). Erase all stored sessions and keys anytime via **Setup → Audio & Speech → Clear Local Data**.

---

## Developer

<table>
  <tr>
    <td align="center" width="130">
      <a href="https://github.com/wadekarharshvardhan">
        <img src="https://github.com/wadekarharshvardhan.png?size=160" width="96" height="96" alt="wadekarharshvardhan" />
      </a>
    </td>
    <td valign="middle">
      <strong>Developed by <a href="https://github.com/wadekarharshvardhan">wadekarharshvardhan</a></strong><br/>
      Harshvardhan Wadekar — Full Stack &amp; AI Systems Developer<br/><br/>
      <a href="https://github.com/wadekarharshvardhan">
        <img src="https://img.shields.io/badge/GitHub-wadekarharshvardhan-181717?style=for-the-badge&logo=github&logoColor=white" alt="GitHub" />
      </a>
      &nbsp;
      <a href="https://www.linkedin.com/in/wadekarharshvardhan/">
        <img src="https://img.shields.io/badge/LinkedIn-wadekarharshvardhan-0A66C2?style=for-the-badge&logo=linkedin&logoColor=white" alt="LinkedIn" />
      </a>
    </td>
  </tr>
</table>

---

## License & Governance

Licensed under the [MIT License](LICENSE). See [CONTRIBUTING.md](CONTRIBUTING.md), [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md), and [SECURITY.md](SECURITY.md) for contribution and security policies.
