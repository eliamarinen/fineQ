import AppKit

/// Redacted summary of a local crash or hang report written by an earlier run. It holds no
/// path, show name, cue name or exception text.
struct CrashReportNotice: Identifiable, Equatable {
    let errorCode: String
    let occurredAt: String
    let appVersion: String
    let appBuild: String
    let reportID: String
    let kind: String

    var id: String { reportID }

    static func == (lhs: CrashReportNotice, rhs: CrashReportNotice) -> Bool {
        lhs.reportID == rhs.reportID
    }
}

/// Native macOS `NSAlert` shown on the next launch after the crash reporter finds a local
/// crash or hang report from an earlier run, or detects a missed heartbeat. Nothing uploads
/// automatically; `Send Report` appears only when anonymous reporting is enabled.
@MainActor
enum CrashReportAlert {
    static func present(_ notice: CrashReportNotice, reporter: CrashReporter) {
        let logExcerpt = AppLog.readExcerpt(maxLines: 40)
        let whenLine = formatWhen(notice.occurredAt)
        let versionLine = formatVersion(notice)
        let reportLabel = formatReportLabel(notice)
        let privacyLine = reporter.consentEnabled
            ? "Anonymous reporting is on. Uploads happen in the background; this alert cannot confirm delivery."
            : "Anonymous reporting is off. Nothing is uploaded. The report and log files stay on this Mac."

        let accessory = LogAccessoryView(excerpt: logExcerpt)

        let metadataLines = [
            "Code: \(notice.errorCode)",
            "When: \(whenLine)",
            "Version: \(versionLine)",
            "Report: \(reportLabel)",
        ]

        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "fineQ closed unexpectedly"
        alert.informativeText = (
            ["The last session ended without shutting down. A redacted report was kept on this Mac for this launch.", ""]
            + metadataLines
            + ["", privacyLine]
        ).joined(separator: "\n")
        alert.accessoryView = accessory

        alert.addButton(withTitle: "Continue")
        let copyButton = alert.addButton(withTitle: "Copy Details")
        let logsButton = alert.addButton(withTitle: "Show Logs in Finder")
        let sendButton = reporter.consentEnabled ? alert.addButton(withTitle: "Send Report") : nil

        let details = (
            ["fineQ crash report"]
            + metadataLines
            + ["Reporting: \(reporter.consentEnabled ? "on" : "off")", "", "Recent events (redacted):", logExcerpt]
        ).joined(separator: "\n")

        // Keep one modal session open: inline actions update status in place without
        // tearing down and restarting `runModal()`.
        let handler = AlertActionHandler(
            details: details,
            reporter: reporter,
            accessory: accessory
        )
        copyButton.target = handler
        copyButton.action = #selector(AlertActionHandler.copyDetails(_:))
        logsButton.target = handler
        logsButton.action = #selector(AlertActionHandler.showLogs(_:))
        if let sendButton {
            sendButton.target = handler
            sendButton.action = #selector(AlertActionHandler.sendReport(_:))
        }

        // `NSControl.target` is weak; keep `handler` alive until `runModal()` returns.
        withExtendedLifetime(handler) {
            NSApp.activate(ignoringOtherApps: true)
            _ = alert.runModal()
        }
    }

    private static func formatVersion(_ notice: CrashReportNotice) -> String {
        let version = notice.appVersion.isEmpty ? ReportLaunch.appVersion : notice.appVersion
        let build = notice.appBuild.isEmpty ? ReportLaunch.appBuild : notice.appBuild
        return "fineQ \(version) (build \(build))"
    }

    private static func formatWhen(_ occurredAt: String) -> String {
        guard let date = ReportFactory.date(from: occurredAt) else {
            return "Unknown"
        }
        return date.formatted(date: .abbreviated, time: .standard)
    }

    private static func formatReportLabel(_ notice: CrashReportNotice) -> String {
        if notice.kind == "hang" {
            return "Local hang report kept on this Mac"
        }
        if notice.errorCode == "UNEXPECTED_TERMINATION" {
            return "Local crash report (missed heartbeat) kept on this Mac"
        }
        return "Local crash report kept on this Mac"
    }
}

