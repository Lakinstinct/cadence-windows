import CadenceCore
import CadenceLogic
import Foundation

/// The shell's own types, built from the Mac's values (docs/native-windows/BRIDGE-DESIGN.md).
///
/// Nothing here works out a number the core does not already have. Every field is copied from a `CadenceCore` or
/// `CadenceLogic` value: the day's story, ring, streak and rhythm are the Mac's own projections, and the assembly of a
/// day is the same one the app makes (`Sources/CadenceLogic/TodayInput.swift`, ported from the Mac's
/// `Sources/CadenceUI/Window/Today/TodayInput.swift`). Where the contract asks for a field the core has no source for,
/// it comes back null and the reason is in `NOTICE-DEVIATIONS.md`.
public enum Contract {
    // MARK: - The day

    /// `DayStateDto`. The story is the Mac's `DayStory`, the world its `TodayWorld`, the ring its `DayRing`.
    public static func dayState(
        _ state: DayState, now: Date, weekSealed: [LocalDate] = [], lastSealed: LocalDate? = nil,
        behind: DayStory.Behind? = nil
    ) -> JSONValue {
        let context = state.context
        let zone = context.flatMap { TimeZone(identifier: $0.zone) } ?? .current
        let input = todayInput(state, now: now, zone: zone)
        let story = input.story
        let tasks = input.plan + input.carried
        return [
            "date": .string(state.day.description),
            "kind": .string(state.kind.rawValue),
            "kind_label": context.flatMap { $0.view.day.label }.map { .string($0) } ?? .null,
            "on_call": onCall(state.onCall, on: state.day, in: zone),
            "started_at": state.startedAt.map { .string(Timestamp.utc($0)) } ?? .null,
            "sealed_at": state.sealedAt.map { .string(Timestamp.utc($0)) } ?? .null,
            "tasks": .array(tasks.map(planTask)),
            // The tasks carried in from the last workday while today's plan is not committed yet, apart from the plan rather
            // than merged into it: the panel draws them under their own heading, and a list that cannot be told apart from
            // the plan cannot be drawn that way.
            "carried": .array(input.carried.map(planTask)),
            // The source that feeds the count and is behind, with the local clock time of its last run. Null when nothing is
            // behind, which is the ordinary case.
            "behind": behind.map { JSONValue.object(["source": .string($0.source), "last_sync": .string($0.lastSync)]) }
                ?? .null,
            // The wrap-up reminder time that has passed today, or null when none has. The panel's action reads it, so a day
            // whose reminder has gone can still be closed from the panel whatever state outranks wrap-up due.
            "wrap_up_reminder": input.day.wrapUpReminder.map { .string($0) } ?? .null,
            "ring": [
                "planned": .int(Int64(state.ring.planned)),
                "done": .int(Int64(state.ring.done)),
                "slipped": .int(Int64(state.ring.slipped)),
                "dropped": .int(Int64(state.ring.dropped)),
                "beads": .array(tasks.map { .string($0.status.rawValue) }),
            ],
            "streak": streak(state.streak, lastSealed: lastSealed),
            "story": [
                "state": .string(story.state.rawValue),
                // The pose the day's state picks, from the logic layer's own mapping: the view draws it and does not decide
                // it, so the two halves cannot disagree about which character a sealed day shows.
                "pose": .string(TempoPose.name(for: story.state).rawValue),
                "world": .string(input.world.name),
                "headline": .string(story.headline),
                "sentence": .string(story.sentence),
                "voice": .string(story.voice),
            ],
            "context": dayContext(state, input: input, weekSealed: weekSealed, zone: zone),
            // The day's four metric cards, from the logic layer's own `TodayInput.metrics`: the shell draws them and does not
            // recompute them, so the numbers on Today cannot disagree with the ones Insights shows.
            "metrics": .array(input.metrics.map(metric)),
            // The rhythm band, when there is a usual range to draw it against. Nil is a real answer - the app is still
            // learning, or nothing has been counted - so it is null rather than an empty band that would draw as one.
            "band": input.band.map(band) ?? .null,
            // The last workday while its grace window is still open, for the card that offers to wrap it up (the Mac's
            // `YesterdayCard`, TodayCards.swift:381-410). Null when there is nothing to wrap up, which is the ordinary case: a
            // card with no subject is not drawn, so the shell is told there is no card rather than given empty words.
            "yesterday": yesterday(input),
        ]
    }

    /// `YesterdayDto`: the last workday's summary and the one action that closes it. The words are the logic layer's own
    /// `TodayInput.yesterdaySummary`, which is the port of the Mac's, so the shell cannot compose a different sentence from
    /// the same numbers. The action's title is the logic layer's `TodayAction` too, for the same reason.
    ///
    /// The card's own fallback - "Wednesday is not sealed yet" - is not modelled: `yesterdaySummary` and `yesterday` carry
    /// identical guards, so a day that has a card always has its summary, and a fallback that cannot be reached would be a
    /// state the shell draws and the core never sends.
    private static func yesterday(_ input: TodayInput) -> JSONValue {
        guard let name = input.yesterday, let summary = input.yesterdaySummary, let previous = input.day.previous else {
            return .null
        }
        return [
            "date": .string(previous.date.description),
            "name": .string(name),
            "line": .string(summary.line),
            "detail": .string(summary.detail),
            "action": .string(TodayAction.wrapUpYesterday(name).title),
        ]
    }

