import AppKit
import CryptoKit
import Foundation
import Security

// MARK: - Protocol model

/// One row of the stack array in a report payload. The server accepts at most 40.
struct ReportStackFrame: Codable, Equatable {
    let module: String
    let symbol: String
    let file: String
    let line: Int
    let in_app: Bool
}

/// The exact report body described by `services/fineq-reports/PROTOCOL.md`.
///
/// `Codable` synthesis keeps the key set strict: the local file *is* the uploaded body, so
/// adding a field here adds it to both. Never add free text, paths, cue names or URLs.
struct ReportPayload: Codable, Equatable {
    let schema_version: Int
    let report_id: String
    let occurred_at: String
    let kind: String
    let app_version: String
    let app_build: String
    let os_name: String
    let os_version: String
    let arch: String
    let locale: String
    let cue_kind: String
    let error_code: String
    let stack: [ReportStackFrame]
    let uptime_s: Int
    let session_id: String
    let consent_version: Int

    func replacingStack(_ stack: [ReportStackFrame]) -> ReportPayload {
        ReportPayload(
            schema_version: schema_version,
            report_id: report_id,
            occurred_at: occurred_at,
            kind: kind,
            app_version: app_version,
            app_build: app_build,
            os_name: os_name,
            os_version: os_version,
            arch: arch,
            locale: locale,
            cue_kind: cue_kind,
            error_code: error_code,
            stack: stack,
            uptime_s: uptime_s,
            session_id: session_id,
            consent_version: consent_version
        )
    }
}

struct ReportPreview: Identifiable {
    let id: String
    let occurredAt: String
    let kind: String
    let errorCode: String
    let json: String
}

/// Per-process values used to stamp reports.
enum ReportLaunch {
    static let sessionID = UUID().uuidString.lowercased()
    static let startedAt = Date()
    private static let systemUptimeAtStart = ProcessInfo.processInfo.systemUptime

    static var uptimeSeconds: Int {
        max(0, Int(ProcessInfo.processInfo.systemUptime - systemUptimeAtStart))
    }

    static var appVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.1.0"
    }

    static var appBuild: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "1"
    }

    static var osVersion: String {
        let version = ProcessInfo.processInfo.operatingSystemVersion
        if version.patchVersion > 0 {
            return "\(version.majorVersion).\(version.minorVersion).\(version.patchVersion)"
        }
        return "\(version.majorVersion).\(version.minorVersion)"
    }

    static var architecture: String {
        #if arch(arm64)
        return "arm64"
        #else
        return "x86_64"
        #endif
    }

    static var locale: String {
        let language = Locale.current.language.languageCode?.identifier
            ?? Locale.current.identifier.split(separator: "_").first.map(String.init)
            ?? "en"
        let region = Locale.current.region?.identifier ?? "US"
        return ReportSanitizer.token("\(language)-\(region)", limit: 16).lowercased()
    }
}

// MARK: - Redaction and schema hygiene

enum ReportSanitizer {
    static let cueKinds: Set<String> = [
        "audio", "fade", "group", "wait", "control", "network", "midi", "memo", "other",
    ]

    static func token(_ value: String, limit: Int) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "._-")
        var out = ""
        for scalar in value.unicodeScalars where allowed.contains(scalar) {
            out.unicodeScalars.append(scalar)
            if out.count >= limit { break }
        }
        return out
    }

    static func symbol(_ value: String, limit: Int = 200) -> String {
        // Call-stack strings can carry source or binary paths. Cut at the first path
        // boundary so neither the separator nor the username after it survives.
        var head = value
        if let slash = head.firstIndex(where: { $0 == "/" || $0 == "\\" }) {
            head = String(head[..<slash])
        }
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "_$.<>:+-")
        var out = ""
        for scalar in head.unicodeScalars where allowed.contains(scalar) {
            out.unicodeScalars.append(scalar)
            if out.count >= limit { break }
        }
        return out
    }

    static func errorCode(_ value: String) -> String {
        ErrorCode.normalize(value)
    }

    static func cueKind(_ value: String?) -> String {
        let normalized = (value ?? "other").lowercased()
        return cueKinds.contains(normalized) ? normalized : "other"
    }
}

enum ReportStackParser {
    static let maxFrames = 40

    static func frames(from lines: [String], limit: Int = maxFrames) -> [ReportStackFrame] {
        guard limit > 0 else { return [] }
        return lines.prefix(limit).map(frame(from:))
    }

    static func frame(from line: String) -> ReportStackFrame {
        let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
        let tokens = trimmed.split(whereSeparator: \.isWhitespace).map(String.init)
        var module = "FineQ"
        var symbol = trimmed

        if let address = tokens.firstIndex(where: { $0.hasPrefix("0x") }) {
            if address >= 1 { module = tokens[address - 1] }
            if address + 1 < tokens.count {
                symbol = tokens[(address + 1)...].joined(separator: " ")
            }
        }
        // Swift prints a trailing " + 123"; the byte offset is not a symbol.
        if let offset = symbol.range(of: " + ", options: .backwards) {
            symbol = String(symbol[..<offset.lowerBound])
        }

        let cleanModule = ReportSanitizer.token(module, limit: 64)
        let cleanSymbol = ReportSanitizer.symbol(symbol)
        return ReportStackFrame(
            module: cleanModule.isEmpty ? "FineQ" : cleanModule,
            symbol: cleanSymbol.isEmpty ? "unknown" : cleanSymbol,
            file: "",
            line: 0,
            in_app: (cleanModule.isEmpty ? module : cleanModule).lowercased().contains("fineq")
        )
    }
}

