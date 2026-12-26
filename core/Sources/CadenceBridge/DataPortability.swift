import CadenceCore
import Foundation

/// F-064, the core's half: one file that says what the store holds, and a deletion that empties it.
///
/// The Mac exports a proof (`Sources/cadence/ExportCommands.swift`) and has no delete at all - its Data pane says
/// "uninstalling leaves your data in place" and offers nothing that removes it. This port keeps the proof where the Mac puts
/// it, on the Proof screen, and adds the two things the row asks for beside it: a JSON dump of everything the store holds,
/// and a deletion that puts the app back at first run.
///
/// The refusal matters more than the deletion. "Delete all data" pointed at the wrong folder is the one mistake here that
/// cannot be undone, so a folder that holds somebody else's files and none of ours is refused, and so is a drive root or the
/// user's own home folder.
public enum DataPortability {
    /// The dump's own format string, so a reader can tell what it is looking at.
    public static let format = "cadence.export/1"

    /// The files whose presence marks a folder as this app's own.
    static let appFiles = ["cadence.db", "config.json", "windows.json"]

    public struct Dump: Sendable {
        public let path: String
        public let bytes: Int
        public let files: Int
    }

    /// Writes the dump. `destination` defaults to a dated file in the exports folder.
    public static func dump(home: URL, exports: URL, destination: URL?, now: Date) throws -> Dump {
        let target = destination ?? exports.appendingPathComponent("\(stamp(now)).cadence-export.json")
        var files: [[String: Any]] = []
        var total = 0
        for file in listing(home) {
            let attributes = try? FileManager.default.attributesOfItem(atPath: file.path)
            let size = (attributes?[.size] as? NSNumber)?.intValue ?? 0
            total += size
            files.append(["path": relative(file, to: home), "bytes": size])
        }

        // The config is carried as JSON when it parses, so a person can read their settings rather than a string inside a
        // string. A config that does not parse is carried as it is: an export that refused to run because the store was
        // damaged would be the one time it is most wanted.
        let object: [String: Any] = [
            "format": format,
            "exported_at": ISO8601DateFormatter().string(from: now),
            "store": home.path,
            "file_count": files.count,
            "total_bytes": total,
            "files": files,
            "config": carried(home.appendingPathComponent("config.json")),
            "windows_settings": carried(home.appendingPathComponent("windows.json")),
        ]
        let data = try JSONSerialization.data(withJSONObject: object, options: [.prettyPrinted, .sortedKeys])
        try PrivateFile.save([UInt8](data), to: target)
        return Dump(path: target.path, bytes: data.count, files: files.count)
    }

    /// Empties the folder, and nothing else. Returns what it removed, relative to the home, files first and folders
    /// deepest-first, so the answer says exactly what is gone.
    public static func deleteEverything(home: URL) throws -> [String] {
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: home.path, isDirectory: &isDirectory), isDirectory.boolValue else {
            return []
        }
        guard looksLikeOurs(home) else {
            throw CadenceError.validation(
                "refused: \(home.path) does not look like this app's store, and deleting it would remove somebody else's files")
        }

        var removed: [String] = []
        let manager = FileManager.default
        for file in listing(home) {
            try manager.removeItem(at: file)
            removed.append(relative(file, to: home))
        }

        let folders = (try? manager.subpathsOfDirectory(atPath: home.path)) ?? []
        let deepestFirst = folders
            .map { home.appendingPathComponent($0) }
            .filter { path in
                var directory: ObjCBool = false
                return manager.fileExists(atPath: path.path, isDirectory: &directory) && directory.boolValue
            }
            .sorted { $0.path.count > $1.path.count }
        for folder in deepestFirst {
            try manager.removeItem(at: folder)
            removed.append(relative(folder, to: home) + "/")
        }
        return removed
    }

    /// Whether a folder is safe to empty: it holds one of this app's own files, or it holds nothing at all. A drive root and
    /// the user's home folder are never this app's store, whatever is inside them.
    public static func looksLikeOurs(_ home: URL) -> Bool {
        let path = home.standardizedFileURL.path
        let trimmed = path.hasSuffix("/") ? String(path.dropLast()) : path
        if trimmed.isEmpty { return false }
        if trimmed == "/" { return false }
        // A Windows drive root, "C:\", is the shortest path that ends in a separator after standardising.
        if trimmed.count <= 3, trimmed.hasSuffix(":") || trimmed.hasSuffix(":\\") { return false }
        let userHome = FileManager.default.homeDirectoryForCurrentUser.standardizedFileURL.path
        if trimmed == (userHome.hasSuffix("/") ? String(userHome.dropLast()) : userHome) { return false }

        let files = listing(home)
        if files.isEmpty { return true }
        return files.contains { appFiles.contains($0.lastPathComponent) }
    }

    /// Every file under the folder, in a stable order.
    static func listing(_ home: URL) -> [URL] {
        guard let walk = FileManager.default.enumerator(at: home, includingPropertiesForKeys: [.isRegularFileKey]) else {
            return []
        }
        var files: [URL] = []
        for case let url as URL in walk {
            let values = try? url.resourceValues(forKeys: [.isRegularFileKey])
            if values?.isRegularFile == true { files.append(url) }
        }
        return files.sorted { $0.path < $1.path }
    }

    static func relative(_ url: URL, to home: URL) -> String {
        let base = home.standardizedFileURL.path.hasSuffix("/") ? home.standardizedFileURL.path : home.standardizedFileURL.path + "/"
        let path = url.standardizedFileURL.path
        return path.hasPrefix(base) ? String(path.dropFirst(base.count)) : path
    }

    /// A file's contents as JSON when it parses, and as its own text when it does not. A file that is not there is null.
    static func carried(_ url: URL) -> Any {
        guard let data = FileManager.default.contents(atPath: url.path) else { return NSNull() }
        if let object = try? JSONSerialization.jsonObject(with: data) { return object }
        return String(decoding: data, as: UTF8.self)
    }

    /// The dump's own name: the day and the minute it was written, so two exports never overwrite each other.
    static func stamp(_ now: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        formatter.dateFormat = "yyyy-MM-dd_HHmm"
        return formatter.string(from: now)
    }
}