    /// `TodayBandDto`: the rhythm band as values, from the logic layer's own `TodayBand`. The shell draws it; the numbers,
    /// the usual range as it stood on each date, and the words are all the core's.
    private static func band(_ value: TodayBand) -> JSONValue {
        let history: [JSONValue] = value.history.map { point in
            [
                "date": .string(point.date.description),
                "items": .int(Int64(point.items)),
                "usual_low": point.usual.map { .int(Int64($0.low)) } ?? .null,
                // The ribbon splits at the median, so the median has to travel: the Mac's band draws high-to-median in one tone
                // and median-to-low in the other (TodayBandView.swift:120-133), and a shell that only knew the ends could not.
                "usual_median": point.usual.map { .int(Int64($0.median)) } ?? .null,
                "usual_high": point.usual.map { .int(Int64($0.high)) } ?? .null,
                "inside": .bool(point.inside),
            ]
        }
        return [
            "history": .array(history),
            "date": .string(value.date.description),
            "today": value.today.map { .int(Int64($0)) } ?? .null,
            "usual_low": .int(Int64(value.usual.low)),
            "usual_median": .int(Int64(value.usual.median)),
            "usual_high": .int(Int64(value.usual.high)),
            "by_now_low": value.byNow.map { .int(Int64($0.low)) } ?? .null,
            "by_now_high": value.byNow.map { .int(Int64($0.high)) } ?? .null,
            "stale": .bool(value.stale),
            "clock": .string(value.clock),
            "name": value.name.map { .string($0) } ?? .null,
            "voice": .string(value.voice),
            "legend": .string(value.legend),
            "table_rows": .array(value.rows(locale: .current).map { .array($0.map { .string($0) }) }),
        ]
    }

    /// `DayMetricDto`: one of the day's four metric cards, with the picture the Mac draws under its words. The picture is a
    /// closed set of three shapes rather than a free drawing: a card that could carry anything would leave the shell guessing.
    private static func metric(_ card: TodayMetric) -> JSONValue {
        [
            "label": .string(card.label),
            "sentence": .string(card.sentence),
            "value": .array(card.value.map { part in
                ["number": .string(part.number), "unit": .string(part.unit)]
            }),
            "comparison": .string(card.comparison),
            "table_rows": .array(card.rows.map { .array($0.map { .string($0) }) }),
            "voice": .string(card.voice),
            "picture": picture(card.picture),
        ]
    }

    /// `MetricPictureDto`: which of the three shapes it is, and the fields that shape uses. The others are null rather than
    /// zero, so a shell cannot draw a block count it was never given.
    private static func picture(_ picture: TodayMetric.Picture) -> JSONValue {
        switch picture {
        case .blocks(let family, let count):
            return .object([
                "kind": .string("blocks"),
                "family": .string(family.rawValue),
                "count": .int(Int64(count)),
                "share_permille": .null,
                "legend": .null,
            ])
        case .span(let share):
            return .object([
                "kind": .string("span"),
                "family": .null,
                "count": .null,
                // Permille, not a fraction: canonical JSON admits integers only, so the share crosses the bridge as
                // thousandths and the shell divides. A float here would be a value that survives one parser and not the next.
                "share_permille": share.map { .int(Int64(($0 * 1000).rounded())) } ?? .null,
                "legend": .null,
            ])
        case .legend(let items):
            return .object([
                "kind": .string("legend"),
                "family": .null,
                "count": .null,
                "share_permille": .null,
                "legend": .array(items.map { item in
                    ["family": .string(item.family.rawValue), "text": .string(item.text)]
                }),
            ])
        }
    }

    /// `DayStoryDto`, for the one surface that asks for the story alone.
    public static func dayStory(_ state: DayState, now: Date) -> JSONValue {
        let zone = state.context.flatMap { TimeZone(identifier: $0.zone) } ?? .current
        let input = todayInput(state, now: now, zone: zone)
        let story = input.story
        return [
            "state": .string(story.state.rawValue),
            "world": .string(input.world.name),
            "headline": .string(story.headline),
            "sentence": .string(story.sentence),
            "voice": .string(story.voice),
        ]
    }

    /// `StreakDto`. The count is the Mac's `Streak.current`; the last sealed day is the most recent sealed day at or
    /// before this one, which the core does not record as such, so the caller reads it from the ledger.
    public static func streak(_ streak: Streak?, lastSealed: LocalDate?) -> JSONValue {
        [
            "sealed_workdays": .int(Int64(streak?.current ?? 0)),
            "last_sealed": lastSealed.map { .string($0.description) } ?? .null,
        ]
    }

    /// `DayHistoryLineDto`, oldest first, as the Mac's `dayHistory` returns it.
    public static func dayHistory(_ items: [DayHistoryItem], zone: TimeZone) -> JSONValue {
        .array(
            items.map { item in
                [
                    "day": .string(Timestamp.local(item.at, in: zone).prefix(10).description),
                    "kind": .string(item.kind.rawValue),
                    "at": .string(Timestamp.utc(item.at)),
                    "actor": .string(item.actor.rawValue),
                ]
            })
    }

    /// `SealResultDto`: the day as it now stands, the witness code, and the stand-up the wrap-up copied.
    ///
    /// The code is the one the Mac's own stand-up ends in (`Journal.standup(_:actor:)`, which appends the day's
    /// `witness.checkpoint`), and the stand-up text comes back only when the shell asked to copy it, the way the
    /// wrap-up sheet does.
    public static func sealResult(
        _ state: DayState, standup: StandupText, copyStandup: Bool, now: Date, weekSealed: [LocalDate],
        lastSealed: LocalDate?
    ) -> JSONValue {
        [
            "day": dayState(state, now: now, weekSealed: weekSealed, lastSealed: lastSealed),
            "witness_code": .string(standup.code),
            "standup": copyStandup ? .string(standup.text) : .null,
        ]
    }

    // MARK: - The pieces of a day

