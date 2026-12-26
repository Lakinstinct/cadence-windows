import CadenceCore
import Foundation
import Testing

/// F-004, and the half of F-001 that a rebuild can show: a rebuild has to reproduce every projection table exactly, and it must not touch the
/// ledger it replays.
///
/// What this proves and what it cannot: this is the same store rebuilt on the same machine, so it proves the rebuild is deterministic and that it
/// reproduces the tables the ordinary write path built - a drift here means the projections and the events disagree, which is the failure the row
/// exists for. It is not the cross-platform diff the row also names: that needs a store built by the Mac's own binary, and the Mac's reference
/// repository now answers 404, so no such store can be made from here. The row says so rather than letting this test stand in for it.
@Suite struct RebuildDiffTests {
    /// Every row of a table, as one sorted block of text. Sorted because a rebuild may visit rows in another order and still reproduce them
    /// exactly: what must match is the set of rows and their values, not the order SQLite happens to return them in.
    private func dump(_ db: SQLiteDatabase, _ table: String) throws -> String {
        let rows = try db.query("SELECT * FROM \(table)")
        return
            rows
            .map { row in
                row.columns.enumerated().map { "\($0.element)=\(row.values[$0.offset])" }.joined(separator: "|")
            }
            .sorted()
            .joined(separator: "\n")
    }

    /// Every table except the ledger and the meta row that records the projection's own state: those two are compared on their own.
    private func tables(_ db: SQLiteDatabase) throws -> [String] {
        try db.query("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT IN ('events', 'meta') ORDER BY name")
            .compactMap { $0.text("name") }
    }

    @Test func aRebuildReproducesEveryProjectionTableExactly() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        try cli.run(["log", "Fixed the flaky test", "--duration", "25"])
        try cli.run(["log", "Reviewed the retry budget doc"])
        try cli.run(["plan", "add", "Write the RFC", "--estimate", "30"])
        try cli.run(["plan", "add", "Read the incident report"])
        let yesterday = try cli.today().adding(days: -1).description
        try cli.run(["day", "start", "--date", yesterday, "--at", "09:00"])

        let db = try SQLiteDatabase(path: cli.database)
        let names = try tables(db)
        #expect(names.contains("entries"), "the store has no entries table: \(names)")
        #expect(names.contains("plan_tasks"), "the store has no plan_tasks table: \(names)")

        var before: [String: String] = [:]
        for name in names { before[name] = try dump(db, name) }
        let ledgerBefore = try dump(db, "events")
        #expect(!ledgerBefore.isEmpty, "nothing was logged, so this test would prove nothing")

        let rebuilt = try cli.json(["rebuild"])
        #expect((rebuilt["events"]?.intValue ?? 0) >= 5, "the rebuild replayed \(String(describing: rebuilt["events"])) events")

        for name in names {
            #expect(try dump(db, name) == before[name], "the rebuild changed \(name)")
        }
        // Append-only: replaying the ledger must not rewrite it.
        #expect(try dump(db, "events") == ledgerBefore, "the rebuild changed the ledger itself")
    }

    /// A rebuild twice in a row is the same store, which is what makes the diff above meaningful rather than a coincidence of one run.
    @Test func twoRebuildsInARowLeaveTheSameTables() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        try cli.run(["log", "Fixed the flaky test"])
        try cli.run(["plan", "add", "Write the RFC"])
        try cli.run(["rebuild"])

        let db = try SQLiteDatabase(path: cli.database)
        var after: [String: String] = [:]
        let names = try tables(db)
        for name in names { after[name] = try dump(db, name) }

        try cli.run(["rebuild"])
        for name in names {
            #expect(try dump(db, name) == after[name], "a second rebuild changed \(name)")
        }
    }
}
