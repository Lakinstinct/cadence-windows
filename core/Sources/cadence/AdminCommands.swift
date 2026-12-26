import ArgumentParser
import CadenceCore
import Foundation

struct RebuildCommand: ParsableCommand {
    static let configuration = CommandConfiguration(
        commandName: "rebuild", abstract: "Rebuild every projection from the ledger.")

    @OptionGroup var output: OutputOptions

    func run() throws {
        try output.run { context in
            let store = try context.openStore()
            try store.rebuild()
            func count(_ table: String) throws -> Int64 {
                do {
                    return try store.db.first("SELECT COUNT(*) AS n FROM \(table)")?.int("n") ?? 0
                } catch {
                    throw error.cadenceError
                }
            }
            let events = try store.eventCount()
            let days = try count("days")
            let entries = try count("entries")
            let tasks = try count("plan_tasks")
            let spans = try count("presence_spans")
            return Rendered(
                human: "Rebuilt from \(events) events: \(days) days, \(entries) entries, \(tasks) plan tasks, \(spans) presence spans.",
                json: [
                    "events": .int(events), "days": .int(days), "entries": .int(entries), "plan_tasks": .int(tasks),
                    "presence_spans": .int(spans),
                ])
        }
    }
}

struct DoctorCommand: ParsableCommand {
    static let configuration = CommandConfiguration(commandName: "doctor",
        abstract: "Check the store, the chain, the config, file modes and the Claude Code setup.")

    @OptionGroup var output: OutputOptions

    struct Check {
        enum Status: String { case ok, warn, fail }
        var name: String
        var status: Status
        var detail: String
    }

    /// Every check the doctor runs, in the order it reports them. The command prints them; the bridge answers the shell's
    /// `doctor` call with the same list, so there is one doctor and not two.
    static func report(_ context: CLIContext) -> [Check] {
        var checks: [Check] = []
        do {
            try context.prepareFolders(repair: false)
        } catch {
            checks.append(Check(name: "folders", status: .fail, detail: error.message))
        }
        checks += Self.permissionChecks(context)
        checks.append(Self.fileVaultCheck(context))
        checks += Self.storeChecks(context)
        checks.append(Self.configCheck(context))
        checks += Self.integrationChecks(context)
        if let logon = Self.logonTaskCheck(context) { checks.append(logon) }
        checks += Self.appLogGuidance(context)
        return checks
    }

    /// The same report as the shell's `DoctorDto`: one row per check, its name as the id.
    static func reportJSON() throws -> JSONValue {
        let checks = Self.report(CLIContext.current())
        let rows: [JSONValue] = checks.map { check in
            ["id": .string(check.name), "status": .string(check.status.rawValue), "detail": .string(check.detail)]
        }
        return ["checks": .array(rows)]
    }

    func run() throws {
        let context = CLIContext.current()
        let checks = Self.report(context)

        let failed = checks.contains { $0.status == .fail }
        let human = checks.map { "\($0.status.rawValue.padding(toLength: 4, withPad: " ", startingAt: 0))  \($0.name): \($0.detail)" }
            .joined(separator: "\n")
        let json: JSONValue = [
            "ok": .bool(!failed),
            "checks": .array(
                checks.map { ["name": .string($0.name), "status": .string($0.status.rawValue), "detail": .string($0.detail)] }),
        ]
        do {
            try output.emit(Rendered(human: human, json: json))
        } catch {
            throw fail(error)
        }
        if failed { throw ExitCode(CadenceError.validation("").exitCode) }
    }

    static func mode(_ url: URL) -> Int? { FileSafety.mode(of: url) }

    static func octal(_ mode: Int) -> String {
        let text = String(mode, radix: 8)
        return String(repeating: "0", count: max(0, 4 - text.count)) + text
    }