    /// `PlanTaskDto`.
    public static func planTask(_ task: PlanTask) -> JSONValue {
        [
            "id": .string(task.id),
            "day": .string(task.day),
            "position": .int(task.position),
            "title": .string(task.title),
            "origin": .string(task.origin.rawValue),
            "status": .string(task.status.rawValue),
            "planned_at": .string(task.plannedAt),
            "ticket": task.ticket.map { .string($0.key) } ?? .null,
            "slip_reason": task.reason.map { .string($0) } ?? .null,
            "reason_note": task.reasonNote.map { .string($0) } ?? .null,
            "estimate_min": task.estimateMin.map { .int($0) } ?? .null,
        ]
    }

    /// `EntryDto`. The note is the entry's own `attrs.note`, which is where the capture parser and the Inbox put it.
    public static func entry(_ entry: Entry) -> JSONValue {
        [
            "id": .string(entry.id),
            "day": .string(entry.day),
            "kind": .string(entry.kind.rawValue),
            "family": .string(entry.family.rawValue),
            "title": .string(entry.title),
            "occurred_at": entry.occurredAt.map { .string($0) } ?? .null,
            "duration_seconds": entry.durationS.map { .int($0) } ?? .null,
            "quantity": .int(entry.quantity),
            "ticket": entry.ticket.map { ticket in
                .object([
                    "key": .string(ticket.key),
                    "self_initiated": .bool(ticket.class == .selfInitiated),
                ])
            } ?? .null,
            "links": .array(entry.links.map { .object(["url": .string($0.url), "title": .null]) }),
            "tags": .array(entry.tags.map { .string($0) }),
            "origin": .string(entry.origin.rawValue),
            "source": entry.source.map { .string($0) } ?? .null,
            "source_ref": entry.sourceRef.map { .string($0) } ?? .null,
            "status": .string(entry.status.rawValue),
            "backfilled": .bool(entry.backfilled),
            "after_seal": .bool(entry.afterSeal),
            "export_policy": .string(entry.export.rawValue),
            "note": entry.attrs["note"].map { .string($0.stringValue ?? "") } ?? .null,
        ]
    }

    /// `PresenceSpanDto`. The ledger stores a span as its day, start, end and source, so the id is the span's own start
    /// (unique within a day) and the three Windows fields the ledger has no source for come back as their empties.
    public static func presenceSpan(_ span: PresenceRange, day: LocalDate) -> JSONValue {
        [
            "id": .string(span.start),
            "day": .string(day.description),
            "start": .string(span.start),
            "end": span.end.isEmpty ? .null : .string(span.end),
            "locked": .bool(false),
            "idle_seconds": .int(0),
            "session_event": .null,
        ]
    }

    /// `EntryPageDto`. Pages are whole days, so the cursor is the day the next page starts before.
    public static func entryPage(_ entries: [Entry], before: String?) -> JSONValue {
        ["items": .array(entries.map(entry)), "before": before.map { .string($0) } ?? .null]
    }

    /// `EntryVersionDto`. The ledger's own events for one entry, oldest first: each one is a version of it, and the change
    /// it records is the event type that wrote it.
    public static func entryVersions(_ events: [Event], entryID: String) -> JSONValue {
        .array(
            events.enumerated().map { index, event in
                [
                    "entry_id": .string(entryID),
                    "version": .int(Int64(index + 1)),
                    "at": .string(event.at),
                    "actor": .string(event.actor.rawValue),
                    "change": .string(event.type),
                ]
            })
    }

    /// `InboxItemDto`. The reason a proposal is here is the Mac's own sentence (`EntryCopy.why`), not a new one.
    public static func inboxItem(_ entry: Entry, why: String) -> JSONValue {
        [
            "id": .string(entry.id),
            "family": .string(entry.family.rawValue),
            "title": .string(entry.title),
            "day": .string(entry.day),
            "occurred_at": entry.occurredAt.map { .string($0) } ?? .null,
            "why": .string(why),
            "origin": .string(entry.origin.rawValue),
        ]
    }

    /// `InboxResultDto`: what was accepted, and what refused with its reason.
    public static func inboxResult(accepted: [String], refused: [(id: String, reason: String)]) -> JSONValue {
        [
            "accepted": .array(accepted.map { .string($0) }),
            "refused": .array(refused.map { .object(["id": .string($0.id), "reason": .string($0.reason)]) }),
        ]
    }

    /// `PlanSuggestionDto`. The reason is the core's own: `PlanSuggestionItem.reason` is the sentence the Mac's plan sheet
    /// shows. A suggestion carries no ticket of its own, and it comes from what a source or the person recorded, which is
    /// the ledger's `collected` origin.
    public static func planSuggestion(_ item: PlanSuggestionItem) -> JSONValue {
        [
            "title": .string(item.title),
            "reason": .string(item.reason),
            "ticket": .null,
            "origin": .string(Origin.collected.rawValue),
        ]
    }

    // MARK: - Config

