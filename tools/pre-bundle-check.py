#!/usr/bin/env python3
"""The C# mistakes this tree has actually made, checked before a bundle rather than by a run.

Each check exists because it cost a CI cycle once:

1. `var x = new List<T>` followed by a line starting with `[` parses as an array creation that wants a size, so the whole
   project fails with CS0443 at a line that looks innocent. The type has to be written out for a collection expression.
2. A lambda parameter written `_` is a real variable, so `_ = SomethingAsync()` inside `_ => ...` assigns a Task to that
   parameter (CS0029). Name the parameter.
3. A record's primary-constructor parameter shadows the type of the same name inside the record body, so `Family.Delivery`
   inside `record X(Family? Family)` reads the parameter, not the enum. Qualify the type.
4. A static method named after a type it switches over shadows that type inside its own body, so `Family.Ai` in a method
   called `Family` is CS0119 "is a method, which is not valid in the given context". Name the method `FamilyName`.
5. A type used without its namespace is CS0103: `Color.FromArgb` needs `using Windows.UI;`, which is not implicit.
   Known limit: this check names three types rather than every type, so it catches the one that bit rather than the whole
   class. A general version needs the referenced assemblies and comment stripping; until then it is a tripwire, not a
   compiler.
6. A static class read as a value: `var m = CadenceTempoTokens.Motion;` is CS0723 at the declaration, CS0119 at the
   initialiser and CS0176 on every member read through the variable. A static class is a bag of constants, never a value.
7. Insights must not move (UI-INSIGHT-18). A negative cannot be proven by a picture - a still frame looks the same whether
   the screen was still or the animation had finished - so any motion API under Screens/Insights fails the gate instead.

8. A sheet and the ledger row it claims must both exist. A row a sheet claims has to be in UI-PARITY.csv and must not be
   NOT_STARTED, so a typo or a deleted row cannot leave a sheet proving nothing. The other direction - a row naming a
   sheet that does not claim it back - is counted and printed rather than failed, and the reason is in the check.
9. Every claim a sheet makes is in docs/native-windows/claims.txt, and every claim in that file is in a sheet. A
   claim that vanishes in a hand application has nothing to notice it: twenty-eight of them went missing that way on
   23 December, between one commit that wrote them and the next that did not carry them, and the ledger went on
   naming those sheets as the evidence for rows nothing checked. `--write-claims` records the tree's claims.
10. Every trace code in the commits a bundle carries must compute, because a code nothing checks is a comment.
11. Nothing Cadence sends carries a streak, a nag or a time-sensitive level (UI-NOTIF-05). Two of those three are absences
   in the notification sources, and the third is pinned by three named tests that this check refuses to lose.
12. The panel's Tempo is the 44-point slot and is dropped when the setting is off or the panel is discreet (UI-PANEL-05),
   which no sheet can see: the figure is decorative and a font size is not a picture fact.
13. The panel's and Today's keys still reach the rules that are tested (UI-PANEL-20, UI-WIN-10): the walk from the key to
   PanelKeys.Move or DayBrowser, and the named tests under them, are what nothing else watches.
Exit code 1 with the file, line and what to do. Run it from the repository root before cutting a bundle.
"""
import csv
import os
import subprocess
import re
import sys

SKIP = {"/obj", "/bin", "/.git", "/node_modules"}


def cs_files(root="."):
    for base, dirs, files in os.walk(root):
        if any(s in base for s in SKIP):
            continue
        for name in files:
            if name.endswith(".cs"):
                yield os.path.join(base, name)


def check_collection_expression(path, lines):
    problems = []
    for i, line in enumerate(lines[:-1]):
        stripped = line.strip()
        if re.search(r"=\s*new\s+(List|Dictionary|HashSet|Queue|Stack|SortedSet)<[^;]*>\s*$", stripped):
            if lines[i + 1].strip().startswith("["):
                problems.append((
                    path, i + 1,
                    "a collection expression after `new List<T>` parses as an array creation; write the type out "
                    "(`List<T> x = [ ... ];`)",
                ))
    return problems


def check_lambda_discard(path, lines):
    problems = []
    for i, line in enumerate(lines):
        if re.search(r"\+=\s*_\s*=>\s*_\s*=", line):
            problems.append((
                path, i + 1,
                "a lambda parameter named `_` is a real variable, so `_ = ...` assigns to it; name the parameter",
            ))
    return problems


SHADOWABLE = ("Family", "Origin", "EntryKind", "EntryStatus", "DayKind", "RangeKind", "ChartKind", "RecapKind")


def check_primary_constructor_shadowing(path, lines):
    """A record's primary-constructor parameter shadows the type of the same name inside the record body.

    `record LogFilterState(string Search = "", Family? Family = null)` makes `Family.Delivery` inside that record read the
    parameter, not the enum, which the compiler reports as CS9105 and CS1061 in the same breath. The check looks only
    inside the record's own body, because the same name used elsewhere in the file is fine.
    """
    problems = []
    i = 0
    while i < len(lines):
        line = lines[i]
        match = re.search(r"\brecord\s+\w+\s*\(", line)
        if not match:
            i += 1
            continue
        # The parameter list may span lines; collect until the depth returns to zero.
        depth = line.count("(") - line.count(")")
        params = line
        j = i
        while depth > 0 and j + 1 < len(lines):
            j += 1
            params += " " + lines[j]
            depth += lines[j].count("(") - lines[j].count(")")
        shadowed = set()
        for declared, name in re.findall(r"\b(\w+)\??\s+(\w+)\s*[=,)]", params):
            if declared == name and declared in SHADOWABLE:
                shadowed.add(declared)
        if not shadowed:
            i = j + 1
            continue
        # Walk the body from the declaration to the brace that closes it.
        depth = 0
        started = False
        k = j
        while k < len(lines):
            depth += lines[k].count("{") - lines[k].count("}")
            if "{" in lines[k]:
                started = True
            if started and depth <= 0:
                break
            for name in shadowed:
                for found in re.finditer(rf"(?<![.\w])({name})\.", lines[k]):
                    before = lines[k][: found.start()]
                    if before.rstrip().endswith("Contracts"):
                        continue
                    if re.search(rf"\b{name}\??\s+{name}\b", lines[k]):
                        continue
                    problems.append((
                        path, k + 1,
                        f"`{name}.` inside a record whose constructor parameter is also named {name} reads the parameter; "
                        f"write `Contracts.{name}.`",
                    ))
            k += 1
        i = max(j, k) + 1
    return problems


def check_method_shadows_its_type(path, lines):
    """4. A method whose name is also the name of a type it uses shadows that type inside its own body, so every
    `Family.Ai` in its switch is CS0119 "is a method, which is not valid in the given context". Cost run 50706308249."""
    problems = []
    signature = re.compile(r"^\s*(?:public|internal|private|protected)?\s*static\s+[\w<>?\[\], ]+?\s+(\w+)\s*\(")
    for i, line in enumerate(lines):
        match = signature.match(line)
        if not match:
            continue
        name = match.group(1)
        # The body runs to the next line that closes at the same indent as the signature.
        depth = 0
        started = False
        for k in range(i, min(i + 40, len(lines))):
            depth += lines[k].count("{") - lines[k].count("}")
            if "{" in lines[k]:
                started = True
            if started and depth <= 0:
                break
            # Only a bare name: `TempoPose.Legs.` inside a method called `Legs` is already qualified and is fine.
            if k > i and re.search(rf"(?<![.\w]){name}\s*\.", lines[k]):
                problems.append((
                    path, k + 1,
                    f"`{name}.` inside the method `{name}` reads the method, not the type (CS0119); rename the method, "
                    f"for example to `{name}Name`",
                ))
                break
    return problems


def check_missing_namespace_for_type(path, lines):
    """5. A type that lives in a namespace the file does not import reads as CS0103. `Color` is in `Windows.UI`, which is
    not implicit; run 50714024475 failed the whole solution on exactly that line."""
    needs = {"Color": "Windows.UI", "SolidColorBrush": "Microsoft.UI.Xaml.Media", "Ellipse": "Microsoft.UI.Xaml.Shapes"}
    text = "\n".join(lines)
    problems = []
    for type_name, namespace in needs.items():
        # Not preceded by a dot or a word character: `Windows.UI.Color.FromArgb` is already qualified.
        used = re.search(rf"(?<![.\w])(?:new {type_name}\s*\(|{type_name}\.From)", text)
        if used and f"using {namespace};" not in text:
            problems.append((path, text[:used.start()].count("\n") + 1,
                             f"`{type_name}` needs `using {namespace};`, which this file does not have"))
    return problems


