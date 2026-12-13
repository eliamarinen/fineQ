import SwiftUI

/// Privacy controls for anonymous crash reporting. Embedded in Show Settings.
///
/// Nothing in this view starts network traffic on its own: toggling consent calls
/// `CrashReporter.setConsent`, which is the only gate before enrollment and uploads.
struct ReportConsentView: View {
    @ObservedObject var reporter: CrashReporter

    @State private var showingPreview = false
    @State private var confirmation: Confirmation?

    private enum Confirmation: String, Identifiable {
        case delete
        case reset

        var id: String { rawValue }
    }

    private var consentBinding: Binding<Bool> {
        Binding(
            get: { reporter.consentEnabled },
            set: { reporter.setConsent($0) }
        )
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Toggle(isOn: consentBinding) {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Send anonymous crash and error reports")
                    Text("Off by default. Reports are created locally either way; only this switch lets fineQ enroll this Mac and upload them.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }

            LabeledContent("Status") {
                Text(statusText)
                    .foregroundStyle(statusColor)
                    .multilineTextAlignment(.trailing)
            }

            LabeledContent("Queued reports") {
                Text("\(reporter.queueCount)")
                    .monospacedDigit()
            }

            HStack(spacing: 8) {
                Button("Preview Local Reports…") { showingPreview = true }
                    .disabled(reporter.queueCount == 0)
                Button("Delete Local Reports") { confirmation = .delete }
                    .disabled(reporter.queueCount == 0)
                Button("Reset Install ID") { confirmation = .reset }
                Spacer(minLength: 0)
                if reporter.consentEnabled {
                    Button("Send Now") { reporter.sendNow() }
                }
            }

            Text("Reports contain the app and OS version, error code, cue type, a capped stack and a random session ID. Never cue names, show titles, file names, paths, usernames or free text. Files older than seven days are deleted unsent.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            Text(reporter.reportsDirectory)
                .font(.system(.caption2, design: .monospaced))
                .foregroundStyle(.tertiary)
                .lineLimit(1)
                .truncationMode(.middle)
                .textSelection(.enabled)
                .help("Local crash reports folder")
        }
        .padding(.vertical, 2)
        .sheet(isPresented: $showingPreview) {
            ReportPreviewSheet(reporter: reporter)
        }
        .alert(item: $confirmation) { action in
            switch action {
            case .delete:
                return Alert(
                    title: Text("Delete local reports?"),
                    message: Text("\(reporter.queueCount) unsent report(s) will be removed from this Mac."),
                    primaryButton: .destructive(Text("Delete")) {
                        reporter.deleteLocalReports()
                    },
                    secondaryButton: .cancel()
                )
            case .reset:
                return Alert(
                    title: Text("Reset install ID?"),
                    message: Text("The device signing key and install ID are removed from the Keychain. The next consented report creates a new anonymous installation. Queued reports stay local."),
                    primaryButton: .destructive(Text("Reset")) {
                        reporter.resetInstallID()
                    },
                    secondaryButton: .cancel()
                )
            }
        }
    }

    private var statusText: String {
        guard reporter.consentEnabled else {
            return "Off: not enrolled, nothing is sent"
        }
        switch reporter.status {
        case .localOnly:
            return "Waiting for consent"
        case .enrolling:
            return "Enrolling this Mac…"
        case .enrolled:
            let pending = reporter.queueCount
            return pending == 0 ? "Enrolled: queue empty" : "Enrolled: \(pending) queued"
        case .failed(let message):
            return message
        }
    }

    private var statusColor: Color {
        switch reporter.status {
        case .failed where reporter.consentEnabled:
            return .orange
        case .enrolled where reporter.consentEnabled:
            return .green
        default:
            return .secondary
        }
    }
}

private struct ReportPreviewSheet: View {
    @ObservedObject var reporter: CrashReporter
    @Environment(\.dismiss) private var dismiss

    @State private var reports: [ReportPreview] = []
    @State private var selectedID: String?

    private var selected: ReportPreview? {
        reports.first { $0.id == selectedID }
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Label("Local Crash Reports", systemImage: "ladybug")
                    .font(.headline)
                Spacer()
                Button("Done") { dismiss() }
                    .keyboardShortcut(.defaultAction)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 12)

            Divider()

            if reports.isEmpty {
                VStack(spacing: 6) {
                    Image(systemName: "checkmark.circle")
                        .font(.system(size: 26))
                        .foregroundStyle(.tertiary)
                    Text("No local reports.")
                        .foregroundStyle(.secondary)
                    Text(reporter.reportsDirectory)
                        .font(.system(.caption2, design: .monospaced))
                        .foregroundStyle(.tertiary)
                        .textSelection(.enabled)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                HSplitView {
                    List(reports, selection: $selectedID) { report in
                        VStack(alignment: .leading, spacing: 2) {
                            Text(report.errorCode)
                                .font(.system(.caption, design: .monospaced))
                            Text("\(report.kind) · \(report.occurredAt)")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                        .tag(report.id)
                    }
                    .frame(minWidth: 220, idealWidth: 250)

                    ScrollView {
                        Text(selected?.json ?? "Select a report to preview its redacted JSON.")
                            .font(.system(.caption, design: .monospaced))
                            .textSelection(.enabled)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(12)
                    }
                    .frame(minWidth: 420)
                }
            }
        }
        .frame(width: 780, height: 540)
        .onAppear {
            reports = reporter.previewReports()
            if selectedID == nil { selectedID = reports.first?.id }
        }
    }
}
