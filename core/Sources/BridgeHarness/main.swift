import CadenceBridge
import CadenceCore
import Foundation

// Drives the real method table through the real protocol against a real store: the same lines the shell sends, answered by
// the Mac's own code. Every check reads the answer the contract's C# side would read, in the contract's own field names.
//
// This is the local half of the proof. The runner builds the same sources; this runs them.

let environment = ProcessInfo.processInfo.environment
let home = URL(fileURLWithPath: environment["HOME"] ?? NSTemporaryDirectory())
let roots = FileRoots.resolve(environment: environment, userHome: home)
for folder in roots.folders { try PlatformInfo.preparePrivateFolder(folder, repair: true) }

let clock = BridgeClock()
let ids = ULIDGenerator(clock: clock, random: SystemRandomSource())
let store = try SQLiteStore(
    path: roots.database.path, clock: clock, ids: ids, projector: LedgerProjector(), busyTimeoutMilliseconds: 3000)
let config = try ConfigStore.load(from: roots.config, fallbackZone: PlatformInfo.systemZoneIdentifier()).0
// Swift 6 makes top-level state in a script main-actor isolated, and the server's sendable closures cannot reach it.
// `nonisolated(unsafe)` is the documented escape for exactly this: a script whose state lives for the whole run.
nonisolated(unsafe) let journal = try Journal(store: store, config: config, clock: clock, ids: ids, actor: .cli)

let server = BridgeServer(
    methods: CoreMethods(open: { journal }, roots: roots, clock: clock),
    feed: nil)
nonisolated(unsafe) var failures = 0

func call(_ id: String, _ method: String, _ params: String = "{}") async -> JSONValue? {
    let line = #"{"jsonrpc":"2.0","id":"\#(id)","method":"\#(method)","params":\#(params)}"#
    guard let reply = await server.handle(line: line) else { return nil }
    return try? JSONParser.parse(reply)
}

func check(_ name: String, _ ok: Bool, _ detail: @autoclosure () -> String = "") {
    if ok { print("PASS  \(name)") } else { failures += 1; print("FAIL  \(name) \(detail())") }
}

let today = journal.today().description

// MARK: The day and the log