def static_class_pairs():
    """(outer, nested) for every nested `static class` in the tree, which is what a qualified name can resolve to."""
    pairs = set()
    for path in cs_files():
        with open(path, encoding="utf-8-sig") as handle:
            text = handle.read()
        depth, stack = 0, {}
        for m in re.finditer(r"[{}]|\b(class|struct|record|interface|enum)\s+(\w+)", text):
            token = m.group(0)
            if token == "{":
                depth += 1
            elif token == "}":
                stack.pop(depth, None)
                depth -= 1
            else:
                kind, name = m.group(1), m.group(2)
                outer = stack.get(depth)
                if kind == "class" and re.search(r"\bstatic\s+$", text[max(0, m.start() - 40):m.start()]):
                    if outer:
                        pairs.add((outer, name))
                stack[depth + 1] = name
    return pairs


def check_static_class_used_as_value(path, lines, pairs):
    """6. A static class read as a value: `var m = CadenceTempoTokens.Motion;` is CS0723 at the declaration, CS0119 at the
    initialiser and CS0176 on every member read through the variable. Run 50731931735 failed the solution on it. Read the
    type by name at the point of use instead."""
    problems = []
    for i, line in enumerate(lines):
        if line.lstrip().startswith("//"):
            continue
        for m in re.finditer(r"\b(\w+)\.(\w+)\s*(?=[;,\)\]}]|$)", line):
            outer, inner = m.group(1), m.group(2)
            if (outer, inner) in pairs:
                problems.append((
                    path, i + 1,
                    f"`{outer}.{inner}` is a static class used as a value (CS0723, CS0119, CS0176); read "
                    f"`{outer}.{inner}.<member>` where it is used instead"))
    return problems


MOTION_APIS = (
    "Storyboard", "DoubleAnimation", "ColorAnimation", "PointAnimation", "CompositionAnimation",
    "ElementCompositionPreview", "BeginAnimation", "DispatcherQueueTimer", "DispatcherTimer",
    "CreateVector2KeyFrameAnimation", "StartAnimation",
)


def check_no_motion_in_insights(path, lines):
    """UI-INSIGHT-18: nothing on the Insights screens moves.

    The Mac's Insights are deliberately still - a chart that animates while a person is reading numbers is a chart that
    moves the thing they are reading. The claim is a negative, so a picture cannot prove it: a still frame looks the same
    whether the screen was still or the animation had finished. This check makes the negative enforceable instead, by
    failing the gate when any of the motion APIs appears in a file under Screens/Insights.

    Known limit: it covers the Insights screens' own sources, not a shared component they use and not WinUI's implicit
    theme transitions, so it is a guard against the screen animating itself rather than proof about every pixel.
    """
    normalised = path.replace(os.sep, "/")
    if "/Screens/Insights/" not in normalised:
        return []
    problems = []
    for i, line in enumerate(lines):
        stripped = line.strip()
        if stripped.startswith("//") or stripped.startswith("///"):
            continue
        for api in MOTION_APIS:
            if api in stripped:
                problems.append((
                    path, i + 1,
                    f"Insights must not move (UI-INSIGHT-18) and this names {api}; the Mac's Insights are still on purpose",
                ))
                break
    return problems


# The files that decide what a reminder says and when it appears. The rule below reads these and nothing else.
NOTIFICATION_SOURCES = (
    "Cadence.UI/Notifications/ReminderSurface.cs",
    "Cadence.UI/Notifications/ToastChannel.cs",
    "Cadence.DesignSystem/Notifications/NotificationDelivery.cs",
    "Cadence.DesignSystem/Notifications/NotificationPlan.cs",
    "Cadence.DesignSystem/Notifications/NotificationSnoozes.cs",
)

# What asks Windows to raise a toast above what the person is doing: a priority, a scenario, or a suppression of the
# popup. The Mac's notifications ask for none of them, and a reminder that can interrupt is the nag UI-NOTIF-05 rules out.
INTERRUPTION_LEVELS = (
    "AppNotificationPriority",
    "AppNotificationScenario",
    "Scenario.Urgent",
    "Scenario.Alarm",
    "TimeSensitive",
    "SuppressPopup",
)

# The no-nag half is a rule about what happens over time - a put-off replaces rather than stacks, a due put-off is shown
# once - and a source scan cannot see that. These tests can, so the check fails when one of them disappears instead of
# letting the rule go quietly.
NAG_TESTS = (
    ("Cadence.DesignSystem.Tests/NotificationSnoozesTests.cs", "PuttingItOffTwiceReplacesRatherThanStacks"),
    ("Cadence.DesignSystem.Tests/NotificationSnoozesTests.cs", "ADuePutOffIsShownOnceAndThenForgotten"),
    ("Cadence.DesignSystem.Tests/NotificationSnoozesTests.cs", "SkipTodayRemovesThePlanPromptAndAnyPutOffPlanReminder"),
)

BUNDLE_BASE = os.path.join(os.path.dirname(__file__), "..", "docs", "native-windows", ".bundle-base")
LEDGER = "docs/native-windows/UI-PARITY.csv"
HARNESS = "Cadence.UI.CaptureHarness/Harness.cs"


def sheet_claims(path=HARNESS):
    """Every sheet the harness builds with a literal name, and the ledger rows it says it proves.

    A generated name - `inbox-words-{theme}`, `recap-story-frame{n}` - cannot be read from source, so a sheet whose name
    is not a literal is skipped rather than guessed at. A check that invents a name is a check that lies.
    """
    claims = {}
    try:
        text = open(path, encoding="utf-8").read()
    except OSError:
        return claims
    for match in re.finditer(r"new Sheet\(", text):
        start, depth, i, in_string, escaped = match.end(), 1, match.end(), False, False
        while i < len(text) and depth:
            char = text[i]
            if in_string:
                if escaped:
                    escaped = False
                elif char == "\\":
                    escaped = True
                elif char == '"':
                    in_string = False
            elif char == '"':
                in_string = True
            elif char == "(":
                depth += 1
            elif char == ")":
                depth -= 1
            i += 1
        body = text[start:i]
        name = re.match(r'\s*"([^"]+)"', body)
        if not name:
            continue
        proves = re.search(r"Proves:\s*\[(.*?)\]", body, re.S)
        for row in re.findall(r'"([^"]+)"', proves.group(1)) if proves else []:
            claims.setdefault(row, set()).add(name.group(1))
    return claims


def check_ledger_wiring():
    """8. A sheet and the ledger row it claims must both exist.

    Three faults on this line were the same shape: five frame sheets that were one picture under five names, a sheet that
    passed while showing the loaded page, and a row whose named evidence was never wired to it. Each half looked right on
    its own and nothing compared them. This is the comparison, in the one direction that is exact without a run: a row a
    sheet claims must be in the ledger and must not be NOT_STARTED.

    The other direction - a row whose prose names a sheet that does not claim it back - is counted and printed rather than
    failed. 112 rows are in that state today, because the ledger's prose was written before sheets declared what they
    prove, and failing on them would fail the gate on a third of the ledger, which is how a check gets skipped. The rule to
    enforce once the count reaches zero is the one this prints.
    """
    problems = []
    try:
        rows = list(csv.reader(open(LEDGER, newline="", encoding="utf-8")))
    except OSError:
        return problems
    if not rows:
        return problems
    index = {name: i for i, name in enumerate(rows[0])}
    ledger = {row[0]: row for row in rows[1:] if row and row[0]}
    claims = sheet_claims()
    for row_id, sheets in sorted(claims.items()):
        who = ", ".join(sorted(sheets))
        if row_id not in ledger:
            problems.append((LEDGER, 1, f"sheet(s) {who} claim row {row_id}, which the ledger does not have"))
        elif ledger[row_id][index["status"]] == "NOT_STARTED":
            problems.append((LEDGER, 1, f"sheet(s) {who} claim row {row_id}, which the ledger marks NOT_STARTED"))
    try:
        text = open(HARNESS, encoding="utf-8").read()
    except OSError:
        text = ""
    names = set(re.findall(r'new Sheet\(\s*"([^"]+)"', text))
    drift = 0
    for row_id, row in ledger.items():
        if row_id in claims or row[index["status"]] == "NOT_STARTED":
            continue
        if any(re.search(r"(?<![\w-])" + re.escape(name) + r"(?![\w-])", row[index["verification"]]) for name in names):
            drift += 1
    if drift:
        print(f"note: {drift} ledger row(s) name a sheet that does not claim them back; when that reaches zero, every row "
              f"naming a sheet must be claimed by it (see check_ledger_wiring)")
    return problems