// MARK: - Local storage

struct HeartbeatRecord: Codable {
    var session_id: String
    var started_at: Double
    var last_seen: Double
    var clean_exit: Bool
    var crash_captured: Bool
}

struct StoredReport {
    let url: URL
    let payload: ReportPayload
    let data: Data
}

/// Files live in `~/Library/Application Support/fineQ/crashes`.
///
/// The store never performs network I/O, so an uncaught exception can always leave a file
/// behind regardless of consent state. All payloads are built by `ReportFactory`, which is
/// the only place allowed to add fields.
// Immutable directory path; mutable state and disk access are guarded by `lock`.
final class ReportStore: @unchecked Sendable {
    static let shared = ReportStore()

    static let reportsDirectoryName = "crashes"
    private static let heartbeatName = "heartbeat.json"
    private static let reportPrefix = "report-"
    private static let maxReports = 50
    private static let maxReportBytes = 24 * 1024
    private static let maxAge: TimeInterval = 7 * 24 * 60 * 60

    let directory: URL
    private let lock = NSRecursiveLock()
    private let fileManager = FileManager.default

    init(directory: URL = ReportStore.defaultDirectory()) {
        self.directory = directory
        lock.lock()
        defer { lock.unlock() }
        try? fileManager.createDirectory(
            at: directory,
            withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o700]
        )
        try? fileManager.setAttributes([.posixPermissions: 0o700], ofItemAtPath: directory.path)
    }

    static func defaultDirectory() -> URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser
                .appendingPathComponent("Library/Application Support", isDirectory: true)
        return base
            .appendingPathComponent("fineQ", isDirectory: true)
            .appendingPathComponent(reportsDirectoryName, isDirectory: true)
    }

    var directoryPath: String { directory.path }

    // MARK: Heartbeat

    /// Records this launch and returns the previous heartbeat, if the prior run did not quit
    /// cleanly and did not already capture an exception.
    func beginSession(sessionID: String) -> HeartbeatRecord? {
        lock.lock()
        defer { lock.unlock() }
        let previous = readHeartbeatLocked()
        let now = Date().timeIntervalSince1970
        writeHeartbeatLocked(HeartbeatRecord(
            session_id: sessionID,
            started_at: now,
            last_seen: now,
            clean_exit: false,
            crash_captured: false
        ))
        return previous
    }

    func touchHeartbeat() {
        lock.lock()
        defer { lock.unlock() }
        guard var record = readHeartbeatLocked(), !record.clean_exit else { return }
        record.last_seen = Date().timeIntervalSince1970
        writeHeartbeatLocked(record)
    }

    func markHeartbeatClean() {
        lock.lock()
        defer { lock.unlock() }
        guard var record = readHeartbeatLocked() else { return }
        record.clean_exit = true
        record.last_seen = Date().timeIntervalSince1970
        writeHeartbeatLocked(record)
    }

    func markHeartbeatCrashCaptured() {
        lock.lock()
        defer { lock.unlock() }
        guard var record = readHeartbeatLocked() else { return }
        record.crash_captured = true
        record.last_seen = Date().timeIntervalSince1970
        writeHeartbeatLocked(record)
    }

    // MARK: Reports

    @discardableResult
    func enqueue(_ payload: ReportPayload) -> Bool {
        lock.lock()
        defer { lock.unlock() }

        var encoded = encode(payload)
        if encoded.count > Self.maxReportBytes {
            encoded = encode(payload.replacingStack(Array(payload.stack.prefix(10))))
        }
        if encoded.count > Self.maxReportBytes {
            encoded = encode(payload.replacingStack([]))
        }
        guard encoded.count <= Self.maxReportBytes else { return false }

        let url = directory.appendingPathComponent(
            "\(Self.reportPrefix)\(payload.report_id).json",
            isDirectory: false
        )
        do {
            try encoded.write(to: url, options: [.atomic])
            try? fileManager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        } catch {
            return false
        }
        enforceLimitsLocked()
        pruneLocked()
        return true
    }

    func pendingReports() -> [StoredReport] {
        lock.lock()
        defer { lock.unlock() }
        pruneLocked()
        let urls = reportURLsLocked()
        var reports: [StoredReport] = []
        for url in urls {
            guard let data = try? Data(contentsOf: url),
                  let payload = try? decoder.decode(ReportPayload.self, from: data)
            else {
                try? fileManager.removeItem(at: url)
                continue
            }
            guard !isStale(payload) else {
                try? fileManager.removeItem(at: url)
                continue
            }
            reports.append(StoredReport(url: url, payload: payload, data: data))
        }
        return reports.sorted { $0.payload.occurred_at < $1.payload.occurred_at }
    }

    func countReports() -> Int {
        lock.lock()
        defer { lock.unlock() }
        pruneLocked()
        return reportURLsLocked().count
    }

    func remove(_ report: StoredReport) {
        lock.lock()
        defer { lock.unlock() }
        try? fileManager.removeItem(at: report.url)
    }

    func removeAllReports() {
        lock.lock()
        defer { lock.unlock() }
        for url in reportURLsLocked() {
            try? fileManager.removeItem(at: url)
        }
    }

    func previews() -> [ReportPreview] {
        pendingReports().compactMap { report in
            let object = try? JSONSerialization.jsonObject(with: report.data)
            let pretty: Data?
            if let object {
                pretty = try? JSONSerialization.data(
                    withJSONObject: object,
                    options: [.prettyPrinted, .sortedKeys]
                )
            } else {
                pretty = nil
            }
            guard let pretty else { return nil }
            return ReportPreview(
                id: report.payload.report_id,
                occurredAt: report.payload.occurred_at,
                kind: report.payload.kind,
                errorCode: report.payload.error_code,
                json: String(decoding: pretty, as: UTF8.self)
            )
        }
    }

    // MARK: Crash capture

    /// Called from `NSSetUncaughtExceptionHandler`. Must stay non-throwing and dependency-free.
    func captureException(_ exception: NSException?) {
        guard let exception else { return }
        let previous = currentHeartbeat()
        let sessionID = previous?.session_id ?? ReportLaunch.sessionID
        let uptime: Int
        if let previous {
            uptime = max(0, Int(previous.last_seen - previous.started_at))
        } else {
            uptime = ReportLaunch.uptimeSeconds
        }
        let lines = exception.callStackSymbols.isEmpty
            ? Thread.callStackSymbols
            : exception.callStackSymbols
        let payload = ReportFactory.payload(
            kind: "crash",
            errorCode: "UNEXPECTED_EXCEPTION",
            cueKind: "other",
            stack: ReportStackParser.frames(from: Array(lines.prefix(ReportStackParser.maxFrames))),
            occurredAt: Date(),
            sessionID: sessionID,
            uptime: uptime
        )
        if enqueue(payload) {
            markHeartbeatCrashCaptured()
        }
    }

    private func currentHeartbeat() -> HeartbeatRecord? {
        lock.lock()
        defer { lock.unlock() }
        return readHeartbeatLocked()
    }

    // MARK: Files

    private var decoder: JSONDecoder {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .useDefaultKeys
        return decoder
    }

    private func encode(_ payload: ReportPayload) -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return (try? encoder.encode(payload)) ?? Data()
    }

    private var heartbeatURL: URL {
        directory.appendingPathComponent(Self.heartbeatName, isDirectory: false)
    }

    private func readHeartbeatLocked() -> HeartbeatRecord? {
        guard let data = try? Data(contentsOf: heartbeatURL) else { return nil }
        return try? JSONDecoder().decode(HeartbeatRecord.self, from: data)
    }

    private func writeHeartbeatLocked(_ record: HeartbeatRecord) {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        guard let data = try? encoder.encode(record) else { return }
        do {
            try data.write(to: heartbeatURL, options: [.atomic])
            try? fileManager.setAttributes([.posixPermissions: 0o600], ofItemAtPath: heartbeatURL.path)
        } catch {
            // A missing heartbeat only means an unexpected termination cannot be detected.
        }
    }

    private func reportURLsLocked() -> [URL] {
        let contents = (try? fileManager.contentsOfDirectory(
            at: directory,
            includingPropertiesForKeys: [.contentModificationDateKey],
            options: [.skipsHiddenFiles, .skipsSubdirectoryDescendants]
        )) ?? []
        return contents.filter {
            $0.lastPathComponent.hasPrefix(Self.reportPrefix) && $0.pathExtension == "json"
        }
    }

    private func isStale(_ payload: ReportPayload) -> Bool {
        guard let date = ReportFactory.date(from: payload.occurred_at) else { return true }
        return Date().timeIntervalSince(date) > Self.maxAge
    }

    private func enforceLimitsLocked() {
        let urls = reportURLsLocked().sorted { lhs, rhs in
            modificationDate(lhs) < modificationDate(rhs)
        }
        guard urls.count > Self.maxReports else { return }
        for url in urls.prefix(urls.count - Self.maxReports) {
            try? fileManager.removeItem(at: url)
        }
    }

    private func pruneLocked() {
        for url in reportURLsLocked() {
            guard let data = try? Data(contentsOf: url),
                  let payload = try? decoder.decode(ReportPayload.self, from: data)
            else {
                try? fileManager.removeItem(at: url)
                continue
            }
            if isStale(payload) {
                try? fileManager.removeItem(at: url)
            }
        }
    }

    private func modificationDate(_ url: URL) -> Date {
        (try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate)
            ?? .distantPast
    }
}

