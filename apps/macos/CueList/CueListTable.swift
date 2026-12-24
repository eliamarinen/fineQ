import SwiftUI
import UniformTypeIdentifiers

/// Cue kinds grouped the same way in the toolbox and the empty-table menu.
enum CueKindGroup {
    static let media: [KindDto] = [.audio, .fade]
    static let sequence: [KindDto] = [.group, .wait, .memo]
    static let control: [KindDto] = [.control, .network, .midi]
    static let all = media + sequence + control
}

/// A cue-row drag carries every selected cue, not only the dragged row. The private content
/// type keeps plain text or file drags from being mistaken for a cue move.
struct CueDragPayload: Codable, Transferable {
    let ids: [String]

    static var transferRepresentation: some TransferRepresentation {
        CodableRepresentation(contentType: .fineQCueIDs)
    }
}

extension UTType {
    static let fineQCueIDs = UTType(exportedAs: "com.fineq.cue-ids")
}

/// Shared Bulk actions submenu for selecting cues by kind and batch-creating Fade cues.
@MainActor
struct BulkCueMenu: View {
    @ObservedObject var workspace: ShowWorkspace

    var body: some View {
        let hasAudio = workspace.snapshot.cues.contains { $0.kind == .audio }
        Menu(L.t("bulk.menu")) {
            Button(L.t("bulk.select_all_audio")) {
                workspace.selectCues(kind: .audio)
            }
            Button(L.t("bulk.select_all_fade")) {
                workspace.selectCues(kind: .fade)
            }
            Button(L.t("bulk.select_all_group")) {
                workspace.selectCues(kind: .group)
            }
            Button(L.t("bulk.select_all_cues")) {
                workspace.selectAllCues()
            }
            Divider()
            Button(L.t("bulk.add_fade_cues")) {
                workspace.presentedSheet = .bulkFade
            }
            .disabled(workspace.showMode || !hasAudio)
        }
    }
}

/// The cue table and its cells. Lives outside the app shell so the window, toolbox and
/// inspector can change without touching row rendering or drag/drop rules.
@MainActor
struct CueListTable: View {
    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject var keyboard: KeyboardBindings
    @ObservedObject private var localization = LocalizationService.shared
    @Binding var selection: Set<String>
    var showsRemaining: Bool
    var fontSize: CGFloat
    @FocusState.Binding var tableFocused: Bool
    @State private var dropTargetCueID: String?
    @State private var emptyDropTargeted = false

