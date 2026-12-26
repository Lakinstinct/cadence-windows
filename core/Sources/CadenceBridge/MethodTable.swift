import CadenceCore
import CadenceLogic
import Foundation

/// Answers the contract's calls by calling the Mac's own code. Every case names the type it delegates to; nothing here
/// computes a result of its own, and a method that is not in the table yet answers `-32601` rather than pretending.
///
/// The store is opened per call, the way the Mac's MCP server does it: a busy or newer store becomes a readable failure
/// on the call instead of a process that cannot serve the next one.
public struct CoreMethods: BridgeMethods {
    private let open: @Sendable () throws -> Journal
    /// Where the store and its folders are. The backup and store calls need the folder, not just the ledger, so the
    /// process that serves the shell passes the roots it resolved at launch. Without them those calls answer `invalid`
    /// rather than guessing a path.
    private let roots: FileRoots?
    private let clock: any Clock
    /// The doctor, supplied by the process that owns it. On the Mac the doctor is the CLI's own report
    /// (`Sources/cadence/AdminCommands.swift`), and this port keeps that layering: the bridge asks the CLI for it instead
    /// of growing a second doctor, and a process without one says so.
    private let doctor: (@Sendable () throws -> JSONValue)?
    /// The path of the running binary, which is what a collector's approval digest is built from. The CLI passes its own
    /// resolved path, the same value `CollectCommands.currentExecutablePath()` gives there.
    private let selfExecutable: String?

    public init(
        open: @escaping @Sendable () throws -> Journal, roots: FileRoots? = nil, clock: any Clock = BridgeClock(),
        doctor: (@Sendable () throws -> JSONValue)? = nil, selfExecutable: String? = nil
    ) {
        self.open = open
        self.roots = roots
        self.clock = clock
        self.doctor = doctor
        self.selfExecutable = selfExecutable
    }

    private func folder() throws -> FileRoots {
        guard let roots else { throw CadenceError.validation("this core process has no store folder") }
        return roots
    }

