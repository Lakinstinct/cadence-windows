## What this changes

## Why

## Evidence
- Run id and the sheets that drew (and were looked at):
- Tests: which suites, how many, and whether they ran here or in CI:
- Ledger rows that move, and rows that stay open with the reason:

## Checks
- [ ] `python3 tools/pre-bundle-check.py` is clean
- [ ] the local compile check builds the app, the UI and the harness
- [ ] no expectation was edited to make a test pass, or the change says so and cites the Mac
- [ ] nothing here narrows, skips or weakens a check
- [ ] no secrets, tokens, real paths or real data, including in fixtures and screenshots