// MARK: - Payload factory

enum ReportFactory {
    private static let rfc3339: ISO8601DateFormatter = {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime]
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        return formatter
    }()

    static func date(from string: String) -> Date? {
        rfc3339.date(from: string)
    }

    static func payload(
        kind: String,
        errorCode: String,
        cueKind: String?,
        stack: [ReportStackFrame],
        occurredAt: Date = Date(),
        sessionID: String = ReportLaunch.sessionID,
        uptime: Int = ReportLaunch.uptimeSeconds
    ) -> ReportPayload {
        ReportPayload(
            schema_version: 1,
            report_id: UUID().uuidString.lowercased(),
            occurred_at: rfc3339.string(from: occurredAt),
            kind: kind,
            app_version: ReportSanitizer.token(ReportLaunch.appVersion, limit: 32),
            app_build: ReportSanitizer.token(ReportLaunch.appBuild, limit: 32),
            os_name: "macos",
            os_version: ReportSanitizer.token(ReportLaunch.osVersion, limit: 24),
            arch: ReportLaunch.architecture,
            locale: ReportLaunch.locale,
            cue_kind: ReportSanitizer.cueKind(cueKind),
            error_code: ReportSanitizer.errorCode(errorCode),
            stack: Array(stack.prefix(ReportStackParser.maxFrames)),
            uptime_s: max(0, uptime),
            session_id: sessionID,
            consent_version: 1
        )
    }
}