    public func answer(method: String, params: JSONValue, id: String) async -> RPCAnswer {
        do {
            switch method {
            // MARK: day

            case "day.get", "day.state":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                return .result(try dayStateJSON(journal, day))

            case "day.story":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                return .result(Contract.dayStory(try state(journal, day), now: Date()))

            case "day.declare":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                guard let text = params["kind"]?.stringValue, let kind = DayKind(rawValue: text) else {
                    throw CadenceError.validation("day.declare needs a kind")
                }
                try journal.declare(day, kind: kind, label: params["label"]?.stringValue, actor: .app)
                return .result(try dayStateJSON(journal, day))

            case "day.oncall.set":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                try journal.note(day, onCall: params["range"]?.objectValue != nil, actor: .app)
                return .result(try dayStateJSON(journal, day))

            case "day.note.set":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                try journal.note(
                    day, focus: params["focus"]?.stringValue, note: params["note"]?.stringValue,
                    onCall: params["on_call"]?.boolValue, actor: .app)
                return .result(try dayStateJSON(journal, day))

            case "day.seal":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                let copy = params["copy_standup"]?.boolValue ?? false
                _ = try journal.seal(day, actor: .app)
                let standup = try journal.standup(day, actor: .app)
                let state = try state(journal, day)
                return .result(
                    Contract.sealResult(
                        state, standup: standup, copyStandup: copy, now: Date(),
                        weekSealed: try weekSealed(journal, day), lastSealed: try lastSealed(journal, day)))

            case "day.reopen":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                _ = try journal.reopen(day: day, actor: .app)
                return .result(try dayStateJSON(journal, day))

            case "day.history":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                let zone = TimeZone(identifier: try journal.dayView(day).day.tz) ?? .current
                return .result(Contract.dayHistory(try journal.dayHistory(day), zone: zone))

            case "day.streak":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                return .result(Contract.streak(try journal.streak(asOf: day), lastSealed: try lastSealed(journal, day)))

            // MARK: plan

            case "plan.list":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                return .result(.array(try planTasks(journal, day).map(Contract.planTask)))

            case "plan.add":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                guard let title = params["title"]?.stringValue, !title.isEmpty else {
                    throw CadenceError.validation("plan.add needs a title")
                }
                // The Mac's own origin for a task the person typed; a suggestion that is picked is the same task.
                let origin: PlanOrigin = params["origin"]?.stringValue == Origin.collected.rawValue ? .suggested : .selfReported
                let task = try journal.planAdd(
                    title: title, day: day, estimateMin: params["estimate_min"]?.intValue, origin: origin, actor: .app)
                return .result(Contract.planTask(task))

            case "plan.resolve":
                let journal = try open()
                guard let taskID = params["task_id"]?.stringValue, !taskID.isEmpty else {
                    throw CadenceError.validation("plan.resolve needs a task id")
                }
                let reason = params["reason"]?.stringValue
                let note = params["reason_note"]?.stringValue
                switch params["resolution"]?.stringValue {
                case "done", "slipped", "dropped":
                    let status: TaskStatus =
                        params["resolution"]?.stringValue == "done"
                        ? .done : (params["resolution"]?.stringValue == "slipped" ? .slipped : .dropped)
                    let task = try journal.planResolve(
                        taskID: taskID, status: status, reason: reason, note: note, links: [], actor: .app)
                    return .result(Contract.planTask(task))
                case "moved":
                    // The Mac's move: the task slips on its own day and a copy joins the next workday, where it is carried.
                    guard let reason, !reason.isEmpty else {
                        throw CadenceError.validation("a task that moves needs a reason")
                    }
                    let carried = try journal.planMove(taskID: taskID, reason: reason, actor: .app)
                    return .result(Contract.planTask(carried.task))
                default:
                    throw CadenceError.validation("plan.resolve needs a resolution: done, slipped, dropped or moved")
                }

            case "plan.commit":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                let context = try journal.dayContext(on: day, at: nil)
                try journal.planCommit(day: day, tasks: context.plan.map(\.id), focus: nil, actor: .app)
                return .result(try dayStateJSON(journal, day))

            case "plan.suggest":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                let context = try journal.dayContext(on: day, at: nil)
                return .result(.array(context.suggestions.map(Contract.planSuggestion)))

            // MARK: entry

            case "entry.log":
                let journal = try open()
                let entry = try journal.log(try logRequest(params), actor: .app, origin: .selfReported)
                return .result(Contract.entry(entry))

            case "entry.query":
                let journal = try open()
                guard let from = try date(params, "from"), let to = try date(params, "to") else {
                    throw CadenceError.validation("entry.query needs from and to")
                }
                // The Mac's Log shows accepted entries only: a proposal waits in the Inbox and counts for nothing until it
                // is accepted, so listing it in the Log would show work that has not happened. Search also looks inside
                // notes, which is the Log's own rule (T3.27) rather than the Inbox's. A caller that wants proposals asks
                // for them by name.
                let statuses = strings(params, "statuses").compactMap { EntryStatus(rawValue: $0) }
                let query = EntryQuery(
                    from: from, to: to,
                    kinds: strings(params, "kinds").compactMap { EntryKind(rawValue: $0) },
                    families: strings(params, "families").compactMap { Family(rawValue: $0) },
                    origins: strings(params, "origins").compactMap { Origin(rawValue: $0) },
                    statuses: statuses.isEmpty ? [.accepted] : statuses,
                    search: params["search"]?.stringValue,
                    searchNotes: params["search_notes"]?.boolValue ?? true,
                    cursor: params["cursor"]?.stringValue,
                    limit: Int(params["limit"]?.intValue ?? 50))
                let page = try journal.query(query)
                return .result(Contract.entryPage(page.entries, before: page.next))

            case "entry.update":
                let journal = try open()
                guard let entryID = params["entry_id"]?.stringValue, !entryID.isEmpty else {
                    throw CadenceError.validation("entry.update needs an entry id")
                }
                let kind = params["kind"]?.stringValue.flatMap { EntryKind(rawValue: $0) }
                if params["kind"]?.stringValue != nil, kind == nil {
                    throw CadenceError.validation("entry.update: \(params["kind"]!.stringValue!) is not an entry kind")
                }
                let links = params["links"]?.arrayValue?.compactMap { $0["url"]?.stringValue }.map { Link.inferred(url: $0) }
                let entry = try journal.entryEdit(
                    entryID: entryID, title: params["title"]?.stringValue, kind: kind, links: links, actor: .app)
                return .result(Contract.entry(entry))

            case "entry.status":
                let journal = try open()
                guard let entryID = params["entry_id"]?.stringValue, !entryID.isEmpty else {
                    throw CadenceError.validation("entry.status needs an entry id")
                }
                guard let text = params["status"]?.stringValue, let status = EntryStatus(rawValue: text) else {
                    throw CadenceError.validation("entry.status needs a status")
                }
                return .result(Contract.entry(try journal.setStatus(entryID: entryID, to: status, note: nil, actor: .app)))

            case "entry.history":
                let journal = try open()
                guard let entryID = params["entry_id"]?.stringValue, !entryID.isEmpty else {
                    throw CadenceError.validation("entry.history needs an entry id")
                }
                // An entry's events carry the subject "entry:<id>", which is what the ledger writes (`EventPayload.subject`).
                return .result(
                    Contract.entryVersions(try journal.history(subject: "entry:\(entryID)"), entryID: entryID))

            case "inbox.list":
                let journal = try open()
                return .result(.array(try journal.inbox().map { Contract.inboxItem($0, why: EntryCopy.why($0)) }))

            case "inbox.accept", "inbox.dismiss":
                let journal = try open()
                let status: EntryStatus = method == "inbox.accept" ? .accepted : .dismissed
                var ids = strings(params, "ids")
                if method == "inbox.accept", params["all"]?.boolValue == true { ids = try journal.inbox().map(\.id) }
                var accepted: [String] = []
                var refused: [(id: String, reason: String)] = []
                for id in ids {
                    do {
                        _ = try journal.setStatus(entryID: id, to: status, note: nil, actor: .app)
                        accepted.append(id)
                    } catch {
                        // One refusal does not stop the rest: the shell shows what was taken and what was not, with why.
                        refused.append((id: id, reason: error.message))
                    }
                }
                return .result(Contract.inboxResult(accepted: accepted, refused: refused))

            // MARK: presence and the projections

            case "presence.spans":
                let journal = try open()
                let day = try date(params, "date") ?? journal.today()
                let view = try journal.dayView(day)
                return .result(.array(view.presence.map { Contract.presenceSpan($0, day: day) }))

            case "presence.sample":
                let roots = try folder()
                let at = params["at"]?.stringValue.flatMap { Timestamp.parse($0) } ?? clock.now()
                let idle = params["idle_seconds"]?.intValue ?? 0
                let locked = params["locked"]?.boolValue ?? false
                let event: PresenceEvent
                switch params["session_event"]?.stringValue {
                case "lock": event = .lock
                case "unlock": event = .unlock
                case "suspend": event = .sleep
                case "resume": event = .wake
                case "logoff", "shutdown": event = .powerOff
                case "logon": event = .sessionActive
                case nil, "": event = .sample(idleSeconds: Double(idle), unlocked: !locked)
                default:
                    throw CadenceError.validation("presence.sample: that session event is not one the core records")
                }
                // The app's own writer, which keeps the machine between events in `state/`, so a restart carries on from it.
                let writer = AppWriter(location: .found(roots), clock: clock)
                switch await writer.recordPresence(event, at: at) {
                case .success: return .result(.object([:]))
                case .failure(let failure): throw CadenceError.io(failure.detail)
                }

            case "presence.import":
                let journal = try open()
                let roots = try folder()
                let dir = params["path"]?.stringValue.map { URL(fileURLWithPath: $0) } ?? roots.spool
                let since = try date(params, "since")
                let zone = TimeZone(identifier: journal.config.profile.timezone) ?? .current
                let now = clock.now()
                let today = journal.config.dayBoundary.day(of: now, in: zone)
                let names = ((try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? [])
                    .filter { $0.hasPrefix("presence-") && $0.hasSuffix(".ndjson") }.sorted()
                var parsed = PresenceSpoolResult(spans: [], dayStarts: 0, malformed: 0)
                for name in names {
                    guard let data = FileManager.default.contents(atPath: dir.appendingPathComponent(name).path) else { continue }
                    let part = PresenceSpoolParser.parse(String(decoding: data, as: UTF8.self))
                    parsed.spans += part.spans
                    parsed.dayStarts += part.dayStarts
                    parsed.malformed += part.malformed
                }
                let spans = parsed.spans.filter { span in
                    (since == nil || span.day >= since!) && span.day <= today && span.end <= now
                }
                var written = 0
                var skipped = 0
                if !spans.isEmpty {
                    let result = try journal.backfillPresence(spans: spans, actor: .app)
                    written = result.written
                    skipped = result.skipped
                }
                return .result(["imported": .int(Int64(written)), "duplicates_skipped": .int(Int64(skipped))])

            case "rebuild":
                let journal = try open()
                try journal.store.rebuild()
                func count(_ table: String) throws -> Int64 {
                    try journal.store.db.first("SELECT COUNT(*) AS n FROM \(table)")?.int("n") ?? 0
                }
                return .result([
                    "events": .int(try journal.store.eventCount()),
                    "entries": .int(try count("entries")),
                    "tasks": .int(try count("plan_tasks")),
                    "spans": .int(try count("presence_spans")),
                ])

            // MARK: pause and notifications

            case "pause.get":
                let roots = try folder()
                return .result(Contract.pauseState(until: CapturePauseFile.pausedUntil(roots: roots, now: clock.now()), now: clock.now()))

            case "pause.set":
                let roots = try folder()
                let until = params["until"]?.stringValue.flatMap { Timestamp.parse($0) }
                try CapturePauseFile.write(until, roots: roots)
                return .result(Contract.pauseState(until: until, now: clock.now()))

            case "notifications.plan":
                let journal = try open()
                let now = params["now"]?.stringValue.flatMap { Timestamp.parse($0) } ?? clock.now()
                let zone = TimeZone(identifier: journal.config.profile.timezone) ?? .current
                let state = try state(journal, journal.today())
                // Leave, holidays and weekends declared workdays, for the days the plan looks ahead.
                var declared: [LocalDate: DayKind] = [:]
                var date = journal.today()
                for _ in 0..<14 {
                    if let declaration = try journal.declaration(of: date) { declared[date] = declaration.kind }
                    date = date.adding(days: 1)
                }
                let input = NotificationInput(
                    now: now, zone: zone, rules: DayRules(config: journal.config), declared: declared,
                    reminders: journal.config.reminders, showTitles: journal.config.privacy.notificationTitles,
                    facts: NotificationFacts(state: state))
                return .result(Contract.notificationPlan(NotificationPlan.scheduled(input)))

            // MARK: collectors

            case "collectors.status":
                let journal = try open()
                let (scheduler, runner) = try collectors(journal)
                var rows: [JSONValue] = []
                for collector in journal.config.collectors {
                    rows.append(try collectorRow(collector, scheduler: scheduler, runner: runner))
                }
                return .result(.array(rows))

            case "collectors.approve":
                let journal = try open()
                let (scheduler, runner) = try collectors(journal)
                guard let name = params["name"]?.stringValue,
                    let collector = journal.config.collectors.first(where: { $0.name == name })
                else { throw CadenceError.validation("collectors.approve needs the name of a collector in config.json") }
                let plan = try CollectorRunner.plan(for: collector, selfExecutable: try executable())
                // The shell shows the person a command and approves what it showed. If that is not the command the core
                // would run, the core refuses: approving something nobody saw is the one thing this must not do.
                let argv = strings(params, "argv")
                if !argv.isEmpty, argv != plan.arguments {
                    throw CadenceError.validation("collectors.approve: the command sent is not the one this build would run")
                }
                if let keys = params["env_keys"]?.arrayValue?.compactMap(\.stringValue),
                    Set(keys) != Set(plan.env.keys)
                {
                    throw CadenceError.validation("collectors.approve: the environment keys sent are not the ones this build would pass")
                }
                try runner.approve(plan)
                return .result(try collectorRow(collector, scheduler: scheduler, runner: runner))

            case "collectors.run":
                let journal = try open()
                let (scheduler, runner) = try collectors(journal)
                let steps: [CollectStep]
                if let name = params["name"]?.stringValue, !name.isEmpty {
                    steps = try scheduler.runIncremental(name: name)
                } else {
                    steps = try scheduler.runDue()
                }
                var counts: [String: JSONValue] = [:]
                var errors: [JSONValue] = []
                var runID: String?
                for step in steps {
                    switch step.result {
                    case .ran(let report):
                        runID = runID ?? report.runID
                        for (key, value) in report.counts { counts[key] = .int(value) }
                        if report.status != "ok" {
                            errors.append(
                                .object([
                                    "collector": .string(step.collector),
                                    "message": .string(report.problems.first ?? "the run reported \(report.status)"),
                                ]))
                        }
                    case .refused(let refusal):
                        errors.append(.object(["collector": .string(step.collector), "message": .string(refusal.message)]))
                    }
                }
                _ = runner
                return .result([
                    "run_id": .string(runID ?? ULIDGenerator(clock: clock, random: SystemRandomSource()).next()),
                    "counts": .object(counts),
                    "errors": .array(errors),
                ])

            case "housekeeping.run":
                let journal = try open()
                let roots = try folder()
                // The Mac's own background job runner, with the platform's agent check, doing one backup pass now.
                let housekeeping = Housekeeping(
                    work: AppWriter(location: .found(roots), clock: clock), agent: WindowsAgentStatus(), clock: clock)
                await housekeeping.run(.backup)
                let backups = try backups(journal).list()
                var logs: Int64 = 0
                if let names = try? FileManager.default.contentsOfDirectory(atPath: roots.logs.path) {
                    for name in names {
                        let url = roots.logs.appendingPathComponent(name)
                        if let size = (try? FileManager.default.attributesOfItem(atPath: url.path))?[.size] as? NSNumber {
                            logs += size.int64Value
                        }
                    }
                }
                let lastSuccess = housekeeping.status.jobs[.backup]?.lastSuccess
                return .result([
                    "last_backup": lastSuccess.map { .string(Timestamp.utc($0)) } ?? .null,
                    "backup_count": .int(Int64(backups.count)),
                    "log_bytes": .int(logs),
                ])

            case "entry.parse":
                let journal = try open()
                let text = params["text"]?.stringValue ?? ""
                let kind = params["kind"]?.stringValue.flatMap { EntryKind(rawValue: $0) }
                // A blank line with a kind is the quick-note bar's own state before anything is typed, so it is answered
                // rather than refused: the Mac's bar draws the kind chip for it and nothing else (CaptureAdapter.chips
                // returns the kind chip alone when the draft is blank). Refusing it here was why the Windows bar could
                // never draw the one thing the Mac's bar draws for a note. A blank line with no kind is still a caller's
                // mistake and is still refused.
                guard !text.isEmpty || kind != nil else {
                    throw CadenceError.validation("entry.parse needs text or a kind")
                }
                let zone = TimeZone(identifier: journal.config.profile.timezone) ?? .current
                let context = CaptureContext(
                    now: clock.now(), zone: zone, boundary: journal.config.dayBoundary,
                    classifier: try TicketClassifier(rules: journal.config.tickets))

                // The duplicate offer: an entry a collector already found that this line looks like, worked out by the logic
                // layer's own rule rather than a second copy of it. Only today's accepted collected entries can be a
                // duplicate, so only those are read.
                let today = journal.today()
                let found = (try? journal.query(
                    EntryQuery(from: today, to: today, origins: [.collected], statuses: [.accepted], limit: EntryQuery.maxLimit)
                ).entries) ?? []
                let draft = CaptureDraft(text: text, kind: kind)
                let duplicate = CaptureAdapter.duplicate(of: draft, in: found, context: context)

                return .result(Contract.captureParse(draft, context: context, offers: duplicate.map { [$0] } ?? []))

            case "privacy.facts":
                let journal = try open()
                return .result(Contract.privacyFacts(collectors: journal.config.collectors))

            case "proof.coverage":
                let journal = try open()
                let range = try rangeParams(params)
                let entries = try journal.query(
                    EntryQuery(
                        from: range.from, to: range.to, statuses: [.accepted], limit: EntryQuery.maxLimit)
                ).entries
                var titles = 0
                var digests = 0
                var hashes = 0
                for entry in entries {
                    switch entry.export {
                    case .include: titles += 1
                    case .digest: digests += 1
                    case .exclude: hashes += 1
                    }
                }
                var sealed = 0
                var open = 0
                var date = range.from
                while date <= range.to {
                    if try journal.dayView(date).day.sealedAt != nil { sealed += 1 } else { open += 1 }
                    date = date.adding(days: 1)
                }
                // The file's own summary, built in memory. The cards then say what the export will say instead of a second
                // opinion counted a different way: sealed workdays, planned done, and the preview under its own redaction all
                // come out of the same exporter the file comes out of.
                let profile = journal.config.profile
                let proof = try ProofExporter.export(
                    journal.store,
                    ProofRequest(
                        from: range.from, to: range.to, zone: profile.timezone, name: profile.name, role: profile.role,
                        rules: DayRules(config: journal.config), generatedAt: clock.now()))
                let summary = proof.json["summary"]
                let sealedValue = summary?["sealed_workdays"]?["value"]?.intValue.map(Int.init)
                let sealedOf = summary?["sealed_workdays"]?["of"]?.intValue.map(Int.init)
                let planDone = summary?["plan_done"]?["value"]?.intValue.map(Int.init)
                let planned = summary?["plan_done"]?["of"]?.intValue.map(Int.init)
                return .result(
                    Contract.proofCoverage(
                        range: Contract.range(kind: range.kind, from: range.from, to: range.to, label: range.label),
                        entries: entries.count, withTitles: titles, asDigests: digests, asHashes: hashes,
                        daysSealed: sealed, daysOpen: open, events: proof.events, sealedWorkdays: sealedValue,
                        countedWorkdays: sealedOf, planDone: planDone, planned: planned,
                        preview: Contract.proofPreview(proof.json)))

            // MARK: summary, findings, insights and recaps

            case "summary.get":
                let journal = try open()
                let range = try rangeParams(params)
                let summary = try journal.summary(from: range.from, to: range.to, label: range.label)
                return .result(
                    Contract.summary(summary, range: Contract.range(kind: range.kind, from: range.from, to: range.to, label: range.label), dropped: try droppedTasks(journal, range.from, range.to)))

            case "findings.get":
                let journal = try open()
                let range = try rangeParams(params)
                let summary = try journal.summary(from: range.from, to: range.to, label: range.label)
                return .result(.array(summary.findings.map(Contract.finding)))

            case "insights.get":
                let journal = try open()
                let range = try rangeParams(params)
                // The Mac's own read of a range: the summary, the stretch before it, the weekly series, the day shape,
                // the calendar's days and the streak, in one snapshot. The page's words are its `InsightsPage`.
                let figures = try InsightsLoader.load(
                    journal, range: InsightsRange(word: range.kind) ?? .week, from: range.from, to: range.to, now: clock.now())
                let page = InsightsPage(figures, showsStreak: true, locale: .current)
                return .result(
                    Contract.insights(
                        page, range: Contract.range(kind: range.kind, from: range.from, to: range.to, label: range.label)))

            case "recap.get":
                let journal = try open()
                let range = try rangeParams(params)
                let today = journal.today()
                let recap: Recap?
                switch range.kind {
                case "week":
                    recap = try RecapBuilder.weekly(journal, monday: range.from)
                case "month":
                    recap = try RecapBuilder.monthly(journal, from: range.from, to: range.to, today: today)
                case "cycle":
                    recap = try RecapBuilder.cycle(journal, today: today)
                default:
                    recap = try RecapBuilder.monthly(journal, from: range.from, to: range.to, today: today)
                }
                guard let recap else {
                    throw CadenceError.validation("there is no cycle recap: set a cycle start date first")
                }
                return .result(Contract.recap(recap, kind: range.kind))

            case "recap.hub":
                let journal = try open()
                let oneOnOne = try date(params, "one_on_one")
                return .result(Contract.recapHub(try RecapBuilder.hub(journal, today: journal.today(), oneOnOne: oneOnOne)))

            case "recap.list":
                let journal = try open()
                let hub = try RecapBuilder.hub(journal, today: journal.today(), oneOnOne: nil)
                var recaps: [Recap] = [hub.weekly, hub.monthly, hub.oneOnOne]
                if let cycle = hub.cycle { recaps.insert(cycle, at: 2) }
                recaps += hub.earlier
                return .result(.array(recaps.map(Contract.recapRef)))

            case "doctor":
                guard let doctor else { throw CadenceError.validation("this core process has no doctor") }
                return .result(try doctor())

            // MARK: config

            case "config.get":
                let journal = try open()
                return .result(Contract.config(journal.config))

            case "config.set":
                let journal = try open()
                let roots = try folder()
                let patch = params["patch"] ?? .null
                var config = journal.config
                let before = config
                // Each field goes through the Mac's own `setting(_:to:)`, so the whole config is validated the way the
                // CLI validates it, and a patch that would leave it invalid is refused rather than written.
                if let sounds = patch["sounds"]?.stringValue { config = try config.setting("sounds", to: sounds) }
                if let hour = patch["day_boundary_hour"]?.intValue {
                    config = try config.setting("dayBoundary.hour", to: "\(hour)")
                }
                if let minute = patch["day_boundary_minute"]?.intValue {
                    config = try config.setting("dayBoundary.minute", to: "\(minute)")
                }
                if let titles = patch["notification_titles"]?.boolValue {
                    config = try config.setting("privacy.notificationTitles", to: titles ? "true" : "false")
                }
                if let pattern = patch["tickets"]?["pattern"]?.stringValue {
                    config = try config.setting("tickets.pattern", to: try Self.jsonText(.string(pattern)))
                }
                if let selfInitiated = patch["tickets"]?["self_initiated"]?.stringValue {
                    config = try config.setting("tickets.selfInitiated", to: try Self.jsonText(.string(selfInitiated)))
                }
                if let window = patch["tickets"]?["title_window"]?.intValue {
                    config = try config.setting("tickets.titleWindow", to: "\(window)")
                }
                if let reminders = patch["reminders"]?.arrayValue {
                    config = try config.setting("reminders", to: try Self.jsonText(.array(reminders.map(Self.reminderJSON))))
                }
                if let wrap = patch["wrap_times"]?.arrayValue?.compactMap(\.stringValue) {
                    // The wrap times are the wrap reminders: the config has one list, and the shell edits the times in it.
                    var reminders: [JSONValue] = config.reminders.filter { $0.kind != .wrap }.map { reminder in
                        Contract.reminder(kind: reminder.kind.rawValue, at: reminder.at, after: reminder.after)
                    }
                    reminders += wrap.map { Contract.reminder(kind: "wrap", at: $0, after: nil) }
                    config = try config.setting("reminders", to: try Self.jsonText(.array(reminders)))
                }
                try ConfigStore.save(config, to: roots.config)
                // The ticket rules decide how entries are classified, so a change to them is recorded as digests, as the
                // CLI does (`ConfigCommands.ConfigSet`).
                if config.tickets.pattern != before.tickets.pattern
                    || config.tickets.selfInitiated != before.tickets.selfInitiated
                {
                    try journal.recordClassifier(actor: .app)
                }
                return .result(Contract.config(config))

            // MARK: backups and the store

            case "backups.list":
                let journal = try open()
                let backups = try backups(journal)
                let files = try backups.list()
                // A file is the week's weekly one when it is the newest backup of its own week, which is the one the Mac's
                // retention keeps beyond the last fourteen days.
                var seenWeeks = Set<LocalDate>()
                var weekly: [URL: Bool] = [:]
                for file in files {
                    let week = Self.weekStart(file.day)
                    weekly[file.url] = !seenWeeks.contains(week)
                    seenWeeks.insert(week)
                }
                return .result(.array(files.map { Contract.backup($0, weekly: weekly[$0.url] ?? false) }))

            case "backups.restore":
                // The Mac has no restore: its own Settings sheet says so and never replaces the log, it only shows where the
                // backups are (`Sources/CadenceUI/Settings/SettingsSheets.swift:91`). Overwriting a live store is the one
                // thing this bridge will not invent, so the call refuses and says why instead of doing something the
                // reference product deliberately does not do.
                throw CadenceError.validation(
                    "Restoring over the live log is not something this build does: the Mac has no restore either. "
                        + "The backups are listed, and restoring one is a copy of the file with Cadence closed.")

            case "store.facts":
                let journal = try open()
                let roots = try folder()
                let files = try backups(journal).list()
                var seenWeeks = Set<LocalDate>()
                var weekly: [URL: Bool] = [:]
                for file in files {
                    let week = Self.weekStart(file.day)
                    weekly[file.url] = !seenWeeks.contains(week)
                    seenWeeks.insert(week)
                }
                let attributes = try? FileManager.default.attributesOfItem(atPath: roots.database.path)
                let bytes = (attributes?[.size] as? NSNumber)?.int64Value
                return .result(
                    Contract.storeFacts(
                        folder: roots.home.path, bytes: bytes,
                        backups: files.map { Contract.backup($0, weekly: weekly[$0.url] ?? false) },
                        // The ledger is a SQLite file on this disk with owner-only access, and it is not encrypted.
                        encrypted: false))

            // MARK: all of a person's data (F-064)

            case "data.export":
                // One file that says what the store holds. A proof is a range artifact and the Proof screen owns it, so this
                // writes one only when a range is given, and names it beside the dump when it does.
                let roots = try folder()
                var proofPath: String?
                if let from = try date(params, "from"), let to = try date(params, "to") {
                    let journal = try open()
                    guard from <= to else { throw CadenceError.validation("from: \(from) is after \(to)") }
                    guard to <= journal.today() else { throw CadenceError.validation("to: \(to) is in the future") }
                    let profile = journal.config.profile
                    let request = ProofRequest(
                        from: from, to: to, zone: profile.timezone, name: profile.name, role: profile.role,
                        rules: DayRules(config: journal.config), generatedAt: clock.now())
                    let proof = try ProofExporter.export(journal.store, request)
                    let url = roots.exports.appendingPathComponent("\(from)_\(to).cadence-proof.json")
                    try PrivateFile.save(proof.bytes, to: url)
                    proofPath = url.path
                }
                let destination = params["destination_path"]?.stringValue.flatMap { $0.isEmpty ? nil : URL(fileURLWithPath: $0) }
                let dump = try DataPortability.dump(
                    home: roots.home, exports: roots.exports, destination: destination, now: clock.now())
                return .result(
                    Contract.dataExport(
                        path: dump.path, bytes: dump.bytes, files: dump.files, proof: proofPath,
                        summary: "\(dump.files) files, \(dump.bytes) bytes written to \(dump.path)"))

            case "data.delete":
                // Everything under the store folder and nothing else. The journal is opened per call, so nothing holds the
                // database here; a file another process still has open makes this fail and say which, rather than half-empty
                // the folder and report success.
                let roots = try folder()
                let removed = try DataPortability.deleteEverything(home: roots.home)
                return .result(
                    Contract.dataDelete(
                        folder: roots.home.path, removed: removed,
                        summary: removed.isEmpty
                            ? "There was nothing to remove."
                            : "\(removed.count) entries removed. The app is back at first run."))

            // MARK: proof

            case "proof.export":
                let journal = try open()
                guard let from = try date(params, "from"), let to = try date(params, "to") else {
                    throw CadenceError.validation("proof.export needs from and to")
                }
                guard from <= to else { throw CadenceError.validation("from: \(from) is after \(to)") }
                guard to <= journal.today() else { throw CadenceError.validation("to: \(to) is in the future") }
                guard let destination = params["destination_path"]?.stringValue, !destination.isEmpty else {
                    throw CadenceError.validation("proof.export needs a destination path")
                }
                let profile = journal.config.profile
                let request = ProofRequest(
                    from: from, to: to, zone: profile.timezone, name: profile.name, role: profile.role,
                    rules: DayRules(config: journal.config), generatedAt: clock.now())
                let proof = try ProofExporter.export(journal.store, request)
                let url = URL(fileURLWithPath: destination)
                try PrivateFile.save(proof.bytes, to: url)
                let report = ProofVerifier.verify(bytes: proof.bytes)
                let summary = "\(from) to \(to): \(proof.events) events, \(proof.items) items, \(proof.witnesses) witness codes"
                return .result(
                    Contract.proofExport(
                        path: url.path, bytes: proof.bytes.count, checks: Self.proofChecks(proof.json),
                        passed: report.passed, summary: summary))

            case "proof.witnesses":
                let journal = try open()
                let range = try dateRange(params)
                let witnesses = try journal.store.witnesses(from: range.from, through: range.to)
                // The code's own event is where its time comes from: a witness records the day and the code, not an instant.
                let rows = try witnesses.map { witness in
                    Contract.witness(witness, at: try journal.store.find(witnessCode: witness.code)?.at)
                }
                return .result(.array(rows))

            case "proof.verify":
                // The shell sends the path of the file it wants checked, which is what a person picked in the open dialog.
                guard let path = params["path"]?.stringValue, !path.isEmpty else {
                    throw CadenceError.validation("proof.verify needs a path")
                }
                guard let data = FileManager.default.contents(atPath: path) else {
                    throw CadenceError.notFound("there is no file at \(path)")
                }
                let bytes = [UInt8](data)
                let report = ProofVerifier.verify(bytes: [UInt8](bytes))
                // The file's own check list, so the shell shows what was checked rather than a list this side made up.
                let checks = (try? JSONParser.parse(String(decoding: bytes, as: UTF8.self)))
                    .map { Self.proofChecks($0) } ?? []
                return .result(Contract.proofVerify(report, checks: checks))

            default:
                return .unknownMethod
            }
        } catch let failure as CadenceError {
            return .failure(RPCFailure(kind: Self.kind(of: failure), message: failure.message, detail: method))
        } catch {
            return .failure(.other("The core failed to answer \(method).", "\(error)"))
        }
    }

    /// The contract's eight kinds, from the Mac's own error cases (`Sources/CadenceCore/Support/CadenceError.swift`).
    static func kind(of failure: CadenceError) -> String {
        switch failure {
        case .usage, .validation: "invalid"
        case .storeBusy: "busy"
        case .notFound: "missing"
        case .schemaTooNew: "newer_schema"
        case .integrity: "corrupt"
        case .io: "other"
        }
    }

    // MARK: parameters

    private func date(_ params: JSONValue, _ key: String) throws -> LocalDate? {
        guard let text = params[key]?.stringValue, !text.isEmpty else { return nil }
        guard let day = LocalDate(text) else { throw CadenceError.validation("\(key): \(text) is not a date") }
        return day
    }

    private func logRequest(_ params: JSONValue) throws -> LogRequest {
        guard let text = params["text"]?.stringValue, !text.isEmpty else {
            throw CadenceError.validation("entry.log needs text")
        }
        let kind = params["kind"]?.stringValue.flatMap { EntryKind(rawValue: $0) }
        if params["kind"]?.stringValue != nil, kind == nil {
            throw CadenceError.validation("entry.log: \(params["kind"]!.stringValue!) is not an entry kind")
        }
        return LogRequest(
            text: text, kind: kind, date: try date(params, "date"), occurredAt: params["occurred_at"]?.stringValue,
            ticket: params["ticket"]?.stringValue, quantity: params["quantity"]?.intValue,
            durationMin: params["duration_min"]?.intValue, note: params["note"]?.stringValue)
    }

    // MARK: results

    /// The day as the shell's `DayStateDto` wants it: the app's own read (`DayState(context:)`) and its own assembly
    /// (`TodayInput`), then the contract's field names.
    private func dayStateJSON(_ journal: Journal, _ day: LocalDate) throws -> JSONValue {
        Contract.dayState(
            try state(journal, day), now: Date(), weekSealed: try weekSealed(journal, day),
            lastSealed: try lastSealed(journal, day), behind: behindSignal(journal))
    }

    /// The source that feeds the count and is behind, if any: the first enabled, approved collector whose last runs failed,
    /// with the local clock time of its last run. A day read never fails because a collector read did - the signal is worth
    /// having, not worth losing the day for - so a refused read is no signal rather than an error.
    private func behindSignal(_ journal: Journal) -> DayStory.Behind? {
        guard let (scheduler, runner) = try? collectors(journal), let selfExecutable = try? executable() else { return nil }
        let zone = TimeZone(identifier: journal.config.profile.timezone) ?? .current
        for collector in journal.config.collectors where collector.enabled {
            guard let plan = try? CollectorRunner.plan(for: collector, selfExecutable: selfExecutable),
                runner.isApproved(plan)
            else { continue }
            guard (try? runner.health(name: collector.name))?.isFailing == true else { continue }
            let last = (try? scheduler.history(name: collector.name))?.lastRun
            let clock = last.map { Timestamp.clockTime($0, in: zone) } ?? "-"
            return DayStory.Behind(source: collector.name, lastSync: clock)
        }
        return nil
    }

    private func state(_ journal: Journal, _ day: LocalDate) throws -> DayState {
        DayState(context: try journal.dayContext(on: day, at: nil))
    }

    /// This week's sealed days, Monday first, from the Mac's own day reads. The contract shows the dates; the core keeps
    /// the counts, so the dates are read rather than counted twice.
    private func weekSealed(_ journal: Journal, _ day: LocalDate) throws -> [LocalDate] {
        var dates: [LocalDate] = []
        var date = Contract.mondayOf(day)
        while date <= day {
            if try journal.dayView(date).day.sealedAt != nil { dates.append(date) }
            date = date.adding(days: 1)
        }
        return dates
    }

    /// The most recent sealed day at or before this one. The core records seals as events, not as a last-sealed fact, so
    /// this walks the ledger's own day reads back until it finds one, and gives up rather than scanning for ever.
    private func lastSealed(_ journal: Journal, _ day: LocalDate) throws -> LocalDate? {
        for offset in 0..<60 {
            let date = day.adding(days: -offset)
            if try journal.dayView(date).day.sealedAt != nil { return date }
        }
        return nil
    }

    /// A reminder as the config's own JSON: kind, at, after.
    static func reminderJSON(_ reminder: JSONValue) -> JSONValue {
        Contract.reminder(
            kind: reminder["kind"]?.stringValue ?? "", at: reminder["at"]?.stringValue,
            after: reminder["after"]?.stringValue)
    }

    /// A value as the text `Config.setting(_:to:)` parses.
    static func jsonText(_ value: JSONValue) throws -> String {
        do {
            return try CanonicalJSON.string(value)
        } catch {
            throw CadenceError.validation("config: a value could not be written as JSON")
        }
    }

    /// The range a summary, a findings list, an insights page or a recap covers, as the shell sent it.
    private func rangeParams(_ params: JSONValue) throws -> (kind: String, from: LocalDate, to: LocalDate, label: String) {
        guard let range = params["range"], let fromText = range["from"]?.stringValue,
            let toText = range["to"]?.stringValue, let from = LocalDate(fromText), let to = LocalDate(toText)
        else { throw CadenceError.validation("this call needs a range with from and to") }
        guard from <= to else { throw CadenceError.validation("the range starts after it ends") }
        return (range["kind"]?.stringValue ?? "custom", from, to, range["label"]?.stringValue ?? "")
    }

    /// Tasks dropped in the range, from the projection: the Mac's summary counts slips by reason and does not carry dropped
    /// tasks, and the shell's SummaryDto asks for them.
    private func droppedTasks(_ journal: Journal, _ from: LocalDate, _ to: LocalDate) throws -> Int {
        let row = try journal.store.db.first(
            "SELECT COUNT(*) AS n FROM plan_tasks WHERE status = 'dropped' AND day >= ? AND day <= ?",
            [.text(from.description), .text(to.description)])
        return Int(row?.int("n") ?? 0)
    }

    /// The Mac's own scheduler and runner, built the way the CLI's `openScheduler()` builds them.
    private func collectors(_ journal: Journal) throws -> (CollectScheduler, CollectorRunner) {
        let roots = try folder()
        let zone = TimeZone(identifier: journal.config.profile.timezone) ?? .current
        let ids = ULIDGenerator(clock: clock, random: SystemRandomSource())
        let transform = MapTransform(
            roots: roots, zone: zone, boundary: journal.config.dayBoundary, clock: clock, ids: ids)
        let runner = CollectorRunner(
            roots: roots, journal: journal, runner: SystemProcessRunner(), selfExecutable: try executable(),
            environment: ProcessInfo.processInfo.environment, transform: transform)
        return (CollectScheduler(runner: runner, journal: journal, roots: roots, clock: clock), runner)
    }

    /// The running binary's path, which is what a collector's approval digest is built from. The process passes its own
    /// resolved path; a process that did not gets the same resolution the CLI does.
    private func executable() throws -> String {
        if let selfExecutable, !selfExecutable.isEmpty { return selfExecutable }
        let first = CommandLine.arguments.first ?? "cadence"
        if PlatformInfo.isAbsolutePath(first) {
            return URL(fileURLWithPath: first).resolvingSymlinksInPath().path
        }
        return URL(fileURLWithPath: FileManager.default.currentDirectoryPath).appendingPathComponent(first)
            .resolvingSymlinksInPath().path
    }

    /// One collector as the core knows it. The title, what it reads, the sentence under it and its one action are the Mac's
    /// Sources pane, which the shell ports; the plan, the approval, the health and the last run are the core's.
    private func collectorRow(
        _ collector: Config.Collector, scheduler: CollectScheduler, runner: CollectorRunner
    ) throws -> JSONValue {
        let plan = try? CollectorRunner.plan(for: collector, selfExecutable: try executable())
        let approved = plan.map(runner.isApproved) ?? false
        let history = try scheduler.history(name: collector.name)
        let health = try runner.health(name: collector.name)
        let state = !collector.enabled ? "off" : (!approved ? "needs_approval" : (health.isFailing ? "failing" : "ok"))
        let action = state == "needs_approval" ? "approve" : (state == "off" ? "details" : "run_now")
        return [
            "name": .string(collector.name),
            "title": .string(""),
            "executable": .string(plan?.executable ?? collector.command?.first ?? ""),
            "argv": .array((plan?.arguments ?? collector.command ?? []).map { .string($0) }),
            "env_keys": .array((plan?.env.keys.sorted() ?? collector.env.keys.sorted()).map { .string($0) }),
            "reads": .string(""),
            "state": .string(state),
            "action": .string(action),
            "state_text": .string(""),
            "last_sync": history.lastRun.map { .string(Timestamp.utc($0)) } ?? .null,
            "failures_in_a_row": .int(Int64(health.failuresInARow)),
        ]
    }

    /// The proof file's own check list: the seven ids the verifier walks.
    static func proofChecks(_ json: JSONValue) -> [String] {
        json["checks"]?.arrayValue?.compactMap(\.stringValue) ?? []
    }

    /// The first day of a backup's week, as the Mac's retention counts weeks.
    static func weekStart(_ day: LocalDate) -> LocalDate {
        day.adding(days: -(Weekday.allCases.firstIndex(of: day.weekday) ?? 0))
    }

    /// The Mac's own backups object, built the way the CLI builds it (`BackupCommands.openBackups`).
    private func backups(_ journal: Journal) throws -> Backups {
        let roots = try folder()
        guard let zone = TimeZone(identifier: journal.config.profile.timezone) else {
            throw CadenceError.validation("config: profile.timezone is not a time zone")
        }
        return Backups(
            store: journal.store, folder: roots.backups, clock: clock, zone: zone, boundary: journal.config.dayBoundary)
    }

    /// A from/to pair, defaulting to nothing at either end.
    private func dateRange(_ params: JSONValue) throws -> (from: LocalDate?, to: LocalDate?) {
        (try date(params, "from"), try date(params, "to"))
    }

    /// The day's plan as the shell lists it: what the morning commit picked, then what is carried in before it is
    /// committed. The same set the day state carries, so the two never disagree.
    private func planTasks(_ journal: Journal, _ day: LocalDate) throws -> [PlanTask] {
        let context = try journal.dayContext(on: day, at: nil)
        return context.plan + context.carried
    }

    /// A list of strings from a parameter that may be absent, null, or an array.
    private func strings(_ params: JSONValue, _ key: String) -> [String] {
        params[key]?.arrayValue?.compactMap(\.stringValue) ?? []
    }

    private func dayViewJSON(_ view: DayView) -> JSONValue {
        [
            "day": view.day.json,
            "tasks": .array(view.tasks.map(\.json)),
            "entries": .array(view.entries.map(\.json)),
            "presence": .array(
                view.presence.map { range in
                    .object([
                        "start": .string(range.start), "end": .string(range.end),
                        "source": .string(range.source.rawValue),
                    ])
                }),
        ]
    }
}

/// The wall clock the bridge uses when its caller does not pass one. The CLI's `SystemClock` is internal to that module,
/// so the bridge carries the two lines it needs rather than reaching into another target.
public struct BridgeClock: Clock {
    public init() {}
    public func now() -> Date { Date() }
}