def check_today_ignores_the_streak_setting():
    """9. No Today view reads the streak setting, because no Today view in the Mac does.

    The General pane's "Show my streak" takes the Insights chapter and nothing else. This build gated Today's count on it as well, which
    was a Windows difference nobody asked for, and CAD0420Z removed the gate with the property and the rule behind it. Removing it is not
    enough on its own: with the property gone there is nothing left to fail if a later commit puts the gate back, and every check would
    stay green while the behaviour returned. So the absence is the rule, and this is what enforces it.
    """
    problems = []
    for path in ("Cadence.UI/Screens/Today/TodayView.cs", "Cadence.UI/Screens/Today/TodaySection.cs"):
        try:
            text = open(path, encoding="utf-8").read()
        except OSError:
            continue
        for name in ("ShowStreak", "StreakVisible"):
            if name in text:
                problems.append((path, 1, f"{name} is back in a Today screen: the Mac's Today hero never reads the streak setting, so "
                                           f"the toggle takes the Insights chapter and nothing else (CAD0420Z)"))
    return problems


CLAIMS = "docs/native-windows/claims.txt"


def claim_pairs():
    """Every (row, sheet) pair the harness's sheets claim, from the literal constructions it can read."""
    return {(row, sheet) for row, sheets in sheet_claims().items() for sheet in sheets}


def check_claims_baseline():
    """9. The tree's claims and claims.txt agree, in both directions.

    A claim is a sheet saying it is evidence for a ledger row. A claim that vanishes in a hand application has nothing
    to notice it - twenty-eight of them went missing on 23 December between one commit that wrote them and the next that
    did not carry them, and the ledger went on naming those sheets as the evidence for rows nothing checked. A count of
    unclaimed rows cannot catch it, because that count falls for two different reasons at once.

    So the pairs are recorded, and any change to them has to appear in the same commit. The friction is the point: a
    pair that disappears then shows in the diff, where a claim cannot vanish quietly.
    """
    problems = []
    try:
        baseline = set()
        for number, line in enumerate(open(CLAIMS, encoding="utf-8"), start=1):
            line = line.rstrip("\n")
            if not line or line.startswith("#"):
                continue
            parts = line.split("\t")
            if len(parts) != 2 or not parts[0] or not parts[1]:
                problems.append((CLAIMS, number, f"not a row and a sheet: {line!r}"))
                continue
            baseline.add((parts[0], parts[1]))
    except OSError:
        return [(CLAIMS, 1, "missing; run `python3 tools/pre-bundle-check.py --write-claims` to record what the sheets claim")]
    tree = claim_pairs()
    for row, sheet in sorted(baseline - tree):
        problems.append((CLAIMS, 1,
            f"{sheet} no longer claims {row}, and {CLAIMS} says it did. Put the claim back in the sheet, or, if the "
            f"ledger no longer names that sheet for that row, delete the line `{row}` and a tab and `{sheet}` from {CLAIMS} "
            f"in this commit"))
    for row, sheet in sorted(tree - baseline):
        problems.append((CLAIMS, 1,
            f"{sheet} claims {row}, which {CLAIMS} does not have. Add the line `{row}` and a tab and `{sheet}` to "
            f"{CLAIMS} in this commit, so the claim shows in the diff"))
    return problems


def write_claims():
    """Records what the sheets claim now, with the reason the file exists kept at the top.

    Refuses inside a workflow, and that refusal is the whole point of the file. A generated claims.txt makes the gate
    compare the tree against a copy of the tree, which passes always - the verdict line's fault with a bigger blast
    radius. It is a thing a person types deliberately, never a thing a script reaches for.
    """
    if os.environ.get("GITHUB_ACTIONS") or os.environ.get("CI"):
        print("refusing to write claims.txt from a workflow: a generated file makes the gate compare the tree against "
              "itself and pass always. Run this by hand, deliberately.")
        return 1
    header = """# Every row a sheet claims, one pair per line: the row, a tab, the sheet.
#
# The gate compares this file against the tree and fails when they disagree in either direction, so a claim that
# vanishes in a hand application fails the gate instead of being discovered by reading. Twenty-eight claims went
# missing that way on 23 December: they were written in one commit and not carried into the next, and nothing
# noticed because a count of unclaimed rows can fall for two different reasons at once.
#
# To change a claim, change the sheet and this file in the same commit. That is the point: the pair then shows in
# the diff, where a claim that disappeared cannot.
#
# Nothing in a workflow may regenerate this file, and the tool refuses when GITHUB_ACTIONS or CI is set. A generated
# claims.txt makes the gate compare the tree against a copy of the tree and pass always, which is the fault this file
# exists to catch, one level up.
#
# Commit numbers: CAD0389W and CAD0390W each name two commits - 2c9984d and 747c87a are the pusher's, c945879 and
# 96c5b85 are the backend's. They were exchanged before the collision was seen, so they stand as they are rather
# than being rewritten under anyone's references. The next number is above both.
"""
    body = "\n".join(f"{row}\t{sheet}" for row, sheet in sorted(claim_pairs()))
    with open(CLAIMS, "w", encoding="utf-8") as handle:
        handle.write(header + body + "\n")
    print(f"wrote {len(claim_pairs())} claim(s) to {CLAIMS}")
    return 0


def check_trace_codes():
    """10. Every trace code in the commits this bundle carries must compute.

    trace-code.py has computed the letter since the day five codes were found to be wrong, and nothing ever called it. So a
    code that does not compute was never checked by anything: the letters were continued as a pattern, and nine of them were
    wrong before anybody noticed, which is the same fault as a ribbon nobody could see and a sheet that passed with five empty
    dots - a check that is not wired into the thing it guards is a comment.

    The range is the bundle's own: TRACE_BASE when the caller knows it (the pusher does), otherwise the last commit the
    branch and its upstream share, otherwise nothing and the check says so rather than passing quietly. The whole history has
    codes that do not compute, written before the script existed; failing on those every time would make this one more thing
    to ignore, and it is not what a bundle is stopped for.
    """
    base = os.environ.get("TRACE_BASE")
    if not base:
        # The base the last handover was cut from, written down when the bundle was cut. The branch's upstream cannot answer
        # here: this checkout's origin is a different repository, so a merge-base against it is a merge-base against the wrong
        # history, which is worse than no answer.
        try:
            base = open(BUNDLE_BASE, encoding="utf-8").read().strip() or None
        except OSError:
            base = None
    if not base:
        guess = subprocess.run(
            ["git", "merge-base", "HEAD", "@{u}"], capture_output=True, text=True)
        base = guess.stdout.strip() if guess.returncode == 0 and guess.stdout.strip() else None
    if not base:
        print("note: no bundle base known, so the trace codes in this handover were not audited "
              "(set TRACE_BASE to the commit the bundle is cut from)")
        return []
    run = subprocess.run(
        [sys.executable, os.path.join(os.path.dirname(__file__), "trace-code.py"), "--audit", base],
        capture_output=True, text=True)
    if run.returncode == 0:
        return []
    problems = []
    for line in run.stdout.strip().split("\n"):
        if line.strip() and "do not compute" not in line:
            problems.append((os.path.join(os.path.dirname(__file__), "trace-code.py"), 1, line.strip()))
    return problems


