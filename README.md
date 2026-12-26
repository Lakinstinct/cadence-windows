# Cadence for Windows

[![The whole build](https://github.com/Lakinstinct/Cadence-winV2/actions/workflows/windows-build.yml/badge.svg?branch=trial-rebase)](https://github.com/Lakinstinct/Cadence-winV2/actions/workflows/windows-build.yml)

<img src="docs/screenshots/marks-light.png" alt="The Cadence mark" width="180">

A native Windows build of Cadence, built to full parity with the macOS app.

The macOS app is the reference: the same workflow, the same screens, the same behaviour. Where this build and the Mac
disagree, the Mac is right and this is the bug. The reference is the public repository
[`ashwingopalsamy/Cadence`](https://github.com/ashwingopalsamy/Cadence), Apache-2.0, pinned at
`b720f224d4eee5b8f86fed16e295df8359684be5`.

Nothing here is a web wrapper. It is a native Windows application, and it is built to match the Mac screen for screen
rather than to approximate it.

## Where this branch stands

`tidy` is the version branch, and the open pull request from it targets `v1-one-tree`. That base is stale: it does not carry
this branch's Mac reference fix (commit `4ec5642`, which makes a missing reference a warning and takes the verifier from
this tree) or the data-portability DTOs (commit `bf8a8c6`). A run against that base therefore fails on jobs that have
nothing to do with this branch's code, and it will keep failing for that reason until the base moves.

The evidence for this branch itself is the run on its own head: run
[`51903388005`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/51903388005) on `fef81c2`, all nine jobs green,
the Swift core on Windows and the installer included. Run
[`51908147762`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/51908147762) on `2f5f689` is the same: all nine
jobs green, with 228 sheets drawn and 228 passed.

Merging to `main` is the owner's decision. Nothing here retargets or merges the pull request.

## What it does

A private, local record of a working day, and the evidence that the day happened.

- **Today** is the day at a glance: the plan, what has been logged, the metrics with a table twin, and the state the day is in, including
  every way the store can fail.
- **Log** is everything, in order: entries grouped by day, searchable, filterable by source and by how it was learned, with each entry's
  versions kept.
- **Insights** is nine chapters over weeks, months and cycles, each as a chart and as the table it came from, one at a time.
- **Recap** is the story of a range in five frames, with the month cycle and the one-to-one frame.
- **Proof** is a range you can hand to someone: the coverage, what the record shows, the codes to check it against, and an export the Mac's own
  verifier accepts.
- **Inbox** holds what the collectors propose, and nothing is written until you accept it.
- **Settings** is eight panes, and every row drives a real change.
- **The tray, the panel and the capture bar** are the parts you use without opening the window: the mark in its states, a menu that follows the
  day, and a bar that takes a line from anywhere with a hotkey.
- **Nothing leaves the machine.** No analytics, no update check, no crash upload, and a test fails the build if a shipped project ever gains a
  package or a type that could open a connection.

## Screenshots

Every picture below is a capture from this repository's own harness, drawn in CI by run
[`51670909254`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/51670909254) from `f12448c`. None of them is a mock-up, and the sheet
each one comes from is named so it can be found in the run's captures.

| | |
|---|---|
| <img src="docs/screenshots/today-populated.png" alt="Today" width="420"> | <img src="docs/screenshots/log-entries.png" alt="Log" width="420"> |
| **Today**, from the core's own DTO: the plan, what was logged, the metrics and their table twins. Sheet `today-populated`. | **Log**, grouped by day with the filters above it. Sheet `log-entries`. |
| <img src="docs/screenshots/insights-chapters.png" alt="Insights" width="420"> | <img src="docs/screenshots/recap-hub.png" alt="Recap" width="420"> |
| **Insights**, nine chapters, each with its chart and the capsule that shows the table instead. Sheet `insights-chapters`. | **Recap**, the hub the story starts from. Sheet `recap-hub`. |
| <img src="docs/screenshots/proof-cards.png" alt="Proof" width="420"> | <img src="docs/screenshots/panel-in-rhythm.png" alt="Panel" width="420"> |
| **Proof**, a range ready to hand over, with the codes to check it. Sheet `proof-cards`. | **The panel**, opened from the tray: today's plan and what has been logged. Sheet `panel-in-rhythm`. |
| <img src="docs/screenshots/capture-bar.png" alt="Capture bar" width="420"> | <img src="docs/screenshots/wrapup-ready.png" alt="Wrap-up" width="420"> |
| **The capture bar**, taking a line from anywhere. Sheet `capture-bar`. | **The wrap-up sheet**, which closes the day. Sheet `wrapup-ready`. |

## What is in the tree

One tree. The interface and the engine are in this repository together: the shell, the design system, the contracts, the
bridge and the Swift core are built by one workflow from one checkout, with nothing fetched from another branch. The
`.NET` projects are in `Cadence.Windows.slnx`; the Swift package is in `core/`.

| Path | What it is |
|---|---|
| `Cadence.App` | The native shell: WinUI 3, no WebView and no browser control of any kind. |
| `Cadence.CoreBridge` | `ICadenceBridge` over a named pipe, JSON-RPC 2.0, one object per line. |
| `Cadence.Platform`, `Cadence.Security`, `Cadence.Diagnostics` | Folders and their access rule, the log, the crash report, settings, the single-instance guard, startup and hotkeys. |
| `Cadence.Collectors`, `Cadence.Presence` | Collector approval, and the Windows idle clock. |
| `Cadence.UI`, `Cadence.DesignSystem`, `Cadence.Capture`, `Cadence.Preview`, `Cadence.UI.CaptureHarness` | The interface: the design system, the shared controls, the capture library that rasterises the mark, the preview host and the harness that captures it. All of it is in this tree. |
| `core/` | The Swift core the app runs: the Mac's own `CadenceCore`, `CadenceIngest`, `CadenceLogic` and `CadenceMCP` and the `cadence` CLI, ported. |
| `docs/native-windows/` | The plan, the parity inventories, the audits and the decisions, each with its evidence. |

## Status, with the evidence for each line

A line appears here only when something backs it: a green run, a committed capture, or a named passing test.

| State | What is proven | Evidence |
|---|---|---|
| Shell | Compiles on Windows, starts, builds its store, log, settings, single-instance guard and bridge, shows its window and stays up | Run [`50547089177`](https://github.com/Lakinstinct/cadence-windows/actions/runs/50547089177), jobs "Portable projects and their tests" and "The native shell", every step green; window `hwnd=0x3008C visible=True` |
| Shell | No browser control ships beside it | Same run, step "The shell carries no browser control"; `build/NoBrowserPayload.targets` drops the loader the Windows App SDK carries |
| Core | The Mac's core is in `core/` and its store schema is byte-identical to the Mac's | `docs/native-windows/CORE-PARITY-AUDIT.md`, files compared against `b720f224` |
| Core on Windows | The whole package builds on Windows, the bridge answers a call there, and the package's own harness passes there | Run [`50566984657`](https://github.com/Lakinstinct/cadence-windows/actions/runs/50566984657), job "The Swift core on Windows": steps "Build the core and the CLI on Windows", "The bridge answers a call on Windows", "Keep the core's binary for the installer" and "The bridge harness on Windows" all green, on `windows-2022` with Swift 6.2 from swift.org's installer. The image is `windows-2022` because `windows-latest` cannot host this compiler: its MSVC 14.52 STL refuses Swift 6.2's clang with `error STL1000: Unexpected compiler version, expected Clang 22 or newer`, which the same run proves in the job "The Swift toolchain on windows-latest" |
| Installer | A per-user installer builds, installs silently, starts the installed shell, and removes itself and the product again, on a clean runner | Run [`50600787732`](https://github.com/Lakinstinct/cadence-windows/actions/runs/50600787732), job "The installer", every step green: it publishes the shell self-contained, writes the bill of materials, builds the NSIS installer, installs it into a temporary folder, checks `Cadence.exe` and `cadence-core.exe` are both there and are not the same file, runs the installed shell's own `--diagnostics` startup chain, and uninstalls, with the install trace, the installed listing and the diagnostics report kept as artifacts. Nothing is signed: the build prints `signed: False` |
| Upgrade | Installing a newer build over an older one replaces the program and leaves the person's data alone, and going back to the older installer does the same | Run [`50611533576`](https://github.com/Lakinstinct/cadence-windows/actions/runs/50611533576), job "The installer", step "Install over an earlier version, and roll back": installs 1.0.0, puts 1.0.1 over it, installs 1.0.0 again, and uninstalls, checking at each move that the recorded version follows and that a marker written into the store is still there. The two versions are the same build with a different version string, so this proves the install-over path and the store promise, not a difference between releases |
| One tree | The shell, the design system, the contracts, the capture library, the bridge and the core's C# side build and test as one solution from one checkout, and the Swift core's whole suite runs on Windows as well as Linux | Run [`50631387054`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50631387054) on `f4fea8e`: all seven jobs green - the whole solution, the native shell, the Swift core and its tests, the Swift core on Windows (the suite, unfiltered, including the ledger conformance kit's three digests and the 25 Mac proof fixtures), both toolchain jobs and the installer. The same suite's Linux half passed in run [`50617469428`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50617469428) |
| The screens | The window frame, Today, Log, Inbox, Settings, Insights and Proof are drawn from the core's own DTOs, and the capture harness renders every sheet without an exception | Run [`50717274248`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50717274248) on `cb55369`: all eight jobs green - both toolchains, the Swift core and its tests on Linux, the whole solution built and tested as one tree, the Swift core on Windows, the budget job, the native shell and the installer. The capture step draws every sheet, the Log's five and Proof's two among them; the run before it, [`50703509965`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50703509965) at `3de886e`, opened "all 37 sheets drawn" and was the first fully green run in this project |
| The screens | The window frame and Today are drawn from the core's own DTO, and the app opens on them | Run [`50649454798`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50649454798) on `cac8477`: all seven jobs green. The shell links against `Cadence.UI`, produces `Cadence.exe`, and the installer builds and installs it. The captures are rendered by the harness in the same workflow from `ecf47e3` onward |
| Network isolation | The core binary and the shell binary both import no networking library, checked by `dumpbin /imports` on the runner | Run [`50615551729`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50615551729), job "The Swift core on Windows" step "The core imports no networking symbols" and job "The native shell" step "The shell imports no networking symbols", both green on `cadence.exe` and `Cadence.exe` against the banned list in `SECURITY-MODEL.md` S-02. This is the import table, not a packaged isolation proof: S-01 is still open |
| Proofs | A proof written by this core is accepted by the Mac's own verifier | `docs/native-windows/PROOF-COMPATIBILITY.md`: `tools/verify_proof.py` prints `RESULT PASS`; the file is committed as `docs/native-windows/proof-sample-windows.json` |
| Tempo | The rasteriser draws all 49 poses and is measured against the Mac's own 196 reference images | `Cadence.TempoCompare` against the references at `b720f224`: 0 matched, 176 compared, differing share median 1.31 per cent against the Mac's own resampling floor of 1.31, mean channel 25.7 against 16.7, 99.9 per cent of differing pixels on an edge in the reference, no comparison improved by any whole-pixel shift, and 108 differing pixels where the reference is locally flat out of 113,652. Run on the workspace SDK in seven seconds; the same harness runs in CI as "Tempo against the Mac's references, reported not gated" |
| Tempo | The gesture is the Mac's own motion, and it is pinned | `Cadence.DesignSystem/Tempo/TempoMotion.cs` and `TempoMotionTests`: the clock, the six moves, the four CSS cubic-bezier curves and the bubble, with every expected value worked out from the Swift by hand rather than by the code under test. Held and Reduce Motion are the same nil elapsed time, which is why the held measurement did not move when the gesture was wired. A filmstrip of one gesture at five moments is written by `Cadence.TempoCompare` |
| Recap | A story frame carries everything the story draws | `core/Sources/CadenceBridge/Contract.swift` sends the headline and paragraph apart, the deep world's name, background and ink, the delivered titles and each tile's style; `RecapFrameDto` reads them as optional fields; two wire tests in `Cadence.Tests` pin the keys against the bridge's own `JsonSerializerOptions` rather than a copy of them |
| Tests | The portable suites pass, and the app, the UI and the harness all type-check against the real SDK without a Windows desktop | 775 tests on the local SDK at `3fd3f27`: 600 in `Cadence.DesignSystem.Tests`, 157 in `Cadence.Tests`, 18 in `Cadence.Contracts.Tests`, none failing. `tools/winui-check/compile.sh` builds `Cadence.App`, `Cadence.UI` and `Cadence.UI.CaptureHarness` against the SDK, which is the check that would have caught the `CS1061` in `CaptureBarWindow.cs` before a run did |
| The tree | Every commit on `v1-one-tree` compiles and passes on the runner | Run [`50767290456`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50767290456) green on `4fe002f2`: the whole solution built and tested as one tree, the Swift core on Windows, the native shell, Tempo against the Mac's references and the core's budget suites. Run [`50771662494`](https://github.com/Lakinstinct/Cadence-winV2/actions/runs/50771662494) green in full on `5947553`, the installer included |
| Proofs | The core makes a proof on the runner, and the Mac's own verifier accepts it there | Run [`50559326563`](https://github.com/Lakinstinct/cadence-windows/actions/runs/50559326563), job "The Swift core and its tests", step "Make a proof with this core and verify it with the Mac's own verifier": the step wrote its proof and the verifier printed `RESULT  PASS: the chain is complete and in order, and every item, seal and witness matches it`. The same job builds the core and the CLI and runs the whole suite before it |
| Bridge | The core answers the shell's whole contract over the pipe protocol, and pushes store changes on the same connection | Run [`50563898673`](https://github.com/Lakinstinct/cadence-windows/actions/runs/50563898673), job "The Swift core and its tests", step "The bridge harness": 44 checks, `ALL PASS`, driving the real method table through the real protocol against a real store. All 49 calls plus the change stream's two notifications are answered; `docs/native-windows/BRIDGE-DESIGN.md` lists them and names what each one delegates to |
| Backups | Written, listed, verified, and retained as 14 daily plus 8 weekly | `CORE-PARITY-AUDIT.md`, the behaviour harness run: 30 days of backups keep 17, the newest 14 plus weekly older ones |
| Day mechanics | A day seals with its counts and streak, and reopens with the seal it replaces | Same harness run: `SealResult` and `ReopenResult` printed in `CORE-PARITY-AUDIT.md` |
| CLI | Every one of the Mac's 54 command names exists, `--json` is the Mac's own `Output.swift` | `docs/native-windows/CLI-PARITY.md`; the CLI is built and exercised in the CI job "The Swift core and its tests" |

The screens, the tray, the design system and the charts have their own record, row by row: `docs/native-windows/UI-PARITY.csv` names each
one, its status and the sheet or test that proves it, and run 51670909254 drew 226 sheets and passed all 226. The release (item 18) waits on a
code-signing certificate.

## Building it

The installer is `Cadence.Installer`: `build.ps1` publishes the shell, copies the native runtime the CLR needs beside it,
writes the bill of materials, and calls NSIS. It installs into `%LOCALAPPDATA%\Programs\Cadence` with no administrator,
and the core lands there as `cadence-core.exe` rather than `cadence.exe`, because Windows does not tell that apart from the
shell's own `Cadence.exe`.

The shell needs the .NET 10 SDK and Windows; the WinUI XAML compiler is a Windows executable, so the shell is built on a
Windows runner rather than anywhere else. The core is built on `windows-2022`, not `windows-latest`: the core compiles C++
(swift-crypto's BoringSSL), and `windows-latest` carries Visual Studio 18 with the 14.52 MSVC STL, whose `yvals_core.h`
requires Clang 22 and refuses the clang in Swift 6.2 with `error STL1000`. `windows-2022`'s 14.4x STL has no such
requirement, and run `50566984657` proves both halves of that.

```sh
dotnet build Cadence.Tests/Cadence.Tests.csproj -c Release      # the portable half and its tests
dotnet test  Cadence.Tests/Cadence.Tests.csproj -c Release
dotnet build Cadence.App/Cadence.App.csproj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64
```

The core needs Swift 6.2. It builds on Linux and Windows from one manifest, with a vendored SQLite and a Credential
Manager shim for Windows:

```sh
swift build --package-path core -c debug
swift test  --package-path core
```

`core/README.md` records the one machine-specific trap: a second `swift build` in a warm `.build` on this project's build
box hangs, so the CLI is built on the runner instead.

## CI

`.github/workflows/windows-build.yml` has six jobs: the portable C# projects and their tests on `windows-latest`, the
native shell on `windows-latest` (build, no browser payload, `--diagnostics --window`, a real launch, the log kept as an
artifact), the Swift core on `ubuntu-22.04` (build, the whole suite, then a proof verified by the Mac's own
`tools/verify_proof.py` at the pinned commit), the Swift toolchain on both Windows images (install it, then compile one
C++ translation unit, which is the pairing the core actually needs), the Swift core on `windows-2022` (build, a real bridge
call, the binary kept as an artifact, then the harness), and the installer on `windows-latest` (build it, install it
silently, run the installed shell's own `--diagnostics`, uninstall it). Every failure writes an `::error::` annotation with
its cause, because the run log needs repository admin and the annotations do not.

## Licence

The Swift core and the macOS reference are Apache-2.0. `core/LICENSE` and `core/NOTICE` are the upstream project's, and
`docs/native-windows/NOTICE-DEVIATIONS.md` records every place this build differs from the Mac on purpose.