    /// `ConfigDto`. Every field is the config's own; the three hotkeys come back empty because they are not in the
    /// Mac's `config.json` at all. They live in the shell's own `windows.json` (`Cadence.Platform/WindowsSettings.cs`),
    /// which the core does not read, so the shell fills those three from the file it owns.
    public static func config(_ config: Config) -> JSONValue {
        [
            "sounds": .string(config.sounds.rawValue),
            "reminders": .array(
                config.reminders.map { item in
                    Self.reminder(kind: item.kind.rawValue, at: item.at, after: item.after)
                }),
            "collectors": .array(
                config.collectors.map { collector in
                    Self.collectorJSON(collector)
                }),
            "tickets": [
                "pattern": .string(config.tickets.pattern),
                "self_initiated": .string(config.tickets.selfInitiated),
                "title_window": .int(Int64(config.tickets.titleWindow)),
            ],
            "day_boundary_hour": .int(Int64(config.dayBoundary.hour)),
            "day_boundary_minute": .int(Int64(config.dayBoundary.minute)),
            "notification_titles": .bool(config.privacy.notificationTitles),
            "wrap_times": .array(
                config.reminders.filter { $0.kind == .wrap }.compactMap(\.at).sorted().map { .string($0) }),
            "hotkey_capture": .string(""),
            "hotkey_quick_note": .string(""),
            "hotkey_discreet": .string(""),
        ]
    }

    /// A reminder as the config's own JSON: kind, at, after.
    public static func reminder(kind: String, at: String?, after: String?) -> JSONValue {
        [
            "kind": .string(kind),
            "at": at.map { .string($0) } ?? .null,
            "after": after.map { .string($0) } ?? .null,
        ]
    }

    /// A collector as the config declares it.
    public static func collectorJSON(_ collector: Config.Collector) -> JSONValue {
        let command: JSONValue = .array((collector.command ?? []).map { .string($0) })
        let env: JSONValue = .object(collector.env.mapValues { .string($0) })
        let every: JSONValue = collector.everyMinutes.map { .int(Int64($0)) } ?? .null
        return [
            "name": .string(collector.name),
            "enabled": .bool(collector.enabled),
            "builtin": collector.builtin.map { .string($0) } ?? .null,
            "command": command,
            "env": env,
            "every_minutes": every,
            "at": .array(collector.at.map { .string($0) }),
        ]
    }

    // MARK: - Privacy and proof coverage

    /// `PrivacyFactsDto`, the core's half. What the app talks to is a fact the core holds: the collectors it is configured to
    /// run and the executables they run. The rest is the shell's About pane, and whether the process is isolated is something
    /// the shell measures about itself, not something the core can see.
    public static func privacyFacts(collectors: [Config.Collector]) -> JSONValue {
        let running = collectors.filter(\.enabled)
        let sources: String =
            running.isEmpty
            ? String(localized: "No source is enabled.")
            : running.map { collector in
                let command = collector.command?.first ?? collector.builtin ?? ""
                return command.isEmpty ? collector.name : "\(collector.name): \(command)"
            }.joined(separator: ", ")
        return [
            "network_summary": .string(""),
            "approved_sources_network": .string(sources),
            "isolated": .bool(false),
            "isolation_detail": .string(""),
            "fonts": .string(""),
        ]
    }

    /// `ProofCoverageDto`, the core's half: how many entries the range has, how each one would travel under its own export
    /// policy, and which of its days are sealed. The preview rows are the proof reader's, which the shell ports.
    public static func proofCoverage(
        range: JSONValue, entries: Int, withTitles: Int, asDigests: Int, asHashes: Int, daysSealed: Int, daysOpen: Int,
        events: Int, sealedWorkdays: Int?, countedWorkdays: Int?, planDone: Int?, planned: Int?, preview: [JSONValue]
    ) -> JSONValue {
        [
            "range": range,
            "entries": .int(Int64(entries)),
            "with_titles": .int(Int64(withTitles)),
            "as_digests": .int(Int64(asDigests)),
            "as_hashes": .int(Int64(asHashes)),
            "days_sealed": .int(Int64(daysSealed)),
            "days_open": .int(Int64(daysOpen)),
            "events": .int(Int64(events)),
            "sealed_workdays": sealedWorkdays.map { .int(Int64($0)) } ?? .null,
            "counted_workdays": countedWorkdays.map { .int(Int64($0)) } ?? .null,
            "plan_done": planDone.map { .int(Int64($0)) } ?? .null,
            "planned": planned.map { .int(Int64($0)) } ?? .null,
            "preview": .array(preview),
        ]
    }

    /// The proof's own preview: the latest day in the file that lists items, latest first, at most four, each with the
    /// title the file gives it and nothing the file keeps back. The Mac's `ProofReader.snapshot` reads the same fields, so
    /// the two screens show the same redaction.
    public static func proofPreview(_ file: JSONValue, limit: Int = 4) -> [JSONValue] {
        let days = file["days"]?.arrayValue ?? []
        guard let day = days.last(where: { !($0["items"]?.arrayValue ?? []).isEmpty }) else { return [] }
        let date = day["date"]?.stringValue ?? ""
        let items = (day["items"]?.arrayValue ?? []).sorted {
            ($0["occurred_at"]?.stringValue ?? "") > ($1["occurred_at"]?.stringValue ?? "")
        }
        return items.prefix(limit).map { item in
            let redacted = item["redacted"]?.boolValue == true
            let kind = item["kind"]?.stringValue ?? ""
            // "2026-10-28T15:12:40+05:30": the file writes local time, so the clock is characters 11 to 15.
            let time = item["occurred_at"]?.stringValue.flatMap { text -> String? in
                text.count >= 16 ? String(text.dropFirst(11).prefix(5)) : nil
            }
            return [
                "entry_id": item["ev"] ?? .string(""),
                "shown": redacted ? .string("\(kind), title hidden") : (item["title"] ?? .string("")),
                "policy": .string(redacted ? "digest" : "include"),
                "origin": item["origin"] ?? .string(""),
                "day": .string(date),
                "time": time.map(JSONValue.string) ?? .null,
                "kind": .string(kind),
                "family": item["family"] ?? .null,
                "title": redacted ? .null : (item["title"] ?? .null),
                "ticket": redacted ? .null : (item["ticket"]?["key"] ?? .null),
            ]
        }
    }

