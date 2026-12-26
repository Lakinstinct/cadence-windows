import Foundation

/// The `logon task` line of `cadence doctor` on Windows (F-097).
///
/// The Mac starts itself at login through a launch agent the app bundle registers, and its doctor has no line for it. Windows
/// has no such bundle, so the app registers a Task Scheduler task at first launch (`Cadence.Platform/StartupTask.cs`, task
/// name `Cadence`) and the doctor asks Task Scheduler whether it is there. Read-only: it only ever runs `schtasks /Query`.
///
/// A logon task is optional - the app offers the switch in Settings, and a person may say no - so a missing one warns and
/// never fails, the way the Mac's FileVault line does. Off Windows there is no line at all, so the Mac's report stays exactly
/// as it was.
public struct LogonTaskCheck: Sendable {
    public static let name = "logon task"

    /// The name the app registers (`Cadence.Platform/StartupTask.cs`: `TaskName = "Cadence"`).
    public static let task = "Cadence"

    /// Absolute, so a `PATH` entry can never stand in for it.
    public static let executable = "C:\\Windows\\System32\\schtasks.exe"

    /// What the query said, before it becomes a line. Three answers, and the third is the one that matters: a doctor that
    /// read "could not ask" as "not registered" would tell a person their startup item is missing when the truth is that the
    /// doctor could not look.
    public enum Answer: Sendable, Equatable {
        case registered
        case missing
        case unknown(String)
    }

    let runner: any ProcessRunner
    let platform: HostPlatform
    let environment: [String: String]
    let workingDirectory: URL

    public init(
        runner: any ProcessRunner, platform: HostPlatform, environment: [String: String], workingDirectory: URL
    ) {
        self.runner = runner
        self.platform = platform
        self.environment = environment
        self.workingDirectory = workingDirectory
    }

    /// The line, or nil on a platform that has no logon task to check.
    public func run() -> AgentChecks.Result? {
        guard platform == .windows else { return nil }

        var env = ["PATH": PlatformInfo.defaultChildPath]
        if let root = PlatformInfo.environmentValue("SystemRoot", in: environment) { env["SystemRoot"] = root }
        let request = ProcessRequest(
            executable: Self.executable, arguments: ["/Query", "/TN", Self.task, "/FO", "LIST"],
            environment: env, workingDirectory: workingDirectory, timeout: .seconds(10))
        let result: ProcessResult
        do {
            result = try runner.run(request)
        } catch {
            return Self.line(.unknown("schtasks could not be run"))
        }
        if result.timedOut { return Self.line(.unknown("schtasks did not answer in time")) }
        if result.succeeded { return Self.line(.registered) }
        // A non-zero exit is either "no such task" or "this machine would not answer". The scheduler's own words say which,
        // and they arrive on stderr: the missing-task message names the task, anything else (access denied, the service
        // stopped) does not. The words are read to decide and never copied into the report, the same rule the FileVault line
        // follows for fdesetup's stderr.
        let exit: Int32
        switch result.termination {
        case .exited(let code): exit = code
        case .signalled(let signal): exit = -signal
        }
        let said = String(decoding: result.stdout, as: UTF8.self) + " " + String(decoding: result.stderrTail, as: UTF8.self)
        return Self.line(Self.answer(exit: exit, said: said))
    }

    /// What a non-zero query means. Only the scheduler's "cannot find" wording counts as missing; everything else is unknown,
    /// because the alternative is telling somebody their startup item is gone when the doctor simply could not ask.
    static func answer(exit: Int32, said: String) -> Answer {
        let text = said.lowercased()
        if text.contains("cannot find") || text.contains("does not exist") || text.contains("not find the") {
            return .missing
        }
        return .unknown("schtasks exited \(exit)")
    }

    /// The line an answer becomes. A missing task warns and says where the switch is, because a person who turned it off on
    /// purpose should not be told something is wrong.
    static func line(_ answer: Answer) -> AgentChecks.Result {
        switch answer {
        case .registered:
            return AgentChecks.Result(
                name: name, level: .ok, detail: "Task Scheduler has the logon task named \(task), so Cadence starts at sign-in")
        case .missing:
            return AgentChecks.Result(
                name: name, level: .warn,
                detail:
                    "no logon task named \(task); Cadence registers it when the switch in Settings > General is turned on, and until then it starts only when you open it"
            )
        case .unknown(let why):
            return AgentChecks.Result(name: name, level: .warn, detail: "unknown, \(why)")
        }
    }
}
