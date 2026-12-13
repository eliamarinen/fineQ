import AppKit
import SwiftUI

/// Plain-language presentation for a stable error code. The raw engine or service message
/// is never stored here, so a path, show name, cue name or URL cannot reach the window or
/// the clipboard through this type.
struct ErrorNotice: Equatable {
    let code: String
    let title: String
    let message: String
    let fatal: Bool

    var dismissLabel: String { fatal ? "Quit fineQ" : "Close" }

    init(code: String, fatal: Bool = false) {
        let normalized = ErrorCode.normalize(code)
        var title = ""
        var message = ""
        switch normalized {
        case ErrorCode.startupFailed:
            title = "fineQ could not start"
            message = "A required part of fineQ did not load. Quit and open fineQ again. "
                + "If this keeps happening, copy the details below and include them in a support request."
        case ErrorCode.audioDeviceLost:
            title = "Audio device lost"
            message = "The audio output device stopped responding. Check that it is connected and enabled, "
                + "then choose it again in Settings and try the cue again."
        case ErrorCode.audioOutputFailed:
            title = "Audio output failed"
            message = "fineQ could not play a cue through the audio output. Check the output device in "
                + "Settings, then try again. Any other running cue may have stopped."
        case ErrorCode.engineFaulted:
            title = "Audio engine stopped"
            message = "The audio engine reported a fault. Stop any running cues and check the audio device. "
                + "Restart fineQ if the fault remains."
        case ErrorCode.showLoadFailed:
            title = "Could not open show"
            message = "fineQ could not read that show. The file may be missing, damaged, or saved by a "
                + "newer version of fineQ. The current show is unchanged."
        case ErrorCode.showSaveFailed:
            title = "Could not save show"
            message = "fineQ could not write the show file. Check that the folder exists and that this "
                + "account can write to it, then save again."
        case ErrorCode.invalidOperation:
            title = "That action is not available"
            message = "fineQ could not complete that change. Check the current cue and show state, "
                + "then try again."
        default:
            title = "Something went wrong"
            message = "fineQ hit an unexpected condition. Your show is still open. Save your work, "
                + "then restart fineQ if the problem continues."
        }

        if fatal {
            if normalized == ErrorCode.startupFailed {
                title = "fineQ could not start"
            } else {
                title = "fineQ has to close"
                message = "fineQ hit an unexpected error and has to close. "
                    + "Recent events are shown below. Open fineQ again to continue."
            }
        }

        self.code = normalized
        self.title = title
        self.message = message
        self.fatal = fatal
    }
}

/// Observable state behind the error window. Presenting another notice replaces the
/// content of the open window instead of stacking a second window.
@MainActor
final class ErrorWindowModel: ObservableObject {
    @Published private(set) var notice: ErrorNotice
    @Published private(set) var logExcerpt: String
    @Published var actionMessage: String?
    weak var window: NSWindow?

    init(notice: ErrorNotice) {
        self.notice = notice
        self.logExcerpt = AppLog.readExcerpt(maxLines: 30)
    }

    func close() {
        window?.performClose(nil)
    }

    func update(_ notice: ErrorNotice) {
        self.notice = notice
        logExcerpt = AppLog.readExcerpt(maxLines: 30)
        actionMessage = nil
    }

    var versionLine: String {
        "Version \(ReportLaunch.appVersion) (build \(ReportLaunch.appBuild)). "
            + Date().formatted(date: .abbreviated, time: .standard)
    }
}