    // MARK: - The capture parser

    /// `CaptureParseDto`. The chips are the Mac's own bar chips: `CaptureAdapter.chips`, the same function the Mac's
    /// `CaptureBarModel.chips` reads, so the Windows bar draws what the Mac's bar draws - the kind chip first, then one chip
    /// per recognised piece, each with the small word before its value ("kind Shipped", "ticket ACME-482913 assigned").
    ///
    /// Two faults came from answering the parser's tokens here instead. No kind chip was ever drawn, because the kind is a
    /// hint on the draft and only becomes a chip when the words themselves name it, so the quick-note state - a blank line
    /// that is a note - had nothing on it at all. And every chip carried the token's own text as its name with the same value
    /// beside it, so a ticket chip read "ACME-482913 ACME-482913" where the Mac reads "ticket ACME-482913". Both are the
    /// adapter's job, and the adapter is in this core already.
    public static func captureParse(
        _ draft: CaptureDraft, context: CaptureContext, offers: [Entry] = []
    ) -> JSONValue {
        let chips: [JSONValue] = CaptureAdapter.chips(for: draft, context: context).map { chip in
            [
                "type": .string(chip.role.rawValue),
                "text": .string(chip.label),
                "value": .string(chip.value),
                "editable": .bool(true),
                "detail": chip.detail.map(JSONValue.string) ?? .null,
                "family": chip.family.map { JSONValue.string($0.rawValue) } ?? .null,
                "is_figure": .bool(chip.isFigure),
            ]
        }
        // An entry a collector already found that this line looks like, so the bar can offer to link it rather than log a
        // second copy. The offer is the logic layer's own rule (CaptureAdapter.duplicate); the words are its own too.
        let duplicates: [JSONValue] = offers.map { entry in
            JSONValue.object([
                "entry_id": .string(entry.id),
                "title": .string(entry.title),
                "day": .string(entry.day.description),
                "kind": .string(entry.kind.rawValue),
                "message": .string(CaptureAdapter.duplicateMessage(entry)),
            ])
        }
        return ["chips": .array(chips), "duplicate_offers": .array(duplicates)]
    }

    // MARK: - Summary, findings, insights, recaps

    /// `RangeDto`, echoed back as the shell sent it.
    public static func range(kind: String, from: LocalDate, to: LocalDate, label: String) -> JSONValue {
        ["kind": .string(kind), "from": .string(from.description), "to": .string(to.description), "label": .string(label)]
    }

    /// `SummaryDto`. Every number is the Mac's own `Summary`; the counts of meetings led, decisions challenged, mentoring
    /// and incidents are the ledger's own kinds, and dropped tasks are counted from the projection because the Mac's summary
    /// does not carry them.
    public static func summary(_ summary: Summary, range: JSONValue, dropped: Int) -> JSONValue {
        let kinds = summary.kindCounts ?? [:]
        let slips = summary.slipsByReason ?? [:]
        return [
            "range": range,
            "planned": .int(Int64(summary.planTotal ?? 0)),
            "done": .int(Int64(summary.planDone ?? 0)),
            "items_logged": .int(Int64(summary.entries ?? 0)),
            "prs_merged": .int(Int64(summary.mergedPRs ?? 0)),
            "reviews": .int(Int64(summary.reviews ?? 0)),
            "meetings_led": .int(Int64(kinds[EntryKind.meetingLed.rawValue] ?? 0)),
            "decisions_challenged": .int(Int64(kinds[EntryKind.decisionChallenged.rawValue] ?? 0)),
            "mentored": .int(Int64(kinds[EntryKind.mentoring.rawValue] ?? 0)),
            "incidents": .int(Int64(kinds[EntryKind.incidentHandled.rawValue] ?? 0)),
            "slips_reprioritised": .int(Int64(slips["reprioritised"] ?? 0)),
            "slips_blocked": .int(Int64(slips["blocked"] ?? 0)),
            "slips_too_big": .int(Int64(slips["too_big"] ?? 0)),
            "dropped": .int(Int64(dropped)),
            "gen_ai_sessions": .int(Int64(summary.aiSessions ?? 0)),
            "workdays_counted": .int(Int64(summary.countedWorkdays)),
        ]
    }

    /// `FindingDto`. The sentence is the core's own; the Mac has no caution findings, so none of them is one.
    public static func finding(_ finding: Finding) -> JSONValue {
        [
            "id": .string(finding.kind.rawValue),
            "text": .string(finding.text),
            "comparison": .null,
            "is_caution": .bool(false),
        ]
    }

    /// `InsightsDto`. The nine chapters are the Mac's own `InsightsPage`: its labels, numbers, claims, comparisons and
    /// the figures behind each picture. The pictures are drawn by each window; every figure they print is here, so a
    /// window that draws nothing still has the table twin and the sentence.
    public static func insights(_ page: InsightsPage, range: JSONValue) -> JSONValue {
        [
            "range": range,
            "chapters": .array(page.chapters.map { Contract.chapter($0) }),
            "forming": .bool(page.forming != nil),
            "forming_note": page.forming.map { _ in .string(String(localized: "Trends appear after three weeks, because two points are not a pattern.")) } ?? .null,
            "forming_workdays": .int(Int64(page.forming?.workdays ?? 0)),
            "forming_of": .int(Int64(page.forming?.of ?? InsightsLoader.formingWorkdays)),
        ]
    }