// MARK: - Keychain helpers

private enum ReportKeychain {
    static let service = "app.fineq.reports"
    static let softwareKeyAccount = "software-device-key"

    static func data(account: String) -> Data? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var item: CFTypeRef?
        guard SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess else { return nil }
        return item as? Data
    }

    static func setData(_ data: Data, account: String) -> Bool {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
        SecItemDelete(query as CFDictionary)
        var add = query
        add[kSecValueData as String] = data
        return SecItemAdd(add as CFDictionary, nil) == errSecSuccess
    }

    static func delete(account: String) {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
        SecItemDelete(query as CFDictionary)
    }
}

// MARK: - Secure Enclave

private enum ReportSecureEnclave {
    static let applicationTag = Data("app.fineq.reports.device-key".utf8)

    static func load() -> SecKey? {
        let base: [String: Any] = [
            kSecClass as String: kSecClassKey,
            kSecAttrKeyType as String: kSecAttrKeyTypeECSECPrimeRandom,
            kSecAttrApplicationTag as String: applicationTag,
            kSecAttrKeyClass as String: kSecAttrKeyClassPrivate,
            kSecReturnRef as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        for dataProtection in [true, false] {
            var query = base
            if dataProtection {
                query[kSecUseDataProtectionKeychain as String] = true
            }
            var item: CFTypeRef?
            if SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess,
               let key = item {
                return (key as! SecKey)
            }
        }
        return nil
    }

    static func create() -> SecKey? {
        var accessError: Unmanaged<CFError>?
        guard let access = SecAccessControlCreateWithFlags(
            nil,
            kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
            .privateKeyUsage,
            &accessError
        ) else {
            return nil
        }

        let privateAttributes: [String: Any] = [
            kSecAttrIsPermanent as String: true,
            kSecAttrApplicationTag as String: applicationTag,
            kSecAttrAccessControl as String: access,
        ]
        let attributes: [String: Any] = [
            kSecAttrKeyType as String: kSecAttrKeyTypeECSECPrimeRandom,
            kSecAttrKeySizeInBits as String: 256,
            kSecAttrTokenID as String: kSecAttrTokenIDSecureEnclave,
            kSecUseDataProtectionKeychain as String: true,
            kSecPrivateKeyAttrs as String: privateAttributes,
        ]

        var error: Unmanaged<CFError>?
        guard let key = SecKeyCreateRandomKey(attributes as CFDictionary, &error) else {
            return nil
        }
        return key
    }

    static func delete() {
        for dataProtection in [true, false] {
            var query: [String: Any] = [
                kSecClass as String: kSecClassKey,
                kSecAttrKeyType as String: kSecAttrKeyTypeECSECPrimeRandom,
                kSecAttrApplicationTag as String: applicationTag,
            ]
            if dataProtection {
                query[kSecUseDataProtectionKeychain as String] = true
            }
            SecItemDelete(query as CFDictionary)
        }
    }
}

// MARK: - Device signing key

enum ReportIdentityError: LocalizedError {
    case keyUnavailable
    case keychainWriteFailed
    case invalidSignature
    case invalidServerResponse(String)
    case transport(String)
    case http(Int)

    var errorDescription: String? {
        switch self {
        case .keyUnavailable:
            return "The report signing key is unavailable."
        case .keychainWriteFailed:
            return "The report signing key could not be saved to the Keychain."
        case .invalidSignature:
            return "The report signature could not be produced."
        case .invalidServerResponse(let detail):
            return "The reporting server returned an unexpected response (\(detail))."
        case .transport(let detail):
            return "The reporting server could not be reached: \(detail)"
        case .http(let status):
            return "The reporting server rejected the request (HTTP \(status))."
        }
    }
}

/// A P-256 signing key backed by the Secure Enclave when it is available, otherwise by a
/// CryptoKit key whose raw bytes live in the login Keychain. Private bytes never touch
/// UserDefaults or the report directory.
final class ReportSigningKey {
    private enum Storage {
        case secureEnclave(SecKey)
        case software(P256.Signing.PrivateKey)
    }

    private let storage: Storage

    private init(storage: Storage) {
        self.storage = storage
    }

    static func secureEnclave(_ key: SecKey) -> ReportSigningKey {
        ReportSigningKey(storage: .secureEnclave(key))
    }

    static func software(_ key: P256.Signing.PrivateKey) -> ReportSigningKey {
        ReportSigningKey(storage: .software(key))
    }

    var publicKeyBase64URL: String? {
        switch storage {
        case .secureEnclave(let key):
            guard let publicKey = SecKeyCopyPublicKey(key) else { return nil }
            var error: Unmanaged<CFError>?
            guard let data = SecKeyCopyExternalRepresentation(publicKey, &error) as Data? else {
                return nil
            }
            return data.base64URLEncodedString
        case .software(let key):
            return key.publicKey.x963Representation.base64URLEncodedString
        }
    }