    var body: some View {
        Group {
            if workspace.snapshot.cues.isEmpty {
                emptyState
            } else {
                cueTable
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
    }

    private var emptyState: some View {
        VStack(spacing: 8) {
            Image(systemName: "music.note.list")
                .font(.system(size: 28))
                .foregroundStyle(.tertiary)
                .accessibilityHidden(true)
            Text(L.t("cuelist.empty_title"))
                .font(.headline)
                .foregroundStyle(.secondary)
            Text(workspace.showMode
                 ? L.t("cuelist.empty_show_mode")
                 : L.t("cuelist.empty_subtitle"))
                .font(.caption)
                .foregroundStyle(.tertiary)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 24)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
        .contentShape(Rectangle())
        .overlay {
            if emptyDropTargeted {
                RoundedRectangle(cornerRadius: 8)
                    .strokeBorder(Color.accentColor, style: StrokeStyle(lineWidth: 2, dash: [6]))
                    .padding(8)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
        .dropDestination(for: URL.self) { urls, _ in
            emptyDropTargeted = false
            return workspace.handleDroppedItems(urls, source: .cueList)
        } isTargeted: { targeted in
            emptyDropTargeted = targeted
        }
        .contextMenu {
            if !workspace.showMode {
                emptyContextMenu
            }
        }
        .accessibilityElement(children: .combine)
        .accessibilityHint("Accepts audio files and fineQ shows.")
    }

    private var cueTable: some View {
        Table(workspace.visibleCues, selection: $selection) {
            TableColumn("") { cue in
                droppable(cue) { statusCell(cue) }
            }
            .width(44)
            TableColumn("Number") { cue in
                droppable(cue) {
                    Text(cue.number)
                        .monospacedDigit()
                        .font(.system(size: fontSize))
                }
            }
            .width(52)
            TableColumn("Name") { cue in
                droppable(cue) { nameCell(cue) }
            }
            .width(min: 150, ideal: 260)
            TableColumn("Target") { cue in
                droppable(cue) {
                    Text(target(for: cue))
                        .font(.system(size: fontSize))
                        .lineLimit(1)
                        .truncationMode(.middle)
                }
            }
            .width(min: 92, ideal: 126)
            TableColumn("Pre-Wait") { cue in
                droppable(cue) {
                    PreWaitCell(
                        progress: workspace.runningModel.progress(for: cue.id),
                        cue: cue,
                        showsRemaining: showsRemaining,
                        fontSize: fontSize
                    )
                    .frame(maxWidth: .infinity, alignment: .trailing)
                }
            }
            .width(64)
            TableColumn(showsRemaining ? "Remaining" : "Duration") { cue in
                droppable(cue) {
                    DurationCell(
                        progress: workspace.runningModel.progress(for: cue.id),
                        cue: cue,
                        total: workspace.duration(cue),
                        showsRemaining: showsRemaining,
                        fontSize: fontSize
                    )
                }
            }
            .width(showsRemaining ? 74 : 64)
            TableColumn("Continue") { cue in
                droppable(cue) { continueCell(cue) }
            }
            .width(58)
            TableColumn("Post-Wait") { cue in
                let locked = workspace.sequenceLocked(cue)
                droppable(cue) {
                    timing(cue.kind == .wait ? cue.durationSecs : cue.postWaitSecs)
                        .foregroundStyle(locked ? Color.secondary.opacity(0.65) : Color.primary)
                        .frame(maxWidth: .infinity, alignment: .trailing)
                        .help(locked ? "Post-Wait is ignored inside Timeline and Playlist groups." : "")
                }
            }
            .width(64)
        }
        .tableStyle(.bordered(alternatesRowBackgrounds: true))
        .focused($tableFocused)
        .dropDestination(for: URL.self) { urls, _ in
            let handled = workspace.handleDroppedItems(urls, source: .cueList)
            dropTargetCueID = nil
            return handled
        } isTargeted: { targeted in
            if !targeted { dropTargetCueID = nil }
        }
        .dropDestination(for: CueDragPayload.self) { payloads, _ in
            workspace.moveSelection(Set(payloads.flatMap(\.ids)), onto: nil)
        } isTargeted: { _ in }
        .accessibilityHint(
            "Accepts audio files and fineQ shows. Audio becomes new Audio cues after the "
                + "selected cue, or inside the Group row it is dropped on. Drag rows to "
                + "reorder them or drop onto a Group to make them children."
        )
        .contextMenu(forSelectionType: String.self) { ids in
            cueContextMenu(ids)
        } primaryAction: { ids in
            guard !workspace.showMode, ids.count == 1 else { return }
            workspace.edit(ids.first)
        }
    }

    // MARK: - Drag and drop

    @ViewBuilder
    private func droppable<Content: View>(
        _ cue: CueDto,
        @ViewBuilder content: () -> Content
    ) -> some View {
        if workspace.showMode {
            content()
        } else {
            content().modifier(
                CueRowDropTarget(
                    workspace: workspace,
                    cue: cue,
                    dragIDs: dragIDs(for: cue),
                    acceptsFiles: cue.isGroup,
                    highlighted: $dropTargetCueID
                )
            )
        }
    }

    /// A row inside the multi-selection drags the whole selection, in tree order.
    private func dragIDs(for cue: CueDto) -> [String] {
        guard workspace.selectedCueIDs.contains(cue.id) else { return [cue.id] }
        let ordered = workspace.snapshot.cues.map(\.id).filter { workspace.selectedCueIDs.contains($0) }
        return ordered.isEmpty ? [cue.id] : ordered
    }

    // MARK: - Context menu

    @ViewBuilder
    private func cueContextMenu(_ ids: Set<String>) -> some View {
        if !workspace.showMode {
            if ids.count == 1, let id = ids.first {
                CueActions(workspace: workspace, keyboard: keyboard, id: id)
            } else if ids.count > 1 {
                multiCueActions(ids)
            } else {
                emptyContextMenu
            }
        }
    }

    @ViewBuilder
    private var emptyContextMenu: some View {
        TransportCueMenu(workspace: workspace, keyboard: keyboard, afterID: nil)
        if !workspace.snapshot.cues.isEmpty {
            BulkCueMenu(workspace: workspace)
        }
        Divider()
        ForEach(CueKindGroup.all, id: \.self) { kind in
            Button("Add \(kind.icon.title) Cue") {
                workspace.addCue(kind)
            }
        }
        if workspace.snapshot.cues.contains(where: \.isGroup) {
            Divider()
            Button(L.t("cuelist.expand_all_groups")) { workspace.expandAllGroups() }
            Button(L.t("cuelist.collapse_all_groups")) { workspace.collapseAllGroups() }
        }
    }

    @ViewBuilder
    private func multiCueActions(_ ids: Set<String>) -> some View {
        let primary = primaryID(in: ids)
        Button(L.f("cuelist.group_n_selected", String(ids.count))) {
            workspace.groupSelection()
        }
        .disabled(!workspace.snapshot.running.isEmpty)
        if workspace.snapshot.cues.contains(where: { ids.contains($0.id) && $0.parentId != nil }) {
            Button(L.t("cuelist.move_out_of_group")) {
                workspace.moveOutOfGroup(ids)
            }
            .disabled(!workspace.snapshot.running.isEmpty)
        }
        BulkCueMenu(workspace: workspace)
        Divider()
        Button("Delete \(ids.count) Cues", role: .destructive) {
            workspace.deleteCues(ids)
        }
        .disabled(!workspace.snapshot.running.isEmpty)
        Button(L.t("cuelist.move_up")) { workspace.nudgeSelection(up: true) }
        Button(L.t("cuelist.move_down")) { workspace.nudgeSelection(up: false) }
        Divider()
        Button("Set Primary Cue as Standby") {
            workspace.standby(primary)
        }
        .disabled(primary == nil || primary == workspace.snapshot.playhead)
    }

    private func primaryID(in ids: Set<String>) -> String? {
        if let primary = workspace.selectedCueID, ids.contains(primary) { return primary }
        return workspace.snapshot.cues.first { ids.contains($0.id) }?.id
    }

    // MARK: - Cells

    private func statusCell(_ cue: CueDto) -> some View {
        HStack(spacing: 4) {
            if cue.id == workspace.snapshot.playhead {
                Image(systemName: "arrow.right")
                    .foregroundStyle(Color.accentColor)
                    .accessibilityLabel("Standby")
                    .help("Standby")
            }
            if let running = workspace.snapshot.running.first(where: { $0.cueId == cue.id }) {
                Image(systemName: running.audition ? "ear.fill" : (running.paused ? "pause.fill" : "play.fill"))
                    .accessibilityLabel(running.audition ? "Auditioning" : (running.paused ? "Paused" : "Running"))
                    .help(running.audition ? "Auditioning on the audition output" : (running.paused ? "Paused" : "Running"))
            }
            if cue.loaded {
                Image(systemName: "opticaldisc.fill")
                    .foregroundStyle(.yellow)
                    .accessibilityLabel("Loaded")
                    .help("Loaded and ready to start")
            }
        }
    }

    private func nameCell(_ cue: CueDto) -> some View {
        let icon = cue.kind.icon
        let symbol = cue.kind == .fade && cue.relative ? "curlybraces" : icon.symbol
        let iconTitle = cue.kind == .fade && cue.relative ? "Relative Fade" : icon.title
        let brokenLabel: String = switch cue.kind {
        case .group: "Child cue is broken"
        case .fade where cue.targetCueId != nil && !cue.fadeLevelEnabled: "No fade levels"
        default: "Missing target"
        }
        let collapsed = cue.isGroup && workspace.isGroupCollapsed(cue.id)
        let children = cue.isGroup ? workspace.childCount(for: cue.id) : 0
        return HStack(spacing: 6) {
            if cue.isGroup {
                Button {
                    workspace.toggleGroupExpanded(cue.id)
                } label: {
                    Image(systemName: collapsed ? "chevron.right" : "chevron.down")
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(.secondary)
                        .frame(width: 14, height: 14)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel(collapsed ? "Expand group" : "Collapse group")
                .help(collapsed ? "Expand group" : "Collapse group")
            }
            Image(systemName: symbol)
                .foregroundStyle(cue.color.tint)
                .frame(width: 16)
                .accessibilityLabel(iconTitle)
                .help(iconTitle)
            if cue.flagged { Image(systemName: "flag.fill").accessibilityLabel("Flagged") }
            if cue.broken {
                Image(systemName: "exclamationmark.triangle")
                    .foregroundStyle(.orange)
                    .accessibilityLabel(brokenLabel)
            } else if !cue.warnings.isEmpty {
                Image(systemName: "wrench.and.screwdriver")
                    .foregroundStyle(.yellow)
                    .accessibilityLabel("Configuration warning")
                    .help(cue.warnings.joined(separator: "\n"))
            }
            if cue.isGroup {
                GroupModeBadge(mode: cue.groupMode, showsTitle: false)
            }
            if let key = cue.hotkey {
                Text(hotkeyLabel(key))
                    .font(.caption2.monospaced())
                    .foregroundStyle(.secondary)
            }
            Text(workspace.displayName(for: cue))
                .foregroundStyle(workspace.armed(cue) ? Color.primary : Color.secondary)
                .lineLimit(1)
                .truncationMode(.middle)
            if collapsed && children > 0 {
                Text("(\(children))")
                    .font(.caption2.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .accessibilityLabel("\(children) hidden child cues")
            }
        }
        .font(.system(size: fontSize))
        .padding(.leading, CGFloat(cue.depth) * 12)
    }

    private func hotkeyLabel(_ value: String) -> String {
        switch value {
        case " ": return "Space"
        case "\r": return "Return"
        case "\t": return "Tab"
        case "\u{1b}": return "Esc"
        case "\u{F700}": return "↑"
        case "\u{F701}": return "↓"
        case "\u{F702}": return "←"
        case "\u{F703}": return "→"
        default: return value.uppercased()
        }
    }

    private func continueCell(_ cue: CueDto) -> some View {
        let locked = workspace.sequenceLocked(cue)
        let disabled = locked || workspace.showMode
        return Button {
            workspace.updateEditable(cue.id) { $0.continueMode = $0.continueMode.next }
        } label: {
            Image(systemName: cue.continueMode.symbol)
                .foregroundStyle(disabled ? Color.secondary.opacity(0.55) : Color.primary)
                .frame(maxWidth: .infinity, alignment: .center)
                .contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .disabled(disabled)
        .help(locked
              ? "Timeline and Playlist groups control their children; Continue is ignored."
              : "Continue: \(cue.continueMode.title). Click to change.")
        .accessibilityLabel("Continue")
        .accessibilityValue(cue.continueMode.title)
    }

    private func target(for cue: CueDto) -> String {
        switch cue.kind {
        case .audio, .network, .midi:
            return cue.summary
        case .fade, .control:
            guard let targetID = workspace.snapshot.targetOverrides[cue.id] ?? cue.targetCueId else { return "No target" }
            guard let targetCue = workspace.snapshot.cues.first(where: { $0.id == targetID }) else { return "Missing cue" }
            if cue.kind == .fade { return targetCue.number }
            return "\(String(describing: cue.controlAction).capitalized) → \(targetCue.displayName)"
        case .group: return cue.summary
        case .wait, .memo:
            return ""
        }
    }

    private func timing(_ seconds: Double) -> some View {
        TimingText(seconds: seconds, fontSize: fontSize)
    }
}

/// One row's reorder and file drop target. Highlighting is shared so only the hovered row
/// tints. A Group row also accepts audio files as children.
private struct CueRowDropTarget: ViewModifier {
    @ObservedObject var workspace: ShowWorkspace
    let cue: CueDto
    let dragIDs: [String]
    let acceptsFiles: Bool
    @Binding var highlighted: String?

    func body(content: Content) -> some View {
        Group {
            if acceptsFiles {
                content
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
                    .contentShape(Rectangle())
                    .dropDestination(for: URL.self) { urls, _ in
                        let handled = workspace.handleDroppedItems(
                            urls,
                            ontoCueID: cue.id,
                            source: .cueList
                        )
                        highlighted = nil
                        return handled
                    } isTargeted: { targeted in
                        update(targeted)
                    }
            } else {
                content
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
                    .contentShape(Rectangle())
            }
        }
        .draggable(CueDragPayload(ids: dragIDs)) {
            Text(verbatim: cue.displayName)
        }
        .dropDestination(for: CueDragPayload.self) { payloads, _ in
            let handled = workspace.moveSelection(Set(payloads.flatMap(\.ids)), onto: cue.id)
            highlighted = nil
            return handled
        } isTargeted: { targeted in
            update(targeted)
        }
        .background(highlighted == cue.id ? Color.accentColor.opacity(0.18) : Color.clear)
    }

    private func update(_ targeted: Bool) {
        if targeted {
            highlighted = cue.id
        } else if highlighted == cue.id {
            highlighted = nil
        }
    }
}

/// Monospaced timing label shared by the table cells and the Post-Wait column.
private struct TimingText: View {
    let seconds: Double
    let fontSize: CGFloat

    var body: some View {
        Text(seconds == 0 ? "-" : "\(seconds.formatted(.number.precision(.fractionLength(0...2)))) s")
            .monospacedDigit()
            .font(.system(size: fontSize))
    }
}

/// Pre-Wait cell. Observes only its own cue's progress so 10 Hz ticks re-render this cell
/// instead of the whole cue-list body.
private struct PreWaitCell: View {
    @ObservedObject var progress: RunningModel.CueProgress
    let cue: CueDto
    let showsRemaining: Bool
    let fontSize: CGFloat

    var body: some View {
        let live = progress.state.flatMap { $0.phase == .preWait && $0.progress >= 0 ? $0 : nil }
        let fraction = live.map { min(max($0.progress, 0), 1) }
        let seconds: Double = {
            guard let fraction else { return cue.preWaitSecs }
            return showsRemaining
                ? cue.preWaitSecs * (1 - fraction)
                : cue.preWaitSecs * fraction
        }()
        return TimingText(seconds: seconds, fontSize: fontSize)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .trailing)
            .background(alignment: .leading) {
                if let fraction {
                    TimingProgressFill(fraction: fraction, paused: live?.paused ?? false)
                }
            }
    }
}

/// Duration/Remaining cell. A running cue fills the cell from the leading edge with a
/// blue progress wash; the text stays on top and the fill replaces the old bottom rule.
private struct DurationCell: View {
    @ObservedObject var progress: RunningModel.CueProgress
    let cue: CueDto
    let total: Double
    let showsRemaining: Bool
    let fontSize: CGFloat

    var body: some View {
        let live = progress.state.flatMap { $0.phase == .action && $0.progress >= 0 ? $0 : nil }
        let fraction = live.map { min(max($0.progress, 0), 1) }
        let seconds: Double = {
            guard let fraction, total > 0 else { return total }
            return showsRemaining ? total * (1 - fraction) : total * fraction
        }()
        return Group {
            if cue.looping { Text("∞") }
            else { TimingText(seconds: seconds, fontSize: fontSize) }
        }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .trailing)
            .background(alignment: .leading) {
                if let fraction {
                    TimingProgressFill(fraction: fraction, paused: live?.paused ?? false)
                }
            }
            .accessibilityValue(live.map {
                showsRemaining
                    ? "\(max(0, total - total * $0.progress).formatted(.number.precision(.fractionLength(0...1)))) seconds remaining"
                    : $0.progress.formatted(.percent)
            } ?? "")
    }
}

/// Full-height progress wash behind a timing label. Blue while running, dimmed when paused.
private struct TimingProgressFill: View {
    let fraction: Double
    let paused: Bool

    var body: some View {
        GeometryReader { geometry in
            Rectangle()
                .fill(paused ? Color.secondary.opacity(0.28) : Color.accentColor.opacity(0.4))
                .frame(width: geometry.size.width * min(max(fraction, 0), 1))
        }
        .accessibilityHidden(true)
    }
}
