import AppKit
import CryptoKit
import Foundation

/// A small in-app updater for the ad-hoc signed fineQ build.
///
/// The release feed is a static `updates.json` on the latest GitHub release. The
/// downloaded zip is authenticated with SHA-256 and an Ed25519 signature before it
/// is unpacked, so embedding Sparkle itself is unnecessary.
@MainActor
final class Updater {
    static let shared = Updater()

    private static let defaultFeed = URL(
        string: "https://github.com/eliamarinen/fineQ/releases/latest/download/updates.json"
    )!

    private var isChecking = false
    private var scheduledAutomaticCheck = false

    private init() {}

    // MARK: - Public entry points

    /// Called once at launch. It only asks for consent when a newer build exists;
    /// it never installs anything without the operator pressing "Install Update".
    func scheduleAutomaticCheck() {
        guard !scheduledAutomaticCheck else { return }
        scheduledAutomaticCheck = true
        Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 5_000_000_000)
            self?.checkForUpdates(interactive: false)
        }
    }

    func checkForUpdates(interactive: Bool) {
        guard !isChecking else { return }
        isChecking = true
        Task { @MainActor [weak self] in
            guard let self else { return }
            defer { self.isChecking = false }
            do {
                let manifest = try await self.fetchManifest()
                guard self.isNewer(manifest) else {
                    if interactive {
                        self.showInfo(
                            title: "You’re up to date",
                            message: "fineQ \(self.currentVersion) (\(self.currentBuild)) is the latest version."
                        )
                    }
                    return
                }
                guard self.operatingSystemSatisfies(manifest.minOS) else {
                    if interactive {
                        self.showInfo(
                            title: "Update requires a newer macOS",
                            message: "fineQ \(manifest.version) requires macOS \(manifest.minOS) or later."
                        )
                    }
                    return
                }
                // Wait for the launch screen to close so the modal alert is not hidden behind it.
                while !interactive && LaunchScreenController.shared.isActive {
                    try? await Task.sleep(nanoseconds: 250_000_000)
                }
                guard await self.confirmInstall(manifest) else {
                    NotificationCenter.default.post(name: .fineQRevealMainWindow, object: nil)
                    return
                }
                try await self.downloadAndInstall(manifest)
            } catch {
                if interactive {
                    self.showError(error)
                } else {
                    NSLog("fineQ update check failed: \(error.localizedDescription)")
                }
            }
        }
    }

    // MARK: - Manifest

    private struct Manifest: Decodable {
        let version: String
        let build: Int
        let minOS: String
        let url: URL
        let length: Int
        let sha256: String
        let edSignature: String
        let notes: String?

        private enum CodingKeys: String, CodingKey {
            case version, build, minOS, url, length, sha256, edSignature, notes
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            version = try container.decode(String.self, forKey: .version)
            if let number = try? container.decode(Int.self, forKey: .build) {
                build = number
            } else {
                build = Int(try container.decode(String.self, forKey: .build)) ?? 0
            }
            minOS = try container.decode(String.self, forKey: .minOS)
            url = try container.decode(URL.self, forKey: .url)
            length = try container.decode(Int.self, forKey: .length)
            sha256 = try container.decode(String.self, forKey: .sha256)
            edSignature = try container.decode(String.self, forKey: .edSignature)
            notes = try container.decodeIfPresent(String.self, forKey: .notes)
        }
    }

    private var feedURL: URL {
        if let value = Bundle.main.object(forInfoDictionaryKey: "SUFeedURL") as? String,
           let url = URL(string: value) {
            return url
        }
        return Self.defaultFeed
    }

    private func fetchManifest() async throws -> Manifest {
        // GitHub's release CDN can answer from cache; bust it explicitly and use an
        // ephemeral session so the manifest is never replayed from a local cache.
        var components = URLComponents(url: feedURL, resolvingAgainstBaseURL: false)
        components?.queryItems = [
            URLQueryItem(name: "cb", value: String(Int(Date().timeIntervalSince1970)))
        ]
        guard let url = components?.url else { throw UpdateError.badManifestURL }

        var request = URLRequest(
            url: url,
            cachePolicy: .reloadIgnoringLocalAndRemoteCacheData,
            timeoutInterval: 30
        )
        request.setValue("no-cache, no-store", forHTTPHeaderField: "Cache-Control")
        request.setValue("no-cache", forHTTPHeaderField: "Pragma")

        let configuration = URLSessionConfiguration.ephemeral
        configuration.requestCachePolicy = .reloadIgnoringLocalAndRemoteCacheData
        configuration.urlCache = nil
        let session = URLSession(configuration: configuration)
        defer { session.invalidateAndCancel() }

        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse else { throw UpdateError.badResponse }
        guard (200..<300).contains(http.statusCode) else {
            throw UpdateError.httpStatus(http.statusCode)
        }
        return try JSONDecoder().decode(Manifest.self, from: data)
    }

    // MARK: - Version checks

    private var currentVersion: String {
        Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
    }

    private var currentBuild: Int {
        let raw = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "0"
        return Int(raw) ?? 0
    }

    private func isNewer(_ manifest: Manifest) -> Bool {
        let remote = versionComponents(manifest.version)
        let local = versionComponents(currentVersion)
        let count = max(remote.count, local.count)
        for index in 0..<count {
            let remotePart = index < remote.count ? remote[index] : 0
            let localPart = index < local.count ? local[index] : 0
            if remotePart != localPart { return remotePart > localPart }
        }
        return manifest.build > currentBuild
    }

    private func versionComponents(_ value: String) -> [Int] {
        value
            .trimmingCharacters(in: CharacterSet(charactersIn: "vV"))
            .split(separator: ".")
            .map { part in
                let digits = part.prefix { $0.isNumber }
                return Int(digits) ?? 0
            }
    }

    private func operatingSystemSatisfies(_ minimum: String) -> Bool {
        let required = versionComponents(minimum)
        let os = ProcessInfo.processInfo.operatingSystemVersion
        let current = [os.majorVersion, os.minorVersion, os.patchVersion]
        for index in 0..<max(required.count, current.count) {
            let requiredPart = index < required.count ? required[index] : 0
            let currentPart = index < current.count ? current[index] : 0
            if currentPart != requiredPart { return currentPart > requiredPart }
        }
        return true
    }

    // MARK: - Consent

    private func confirmInstall(_ manifest: Manifest) async -> Bool {
        let alert = NSAlert()
        alert.alertStyle = .informational
        alert.messageText = "fineQ \(manifest.version) is available"
        var body = "You have \(currentVersion) (\(currentBuild))."
        if let notes = manifest.notes, !notes.isEmpty {
            body += "\n\n\(notes)"
        }
        alert.informativeText = body
        alert.addButton(withTitle: "Install Update")
        alert.addButton(withTitle: "Later")
        return await present(alert) == .alertFirstButtonReturn
    }

    // MARK: - Download, verify and install

    private func downloadAndInstall(_ manifest: Manifest) async throws {
        guard manifest.url.scheme?.lowercased() == "https" else {
            throw UpdateError.insecureURL
        }
        let destination = Bundle.main.bundleURL
        try preflight(destination)

        let data = try await download(manifest.url)
        guard data.count == manifest.length else {
            throw UpdateError.lengthMismatch(expected: manifest.length, actual: data.count)
        }

        let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        guard digest.caseInsensitiveCompare(manifest.sha256) == .orderedSame else {
            throw UpdateError.hashMismatch
        }

        let publicKeyData = try self.publicKeyData()
        let signatureData = try base64Data(manifest.edSignature, field: "edSignature")
        let publicKey = try Curve25519.Signing.PublicKey(rawRepresentation: publicKeyData)
        guard publicKey.isValidSignature(signatureData, for: data) else {
            throw UpdateError.invalidSignature
        }

        let fileManager = FileManager.default
        let parent = destination.deletingLastPathComponent()
        let staging = parent.appendingPathComponent(".fineQ-update-\(UUID().uuidString)")
        try fileManager.createDirectory(at: staging, withIntermediateDirectories: true)
        defer { try? fileManager.removeItem(at: staging) }

        let archive = staging.appendingPathComponent("update.zip")
        try data.write(to: archive, options: .atomic)
        let extracted = staging.appendingPathComponent("extracted")
        try fileManager.createDirectory(at: extracted, withIntermediateDirectories: true)
        try run("/usr/bin/ditto", ["-x", "-k", archive.path, extracted.path])

        let stagedApp = try findApp(in: extracted)
        try validate(stagedApp, against: manifest)

        let backup = parent.appendingPathComponent(destination.lastPathComponent + ".old")
        if fileManager.fileExists(atPath: backup.path) {
            try fileManager.removeItem(at: backup)
        }
        try fileManager.moveItem(at: destination, to: backup)
        do {
            try fileManager.moveItem(at: stagedApp, to: destination)
        } catch {
            // Put the old bundle back before surfacing the failure.
            try? fileManager.moveItem(at: backup, to: destination)
            throw error
        }

        // The downloaded app is ad-hoc signed, not notarized. Removing the quarantine
        // attribute lets the relaunched copy start without a Gatekeeper prompt.
        try? run("/usr/bin/xattr", ["-dr", "com.apple.quarantine", destination.path])

        try launchReplacement(at: destination)
        NSApp.terminate(nil)
    }

    private func preflight(_ destination: URL) throws {
        guard destination.path.contains("/AppTranslocation/") == false else {
            throw UpdateError.translocated
        }
        let parent = destination.deletingLastPathComponent()
        guard FileManager.default.isWritableFile(atPath: parent.path) else {
            throw UpdateError.parentNotWritable(parent.path)
        }
        let values = try destination.resourceValues(forKeys: [.volumeIsReadOnlyKey])
        if values.volumeIsReadOnly == true {
            throw UpdateError.readOnlyVolume
        }
    }

    private func download(_ url: URL) async throws -> Data {
        var request = URLRequest(
            url: url,
            cachePolicy: .reloadIgnoringLocalAndRemoteCacheData,
            timeoutInterval: 120
        )
        request.setValue("no-cache", forHTTPHeaderField: "Cache-Control")
        let configuration = URLSessionConfiguration.ephemeral
        configuration.requestCachePolicy = .reloadIgnoringLocalAndRemoteCacheData
        configuration.urlCache = nil
        let session = URLSession(configuration: configuration)
        defer { session.invalidateAndCancel() }
        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse else { throw UpdateError.badResponse }
        guard (200..<300).contains(http.statusCode) else {
            throw UpdateError.httpStatus(http.statusCode)
        }
        return data
    }

    private func publicKeyData() throws -> Data {
        guard let key = Bundle.main.object(forInfoDictionaryKey: "SUPublicEDKey") as? String else {
            throw UpdateError.missingPublicKey
        }
        return try base64Data(key, field: "SUPublicEDKey")
    }

    private func base64Data(_ value: String, field: String) throws -> Data {
        guard let data = Data(base64Encoded: value) else {
            throw UpdateError.malformedField(field)
        }
        return data
    }

    private func findApp(in directory: URL) throws -> URL {
        let entries = try FileManager.default.contentsOfDirectory(
            at: directory,
            includingPropertiesForKeys: nil
        )
        guard let app = entries.first(where: { $0.pathExtension == "app" }) else {
            throw UpdateError.archiveMissingApp
        }
        return app
    }

    private func validate(_ app: URL, against manifest: Manifest) throws {
        guard let bundle = Bundle(url: app),
              let identifier = bundle.object(forInfoDictionaryKey: "CFBundleIdentifier") as? String,
              let version = bundle.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String,
              let buildText = bundle.object(forInfoDictionaryKey: "CFBundleVersion") as? String,
              let build = Int(buildText) else {
            throw UpdateError.invalidBundle
        }
        guard identifier == (Bundle.main.object(forInfoDictionaryKey: "CFBundleIdentifier") as? String) else {
            throw UpdateError.wrongBundle
        }
        guard version == manifest.version, build == manifest.build else {
            throw UpdateError.versionMismatch(expected: "\(manifest.version) (\(manifest.build))", actual: "\(version) (\(build))")
        }
    }

    private func launchReplacement(at app: URL) throws {
        let pid = ProcessInfo.processInfo.processIdentifier
        let script = FileManager.default.temporaryDirectory
            .appendingPathComponent("fineq-relaunch-\(UUID().uuidString).sh")
        let contents = """
        #!/bin/sh
        while kill -0 \(pid) 2>/dev/null; do sleep 0.2; done
        open -n \(shellQuoted(app.path))
        rm -f "$0"
        """
        try contents.write(to: script, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: script.path)

        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = [script.path]
        try process.run()
    }

    private func shellQuoted(_ value: String) -> String {
        "'" + value.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    private func run(_ executable: String, _ arguments: [String]) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            let output = String(data: pipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
            throw UpdateError.toolFailed(executable, process.terminationStatus, output)
        }
    }

    // MARK: - Alerts

    private func showInfo(title: String, message: String) {
        let alert = NSAlert()
        alert.alertStyle = .informational
        alert.messageText = title
        alert.informativeText = message
        alert.addButton(withTitle: "OK")
        present(alert) { _ in
            NotificationCenter.default.post(name: .fineQRevealMainWindow, object: nil)
        }
    }

    private func showError(_ error: Error) {
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "Could not check for updates"
        alert.informativeText = error.localizedDescription
        alert.addButton(withTitle: "OK")
        present(alert) { _ in
            NotificationCenter.default.post(name: .fineQRevealMainWindow, object: nil)
        }
    }

    private func present(
        _ alert: NSAlert,
        completion: ((NSApplication.ModalResponse) -> Void)? = nil
    ) {
        NSApp.activate(ignoringOtherApps: true)
        let response = alert.runModal()
        alert.window.orderOut(nil)
        // Let AppKit finish tearing down the modal session before reopening/focusing windows.
        DispatchQueue.main.async {
            completion?(response)
        }
    }

    private func present(_ alert: NSAlert) async -> NSApplication.ModalResponse {
        await withCheckedContinuation { continuation in
            present(alert) { response in continuation.resume(returning: response) }
        }
    }

    // MARK: - Errors

    private enum UpdateError: LocalizedError {
        case badManifestURL
        case badResponse
        case httpStatus(Int)
        case insecureURL
        case missingPublicKey
        case malformedField(String)
        case lengthMismatch(expected: Int, actual: Int)
        case hashMismatch
        case invalidSignature
        case translocated
        case parentNotWritable(String)
        case readOnlyVolume
        case archiveMissingApp
        case invalidBundle
        case wrongBundle
        case versionMismatch(expected: String, actual: String)
        case toolFailed(String, Int32, String)

        var errorDescription: String? {
            switch self {
            case .badManifestURL:
                return "The update feed URL is invalid."
            case .badResponse:
                return "The update server returned an unexpected response."
            case .httpStatus(let code):
                return "The update server returned HTTP \(code)."
            case .insecureURL:
                return "The update download URL is not HTTPS."
            case .missingPublicKey:
                return "This build has no SUPublicEDKey in Info.plist, so updates cannot be verified."
            case .malformedField(let field):
                return "The update manifest has an invalid \(field) value."
            case .lengthMismatch(let expected, let actual):
                return "The downloaded update is \(actual) bytes; expected \(expected)."
            case .hashMismatch:
                return "The downloaded update failed its SHA-256 check."
            case .invalidSignature:
                return "The downloaded update failed signature verification."
            case .translocated:
                return "fineQ is running from a translocated location. Move it to /Applications and relaunch before updating."
            case .parentNotWritable(let path):
                return "fineQ cannot write to \(path). Move the app to a writable location such as /Applications."
            case .readOnlyVolume:
                return "fineQ is on a read-only volume and cannot be updated in place."
            case .archiveMissingApp:
                return "The update archive does not contain a fineQ app."
            case .invalidBundle:
                return "The update archive contains an invalid app bundle."
            case .wrongBundle:
                return "The update archive contains a different app."
            case .versionMismatch(let expected, let actual):
                return "The update archive reports version \(actual), but the manifest says \(expected)."
            case .toolFailed(let tool, let code, let output):
                return "\(tool) failed with status \(code). \(output)"
            }
        }
    }
}
