# Changelog

Every entry here is a change to this repository. The evidence column names the thing that proved it: a capture run's sheets, a test suite, or a
CI job. A change with no evidence is not listed as done.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

The Windows parity milestone. The ledger of every row, its status and the thing that proves it is `docs/native-windows/UI-PARITY.csv` and
`docs/native-windows/FEATURE-PARITY.csv`.

### Added

- **The whole surface, drawn.** Today, Log, Insights, Recap, Proof, Inbox, Settings, first run, the tray mark and its menu, the panel, the
  capture bar, the plan sheet and the wrap-up sheet. Evidence: run 51670909254 drew 226 sheets and passed all 226.
- **The Insights twin.** Every chapter has a chart and a table, one at a time, with a capsule that says which half you are not looking at.
  Evidence: `insights-chapters` and `insights-chapter-tables` in that run, looked at.
- **The capture bar grows as its chips wrap.** Evidence: `capture-bar-all-chips` in that run.
- **The kind chip cycles on a click**, and a chip given its facts after it was built repaints. Evidence: the chip sheets in that run, plus the
  repaint fix in this changelog's Fixed section.
- **Tray and panel.** The mark in its states from real state, the menu with the same items per day state, the panel's placement against each
  taskbar edge. Evidence: `tray-mark-ruler`, `panel-*` sheets and `StatusMenuTests`, `PanelPlacementTests`.
- **Notifications with four categories and their fallbacks**, saying why when the shortcut, the registration or the system's own setting is
  missing. Evidence: `NotificationDeliveryTests`, `NotificationReplyPlanTests`.
- **Six sounds with three levels**, rendered by this code rather than sampled. Evidence: `SoundRenderTests`, `SoundPolicyTests`.
- **Single instance and start at login.** A lock file per user session with a second launch asking the first to show itself, and a per-user
  Task Scheduler logon task. Evidence: `InstanceAndTaskTests`, `StartupTaskTests`.
- **No telemetry, and now a test that says so.** No analytics package may be referenced and no shipped source may contain a type that could open
  a connection. Evidence: `NoTelemetryTests`, proved both ways.

### Changed

- The pre-bundle gate grew from ten checks to twenty-two, and the local compile check now builds `Cadence.App` as well as the UI and the harness,
  because a compile error in the app cost a CI run while the gate stayed green.

### Fixed

- A chip built with its text and then given its family or its figure drew neither, and the sheet still passed because it asserted words. The
  setters repaint now, and the row stays unverified until a run draws the dot.
- `Cadence.App/CaptureBarWindow.cs` did not compile against `SizeInt32`; the app is now part of the local check.
- The resize needle reads the window's position and its size as two values, so the bar's top edge is held where the Mac holds it.

### Security

- No telemetry, no update check and no crash upload, which is the Mac's promise in `docs/PRIVACY.md`. Crash reports stay beside the log and are
  tested never to carry a secret. Credentials never go in the config or the store.

## [0.1.0]

The first commit that builds: the solution, the bridge to the Swift core, the design tokens and the harness that draws the sheets.
