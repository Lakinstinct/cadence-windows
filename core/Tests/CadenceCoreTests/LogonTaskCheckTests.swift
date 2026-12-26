@testable import CadenceCore
import Foundation
import Testing

/// The `logon task` line of `cadence doctor` on Windows (F-097). The Mac has no such line, so the first thing worth asserting
/// is that asking on a Mac produces nothing at all: a check that quietly appeared there would be a change to the Mac's report.
@Suite struct LogonTaskCheckTests {
    private func check(_ platform: HostPlatform, runner: RecordingRunner) -> LogonTaskCheck {
        LogonTaskCheck(
            runner: runner, platform: platform, environment: ["SystemRoot": "C:\\Windows"],
            workingDirectory: URL(fileURLWithPath: NSTemporaryDirectory()))
    }

    @Test func onAPlatformWithoutTheTaskThereIsNoLine() {
        let runner = RecordingRunner()
        #expect(check(.macOS, runner: runner).run() == nil)
        #expect(runner.requests.isEmpty)
    }

    @Test func aRegisteredTaskIsOkAndSaysCadenceStartsAtSignIn() throws {
        let runner = RecordingRunner()
        runner.answer(with: .success(.exited(0, stdout: "TaskName:      \\Cadence\r\nStatus:        Ready\r\n")))
        let line = try #require(check(.windows, runner: runner).run())
        #expect(line.name == "logon task")
        #expect(line.level == .ok)
        #expect(line.detail.contains("Cadence"))
        #expect(line.detail.contains("starts at sign-in"))
    }

    @Test func aMissingTaskWarnsAndSaysWhereTheSwitchIs() throws {
        let runner = RecordingRunner()
        runner.answer(with: .success(.exited(1, stderr: "ERROR: The system cannot find the file specified.\r\n")))
        let line = try #require(check(.windows, runner: runner).run())
        #expect(line.level == .warn)
        #expect(line.detail.contains("no logon task named Cadence"))
        #expect(line.detail.contains("Settings > General"))
    }

    /// The answer that matters: a scheduler that would not answer must not read as "your startup item is gone".
    @Test func aQueryThatCouldNotAskIsUnknownRatherThanMissing() throws {
        let runner = RecordingRunner()
        runner.answer(with: .success(.exited(5, stderr: "ERROR: Access is denied.\r\n")))
        let line = try #require(check(.windows, runner: runner).run())
        #expect(line.level == .warn)
        #expect(line.detail.hasPrefix("unknown,"))
        #expect(!line.detail.contains("no logon task named"))
    }

    @Test func aRunnerThatCouldNotStartSchtasksIsUnknown() throws {
        let runner = RecordingRunner()
        runner.answer(with: .failure(.io("could not run schtasks.exe")))
        let line = try #require(check(.windows, runner: runner).run())
        #expect(line.level == .warn)
        #expect(line.detail == "unknown, schtasks could not be run")
    }

    @Test func aQueryThatDidNotAnswerInTimeIsUnknown() throws {
        let runner = RecordingRunner()
        runner.answer(with: .success(.exited(0, timedOut: true)))
        let line = try #require(check(.windows, runner: runner).run())
        #expect(line.detail == "unknown, schtasks did not answer in time")
    }

    /// The doctor asks, it never changes anything: no `/Create`, no `/Delete`, and the absolute path so a `PATH` entry cannot
    /// stand in for the scheduler's own tool.
    @Test func theQueryOnlyReads() throws {
        let runner = RecordingRunner()
        _ = check(.windows, runner: runner).run()
        let request = try #require(runner.requests.first)
        #expect(request.executable == "C:\\Windows\\System32\\schtasks.exe")
        #expect(request.arguments.contains("/Query"))
        #expect(request.arguments.contains("Cadence"))
        #expect(!request.arguments.contains("/Create"))
        #expect(!request.arguments.contains("/Delete"))
        #expect(!request.arguments.contains("/F"))
    }

    /// The scheduler's own wording decides missing, and only that wording: three spellings of "not there", one of "no answer".
    @Test func theAnswerIsReadFromTheSchedulersWords() {
        #expect(LogonTaskCheck.answer(exit: 1, said: "ERROR: The system cannot find the file specified.") == .missing)
        #expect(LogonTaskCheck.answer(exit: 1, said: "ERROR: The system cannot find the path specified.") == .missing)
        #expect(LogonTaskCheck.answer(exit: 1, said: "ERROR: The task does not exist.") == .missing)
        #expect(LogonTaskCheck.answer(exit: 5, said: "ERROR: Access is denied.") == .unknown("schtasks exited 5"))
    }
}