def check_no_nag_in_notifications(root="."):
    """11. UI-NOTIF-05: nothing Cadence sends carries a streak, a nag or a time-sensitive level.

    Three negatives, and a negative is the one shape a picture cannot show: a still frame of a toast looks the same whether
    it was the only one or the third of a series, and the same whether it interrupted or waited. So the absences are rules
    here, each naming the thing that would break it.

    Two of the three are absences in the sources that decide what a reminder says and when it appears: no interruption
    level named anywhere (a priority, a scenario, a suppressed popup), and no streak in the copy a reminder carries. A
    comment may say why there is no streak; code may not use the word.

    The third is a rule about what happens over time, which a source scan cannot see, so it is pinned by three named tests
    and this check fails when one of them disappears. Known limit: that the tests still exist, not that they passed - their
    result is the run's, and this gate runs before there is a run.
    """
    problems = []
    for path in NOTIFICATION_SOURCES:
        try:
            lines = open(os.path.join(root, path), encoding="utf-8-sig").read().split("\n")
        except OSError:
            problems.append((path, 1, "missing: UI-NOTIF-05's rule reads this file, so a rename has to move it too"))
            continue
        for i, line in enumerate(lines):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            for api in INTERRUPTION_LEVELS:
                if api in stripped:
                    problems.append((path, i + 1,
                        f"{api} asks the platform to raise a reminder above what the person is doing, and the Mac's "
                        f"notifications never ask for one (UI-NOTIF-05: no time-sensitive level, no nag)"))
            if "streak" in stripped.lower():
                problems.append((path, i + 1,
                    "a reminder carries the word streak, and no Cadence reminder mentions one (UI-NOTIF-05): a count of "
                    "days running is the nag the Mac's notification rules leave out"))
    for path, test in NAG_TESTS:
        try:
            text = open(os.path.join(root, path), encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is what pins the no-nag half of UI-NOTIF-05"))
            continue
        if test not in text:
            problems.append((path, 1,
                f"{test} is gone, and it is what pins the no-nag half of UI-NOTIF-05: a put-off replaces rather than "
                f"stacks, a due put-off is shown once, and skipping the plan takes its put-off with it. Put the test back, "
                f"or say in the commit why the rule changed"))
    return problems


def check_panel_tempo_slot():
    """12. UI-PANEL-05: the panel's Tempo is the 44-point slot, and it is dropped when Tempo is off or the panel is discreet.

    None of this is visible to a sheet. The figure is an Image with no automation name - decorative on purpose, which is what
    the Mac does too - so a word check finds nothing to require and an absence check passes for the wrong reason; and a font
    size is not something a picture reports. Three source facts make the claim true, and every one of them is the kind that
    goes quiet when a later commit drops it: the token is 44, the panel sizes the figure from that token, and the section
    builds the figure only when the setting is on and the panel is not discreet.

    Known limit: this holds the code that produces the 44-point figure, not a measurement of one. A person confirming the
    size on a real display is the other half, and the row says so.
    """
    problems = []
    space = "Cadence.DesignSystem/Geometry/CadenceSpace.cs"
    panel = "Cadence.UI/Screens/Panel/PanelView.cs"
    section = "Cadence.UI/Screens/Panel/PanelSection.cs"
    try:
        text = open(space, encoding="utf-8-sig").read()
        found = re.search(r"PanelTempo\s*=\s*([0-9.]+)", text)
        if not found:
            problems.append((space, 1, "PanelTempo is gone, and UI-PANEL-05's forty-four points are that token"))
        elif float(found.group(1)) != 44:
            problems.append((space, 1,
                f"PanelTempo is {found.group(1)} and the Mac's panel slot is 44 points (UI-PANEL-05); a size that drifts is a "
                f"layout nobody measured against the Mac again"))
    except OSError:
        problems.append((space, 1, "missing: UI-PANEL-05's forty-four points are this file's token"))
    try:
        lines = open(panel, encoding="utf-8-sig").read().split("\n")
        for axis in ("Width", "Height"):
            if not any(f"tempo.{axis} = CadenceSize.PanelTempo" in line for line in lines):
                problems.append((panel, 1,
                    f"the panel no longer sizes the Tempo figure's {axis} from CadenceSize.PanelTempo, so the forty-four-point "
                    f"slot UI-PANEL-05 claims is whatever the image asks for"))
    except OSError:
        problems.append((panel, 1, "missing: this is where the panel sizes its Tempo slot"))
    try:
        text = open(section, encoding="utf-8-sig").read()
        if "GeneralPane.TempoVisible(" not in text:
            problems.append((section, 1,
                "the panel no longer asks TempoVisible before drawing the figure, so the Show Tempo setting stops hiding it "
                "(UI-PANEL-05)"))
        if not re.search(r"ShowsTempo\s*=\s*_showTempo\(\)\s*&&\s*!_discreet\(\)", text):
            problems.append((section, 1,
                "the panel's ShowsTempo no longer includes !_discreet(), and discreet mode is one of the two states "
                "UI-PANEL-05 says must hide the figure"))
    except OSError:
        problems.append((section, 1, "missing: this is where the panel decides whether to draw Tempo at all"))
    return problems


def check_keyboard_wiring():
    """13. The panel's and Today's keys still reach the rules that are tested (UI-PANEL-20, UI-WIN-10).

    Both rows claim what a key does, and neither can be closed by a picture: a still frame of a panel looks the same whether
    the up arrow moved the focus ring or nothing answered it. The rule in each case is a pure function with its own tests -
    PanelKeys.Move and DayBrowser - so what is left unwatched is the short walk from the key to that rule. That walk is what
    this checks, and it fails if a handler stops naming the rule or a named test disappears.

    Known limit: this reads the wiring, it does not press a key. A person pressing Up in the panel is the other half, and the
    rows say so.
    """
    problems = []
    panel = "Cadence.UI/Screens/Panel/PanelView.cs"
    today = "Cadence.UI/Screens/Today/TodayView.cs"
    try:
        text = open(panel, encoding="utf-8-sig").read()
        for needle, message in (
            ("PanelKeys.Move(", "the panel no longer asks PanelKeys.Move where the keyboard goes, so the order and the edges the "
                               "panel claims are no longer the tested ones (UI-PANEL-20)"),
            ("VirtualKey.Enter when controlDown", "the panel no longer answers Ctrl+Enter, which is the day's one action (UI-PANEL-20)"),
            ("VirtualKey.O when controlDown", "the panel no longer answers Ctrl+O, which opens Cadence (UI-PANEL-20)"),
        ):
            if needle not in text:
                problems.append((panel, 1, message))
    except OSError:
        problems.append((panel, 1, "missing: this is where the panel answers its keys"))
    try:
        text = open(today, encoding="utf-8-sig").read()
        for needle, message in (
            ("StepRequested?.Invoke(-1)", "Today no longer steps back on the left arrow (UI-WIN-10)"),
            ("StepRequested?.Invoke(1)", "Today no longer steps forward on the right arrow (UI-WIN-10)"),
            ("BackToTodayRequested?.Invoke()", "Today no longer returns to today on Escape (UI-WIN-10)"),
            ("is TextBox", "Today no longer leaves the keys alone while a field has the focus, so typing in the log field would "
                            "step the day instead (UI-WIN-10)"),
        ):
            if needle not in text:
                problems.append((today, 1, message))
    except OSError:
        problems.append((today, 1, "missing: this is where Today answers its keys"))
    # UI-CAP-13, UI-RECAP-02 and UI-PANEL-04: the keys each surface answers. Each is a switch in a handler, and a case that
    # goes missing takes a key with it while every sheet stays green.
    for path, needles in (
        ("Cadence.UI/Screens/Capture/CaptureBarView.cs", (
            ("case VirtualKey.Enter:", "the capture bar no longer answers Return (UI-CAP-13)"),
            ("CaptureBar.KeepsOpen(ControlDown())", "Return no longer keeps the bar open when Ctrl is held (UI-CAP-13)"),
            ("case VirtualKey.Escape:", "the capture bar no longer closes on Escape (UI-CAP-13)"),
            ("backward: ShiftDown()", "Tab and Shift+Tab no longer move the chip ring in opposite directions (UI-CAP-13)"),
            ("case VirtualKey.Up:", "the capture bar no longer recalls the last line on Up (UI-CAP-13)"),
        )),
        ("Cadence.UI/Screens/Recap/StoryView.cs", (
            ("case Windows.System.VirtualKey.Left:", "the recap no longer pages back on the left arrow (UI-RECAP-02)"),
            ("case Windows.System.VirtualKey.Right:", "the recap no longer pages on the right arrow (UI-RECAP-02)"),
            ("\"Done\" : \"Next\"", "the last frame's button no longer says Done (UI-RECAP-02)"),
        )),
        ("Cadence.UI/Shell/PanelFlyout.cs", (
            ("VirtualKey.Escape", "the panel no longer closes on Escape (UI-PANEL-04)"),
            ("ClickAwayHook", "the panel no longer closes on a click away from it (UI-PANEL-04)"),
        )),
    ):
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, "missing: this is where one of the keyboard rows is answered"))
            continue
        for needle, message in needles:
            if needle not in text:
                problems.append((path, 1, message))
    frame = "Cadence.UI/Screens/WindowFrame.cs"
    try:
        text = open(frame, encoding="utf-8-sig").read()
        for needle, message in (
            ("VirtualKey.F,", "Ctrl+F is gone from the window frame, and the Mac's \u2318F is the log's search (UI-WIN-09)"),
            ("VirtualKey.E,", "Ctrl+E is gone from the window frame, and the Mac's \u2318E is the proof export (UI-WIN-09)"),
            ("FocusSearch();", "Ctrl+F no longer puts the keyboard in the Log's search field (UI-WIN-09)"),
            ("ExportAndCheck();", "Ctrl+E no longer runs Export and check on the Proof page (UI-WIN-09)"),
            ("VirtualKey.Number0 + number", "Ctrl+1 to Ctrl+5 are gone from the segment buttons (UI-WIN-09)"),
            ("0xBC", "Ctrl+comma is gone from the Settings gear (UI-WIN-09); the key is VK_OEM_COMMA, which the enum does not name"),
        ):
            if needle not in text:
                problems.append((frame, 1, message))
    except OSError:
        problems.append((frame, 1, "missing: this is where the window's own shortcuts are attached"))
    # UI-A11Y-08: every surface's access keys are one letter each and no two controls on a surface share one. The rule and its
    # tests are in the design system; what this holds is that the four tests still exist, so the rule cannot be dropped quietly.
    for test in ("NoSurfaceGivesTwoControlsTheSameLetter", "EveryKeyIsOneLetter",
                 "TheTwoTypingSurfacesBothReachTheirFieldAndTheirAction", "ASurfaceWithNoKeysSaysSoRatherThanBorrowingAnothers"):
        path = "Cadence.DesignSystem.Tests/AccessKeysTests.cs"
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is what pins the access keys (UI-A11Y-08)"))
            break
        if test not in text:
            problems.append((path, 1,
                f"{test} is gone, and it is one of the four that pin the access keys every surface offers (UI-A11Y-08). Put it "
                f"back, or say in the commit which surface changed with it"))
    for path, test in (
        ("Cadence.DesignSystem.Tests/PanelKeysTests.cs", "DownStartsAtTheFirstRowAndUpComesBackToTheField"),
        ("Cadence.DesignSystem.Tests/PanelKeysTests.cs", "TheListStopsAtItsEndsRatherThanWrapping"),
        ("Cadence.DesignSystem.Tests/DayBrowserTests.cs", "TheArrowsNeverGoPastToday"),
        ("Cadence.DesignSystem.Tests/DayBrowserTests.cs", "OneStepBackShowsYesterday"),
    ):
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is one of the rules the keyboard rows rest on"))
            continue
        if test not in text:
            problems.append((path, 1,
                f"{test} is gone, and it is one of the rules UI-PANEL-20 and UI-WIN-10 rest on. Put it back, or say in the "
                f"commit which row changed with it"))
    return problems