    /// SHA-256 is applied by both signers, and the result is converted to raw `r || s`.
    func sign(_ message: Data) throws -> Data {
        switch storage {
        case .secureEnclave(let key):
            let algorithm = SecKeyAlgorithm.ecdsaSignatureMessageX962SHA256
            guard SecKeyIsAlgorithmSupported(key, .sign, algorithm) else {
                throw ReportIdentityError.invalidSignature
            }
            var error: Unmanaged<CFError>?
            guard let der = SecKeyCreateSignature(key, algorithm, message as CFData, &error) as Data?,
                  let raw = ReportSigningKey.rawSignature(fromDER: der)
            else {
                throw ReportIdentityError.invalidSignature
            }
            return raw
        case .software(let key):
            let signature = try key.signature(for: message)
            guard signature.rawRepresentation.count == 64 else {
                throw ReportIdentityError.invalidSignature
            }
            return signature.rawRepresentation
        }
    }

    /// Converts the DER `SEQUENCE { INTEGER r, INTEGER s }` returned by Security.framework
    /// into the 64-byte IEEE P1363 form the protocol signs with.
    static func rawSignature(fromDER der: Data) -> Data? {
        let bytes = [UInt8](der)
        guard bytes.count > 8, bytes[0] == 0x30 else { return nil }
        guard let (_, sequenceStart) = readLength(bytes, 1) else { return nil }

        var index = sequenceStart
        guard let r = readInteger(bytes, &index),
              let s = readInteger(bytes, &index)
        else {
            return nil
        }
        return r + s
    }

    private static func readLength(_ bytes: [UInt8], _ start: Int) -> (Int, Int)? {
        guard start < bytes.count else { return nil }
        let first = Int(bytes[start])
        if first & 0x80 == 0 {
            return (first, start + 1)
        }
        let count = first & 0x7f
        guard count > 0, count <= 4, start + 1 + count <= bytes.count else { return nil }
        var value = 0
        for offset in 0..<count {
            value = (value << 8) | Int(bytes[start + 1 + offset])
        }
        return (value, start + 1 + count)
    }

    private static func readInteger(_ bytes: [UInt8], _ index: inout Int) -> Data? {
        guard index < bytes.count, bytes[index] == 0x02 else { return nil }
        guard let (length, valueStart) = readLength(bytes, index + 1),
              length > 0,
              valueStart + length <= bytes.count
        else {
            return nil
        }
        var value = Array(bytes[valueStart..<(valueStart + length)])
        index = valueStart + length
        while value.count > 1, value.first == 0 {
            value.removeFirst()
        }
        guard value.count <= 32 else { return nil }
        if value.count < 32 {
            value = [UInt8](repeating: 0, count: 32 - value.count) + value
        }
        return Data(value)
    }
}

// MARK: - Local identity

@MainActor
final class ReportIdentity {
    static let shared = ReportIdentity()

    private static let installKey = "fineq.reports.installID"
    private static let keyIDKey = "fineq.reports.keyID"
    private static let storageKey = "fineq.reports.keyStorage"
    private static let sequenceKey = "fineq.reports.sequence"

    private let defaults = UserDefaults.standard
    private var cachedKey: ReportSigningKey?

    var installID: String? { defaults.string(forKey: Self.installKey) }
    var keyID: String? { defaults.string(forKey: Self.keyIDKey) }
    var isEnrolled: Bool { installID != nil && keyID != nil }

    func enrolledKey() -> ReportSigningKey? {
        guard isEnrolled else { return nil }
        do {
            return try signingKey()
        } catch {
            resetInstallation()
            return nil
        }
    }

    func signingKey() throws -> ReportSigningKey {
        if let cachedKey { return cachedKey }

        switch defaults.string(forKey: Self.storageKey) {
        case "secureEnclave":
            if let key = ReportSecureEnclave.load() {
                let signing = ReportSigningKey.secureEnclave(key)
                cachedKey = signing
                return signing
            }
            // The keychain entry disappeared; a new key means a new installation.
            clear()
        case "software":
            if let data = ReportKeychain.data(account: ReportKeychain.softwareKeyAccount),
               let key = try? P256.Signing.PrivateKey(rawRepresentation: data) {
                let signing = ReportSigningKey.software(key)
                cachedKey = signing
                return signing
            }
            clear()
        default:
            break
        }

        if let key = ReportSecureEnclave.create() {
            defaults.set("secureEnclave", forKey: Self.storageKey)
            let signing = ReportSigningKey.secureEnclave(key)
            cachedKey = signing
            return signing
        }

        let software = P256.Signing.PrivateKey()
        guard ReportKeychain.setData(
            software.rawRepresentation,
            account: ReportKeychain.softwareKeyAccount
        ) else {
            throw ReportIdentityError.keychainWriteFailed
        }
        defaults.set("software", forKey: Self.storageKey)
        let signing = ReportSigningKey.software(software)
        cachedKey = signing
        return signing
    }

    func store(installID: String, keyID: String) {
        defaults.set(installID, forKey: Self.installKey)
        defaults.set(keyID, forKey: Self.keyIDKey)
    }

    func clear() {
        defaults.removeObject(forKey: Self.installKey)
        defaults.removeObject(forKey: Self.keyIDKey)
        defaults.removeObject(forKey: Self.storageKey)
        defaults.removeObject(forKey: Self.sequenceKey)
        cachedKey = nil
    }

