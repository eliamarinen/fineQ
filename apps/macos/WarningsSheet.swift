import AppKit
import SwiftUI

/// Lists every cue that is broken or misconfigured, explains why, and offers
/// quick repair actions. Broken group children are listed beneath their group.
struct WarningsSheet: View {
    private enum Severity: Equatable {
        case broken
        case warning

        var symbol: String {
            self == .broken ? "exclamationmark.triangle.fill" : "wrench.and.screwdriver.fill"
        }

        var tint: Color {
            self == .broken ? .orange : .yellow
        }
    }

    private struct Row: Identifiable {
        let cue: CueDto
        let reasons: [String]
        let severity: Severity
        let depth: Int
        let groupContext: String?

        var id: String { cue.id }
    }

    let snapshot: Snapshot
    let title: String
    let onSelectCue: (String) -> Void
    let onChooseAudio: ((String) -> Void)?
    let onSetTarget: ((String) -> Void)?
    let dismissOnAction: Bool

    @Environment(\.dismiss) private var dismiss

    init(
        snapshot: Snapshot,
        title: String = "Show Warnings",
        onSelectCue: @escaping (String) -> Void,
        onChooseAudio: ((String) -> Void)? = nil,
        onSetTarget: ((String) -> Void)? = nil,
        dismissOnAction: Bool = true
    ) {
        self.snapshot = snapshot
        self.title = title
        self.onSelectCue = onSelectCue
        self.onChooseAudio = onChooseAudio
        self.onSetTarget = onSetTarget
        self.dismissOnAction = dismissOnAction
    }

