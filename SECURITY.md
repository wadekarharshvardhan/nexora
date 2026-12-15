# Security Policy

## Local-First Privacy Guarantees

Nexora is designed as a local-first desktop application:

- Documents, audio streams, and transcripts remain on the user's machine unless explicitly exported or configured otherwise by the user.
- Transcripts and resume/document contents must never be written to application logs by default.
- Audio capture must always be explicitly initiated and visibly indicated to the user.

## Reporting a Vulnerability

If you discover a security or privacy vulnerability in Nexora (such as unintended network transmission, sensitive data logging, or local storage/encryption issues), please **do not** open a public issue with exploit details.

Instead, report it privately via GitHub Security Advisories on this repository so maintainers can investigate and release a fix before public disclosure.

Please include:

- A clear description of the issue and its potential impact
- Steps to reproduce the behavior
- Affected version or commit, if known
