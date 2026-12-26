import CadenceCore
import Foundation
import Testing

/// F-011, the clause that was missing: the config file and the folders around it are owner-only **on NTFS**, read back from the access rules rather
/// than assumed from the fact that we asked for them.
///
/// The readback is the doctor's own: `FileSafety.windowsAclMode` turns the DACL into mode bits (the Users group is the group digit, Everyone the other
/// digit), so this asserts what a person's account can actually do with the file, without comparing account names and without depending on the
/// language Windows is installed in. Off Windows the mode bits are POSIX's and the file-mode tests cover them, so this suite runs only there.
@Suite struct ConfigAclTests {
    @Test(.enabled(if: isWindowsPlatform)) func theConfigFileIsOwnerOnlyOnDisk() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        try cli.run(["config", "set", "sounds", "full"])
        #expect(FileManager.default.fileExists(atPath: cli.configFile.path), "the config was not written at all")

        let read = FileSafety.windowsAclMode(of: cli.configFile.path)
        let mode = try #require(read.mode, "the access rules could not be read: \(read.failure)")
        // Group and other bits clear: no member of Users and nobody at all, which is what "only you" means on NTFS.
        #expect(mode & 0o077 == 0, "config.json is open to others: mode \(String(mode, radix: 8))")
    }

    @Test(.enabled(if: isWindowsPlatform)) func everyStoreFolderIsOwnerOnlyOnDisk() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        try cli.run(["rebuild"])
        let roots = FileRoots(home: cli.home)
        for folder in roots.folders where FileManager.default.fileExists(atPath: folder.path) {
            let read = FileSafety.windowsAclMode(of: folder.path)
            let mode = try #require(read.mode, "the access rules of \(folder.lastPathComponent) could not be read: \(read.failure)")
            #expect(mode & 0o077 == 0, "\(folder.lastPathComponent) is open to others: mode \(String(mode, radix: 8))")
        }
    }
}

/// F-012: the folders the app creates are the ones the core's own layout names, and no invented ones.
///
/// The row's gap was that no listing had been compared to the Mac's. The Mac's list is `FileRoots.folders`, which the core carries unchanged, so the
/// comparison is against that rather than against a copy written here. This asserts one direction that matters: everything on disk is a folder the
/// layout knows. Which of them exist depends on what has run, so the other direction is not asserted.
@Suite struct FolderLayoutTests {
    @Test func everyFolderOnDiskIsOneTheCoreNames() throws {
        let cli = CLIHome()
        defer { cli.remove() }

        try cli.run(["log", "Fixed the flaky test"])
        try cli.run(["rebuild"])

        let known = Set(FileRoots(home: cli.home).folders.map(\.lastPathComponent))
        let onDisk = try FileManager.default.contentsOfDirectory(atPath: cli.home.path).filter { name in
            var isDirectory: ObjCBool = false
            let path = cli.home.appendingPathComponent(name).path
            return FileManager.default.fileExists(atPath: path, isDirectory: &isDirectory) && isDirectory.boolValue
        }
        #expect(!onDisk.isEmpty, "the store created no folders at all, so this test would prove nothing")
        for name in onDisk {
            #expect(known.contains(name), "\(name) is a folder the core's layout does not name: \(known.sorted())")
        }
        // The ledger itself sits at the root, which is where the layout puts it.
        #expect(FileManager.default.fileExists(atPath: cli.database))
    }
}
