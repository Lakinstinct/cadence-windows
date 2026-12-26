# Open rows

Every row that is not done, in its own words, with what would close it. This file is what the completion report reads from: a row that cannot be
shown here is named rather than ticked, because a tick nobody can check is worse than an open row.

At this writing: UI 295 done / 49 open of 344, features 65 done / 33 open of 98.

## The split the completion report uses

**Moved on the run's own artifact** - the sheet drew, the requirement is asserted, and proven-rows.txt carries the row.

**Waiting on a run** - the assertion exists and the row is wired to the sheet that will prove it.

**Cannot be shown here, and named as such** - the claim is about what Windows or a person does, not what a sheet draws:

- The tray's own acts: the icon added with NIM_ADD, a left click opening the panel, a right click opening the menu, the menu's items, the icon
  returning after an Explorer restart, the panel placed from the icon's rect, the tooltip read aloud. What closes them: a desktop session with a
  real notification area, which this harness does not have.
- UI-TRAY-06, the rounded selection highlight behind the icon: Windows draws it and an app cannot suppress or style it. Nothing closes it; it is a
  platform difference, and the one row here that is impossible rather than unproven.
- UI-TRAY-17, the mark at 175 per cent scaling: a person looking at the tray and saying whether the softness is acceptable.
- A hotkey firing from another app, a logon task firing at a real sign-in, a toast actually appearing: a desktop session per item.
- A screen reader reading a chart, Windows' own focus ring, a person tabbing the window: a person, or UI automation this harness does not have.
- The floating shadows on the panel and the capture bar: the sheets prove the width and the corner, and no check can name a soft shadow on a light
  canvas without becoming a picture of one machine's compositing.

**Held by a source check rather than a picture** - a gate check fails the bundle if the code stops doing the thing, and the row says which check.

**A check the project cannot make from this machine** - the feature rows that want a Swift run, a macOS comparison, or a real Claude Code session
against the Windows binary. Each says which.

## Every open row, in its own words

| Row | What it claims | What is left |
|---|---|---|