    /// Removes both halves of the identity. Queued reports stay local until the user either
    /// deletes them or consent sends them under the new installation.
    func resetInstallation() {
        clear()
        ReportKeychain.delete(account: ReportKeychain.softwareKeyAccount)
        ReportSecureEnclave.delete()
    }

    func nextSequence() -> Int {
        let value = (defaults.object(forKey: Self.sequenceKey) as? Int ?? 0) + 1
        defaults.set(value, forKey: Self.sequenceKey)
        return value
    }

    func signedReportHeaders(
        body: Data,
        installID: String,
        keyID: String,
        key: ReportSigningKey
    ) throws -> [String: String] {
        guard !installID.contains("\n"), !keyID.contains("\n") else {
            throw ReportIdentityError.invalidServerResponse("identifier")
        }
        let timestamp = String(Int(Date().timeIntervalSince1970))
        let nonce = ReportProtocol.randomBase64URL(byteCount: 16)
        let sequence = String(nextSequence())
        let idempotency = UUID().uuidString.lowercased()
        let bodyHash = Data(SHA256.hash(data: body)).base64URLEncodedString
        let canonical = ReportProtocol.canonicalLines([
            "FQ1",
            "POST",
            ReportProtocol.host,
            ReportProtocol.reportsPath,
            bodyHash,
            installID,
            keyID,
            timestamp,
            nonce,
            sequence,
            idempotency,
        ])
        let signature = try key.sign(Data(canonical.utf8)).base64URLEncodedString
        return [
            "X-FQ-Install": installID,
            "X-FQ-Key-Id": keyID,
            "X-FQ-Ts": timestamp,
            "X-FQ-Nonce": nonce,
            "X-FQ-Seq": sequence,
            "Idempotency-Key": idempotency,
            "X-FQ-Sig": signature,
        ]
    }
}

// MARK: - Protocol constants and HTTP

enum ReportProtocol {
    static let host = "reports.fineq.puriteum.com"
    static let baseURL = URL(string: "https://\(host)")!
    static let reportsPath = "/v1/reports"

    static func canonicalLines(_ lines: [String]) -> String {
        // Every line, including the last, ends with "\n".
        lines.joined(separator: "\n") + "\n"
    }

    static func randomBase64URL(byteCount: Int) -> String {
        var bytes = [UInt8](repeating: 0, count: byteCount)
        if SecRandomCopyBytes(kSecRandomDefault, byteCount, &bytes) != errSecSuccess {
            bytes = (0..<byteCount).map { _ in UInt8.random(in: .min ... .max) }
        }
        return Data(bytes).base64URLEncodedString
    }
}

enum ReportUploader {
    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 20
        configuration.timeoutIntervalForResource = 45
        configuration.waitsForConnectivity = false
        configuration.httpShouldSetCookies = false
        configuration.httpCookieAcceptPolicy = .never
        return URLSession(configuration: configuration)
    }()

    static func challenge() async throws -> (id: String, candidate: String) {
        let body = try JSONSerialization.data(withJSONObject: [
            "app_id": "fineq-macos",
            "os_name": "macos",
            "os_version": ReportLaunch.osVersion,
            "arch": ReportLaunch.architecture,
        ], options: [.sortedKeys])
        var request = baseRequest(path: "/v1/enroll/challenge")
        request.httpBody = body
        let (data, response) = try await send(request)
        try validate(response)
        guard let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let challengeID = (object["challenge_id"] as? String)
                ?? (object["challengeId"] as? String)
                ?? (object["id"] as? String),
              let candidate = object["candidate"] as? String,
              !challengeID.isEmpty,
              !candidate.isEmpty,
              !challengeID.contains("\n"),
              !candidate.contains("\n")
        else {
            throw ReportIdentityError.invalidServerResponse("challenge")
        }
        return (challengeID, candidate)
    }

    static func enroll(
        challengeID: String,
        candidate: String,
        publicKey: String,
        signature: String
    ) async throws -> (installID: String, keyID: String) {
        let body = try JSONSerialization.data(withJSONObject: [
            "challenge_id": challengeID,
            "candidate": candidate,
            "app_id": "fineq-macos",
            "public_key": publicKey,
            "alg": "p256",
        ], options: [.sortedKeys])
        var request = baseRequest(path: "/v1/enroll")
        request.httpBody = body
        // The protocol signs the enrollment proof with the new device key. The body's key
        // list is strict, so the proof travels in a header.
        request.setValue(signature, forHTTPHeaderField: "X-FQ-Sig")
        let (data, response) = try await send(request)
        try validate(response)
        guard let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let installID = (object["install_id"] as? String)
                ?? (object["installId"] as? String),
              let keyID = (object["key_id"] as? String)
                ?? (object["keyId"] as? String),
              !installID.isEmpty,
              !keyID.isEmpty,
              !installID.contains("\n"),
              !keyID.contains("\n")
        else {
            throw ReportIdentityError.invalidServerResponse("enrollment")
        }
        return (installID, keyID)
    }

    static func postReport(body: Data, headers: [String: String]) async throws -> Int {
        var request = baseRequest(path: ReportProtocol.reportsPath)
        request.httpBody = body
        for (name, value) in headers {
            request.setValue(value, forHTTPHeaderField: name)
        }
        let (_, response) = try await send(request)
        return response.statusCode
    }

    private static func baseRequest(path: String) -> URLRequest {
        let url = URL(string: ReportProtocol.baseURL.absoluteString + path)!
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.timeoutInterval = 20
        return request
    }

