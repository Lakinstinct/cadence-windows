import CadenceCore
import Foundation
import Testing

/// F-058's other direction: a proof the Mac wrote, read and verified by this build.
///
/// The direction that already ran in CI is a proof this core makes, checked by the Mac's own Python verifier. This is the reverse, and it is the one
/// that would catch a reader that only understands its own output: the fixture in `Tests/Vectors/proofs/valid.json` came from the Mac's repository,
/// and the command line here has to accept it and say PASS.
///
/// The tampered fixtures beside it are the negative half, and they matter more than the valid one: a verifier that said PASS to everything would
/// pass the first test too.
@Suite struct ProofDirectionTests {
    /// The vectors folder, found from this file rather than from the working directory, so the test does not depend on where it is run from.
    private func vector(_ name: String) -> String {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()  // CadenceCLITests
            .deletingLastPathComponent()  // Tests
            .appendingPathComponent("Vectors/proofs/\(name)")
            .path
    }

    @Test func aProofTheMacWroteIsAcceptedHere() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        let path = vector("valid.json")
        #expect(FileManager.default.fileExists(atPath: path), "the Mac's own proof fixture is missing at \(path)")

        let verified = try cli.run(["verify", path])
        #expect(verified.status == 0, "the Mac's proof was refused: \(verified.stdout) \(verified.stderr)")
        #expect((verified.stdout + verified.stderr).contains("PASS"), "no PASS line: \(verified.stdout) \(verified.stderr)")
    }

    @Test func aTamperedProofTheMacWroteIsRefusedHere() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        // One tampered fixture, not all twenty-two: the verifier's own suite covers each kind, and this test is about the direction rather than the
        // catalogue. A file whose sentence was edited is the plainest case - the payload no longer matches the digest the chain recorded.
        let path = vector("tampered-sentence.json")
        #expect(FileManager.default.fileExists(atPath: path), "the tampered fixture is missing at \(path)")

        let verified = try cli.run(["verify", path])
        #expect(verified.status == 2, "a tampered proof should be a failure (2), not \(verified.status): \(verified.stdout) \(verified.stderr)")
        #expect((verified.stdout + verified.stderr).contains("FAIL"), "no FAIL line: \(verified.stdout) \(verified.stderr)")
    }
}

/// F-054: every command this build declares is a command it answers.
///
/// The row's gap was that no command-by-command run had been made. Reading the declared names out of the sources and then asking the binary is the
/// comparison that catches the failure worth catching - a command written and never registered, which no picture and no single-command test would
/// notice - and it does not depend on a list kept by hand going stale.
@Suite struct CommandParityTests {
    private func sources() -> URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()  // CadenceCLITests
            .deletingLastPathComponent()  // Tests
            .deletingLastPathComponent()  // core
            .appendingPathComponent("Sources/cadence")
    }

    /// Every `commandName: "..."` in the command line's own sources, which is how the Mac's parity comparison was made too.
    private func declaredNames() throws -> [String] {
        let folder = sources()
        let files = try FileManager.default.contentsOfDirectory(atPath: folder.path).filter { $0.hasSuffix(".swift") }
        var names: Set<String> = []
        for file in files {
            let text = try String(contentsOf: folder.appendingPathComponent(file), encoding: .utf8)
            for line in text.split(whereSeparator: \.isNewline) where line.contains("commandName:") {
                // The first quoted word, which is the name. Taking the last quote on the line instead gave names like
                // `accept", abstract: "Accept a proposed entry.` - the declaration's own words, quoted back at the test - and
                // run 51924940472 at b323338 failed on exactly that rather than on any command going unanswered.
                guard let open = line.firstIndex(of: "\"") else { continue }
                let rest = line[line.index(after: open)...]
                guard let close = rest.firstIndex(of: "\"") else { continue }
                let name = String(rest[..<close])
                // Subcommands carry a bare name ("list", "edit"); the root's own name is the binary and is not listed in help.
                if !name.isEmpty && name != "cadence" { names.insert(name) }
            }
        }
        return names.sorted()
    }

    /// The names under a help text's SUBCOMMANDS section, one level.
    ///
    /// A blank line does not end the section: the first version of this treated one as the end and read the root help as having no commands at
    /// all, which made all 55 declared names look unanswered. What ends it is a non-blank line that is not indented - the next section's header.
    private func subcommands(in help: String) -> [String] {
        var names: [String] = []
        var inside = false
        for line in help.split(whereSeparator: \.isNewline) {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("SUBCOMMANDS") { inside = true; continue }
            guard inside else { continue }
            if trimmed.isEmpty { continue }
            guard line.hasPrefix(" ") else { inside = false; continue }
            if let name = trimmed.split(separator: " ").first.map(String.init), !name.isEmpty, !names.contains(name) {
                names.append(name)
            }
        }
        return names
    }

    @Test func everyDeclaredCommandIsAnswered() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        let names = try declaredNames()
        #expect(names.count >= 40, "only \(names.count) command names were found in the sources, so this test would prove little")

        // The root's help names its subcommands; each of those names then has help of its own. Between them they are every command the binary
        // answers, and a declared name that appears in neither was written and never registered - which is the failure this is for. Running
        // `cadence <name> --help` for every declared name would not work: most of them are subcommands and are not top-level commands at all.
        let root = try cli.run(["--help"])
        #expect(root.status == 0, "the root help does not answer: \(root.stderr)")

        // Both streams: a help request is written by the command line's own entry point, and which stream it lands on is not this test's
        // business. The first version read stdout alone and found no section at all, so every declared name looked unanswered.
        let rootText = root.stdout + root.stderr
        var texts = [rootText]
        let topLevel = subcommands(in: rootText)
        #expect(topLevel.count >= 10, """
            the root help listed \(topLevel.count) commands, which cannot be the whole command line. \
            The help it printed was: \(rootText.prefix(600))
            """)

        for name in topLevel {
            let help = try cli.run([name, "--help"])
            #expect(help.status == 0, "\(name) is listed but does not answer --help: \(help.stderr)")
            texts.append(help.stdout + help.stderr)
        }

        // A name the root help hides is asked directly before it is called unanswered: the Mac hides two commands (demo and dev),
        // and their own help is where their subcommands are named. Asking the name costs one run and keeps the test honest for a
        // command that is hidden rather than missing.
        var everyHelp = texts.joined(separator: "\n")
        var missing: [String] = []
        for name in names where !everyHelp.contains(name) {
            let direct = try cli.run([name, "--help"])
            let said = direct.stdout + direct.stderr
            if direct.status == 0 && !said.isEmpty {
                everyHelp += "\n" + said
            } else {
                missing.append(name)
            }
        }
        #expect(missing.isEmpty, "declared and never answered: \(missing)")
    }
}
