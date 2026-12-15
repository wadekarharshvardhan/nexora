# Nexora

Nexora is a free, open-source, local-first Windows desktop application for interview preparation, mock interviews, and permitted interview assistance.

## Principles

- **100% Free & Open Source (MIT):** No credits, subscriptions, ads, paywalls, usage limits, forced accounts, or telemetry.
- **Local-First Privacy:** Documents, audio, and transcripts stay on your machine unless you explicitly choose otherwise.
- **Transparent Recording:** Audio capture always displays a clear visible recording indicator, includes a first-session consent reminder, and supports a practice-only mode.
- **Grounded Answers:** Responses are grounded strictly in your resume, projects, and job description. Missing information is called out honestly rather than invented.

## Solution Structure

- `src/Nexora.App` — WPF desktop application (`net10.0-windows`)
- `src/Nexora.Core` — Shared domain models and module interfaces (`net10.0`, no UI or hardware dependencies)
- `src/Nexora.Audio` — Audio capture and voice activity detection
- `src/Nexora.Speech` — Local speech-to-text transcription
- `src/Nexora.Documents` — Document parsing and chunking
- `src/Nexora.Retrieval` — Local context retrieval
- `src/Nexora.Ai` — Local language model integration
- `src/Nexora.Data` — Encrypted SQLite persistence
- `tests/*` — Unit test projects for each module

## Prerequisites

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/)

## Build & Test

```powershell
dotnet restore
dotnet build
dotnet test
dotnet run --project src/Nexora.App/Nexora.App.csproj
```

Logs are written to `%LocalAppData%\Nexora\logs`. Transcripts and document contents are never logged by default.