    static func permissionChecks(_ context: CLIContext) -> [Check] {
        var loose: [String] = []
        var missing: [String] = []
        for folder in context.roots.folders {
            guard let mode = mode(folder) else {
                missing.append(folder.lastPathComponent)
                continue
            }
            #if !os(Windows)
                // Windows folders have no 0700; the ACL check below covers them.
                if mode != 0o700 { loose.append("\(folder.lastPathComponent) is \(octal(mode)), expected 0700") }
            #endif
        }
        var checks: [Check] = []
        if !loose.isEmpty {
            checks.append(Check(name: "folders", status: .fail, detail: loose.joined(separator: "; ")))
        } else if !missing.isEmpty {
            checks.append(Check(name: "folders", status: .fail, detail: "missing: " + missing.joined(separator: ", ")))
        } else {
            #if os(Windows)
                // Windows folders use ACLs, not mode bits: the DACL is read as mode bits (Users is the group digit,
                // Everyone the other digit), so no account names are compared and other Windows languages work.
                var open: [String] = []
                var unknown = 0
                var firstUnknown = ""
                for folder in context.roots.folders {
                    let read = FileSafety.windowsAclMode(of: folder.path)
                    if let mode = read.mode {
                        var who: [String] = []
                        if mode & 0o070 != 0 { who.append("users") }
                        if mode & 0o007 != 0 { who.append("everyone") }
                        if !who.isEmpty { open.append("\(folder.lastPathComponent) is open to \(who.joined(separator: ", "))") }
                    } else {
                        unknown += 1
                        if firstUnknown.isEmpty { firstUnknown = folder.path + " - " + read.failure }
                    }
                }
                if !open.isEmpty {
                    checks.append(Check(name: "folders", status: .warn, detail: open.joined(separator: "; ")))
                } else if unknown > 0 {
                    checks.append(Check(name: "folders", status: .warn, detail: "could not read the access rules of \(unknown) folders (first: \(firstUnknown))"))
                } else {
                    checks.append(Check(name: "folders", status: .ok, detail: "\(context.roots.folders.count) folders: only you, SYSTEM and Administrators can open them"))
                }
            #else
                checks.append(Check(name: "folders", status: .ok, detail: "mode 0700 on \(context.roots.folders.count) folders"))
            #endif
        }
        if let dbMode = mode(context.roots.database), dbMode & 0o077 != 0 {
            checks.append(
                Check(name: "database file", status: .warn, detail: "mode \(octal(dbMode)); run chmod 600 on cadence.db"))
        }
        let sidecars = ["cadence.db-wal", "cadence.db-shm"].compactMap { name -> String? in
            let url = context.roots.home.appendingPathComponent(name)
            guard let found = mode(url), found != 0o600 else { return nil }
            return "\(name) is \(octal(found))"
        }
        if !sidecars.isEmpty {
            checks.append(
                Check(name: "database sidecars", status: .warn, detail: sidecars.joined(separator: "; ") + ", expected 0600"))
        }
        var readable: [String] = []
        for folder in [context.roots.backups, context.roots.exports] {
            let names = (try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []
            for name in names.sorted() {
                var isFolder: ObjCBool = false
                let url = folder.appendingPathComponent(name)
                guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isFolder), !isFolder.boolValue,
                    let found = mode(url), found & 0o077 != 0
                else { continue }
                readable.append("\(folder.lastPathComponent)/\(name) is \(octal(found))")
            }
        }
        if !readable.isEmpty {
            checks.append(
                Check(name: "private files", status: .warn, detail: readable.joined(separator: "; ") + "; run chmod 600 on them"))
        }
        return checks
    }

    /// Whether FileVault is on (docs/SPEC.md section 13.1). Advice: Off and unknown warn, so a Mac without it still exits 0.
    /// Off macOS the line says it does not apply.
    static func fileVaultCheck(_ context: CLIContext) -> Check {
        let result = FileVaultCheck(runner: SystemProcessRunner(), platform: .current, workingDirectory: context.userHome).run()
        return Check(name: result.name, status: result.level == .ok ? .ok : .warn, detail: result.detail)
    }