TRAY_ICON = "Cadence.UI/Shell/TrayIcon.cs"


def check_tray_facts():
    """14. The tray's source facts that the tray rows claim (UI-TRAY-01, -07, -12, -14, -15).

    A tray icon cannot be photographed by this harness at all: it lives in the shell's notification area, not in a window the
    capture runs can draw. So every tray row rests on the code that talks to the shell, and each of those facts is one line that
    can be deleted without any sheet noticing. This holds them, and names the ones it cannot hold.

    Known limit: this reads the calls, it does not run them. Whether the shell accepts the icon, shows the tooltip, or places the
    panel beside a taskbar on a second monitor is a fact about a real desktop.
    """
    problems = []
    tray = "Cadence.UI/Shell/TrayIcon.cs"
    try:
        text = open(tray, encoding="utf-8-sig").read()
        for needle, message in (
            ("NIF_MESSAGE | NIF_ICON | NIF_TIP", "the tray icon no longer asks for a message, an icon and a tooltip (UI-TRAY-01)"),
            ("Shell_NotifyIcon(NIM_ADD", "the tray icon is no longer added with NIM_ADD (UI-TRAY-01)"),
            ("RegisterWindowMessage(\"TaskbarCreated\")", "the tray no longer answers the shell's TaskbarCreated, so an Explorer "
                                                          "restart leaves Cadence with no icon (UI-TRAY-14)"),
            ("Shell_NotifyIconGetRect", "the panel is no longer placed from the icon's own rect, so it cannot follow a taskbar on "
                                       "another edge (UI-TRAY-15)"),
            ("TrackPopupMenu", "the tray no longer shows a native popup menu (UI-TRAY-04)"),
            ("case WM_LBUTTONUP:", "a left click on the tray icon no longer opens or closes the panel (UI-TRAY-03)"),
            ("case WM_RBUTTONUP:", "a right click on the tray icon no longer opens its menu (UI-TRAY-04)"),
            ("Shell_NotifyIcon(NIM_MODIFY", "the tray icon can no longer have its mark swapped, so the day's state stops reaching "
                                           "the icon (UI-TRAY-02)"),
            # The cut is one rule now, TrayTip.Cut, so the needle is the call and the rule's own file carries the number. Both the
            # constructor and the setter have to go through it: a tray that sets its tooltip anywhere else is a tooltip the shell may
            # refuse, which is the failure this check exists for.
            ("TrayTip.Cut", "the tray tooltip is no longer cut to the shell's own limit (UI-TRAY-05); it goes through "
                            "Cadence.DesignSystem.Tray.TrayTip.Cut"),
        ):
            if needle not in text:
                problems.append((tray, 1, message))
    except OSError:
        problems.append((tray, 1, "missing: this is the whole of the tray's conversation with the shell"))
    # The cut is one rule, and both places that set a tooltip have to go through it: the constructor and the setter every later change
    # uses. One call is a tray whose first tooltip is cut and whose second is not, which is the shape this check exists for.
    try:
        tray_source = open(TRAY_ICON, encoding="utf-8").read()
        if tray_source.count("TrayTip.Cut") < 2:
            problems.append((TRAY_ICON, 1, "the tray sets its tooltip without TrayTip.Cut in one of the two places it can, so a tooltip "
                                          "longer than the shell's field can reach it (UI-TRAY-05)"))
    except OSError:
        pass
    try:
        text = open("Cadence.App/App.xaml.cs", encoding="utf-8-sig").read()
        if "StatusMenu.Items(" not in text:
            problems.append(("Cadence.App/App.xaml.cs", 1,
                "the tray's menu no longer comes from StatusMenu.Items, so the menu and the panel can now disagree about the "
                "day's next step (UI-TRAY-07, UI-TRAY-12)"))
    except OSError:
        problems.append(("Cadence.App/App.xaml.cs", 1, "missing: this is where the tray's menu is supplied"))
    for test in ("AnOrdinaryDayOffersLogSomethingTheStepOpenPauseDaysOffSettingsAndQuit",
                 "AStoreProblemLeavesOutWhatWouldNeedTheStore"):
        path = "Cadence.DesignSystem.Tests/StatusMenuTests.cs"
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is one of the rules the tray's menu rests on"))
            break
        if test not in text:
            problems.append((path, 1,
                f"{test} is gone, and it is one of the six that pin what the tray's menu offers (UI-TRAY-07, UI-TRAY-12)"))
    return problems