    private static func send(_ request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        do {
            let (data, response) = try await session.data(for: request)
            guard let http = response as? HTTPURLResponse else {
                throw ReportIdentityError.invalidServerResponse("non-HTTP")
            }
            return (data, http)
        } catch let error as ReportIdentityError {
            throw error
        } catch {
            throw ReportIdentityError.transport(error.localizedDescription)
        }
    }

    private static func validate(_ response: HTTPURLResponse) throws {
        guard (200..<300).contains(response.statusCode) else {
            throw ReportIdentityError.http(response.statusCode)
        }
    }
}

// MARK: - Consent and orchestration

enum ReportEnrollmentStatus: Equatable {
    case localOnly
    case enrolling
    case enrolled
    case failed(String)
}

/// UI-facing coordinator. All network work starts only when `consentEnabled` is true.
@MainActor
final class CrashReporter: NSObject, ObservableObject {
    static let shared = CrashReporter()

    static let consentKey = "fineq.reports.consentEnabled"
    static let consentVersion = 1
    private static let shownReportsKey = "fineq.reports.shownCrashReports"
    private static let maxShownReports = 100

    @Published private(set) var consentEnabled: Bool
    @Published private(set) var queueCount = 0
    @Published private(set) var status: ReportEnrollmentStatus = .localOnly

    private let store = ReportStore.shared
    private let identity = ReportIdentity.shared
    private var heartbeatTimer: Timer?
    private let heartbeatQueue = DispatchQueue(label: "app.fineq.heartbeat", qos: .utility)
    private var activationTask: Task<Void, Never>?
    private var activationGeneration = 0
    private var started = false
    private var isFlushing = false

    private override init() {
        consentEnabled = UserDefaults.standard.bool(forKey: Self.consentKey)
        super.init()
    }

    var reportsDirectory: String { store.directoryPath }

    /// Installs crash capture and the termination heartbeat. Local only.
    func start() {
        guard !started else { return }
        started = true

        AppLog.info("APP_START")
        NSSetUncaughtExceptionHandler(fineQUncaughtExceptionHandler)

        let previous = store.beginSession(sessionID: ReportLaunch.sessionID)
        if let previous, !previous.clean_exit, !previous.crash_captured {
            let uptime = max(0, Int(previous.last_seen - previous.started_at))
            let payload = ReportFactory.payload(
                kind: "crash",
                errorCode: "UNEXPECTED_TERMINATION",
                cueKind: "other",
                stack: [],
                occurredAt: Date(timeIntervalSince1970: previous.last_seen),
                sessionID: previous.session_id,
                uptime: uptime
            )
            store.enqueue(payload)
        }

        refreshQueueCount()
        startHeartbeat()
        NotificationCenter.default.addObserver(
            self,
            selector: #selector(handleWillTerminate(_:)),
            name: NSApplication.willTerminateNotification,
            object: nil
        )

        if consentEnabled {
            scheduleActivation()
        } else {
            status = .localOnly
        }
    }

    /// Report an engine fault, output error or fatal startup failure from app code. Never
    /// sends by itself; consent, enrollment and retry are handled by the queue. `kind` is
    /// either "error" for a recoverable fault or "crash" for a fatal condition.
    func report(code: String, cueKind: String = "other", kind: String = "error") {
        let lines = Array(Thread.callStackSymbols.dropFirst(2))
        let payload = ReportFactory.payload(
            kind: kind,
            errorCode: code,
            cueKind: cueKind,
            stack: ReportStackParser.frames(from: Array(lines.prefix(ReportStackParser.maxFrames)))
        )
        store.enqueue(payload)
        refreshQueueCount()
        if consentEnabled {
            scheduleActivation()
        }
    }

    func setConsent(_ enabled: Bool) {
        guard enabled != consentEnabled else { return }
        consentEnabled = enabled
        UserDefaults.standard.set(enabled, forKey: Self.consentKey)
        if enabled {
            scheduleActivation()
        } else {
            activationGeneration += 1
            activationTask?.cancel()
            activationTask = nil
            status = .localOnly
        }
    }

    func sendNow() {
        guard consentEnabled else { return }
        scheduleActivation()
    }

    /// The newest local crash or hang report from an earlier run that this Mac has not shown
    /// yet. Every earlier-run crash report is marked as shown so the same report does not open
    /// a window on every launch. Returns nil when the current run has no old crash report.
    ///
    /// The missed-heartbeat report written by `start()` carries the previous session ID, so
    /// it is included here; a crash captured during this run is handled by the fatal notice
    /// instead and is skipped.
    func takeCrashReportNotice() -> CrashReportNotice? {
        var shownList = UserDefaults.standard.stringArray(forKey: Self.shownReportsKey) ?? []
        var shownSet = Set(shownList)
        let currentSession = ReportLaunch.sessionID

        let pending = store.pendingReports().filter { report in
            let payload = report.payload
            guard payload.kind == "crash" || payload.kind == "hang" else { return false }
            guard payload.session_id != currentSession else { return false }
            return !shownSet.contains(payload.report_id)
        }

        guard !pending.isEmpty else { return nil }

        for report in pending where shownSet.insert(report.payload.report_id).inserted {
            shownList.append(report.payload.report_id)
        }
        if shownList.count > Self.maxShownReports {
            shownList.removeFirst(shownList.count - Self.maxShownReports)
        }
        UserDefaults.standard.set(shownList, forKey: Self.shownReportsKey)

        guard let newest = pending.max(by: { $0.payload.occurred_at < $1.payload.occurred_at }) else {
            return nil
        }

        return CrashReportNotice(
            errorCode: ReportSanitizer.errorCode(newest.payload.error_code),
            occurredAt: newest.payload.occurred_at,
            appVersion: ReportSanitizer.token(newest.payload.app_version, limit: 64),
            appBuild: ReportSanitizer.token(newest.payload.app_build, limit: 32),
            reportID: newest.payload.report_id,
            kind: newest.payload.kind
        )
    }

