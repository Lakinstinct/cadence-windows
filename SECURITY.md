# Security

## Reporting

Open a private security advisory on this repository ("Security" then "Advisories" then "Report a vulnerability"). Please do not open a public
issue for a vulnerability. Include what you did, what happened, and the version or commit.

## What this app does with your data

- **It is local.** The store is a SQLite database under `%LOCALAPPDATA%\Cadence`. The app talks to the core over stdio and to nothing else.
- **No telemetry.** There are no analytics, no update check and no crash upload. This is not a policy that relies on good behaviour: a test
  fails the build if a shipped project references a package that collects or reports anything, or if a shipped source contains a type that could
  open a connection (`Cadence.Tests/NoTelemetryTests.cs`).
- **Crashes stay local.** A crash writes a report beside the log, and a test asserts the report never carries a secret.
- **No credentials in the store or the config.** Anything that needs a credential is kept by Windows, not by this app's files.
- **Owner-only files.** The data folder is created for the current user, and the app refuses to start rather than run with a folder it could not
  make owner-only.

## Supported versions

This is pre-release software. Only the latest commit on the version branch is supported, and fixes go forward rather than back.
