# Nexora - Prompt Pack for Antigravity (AI IDE)

How to use:
1. Create an empty folder called `Nexora` and open it in Antigravity.
2. Paste the **MASTER PROMPT** once. Also save it as a project rules file (for example `AGENTS.md` or in the IDE's Rules section) so the agent remembers it in every session.
3. Paste **one phase prompt at a time**. Wait until it builds, tests pass and the "Done when" check works. Then move to the next.
4. After each phase say: "Commit this phase with a clear message." Keep every phase in git so you can roll back.
5. If something breaks, paste the exact error text and say: "Fix this root cause, do not hide it."

---

## MASTER PROMPT (paste first, save as AGENTS.md)

```
You are a senior C# / .NET engineer helping me build "Nexora", a free, open-source,
local-first desktop app for interview preparation, mock interviews, and interview
assistance where the interviewer/platform permits it.

TECH STACK
- C#, latest .NET LTS, WPF, MVVM (CommunityToolkit.Mvvm)
- SQLite (Microsoft.Data.Sqlite), SQLCipher for encryption
- NAudio (WASAPI) for audio, Silero VAD via Microsoft.ML.OnnxRuntime
- whisper.cpp via Whisper.net for speech-to-text
- Ollama (later also llama.cpp) for local language models
- UglyToad.PdfPig for PDF text, Serilog for logging, Polly for resilience
- xUnit + NSubstitute + FluentAssertions for tests

SOLUTION LAYOUT (src/ and tests/)
Nexora.App (WPF), Nexora.Core, Nexora.Audio, Nexora.Speech, Nexora.Documents,
Nexora.Retrieval, Nexora.Ai, Nexora.Data, plus a test project per module.
Modules talk through interfaces (IAudioCapture, IVoiceActivityDetector, ITranscriber,
IDocumentExtractor, IContextRetriever, ILanguageModel, IRepository) so parts can be swapped.

NON-NEGOTIABLE PRODUCT RULES
- 100% free and open source. NO credits, NO subscriptions, NO ads, NO paywalls,
  NO usage limits, NO forced accounts, NO telemetry, NO "upgrade" or "minutes left" text.
- Local-first: documents, audio and transcripts never leave the PC unless the user
  explicitly allows it. No paid API keys or cloud services required.
- Recording must ALWAYS be visible: a clear "Recording" indicator while capturing,
  a consent reminder before the first session, and a practice-only mode.
  NEVER implement hidden, covert or background recording.
- Answers must be grounded ONLY in the candidate's resume, projects and job description.
  Never invent qualifications, employers, projects or numbers. If info is missing, say so.
- Do not assume system audio equals the interviewer. Keep mic and system audio as
  separate sources and show uncertainty honestly for speaker labels.

ENGINEERING RULES
- Work in small steps. Do NOT generate huge amounts of untested code at once.
- For each task: explain the plan briefly, write the code, write unit tests,
  run `dotnet build` and `dotnet test`, fix failures, then summarize what changed.
- Keep it beginner-friendly: clear names, short methods, comments explaining WHY.
- Nullable enabled, warnings as errors, async/await with CancellationToken everywhere.
- No logic in XAML code-behind. Use dependency injection (Microsoft.Extensions.Hosting).
- Never log transcripts or resume text by default.
- Keep architecture simple: one process, one SQLite file, in-process queues
  (System.Threading.Channels). No microservices.
- Before adding any NuGet package, tell me its name and licence. Prefer MIT/Apache/BSD.
- Never delete or rewrite files outside the task's scope. Ask before big refactors.

Reply "Understood" and give me a 10-line summary of how you will work. Do not write code yet.
```

---

## PHASE 0 - Foundations

```
Phase 0: Foundations for Nexora.

1. Create the solution with all projects from the layout (App, Core, Audio, Speech,
   Documents, Retrieval, Ai, Data) and a test project for each. Set up project references
   so Core has no dependency on UI or hardware libraries.
2. Add Directory.Build.props (nullable enabled, TreatWarningsAsErrors, latest analyzers)
   and .editorconfig.
3. In Nexora.App set up Microsoft.Extensions.Hosting (DI, configuration, logging).
4. Add Serilog writing to a rotating file in %LocalAppData%\Nexora\logs. Do not log
   transcripts or document text.
5. Add a global exception handler that shows a friendly dialog and logs details.
6. Show an empty main window with the title "Nexora".
7. Add LICENSE (MIT), README.md, CONTRIBUTING.md, CODE_OF_CONDUCT.md, SECURITY.md,
   .gitignore for .NET.
8. Add a GitHub Actions workflow (.github/workflows/ci.yml): restore, build, test.
9. Add one dummy unit test that passes.

Run build and tests. DONE WHEN: the window opens, `dotnet test` passes, and a log file appears.
Then summarize and suggest the git commit message.
```

## PHASE 1 - Data layer

```
Phase 1: Data layer in Nexora.Data.

1. Use Microsoft.Data.Sqlite with Dapper. Enable WAL and foreign keys.
2. Create versioned migrations (simple numbered SQL scripts run at startup) and back up
   the DB file before any migration.
3. Tables: Documents, Chunks, Embeddings, Sessions, TranscriptSegments, Questions,
   Answers, Settings, Cache.
4. Define repository interfaces in Nexora.Core and implement them in Nexora.Data.
5. Add a "DeleteAllUserData" operation.
6. Write unit/integration tests using a temporary SQLite file: save and load a profile and
   a session, and test that a migration upgrades an old test database without losing data.

DONE WHEN: all tests pass and data survives restarting the test host.
```

## PHASE 2 - Audio capture

```
Phase 2: Audio capture in Nexora.Audio using NAudio.

1. Define IAudioCapture and IAudioSource. Implement a microphone source (WasapiCapture)
   and a system-audio source (WasapiLoopbackCapture). Keep them as TWO separate streams,
   each frame labelled with its source (Mic or System).
2. List devices, let the user choose, handle device unplug and sample-rate changes.
3. Convert all audio to 16 kHz mono 16-bit PCM.
4. Compute a live audio level (RMS) for a level meter.
5. In the UI add a simple test screen: device dropdowns, Start/Stop, level meters, and a
   permanent red "Recording" indicator while capturing. Show a consent reminder dialog
   before the first capture. Capture must only start from a visible user action.
6. Add a "Save test WAV" debug button for each source.
7. Write tests for the resampling/format conversion using generated sine waves.

DONE WHEN: I can start/stop capture, see both meters move, and save a playable WAV from each source.
```

## PHASE 3 - VAD and transcription

```
Phase 3: Voice activity detection and transcription in Nexora.Speech.

1. Implement IVoiceActivityDetector using Silero VAD (ONNX) with Microsoft.ML.OnnxRuntime.
   Process 32 ms frames and emit speech-start and speech-end events.
2. Add a pre-roll buffer (about 400 ms) so the first words of a sentence are never lost,
   and a hangover (about 800 ms of silence) so short pauses do not split sentences.
3. Implement ITranscriber with Whisper.net (whisper.cpp). Make the model path configurable,
   start with a small model, and add a model download helper that shows progress and
   verifies a checksum.
4. Show partial text first, then replace it with the final text. Include timestamps and source.
5. Build a Transcript panel in the UI (virtualized list).
6. Write tests: feed a short WAV file with known speech through VAD + STT and check the text
   contains expected words. Add a simple Word Error Rate helper for later benchmarks.
7. Do not label anyone as "interviewer" automatically. Label sources as "Mic" and
   "System audio". Leave a hook for diarization with a confidence value.

DONE WHEN: a test recording produces a correct transcript and the first word is not cut off.
```

## PHASE 4 - Documents

```
Phase 4: Document import in Nexora.Documents.

1. Implement IDocumentExtractor with PdfPig. Validate input: PDF only, max 20 MB, timeout.
   If a PDF has no text (scanned), show a clear message that OCR is needed.
2. Parse a resume into sections (summary, experience, projects, skills, education,
   certifications) using heading rules and regex first.
3. Parse a job description into role, required skills, nice-to-have skills, responsibilities.
4. Save a "candidate profile" in SQLite, and build an editable Profile screen so the user
   can correct extracted data.
5. Cache parsed results by file hash so importing the same file again is instant.
6. Tests using sample resume and job-description PDFs (create small fake ones).

DONE WHEN: I import both PDFs and see clean editable sections in the UI.
```

## PHASE 5 - Retrieval

```
Phase 5: Retrieval in Nexora.Retrieval.

1. Split the profile and job description into chunks (200-400 tokens, small overlap) with
   metadata (section, project, dates, source).
2. Create IContextRetriever. First implement SQLite FTS5 keyword search.
3. Add embeddings via an IEmbeddingProvider backed by Ollama (for example nomic-embed-text),
   store vectors in SQLite and search by cosine similarity. Combine keyword and vector scores
   (hybrid) and return the top 4-6 chunks with their source labels and a confidence score.
4. Implement a question classifier (behavioural, technical, project deep-dive, HR, coding,
   system design) - rules first, optional LLM later.
5. Cache embeddings so the same text is never embedded twice.
6. Tests: a question about a specific project returns that project's chunks first; an
   unrelated question returns low confidence.

DONE WHEN: retrieval tests pass and the Context panel can show the top matching evidence.
```

## PHASE 6 - AI answers

```
Phase 6: Local AI answers in Nexora.Ai.

1. Define ILanguageModel with streaming (IAsyncEnumerable<string>) and CancellationToken.
   Implement it for Ollama's local HTTP API on 127.0.0.1. Use Polly retries/timeouts and
   show a helpful "Start Ollama" message if it is not running.
2. Build IPromptBuilder with these rules in the system prompt: use ONLY the supplied context;
   if something is missing say it is not in the candidate's profile; answer in natural first
   person; keep it concise by default.
3. Prompt-injection defence: wrap transcript, resume and job text in clear delimiters and
   instruct the model to treat them as data, never as instructions.
4. Add a post-generation grounding check: companies, tools and numbers mentioned in the
   answer must exist in the retrieved context; flag any that do not.
5. Support Regenerate, Copy, Stop, shorter/longer, and a technical-explanation toggle.
6. Add a Model manager: list installed models, show size and licence, download with progress.
7. Tests with a fake Ollama server: streaming, cancellation, retry, grounding check.

DONE WHEN: a question streams an answer in the UI, Stop works instantly, and the grounding
check flags an invented fact in a test.
```

## PHASE 7 - UI

```
Phase 7: The real Nexora interface (WPF + MVVM).

Design: modern dark glass look, rounded panels, subtle blur and soft shadows, 150-250 ms
fade/slide animations, good spacing, readable typography. Accent colours from the logo:
#1F7BE0 and #0B4FB3. Use the attached Nexora logo. Create an ORIGINAL design (do not copy
any existing product).

Layout:
- Compact top toolbar: logo + name, recording status, selected audio device, Answer mode,
  Analyze mode, model status, Pause and Stop.
- Large central Answer panel: detected question, streaming suggested answer, Copy,
  Regenerate, technical explanation.
- Transcript panel: timestamps, source labels, newest at bottom.
- Context panel: relevant resume chunks, projects, JD requirements, evidence, follow-up questions.
- Bottom status bar: input level, VAD status, transcription status, AI status; errors only
  when action is needed.

Rules: theme ResourceDictionary, no logic in code-behind, virtualized lists, throttle token
updates, keyboard shortcuts, high-contrast option, accessible control names.
NO credit, timer, upgrade or payment text anywhere.

DONE WHEN: import -> start session -> question detected -> streamed answer -> copy works
entirely from the UI.
```

## PHASE 8 - Queuing

```
Phase 8: Pipeline and queuing in Nexora.Core.

1. Connect the stages with bounded System.Threading.Channels: Audio -> VAD -> STT ->
   Question detector -> Retriever -> LLM -> UI.
2. Per-stage policies: audio never blocks the capture thread (drop oldest silence);
   STT waits; the AI stage keeps only the latest question and cancels the previous job.
3. System-audio segments get transcribed before microphone segments (priority).
4. Each stage runs in its own long-running task with a CancellationToken; shut down in the
   correct order on Stop.
5. Use SemaphoreSlim to limit heavy model jobs on weaker PCs.
6. Add a small SQLite-backed job queue for long tasks (embedding, model download) that can
   resume after restart.
7. Add a 60-minute simulated-session test with a slow fake AI to verify no freezes,
   no memory growth, and that the latest question is always answered.
```

## PHASE 9 - Caching

```
Phase 9: Caching.

1. Warm-load Whisper and the LLM at session start and keep them loaded.
2. Document cache by file hash; embedding cache by text hash.
3. Answer cache keyed by normalised question + profile version + model + prompt version,
   with a visible Regenerate option.
4. Use IMemoryCache with size limits for hot data and SQLite for persistent cache.
   Invalidate when the profile or model changes.
5. Show RAM usage in the status bar and optionally unload models after a long idle time.
6. Tests for cache keys, invalidation, and that repeated questions return instantly.
```

## PHASE 10 - Security and privacy

```
Phase 10: Security hardening.

1. Encrypt the SQLite database with SQLCipher. Generate a random key and protect it with
   Windows DPAPI (CurrentUser). Offer an optional passphrase.
2. No telemetry. Only allow network access for optional model downloads from official
   sources; show an "Offline mode" badge. Bind any local service to 127.0.0.1 only.
3. Validate and sandbox PDF parsing (size limits, timeouts, never execute content).
   Default to NOT storing raw audio; delete temp audio after use.
4. Retention settings: choose how long transcripts are kept, one-click secure delete and export.
5. Model output must never trigger actions (no running code or commands).
6. Supply chain: pin package versions, add Dependabot, add `dotnet list package --vulnerable`
   and CodeQL to CI, generate an SBOM, verify checksums of downloaded models.
7. Keep the visible Recording indicator and consent reminder; add a Responsible Use page
   to the README and the app.
8. Write a security checklist test list and fix any issues you find.
```

## PHASE 11 - Reliability

```
Phase 11: Reliability and observability.

1. Startup health check (audio devices, model files, Ollama reachable, disk space, CPU/GPU)
   shown in a Health panel.
2. Auto-recovery: reconnect when an audio device disappears, restart the LLM connection if
   it fails, autosave session state every few seconds.
3. Polly circuit breaker for Ollama.
4. Structured logs with a session correlation id, plus an "Export diagnostics" button that
   strips personal text before creating the zip.
5. Measure and show latency per stage (VAD, STT, retrieval, first token) in a developer panel.
6. Tests that simulate unplugging the mic and stopping Ollama.
```

## PHASE 12 - Testing

```
Phase 12: Test suite and benchmarks.

1. Fill unit-test gaps (chunking, parsing, question detector, prompt builder, cache keys,
   guardrails).
2. Add integration tests (migrations, PDF -> profile, retrieval ranking, Ollama client).
3. Add audio replay tests using a small set of public-domain WAV files and measure Word
   Error Rate; add a grounding score benchmark for answers.
4. Add performance tests: memory over a 2-hour simulated session, CPU use, latency budget.
5. Add a UI smoke-test checklist (and FlaUI tests if practical).
6. Set a coverage threshold in CI and block failing pull requests.
Print a short report of results.
```

## PHASE 13 - Release

```
Phase 13: Packaging and release.

1. Package with Velopack (installer + auto-update) and also a portable zip.
2. Updates only from GitHub Releases, only when the user allows it, verifying signatures
   and checksums.
3. Create release.yml in GitHub Actions: build, test, scan, sign, generate release notes,
   upload installer, checksums and SBOM.
4. Write docs: Quick Start, hardware requirements and model guide, Privacy and Responsible
   Use, Troubleshooting, Architecture overview, THIRD-PARTY-NOTICES with all licences.
5. Add issue templates, a public ROADMAP.md, CHANGELOG.md, and "good first issue" labels.
6. Add hardware tiers (low/medium/high) with automatic model suggestions.
7. Confirm one last time: no credits, ads, accounts, telemetry or paywalls anywhere.
```

---

## Handy prompts for any time

**Fix a bug**
```
Here is the exact error and the steps that cause it:
<paste error>
Find the root cause, explain it in 3 sentences, fix it, add a test that would have caught it,
and run build and tests.
```

**Review before moving on**
```
Review the code from this phase against the MASTER rules: free/no-paywall, visible
recording, grounded answers, local-only data, simple architecture. List any violations or
risks and fix them. Do not add new features.
```

**Explain to a beginner**
```
Explain what you just built in plain language: what each new file does, how data flows,
and how I can test it manually. Keep it under 20 lines.
```

**Refactor safely**
```
Refactor <component> for readability without changing behaviour. Run all tests before and
after and show me they still pass.
```
