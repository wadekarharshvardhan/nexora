# Contributing to Nexora

Thank you for your interest in contributing to Nexora!

## Ground Rules

- **Free & Open Source:** Contributions must preserve Nexora's 100% free, ad-free, telemetry-free, local-first nature.
- **Transparent Recording:** Never introduce hidden, covert, or background audio capture.
- **License Compatibility:** Prefer MIT, Apache-2.0, or BSD-licensed dependencies. Discuss any new NuGet package before introducing it.
- **Keep It Modular:** `Nexora.Core` must stay free of UI or hardware dependencies.

## Development Workflow

1. Fork the repository and create a branch from `main`.
2. Ensure all projects build cleanly with warnings treated as errors:
   ```powershell
   dotnet build
   ```
3. Add or update unit tests for your changes and verify all tests pass:
   ```powershell
   dotnet test
   ```
4. Follow the rules in `.editorconfig` and keep methods small, clear, and well-commented.
5. Open a pull request describing what changed and why.
