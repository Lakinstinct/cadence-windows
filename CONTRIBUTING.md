# Contributing

This build follows one rule above the rest: the macOS app is the reference. Where this build and the Mac disagree, the Mac is right and this is
the bug. The reference is pinned at `b720f224d4eee5b8f86fed16e295df8359684be5` in
[`ashwingopalsamy/Cadence`](https://github.com/ashwingopalsamy/Cadence).

## Build and test

```
dotnet build Cadence.Windows.slnx -c Release
dotnet test Cadence.DesignSystem.Tests/Cadence.DesignSystem.Tests.csproj -c Release
dotnet test Cadence.Tests/Cadence.Tests.csproj -c Release
dotnet test Cadence.Contracts.Tests/Cadence.Contracts.Tests.csproj -c Release
swift test --package-path core --skip BudgetTests
```

The native shell needs Windows with the Windows App SDK. `tools/winui-check/compile.sh` type-checks the UI, the harness and the app against the
real SDK without a Windows desktop, which is the fastest way to find a mistake that would otherwise cost a CI run.

## The gate, before every bundle

```
python3 tools/pre-bundle-check.py
```

It checks the things a compiler cannot: that a claimed row names a sheet and the sheet names the row back, that the expectations are the Mac's
numbers, that the ledger and the harness agree. A red gate means the bundle does not go.

## What a pass means here

- A row is done when the thing a person would see is produced and proven. A sheet that drew and passed is proof only after its picture has been
  looked at.
- A run's result comes from its own conclusion and its per-sheet lines, read cache-busted. A green job is not a green run.
- Never edit an expectation to make a test pass. If an expectation is wrong, say so in the commit and in the pull request, with the Mac's source
  for the right number.
- Never skip, narrow or weaken a check. A check that cannot be met is a row that stays open with the reason written on it.

## Branches and pull requests

Work happens on a branch, never on `main`. A milestone goes to a version branch with its README; `main` moves only on release, and only with the
owner's word. Every change arrives as a pull request with the evidence in it: the run id, the sheets that drew, the tests that passed, and what
did not.

Commits say what changed and why, and they name the evidence. Small commits, batched into one bundle per milestone.

## Data

This repository is public. No secrets, no tokens, no real paths, no real people's data, not in code, not in fixtures, not in a screenshot. The
sheets are drawn from a fake bridge for exactly this reason.