def check_quiet_and_contrast_facts():
    """15. Four rows whose whole content is a fact in code: CORE-UI-028, CORE-UI-025, UI-A11Y-01, UI-PANEL-24.

    Each of these claims something a picture cannot show. The contrast bar is a mapping from a theme fact to a drawing; the tooltip
    is a string the shell holds, not a pixel in a window; its being rewritten only when the words change is the absence of a
    flicker; and a polite live region is a thing a screen reader hears. Every one of them is one line of code that can go without a
    sheet noticing, so they are held here, and the two tests that already pin the contrast mapping and the reduce-motion end state
    are held with them.

    Known limit: this reads the calls and the tests' existence, not their results. A person with a screen reader, and a person
    watching the tray for a flicker, are the other half.
    """
    problems = []
    for path, needles in (
        ("Cadence.App/App.xaml.cs", (
            ("_markVoice = day.Story.Voice", "the tray's tooltip no longer comes from the day's own voice line (CORE-UI-025, UI-A11Y-01)"),
            ("ShowMark(Cadence.DesignSystem.Mark.MarkDrawing.Of(form, bar, motion), _markVoice)",
             "the tray's mark is no longer drawn from the day's state with its voice line (UI-TRAY-02, CORE-UI-025)"),
        )),
        ("Cadence.UI/Shell/TrayIcon.cs", (
            ("if (text == _tip) return;", "the tooltip is rewritten every time now, so it flickers while the day is unchanged "
                                          "(UI-A11Y-01)"),
        )),
        ("Cadence.UI/Screens/Panel/PanelView.cs", (
            ("AutomationLiveSetting.Polite", "the panel's count is no longer a polite live region, so a screen reader stops "
                                            "announcing it as it changes (UI-PANEL-24)"),
            ("LiveRegionChanged", "the panel no longer raises the live-region event, so a polite region that never changes is "
                                  "silent (UI-PANEL-24)"),
        )),
    ):
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, "missing: one of the quiet facts lives here"))
            continue
        for needle, message in needles:
            if needle not in text:
                problems.append((path, 1, message))
    for path, test in (
        ("Cadence.DesignSystem.Tests/DrawingAndIconTests.cs", "AHighContrastThemeDrawsTheHeavierBarAndNothingElseDoes"),
        ("Cadence.DesignSystem.Tests/SystemTests.cs", "ReduceMotionReturnsTheEndStateAtOnce"),
    ):
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is one of the two facts these rows rest on"))
            continue
        if test not in text:
            problems.append((path, 1, f"{test} is gone, and it is what pins the fact the row claims"))
    return problems


def check_delivery_and_proof_facts():
    """16. The rows whose content is a call to the shell or to a picker (CORE-UI-140, -141, -142, -044, -120, -122).

    A toast is drawn by the shell and a file picker by Windows, so neither is in a picture the harness can take. What is left is
    the code that asks: the reminder surface shows each planned item once and never twice, the capture bar writes through
    entry.log and plays the cue only when the write landed, and Proof exports and verifies through the bridge with the file the
    person picked. Each of those is one call, and a call can go without a sheet noticing.

    Known limit: this reads the calls. Whether a toast actually appears, and whether the picker returns a path, is a fact about a
    real desktop - the delivery tests say so themselves, in TheHandoverNamesWhatARealMachineHasToProve.
    """
    problems = []
    for path, needles in (
        ("Cadence.UI/Notifications/ReminderSurface.cs", (
            ("!_shown.Contains(item.Id)", "the reminder surface no longer checks what it has already shown, so a re-read can put "
                                          "the same toast up twice (CORE-UI-140, CORE-UI-141, CORE-UI-142)"),
            ("AppNotificationManager.Default.Show(Build(item))", "the reminder is no longer handed to the shell at all "
                                                                 "(CORE-UI-140, CORE-UI-141)"),
        )),
        ("Cadence.App/CaptureBarWindow.cs", (
            ("bridge.LogEntryAsync(", "the capture bar no longer saves through entry.log (CORE-UI-044)"),
            ("CadenceSound.CaptureSaved", "the capture bar no longer plays the cue, and the cue is the only sign a write landed "
                                          "(CORE-UI-044)"),
        )),
        ("Cadence.UI/Screens/Proof/ProofSection.cs", (
            ("FileDialogs.SaveJson(", "Export and check no longer asks the person where to put the file (CORE-UI-120)"),
            ("ExportProofAsync(", "Export and check no longer exports through the bridge (CORE-UI-120)"),
            ("FileDialogs.OpenJson(", "Check a file no longer opens a picker (CORE-UI-122)"),
            ("VerifyProofAsync(", "Check a file no longer verifies through the core (CORE-UI-122)"),
        )),
    ):
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, "missing: one of the delivery or picker rows lives here"))
            continue
        for needle, message in needles:
            if needle not in text:
                problems.append((path, 1, message))
    for test in ("AllThreeConditionsGiveAToastWithButtons", "TheHandoverNamesWhatARealMachineHasToProve",
                 "WhenTheSystemHasNotificationsOffItFallsBackAndNamesTheSetting"):
        path = "Cadence.DesignSystem.Tests/NotificationDeliveryTests.cs"
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is one of the delivery rules the notification rows rest on"))
            break
        if test not in text:
            problems.append((path, 1,
                f"{test} is gone, and it is one of the rules that decide whether a reminder is a toast, a balloon or nothing "
                f"(CORE-UI-140, CORE-UI-141)"))
    return problems


def check_window_and_placeholder_facts():
    """17. The panel's window behaviour and the Insights placeholder (UI-PANEL-02, UI-PANEL-03, UI-INSIGHT-15).

    Two of these are about a window that is not a picture: opening without taking the keyboard, and being built once at launch so
    a click does not create a window. The third is a timing rule - a placeholder only after a hundred milliseconds - which a still
    frame cannot show at all, because the frame is either before the placeholder or after it.

    Known limit: this holds the code and the tests that pin the rules. Whether a click really lands in the panel without pulling
    the editor forward, and whether the panel opens inside a hundred milliseconds, are facts about a real desktop.
    """
    problems = []
    try:
        text = open("Cadence.UI/Shell/PanelFlyout.cs", encoding="utf-8-sig").read()
        if "SW_SHOWNOACTIVATE" not in text:
            problems.append(("Cadence.UI/Shell/PanelFlyout.cs", 1,
                "the panel no longer opens with SW_SHOWNOACTIVATE, so opening it pulls the editor forward (UI-PANEL-02)"))
        # The row says the panel deliberately does not use WS_EX_NOACTIVATE, and the file's own comment explains why. A comment may
        # say the name; code may not use it.
        for number, line in enumerate(text.split("\n"), start=1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            if "WS_EX_NOACTIVATE" in stripped:
                problems.append(("Cadence.UI/Shell/PanelFlyout.cs", number,
                    "the panel now uses WS_EX_NOACTIVATE, and a window that can never be activated cannot take typing (UI-PANEL-02)"))
                break
    except OSError:
        problems.append(("Cadence.UI/Shell/PanelFlyout.cs", 1, "missing: this is where the panel's window style is set"))
    try:
        text = open("Cadence.App/App.xaml.cs", encoding="utf-8-sig").read()
        if "PanelSection(" not in text:
            problems.append(("Cadence.App/App.xaml.cs", 1,
                "the panel is no longer built at launch, so opening it has to create a window and cannot meet UI-PANEL-03's "
                "hundred milliseconds"))
    except OSError:
        problems.append(("Cadence.App/App.xaml.cs", 1, "missing: this is where the panel is built"))
    try:
        text = open("Cadence.UI/Screens/Insights/InsightsSection.cs", encoding="utf-8-sig").read()
        for needle, message in (
            ("InsightsPlaceholder.ThresholdMilliseconds", "the Insights skeleton no longer waits for the hundred-millisecond "
                                                          "threshold, so a fast read flashes a placeholder (UI-INSIGHT-15)"),
            ("InsightsPlaceholder.Stands(", "the skeleton no longer asks whether it still stands, so a read that already "
                                            "answered can be covered by it (UI-INSIGHT-15)"),
        ):
            if needle not in text:
                problems.append(("Cadence.UI/Screens/Insights/InsightsSection.cs", 1, message))
    except OSError:
        problems.append(("Cadence.UI/Screens/Insights/InsightsSection.cs", 1, "missing: this is where the skeleton is drawn"))
    for test in ("TheThresholdIsAHundredMilliseconds", "AFastReadNeverShowsIt", "ASupersededReadNeverShowsIt"):
        path = "Cadence.DesignSystem.Tests/InsightsPlaceholderTests.cs"
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is one of the placeholder rules"))
            break
        if test not in text:
            problems.append((path, 1, f"{test} is gone, and it is what pins the placeholder rule UI-INSIGHT-15 claims"))
    return problems


def check_scroll_gutter():
    """18. UI-WIN-06: the scrollbar gutter is reserved around every section, the Windows way.

    The claim is about what does not happen when a person switches sections: nothing shifts sideways because a scrollbar appeared.
    A still frame cannot show a shift that did not happen, and the rule itself is a Windows fact - an overlay bar takes no room, a
    bar set to always show reserves its width, and the width follows the display scale. The rule is ScrollGutter's, tested; what
    nothing watched is that the frame still uses it.
    """
    problems = []
    frame = "Cadence.UI/Screens/WindowFrame.cs"
    try:
        text = open(frame, encoding="utf-8-sig").read()
        if "ScrollGutter" not in text:
            problems.append((frame, 1,
                "the frame no longer reserves the scrollbar gutter, so switching to a section that scrolls shifts everything "
                "sideways (UI-WIN-06)"))
    except OSError:
        problems.append((frame, 1, "missing: this is where the gutter is reserved"))
    for test in ("AnOverlayScrollBarTakesNoRoom", "AScrollBarThatAlwaysShowsReservesItsOwnWidth", "TheGutterFollowsTheDisplayScale"):
        path = "Cadence.DesignSystem.Tests/ScrollGutterTests.cs"
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is one of the gutter rules"))
            break
        if test not in text:
            problems.append((path, 1, f"{test} is gone, and it is what pins the gutter rule UI-WIN-06 claims"))
    return problems


def check_capture_bar_grows():
    """19. UI-CAP-14: the capture bar grows as its chips wrap, and its top edge never moves.

    The height of a window is not something a sheet can draw: the harness draws the bar's content, and the window that holds it is the
    app's. So the claim rests on two calls - the view saying its content changed, and the window measuring and resizing from the top edge
    down - and both are one line that can go without a picture noticing.

    Known limit: this holds the code that grows the bar. Whether the bar looks right while it grows is a fact about a real window.
    """
    problems = []
    for path, needles in (
        ("Cadence.UI/Screens/Capture/CaptureBarView.cs", (
            ("HeightWanted?.Invoke", "the bar no longer says its chip row changed, so the window never grows as the chips wrap "
                                     "(UI-CAP-14)"),
            ("_column.Measure(", "the bar no longer measures its own content, so there is no height for the window to take "
                                "(UI-CAP-14)"),
        )),
        ("Cadence.App/CaptureBarWindow.cs", (
            ("_view.HeightWanted +=", "the window no longer listens for the bar's height (UI-CAP-14)"),
            ("AppWindow.MoveAndResize(new RectInt32(at.X, at.Y, size.Width, wanted))",
             "the window no longer resizes from its own position and size, so a taller bar would move its top edge (UI-CAP-14)"),
        )),
    ):
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, "missing: the bar's height lives here"))
            continue
        for needle, message in needles:
            if needle not in text:
                problems.append((path, 1, message))
    return problems