    var body: some View {
        let rows = warnings()
        VStack(spacing: 0) {
            header(rows)
            Divider()
            if rows.isEmpty {
                emptyState
            } else {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 0) {
                        ForEach(rows) { row in
                            rowView(row)
                            Divider().padding(.leading, 14)
                        }
                    }
                }
            }
            Divider()
            HStack {
                Spacer()
                Button("Done") { dismiss() }
                    .keyboardShortcut(.defaultAction)
            }
            .padding(.horizontal, 14)
            .padding(.vertical, 10)
        }
        .frame(
            minWidth: 500, idealWidth: 560, maxWidth: 700,
            minHeight: 220, idealHeight: 380, maxHeight: 720
        )
        .background(Color(nsColor: .windowBackgroundColor))
        .background(TransientSheetWindow())
        .onExitCommand { dismiss() }
    }

    private func header(_ rows: [Row]) -> some View {
        let broken = rows.filter { $0.severity == .broken }.count
        let warnings = rows.count - broken
        return HStack(spacing: 12) {
            Image(systemName: rows.isEmpty ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                .font(.title2)
                .foregroundStyle(rows.isEmpty ? Color.green : Color.orange)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(title)
                    .font(.headline)
                Text(subtitle(broken: broken, warnings: warnings))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
    }

    private func subtitle(broken: Int, warnings: Int) -> String {
        guard broken + warnings > 0 else {
            return "Every cue has the media and targets it needs."
        }
        var parts: [String] = []
        if broken > 0 { parts.append("\(broken) broken") }
        if warnings > 0 { parts.append("\(warnings) warning\(warnings == 1 ? "" : "s")") }
        return parts.joined(separator: " · ")
    }

    private func rowView(_ row: Row) -> some View {
        HStack(alignment: .top, spacing: 9) {
            Image(systemName: row.severity.symbol)
                .foregroundStyle(row.severity.tint)
                .frame(width: 16)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 6) {
                    if !row.cue.number.isEmpty {
                        Text(row.cue.number)
                            .monospacedDigit()
                            .foregroundStyle(.secondary)
                    }
                    if row.cue.isGroup {
                        Image(systemName: "folder")
                            .foregroundStyle(.secondary)
                            .accessibilityLabel("Group")
                    }
                    Text(displayName(row.cue))
                        .fontWeight(.semibold)
                        .lineLimit(1)
                    if let context = row.groupContext {
                        Text("in \(context)")
                            .font(.caption)
                            .foregroundStyle(.tertiary)
                            .lineLimit(1)
                    }
                }
                ForEach(row.reasons, id: \.self) { reason in
                    Text(reason)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                actions(row.cue)
            }
            Spacer(minLength: 0)
        }
        .padding(.leading, 14 + CGFloat(row.depth) * 16)
        .padding(.trailing, 14)
        .padding(.vertical, 8)
        .accessibilityElement(children: .contain)
    }

    private func actions(_ cue: CueDto) -> some View {
        HStack(spacing: 8) {
            Button("Select Cue") {
                perform { onSelectCue(cue.id) }
            }
            if cue.kind == .audio, let chooseAudio = onChooseAudio {
                Button("Choose Audio…") {
                    perform { chooseAudio(cue.id) }
                }
            }
            if (cue.kind == .fade || cue.kind == .control), let setTarget = onSetTarget {
                Button("Set Target…") {
                    perform { setTarget(cue.id) }
                }
            }
        }
        .buttonStyle(.bordered)
        .controlSize(.small)
        .padding(.top, 2)
    }

    private func perform(_ action: @escaping () -> Void) {
        action()
        if dismissOnAction { dismiss() }
    }

    private var emptyState: some View {
        VStack(spacing: 8) {
            Image(systemName: "checkmark.circle")
                .font(.system(size: 30))
                .foregroundStyle(.green)
                .accessibilityHidden(true)
            Text("No Broken Cues")
                .font(.headline)
            Text("Cues with missing media, targets or destinations will appear here.")
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity)
        .padding(32)
    }

    // MARK: - Warning discovery

    private func warnings() -> [Row] {
        let cuesByID = Dictionary(snapshot.cues.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
        var problems: [String: (reasons: [String], severity: Severity)] = [:]
        for cue in snapshot.cues {
            let reasons = reasons(for: cue, cuesByID: cuesByID)
            if !reasons.isEmpty {
                problems[cue.id] = (reasons, cue.broken ? .broken : .warning)
            }
        }
        return snapshot.cues.compactMap { cue in
            guard let problem = problems[cue.id] else { return nil }
            var depth = 0
            var context: String?
            var parentID = cue.parentId
            while let id = parentID, let parent = cuesByID[id] {
                if problems[id] != nil {
                    depth += 1
                    if context == nil { context = displayName(parent) }
                }
                parentID = parent.parentId
            }
            return Row(
                cue: cue,
                reasons: problem.reasons,
                severity: problem.severity,
                depth: min(depth, 4),
                groupContext: context
            )
        }
    }

    private func reasons(for cue: CueDto, cuesByID: [String: CueDto]) -> [String] {
        var reasons: [String] = []
        switch cue.kind {
        case .audio:
            let path = cue.filePath?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            if path.isEmpty {
                reasons.append("No audio file is selected.")
            } else {
                let expanded = NSString(string: path).expandingTildeInPath
                if !FileManager.default.fileExists(atPath: expanded) {
                    reasons.append("The audio file “\(URL(fileURLWithPath: expanded).lastPathComponent)” can’t be found.")
                } else if cue.broken {
                    reasons.append("The audio file can’t be read.")
                }
            }
            if let patchID = cue.audioPatchId,
               !snapshot.audioPatches.contains(where: { $0.id == patchID }) {
                reasons.append("The assigned audio output patch is missing.")
            }
            if cue.startSecs < 0 {
                reasons.append("The start time can’t be negative.")
            }
            if let end = cue.endSecs, end <= cue.startSecs {
                reasons.append("The end time must be after the start time.")
            }
            if cue.rate <= 0 {
                reasons.append("The playback rate must be greater than zero.")
            }
        case .fade:
            addTargetReason(cue, verb: "fade", cuesByID: cuesByID, reasons: &reasons)
            if !cue.fadeLevelEnabled {
                reasons.append("No fade parameters are enabled.")
            }
        case .control:
            addTargetReason(cue, verb: "control", cuesByID: cuesByID, reasons: &reasons)
        case .network:
            if !cue.oscAddress.hasPrefix("/") {
                reasons.append("The OSC address must begin with “/”.")
            }
            if (cue.oscHost ?? "").isEmpty || cue.oscPort == 0 {
                reasons.append("Choose a destination host and port.")
            }
        case .midi:
            let destination = cue.midiDestination?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            if destination.isEmpty {
                reasons.append("Choose a MIDI destination.")
            } else if destination == "fineQ Input" {
                reasons.append("“fineQ Input” listens for triggers; choose an output destination.")
            }
        case .group:
            if cue.broken {
                reasons.append("This group contains a cue that needs attention.")
            }
        case .wait, .memo:
            if cue.broken {
                reasons.append("This cue needs attention. Check its settings.")
            }
        }
        if reasons.isEmpty && cue.broken {
            reasons.append("This cue needs attention. Check its settings.")
        }
        // Engine-reported warnings (offline output device, unavailable MIDI destination, ...)
        // are additive: they can exist on cues that are not otherwise broken.
        for warning in cue.warnings where !reasons.contains(warning) {
            reasons.append(warning)
        }
        return reasons
    }

    private func addTargetReason(
        _ cue: CueDto,
        verb: String,
        cuesByID: [String: CueDto],
        reasons: inout [String]
    ) {
        let targetID = snapshot.targetOverrides[cue.id] ?? cue.targetCueId
        guard let targetID else {
            reasons.append("Choose a cue to \(verb).")
            return
        }
        guard let target = cuesByID[targetID] else {
            reasons.append("The target cue is missing.")
            return
        }
        if target.broken {
            reasons.append("The target cue “\(displayName(target))” is broken.")
        }
    }

    private func displayName(_ cue: CueDto) -> String {
        cue.name.isEmpty ? "Untitled \(kindTitle(cue.kind))" : cue.name
    }

    private func kindTitle(_ kind: KindDto) -> String {
        switch kind {
        case .audio: return "Audio"
        case .fade: return "Fade"
        case .group: return "Group"
        case .wait: return "Wait"
        case .control: return "Control"
        case .network: return "Network"
        case .midi: return "MIDI"
        case .memo: return "Memo"
        }
    }
}