    /// One `InsightsChapterDto`. A chapter with nothing to draw sends no chart and no figures, and says why in `note`.
    public static func chapter(_ chapter: InsightsChapter) -> JSONValue {
        [
            "id": .string(chapter.id.rawValue),
            "label": .string(chapter.label),
            "number": .string(chapter.number),
            "unit": chapter.unit.map { .string($0) } ?? .null,
            "claim": .string(chapter.claim),
            "comparison": chapter.comparison.map { .string($0) } ?? .null,
            "chart": chapter.chart.map { .string($0.kind) } ?? .null,
            "figures": chapter.chart.map(figures) ?? .null,
            "table_rows": .array((chapter.table?.rows ?? []).map { .array($0.map { .string($0) }) }),
            "trend": chapter.trend.map { .string($0.rawValue) } ?? .null,
            "trend_up": .bool(chapter.trend == .up),
            "note": chapter.note.map { .string($0) } ?? .null,
        ]
    }

    /// `ChartFiguresDto`: the marks in the order the core computed them, plus the value that fills the plot and the axis.
    public static func figures(_ chart: InsightsChapter.Chart) -> JSONValue {
        var out: [String: JSONValue] = ["summary": .string(chart.figures.summary)]
        func marks(_ list: [[String: JSONValue]]) { out["marks"] = .array(list.map { .object($0) }) }
        let dates = ChartDates(locale: .current)
        switch chart {
        case .weekBars(let f):
            marks(f.bars.map { bar in
                [
                    "label": .string(bar.label), "text": .string(bar.text),
                    "value": bar.value.map { .int(Int64($0)) } ?? .null,
                    "detail": bar.detail.map { .string($0) } ?? .null,
                    "partial": .bool(bar.partial),
                    "family": f.family.map { .string($0.rawValue) } ?? .null,
                ]
            })
            out["scale"] = .int(Int64(f.scale))
        case .streak(let f):
            // The stops are milestones on the road; the run itself is the head, and the view places both from these.
            marks(f.stops.map { stop in
                [
                    "label": .string(String(stop)), "value": .int(Int64(stop)),
                    "state": .string(stop <= f.current ? "passed" : "next"),
                ]
            })
            out["current"] = .int(Int64(f.current))
            out["paused"] = .int(Int64(f.paused))
            out["scale"] = .int(Int64(f.length))
        case .calendar(let f):
            marks(f.days.map { day in
                ["label": .string(day.date.description), "state": .string(stateWord(day.state))]
            })
            out["heads"] = .array(f.columns.map { .string(dates.weekdayShortName($0)) })
        case .split(let f):
            marks(f.parts.map { part in
                [
                    "label": .string(part.label), "text": .string(String(part.count)),
                    "value": .int(Int64(part.count)), "family": part.family.map { .string($0.rawValue) } ?? .null,
                ]
            })
            out["scale"] = .int(Int64(f.merged))
        case .strata(let f):
            marks(f.layers.map { layer in
                [
                    "label": .string(layer.label), "text": .string(String(layer.count)),
                    "value": .int(Int64(layer.count)), "family": .string(layer.family.rawValue),
                ]
            })
        case .slips(let f):
            marks(f.reasons.map { reason in
                ["label": .string(reason.label), "text": .string(String(reason.count)), "value": .int(Int64(reason.count))]
            })
            out["scale"] = .int(Int64(max(1, f.reasons.first?.count ?? 1)))
        case .dayShape(let f):
            marks(f.rows.map { row in
                [
                    "label": .string(dates.weekdayShortName(row.weekday)),
                    "text": row.start.map { .string($0) } ?? .null,
                    "detail": row.end.map { .string($0) } ?? .null,
                    "value": row.days.map { .int(Int64($0)) } ?? .null,
                ]
            })
            out["ticks"] = .array(f.ticks.map { .string($0) })
        case .tiles(let f):
            marks(f.tiles.map { tile in
                ["label": .string(tile.label), "text": .string(tile.value), "family": .string(tile.family.rawValue)]
            })
        }
        return .object(out)
    }

    /// A calendar day's state as the view draws it: one word, and the kind of day off when it is one.
    static func stateWord(_ state: ConsistencyFigures.State) -> String {
        switch state {
        case .sealed: "sealed"
        case .notSealed: "not_sealed"
        case .open: "open"
        case .off(let kind): "off_\(kind.rawValue)"
        case .beforeLedger: "before_ledger"
        }
    }

    /// `RecapDto`. The frames, their captions, sentences, poses and tiles are the Mac's own recap.
    public static func recap(_ recap: Recap, kind: String, recapKind: String? = nil) -> JSONValue {
        let frames: [JSONValue] = recap.frames.enumerated().map { index, frame in
            let text = [frame.headline, frame.paragraph].filter { !$0.isEmpty }.joined(separator: " ")
            let tiles: [JSONValue] = frame.tiles.map { tile in
                [
                    "label": .string(tile.label),
                    "count": .int(Int64(tile.count)),
                    "style": .string(tileStyle(tile.style)),
                    "family": .null,
                    "outlined": .bool(tile.style == .outlined),
                ]
            }
            let delivered: [JSONValue] = frame.delivered.map { item in
                ["title": .string(item.title), "self_started": .bool(item.selfStarted)]
            }
            // `text` stays for the hub cards, which read one sentence. The story draws the headline and the paragraph
            // separately, at 58 and 18 points, so they are sent separately as well as joined: a view that had to split
            // the join would be guessing where the headline ends.
            return [
                "index": .int(Int64(index)),
                "caption": .string(frame.caption),
                "text": .string(text),
                "headline": .string(frame.headline),
                "paragraph": .string(frame.paragraph),
                "pose": .string(frame.pose.rawValue),
                "level": frame.level.map { .string(String(format: "%.3f", $0)) } ?? .null,
                "deep": [
                    "name": .string(frame.deep.name),
                    "background": .string(frame.deep.bg.light),
                    "ink": .string(frame.deep.ink.light),
                ],
                "delivered": .array(delivered),
                "tiles": .array(tiles),
            ]
        }
        return [
            // Two vocabularies on purpose: the range's kind is what the range picker speaks ("week"), the recap's is what
            // the shell's recap type is called ("weekly"). They are different enumerations on the other side.
            "kind": .string(recapKind ?? kind),
            "range": range(kind: kind, from: recap.from, to: recap.to, label: recap.name),
            "name": .string(recap.name),
            "title": .string(recap.title),
            "span": .string(recap.span),
            "plan_percent": recap.planPercent.map { .int(Int64($0)) } ?? .null,
            "plan_line": recap.planLine.map { .string($0) } ?? .null,
            "note": recap.note.map { .string($0) } ?? .null,
            // Copy as text: the core already writes both, so the shell copies the core's words rather than rebuilding
            // them from the frames, which is where a second vocabulary would creep in.
            "plain_text": .string(recap.plainText()),
            "markdown": .string(recap.markdown()),
            "frames": .array(frames),
        ]
    }

