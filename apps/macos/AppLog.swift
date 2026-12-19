import AppKit
import Foundation

/// Stable uppercase error identifiers shared by the windows, the local log and the crash
/// reporter. Callers may pass any string; only `A-Z`, `0-9` and `_` survive.
enum ErrorCode {
    static let unexpected = "UNEXPECTED"
    static let startupFailed = "STARTUP_FAILED"
    static let audioDeviceLost = "AUDIO_DEVICE_LOST"
    static let audioOutputFailed = "AUDIO_OUTPUT_FAILED"
    static let engineFaulted = "ENGINE_FAULTED"
    static let showLoadFailed = "SHOW_LOAD_FAILED"
    static let showSaveFailed = "SHOW_SAVE_FAILED"
    static let invalidOperation = "INVALID_OPERATION"

    static func normalize(_ value: String?) -> String {
        guard let value else { return unexpected }
        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return unexpected }

        var out = ""
        for scalar in trimmed.uppercased().unicodeScalars {
            if (scalar.value >= 65 && scalar.value <= 90)
                || (scalar.value >= 48 && scalar.value <= 57)
                || scalar.value == 95 {
                out.unicodeScalars.append(scalar)
            }
            if out.count >= 48 { break }
        }
        return out.isEmpty ? unexpected : out
    }
}

/// Small, structured application log under `~/Library/Application Support/fineQ/logs`.
///
/// A line is a UTC timestamp, a level, an allow-listed uppercase code and an optional
/// cue-kind token. It never contains an exception message, file path, show or cue name,
/// URL or user name: `detail` only accepts the fixed cue-kind tokens and the code is
/// reduced to `[A-Z0-9_]`.
///
/// `readExcerpt` returns only lines that still match the exact write format and pass the
/// same allow-lists, so a hand-edited or foreign line cannot leak into the redacted
/// excerpt shown by the error and crash report windows. The newest five daily files are
/// kept for seven days.
enum AppLog {
    private static let maxExcerptLines = 40
    private static let maxExcerptCharacters = 4000
    private static let maxLineLength = 160
    private static let maxDetailLength = 40
    private static let maxFileBytes: UInt64 = 2 * 1024 * 1024
    private static let retainDays: TimeInterval = 7 * 24 * 60 * 60
    private static let maxFiles = 5
    private static let duplicateWindow: TimeInterval = 5

    private static let lock = NSLock()
    private static let fileManager = FileManager.default

    /// The only detail values a caller may attach. They are cue-kind tokens, never names.
    private static let allowedDetails: Set<String> = [
        "audio", "fade", "group", "wait", "control", "network", "midi", "memo", "other",
    ]

    /// The only shape `readExcerpt` accepts. Keep in sync with `write`.
    private static let linePattern = try! NSRegularExpression(
        pattern: #"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z (INFO|WARN|ERROR) [A-Z][A-Z0-9_]{0,47}( [a-z0-9_-]{1,40})?$"#,
        options: []
    )