let logged = await call("1", "entry.log", #"{"text":"wrote the bridge harness","duration_min":20}"#)
let entryID = logged?["result"]?["id"]?.stringValue
check(
    "entry.log answers an EntryDto",
    entryID != nil && logged?["result"]?["day"]?.stringValue == today
        && logged?["result"]?["export_policy"]?.stringValue == "include",
    String(describing: logged))

// F-010 and F-009: the actor is the app's and the origin is set once. Both are read from the store rather than from the answer, because the answer
// could say anything and the ledger is what a later reader will see.
let createdEvent = try journal.store.db.query(
    "SELECT actor, type FROM events WHERE type = 'entry.created' ORDER BY seq DESC LIMIT 1").first
check(
    "the bridge writes the app's actor, not the command line's",
    createdEvent?.text("actor") == "app", String(describing: createdEvent))

let entryRowBefore = try journal.store.db.first("SELECT origin FROM entries WHERE id = ?", [.text(entryID ?? "")])
check(
    "an entry logged through the app carries the self-reported origin",
    entryRowBefore?.text("origin") == "self", String(describing: entryRowBefore))

let retitled = await call(
    "54", "entry.update", #"{"entry_id":"\#(entryID ?? "")","title":"wrote the bridge harness, twice"}"#)
let entryRowAfter = try journal.store.db.first("SELECT origin, title FROM entries WHERE id = ?", [.text(entryID ?? "")])
check(
    "an update changes the title and leaves the origin where it was",
    retitled?["error"] == nil && entryRowAfter?.text("origin") == "self"
        && entryRowAfter?.text("title") == "wrote the bridge harness, twice",
    String(describing: retitled) + " row: \(String(describing: entryRowAfter))")

let day = await call("2", "day.get", #"{"date":"\#(today)"}"#)
check(
    "day.get answers a DayStateDto with the story and the day's entries",
    day?["result"]?["date"]?.stringValue == today
        && day?["result"]?["story"]?["state"]?.stringValue != nil
        && day?["result"]?["story"]?["world"]?.stringValue != nil
        && (day?["result"]?["context"]?["entries"]?.arrayValue?.count ?? 0) >= 1,
    String(describing: day))

// The last workday's card (the Mac's YesterdayCard). Null when there is nothing to wrap up, which is the ordinary case, and an
// object with the five fields when there is. The check is written so that deleting the key fails it: a card the shell cannot
// see is a card it cannot draw, and a missing member reads as nil here exactly as it would on the other side of the wire.
let yesterday = day?["result"]?["yesterday"]
check(
    "day.get carries yesterday, null or with its five fields",
    yesterday != nil
        && (yesterday?.isNull == true
            || (yesterday?["date"]?.stringValue != nil && yesterday?["name"]?.stringValue != nil
                && yesterday?["line"]?.stringValue != nil && yesterday?["detail"]?.stringValue != nil
                && yesterday?["action"]?.stringValue != nil)),
    String(describing: yesterday))

let state = await call("3", "day.state", #"{"date":"\#(today)"}"#)
check("day.state answers the same shape", state?["result"]?["ring"]?["beads"] != nil, String(describing: state))

let story = await call("4", "day.story", #"{"date":"\#(today)"}"#)
check(
    "day.story answers a state, a world and a headline",
    story?["result"]?["state"]?.stringValue != nil && story?["result"]?["headline"]?.stringValue != nil,
    String(describing: story))

// MARK: The plan

let added = await call("5", "plan.add", #"{"date":"\#(today)","title":"ship the bridge"}"#)
let taskID = added?["result"]?["id"]?.stringValue
check(
    "plan.add answers a PlanTaskDto that is open",
    taskID != nil && added?["result"]?["status"]?.stringValue == "open",
    String(describing: added))

let listed = await call("6", "plan.list", #"{"date":"\#(today)"}"#)
check(
    "plan.list carries the task that was just added",
    (listed?["result"]?.arrayValue ?? []).contains { $0["id"]?.stringValue == taskID },
    String(describing: listed))

if let taskID {
    let resolved = await call("7", "plan.resolve", #"{"task_id":"\#(taskID)","resolution":"done"}"#)
    check("plan.resolve answers the task as done", resolved?["result"]?["status"]?.stringValue == "done",
          String(describing: resolved))
}

let committed = await call("8", "plan.commit", #"{"date":"\#(today)"}"#)
check("plan.commit answers the day after committing", committed?["result"]?["date"]?.stringValue == today,
      String(describing: committed))

let suggested = await call("9", "plan.suggest", #"{"date":"\#(today)"}"#)
check("plan.suggest answers a list", suggested?["result"]?.arrayValue != nil, String(describing: suggested))

// MARK: Entries and the Inbox

let page = await call("10", "entry.query", #"{"from":"\#(today)","to":"\#(today)","limit":10}"#)
check(
    "entry.query answers a page with the entry in it",
    (page?["result"]?["items"]?.arrayValue?.count ?? 0) >= 1 && page?["result"]?["before"] != nil,
    String(describing: page))

if let entryID {
    let versions = await call("11", "entry.history", #"{"entry_id":"\#(entryID)"}"#)
    check(
        "entry.history answers the ledger's versions of the entry",
        (versions?["result"]?.arrayValue?.count ?? 0) >= 1
            && versions?["result"]?.arrayValue?.first?["change"]?.stringValue != nil,
        String(describing: versions))

    let updated = await call("12", "entry.update", #"{"entry_id":"\#(entryID)","title":"wrote the harness, twice"}"#)
    check("entry.update answers the edited entry", updated?["result"]?["title"]?.stringValue == "wrote the harness, twice",
          String(describing: updated))
}

let inbox = await call("13", "inbox.list")
check("inbox.list answers a list", inbox?["result"]?.arrayValue != nil, String(describing: inbox))

// Accept and dismiss, which the shell's Inbox buttons call. Two proposals logged as an agent's own (origin agent, actor mcp) are
// what the core puts in the Inbox, exactly as the Mac's `inbox list` finds them.
var firstProposal = LogRequest(text: "Reviewed the retry budget doc")
firstProposal.date = journal.today().adding(days: -1)
let acceptedProposal = try journal.log(firstProposal, actor: .mcp, origin: .agent)
var secondProposal = LogRequest(text: "Fixed the flaky test")
secondProposal.date = journal.today().adding(days: -1)
let dismissedProposal = try journal.log(secondProposal, actor: .mcp, origin: .agent)
// Every throwing read is hoisted into a local before the check: `check` takes its detail as an autoclosure, and a `try` inside one is a
// compile error - which is exactly how the first version of these three lines failed the core job, before anything ran.
let inboxBefore = try journal.inbox().map(\.id)
check(
    "the harness's own proposals arrive in the inbox",
    inboxBefore.contains(acceptedProposal.id) && inboxBefore.contains(dismissedProposal.id),
    "\(inboxBefore)")

let accepted = await call("46", "inbox.accept", #"{"ids":["\#(acceptedProposal.id)"]}"#)
let inboxAfterAccept = try journal.inbox().map(\.id)
check(
    "inbox.accept takes the proposal and answers it as accepted",
    accepted?["error"] == nil
        && accepted?["result"]?["accepted"]?.arrayValue?.contains { $0.stringValue == acceptedProposal.id } == true
        && (accepted?["result"]?["refused"]?.arrayValue?.isEmpty ?? false)
        && !inboxAfterAccept.contains(acceptedProposal.id),
    String(describing: accepted) + " inbox: \(inboxAfterAccept)")

let dismissed = await call("47", "inbox.dismiss", #"{"ids":["\#(dismissedProposal.id)"]}"#)
let inboxAfterDismiss = try journal.inbox().map(\.id)
check(
    "inbox.dismiss takes the proposal and leaves the inbox empty of it",
    dismissed?["error"] == nil
        && dismissed?["result"]?["accepted"]?.arrayValue?.contains { $0.stringValue == dismissedProposal.id } == true
        && !inboxAfterDismiss.contains(dismissedProposal.id),
    String(describing: dismissed) + " inbox: \(inboxAfterDismiss)")

// Accept all, which the section's head button calls with no ids at all. One more proposal is logged so there is something for "all" to
// take, and the inbox must be empty of every proposal afterwards.
var thirdProposal = LogRequest(text: "Wrote the accept-all line")
thirdProposal.date = journal.today().adding(days: -1)
let third = try journal.log(thirdProposal, actor: .mcp, origin: .agent)
let acceptedAll = await call("53", "inbox.accept", #"{"all":true}"#)
let inboxAfterAll = try journal.inbox().map(\.id)
check(
    "inbox.accept with all takes every proposal waiting",
    acceptedAll?["error"] == nil
        && acceptedAll?["result"]?["accepted"]?.arrayValue?.contains { $0.stringValue == third.id } == true
        && inboxAfterAll.isEmpty,
    String(describing: acceptedAll) + " inbox: \(inboxAfterAll)")

// An id that is not there is refused with a reason rather than failing the whole call: the shell shows what was taken and what
// was not.
let refusedAccept = await call("48", "inbox.accept", #"{"ids":["NOPE"]}"#)
check(
    "inbox.accept refuses an id that is not there and says why",
    refusedAccept?["error"] == nil
        && (refusedAccept?["result"]?["refused"]?.arrayValue?.isEmpty == false),
    String(describing: refusedAccept))

let parsed = await call("14", "entry.parse", #"{"text":"reviewed the PR for CORE-123, 30m"}"#)
check(
    "entry.parse answers chips from the core's own parse",
    (parsed?["result"]?["chips"]?.arrayValue?.count ?? 0) >= 1
        && parsed?["result"]?["duplicate_offers"]?.arrayValue != nil,
    String(describing: parsed))

// The quick-note bar's own state: a blank line that is a note. The Mac's bar draws one chip for it, the kind, and nothing
// else, so the bridge has to answer that rather than refuse the line - a bar whose only state before typing cannot reach the
// bridge can never draw it.
let noteBar = await call("14b", "entry.parse", #"{"text":"","kind":"note"}"#)
check(
    "entry.parse answers the kind chip alone for a blank note line",
    noteBar?["result"]?["chips"]?.arrayValue?.count == 1
        && noteBar?["result"]?["chips"]?.arrayValue?.first?["type"]?.stringValue == "kind"
        && noteBar?["result"]?["chips"]?.arrayValue?.first?["value"]?.stringValue == "Note"
        && noteBar?["result"]?["chips"]?.arrayValue?.first?["text"]?.stringValue == "kind",
    String(describing: noteBar))

// A line that names its kind: the first chip is the kind, then the pieces, each with the small word before its value. The
// words are the adapter's, not the parser's token text, so a ticket reads "ticket CORE-123" rather than "CORE-123 CORE-123".
check(
    "entry.parse leads with the kind chip and names each piece by its label",
    parsed?["result"]?["chips"]?.arrayValue?.first?["type"]?.stringValue == "kind"
        && parsed?["result"]?["chips"]?.arrayValue?.contains(where: { chip in
            chip["type"]?.stringValue == "ticket" && chip["text"]?.stringValue == "ticket"
        }) == true,
    String(describing: parsed))

// MARK: Sealing, the streak and the history

let sealed = await call("15", "day.seal", #"{"date":"\#(today)","copy_standup":true}"#)
check(
    "day.seal answers the sealed day, a witness code and the stand-up",
    sealed?["result"]?["day"]?["sealed_at"]?.stringValue != nil
        && (sealed?["result"]?["witness_code"]?.stringValue?.count ?? 0) == 16
        && sealed?["result"]?["standup"]?.stringValue != nil,
    String(describing: sealed))

let history = await call("16", "day.history", #"{"date":"\#(today)"}"#)
check(
    "day.history answers the seal that just happened",
    (history?["result"]?.arrayValue ?? []).contains { $0["kind"]?.stringValue == "sealed" },
    String(describing: history))

let streak = await call("17", "day.streak", #"{"date":"\#(today)"}"#)
check(
    "day.streak answers the sealed workdays and the last sealed day",
    streak?["result"]?["sealed_workdays"]?.intValue != nil && streak?["result"]?["last_sealed"]?.stringValue == today,
    String(describing: streak))

// MARK: Proofs

let destination = roots.exports.appendingPathComponent("harness-proof.json").path
let proof = await call("18", "proof.export", #"{"from":"\#(today)","to":"\#(today)","destination_path":"\#(destination)"}"#)
check(
    "proof.export writes the file, verifies it and answers the proof file's own checks",
    proof?["result"]?["path"]?.stringValue == destination
        && (proof?["result"]?["bytes"]?.intValue ?? 0) > 0
        && (proof?["result"]?["checks"]?.arrayValue?.count ?? 0) == 7
        && FileManager.default.fileExists(atPath: destination),
    String(describing: proof))

let verified = await call("19", "proof.verify", #"{"path":"\#(destination)"}"#)
check(
    "proof.verify accepts the proof this core just wrote",
    verified?["result"]?["pass"]?.boolValue == true
        && (verified?["result"]?["message"]?.stringValue?.hasPrefix("RESULT  PASS") ?? false),
    String(describing: verified))

let witnesses = await call("20", "proof.witnesses", #"{"from":"\#(today)","to":"\#(today)"}"#)
check(
    "proof.witnesses answers the code the seal made",
    (witnesses?["result"]?.arrayValue?.count ?? 0) >= 1
        && witnesses?["result"]?.arrayValue?.first?["code"]?.stringValue?.count == 16,
    String(describing: witnesses))

let coverage = await call("21", "proof.coverage", #"{"range":{"kind":"custom","from":"\#(today)","to":"\#(today)","label":""}}"#)
check(
    "proof.coverage counts the entries and the sealed day",
    (coverage?["result"]?["entries"]?.intValue ?? 0) >= 1 && coverage?["result"]?["days_sealed"]?.intValue == 1,
    String(describing: coverage))

// MARK: Summary, findings, insights and recaps

let summary = await call("22", "summary.get", #"{"range":{"kind":"week","from":"\#(today)","to":"\#(today)","label":"This week"}}"#)
check(
    "summary.get answers the range and the numbers",
    summary?["result"]?["range"]?["kind"]?.stringValue == "week"
        && (summary?["result"]?["items_logged"]?.intValue ?? 0) >= 1
        && summary?["result"]?["workdays_counted"]?.intValue != nil,
    String(describing: summary))

let findings = await call("23", "findings.get", #"{"range":{"kind":"week","from":"\#(today)","to":"\#(today)","label":""}}"#)
check("findings.get answers a list", findings?["result"]?.arrayValue != nil, String(describing: findings))

let insights = await call("24", "insights.get", #"{"range":{"kind":"week","from":"\#(today)","to":"\#(today)","label":""}}"#)
check(
    "insights.get answers the range, whether there is enough to read, and a chapter with its figures",
    insights?["result"]?["range"]?["kind"]?.stringValue == "week" && insights?["result"]?["forming"]?.boolValue == true
        && (insights?["result"]?["chapters"]?.arrayValue?.first?["chart"]?.stringValue == "streak_road")
        && (insights?["result"]?["chapters"]?.arrayValue?.first?["figures"]?["marks"]?.arrayValue?.isEmpty == false),
    String(describing: insights))

let recaps = await call("25", "recap.list")
check("recap.list answers the hub's recaps", (recaps?["result"]?.arrayValue?.count ?? 0) >= 3, String(describing: recaps))

let recap = await call("26", "recap.get", #"{"range":{"kind":"week","from":"\#(today)","to":"\#(today)","label":"This week"}}"#)
check(
    "recap.get answers frames with captions and poses",
    (recap?["result"]?["frames"]?.arrayValue?.count ?? 0) >= 1
        && recap?["result"]?["frames"]?.arrayValue?.first?["pose"]?.stringValue != nil,
    String(describing: recap))

// MARK: Config, pause and notifications

let configAnswer = await call("27", "config.get")
check(
    "config.get answers the typed config, with the hotkeys the shell owns left empty",
    configAnswer?["result"]?["sounds"]?.stringValue != nil
        && configAnswer?["result"]?["hotkey_capture"]?.stringValue == ""
        && configAnswer?["result"]?["day_boundary_hour"]?.intValue != nil,
    String(describing: configAnswer))

let setConfig = await call("28", "config.set", #"{"patch":{"sounds":"off"}}"#)
check("config.set answers the config it wrote", setConfig?["result"]?["sounds"]?.stringValue == "off",
      String(describing: setConfig))
_ = await call("29", "config.set", #"{"patch":{"sounds":"full"}}"#)

let pauseBefore = await call("30", "pause.get")
check("pause.get answers not paused", pauseBefore?["result"]?["paused"]?.boolValue == false,
      String(describing: pauseBefore))
let paused = await call("31", "pause.set", #"{"until":"\#(Timestamp.utc(clock.now().addingTimeInterval(3600)))"}"#)
check("pause.set answers paused until that time", paused?["result"]?["paused"]?.boolValue == true,
      String(describing: paused))
let resumed = await call("32", "pause.set", #"{"until":null}"#)
check("pause.set with no time answers not paused", resumed?["result"]?["paused"]?.boolValue == false,
      String(describing: resumed))

let plan = await call("33", "notifications.plan", #"{"now":"\#(Timestamp.utc(clock.now()))"}"#)
check("notifications.plan answers a schedule", plan?["result"]?["scheduled"]?.arrayValue != nil,
      String(describing: plan))
// A notification the app cannot identify cannot be removed, and a tap cannot be routed to the day it is about. The Mac's own
// model carries both, so the contract has to as well.
let planned = plan?["result"]?["scheduled"]?.arrayValue ?? []
check("every planned notification carries an id", planned.allSatisfy { $0["id"]?.stringValue?.isEmpty == false },
      String(describing: planned.first))

// F-066: what the app is handed carries counts, not titles, while the setting is off - which is the default. A distinctive
// entry is logged first, so a payload that leaked a title would be caught by this line rather than by a person reading it.
var secretEntry = LogRequest(text: "ACME-4821 settlement note")
secretEntry.date = journal.today()
_ = try journal.log(secretEntry, actor: .app, origin: .selfReported)
let quietPlan = await call("49", "notifications.plan", #"{"now":"\#(Timestamp.utc(clock.now()))"}"#)
let quietTexts = (quietPlan?["result"]?["scheduled"]?.arrayValue ?? []).flatMap { item in
    [item["title"]?.stringValue ?? "", item["body"]?.stringValue ?? ""]
}
// The plan can be empty at some hours of the day - a wrap reminder that has already passed is not scheduled - so this asserts
// the property over whatever the plan holds and pins the setting the property comes from. The non-vacuous half, where the facts
// are built directly and both answers are read, is the core's own NotificationPlanTests.titlesNeverAppearUnlessTheSettingIsOn.
check(
    "notifications.plan carries no entry titles while the setting is off, which is the default",
    journal.config.privacy.notificationTitles == false
        && quietTexts.allSatisfy { !$0.contains("ACME-4821") && !$0.contains("settlement") },
    "\(quietTexts)")
check("a planned notification about a day carries that day",
      planned.allSatisfy { item in
          item["category"]?.stringValue == "source" || item["day"]?.stringValue?.isEmpty == false
      },
      String(describing: planned.first))

// MARK: Presence, backups, the store and the doctor's neighbours

let spans = await call("34", "presence.spans", #"{"date":"\#(today)"}"#)
check("presence.spans answers a list", spans?["result"]?.arrayValue != nil, String(describing: spans))

let sample = await call("35", "presence.sample", #"{"at":"\#(Timestamp.utc(clock.now()))","idle_seconds":5,"locked":false}"#)
check("presence.sample answers without an error", sample?["error"] == nil, String(describing: sample))

let backups = await call("36", "backups.list")
check("backups.list answers a list", backups?["result"]?.arrayValue != nil, String(describing: backups))

let housekeeping = await call("37", "housekeeping.run")
check(
    "housekeeping.run makes the day's backup and answers its counts",
    housekeeping?["result"]?["backup_count"]?.intValue != nil && housekeeping?["result"]?["log_bytes"]?.intValue != nil,
    String(describing: housekeeping))

let facts = await call("38", "store.facts")
check(
    "store.facts answers the folder, its backups and that it is not encrypted",
    (facts?["result"]?["folder_display"]?.stringValue?.isEmpty == false)
        && facts?["result"]?["encrypted_at_rest"]?.boolValue == false,
    String(describing: facts))

let privacy = await call("39", "privacy.facts")
check(
    "privacy.facts answers what the core does connect to",
    privacy?["result"]?["approved_sources_network"]?.stringValue != nil,
    String(describing: privacy))

let collectors = await call("40", "collectors.status")
check(
    "collectors.status answers a row per collector, with the plan the core would run",
    collectors?["result"]?.arrayValue != nil,
    String(describing: collectors))

let rebuild = await call("41", "rebuild")
check("rebuild answers the counts it replayed", (rebuild?["result"]?["events"]?.intValue ?? 0) >= 1,
      String(describing: rebuild))

// MARK: All of a person's data (F-064)

// A home of its own, because these checks empty a folder and the harness's own store is in use above. The methods are the real
// table; only the store behind it is absent, which is the state the delete is for.
let dataHome = URL(fileURLWithPath: NSTemporaryDirectory())
    .appendingPathComponent("cadence-data-\(UUID().uuidString)")
let dataRoots = FileRoots(home: dataHome)
for folder in dataRoots.folders { try PlatformInfo.preparePrivateFolder(folder, repair: true) }
try Data(#"{"format":"config/1","workdays":["mon"]}"#.utf8).write(to: dataRoots.config)
try Data(#"{"setup_completed":true}"#.utf8).write(to: dataRoots.home.appendingPathComponent("windows.json"))
try Data("a backup".utf8).write(to: dataRoots.backups.appendingPathComponent("2026-12-25.db"))

let dataServer = BridgeServer(
    methods: CoreMethods(open: { throw CadenceError.validation("this harness holds no store for the export") },
                         roots: dataRoots, clock: clock),
    feed: nil)
func dataCall(_ id: String, _ method: String, _ params: String = "{}") async -> JSONValue? {
    let line = #"{"jsonrpc":"2.0","id":"\#(id)","method":"\#(method)","params":\#(params)}"#
    guard let reply = await dataServer.handle(line: line) else { return nil }
    return try? JSONParser.parse(reply)
}

let exported = await dataCall("50", "data.export")
let exportPath = exported?["result"]?["path"]?.stringValue
let dumpText = exportPath.flatMap { try? String(contentsOfFile: $0, encoding: .utf8) }
let dumpObject = dumpText.flatMap { try? JSONParser.parse($0) }
check(
    "data.export writes a JSON dump that lists the store and carries the config as JSON",
    exported?["error"] == nil && exportPath != nil
        && dumpObject?["format"]?.stringValue == "cadence.export/1"
        && (dumpObject?["file_count"]?.intValue ?? 0) >= 3
        && dumpObject?["config"]?["format"]?.stringValue == "config/1"
        && (dumpObject?["files"]?.arrayValue?.contains { $0["path"]?.stringValue == "windows.json" } ?? false),
    String(describing: exported) + " " + (dumpText ?? "no dump"))

let deleted = await dataCall("51", "data.delete")
let leftovers = (try? FileManager.default.subpathsOfDirectory(atPath: dataHome.path)) ?? []
check(
    "data.delete empties the store folder and removes the file that records setup, so the app is back at first run",
    deleted?["error"] == nil && (deleted?["result"]?["removed"]?.arrayValue?.count ?? 0) >= 3 && leftovers.isEmpty
        && !FileManager.default.fileExists(atPath: dataRoots.home.appendingPathComponent("windows.json").path),
    String(describing: deleted) + " leftovers: \(leftovers)")

// A folder holding somebody else's files and none of ours is refused, and nothing in it is touched.
let foreignHome = URL(fileURLWithPath: NSTemporaryDirectory())
    .appendingPathComponent("cadence-foreign-\(UUID().uuidString)")
try FileManager.default.createDirectory(at: foreignHome, withIntermediateDirectories: true)
try Data("keep me".utf8).write(to: foreignHome.appendingPathComponent("someone-elses-file.txt"))
let foreignServer = BridgeServer(
    methods: CoreMethods(open: { throw CadenceError.validation("no store") }, roots: FileRoots(home: foreignHome), clock: clock),
    feed: nil)
let foreignLine = #"{"jsonrpc":"2.0","id":"52","method":"data.delete","params":{}}"#
let foreignReply = await foreignServer.handle(line: foreignLine)
let foreignAnswer = foreignReply.flatMap { try? JSONParser.parse($0) }
check(
    "data.delete refuses a folder that is not this app's, and leaves the file in it",
    foreignAnswer?["error"]?["data"]?["kind"]?.stringValue == "invalid"
        && FileManager.default.fileExists(atPath: foreignHome.appendingPathComponent("someone-elses-file.txt").path),
    String(describing: foreignAnswer))

// MARK: The protocol's own answers

let unknown = await call("42", "no.such.method")
check(
    "a method the table does not have answers -32601",
    unknown?["error"]?["code"]?.intValue == Int64(BridgeServer.methodNotFound), String(describing: unknown))

let bad = await call("43", "day.get", #"{"date":"not-a-date"}"#)
check(
    "a bad parameter answers invalid with the contract's kind",
    bad?["error"]?["data"]?["kind"]?.stringValue == "invalid", String(describing: bad))

let restore = await call("44", "backups.restore", #"{"path":"\#(destination)"}"#)
check(
    "backups.restore refuses and says why, because the Mac has no restore either",
    restore?["error"]?["data"]?["kind"]?.stringValue == "invalid"
        && (restore?["error"]?["message"]?.stringValue?.contains("Mac has no restore") ?? false),
    String(describing: restore))

// The doctor is the process's own, not the bridge's: a process that was not given one must say so rather than invent a report.
// The report itself is proven where it lives, by the CLI's own tests against a real home on Windows.
let noDoctor = await call("45", "doctor")
check(
    "doctor without a doctor in the process answers invalid rather than inventing a report",
    noDoctor?["error"]?["data"]?["kind"]?.stringValue == "invalid", String(describing: noDoctor))

print(failures == 0 ? "ALL PASS" : "\(failures) FAILED")
exit(failures == 0 ? 0 : 1)