    func deleteLocalReports() {
        store.removeAllReports()
        refreshQueueCount()
    }

    func resetInstallID() {
        activationGeneration += 1
        activationTask?.cancel()
        activationTask = nil
        identity.resetInstallation()
        status = consentEnabled ? .enrolling : .localOnly
        if consentEnabled {
            scheduleActivation()
        }
    }

    func previewReports() -> [ReportPreview] {
        store.previews()
    }

    // MARK: Activation

    private func scheduleActivation() {
        guard consentEnabled, activationTask == nil else { return }
        activationGeneration += 1
        let generation = activationGeneration
        activationTask = Task { [weak self] in
            guard let self else { return }
            await self.activate()
            if self.activationGeneration == generation {
                self.activationTask = nil
            }
        }
    }

    private func activate() async {
        guard consentEnabled else {
            status = .localOnly
            return
        }
        do {
            try await ensureEnrollment()
            await flush()
        } catch is CancellationError {
            return
        } catch {
            status = .failed(error.localizedDescription)
        }
    }

    private func ensureEnrollment() async throws {
        if identity.isEnrolled, identity.enrolledKey() != nil {
            status = .enrolled
            return
        }

        status = .enrolling
        let key = try identity.signingKey()
        guard let publicKey = key.publicKeyBase64URL else {
            throw ReportIdentityError.keyUnavailable
        }
        let challenge = try await ReportUploader.challenge()
        let proof = ReportProtocol.canonicalLines([
            "FQ1",
            "POST",
            ReportProtocol.host,
            "/v1/enroll",
            challenge.id,
            challenge.candidate,
            publicKey,
        ])
        let signature = try key.sign(Data(proof.utf8)).base64URLEncodedString
        let enrollment = try await ReportUploader.enroll(
            challengeID: challenge.id,
            candidate: challenge.candidate,
            publicKey: publicKey,
            signature: signature
        )
        identity.store(installID: enrollment.installID, keyID: enrollment.keyID)
        status = .enrolled
    }

    private func flush() async {
        guard consentEnabled, !isFlushing else { return }
        guard let installID = identity.installID,
              let keyID = identity.keyID,
              let key = identity.enrolledKey()
        else {
            return
        }
        isFlushing = true
        defer { isFlushing = false }

        for report in store.pendingReports() {
            guard consentEnabled, !Task.isCancelled else { return }

            var settled = false
            var needsReauth = false
            for attempt in 0..<3 {
                guard consentEnabled, !Task.isCancelled else { return }
                do {
                    let headers = try identity.signedReportHeaders(
                        body: report.data,
                        installID: installID,
                        keyID: keyID,
                        key: key
                    )
                    let statusCode = try await ReportUploader.postReport(
                        body: report.data,
                        headers: headers
                    )
                    switch statusCode {
                    case 200..<300, 409:
                        settled = true
                    case 401, 403:
                        needsReauth = true
                    case 429, 500...599:
                        if attempt < 2 {
                            try? await Task.sleep(nanoseconds: UInt64(1 << attempt) * 2_000_000_000)
                            continue
                        }
                    default:
                        // 400/413/422: the server rejected the schema. Retrying cannot fix it.
                        settled = true
                    }
                } catch {
                    if attempt < 2 {
                        try? await Task.sleep(nanoseconds: UInt64(1 << attempt) * 2_000_000_000)
                        continue
                    }
                }
                break
            }

            if needsReauth {
                identity.resetInstallation()
                refreshQueueCount()
                status = .failed("The server no longer accepts this installation. Reset the install ID and try again.")
                return
            }
            if settled {
                store.remove(report)
            }
        }

        refreshQueueCount()
        if identity.isEnrolled {
            status = .enrolled
        }
    }

    // MARK: Heartbeat and lifecycle

    private func startHeartbeat() {
        heartbeatTimer?.invalidate()
        heartbeatTimer = Timer.scheduledTimer(
            timeInterval: 20,
            target: self,
            selector: #selector(heartbeatTick(_:)),
            userInfo: nil,
            repeats: true
        )
    }

    @objc private func heartbeatTick(_ timer: Timer) {
        let store = self.store
        heartbeatQueue.async {
            store.touchHeartbeat()
        }
    }

    @objc private func handleWillTerminate(_ notification: Notification) {
        heartbeatTimer?.invalidate()
        heartbeatTimer = nil
        store.markHeartbeatClean()
        AppLog.info("APP_EXIT")
    }

    private func refreshQueueCount() {
        queueCount = store.countReports()
    }
}

/// Top-level C function so `NSSetUncaughtExceptionHandler` never captures actor state.
private func fineQUncaughtExceptionHandler(_ exception: NSException?) {
    ReportStore.shared.captureException(exception)
}

// MARK: - Base64url

extension Data {
    var base64URLEncodedString: String {
        base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }
}
