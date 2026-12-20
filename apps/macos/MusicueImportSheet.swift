import AppKit
import SwiftUI
import UniformTypeIdentifiers

/// Previews a MusiCue (`.musicue`) workspace archive and lets the operator either
/// convert it to a standalone `.fineq` bundle or convert and open it immediately.
struct MusicueImportSheet: View {
    @ObservedObject var workspace: ShowWorkspace
    let sourceURL: URL

    @Environment(\.dismiss) private var dismiss

    @State private var preview: MusicuePreviewDto?
    @State private var loadError: String?
    @State private var actionError: String?
    @State private var isBusy = false
    @State private var convertedResult: MusicueImportResultDto?
    @State private var showWarningsExpanded = true

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            content
            if let convertedResult {
                Divider()
                convertedBanner(convertedResult)
            }
            if let actionError {
                Divider()
                errorBanner(actionError)
            }
            Divider()
            footer
        }
        .frame(
            minWidth: 580, idealWidth: 660, maxWidth: 820,
            minHeight: 380, idealHeight: 520, maxHeight: 740
        )
        .background(Color(nsColor: .windowBackgroundColor))
        .background(TransientSheetWindow())
        .onExitCommand { if !isBusy { dismiss() } }
        .task(id: sourceURL) {
            await loadPreview()
        }
    }

    private var header: some View {
        HStack(spacing: 12) {
            Image(systemName: "doc.zipper")
                .font(.system(size: 26))
                .foregroundStyle(Color.accentColor)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 8) {
                    Text(preview?.title ?? sourceURL.deletingPathExtension().lastPathComponent)
                        .font(.headline)
                        .lineLimit(1)
                    if let version = preview?.version {
                        Text("MusiCue v\(version)")
                            .font(.caption.weight(.medium))
                            .foregroundStyle(.secondary)
                            .padding(.horizontal, 7)
                            .padding(.vertical, 2)
                            .background(Color.primary.opacity(0.08), in: Capsule())
                    }
                }
                Text(subtitle)
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }

    private var subtitle: String {
        guard let preview else {
            return NSString(string: sourceURL.path).abbreviatingWithTildeInPath
        }
        var parts = [
            "\(preview.totalCues) cue\(preview.totalCues == 1 ? "" : "s")",
            "\(preview.audioCues) audio",
            "\(preview.groupCues) group\(preview.groupCues == 1 ? "" : "s")",
            "\(preview.fadeCues) fade\(preview.fadeCues == 1 ? "" : "s")",
        ]
        if preview.embeddedAudioCount > 0 {
            let size = ByteCountFormatter.string(
                fromByteCount: Int64(clamping: preview.totalEmbeddedBytes),
                countStyle: .file
            )
            parts.append("\(preview.embeddedAudioCount) embedded (\(size))")
        }
        if preview.missingAudioCount > 0 {
            parts.append("\(preview.missingAudioCount) missing audio")
        }
        return parts.joined(separator: " · ")
    }

    @ViewBuilder private var content: some View {
        if let loadError {
            VStack(spacing: 10) {
                Image(systemName: "exclamationmark.triangle")
                    .font(.system(size: 30))
                    .foregroundStyle(.orange)
                    .accessibilityHidden(true)
                Text("Couldn’t preview MusiCue workspace")
                    .font(.headline)
                Text(loadError)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 440)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .padding(32)
        } else if let preview {
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    if !preview.notes.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                        notesBox(preview.notes)
                        Divider()
                    }
                    let allWarnings = collectWarningCount(preview)
                    if allWarnings > 0 {
                        warningsDisclosure(preview, total: allWarnings)
                        Divider()
                    }
                    if preview.cues.isEmpty {
                        Text("This MusiCue workspace contains no cues.")
                            .font(.callout)
                            .foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity)
                            .padding(28)
                    } else {
                        LazyVStack(alignment: .leading, spacing: 0) {
                            ForEach(Array(preview.cues.enumerated()), id: \.offset) { _, cue in
                                cueRow(cue, isStandby: preview.standbyCueId == cue.id)
                                Divider().padding(.leading, 14)
                            }
                        }
                    }
                }
            }
        } else {
            VStack(spacing: 10) {
                ProgressView()
                Text("Reading workspace preview…")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .padding(32)
        }
    }

    private func notesBox(_ notes: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Label("Workspace Notes", systemImage: "note.text")
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            Text(notes)
                .font(.callout)
                .foregroundStyle(.primary)
                .textSelection(.enabled)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .background(Color.primary.opacity(0.03))
    }

    private func warningsDisclosure(_ preview: MusicuePreviewDto, total: Int) -> some View {
        DisclosureGroup(isExpanded: $showWarningsExpanded) {
            VStack(alignment: .leading, spacing: 4) {
                ForEach(Array(preview.warnings.enumerated()), id: \.offset) { _, warning in
                    warningLine(warning)
                }
                ForEach(Array(preview.cues.enumerated()), id: \.offset) { _, cue in
                    ForEach(Array(cue.warnings.enumerated()), id: \.offset) { _, warning in
                        let label = cue.name.isEmpty ? cue.kindLabel : cue.name
                        warningLine("\(label): \(warning)")
                    }
                }
            }
            .padding(.top, 6)
        } label: {
            Label(
                "\(total) conversion note\(total == 1 ? "" : "s")",
                systemImage: "exclamationmark.triangle.fill"
            )
            .font(.callout.weight(.medium))
            .foregroundStyle(.orange)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 9)
        .background(Color.orange.opacity(0.06))
    }

    private func warningLine(_ text: String) -> some View {
        HStack(alignment: .top, spacing: 6) {
            Text("•")
                .foregroundStyle(.orange)
            Text(text)
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func cueRow(_ cue: MusicuePreviewCueDto, isStandby: Bool) -> some View {
        HStack(alignment: .center, spacing: 8) {
            Image(systemName: isStandby ? "arrowtriangle.right.fill" : "circle.fill")
                .font(.system(size: isStandby ? 9 : 4))
                .foregroundStyle(isStandby ? Color.accentColor : Color.clear)
                .frame(width: 10)
                .accessibilityLabel(isStandby ? "Standby cue" : "")
            Image(systemName: symbol(for: cue.kindLabel))
                .font(.system(size: 13))
                .foregroundStyle(cue.audioMissing ? Color.orange : Color.secondary)
                .frame(width: 16)
                .accessibilityHidden(true)
            if !cue.number.isEmpty {
                Text(cue.number)
                    .font(.callout.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .frame(minWidth: 28, alignment: .leading)
            }
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(cue.name.isEmpty ? "Untitled \(cue.kindLabel)" : cue.name)
                        .font(.callout.weight(cue.kindLabel == "Group" ? .semibold : .regular))
                        .foregroundStyle(cue.armed ? Color.primary : Color.secondary)
                        .lineLimit(1)
                    if !cue.armed {
                        badge("Disarmed", color: .secondary)
                    }
                    if cue.flagged {
                        Image(systemName: "flag.fill")
                            .font(.system(size: 10))
                            .foregroundStyle(.orange)
                            .accessibilityLabel("Flagged")
                    }
                    if cue.loopEnabled {
                        Image(systemName: "repeat")
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                            .accessibilityLabel("Loops")
                    }
                    if cue.audioMissing {
                        badge("Missing Audio", color: .orange)
                    }
                }
                if !cue.summary.isEmpty {
                    Text(cue.summary)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }
            Spacer(minLength: 8)
            if cue.preWaitSecs > 0 {
                Text("Pre \(formatTime(cue.preWaitSecs))")
                    .font(.caption2.monospacedDigit())
                    .foregroundStyle(.tertiary)
            }
            if cue.durationSecs > 0 {
                Text(formatTime(cue.durationSecs))
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .frame(minWidth: 46, alignment: .trailing)
            }
        }
        .padding(.leading, 12 + CGFloat(min(cue.depth, 6)) * 18)
        .padding(.trailing, 14)
        .padding(.vertical, 7)
        .opacity(cue.armed ? 1 : 0.72)
    }

    private func badge(_ text: String, color: Color) -> some View {
        Text(text)
            .font(.caption2.weight(.medium))
            .foregroundStyle(color)
            .padding(.horizontal, 5)
            .padding(.vertical, 1)
            .background(color.opacity(0.14), in: Capsule())
    }

    private func convertedBanner(_ result: MusicueImportResultDto) -> some View {
        let destURL = URL(fileURLWithPath: result.bundlePath)
        return HStack(spacing: 10) {
            Image(systemName: "checkmark.circle.fill")
                .foregroundStyle(.green)
            VStack(alignment: .leading, spacing: 1) {
                Text("Converted to \(destURL.lastPathComponent)")
                    .font(.callout.weight(.medium))
                Text("\(result.extractedAudioCount) audio file\(result.extractedAudioCount == 1 ? "" : "s") copied\(result.missingAudioCount > 0 ? " · \(result.missingAudioCount) missing" : "")")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 8)
            Button("Reveal in Finder") {
                NSWorkspace.shared.activateFileViewerSelecting([destURL])
            }
            .buttonStyle(MusicueActionButtonStyle(prominent: false))
            Button("Open Show") {
                if workspace.openShow(destURL) {
                    dismiss()
                }
            }
            .buttonStyle(MusicueActionButtonStyle(prominent: true))
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .background(Color.green.opacity(0.08))
    }

    private func errorBanner(_ message: String) -> some View {
        HStack(spacing: 8) {
            Image(systemName: "exclamationmark.triangle.fill")
                .foregroundStyle(.orange)
            Text(message)
                .font(.callout)
                .foregroundStyle(.orange)
                .lineLimit(2)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 9)
        .background(Color.orange.opacity(0.08))
    }

    private var footer: some View {
        HStack(spacing: 10) {
            if isBusy {
                ProgressView()
                    .controlSize(.small)
                Text("Converting…")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 8)
            Button("Cancel") { dismiss() }
                .buttonStyle(MusicueActionButtonStyle(prominent: false))
                .keyboardShortcut(.cancelAction)
                .disabled(isBusy)
            Button("Convert to .fineq…") {
                Task { await convertOnly() }
            }
            .buttonStyle(MusicueActionButtonStyle(prominent: false))
            .disabled(preview == nil || isBusy)
            Button("Convert & Open…") {
                Task { await convertAndOpen() }
            }
            .buttonStyle(MusicueActionButtonStyle(prominent: true))
            .keyboardShortcut(.defaultAction)
            .disabled(preview == nil || isBusy)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
    }

    private func loadPreview() async {
        loadError = nil
        preview = nil
        let path = sourceURL.path
        do {
            let loaded = try await Task.detached(priority: .userInitiated) {
                try previewMusicue(path: path)
            }.value
            preview = loaded
        } catch {
            loadError = error.localizedDescription
        }
    }

    private func pickDestination() -> URL? {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [ShowWorkspace.fineqShowType]
        panel.directoryURL = sourceURL.deletingLastPathComponent()
        panel.nameFieldStringValue = sourceURL.deletingPathExtension().lastPathComponent + ".fineq"
        panel.title = "Save Converted fineQ Show"
        panel.prompt = "Convert"
        guard panel.runModal() == .OK, let url = panel.url else { return nil }
        return url.pathExtension.lowercased() == "fineq" ? url : url.appendingPathExtension("fineq")
    }

    private func convertOnly() async {
        actionError = nil
        convertedResult = nil
        guard let dest = pickDestination() else { return }
        isBusy = true
        defer { isBusy = false }
        let srcPath = sourceURL.path
        let dstPath = dest.path
        do {
            let result = try await Task.detached(priority: .userInitiated) {
                try convertMusicueToFineq(sourcePath: srcPath, destinationPath: dstPath)
            }.value
            convertedResult = result
        } catch {
            actionError = error.localizedDescription
        }
    }

    private func convertAndOpen() async {
        actionError = nil
        convertedResult = nil
        guard workspace.canReplaceShow() else { return }
        guard let dest = pickDestination() else { return }
        isBusy = true
        defer { isBusy = false }
        let srcPath = sourceURL.path
        let dstPath = dest.path
        let core = workspace.core
        do {
            let result = try await Task.detached(priority: .userInitiated) {
                try core.importMusicue(sourcePath: srcPath, destinationPath: dstPath)
            }.value
            workspace.didImportMusicue(result)
            dismiss()
        } catch {
            actionError = error.localizedDescription
        }
    }

    private func collectWarningCount(_ preview: MusicuePreviewDto) -> Int {
        preview.warnings.count + preview.cues.reduce(0) { $0 + $1.warnings.count }
    }

    private func symbol(for kindLabel: String) -> String {
        switch kindLabel {
        case "Group": return "folder"
        case "Fade": return "chart.xyaxis.line"
        default: return "speaker.wave.2"
        }
    }

    private func formatTime(_ seconds: Double) -> String {
        guard seconds.isFinite && seconds >= 0 else { return "0:00" }
        let total = Int(seconds.rounded())
        let mins = total / 60
        let secs = total % 60
        if mins > 0 {
            return String(format: "%d:%02d", mins, secs)
        }
        return String(format: "%.1fs", seconds)
    }
}

/// Explicit macOS 13+ button chrome matching `WelcomeButtonStyle` so buttons stay legible
/// across macOS 13–27 active/inactive and dark-mode windows when linked against SDK 15.5.
private struct MusicueActionButtonStyle: ButtonStyle {
    let prominent: Bool
    @Environment(\.isEnabled) private var isEnabled

    func makeBody(configuration: Configuration) -> some View {
        BodyView(configuration: configuration, prominent: prominent, isEnabled: isEnabled)
    }

    private struct BodyView: View {
        let configuration: Configuration
        let prominent: Bool
        let isEnabled: Bool
        @State private var hovered = false

        var body: some View {
            let shape = RoundedRectangle(cornerRadius: 7, style: .continuous)
            configuration.label
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(prominent ? Color.white : Color.primary)
                .padding(.horizontal, 13)
                .frame(minHeight: 28)
                .background {
                    if prominent {
                        shape.fill(Color.accentColor)
                            .overlay(shape.fill(Color.white.opacity(hovered && !configuration.isPressed ? 0.10 : 0)))
                            .overlay(shape.fill(Color.black.opacity(configuration.isPressed ? 0.18 : 0)))
                    } else {
                        shape.fill(Color.primary.opacity(
                            configuration.isPressed ? 0.06 : (hovered ? 0.14 : 0.09)
                        ))
                    }
                }
                .overlay {
                    shape.strokeBorder(
                        prominent ? Color.white.opacity(0.14) : Color.primary.opacity(0.16),
                        lineWidth: 1
                    )
                }
                .opacity(isEnabled ? 1 : 0.45)
                .contentShape(shape)
                .onHover { hovered = $0 }
        }
    }
}