/// Native error window content for a nonfatal failure: audio device lost, output failure,
/// engine fault, show load or save failure, or an invalid operation. Also used with a fatal
/// notice for startup failures, where the dismiss button quits the app.
///
/// Reports are local by default. "Send Report" appears only when the operator enabled
/// anonymous reporting and asks for an upload; it never claims the report was delivered.
@MainActor
struct ErrorWindowView: View {
    @ObservedObject var model: ErrorWindowModel
    @ObservedObject var reporter: CrashReporter

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            banner
            Text(model.versionLine)
                .font(.caption)
                .foregroundStyle(.secondary)
            Text("Recent events (redacted)")
                .font(.headline)
            logExcerpt
            if let action = model.actionMessage {
                Text(action)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityAddTraits(.isStaticText)
            }
            Text(privacyText)
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            buttons
        }
        .padding(20)
        .frame(minWidth: 560, minHeight: 440)
    }

    private var banner: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(model.notice.code)
                .font(.system(.caption, design: .monospaced).weight(.bold))
                .foregroundStyle(model.notice.fatal ? Color.red : Color.orange)
                .textSelection(.enabled)
            Text(model.notice.title)
                .font(.title3.weight(.semibold))
                .fixedSize(horizontal: false, vertical: true)
            Text(model.notice.message)
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding(14)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(
            (model.notice.fatal ? Color.red : Color.orange).opacity(0.08),
            in: RoundedRectangle(cornerRadius: 8)
        )
        .overlay {
            RoundedRectangle(cornerRadius: 8)
                .strokeBorder((model.notice.fatal ? Color.red : Color.orange).opacity(0.35))
        }
    }

    private var logExcerpt: some View {
        ScrollView([.horizontal, .vertical]) {
            Text(model.logExcerpt)
                .font(.system(.caption, design: .monospaced))
                .textSelection(.enabled)
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(10)
        }
        .frame(minHeight: 180)
        .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 6))
        .overlay {
            RoundedRectangle(cornerRadius: 6)
                .strokeBorder(.quaternary)
        }
        .accessibilityLabel("Redacted log excerpt")
    }

    private var privacyText: String {
        reporter.consentEnabled
            ? "Anonymous reporting is on. Uploads happen in the background; this window cannot confirm delivery."
            : "Anonymous reporting is off. Nothing is uploaded. The log and report files stay on this Mac."
    }

    private var buttons: some View {
        HStack(spacing: 8) {
            Button("Copy Details") {
                copyDetails()
            }
            Button("Show Logs in Finder") {
                model.actionMessage = AppLog.revealInFinder()
                    ? "Opened the logs folder in Finder."
                    : "Could not open the logs folder."
            }
            if reporter.consentEnabled {
                Button("Send Report") {
                    reporter.sendNow()
                    model.actionMessage = "Upload requested. The report is queued and sent in the background."
                }
            }
            Spacer(minLength: 8)
            Button(model.notice.dismissLabel) {
                model.close()
            }
            .keyboardShortcut(.defaultAction)
        }
    }

    private func copyDetails() {
        let text = [
            "fineQ error",
            "Code: \(model.notice.code)",
            "Title: \(model.notice.title)",
            "Detail: \(model.notice.message)",
            model.versionLine,
            "Reporting: \(reporter.consentEnabled ? "on" : "off")",
            "",
            "Recent events (redacted):",
            model.logExcerpt,
        ].joined(separator: "\n")

        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        if pasteboard.setString(text, forType: .string) {
            model.actionMessage = "Details copied to the clipboard."
        } else {
            model.actionMessage = "Could not copy the details to the clipboard."
        }
    }
}

/// Owns the single error window and decides when startup notices may be presented.
///
/// A notice raised before any application window is visible is kept in `pendingNotices`
/// and shown after the launch screen hands over. The same code inside `dedupeWindow`
/// seconds is ignored so a failing device cannot stack windows.
@MainActor
final class ErrorCenter: NSObject, NSWindowDelegate {
    static let shared = ErrorCenter()

    private static let dedupeWindow: TimeInterval = 30

    private var pendingNotices: [ErrorNotice] = []
    private var shownAt: [String: TimeInterval] = [:]
    private var shellReady = false
    private var observingWindows = false

    private var errorWindow: NSWindow?
    private var errorModel: ErrorWindowModel?
    private var crashWindow: NSWindow?

    private override init() {
        super.init()
    }

    // MARK: - Shell readiness

    /// Called from every application window when it appears. Notices wait until the launch
    /// screen has finished and a real window is visible.
    func windowDidAppear() {
        startObservingWindows()
        tryBecomeReady()
    }

    private func startObservingWindows() {
        guard !observingWindows else { return }
        observingWindows = true
        let center = NotificationCenter.default
        center.addObserver(
            self,
            selector: #selector(applicationWindowBecameKey(_:)),
            name: NSWindow.didBecomeKeyNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(applicationDidBecomeActive(_:)),
            name: NSApplication.didBecomeActiveNotification,
            object: nil
        )
        center.addObserver(
            self,
            selector: #selector(launchScreenFinished(_:)),
            name: .fineQLaunchScreenFinished,
            object: nil
        )
    }

    @objc private func applicationWindowBecameKey(_ notification: Notification) {
        tryBecomeReady()
    }

    @objc private func applicationDidBecomeActive(_ notification: Notification) {
        tryBecomeReady()
    }

    @objc private func launchScreenFinished(_ notification: Notification) {
        tryBecomeReady()
    }

    private func tryBecomeReady() {
        guard !shellReady else { return }
        guard !LaunchScreenController.shared.isActive else { return }
        guard NSApp.windows.contains(where: {
            $0.isVisible && ($0.identifier?.rawValue == "welcome" || $0.identifier?.rawValue == "cue-list")
        }) else { return }

        shellReady = true
        drainPendingNotices()
        presentCrashReportIfAny()
    }

    private func drainPendingNotices() {
        guard !pendingNotices.isEmpty else { return }
        let notices = pendingNotices
        pendingNotices.removeAll()
        for notice in notices {
            show(notice)
        }
    }

    // MARK: - Error presentation

    /// Reports, logs and shows one nonfatal failure. Returns true when a window was shown
    /// (or the content of the open window was replaced). Returns false for a duplicate.
    @discardableResult
    func reportFailure(code: String, cueKind: String = "other") -> Bool {
        let normalized = ErrorCode.normalize(code)
        let kind = ReportSanitizer.cueKind(cueKind)
        let now = ProcessInfo.processInfo.systemUptime

        pruneDedupe(now: now)
        if let last = shownAt[normalized], now - last < Self.dedupeWindow {
            return false
        }
        shownAt[normalized] = now

        AppLog.error(normalized, detail: kind)
        CrashReporter.shared.report(code: normalized, cueKind: kind)

        let notice = ErrorNotice(code: normalized)
        guard shellReady else {
            if !pendingNotices.contains(where: { $0.code == normalized }) {
                pendingNotices.append(notice)
            }
            return false
        }

        show(notice)
        return true
    }