    /// A tile's style on the wire: the thing the frame is about, a second thing beside it, or one of the faint rest.
    static func tileStyle(_ style: RecapTiles.Style) -> String {
        switch style {
        case .solid: "solid"
        case .outlined: "outlined"
        case .faint: "faint"
        }
    }

    /// The recap hub: the four cards, the date the 1:1 card counts from, the earlier recaps, and the line under them.
    /// One answer rather than five calls, because every card is built from the same read of the ledger.
    public static func recapHub(_ hub: RecapHub) -> JSONValue {
        [
            "today": .string(hub.today.description),
            "weekly": recap(hub.weekly, kind: "week", recapKind: "weekly"),
            "monthly": recap(hub.monthly, kind: "month", recapKind: "monthly"),
            "cycle": hub.cycle.map { recap($0, kind: "cycle", recapKind: "cycle") } ?? .null,
            "one_on_one": recap(hub.oneOnOne, kind: "custom", recapKind: "one_on_one"),
            "one_on_one_date": .string(hub.oneOnOneDate.description),
            "earlier": .array(hub.earlier.map { recapRef($0) }),
            "note": .string(hub.note),
        ]
    }

    /// `RecapRefDto`, one row of the recap hub.
    public static func recapRef(_ recap: Recap) -> JSONValue {
        [
            "id": .string(recap.id),
            "kind": .string(recap.kind.rawValue),
            "title": .string(recap.title),
            "from": .string(recap.from.description),
            "to": .string(recap.to.description),
        ]
    }

    // MARK: - Pause and notifications

    /// `PauseStateDto`. The pause file holds the time capture resumes, and nothing else.
    public static func pauseState(until: Date?, now: Date) -> JSONValue {
        let paused = until.map { $0 > now } ?? false
        return [
            "paused": .bool(paused),
            "until": until.map { .string(Timestamp.utc($0)) } ?? .null,
            "reason": .null,
        ]
    }

    /// `NotificationPlanDto`. Each notification is the Mac's own plan for the next week; the category and its buttons are
    /// the identifiers the shell already uses, lowercased to the contract's spelling.
    public static func notificationPlan(_ planned: [PlannedNotification]) -> JSONValue {
        let scheduled: [JSONValue] = planned.compactMap { notification in
            guard let fireAt = notification.fireAt else { return nil }
            let actions: [JSONValue] = NotificationAction.actions(for: notification.category).map {
                JSONValue.string($0.rawValue.lowercased())
            }
            return [
                "id": .string(notification.id),
                "category": .string(notification.category.rawValue.lowercased()),
                "day": notification.day.map { .string($0.description) } ?? .null,
                "at": .string(Timestamp.utc(fireAt)),
                "title": .string(notification.title),
                "body": .string(notification.body),
                "actions": .array(actions),
            ]
        }
        return ["scheduled": .array(scheduled)]
    }

    // MARK: - Proofs

    /// `ProofExportDto`. The checks are the proof file's own list (`checks` in the file, seven ids), each one the verifier
    /// has just walked; the summary is the Mac's own sentence for the export.
    public static func proofExport(path: String, bytes: Int, checks: [String], passed: Bool, summary: String) -> JSONValue {
        [
            "path": .string(path),
            "bytes": .int(Int64(bytes)),
            "checks": .array(checks.map { .object(["id": .string($0), "label": .string($0), "pass": .bool(passed), "detail": .null]) }),
            "summary": .string(summary),
        ]
    }

    /// `ProofVerifyDto`. The verifier's own failures, its own last line as the message, and the file's checks marked with
    /// the one verdict it gives: `tools/verify_proof.py` reports a single result, not one per check.
    public static func proofVerify(_ report: ProofReport, checks: [String]) -> JSONValue {
        let message = report.lines.last(where: { $0.hasPrefix("RESULT") }) ?? (report.passed ? "RESULT  PASS" : "RESULT  FAIL")
        return [
            "pass": .bool(report.passed),
            "checks": .array(
                checks.map { id in
                    .object([
                        "id": .string(id), "label": .string(id), "pass": .bool(report.passed),
                        "detail": report.lines.first { $0.hasPrefix(Self.proofLinePrefix(id)) }
                            .map { .string($0) } ?? .null,
                    ])
                }),
            "failures": .array(report.fails.map { .string($0) }),
            "message": .string(message),
        ]
    }

    /// The verifier line that reports a check, when it has one: the file's ids and the verifier's lines do not use the
    /// same words for every check.
    static func proofLinePrefix(_ id: String) -> String {
        switch id {
        case "sequence", "links", "chain": id
        case "witnesses": "witness"
        default: "\u{0}no line"
        }
    }

