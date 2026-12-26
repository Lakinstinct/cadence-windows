import CadenceCore
import Foundation
import Testing

/// F-097: on a clean machine `cadence doctor` lists every check it claims to make. The row's own words are "Doctor output on a
/// clean machine lists every check", so this asserts the shape of the whole report rather than one line of it: no duplicates,
/// a status the contract has, a detail on every row, the checks the doctor always makes in the order it makes them, and the two
/// lines this port adds on Windows - the logon task and where the app's log is.
@Suite struct DoctorChecksTests {
    private static let always = ["folders", "filevault", "store", "ledger", "config"]

    private func report() throws -> (human: [String], checks: [(name: String, status: String, detail: String)]) {
        let cli = CLIHome()
        defer { cli.remove() }
        let result = try cli.run(["doctor"])
        #expect(result.status == 0, "stderr: \(result.stderr) stdout: \(result.stdout)")
        let json = try cli.json(["doctor"])
        let checks = (json["checks"]?.arrayValue ?? []).map { check in
            (name: check["name"]?.stringValue ?? "", status: check["status"]?.stringValue ?? "", detail: check["detail"]?.stringValue ?? "")
        }
        let human = result.stdout.split(whereSeparator: \.isNewline).map(String.init)
        return (human, checks)
    }

    @Test func everyCheckIsListedOnceWithAStatusAndADetail() throws {
        let (_, checks) = try report()
        #expect(!checks.isEmpty)
        let names = checks.map { $0.name }
        #expect(Set(names).count == names.count, "a check was listed twice: \(names)")
        for check in checks {
            #expect(["ok", "warn", "fail"].contains(check.status), "\(check.name) has status \(check.status)")
            #expect(!check.name.isEmpty)
            #expect(!check.detail.isEmpty, "\(check.name) has no detail")
        }
    }

    @Test func theHumanOutputHasOneLinePerCheckAndEveryLineNamesItsStatus() throws {
        let (human, checks) = try report()
        let lines = human.filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        #expect(lines.count == checks.count, "\(lines.count) lines for \(checks.count) checks")
        for line in lines {
            #expect(["ok", "warn", "fail"].contains { line.hasPrefix($0) }, "a line does not start with its status: \(line)")
        }
    }

    /// The checks every platform makes, in the order the doctor makes them. The integration checks and the platform's own
    /// lines sit between them, so this asserts a subsequence rather than a fixed list.
    @Test func theChecksEveryPlatformMakesAreThereInOrder() throws {
        let (_, checks) = try report()
        let names = checks.map { $0.name }
        var index = 0
        for wanted in Self.always {
            guard let found = names.firstIndex(of: wanted) else {
                Issue.record("\(wanted) is missing from \(names)")
                return
            }
            #expect(found >= index, "\(wanted) came before the check it follows in \(names)")
            index = found
        }
    }

    @Test func windowsAlsoListsTheLogonTaskAndTheAppsLog() throws {
        let (_, checks) = try report()
        let names = checks.map { $0.name }
        #if os(Windows)
            #expect(names.contains("logon task"), "\(names)")
            #expect(names.contains("app log"), "\(names)")
            // The runner has no logon task registered, so the line warns rather than failing the doctor: the switch is the
            // person's to turn on.
            let logon = checks.first { $0.name == "logon task" }
            #expect(logon?.status == "warn")
        #else
            // The Mac registers a launch agent through its app bundle and its report has no such line.
            #expect(!names.contains("logon task"), "\(names)")
        #endif
    }
}
