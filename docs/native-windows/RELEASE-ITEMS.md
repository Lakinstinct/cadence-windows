# Release items

Open items between this milestone and a release. These are not failures of the milestone: they are the things a release needs that a parity
build does not, and they stay open here so a completion is never reported as though they were closed.

| Item | State | What closes it |
|---|---|---|
| Code signing | Open | An Authenticode certificate. The installer builds, installs, starts the installed shell, runs its own `--diagnostics` and uninstalls on a clean runner (run 50600787732), and the build prints `signed: False`, so a person sees a SmartScreen warning that no amount of testing here removes |
| Merge to `main` | Open, by rule | The owner's word. Work happens on a branch and reaches a version branch through a pull request; `main` moves only on release |
| An external security review | Open | A review by someone who did not write it. What the build enforces itself is in `SECURITY.md`: no telemetry (a test), no networking imports in either binary (a CI step on the built files), owner-only data folder, crash reports that never carry a secret |

## The pull request

The milestone reaches a version branch, not `main`. At the time of writing, `v1-one-tree` is an ancestor of the work branch, so the pull request
is a clean fast-forward: 93 commits, none behind.

- Head: `tidy`
- Base: `v1-one-tree`
- Title: `Windows parity milestone: the whole surface, drawn and proven`
- The body is the milestone's own record: run 51670909254 drew 226 sheets and passed 226, the suites pass locally (775 tests), the feature ledger
  is 64 done / 16 unverified / 18 not started, and every open row names the reason it is open.