    static func storeChecks(_ context: CLIContext) -> [Check] {
        let store: SQLiteStore
        do {
            store = try context.openStore()
        } catch {
            return [Check(name: "store", status: .fail, detail: error.message)]
        }
        var checks: [Check] = []
        do {
            let version = try store.schemaVersion()
            let supported = Schema.currentVersion
            checks.append(
                Check(
                    name: "store", status: version == supported ? .ok : .fail,
                    detail: version == supported
                        ? "opens, schema version \(version)" : "schema version \(version), this cadence expects \(supported)"))
        } catch {
            checks.append(Check(name: "store", status: .fail, detail: String(describing: error)))
        }
        do {
            let report = try store.verifyChain()
            if report.ok {
                checks.append(
                    Check(
                        name: "ledger", status: .ok,
                        detail: report.events == 0 ? "empty, nothing to verify" : "chain verified over \(report.events) events"))
            } else {
                let shown = report.problems.prefix(3).joined(separator: "; ")
                let more = report.problems.count > 3 ? " (and \(report.problems.count - 3) more)" : ""
                checks.append(Check(name: "ledger", status: .fail, detail: shown + more))
            }
        } catch {
            checks.append(Check(name: "ledger", status: .fail, detail: error.message))
        }
        return checks
    }

    /// Claude Code hooks, MCP registration and skill, the spool backlog, `cleanupPeriodDays` and the collector agent.
    /// These are advice: they warn and never fail, so a Mac without Claude Code still passes.
    static func integrationChecks(_ context: CLIContext) -> [Check] {
        AgentChecks(
            paths: ClaudeCodePaths(userHome: context.userHome, environment: context.environment), roots: context.roots,
            clock: context.clock,
            environment: context.environment, runner: SystemProcessRunner(), platform: .current, uid: PlatformInfo.userID
        ).run().map { Check(name: $0.name, status: $0.level == .ok ? .ok : .warn, detail: $0.detail) }
    }

    /// The logon task the Windows app registers (`Cadence.Platform/StartupTask.cs`), read-only. Nil off Windows: the Mac
    /// starts from a launch agent the app bundle registers and its report has no line for it, so adding one there would be a
    /// new check rather than this port's.
    static func logonTaskCheck(_ context: CLIContext) -> Check? {
        let result = LogonTaskCheck(
            runner: SystemProcessRunner(), platform: .current, environment: context.environment,
            workingDirectory: context.userHome
        ).run()
        guard let result else { return nil }
        return Check(name: result.name, status: result.level == .ok ? .ok : .warn, detail: result.detail)
    }

    /// Where the app's log is. Static guidance only: this binary never reads it. The app logs timings and error codes, never
    /// a title, a note or any entry text (docs/SPEC.md section 13). A build made under another `BUNDLE_PREFIX` logs under that
    /// name instead, and on Windows the log is the file the app writes in its own logs folder.
    static func appLogGuidance(_ context: CLIContext) -> [Check] {
        #if os(macOS)
            return [
                Check(
                    name: "app log", status: .ok,
                    detail:
                        #"timings and error codes only, never titles or notes. Read it with: log show --predicate 'subsystem == "in.ashwingopalsamy.cadence"' --info --last 1h"#)
            ]
        #elseif os(Windows)
            return [
                Check(
                    name: "app log", status: .ok,
                    detail:
                        "timings and error codes only, never titles or notes. The app writes it to \(context.roots.logs.appendingPathComponent("cadence.log").path)"
                )
            ]
        #else
            return []
        #endif
    }

    static func configCheck(_ context: CLIContext) -> Check {
        let file = ConfigStore.check(context.roots.config)
        guard file.exists else {
            return Check(name: "config", status: .warn, detail: "no config file; defaults are in use (cadence config set creates one)")
        }
        do {
            _ = try ConfigStore.load(from: context.roots.config, fallbackZone: PlatformInfo.systemZoneIdentifier())
        } catch {
            return Check(name: "config", status: .fail, detail: error.message)
        }
        if let problem = file.problem { return Check(name: "config", status: .warn, detail: problem) }
        return Check(name: "config", status: .ok, detail: "valid, mode \(octal(file.mode))")
    }
}
