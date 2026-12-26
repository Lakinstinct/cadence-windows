import CadenceCore
import Foundation
import Testing

/// F-006, the clause that was missing: a store written by a newer binary is refused rather than migrated down.
///
/// The rule is the core's own (`Migrations.checkWritable` throws `schemaTooNew` before any write), and this asserts it where a person would meet it:
/// the command line, with the store's version moved ahead of this binary's. The message has to name both numbers, because "this store is too new"
/// without them leaves somebody guessing which build to open it with.
@Suite struct NewerSchemaTests {
    @Test func aNewerStoreIsRefusedAndSaysWhichVersions() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        try cli.run(["rebuild"])
        let newer = Schema.currentVersion + 1
        let db = try SQLiteDatabase(path: cli.database)
        try db.execute("PRAGMA user_version = \(newer)")

        let refused = try cli.run(["log", "This must not be written"])
        #expect(refused.status == 2, "a newer store should be a validation failure (2), not \(refused.status)")
        let said = refused.stdout + refused.stderr
        #expect(said.contains("\(newer)"), "the refusal does not name the store's version \(newer): \(said)")
        #expect(said.contains("\(Schema.currentVersion)"), "the refusal does not name the version this build knows: \(said)")

        // And it wrote nothing: the version is where the test put it, and no entry was appended.
        #expect(try db.userVersion() == newer)
        let entries = try db.query("SELECT COUNT(*) AS n FROM entries").first?.int("n") ?? 0
        #expect(entries == 0, "the refused write landed anyway: \(entries) entries")
    }
}

/// F-055, one test per exit code. The numbers are the contract's own (CadenceError.exitCode): 0 ok, 1 usage, 2 validation, 3 store busy, 4 not found.
///
/// Each case is the shortest command that produces its code, so a code that changed would fail here rather than in a person's script.
@Suite struct ExitCodeTests {
    @Test func zeroIsASuccessfulCommand() throws {
        let cli = CLIHome()
        defer { cli.remove() }
        #expect(try cli.run(["log", "Fixed the flaky test"]).status == 0)
    }

    @Test func oneIsAUsageError() throws {
        let cli = CLIHome()
        defer { cli.remove() }
        // No text to log: the command line's own parser refuses it before anything opens.
        #expect(try cli.run(["log"]).status == 1)
        #expect(try cli.run(["log", "x", "--bogus"]).status == 1)
    }

    @Test func twoIsAValidationFailure() throws {
        let cli = CLIHome()
        defer { cli.remove() }
        // The home has to exist before a file can be put in it: the first version of this wrote config.json into a folder nothing had made,
        // so the test threw "the file doesn't exist" and never reached the command it was about. One real run creates the store, then the
        // config is broken in the state a person would meet.
        try cli.run(["rebuild"])
        try Data("{ not json".utf8).write(to: cli.configFile)
        #expect(try cli.run(["today"]).status == 2, "a broken config should be a validation failure (2)")
    }

    @Test func threeIsAStoreHeldByAnotherWriter() throws {
        let cli = CLIHome()
        defer { cli.remove() }
        try cli.run(["rebuild"])

        // A second connection holds the write lock. The core opens with a three second busy timeout, so this waits that long and then says busy
        // rather than hanging: the wait is the point of the code, and the code is what this asserts.
        let holder = try SQLiteDatabase(path: cli.database)
        try holder.execute("BEGIN IMMEDIATE")
        defer { try? holder.execute("ROLLBACK") }

        let blocked = try cli.run(["log", "This waits for the lock"])
        #expect(blocked.status == 3, "a held store should be 3, not \(blocked.status): \(blocked.stdout) \(blocked.stderr)")
    }

    @Test func fourIsSomethingThatIsNotThere() throws {
        let cli = CLIHome()
        defer { cli.remove() }
        #expect(try cli.run(["plan", "done", "NOPE"]).status == 4)
        #expect(try cli.run(["inbox", "accept", "NOPE"]).status == 4)
    }
}