def check_chip_drawing():
    """20. UI-CAP-07: a chip carries its family as a dot and its figure as a face.

    The row is about how a chip is drawn, and the two facts it is drawn from come from the core: the kind chip's family, which is the dot,
    and whether the value is a figure, which is the face. A sheet can see the result - the dot and the face are in the picture - but nothing
    would notice if the view stopped passing the facts, because the words stay the same either way.
    """
    problems = []
    for path, needles in (
        ("Cadence.UI/Screens/Capture/CaptureBarView.cs", (
            ("Family = chip.Family is { } family ? FamilyOf(family) : null",
             "the capture bar no longer gives a chip its family, so the kind chip loses its dot (UI-CAP-07)"),
            ("IsFigure = chip.IsFigure", "the capture bar no longer gives a chip its figure face (UI-CAP-07)"),
        )),
        ("Cadence.UI/Components/CadenceChip.cs", (
            ("_dot.Fill = theme.Brush(CadenceColor.Family(family))", "the chip no longer paints its family dot (UI-CAP-07)"),
            ("IsFigure ? CadenceType.Figure : CadenceType.Label", "the chip no longer sets a figure's face (UI-CAP-07)"),
        )),
    ):
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, "missing: the chip's drawing lives here"))
            continue
        for needle, message in needles:
            if needle not in text:
                problems.append((path, 1, message))
    return problems


def check_kind_cycle():
    """21. UI-CAP-05's built half: the kind chip is the one chip a click changes, and it changes the kind.

    The Mac's rule is that the kind chip cycles and every other chip edits inline (CaptureAdapter.swift:31-32). The cycling half is built;
    the inline edit needs each chip's character range in the line, which the contract does not carry, so that half is stated as a gap rather
    than built. What this holds is the half that exists: the chip that cycles is the kind chip, it is the only clickable one, and a click
    goes through CaptureBar.NextKind rather than through a second copy of the order.
    """
    problems = []
    view = "Cadence.UI/Screens/Capture/CaptureBarView.cs"
    try:
        text = open(view, encoding="utf-8-sig").read()
        for needle, message in (
            ("if (Cadence.DesignSystem.Capture.CaptureBar.Cycles(chip))",
             "no chip asks the rule whether it cycles, so the kind chip is inert again (UI-CAP-05)"),
            ("drawn.Clickable = () => CycleKind();", "the kind chip's click no longer cycles the kind (UI-CAP-05)"),
            ("Cadence.DesignSystem.Capture.CaptureBar.NextKind(", "the cycle no longer steps through the design system's own order "
                                                                   "(UI-CAP-05)"),
        ):
            if needle not in text:
                problems.append((view, 1, message))
    except OSError:
        problems.append((view, 1, "missing: the capture bar's chips are drawn here"))
    chip = "Cadence.UI/Components/CadenceChip.cs"
    try:
        text = open(chip, encoding="utf-8-sig").read()
        if "IsHitTestVisible = value is not null;" not in text:
            problems.append((chip, 1,
                "a chip is hit-testable whether or not it has a click, so a chip that does nothing swallows the click meant for the "
                "field (UI-CAP-05)"))
    except OSError:
        problems.append((chip, 1, "missing: the chip is drawn here"))
    for test in ("TheKindCycleIsTheMacsThirteenKindsThenNote", "TheNextKindStepsThroughTheListAndWrapsAtTheEnd",
                 "AKindTheCycleDoesNotCarryStepsToTheFirstKind"):
        path = "Cadence.DesignSystem.Tests/CaptureBarTests.cs"
        try:
            text = open(path, encoding="utf-8-sig").read()
        except OSError:
            problems.append((path, 1, f"missing: {test} is one of the cycle's rules"))
            break
        if test not in text:
            problems.append((path, 1, f"{test} is gone, and it is what pins the kind cycle UI-CAP-05 claims"))
    return problems


def check_chart_voice():
    """22. UI-INSIGHT-13's voice half: a chart reads as its one sentence.

    The Mac makes a chart one accessibility element, its children ignored, labelled with the summary the core sent with the figures
    (ChartSupport.swift:262-274, called by every chart). Windows' equivalent is a name on the picture. Nothing on a sheet would notice if
    the name went, because the picture looks the same either way - except the sheet that asserts the name as a control name.
    """
    problems = []
    path = "Cadence.UI/Screens/Insights/InsightsView.cs"
    try:
        text = open(path, encoding="utf-8-sig").read()
        for needle, message in (
            ("AutomationProperties.SetName(picture, drawn.Summary)",
             "the chart is no longer named with the sentence the core sent, so a screen reader announces an image and nothing else "
             "(UI-INSIGHT-13)"),
            ("AccessibilityView.Content", "the chart is no longer an accessibility element in its own right (UI-INSIGHT-13)"),
        ):
            if needle not in text:
                problems.append((path, 1, message))
    except OSError:
        problems.append((path, 1, "missing: the chapters are drawn here"))
    return problems