    private static let timestampFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        formatter.dateFormat = "yyyy-MM-dd'T'HH:mm:ss.SSS'Z'"
        return formatter
    }()

    private static let dayFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        formatter.dateFormat = "yyyy-MM-dd"
        return formatter
    }()

    private static var lastSignature: String?
    private static var lastWrite: TimeInterval = 0

    /// Folder that holds the daily log files. Created on first write.
    static let logsDirectory: URL = {
        let base = FileManager.default.urls(
            for: .applicationSupportDirectory,
            in: .userDomainMask
        ).first ?? FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support", isDirectory: true)
        return base
            .appendingPathComponent("fineQ", isDirectory: true)
            .appendingPathComponent("logs", isDirectory: true)
    }()

    static func info(_ code: String, detail: String? = nil) {
        write("INFO", code, detail)
    }

    static func warn(_ code: String, detail: String? = nil) {
        write("WARN", code, detail)
    }

    static func error(_ code: String, detail: String? = nil) {
        write("ERROR", code, detail)
    }

    /// Appends one structured line. Failures are swallowed: logging must never break the
    /// running app, and a full disk or locked file is not something the operator can fix
    /// from the cue list.
    static func write(_ level: String, _ code: String, _ detail: String? = nil) {
        let normalizedLevel = normalizeLevel(level)
        let normalizedCode = ErrorCode.normalize(code)
        let normalizedDetail = normalizeDetail(detail)
        let now = Date()

        // Collapse a burst of the same event. A device that keeps failing must not fill the
        // log or push the useful lines out of the excerpt.
        let signature = normalizedLevel + "|" + normalizedCode + "|" + normalizedDetail
        lock.lock()
        defer { lock.unlock() }

        let uptime = ProcessInfo.processInfo.systemUptime
        if signature == lastSignature, uptime - lastWrite < duplicateWindow {
            return
        }
        lastSignature = signature
        lastWrite = uptime

        do {
            try fileManager.createDirectory(
                at: logsDirectory,
                withIntermediateDirectories: true,
                attributes: [.posixPermissions: 0o700]
            )

            let url = logsDirectory.appendingPathComponent(
                "app-" + dayFormatter.string(from: now) + ".log",
                isDirectory: false
            )
            if let size = try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize,
               UInt64(size) > maxFileBytes {
                return
            }

            if !fileManager.fileExists(atPath: url.path) {
                fileManager.createFile(
                    atPath: url.path,
                    contents: nil,
                    attributes: [.posixPermissions: 0o600]
                )
            }

            var line = timestampFormatter.string(from: now)
                + " " + normalizedLevel
                + " " + normalizedCode
            if !normalizedDetail.isEmpty {
                line += " " + normalizedDetail
            }
            line += "\n"

            let handle = try FileHandle(forWritingTo: url)
            defer { try? handle.close() }
            try handle.seekToEnd()
            try handle.write(contentsOf: Data(line.utf8))
            try? fileManager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)

            pruneLocked(now: now)
        } catch {
            // Logging is best-effort. Nothing here is allowed to surface to the operator.
        }
    }

    /// The most recent redacted log lines, oldest first, or a plain message when the log is
    /// empty. Reads only the tail of the newest files so opening an alert stays fast even as
    /// logs approach `maxFileBytes`. Only lines matching the structured write format survive.
    static func readExcerpt(maxLines: Int = 30) -> String {
        let limit = min(max(maxLines, 1), maxExcerptLines)
        let tailBudget: UInt64 = 64 * 1024

        lock.lock()
        defer { lock.unlock() }

        guard fileManager.fileExists(atPath: logsDirectory.path) else {
            return "No recent log entries."
        }

        let files = (try? fileManager.contentsOfDirectory(
            at: logsDirectory,
            includingPropertiesForKeys: [.isRegularFileKey],
            options: [.skipsHiddenFiles, .skipsSubdirectoryDescendants]
        )) ?? []

        let ordered = files
            .filter { $0.lastPathComponent.hasPrefix("app-") && $0.pathExtension == "log" }
            .sorted { $0.lastPathComponent > $1.lastPathComponent }
            .prefix(3)

        var collected = collectRecentLines(from: ordered, limit: limit, tailBudget: tailBudget)
        guard !collected.isEmpty else {
            return "No recent log entries."
        }

        collected.reverse()
        return collected.joined(separator: "\n")
    }

    private static func collectRecentLines(
        from urls: ArraySlice<URL>,
        limit: Int,
        tailBudget: UInt64
    ) -> [String] {
        var collected: [String] = []
        collected.reserveCapacity(limit)
        var totalChars = 0

        for url in urls {
            guard let text = readTail(of: url, maxBytes: tailBudget) else { continue }
            for rawLine in text.split(separator: "\n", omittingEmptySubsequences: false).reversed() {
                var line = String(rawLine)
                if line.hasSuffix("\r") { line.removeLast() }
                guard !line.isEmpty, isValidLine(line) else { continue }

                let added = line.count + (collected.isEmpty ? 0 : 1)
                if !collected.isEmpty, totalChars + added > maxExcerptCharacters {
                    return collected
                }
                collected.append(line)
                totalChars += added
                if collected.count >= limit {
                    return collected
                }
            }
        }
        return collected
    }

    private static func readTail(of url: URL, maxBytes: UInt64) -> String? {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? handle.close() }
        guard let fileSize = try? handle.seekToEnd() else { return nil }
        let startOffset = fileSize > maxBytes ? fileSize - maxBytes : 0
        do {
            try handle.seek(toOffset: startOffset)
            var data = try handle.readToEnd() ?? Data()
            // Drop the first partial line when seeking into the middle of a file.
            if startOffset > 0, let newline = data.firstIndex(of: 0x0A) {
                data = data.suffix(from: data.index(after: newline))
            }
            return String(data: data, encoding: .utf8)
        } catch {
            return nil
        }
    }

    /// Opens the logs folder in Finder. Returns false when Finder cannot show it; callers
    /// show a short message rather than throwing from a button click.
    @discardableResult
    static func revealInFinder() -> Bool {
        do {
            try fileManager.createDirectory(
                at: logsDirectory,
                withIntermediateDirectories: true,
                attributes: [.posixPermissions: 0o700]
            )
            NSWorkspace.shared.selectFile(nil, inFileViewerRootedAtPath: logsDirectory.path)
            return true
        } catch {
            return false
        }
    }

    private static func normalizeLevel(_ level: String) -> String {
        switch level {
        case "ERROR": return "ERROR"
        case "WARN": return "WARN"
        default: return "INFO"
        }
    }

    /// A detail is a token, never prose. Only the fixed cue-kind tokens are accepted, so a
    /// caller cannot pass a path, show name, cue name, URL or user name into the log.
    private static func normalizeDetail(_ detail: String?) -> String {
        guard let detail else { return "" }
        let token = detail.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !token.isEmpty, token.count <= maxDetailLength else { return "" }
        guard allowedDetails.contains(token) else { return "" }
        return token
    }

    /// Accepts a line only when it still looks exactly like one this process writes. This
    /// runs on every line read, including lines from an older build.
    private static func isValidLine(_ line: String) -> Bool {
        guard line.count <= maxLineLength else { return false }
        let range = NSRange(line.startIndex..<line.endIndex, in: line)
        guard linePattern.firstMatch(in: line, options: [], range: range) != nil else {
            return false
        }

        let parts = line.split(separator: " ", omittingEmptySubsequences: true)
        guard parts.count == 3 || parts.count == 4 else { return false }
        if parts.count == 4 {
            let detail = String(parts[3])
            guard detail.count <= maxDetailLength, allowedDetails.contains(detail) else {
                return false
            }
        }
        return true
    }

    private static func pruneLocked(now: Date) {
        let files = (try? fileManager.contentsOfDirectory(
            at: logsDirectory,
            includingPropertiesForKeys: [.contentModificationDateKey],
            options: [.skipsHiddenFiles, .skipsSubdirectoryDescendants]
        )) ?? []

        let ordered = files
            .filter { $0.lastPathComponent.hasPrefix("app-") && $0.pathExtension == "log" }
            .sorted { $0.lastPathComponent > $1.lastPathComponent }

        for (index, url) in ordered.enumerated() {
            let modified = (try? url.resourceValues(forKeys: [.contentModificationDateKey])
                .contentModificationDate) ?? now
            if index >= maxFiles || now.timeIntervalSince(modified) > retainDays {
                try? fileManager.removeItem(at: url)
            }
        }
    }
}