| F-001 | Append-only event ledger with per-event hash chain and prev pointer | LedgerTests.swift runs in the Windows core job; the byte-for-byte rebuild comparison between a macOS and a Windows run has not been made |
| F-004 | Projection rebuild reproduces tables exactly | ProjectionTests.swift runs in the Windows core job; a cross-platform rebuild diff has not been made |
| F-005 | SQLite WAL store with busy_timeout 3000 and foreign keys on | Not asserted, and the reason the row stays open: the row asks for five processes writing at once, and no test starts five. |
| F-006 | Schema migration with newer-schema refusal | SchemaTests.swift runs in the Windows core job; opening a newer store with an older binary is not asserted |
| F-009 | Origin set once and never changed | What would close it: an assertion in the core that reads an entry's origin before and after an edit and compares them, which wants a Swift run to prove and has not been made. |
| F-010 | Actor attribution (app cli mcp hook collector import) | Core tests assert actors per event type; the Windows bridge writes actor app and that path is covered by Cadence.Tests, not by a per-type table |
| F-011 | Config load validate and atomic write with owner-only permissions | ConfigTests.swift runs in the Windows core job; the NTFS ACL readback showing only the current SID has not been made |
| F-012 | Data folder layout (db spool jobs inbox exports backups logs) | The seven folders are created by the shell and covered by Cadence.Tests; no listing has been compared to the Mac's |
| F-013 | Store change detection and observation | StoreChangeDetectorTests.swift and StoreObserverTests.swift run in the Windows core job; the under-250 ms UI update has not been measured |
| F-029 | Plan edit and move (added by the Windows port) | Command tests plus a ledger diff against a manual sequence |
| F-031 | Suggestions from collectors (PRs waiting reviews tickets touched) | Seeded store produces the documented suggestion set |
| F-038 | Presence spool import into SQLite with no duplicates | Import the same spool twice and assert one set of spans |
| F-053 | MCP server over stdio with 9 tools 2 resources 3 prompts and both protocol revisions | CadenceMCPTests runs in the Windows core job; no real Claude Code session has been run against the Windows binary |
| F-054 | The cadence CLI with 56 declared command names | CLI-PARITY.md lists 54 of 54 Mac command names and 11 additions; the CLI suite runs in the Windows core job; a command-by-command runtime comparison has not been made |
| F-055 | Exit codes 0 1 2 3 4 | The CLI suite asserts exit status 2 in AuditTests.swift and others; not one test per code for all five |
| F-058 | Cross-platform proof compatibility in both directions | The other direction has not been run |
| F-060 | OS-enforced network isolation for the app | Packaged app attempts a connection and fails; recorded with the method used |
| F-063 | Credential handling: no tokens in config or the store | Set read and delete a credential; assert it is absent from the store file |
| F-064 | Local export and deletion of all data | Export a proof and a JSON dump; delete and assert the folder is empty and the app recovers to first run |
| F-065 | No telemetry and no crash upload | The half that is not proven is the network capture during a full session, which needs a Windows session with a packet capture around it; the build has no client to capture, but 'nothing to capture' is not the same as a capture that came back empty. |
| F-066 | Sensitive redaction: project aliases counts not titles in notifications | Notification payload inspection shows no titles by default |
| F-067 | Single-instance enforcement and second-launch activation | InstanceAndTaskTests: the first launch holds the session and a second does not, the lock is released when the first goes, and now also that a second launch asks the first to show itself - the test follows the shell's own order, the first instance holds the lock and waits on the named event, the second acquires, finds the lock taken, calls |
| F-070 | Dependency injection and navigation | Startup test that resolves every service and navigates to each section |
| F-071 | Tray mark with 24 states from real state | Drive all 24 states from a real store and capture the icon |
| F-073 | Panel 340 wide with plan first log field and one action | Panel opens under 150 ms with the documented day table |
| F-074 | Capture bar with global hotkeys and chip editing | Hotkey fires from another app; chips parse and save |
| F-075 | Window with five sections Inbox and Settings | Each section loads real data; keyboard navigation |
| F-078 | Start at login | Register query and remove; task fires at a real sign-in |
| F-080 | Motion timings and Reduce Motion | Timing assertions and a reduce-motion pass |
| F-090 | Inbox screen | Accept edit dismiss and accept all |
| F-095 | Tempo composed from the day with 40 plus poses | Pose per state asserted; uniqueness check |
| F-097 | Doctor health checks | Doctor output on a clean machine lists every check |
| F-098 | Update check and in-app update | Update from N-1 to N with the store untouched and a rollback path |
| CORE-UI-025 | Hover | What a still cannot show is a pointer resting on the icon to raise the tooltip at all. |
| CORE-UI-028 | Increase contrast | What no sheet can show is the tray icon under Windows' contrast theme: that is a setting on a real machine, and the row closes on one. |
| CORE-UI-044 | Save | What a still cannot show is the sound, and a real machine is where that is heard. |
| CORE-UI-120 | Export and check | What a still cannot show is the picker: a file dialog is Windows', not a window the harness draws, so the row closes on a desktop where someone picks a folder. |
| CORE-UI-122 | Check a file | What a still cannot show is the picker, for the same reason as CORE-UI-120. |
| CORE-UI-140 | Plan reminder | What is left is a real desktop: a toast appearing at the planned time, which the delivery tests themselves describe in TheHandoverNamesWhatARealMachineHasToProve. |
| CORE-UI-141 | Wrap-up reminder | What is left is a real desktop with notifications on and the clock at the wrap-up time. |
| CORE-UI-142 | Source behind | What a still cannot show is the failure itself: the row closes on a machine where a collector is made to fail, which is the same desktop handover the other notification rows name. |
| CORE-UI-152 | Reads over 100 ms | Fault injection with a slow store |
| UI-A11Y-01 | Every menu-bar state has a voice line, announced politely only when the words change | What a still cannot show is a screen reader reading it, or the absence of a flicker as the day is re-read. |
| UI-A11Y-06 | Every animation drops to its end state; Tempo holds still | What a still cannot show is the setting being on: a person turns Reduce Motion on in Windows and watches the window, which is the other half. |
| UI-A11Y-07 | Charts read as a sentence and every figure is in the table twin | Stated as a desktop item, with the half that a sheet does cover named. |
| UI-A11Y-08 | Full keyboard operation with visible focus | What is left is a person tabbing through the window. |
| UI-CAP-01 | 620 wide floating glass bar, corner 24, shadow, 48 pt margin around it for the shadow | The row waits on that, not on a run. |
| UI-CAP-02 | Opens on the working screen, takes the keyboard without bringing Cadence forward | What a still cannot show is the other application staying where it was while the bar takes the typing: that is a desktop act. |
| UI-CAP-05 | The kind chip cycles; every other chip edits inline | Half built on 25 December, half blocked on the contract, and the row now says which is which. |
| UI-CAP-13 | Return saves and closes; Ctrl+Enter saves and keeps open; Tab and Shift+Tab move chips; Backspace on empty rem | What would close it: the core sending each chip's range in the parse answer, then the same two rules ported beside CaptureBar.Next. |
| UI-CAP-14 | The bar grows downward only while open, so its top edge never moves | What is left is a real window: the bar with a line long enough to wrap its chips, watched growing rather than read about. |
| UI-INSIGHT-15 | Nothing under 100 ms; skeleton lines after that | What a still cannot show is the timing: a frame is either before the placeholder or after it. |
| UI-LOG-11 | Left and right arrows step the day on Today and page a recap; the Log answers no arrow, as the Mac's does not | What the row's claim really covers is two surfaces that do have the keys: Today's stepping, held by gate check 13 with DayBrowser's eight tests under it, and the recap's paging, which is UI-RECAP-02's row. |
| UI-NOTIF-03 | Counts only by default, never titles | A sheet cannot carry it either: the body is a string the core sends, so a picture of a toast would prove the core's answer on the day it was taken, not the rule. |
| UI-NOTIF-04 | The app icon | Neither is done, and the row says so rather than claiming the asset as evidence for the drawing. |
| UI-NOTIF-05 | No streak, no nag, no time-sensitive level | The row waits on the artifact that shows those three passing. |
| UI-PANEL-01 | 340 wide glass panel, corner radius 24, floating shadow | What nothing asserts: the floating shadow, which is in the state's own words ('340 wide glass panel, corner radius 24, floating shadow') and which no check can name on a light canvas without becoming a picture of one machine's compositing. |
| UI-PANEL-02 | Non-activating: typing works without pulling the editor forward | What a still cannot show is the click: whether typing lands in the panel while the editor behind it keeps the foreground is a fact about a desktop, and the row closes on one. |
| UI-PANEL-03 | Created at launch and kept warm, opens in under 100 ms | The hundred-millisecond budget is the Mac's number and nothing here measures it - a stopwatch on a real machine is what would close that half, and the row says so rather than claiming a number nobody took. |
| UI-PANEL-04 | Closes on Esc or a click outside; a click on the mark is the item's own toggle | What is left is a person clicking away from an open panel. |
| UI-PANEL-05 | Tempo at 44 pt, hidden when Tempo is off or discreet | What would close it is a real display showing the figure at 44 points with the setting off, on and in discreet mode. |
| UI-PANEL-20 | Typing logs; up and down move; space ticks; Ctrl+Enter the action; Ctrl+O opens Cadence; Esc closes | What is left is a person pressing the keys: a still frame cannot show that Up moved the ring. |
| UI-PANEL-21 | The 8 rows of the panel table (first run, morning, in rhythm, wrap-up, nothing logged, sealed, day off, paused | The state text is what a reader should check against the sheets, and each panel sheet asserts its own state's words rather than a shared list. |
| UI-PANEL-23 | Focus ring on every control, 2 pt in focus colour | A person tabbing through the window sees Windows' ring; that is the difference, stated. |
| UI-PANEL-24 | VoiceOver announces Done, 3 of 5 and the count as a polite status | What no sheet can show is a screen reader announcing it: the row closes on a machine with Narrator, saying the count politely rather than interrupting. |
| UI-RECAP-02 | Five frames paged with the arrow keys or Back and Next | What is left is a person paging: a still frame cannot show that an arrow moved it. |
| UI-SET-14 | Rest, hover, pressed, focus, disabled at 0.45 | What is left is a person moving the pointer over a button, pressing it, tabbing to it and seeing one disabled. |
| UI-TRAY-01 | Status item, fixed 18 pt length | What no sheet can show: a tray icon lives in the shell's notification area, not in a window the capture runs draw, so this row closes on a real desktop - the icon appearing, its tooltip on hover, and Windows 11's overflow area putting it where it puts it. |
| UI-TRAY-02 | The mark, 24 states | What no sheet can show is the icon in the notification area changing as the day does. |
| UI-TRAY-03 | Left click opens or closes the panel | What a still cannot show is a click: the pointer is the one thing this harness does not have, so the row closes on a desktop - a click opening the panel, a second click closing it. |
| UI-TRAY-04 | Right click or Control-click opens the native menu | What a still cannot show is the popup itself. |
| UI-TRAY-05 | Hover lifts the neutral ring from 55% to 90% ink and shows a tooltip | What no test here can show is Windows drawing the tooltip: a person hovering the icon is the only witness, and that is named rather than implied. |
| UI-TRAY-06 | The native rounded highlight sits behind the mark while the panel is open | Recorded as a deviation for the question list rather than built |
| UI-TRAY-07 | Log something, with the hotkey | What a still cannot show: the popup itself, which is the shell's, and the hotkey text as it renders in it. |
| UI-TRAY-12 | Settings, Quit | What a still cannot show is the popup opening on a right click and the window coming up behind it. |
| UI-TRAY-14 | Explorer restart recovery | What a still cannot show is an Explorer restart happening at all: that is a desktop act, and the row closes on one. |
| UI-TRAY-15 | Taskbar position and multiple monitors | What a still cannot show is a second monitor with a taskbar on it. |
| UI-TRAY-17 | DPI change redraws the mark | What would close this row is a person looking at the tray at 175 per cent and saying whether the mark is acceptable, which is a judgement no check can make. |
| UI-WIN-04 | Settings gear, 15 pt | What a still cannot show is the key working from anywhere in the window, and the gear is drawn as the word Settings rather than a glyph because the icon set has no member for it - a stated difference, not an oversight. |
| UI-WIN-06 | The scrollbar gutter is reserved in every section, so switching never shifts content | What a still cannot show is a section switch not shifting: that is a person watching the window, or two pictures taken before and after. |
| UI-WIN-09 | Ctrl+1 to Ctrl+5 sections, Ctrl+comma settings, Ctrl+F search, Ctrl+E export | What is left is a person pressing them: no sheet can press a key. |
| UI-WIN-10 | Left and right arrows step days on Today; Esc returns to today | What is left is a person pressing the arrows on the real window. |

_82 open rows: 49 in the UI ledger, 33 in the feature ledger._