    /// Shows a fatal notice and quits fineQ once it is dismissed. Used for startup failures
    /// and other conditions that leave the process unable to continue.
    func presentFatal(code: String, cueKind: String = "other") {
        let normalized = ErrorCode.normalize(code)
        let kind = ReportSanitizer.cueKind(cueKind)
        AppLog.error(normalized, detail: kind)
        CrashReporter.shared.report(code: normalized, cueKind: kind, kind: "crash")
        show(ErrorNotice(code: normalized, fatal: true))
    }

    private func show(_ notice: ErrorNotice) {
        if let window = errorWindow, let model = errorModel, window.isVisible {
            model.update(notice)
            window.title = windowTitle(for: notice)
            window.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let model = ErrorWindowModel(notice: notice)
        let view = ErrorWindowView(model: model, reporter: CrashReporter.shared)
        let hosting = NSHostingController(rootView: view)
        let window = makeWindow(title: windowTitle(for: notice), hosting: hosting)
        window.delegate = self

        errorModel = model
        errorWindow = window
        model.window = window
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func windowTitle(for notice: ErrorNotice) -> String {
        if notice.code == ErrorCode.startupFailed { return "fineQ could not start" }
        return notice.fatal ? "fineQ has to close" : "fineQ error"
    }

    private func makeWindow(title: String, hosting: NSViewController) -> NSWindow {
        let rect = NSRect(x: 0, y: 0, width: 720, height: 580)
        let window = NSWindow(
            contentRect: rect,
            styleMask: [.titled, .closable, .resizable],
            backing: .buffered,
            defer: false
        )
        window.title = title
        window.contentViewController = hosting
        window.contentMinSize = NSSize(width: 560, height: 440)
        window.isReleasedWhenClosed = false
        window.isRestorable = false
        window.collectionBehavior = [.fullScreenAuxiliary]
        window.center()
        return window
    }

    // MARK: - Crash report presentation

    private func presentCrashReportIfAny() {
        guard let notice = CrashReporter.shared.takeCrashReportNotice() else { return }
        presentCrashReport(notice)
    }

    private func presentCrashReport(_ notice: CrashReportNotice) {
        if let window = crashWindow, window.isVisible {
            window.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        AppLog.info("CRASH_REPORT_SHOWN")
        let model = CrashReportWindowModel(notice: notice)
        let view = CrashReportWindowView(model: model, reporter: CrashReporter.shared)
        let hosting = NSHostingController(rootView: view)
        let window = makeWindow(title: "fineQ crash report", hosting: hosting)
        window.delegate = self

        crashWindow = window
        model.window = window
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    // MARK: - Window delegate

    func windowWillClose(_ notification: Notification) {
        guard let window = notification.object as? NSWindow else { return }

        if window === errorWindow {
            let fatal = errorModel?.notice.fatal ?? false
            errorWindow = nil
            errorModel = nil
            if fatal {
                // A fatal notice must end the process even if the show was dirty or a
                // window was mid-launch. The local report was already written.
                AppLog.info("APP_EXIT")
                exit(1)
            }
            return
        }

        if window === crashWindow {
            crashWindow = nil
        }
    }

    // MARK: - Dedupe

    private func pruneDedupe(now: TimeInterval) {
        guard shownAt.count >= 16 else { return }
        shownAt = shownAt.filter { now - $0.value < 5 * 60 }
    }

    // MARK: - Classification

    /// Maps an output or workspace message to a stable code. The message is inspected only
    /// for a coarse category; it is never displayed or logged.
    static func classifyOutputError(_ message: String) -> String? {
        let text = message.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }

        if text.contains("device") || text.contains("offline") || text.contains("lost") {
            return ErrorCode.audioDeviceLost
        }
        if text.contains("engine") {
            return ErrorCode.engineFaulted
        }

        // Output sink messages are "Cue <number>: ...". Validation prompts such as
        // "Cue numbers must be non-empty and unique." have no colon and stay inline.
        if text.hasPrefix("Cue "), text.contains(": ") {
            return ErrorCode.audioOutputFailed
        }

        let lowered = text.lowercased()
        if lowered.hasPrefix("couldn’t save") || lowered.hasPrefix("couldn't save") {
            return ErrorCode.showSaveFailed
        }
        if lowered.hasPrefix("couldn’t open “")
            || lowered.hasPrefix("couldn't open \"")
            || lowered.hasPrefix("couldn’t open the show")
            || lowered.hasPrefix("couldn't open the show") {
            return ErrorCode.showLoadFailed
        }
        if lowered.hasPrefix("couldn’t") || lowered.hasPrefix("couldn't")
            || lowered.hasPrefix("can’t") || lowered.hasPrefix("can't") {
            return ErrorCode.invalidOperation
        }

        return nil
    }
}