@MainActor
private final class AlertActionHandler: NSObject {
    private let details: String
    private let reporter: CrashReporter
    private let accessory: LogAccessoryView

    init(details: String, reporter: CrashReporter, accessory: LogAccessoryView) {
        self.details = details
        self.reporter = reporter
        self.accessory = accessory
    }

    @objc func copyDetails(_ sender: Any?) {
        let pasteboard = NSPasteboard.general
        pasteboard.clearContents()
        accessory.setStatus(
            pasteboard.setString(details, forType: .string)
                ? "Details copied to the clipboard."
                : "Could not copy the details to the clipboard."
        )
    }

    @objc func showLogs(_ sender: Any?) {
        if AppLog.revealInFinder() {
            NSApp.stopModal(withCode: .alertFirstButtonReturn)
            return
        }
        accessory.setStatus("Could not open the logs folder.")
    }

    @objc func sendReport(_ sender: Any?) {
        reporter.sendNow()
        accessory.setStatus("Upload requested. The report is queued and sent in the background.")
    }
}

private final class LogAccessoryView: NSView {
    private let statusLabel: NSTextField

    init(excerpt: String) {
        let width: CGFloat = 420
        let height: CGFloat = 166
        statusLabel = NSTextField(labelWithString: "")
        super.init(frame: NSRect(x: 0, y: 0, width: width, height: height))
        wantsLayer = true

        let heading = NSTextField(labelWithString: "Recent events (redacted)")
        heading.font = .systemFont(ofSize: NSFont.smallSystemFontSize, weight: .semibold)
        heading.textColor = .labelColor
        heading.frame = NSRect(x: 0, y: height - 16, width: width, height: 16)
        addSubview(heading)

        let scrollHeight: CGFloat = 124
        let scrollView = NSScrollView(frame: NSRect(x: 0, y: 20, width: width, height: scrollHeight))
        scrollView.wantsLayer = true
        scrollView.hasVerticalScroller = true
        scrollView.hasHorizontalScroller = true
        scrollView.borderType = .lineBorder
        scrollView.autohidesScrollers = true
        scrollView.drawsBackground = true
        scrollView.backgroundColor = .textBackgroundColor

        let contentSize = scrollView.contentSize
        let textView = NSTextView(frame: NSRect(origin: .zero, size: contentSize))
        textView.isEditable = false
        textView.isSelectable = true
        textView.isRichText = false
        textView.drawsBackground = false
        textView.font = .monospacedSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .regular)
        textView.textColor = .labelColor
        textView.textContainerInset = NSSize(width: 6, height: 6)
        textView.string = excerpt
        textView.isHorizontallyResizable = true
        textView.isVerticallyResizable = true
        textView.textContainer?.widthTracksTextView = false
        textView.textContainer?.containerSize = NSSize(
            width: CGFloat.greatestFiniteMagnitude,
            height: CGFloat.greatestFiniteMagnitude
        )
        textView.layoutManager?.allowsNonContiguousLayout = true
        // Lay out once up front so the document view has exact bounds during scrolling.
        if let layoutManager = textView.layoutManager, let container = textView.textContainer {
            layoutManager.ensureLayout(for: container)
            let used = layoutManager.usedRect(for: container)
            let inset = textView.textContainerInset
            textView.setFrameSize(NSSize(
                width: max(contentSize.width, ceil(used.width + inset.width * 2)),
                height: max(contentSize.height, ceil(used.height + inset.height * 2))
            ))
        }
        textView.setAccessibilityLabel("Redacted log excerpt")
        scrollView.documentView = textView
        addSubview(scrollView)

        statusLabel.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        statusLabel.textColor = .secondaryLabelColor
        statusLabel.lineBreakMode = .byTruncatingTail
        statusLabel.frame = NSRect(x: 0, y: 0, width: width, height: 16)
        addSubview(statusLabel)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    func setStatus(_ text: String) {
        statusLabel.stringValue = text
    }
}
