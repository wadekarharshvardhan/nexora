<div align="center">
  <img src="src/Nexora.App/Assets/logo.png" alt="Nexora Logo" width="84" height="84" />
  <h1>Nexora</h1>
  <p><strong>Local-first Windows desktop assistant for real-time interview prep, live transcription, and grounded technical answers.</strong></p>

  <p>
    <a href="#getting-started"><img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10" /></a>
    <a href="#getting-started"><img src="https://img.shields.io/badge/Windows-10%20%7C%2011%20WPF-0078D4?style=flat-square" alt="Windows WPF" /></a>
    <a href="#how-it-works"><img src="https://img.shields.io/badge/STT-Silero%20VAD%20%2B%20Whisper%20Vulkan-1F7BE0?style=flat-square" alt="Silero VAD + Whisper" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-22C785?style=flat-square" alt="MIT License" /></a>
  </p>

  <p>
    <a href="#preview">Preview</a> •
    <a href="#why-nexora">Why Nexora</a> •
    <a href="#how-it-works">How It Works</a> •
    <a href="#tech-stack">Tech Stack</a> •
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

### Key Highlights

- **Privacy-first by default:** Zero telemetry, accounts, or paywalls. Audio processing and persistence stay on disk; external LLMs only run when you explicitly pick and configure one.
- **Honest, transparent capture:** Recording never starts silently. It requires explicit action after a consent prompt, keeps a high-visibility red **`RECORDING`** badge and timer on screen, and separates `Mic` and `System` streams honestly instead of guessing speaker roles.
- **Built for low latency:** Connects audio, VAD, STT, question detection, LLM streaming, and UI updates through bounded `System.Threading.Channels` with silence shedding and automatic cancellation when a new question supersedes an old one.
- **Multilingual local transcription:** Supports English, Hindi (`hi`), Marathi (`mr`), and auto-detect via `ggml-large-v3-turbo-q5_0.bin` on Vulkan GPU (with automatic CPU fallback).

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
      <p align="center"><strong>AI Provider Routing</strong><br/>Switch between G4F (<code>g4f.dev</code>), OpenRouter (<code>LiquidAI: LFM3-1.7B</code>), and local Ollama (<code>qwen2.5-coder:1.5b</code>) with DPAPI-encrypted keys.</p>
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center">
      <img src="screenshots/3.png" alt="Nexora Audio & Multilingual Speech Settings" width="52%" />
      <p><strong>WASAPI Audio &amp; Multilingual Speech</strong><br/>Independent mic and loopback pickers, WAV export diagnostics, one-click local data wipe, and English / Hindi / Marathi selection.</p>
    </td>
  </tr>
</table>

---

## Why Nexora?

Most interview-prep and live-transcription tools are locked behind subscriptions, send raw audio to remote servers, or lag during fast technical conversations. Nexora approaches the problem as a clean, local-first engineering project:

- **100% Free & Open Source (MIT):** No credits, ads, or feature gates.
- **Independent Hardware Streams:** Captures `WasapiCapture` (mic) and `WasapiLoopbackCapture` (system audio) separately, resampled to 16 kHz mono 16-bit PCM with real-time RMS metering and disconnect recovery.
- **Grounded, Concise Output:** System prompts push for present-tense explanations and short, optimal $O(n)$ Python solutions rather than verbose filler or fabricated claims.
- **Resilient Streaming UI:** Uses structural diffing for flicker-free Markdown, tables, and code blocks, plus Polly retries and idle timeouts on SSE streams.

---

## How It Works

Nexora runs a single, decoupled pipeline across 8 modular projects:

```text
Mic / System Loopback (WASAPI 16kHz PCM)
        │
        ▼
  Silero VAD (ONNX · 32 ms frames · pre-roll & hangover)
        │
        ▼
  Whisper.net STT (Vulkan GPU / CPU fallback · EN / HI / MR)
        │
        ▼
  Question Detector ──► Cancels superseded requests
        │
        ▼
  AI Router (Ollama · G4F · OpenRouter · Groq via SSE)
        │
        ▼
  WPF MVVM UI (Flicker-free streaming Markdown & code blocks)