    /// `WitnessDto`.
    public static func witness(_ witness: Witness, at: String?) -> JSONValue {
        [
            "code": .string(witness.code),
            "day": .string(witness.date.description),
            "at": at.map { .string($0) } ?? .null,
            "posted_to": .null,
        ]
    }

    /// `BackupDto`. Weekly here means this file is the newest backup of its own week, which is the one the Mac's retention
    /// keeps beyond the last fourteen days.
    public static func backup(_ file: BackupFile, weekly: Bool) -> JSONValue {
        ["path": .string(file.url.path), "day": .string(file.day.description), "bytes": .int(file.bytes), "weekly": .bool(weekly)]
    }

    /// `StoreFactsDto`.
    public static func storeFacts(folder: String, bytes: Int64?, backups: [JSONValue], encrypted: Bool) -> JSONValue {
        [
            "folder_display": .string(folder),
            "bytes": bytes.map { .int($0) } ?? .null,
            "backups": .array(backups),
            "encrypted_at_rest": .bool(encrypted),
        ]
    }

    /// `ExportDataDto`: where the dump went, how big it is, how many files it lists, and the proof written beside it when a
    /// range was given.
    public static func dataExport(path: String, bytes: Int, files: Int, proof: String?, summary: String) -> JSONValue {
        [
            "path": .string(path),
            "bytes": .int(Int64(bytes)),
            "files": .int(Int64(files)),
            "proof": proof.map { .string($0) } ?? .null,
            "summary": .string(summary),
        ]
    }

    /// `DeleteAllDataDto`: what was removed, relative to the store folder, and where the folder was.
    public static func dataDelete(folder: String, removed: [String], summary: String) -> JSONValue {
        [
            "folder": .string(folder),
            "removed": .array(removed.map { .string($0) }),
            "summary": .string(summary),
        ]
    }

    // MARK: - The day's context

    static func dayContext(
        _ state: DayState, input: TodayInput, weekSealed: [LocalDate], zone: TimeZone
    ) -> JSONValue {
        let context = state.context
        let rhythm = context?.rhythm
        let monday = mondayOf(state.day)
        return [
            "entries": .array((context?.found ?? []).map(entry)),
            "presence_spans": .array((context?.view.presence ?? []).map { presenceSpan($0, day: state.day) }),
            "gen_ai": .object([
                "sessions": .int(Int64(context?.aiSessions ?? 0)),
                "prompts": .null,
                "source": .string("ledger"),
            ]),
            "rhythm": .object([
                "counted_days": .int(Int64(rhythm?.usual?.days ?? 0)),
                "usual_low": rhythm?.usual.map { .int(Int64($0.low)) } ?? .null,
                "usual_high": rhythm?.usual.map { .int(Int64($0.high)) } ?? .null,
                "usual_by_now_low": rhythm?.byNow.map { .int(Int64($0.low)) } ?? .null,
                "usual_by_now_high": rhythm?.byNow.map { .int(Int64($0.high)) } ?? .null,
            ]),
            "findings": .array([]),
            "first_activity": state.startedAt.map { .string(Timestamp.utc($0)) } ?? .null,
            "last_activity": context?.view.day.lastActivity.flatMap { Timestamp.parse($0) }.map { .string(Timestamp.utc($0)) }
                ?? .null,
            // The two counts are the Mac's week card (TodayInput.swift:497-500): "You sealed 3 of 5 workdays". The dates
            // alone cannot say "of how many", and the core already keeps both counts on the context, so they travel with
            // the dates rather than being counted again by whoever draws them.
            "week": .object([
                "sealed": .array(weekSealed.map { .string($0.description) }),
                "week_start": .string(monday.description),
                "sealed_count": .int(Int64(context?.weekSealed ?? 0)),
                "workdays": .int(Int64(context?.weekWorkdays ?? 0)),
            ]),
            "inbox_count": .int(Int64(context?.inbox ?? 0)),
        ]
    }

    // MARK: - Assembly

    /// The same assembly the app makes for the day it shows (`Sources/CadenceLogic/TodayInput.swift:112`), from the one
    /// read the core returns.
    static func todayInput(_ state: DayState, now: Date, zone: TimeZone) -> TodayInput {
        let context = state.context
        return TodayInput(
            day: context?.storyInput(at: now) ?? DayStory.Input(date: state.day),
            zone: zone,
            now: now,
            firstActivity: state.startedAt,
            lastActivity: context?.view.day.lastActivity.flatMap { Timestamp.parse($0) },
            plan: context?.plan ?? [],
            carried: context?.carried ?? [],
            found: context?.found ?? [],
            rhythm: context?.rhythm,
            week: context.map { WeekSeals(sealed: $0.weekSealed, workdays: $0.weekWorkdays) },
            history: context?.history ?? [])
    }

    /// The Mac records on-call as a flag on the day, not as a range. A day that is on call is on call for the whole of
    /// its own boundary-to-boundary span, which is the range the shell draws.
    static func onCall(_ onCall: Bool, on day: LocalDate, in zone: TimeZone) -> JSONValue {
        guard onCall else { return .null }
        guard let start = Timestamp.instant(clockTime: "00:00", on: day, in: zone) else { return .null }
        let end = start.addingTimeInterval(86_400)
        return .object(["from": .string(Timestamp.utc(start)), "to": .string(Timestamp.utc(end))])
    }

    static func mondayOf(_ day: LocalDate) -> LocalDate {
        day.adding(days: -(Weekday.allCases.firstIndex(of: day.weekday) ?? 0))
    }
}