def check_the_shell_never_touches_sqlite():
    """F-001's acceptance, checked rather than claimed: the store is the core's, and the Windows shell never opens it.

    The row's words are "Reuse the Swift core unchanged; Windows app never writes SQLite directly". The reuse is visible - the core is vendored and
    the bridge is the only thing that talks to it - but "never writes SQLite directly" is a property no picture carries and no unit test would
    notice: one PackageReference in one csproj would make it false while every other check still passed. So it is checked here, where a dependency
    cannot slip in unnoticed.
    """
    problems = []
    skip = {".git", "obj", "bin", "node_modules", ".build"}
    for base, folders, files in os.walk("."):
        folders[:] = [folder for folder in folders if folder not in skip]
        for name in files:
            path = os.path.join(base, name)
            if name.endswith(".csproj"):
                for number, line in enumerate(open(path, encoding="utf-8", errors="replace"), 1):
                    lowered = line.lower()
                    if ("packagereference" in lowered or "<reference " in lowered) and "sqlite" in lowered:
                        problems.append((path, number,
                                         "a C# project references a SQLite package, so the shell can write the store directly (F-001)"))
            elif name.endswith(".cs"):
                text = open(path, encoding="utf-8", errors="replace").read()
                for needle, why in (
                    ("Microsoft.Data.Sqlite", "the shell uses Microsoft.Data.Sqlite"),
                    ("SQLitePCL", "the shell uses SQLitePCL"),
                    ("sqlite3_open", "the shell opens the store with sqlite3 directly"),
                ):
                    if needle in text:
                        problems.append((path, 1, f"{why}, and the store is the core's (F-001)"))
    return problems


def check_capture_line_row():
    """25. UI-CAP-03's line row: the app's face in a 26-point slot, the field, and the Return key cap.

    The Mac's line row is three parts (CaptureBarView.swift:55-62): an icon slot at Layout.icon = 26 drawn with
    TempoAppIcon(size: 26) (main.swift:302), the field, and CaptureKeyHint("\u21A9"). This build had the field only: TempoAppIcon
    existed and nothing constructed it, and no "\u21A9" appeared anywhere in the shell, so the row's own words - "with the app icon
    in a 26 pt slot and the Return key hint" - were not what the bar drew. What this holds is that all three parts are still there
    and that the row the bar adds is the one carrying them, because a three-column grid built and never added draws nothing and
    looks exactly like one that was.
    """
    problems = []
    view = "Cadence.UI/Screens/Capture/CaptureBarView.cs"
    try:
        text = open(view, encoding="utf-8-sig").read()
        for needle, message in (
            ("private const double IconSlot = 26;",
             "the app icon's slot is no longer the Mac's 26 points, and UI-CAP-03's own words are 26 (CaptureBarView.Layout.icon)"),
            ("new TempoAppIcon(IconSlot)",
             "the bar no longer draws the app's face in its slot, so UI-CAP-03's icon half is gone again"),
            ('KeyCap("\\u21A9", "Return saves")',
             "the Return key cap is gone, or it lost the label a reader hears (CaptureKeyHint, CaptureBarView.swift:323)"),
            ("CadenceTypeface.Current.Block(CadenceType.CaptureField)",
             "the field is no longer set in the Mac's capture field token, so UI-CAP-03's 18/24 medium is untrue again - a comment "
             "naming the token is not the field being set in it"),
            ("_column.Children.Add(lineRow);",
             "the line row is built and not added, which draws a bar with no icon and no key cap at all (UI-CAP-03)"),
        ):
            if needle not in text:
                problems.append((view, 1, message))
    except OSError:
        problems.append((view, 1, "missing: the capture bar's line row is drawn here"))
    sheet = "Cadence.UI.CaptureHarness/Harness.cs"
    try:
        text = open(sheet, encoding="utf-8-sig").read()
        if '"Return saves"' not in text:
            problems.append((sheet, 1,
                "no sheet asks for the Return key cap's name, so a bar without it would draw and pass (UI-CAP-03)"))
        if "FigureIn: [(16, 16, 26, 44, 1500, 800)]" not in text:
            problems.append((sheet, 1,
                "the band over the icon slot is gone, so a blank slot would pass the capture-bar sheet (UI-CAP-03)"))
    except OSError:
        problems.append((sheet, 1, "missing: the sheets are drawn here"))
    return problems


def check_repo_standard():
    """23. The repository standard the owner enforces, because he checks it before he calls a build finished.

    This existed as a habit and not as a check, and the habit had lapsed: the root had no licence file, no changelog, no
    contributing guide, no security policy, no issue or pull request template, and a README with no badge, no mark and no
    screenshots. A standard that lives in someone's memory is a standard that gets missed on the day it matters, so the
    files are named here and a missing one stops the bundle rather than being noticed after it was handed over.

    The pictures are checked as well as named: a README that points at a screenshot which is not in the tree is worse than
    no screenshot, because it looks like evidence. And every package reference has to carry its version, because an
    unpinned dependency is a build that can change under a person between two runs.
    """
    problems = []
    required = {
        "LICENSE": "the licence the Mac reference and the core are under",
        "CHANGELOG.md": "a changelog in Keep a Changelog form",
        "CONTRIBUTING.md": "how to build, test and hand over",
        "SECURITY.md": "how to report a vulnerability and what the app does with data",
        ".github/pull_request_template.md": "a pull request template that asks for the evidence",
        ".github/ISSUE_TEMPLATE/bug_report.md": "an issue template",
        ".github/ISSUE_TEMPLATE/feature_request.md": "an issue template",
    }
    for path, why in required.items():
        if not os.path.isfile(path):
            problems.append((path, 0, f"the repository standard needs {path}: {why}"))

    readme_path = "README.md"
    if not os.path.isfile(readme_path):
        problems.append((readme_path, 0, "the README is where the standard starts"))
    else:
        readme = open(readme_path, encoding="utf-8").read()
        for token, why in (("badge.svg", "a CI badge"), ("## Screenshots", "a screenshots section"),
                           ("## What it does", "a feature list")):
            if token not in readme:
                problems.append((readme_path, 0, f"the README has no {why}"))
        for match in re.finditer(r'src="(docs/screenshots/[^"]+)"', readme):
            shown = match.group(1)
            if not os.path.isfile(shown):
                problems.append((readme_path, 0, f"the README shows {shown}, which is not in the tree: a picture that is not there is not evidence"))

    for root, folders, files in os.walk("."):
        folders[:] = [f for f in folders if f not in (".git", "bin", "obj", "node_modules", ".build")]
        for name in files:
            if not name.endswith(".csproj"):
                continue
            path = os.path.join(root, name)
            for number, line in enumerate(open(path, encoding="utf-8"), start=1):
                if "<PackageReference" in line and "Version" not in line:
                    problems.append((path, number, "a package reference with no version: pin it, so two runs cannot build different code"))
    return problems


def main():
    if "--write-claims" in sys.argv:
        return write_claims()
    problems = []
    pairs = static_class_pairs()
    for path in cs_files():
        with open(path, encoding="utf-8-sig") as handle:
            lines = handle.read().split("\n")
        problems += check_collection_expression(path, lines)
        problems += check_lambda_discard(path, lines)
        problems += check_primary_constructor_shadowing(path, lines)
        problems += check_method_shadows_its_type(path, lines)
        problems += check_missing_namespace_for_type(path, lines)
        problems += check_static_class_used_as_value(path, lines, pairs)
        problems += check_no_motion_in_insights(path, lines)
    problems += check_ledger_wiring()
    problems += check_today_ignores_the_streak_setting()
    problems += check_no_nag_in_notifications()
    problems += check_panel_tempo_slot()
    problems += check_keyboard_wiring()
    problems += check_tray_facts()
    problems += check_quiet_and_contrast_facts()
    problems += check_delivery_and_proof_facts()
    problems += check_window_and_placeholder_facts()
    problems += check_scroll_gutter()
    problems += check_capture_bar_grows()
    problems += check_chip_drawing()
    problems += check_kind_cycle()
    problems += check_capture_line_row()
    problems += check_chart_voice()
    problems += check_claims_baseline()
    problems += check_trace_codes()
    problems += check_the_shell_never_touches_sqlite()
    problems += check_repo_standard()
    for path, line, message in problems:
        print(f"{path}:{line}: {message}")
    if problems:
        print(f"\n{len(problems)} problem(s). Fix them before cutting a bundle; each one is a run.")
        return 1
    print("clean")
    return 0


if __name__ == "__main__":
    sys.exit(main())
