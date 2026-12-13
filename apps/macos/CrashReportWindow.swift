import AppKit
import SwiftUI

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

/// Observable state behind the crash report window.
@MainActor
final class CrashReportWindowModel: ObservableObject {
    let notice: CrashReportNotice
    @Published var actionMessage: String?
    weak var window: NSWindow?

    init(notice: CrashReportNotice) {
        self.notice = notice
    }

    func close() {
        window?.performClose(nil)
    }

    var versionLine: String {
        let version = notice.appVersion.isEmpty ? ReportLaunch.appVersion : notice.appVersion
        let build = notice.appBuild.isEmpty ? ReportLaunch.appBuild : notice.appBuild
        return "fineQ \(version) (build \(build))"
    }

    var whenLine: String {
        guard let date = ReportFactory.date(from: notice.occurredAt) else {
            return "Unknown"
        }
        return date.formatted(date: .abbreviated, time: .standard)
    }

    var reportLabel: String {
        if notice.kind == "hang" {
            return "Local hang report kept on this Mac"
        }
        if notice.errorCode == "UNEXPECTED_TERMINATION" {
            return "Local crash report (missed heartbeat) kept on this Mac"
        }
        return "Local crash report kept on this Mac"
    }
}

/// Native report shown on the next launch after the crash reporter found a local crash or
/// hang report from an earlier run, or detected a missed heartbeat. It shows the stable
/// error code, when the run ended, the version and build, the report kind and the same
/// redacted log excerpt as the error window.
///
/// Nothing here uploads on its own. The Send Report button appears only when anonymous
/// reporting is enabled, and the window never claims the report was delivered.
@MainActor
struct CrashReportWindowView: View {
    @ObservedObject var model: CrashReportWindowModel
    @ObservedObject var reporter: CrashReporter

    private let logExcerpt = AppLog.readExcerpt(maxLines: 40)

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            banner
            metadata
            Text("Recent events (redacted)")
                .font(.headline)
            logExcerptView
            if let action = model.actionMessage {
                Text(action)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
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
            Text(model.notice.errorCode)
                .font(.system(.caption, design: .monospaced).weight(.bold))
                .foregroundStyle(.orange)
                .textSelection(.enabled)
            Text("fineQ closed unexpectedly")
                .font(.title3.weight(.semibold))
                .fixedSize(horizontal: false, vertical: true)
            Text("The last session ended without shutting down. A redacted report was kept on this Mac for this launch.")
                .font(.callout)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding(14)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.orange.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
        .overlay {
            RoundedRectangle(cornerRadius: 8)
                .strokeBorder(Color.orange.opacity(0.35))
        }
    }

    private var metadata: some View {
        Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 6) {
            GridRow {
                Text("When").foregroundStyle(.secondary)
                Text(model.whenLine)
                    .font(.system(.caption, design: .monospaced))
                    .textSelection(.enabled)
            }
            GridRow {
                Text("Version").foregroundStyle(.secondary)
                Text(model.versionLine)
                    .font(.system(.caption, design: .monospaced))
                    .textSelection(.enabled)
            }
            GridRow {
                Text("Report").foregroundStyle(.secondary)
                Text(model.reportLabel)
                    .font(.system(.caption, design: .monospaced))
                    .textSelection(.enabled)
            }
        }
        .font(.callout)
    }

    private var logExcerptView: some View {
        ScrollView([.horizontal, .vertical]) {
            Text(logExcerpt)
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
            : "Anonymous reporting is off. Nothing is uploaded. The report and log files stay on this Mac."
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
            Button("Continue") {
                model.close()
            }
            .keyboardShortcut(.defaultAction)
        }
    }

    private func copyDetails() {
        let text = [
            "fineQ crash report",
            "Code: \(model.notice.errorCode)",
            "When: \(model.whenLine)",
            "Version: \(model.versionLine)",
            "Report: \(model.reportLabel)",
            "Reporting: \(reporter.consentEnabled ? "on" : "off")",
            "",
            "Recent events (redacted):",
            logExcerpt,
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
