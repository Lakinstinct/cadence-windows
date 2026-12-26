# The two ledgers, and why their counts are not comparable

Written 23 December 2026, after "is it ready with 100% parity" was answered with two different numbers from two files
in the same folder. They are not two estimates of one thing. They measure different things, and the smaller one is
currently unusable as a statement about the build.

## What each one is

| File | Rows | What a row is | What moves it |
|---|---|---|---|
| `UI-PARITY.csv` | 344 | One thing a person can see: a screen, a state, a control, a behaviour on screen | A test that asserts it, or a capture sheet somebody has read |
| `FEATURE-PARITY.csv` | 98 | One behaviour of the product, from the Mac's own feature list | A verification that it runs on Windows |

## The counts on 23 December, 11:40 PM

- UI: 243 DONE, 99 BUILT_UNVERIFIED, 2 NOT_STARTED (of 344). 70.6 per cent done on evidence.
- Feature: 6 DONE, 15 BUILT_UNVERIFIED, 77 NOT_STARTED (of 98).

Read together they say the app draws 243 proven things and has not started 77 features, which cannot both be true.

## What the 77 actually are, measured rather than assumed

Every NOT_STARTED row names where the behaviour lives on the Mac. Resolving those names against this repository:

| Class | Rows | What it means |
|---|---|---|
| The code is in the shared Swift core | 40 | `core/Sources/CadenceCore/...` holds it and the Windows build compiles that core. The row is a verification gap, not a build gap. |
| The code is the Mac's own app layer | 30 | `CadenceUI/`, `CadenceApp/`, `CadenceTokenSheet/`. Windows reimplements these in `Cadence.UI` C#, and most of them have a capture sheet today: Today, Log, Insights, Recap, Proof, Inbox, Plan sheet, Settings, First run. The row is stale, not a gap. |
| Neither | 7 | F-029, F-031, F-038, F-063, F-065, F-097, F-098. Each names a port-only path, a glob, or states that there is no code at all. These need a decision each, not a status. |

So 70 of the 77 name code that exists in this repository. That does not make them done - nothing about them is verified
on Windows - but it does mean "77 not started" describes the ledger's upkeep, not the product.

## The rule this file is asking for

A row moves on evidence, and only on evidence. `UI-PARITY.csv` already works that way and its number can be defended
row by row. The feature ledger should adopt the same rule:

- A core row moves when a test in the Windows job exercises the behaviour through the bridge, and the test's name is
  written into the row.
- An app-layer row moves when a capture sheet shows the thing and that sheet claims the row in its `Proves` list, which
  is the same wiring `check_ledger_wiring` already enforces for the UI ledger.
- A row that names no code moves only by a decision that says what it means now.

Until that is done, the honest number for "how complete is this build" is the UI ledger's: 243 of 344 on evidence, 99
built and waiting on a person to look at a sheet, 2 not started.

## What this file does not claim

It does not claim the 70 are working on Windows. It claims the code exists here, that the rows are unverified, and that
the count of 77 is a count of unverified rows wearing the wrong label. The verification work is unchanged by this
correction; only the number a person would read off the file is.

## How a row moves from a run, from 24 December

A row moves to DONE only on the harness's own `proven-rows.txt`, which is written beside the sheets and published in the
`captures` artifact of the run that drew them. That file names the row, the sheet and the sheet's size, and the run that
wrote it is cited in the row.

On 24 December the artifact could not be downloaded from the machine doing the work, because downloading one needs a
token, so forty-six rows were moved from the run's own published `verdict.txt` together with the claims as they stood at
that head. That file carries the same three facts and the rows name the run and the sheet, so the move stands. It is not
the route from now on: the next run's rows wait for whoever can fetch the artifact, and while they wait they are held
rather than marked.

Two rows were held on a reading that turned out to be wrong, and the correction is here because the mistake is one
anybody will repeat: CORE-UI-123 and UI-SET-01 claim a sheet named `settings-general`, and a search of the verdict for
that name finds nothing, which is what made them look unproven. The sheet is drawn by the scale sweep, and the sweep puts
the scale in the published name: run 51559187105's verdict carries `settings-general@1x`, `@1.25x`, `@1.5x`, `@1.75x` and
`@2x`, every one of them passed. There is no bare `settings-general` line to find, and there is no `settings-general-light`
or `-dark` - an earlier note said there was, and that note came from a cached copy of an older run's verdict rather than
from this run's file. Both rows moved on that run's published verdict with the rows around them, and the note on each says
where to look.

The lesson worth keeping: `raw.githubusercontent.com` served a stale `verdict.txt` hours after the branch was replaced, so
a verdict is read cache-busted or through the API, never from a plain raw URL whose content decides whether a row moves.
