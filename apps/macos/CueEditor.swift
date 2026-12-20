import AppKit
import Combine
import SwiftUI
import UniformTypeIdentifiers

extension Notification.Name {
    static let fineQEditorNextTab = Notification.Name("fineq.editor.nextTab")
    static let fineQEditorPreviousTab = Notification.Name("fineq.editor.previousTab")
}

extension ColorDto {
    var tint: Color {
        switch self {
        case .none: .secondary
        case .red: .red
        case .orange: .orange
        case .yellow: .yellow
        case .green: .green
        case .cyan: .cyan
        case .blue: .blue
        case .purple: .purple
        case .pink: .pink
        }
    }
}

@MainActor
struct TargetCueChoice: Identifiable, Equatable {
    let id: String?
    let title: String
}

/// A native pop-up button that fills the inspector's content column. SwiftUI's menu Picker
/// collapses to its intrinsic width on macOS; NSPopUpButton stretches and keeps the full
/// cue number and name readable.
struct TargetCuePicker: NSViewRepresentable {
    @Binding var selection: String?
    let choices: [TargetCueChoice]
    let help: String

    func makeCoordinator() -> Coordinator { Coordinator(self) }

    func makeNSView(context: Context) -> NSPopUpButton {
        let button = NSPopUpButton(frame: .zero, pullsDown: false)
        button.target = context.coordinator
        button.action = #selector(Coordinator.selectionChanged(_:))
        button.setContentHuggingPriority(.defaultLow, for: .horizontal)
        button.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        return button
    }

    func updateNSView(_ button: NSPopUpButton, context: Context) {
        context.coordinator.parent = self
        let titles = choices.map(\.title)
        if button.itemTitles != titles {
            button.removeAllItems()
            button.addItems(withTitles: titles)
        }
        if let index = choices.firstIndex(where: { $0.id == selection }) {
            button.selectItem(at: index)
        } else if !choices.isEmpty {
            button.selectItem(at: 0)
        }
        button.toolTip = help
        button.setAccessibilityLabel("Target")
        button.setAccessibilityValue(button.titleOfSelectedItem ?? "")
    }

    final class Coordinator: NSObject {
        var parent: TargetCuePicker

        init(_ parent: TargetCuePicker) {
            self.parent = parent
        }

        @objc func selectionChanged(_ sender: NSPopUpButton) {
            let index = sender.indexOfSelectedItem
            guard parent.choices.indices.contains(index) else { return }
            parent.selection = parent.choices[index].id
        }
    }
}

@MainActor
struct CueEditor: View {
    @ObservedObject var workspace: ShowWorkspace
    let cue: CueDto
    var readOnly: Bool = false
    @Environment(\.openWindow) private var openWindow
    @FocusState private var focusedField: CueEditorField?
    @State private var selectedPage = "Basics"
    @State private var selectedEnvelopeIndex: Int?
    @State private var devices: [String: String] = [:]

    private var page: String {
        let available = ["Basics", "Triggers"] + pages
        return available.contains(selectedPage) ? selectedPage : "Basics"
    }

    private var pages: [String] {
        switch cue.kind {
        case .audio: ["I/O", "Time & Loops", "Levels", "Trim"]
        case .fade: ["Curve", "Levels"]
        case .group:
            ["Mode", cue.groupMode == .timeline ? "Timeline" : cue.groupMode == .playlist ? "Playlist" : "Children"]
        case .midi, .network, .control: ["Settings"]
        case .wait, .memo: []
        }
    }

    private var secondTriggerChoices: [SecondTriggerDto] {
        var choices: [SecondTriggerDto] = [.doNothing, .panic, .stop, .hardStop, .hardStopAndRestart, .devamp]
        if cue.kind == .group && cue.groupMode == .playlist {
            choices += [.playNext, .playPrevious]
        }
        return choices
    }

    private func updateCurrent(_ change: (inout CueDto) -> Void) {
        guard workspace.selectedCueID == cue.id,
              var current = workspace.snapshot.cues.first(where: { $0.id == cue.id }) else { return }
        change(&current)
        guard current != workspace.snapshot.cues.first(where: { $0.id == cue.id }) else { return }
        if !workspace.core.updateCue(dto: current) {
            workspace.outputError = "Cue numbers must be non-empty and unique."
        }
        workspace.refresh()
    }

    private func field<T: Equatable>(_ key: WritableKeyPath<CueDto, T>) -> Binding<T> {
        Binding(get: { cue[keyPath: key] }, set: { value in
            guard workspace.selectedCueID == cue.id,
                  var current = workspace.snapshot.cues.first(where: { $0.id == cue.id }),
                  current[keyPath: key] != value else { return }
            current[keyPath: key] = value
            if !workspace.core.updateCue(dto: current) {
                workspace.outputError = "Cue numbers must be non-empty and unique."
            }
            workspace.refresh()
        })
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                ForEach(["Basics", "Triggers"] + pages, id: \.self) { tab($0) }
                Spacer()
                if readOnly {
                    Label("Read-only", systemImage: "lock.fill")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .padding(.trailing, 10)
                        .accessibilityLabel("Read-only in Show Mode")
                }
                if [.audio, .fade, .network, .midi].contains(cue.kind) {
                    let running = workspace.snapshot.running.first { $0.cueId == cue.id }
                    let active = running != nil
                    let auditioning = running?.audition == true
                    Button {
                        if cue.kind == .audio {
                            workspace.audition(cue.id)
                        } else if active {
                            workspace.core.stopCue(cueId: cue.id)
                        } else {
                            workspace.preview(cue.id)
                        }
                        workspace.refresh()
                    } label: {
                        Label(
                            dropoutLabel(active: active, auditioning: auditioning),
                            systemImage: active ? "stop.fill" : "play.fill"
                        )
                    }
                    .help(cue.kind == .audio
                          ? "Audition on the audition device (⌥V); a second press stops it"
                          : "Uses live outputs, skipping pre-wait and continuation")
                    .disabled(!active && (!workspace.armed(cue) || cue.broken || workspace.snapshot.panicking))
                    .padding(.trailing, 12)
                }
                if cue.broken {
                    let message: String = switch cue.kind {
                    case .audio: "No audio file"
                    case .group: "A child cue is broken"
                    case .fade where cue.targetCueId != nil && !cue.fadeLevelEnabled: "No fade levels"
                    default: "Check target"
                    }
                    Label(message, systemImage: "exclamationmark.triangle")
                        .foregroundStyle(.orange)
                        .padding(.trailing, 10)
                }
                Button {
                    toggleInspectorWindow { openWindow(id: "inspector") }
                } label: {
                    Image(systemName: "arrow.up.forward.square")
                        .font(.system(size: 13))
                        .foregroundStyle(.secondary)
                        .frame(width: 28, height: 30)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help("Open or close the floating Cue Inspector window")
                .accessibilityLabel("Toggle floating Cue Inspector")
                .padding(.trailing, 4)
            }
            .background(.black.opacity(0.06))
            Divider()
            if page != "Basics" {
                ScrollView {
                    settings
                        .padding(.horizontal, 18)
                        .padding(.vertical, 14)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .disabled(readOnly)
            } else {
                HStack(alignment: .top, spacing: 18) {
                    timing.frame(width: 196)
                    Divider()
                    content
                    Divider()
                    options.frame(width: 132, alignment: .leading)
                }
                .padding(.horizontal, 18)
                .padding(.vertical, 14)
                .disabled(readOnly)
            }
        }
        .controlSize(.small)
        .font(.system(size: 12))
        .task(id: workspace.focusNameID) {
            guard workspace.focusNameID == cue.id else { return }
            selectedPage = "Basics"
            await Task.yield()
            guard !Task.isCancelled else { return }
            focusedField = .name
            workspace.focusNameID = nil
        }
        .task(id: workspace.focusField.map { "\($0.cueID):\($0.field)" }) {
            guard let request = workspace.focusField, request.cueID == cue.id else { return }
            selectedPage = "Basics"
            await Task.yield()
            guard !Task.isCancelled else { return }
            focusedField = request.field
            workspace.focusField = nil
        }
        .onReceive(NotificationCenter.default.publisher(for: .fineQEditorNextTab)) { _ in
            cycleTab(1)
        }
        .onReceive(NotificationCenter.default.publisher(for: .fineQEditorPreviousTab)) { _ in
            cycleTab(-1)
        }
        .onChange(of: cue.id) { _ in selectedEnvelopeIndex = nil }
    }

    private func cycleTab(_ delta: Int) {
        let available = ["Basics", "Triggers"] + pages
        guard !available.isEmpty else { return }
        let current = available.firstIndex(of: page) ?? 0
        selectedPage = available[(current + delta + available.count) % available.count]
    }

    private func dropoutLabel(active: Bool, auditioning: Bool) -> String {
        if active { return auditioning ? "Stop Audition" : "Stop" }
        switch cue.kind {
        case .audio: return "Audition"
        case .network, .midi: return "Send Message"
        default: return "Preview"
        }
    }

    private func tab(_ title: String) -> some View {
        Button { selectedPage = title } label: {
            Text(title)
                .font(.system(size: 13))
                .fontWeight(page == title ? .semibold : .regular)
                .foregroundStyle(page == title ? .primary : .secondary)
                .padding(.horizontal, 15)
                .frame(height: 30)
                .background(page == title ? Color(nsColor: .windowBackgroundColor) : .clear)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel("\(title) tab")
        .accessibilityValue(page == title ? "Selected" : "Not selected")
        .accessibilityHint("Use Command Left Arrow or Command Right Arrow to change tabs")
        .accessibilityAddTraits(page == title ? .isSelected : [])
        .overlay(alignment: .trailing) { Divider() }
    }

    private func row<Content: View>(_ label: String, width: CGFloat = 68,
                                    @ViewBuilder content: () -> Content) -> some View {
        HStack(spacing: 6) {
            Text(label + ":").foregroundStyle(.secondary).frame(width: width, alignment: .trailing)
            content().labelsHidden().font(.system(size: 13)).frame(maxWidth: .infinity)
        }
        .frame(height: 22)
    }

    private var timing: some View {
        let locked = workspace.sequenceLocked(cue)
        return VStack(spacing: 10) {
            row("Number") {
                TextField("Number", text: field(\.number))
                    .focused($focusedField, equals: .number)
            }
            row("Duration") {
                if cue.kind == .wait || cue.kind == .fade {
                    TimeField(label: "Duration", seconds: field(\.durationSecs))
                        .focused($focusedField, equals: .duration)
                } else {
                    let length = workspace.duration(cue)
                    Text(cue.looping ? "∞" : length > 0 ? TimeField.format(length) : "-")
                        .foregroundStyle(.secondary)
                }
            }
            row("Pre-Wait") {
                TimeField(label: "Pre-Wait", seconds: field(\.preWaitSecs))
                    .focused($focusedField, equals: .preWait)
            }
            row("Post-Wait") {
                if cue.kind == .wait {
                    Text(TimeField.format(cue.durationSecs)).foregroundStyle(.secondary)
                } else {
                    TimeField(label: "Post-Wait", seconds: field(\.postWaitSecs))
                        .focused($focusedField, equals: .postWait)
                        .disabled(cue.continueMode != .autoContinue || locked)
                        .help(locked
                              ? "Post-Wait is ignored inside Timeline and Playlist groups."
                              : "Used when Continue is Auto-continue.")
                }
            }
            row("Continue") {
                Picker("Continue", selection: field(\.continueMode)) {
                    Text("Do not continue").tag(ContinueDto.doNotContinue)
                    Text("Auto-continue").tag(ContinueDto.autoContinue)
                    Text("Auto-follow").tag(ContinueDto.autoFollow)
                }
                .disabled(locked)
                .help(locked
                      ? "Timeline and Playlist groups sequence their children; Continue is ignored."
                      : "Controls whether GO moves on after this cue finishes.")
            }
        }
        .multilineTextAlignment(.center)
        .monospacedDigit()
    }

    private var content: some View {
        VStack(spacing: 10) {
            row("Name", width: 48) {
                TextField(workspace.autoFadeName(for: cue) ?? cue.kind.icon.title, text: field(\.name))
                    .focused($focusedField, equals: .name)
                    .accessibilityLabel("Name")
            }
            if [.audio, .control, .fade, .network].contains(cue.kind) {
                targetRow(cue.kind == .network ? "OSC" : "Target")
                    .focused($focusedField, equals: .target)
            }
            HStack(alignment: .top, spacing: 6) {
                Text("Notes:").foregroundStyle(.secondary).frame(width: 48, alignment: .trailing)
                TextEditor(text: field(\.notes))
                    .focused($focusedField, equals: .notes)
                    .accessibilityLabel("Notes")
                    .padding(3)
                    .background(Color(nsColor: .textBackgroundColor))
                    .clipShape(RoundedRectangle(cornerRadius: 4))
                    .overlay { RoundedRectangle(cornerRadius: 4).strokeBorder(.secondary.opacity(0.4)) }
            }
        }
    }

    /// The target row gets a wider label column so "Target:" is never truncated, and the
    /// picker stretches across the inspector instead of collapsing to its intrinsic width.
    private func targetRow(_ label: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(label + ":").foregroundStyle(.secondary).frame(width: 48, alignment: .trailing)
            target
                .labelsHidden()
                .font(.system(size: 13))
                .frame(maxWidth: .infinity, alignment: .leading)
        }
        .frame(minHeight: 22)
    }

    @ViewBuilder private var target: some View {
        switch cue.kind {
        case .audio:
            HStack {
                Button {
                    let panel = NSOpenPanel()
                    panel.allowedContentTypes = [.audio]
                    if panel.runModal() == .OK, let url = panel.url {
                        field(\.filePath).wrappedValue = url.path
                    }
                } label: {
                    Text(cue.filePath.map { NSString(string: $0).abbreviatingWithTildeInPath } ?? "Choose Audio…")
                        .truncationMode(.middle).lineLimit(1)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                .help(cue.filePath ?? "Choose audio file")
                if let path = cue.filePath {
                    Button { field(\.filePath).wrappedValue = nil } label: {
                        Label("Clear file", systemImage: "xmark.circle")
                    }
                    Button { NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: path)]) } label: {
                        Label("Show in Finder", systemImage: "magnifyingglass.circle")
                    }
                }
            }
            .labelStyle(.iconOnly)
        case .network:
            TextField("OSC address", text: field(\.oscAddress))
        default:
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 4) {
                    TargetCuePicker(
                        selection: field(\.targetCueId),
                        choices: targetChoices,
                        help: cue.kind == .fade
                            ? "Fades can target audio cues and groups."
                            : "Choose the cue this control operates on."
                    )
                    if cue.kind == .fade, let targetID = cue.targetCueId {
                        Button { field(\.targetCueId).wrappedValue = nil } label: {
                            Label("Clear target", systemImage: "xmark.circle")
                        }
                        .help("Clear target cue.")
                        Button { workspace.selectedCueID = targetID } label: {
                            Label("Jump to target", systemImage: "magnifyingglass.circle")
                        }
                        .help("Jump to target cue.")
                        .disabled(!workspace.snapshot.cues.contains(where: { $0.id == targetID }))
                    }
                }
                .labelStyle(.iconOnly)
                if cue.kind == .fade {
                    Text("Audio and group cues only")
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                }
            }
        }
    }

    private var targetChoices: [TargetCueChoice] {
        var choices = [TargetCueChoice(id: nil, title: "None")]
        if let id = cue.targetCueId, !workspace.snapshot.cues.contains(where: { $0.id == id }) {
            choices.append(TargetCueChoice(id: id, title: "Missing cue"))
        }
        choices += workspace.targetCandidates(for: cue).map { item in
            TargetCueChoice(id: item.id, title: "\(item.number)  \(item.displayName)")
        }
        return choices
    }

    private var options: some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(spacing: 6) {
                Text("Color:").foregroundStyle(.secondary)
                Menu {
                    Picker("Color", selection: field(\.color)) {
                        ForEach([ColorDto.none, .red, .orange, .yellow, .green, .cyan, .blue, .purple, .pink], id: \.self) {
                            Text(String(describing: $0).capitalized).tag($0)
                        }
                    }.pickerStyle(.inline)
                } label: {
                    Image(systemName: cue.color == .none ? "circle" : "circle.fill")
                        .foregroundStyle(cue.color.tint)
                        .font(.system(size: 15))
                }
                .menuStyle(.borderlessButton)
                .fixedSize()
                .accessibilityLabel("Cue color")
            }.frame(height: 22)
            Toggle("Flagged", isOn: field(\.flagged)).frame(height: 22)
            Toggle("Armed", isOn: field(\.armed)).frame(height: 22)
            Toggle("Auto-load", isOn: field(\.autoLoad))
                .frame(height: 22)
                .help("Load this cue whenever it becomes the standby cue.")
            Toggle("Skip if disarmed", isOn: field(\.skipIfDisarmed))
                .frame(height: 22)
                .help("When disarmed, remove this cue from the sequence entirely instead of only muting its action.")
            if let armed = workspace.snapshot.armOverrides[cue.id] {
                Text(armed ? "Armed by cue" : "Disarmed by cue")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
    }

    @ViewBuilder private var settings: some View {
        if page == "Triggers" {
            triggersSettings
        } else if cue.kind == .network {
            OscInspector(cue: cue, host: field(\.oscHost), port: field(\.oscPort),
                         address: field(\.oscAddress), arguments: field(\.arguments))
        } else if cue.kind == .midi {
            MidiInspector(destination: field(\.midiDestination), command: field(\.midiCommand),
                          channel: field(\.channel), first: field(\.byteOne), second: field(\.byteTwo),
                          number: field(\.mscNumber))
        } else if cue.kind == .group && page == "Playlist" {
            playlistSettings
        } else if cue.kind == .group && (page == "Timeline" || page == "Children") {
            VStack(alignment: .leading, spacing: 12) {
                if page == "Timeline" {
                    GroupTimelineStrip(workspace: workspace, children: groupChildrenList)
                    Divider()
                }
                groupChildren
            }
        } else {
            cueSettings
        }
    }

    private var triggersSettings: some View {
        QLabTwoColumn {
            VStack(alignment: .leading, spacing: 12) {
                qlabRow("Hotkey Trigger", width: 102) {
                    TriggerCaptureField(
                        trigger: Binding(
                            get: { cue.hotkey },
                            set: { field(\.hotkey).wrappedValue = $0?.lowercased() }
                        ),
                        placeholder: "Record Key",
                        allowsModifiers: false,
                        conflictMessage: { candidate in
                            if candidate == " " { return "Space is reserved for GO." }
                            if candidate == "\u{1b}" { return "Escape is reserved for Panic." }
                            if candidate == "\t" { return "Tab moves keyboard focus; choose another key." }
                            if workspace.snapshot.cues.contains(where: {
                                $0.id != cue.id && ($0.hotkey ?? "").lowercased() == candidate.lowercased()
                            }) {
                                return "That key is already assigned to another cue."
                            }
                            return nil
                        }
                    )
                    .frame(maxWidth: 220)
                }

                qlabRow("OSC Trigger", width: 102) {
                    HStack(spacing: 8) {
                        Toggle("Listen", isOn: Binding(get: {
                            workspace.oscEnabled
                        }, set: {
                            workspace.setOSCEnabled($0)
                        }))
                        .labelsHidden()
                        .help("Listen for OSC on 127.0.0.1:\(workspace.snapshot.oscListenPort) (this session)")
                        .accessibilityLabel("Listen for OSC on port \(workspace.snapshot.oscListenPort)")
                        TextField("/trigger/address", text: Binding(get: { cue.oscTrigger ?? "" }, set: {
                            field(\.oscTrigger).wrappedValue = $0.isEmpty ? nil : $0
                        }))
                        .labelsHidden()
                        .font(.system(size: 12, design: .monospaced))
                        .frame(maxWidth: 220)
                    }
                }

                qlabRow("MIDI Trigger", width: 102, alignment: .top) {
                    VStack(alignment: .leading, spacing: 6) {
                        HStack(spacing: 8) {
                            Toggle("Enable trigger", isOn: Binding(get: { cue.midiTrigger != nil }, set: {
                                field(\.midiTrigger).wrappedValue = $0 ? 60 : nil
                            }))
                            .labelsHidden()
                            .accessibilityLabel("Enable MIDI trigger")
                            if let number = cue.midiTrigger {
                                Picker("Message", selection: field(\.triggerCc)) {
                                    Text("Note On").tag(false)
                                    Text("Control Change").tag(true)
                                }
                                .labelsHidden()
                                .frame(width: 130)
                                HStack(spacing: 3) {
                                    Text("Ch").font(.caption).foregroundStyle(.secondary)
                                    TextField("Ch", value: field(\.triggerChannel), format: .number)
                                        .labelsHidden()
                                        .multilineTextAlignment(.center)
                                        .monospacedDigit()
                                        .frame(width: 34)
                                    Stepper("Channel", value: field(\.triggerChannel), in: 1...16)
                                        .labelsHidden()
                                }
                                HStack(spacing: 3) {
                                    Text(cue.triggerCc ? "CC" : "Note").font(.caption).foregroundStyle(.secondary)
                                    TextField("Num", value: Binding(get: { number }, set: {
                                        field(\.midiTrigger).wrappedValue = $0
                                    }), format: .number)
                                        .labelsHidden()
                                        .multilineTextAlignment(.center)
                                        .monospacedDigit()
                                        .frame(width: 38)
                                    Stepper("Number", value: Binding(get: { number }, set: {
                                        field(\.midiTrigger).wrappedValue = $0
                                    }), in: 0...127)
                                        .labelsHidden()
                                }
                            } else {
                                Text("Off")
                                    .font(.caption)
                                    .foregroundStyle(.tertiary)
                            }
                        }
                        Toggle("Listen for MIDI input (this session)", isOn: Binding(get: { workspace.midiEnabled }, set: {
                            workspace.midiEnabled = workspace.input.listenMIDI($0)
                        }))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    }
                }

                Text("OSC port 127.0.0.1:\(workspace.snapshot.oscListenPort) · Listeners apply to this session; assignments save with the show.")
                    .font(.caption)
                    .foregroundStyle(.tertiary)
                    .padding(.leading, 110)
            }
        } right: {
            VStack(alignment: .leading, spacing: 12) {
                Text("When running:")
                    .foregroundStyle(.secondary)

                HStack(spacing: 8) {
                    Text("Second trigger:")
                        .foregroundStyle(.secondary)
                    Picker("Second trigger", selection: field(\.secondTriggerAction)) {
                        ForEach(secondTriggerChoices, id: \.self) { action in
                            Text(action.title).tag(action)
                        }
                    }
                    .labelsHidden()
                    .frame(maxWidth: 190)
                }

                Toggle("Second trigger on release (Hotkey, MIDI Note On)",
                       isOn: field(\.secondTriggerOnRelease))

                Text("Applies when a start signal arrives while this cue is already running.")
                    .font(.caption)
                    .foregroundStyle(.tertiary)
            }
        }
    }

    private var playlistSettings: some View {
        QLabTwoColumn {
            VStack(alignment: .leading, spacing: 10) {
                Toggle("Auto-shuffle on load or start", isOn: field(\.shuffle))
                Toggle("Loop until stopped", isOn: field(\.loopPlaylist))
                Toggle("Crossfade between children", isOn: field(\.crossfade))
                if cue.crossfade {
                    qlabRow("Crossfade", width: 76) {
                        TimeField(label: "Crossfade", seconds: field(\.crossfadeSecs))
                            .frame(width: 110)
                    }
                    qlabRow("Fade out", width: 76) {
                        Picker("Fade out curve", selection: field(\.crossfadeFadeOutCurve)) {
                            ForEach([CurveDto.linear, .equalPower, .logarithmic, .sCurve], id: \.self) { curve in
                                Text(curve.title).tag(curve)
                            }
                        }
                        .labelsHidden()
                        .frame(maxWidth: 180)
                    }
                    qlabRow("Fade in", width: 76) {
                        Picker("Fade in curve", selection: field(\.crossfadeFadeInCurve)) {
                            ForEach([CurveDto.linear, .equalPower, .logarithmic, .sCurve], id: \.self) { curve in
                                Text(curve.title).tag(curve)
                            }
                        }
                        .labelsHidden()
                        .frame(maxWidth: 180)
                    }
                    if crossfadeIssues.isEmpty {
                        Text("Every known child is at least as long as the crossfade.")
                            .font(.caption)
                            .foregroundStyle(.tertiary)
                    } else {
                        VStack(alignment: .leading, spacing: 3) {
                            Label("The crossfade is longer than some children.", systemImage: "exclamationmark.triangle")
                                .foregroundStyle(.orange)
                            ForEach(crossfadeIssues, id: \.cue.id) { issue in
                                Text("\(issue.cue.number) \(issue.cue.displayName) lasts \(TimeField.format(issue.duration)).")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }
                        .accessibilityElement(children: .combine)
                        .accessibilityLabel("Crossfade warning")
                    }
                }
                Button("Reset to QLab defaults") { resetPlaylistSettings() }
                    .help("Shuffle off, loop off, crossfade off, 3 s S-curves")
                    .padding(.top, 4)
            }
        } right: {
            VStack(alignment: .leading, spacing: 10) {
                groupPlaylistOrder
                Divider()
                groupChildren
            }
        }
    }

    private var groupChildrenList: [CueDto] {
        workspace.snapshot.cues.filter { $0.parentId == cue.id }
    }

    /// Active or cached shuffle order for a Playlist group, including which children are
    /// playing and which are fading out after their successor started (crossfade overlap).
    private var groupPlaylistOrder: some View {
        let running = workspace.snapshot.running.first { $0.cueId == cue.id }
        let cached = workspace.snapshot.shuffleOrders[cue.id] ?? []
        let order = (running?.playlistOrder.isEmpty == false ? running?.playlistOrder : nil) ?? cached
        let fading = Set(running?.fadingOut ?? [])
        let active = Set(workspace.snapshot.running.map(\.cueId))
        return VStack(alignment: .leading, spacing: 5) {
            HStack(spacing: 6) {
                Text(running != nil ? "Active playlist order" : "Shuffled order")
                    .font(.subheadline.weight(.semibold))
                if cue.shuffle {
                    Image(systemName: "shuffle")
                        .foregroundStyle(.secondary)
                        .accessibilityLabel("Shuffle is on")
                }
                if cue.loopPlaylist {
                    Image(systemName: "repeat")
                        .foregroundStyle(.secondary)
                        .accessibilityLabel("Loop is on")
                }
                Spacer(minLength: 0)
            }
            if order.isEmpty {
                Text(cue.shuffle
                     ? "A new shuffled order is chosen when the playlist starts."
                     : "Children play in list order; shuffle is off.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                ForEach(Array(order.enumerated()), id: \.element) { index, id in
                    let child = workspace.snapshot.cues.first { $0.id == id }
                    HStack(spacing: 6) {
                        Text("\(index + 1).").monospacedDigit().foregroundStyle(.secondary).frame(width: 20, alignment: .trailing)
                        Text(child.map { "\($0.number)  \($0.displayName)" } ?? "Missing cue")
                            .lineLimit(1)
                            .foregroundStyle(active.contains(id) ? Color.primary : Color.secondary)
                        if fading.contains(id) {
                            Text("fading out")
                                .font(.caption2)
                                .padding(.horizontal, 5)
                                .background(.quaternary, in: Capsule())
                        } else if running != nil, active.contains(id) {
                            Text("playing")
                                .font(.caption2)
                                .padding(.horizontal, 5)
                                .background(Color.accentColor.opacity(0.18), in: Capsule())
                        }
                        Spacer(minLength: 0)
                    }
                    .accessibilityElement(children: .combine)
                }
            }
        }
    }

    private var crossfadeIssues: [(cue: CueDto, duration: Double)] {
        guard cue.crossfade, cue.crossfadeSecs > 0 else { return [] }
        return groupChildrenList.compactMap { child in
            let duration = workspace.duration(child)
            guard duration > 0, duration < cue.crossfadeSecs else { return nil }
            return (cue: child, duration: duration)
        }
    }

    private func resetPlaylistSettings() {
        workspace.updateEditable(cue.id) { group in
            group.shuffle = false
            group.loopPlaylist = false
            group.crossfade = false
            group.crossfadeSecs = 3
            group.crossfadeFadeOutCurve = .sCurve
            group.crossfadeFadeInCurve = .sCurve
        }
    }

    private var groupChildren: some View {
        let children = groupChildrenList
        return VStack(alignment: .leading, spacing: 8) {
            Menu("Add Child Cue") {
                ForEach([KindDto.audio, .fade, .group, .wait, .control, .network, .midi, .memo], id: \.self) { kind in
                    Button(kind.icon.title) {
                        _ = workspace.core.addChild(parent: cue.id, kind: kind)
                        workspace.collapsedGroupIDs.remove(cue.id)
                        workspace.refresh()
                    }
                }
            }.fixedSize()
            Text(groupChildrenHelp)
                .font(.caption)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            ForEach(Array(children.enumerated()), id: \.element.id) { index, child in
                HStack(spacing: 6) {
                    Text("\(index + 1)").monospacedDigit().foregroundStyle(.secondary).frame(width: 18)
                    Button("\(child.number)  \(child.displayName)") { workspace.selectedCueID = child.id }
                        .buttonStyle(.link).frame(width: 190, alignment: .leading)
                    Text("Pre-Wait")
                    TimeField(label: "Pre-Wait", seconds: Binding(get: { child.preWaitSecs }, set: { seconds in
                        var updated = child
                        updated.preWaitSecs = seconds
                        _ = workspace.core.updateCue(dto: updated)
                        workspace.refresh()
                    })).frame(width: 96)
                    Text(child.summary).foregroundStyle(.secondary).lineLimit(1)
                    Spacer(minLength: 0)
                    Button {
                        workspace.core.moveCue(cueId: child.id, delta: -1)
                        workspace.refresh()
                    } label: { Label("Move up", systemImage: "chevron.up") }
                        .labelStyle(.iconOnly).disabled(index == 0)
                    Button {
                        workspace.core.moveCue(cueId: child.id, delta: 1)
                        workspace.refresh()
                    } label: { Label("Move down", systemImage: "chevron.down") }
                        .labelStyle(.iconOnly).disabled(index == children.count - 1)
                    Button {
                        workspace.moveOutOfGroup([child.id])
                    } label: { Label("Move out of group", systemImage: "arrow.up.left.square") }
                        .labelStyle(.iconOnly)
                        .help("Move out of group")
                        .disabled(!workspace.snapshot.running.isEmpty)
                }
            }
        }
    }

    private var groupChildrenHelp: String {
        switch cue.groupMode {
        case .timeline:
            return "Each child starts at the group's start plus its own Pre-Wait. Timeline children ignore Continue and Post-Wait."
        case .playlist:
            return "Children play in list order. Playlist children ignore Continue and Post-Wait."
        case .startFirstAndEnter:
            return "Starts the first child, then enters the group so you can GO through the remaining children."
        case .startFirstAndGoToNext:
            return "Starts the first child, then moves the playhead to the next cue."
        case .random:
            return "Starts each armed child once in random order before repeating."
        }
    }

    private func matrixCell(_ row: Int, _ column: Int) -> Binding<Float> {
        Binding(
            get: {
                guard cue.levelMatrix.indices.contains(row),
                      cue.levelMatrix[row].indices.contains(column) else { return -96 }
                return cue.levelMatrix[row][column]
            },
            set: { value in
                guard cue.levelMatrix.indices.contains(row),
                      cue.levelMatrix[row].indices.contains(column) else { return }
                var matrix = cue.levelMatrix
                matrix[row][column] = value
                field(\.levelMatrix).wrappedValue = matrix
            }
        )
    }

    private func setMatrix(_ matrix: [[Float]]) {
        field(\.levelMatrix).wrappedValue = matrix
    }

    private func silentMatrix() -> [[Float]] {
        cue.levelMatrix.map { $0.map { _ in -96 } }
    }

    private func diagonalMatrix() -> [[Float]] {
        cue.levelMatrix.enumerated().map { row, gains in
            gains.indices.map { column in row == column ? 0 : -96 }
        }
    }

    private var levelColumnCount: Int {
        cue.levelMatrix.map(\.count).max() ?? 0
    }

    private var activeRouteCount: Int {
        cue.levelMatrix.reduce(0) { total, gains in
            total + gains.filter { $0 > -60 }.count
        }
    }

    private var totalRouteCount: Int {
        cue.levelMatrix.reduce(0) { $0 + $1.count }
    }

    @ViewBuilder
    private var cueSettings: some View {
        switch cue.kind {
        case .audio where page == "I/O":
            QLabTwoColumn {
                VStack(alignment: .leading, spacing: 10) {
                    qlabRow("File Target", width: 92) {
                        target
                    }
                    qlabRow("Audio Patch", width: 92) {
                        Picker("Audio output patch", selection: field(\.audioPatchId)) {
                            Text("No patch").tag(String?.none)
                            if let id = cue.audioPatchId,
                               !workspace.snapshot.audioPatches.contains(where: { $0.id == id }) {
                                Text("Missing patch").tag(Optional(id))
                            }
                            ForEach(workspace.snapshot.audioPatches, id: \.id) { patch in
                                Text("\(patch.name) · \(patch.channels) out").tag(Optional(patch.id))
                            }
                        }
                        .labelsHidden()
                    }
                    if let patch = workspace.snapshot.audioPatches.first(where: { $0.id == cue.audioPatchId }) {
                        Text("\(patch.deviceName ?? "System default output") · Routing: \(patch.channelRouting.map(String.init).joined(separator: ", "))")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .padding(.leading, 100)
                    }
                    qlabRow("Device Override", width: 92) {
                        Picker("Output device override", selection: field(\.deviceUid)) {
                            Text("Use patch / system default").tag(String?.none)
                            if let uid = cue.deviceUid, devices[uid] == nil {
                                Text("Offline").tag(Optional(uid))
                            }
                            ForEach(devices.keys.sorted(), id: \.self) { uid in
                                Text(devices[uid] ?? uid).tag(Optional(uid))
                            }
                        }
                        .labelsHidden()
                    }
                    .onAppear { devices = ShowOutput.audioDevices() }
                }
            } right: {
                VStack(alignment: .leading, spacing: 10) {
                    Text("Output devices")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondary)
                    Text("Overrides the patch device for this cue only. Refresh after connecting audio hardware.")
                        .font(.caption)
                        .foregroundStyle(.tertiary)
                    Button {
                        devices = ShowOutput.audioDevices()
                        workspace.refreshDevices()
                    } label: {
                        Label("Refresh Devices", systemImage: "arrow.clockwise")
                    }
                }
            }

        case .audio where page == "Time & Loops":
            VStack(alignment: .leading, spacing: 12) {
                AudioWaveform(
                    url: cue.filePath.map { URL(fileURLWithPath: NSString(string: $0).expandingTildeInPath) },
                    start: field(\.startSecs),
                    end: Binding(
                        get: { cue.endSecs ?? 0 },
                        set: { field(\.endSecs).wrappedValue = $0 > 0 ? $0 : nil }
                    ),
                    integratedFade: cue.integratedFade,
                    integratedFadeCurve: cue.integratedFadeCurve,
                    integratedFadeLocked: cue.integratedFadeLocked,
                    integratedFadePoints: field(\.integratedFadePoints),
                    selectedEnvelopeIndex: $selectedEnvelopeIndex
                )
                QLabTwoColumn {
                    VStack(alignment: .leading, spacing: 9) {
                        qlabRow("Start", width: 64) {
                            TimeField(label: "Start", seconds: field(\.startSecs))
                                .frame(width: 110)
                        }
                        qlabRow("End", width: 64) {
                            HStack(spacing: 8) {
                                Toggle("End", isOn: Binding(get: { cue.endSecs != nil }, set: {
                                    field(\.endSecs).wrappedValue = $0 ? cue.startSecs + 1 : nil
                                }))
                                .labelsHidden()
                                .accessibilityLabel("Explicit end time")
                                if let end = cue.endSecs {
                                    TimeField(label: "End", seconds: Binding(get: { end }, set: { field(\.endSecs).wrappedValue = $0 }))
                                        .frame(width: 110)
                                } else {
                                    Text("End of file")
                                        .font(.caption)
                                        .foregroundStyle(.tertiary)
                                }
                            }
                        }
                        qlabRow("Loops", width: 64, alignment: .top) {
                            VStack(alignment: .leading, spacing: 6) {
                                Toggle("Infinite loop", isOn: field(\.looping))
                                HStack(spacing: 4) {
                                    Text("Play count:").font(.caption).foregroundStyle(.secondary)
                                    Text("\(Int(cue.repeats) + 1)")
                                        .monospacedDigit()
                                        .frame(minWidth: 24, alignment: .trailing)
                                    Stepper("Play count", value: field(\.repeats), in: 0...998)
                                        .labelsHidden()
                                }
                                .disabled(cue.looping)
                            }
                        }
                        Button("Reset timing") {
                            field(\.startSecs).wrappedValue = 0
                            field(\.endSecs).wrappedValue = nil
                            field(\.rate).wrappedValue = 1
                            field(\.repeats).wrappedValue = 0
                            field(\.looping).wrappedValue = false
                        }
                        .padding(.leading, 72)
                    }
                } right: {
                    VStack(alignment: .leading, spacing: 9) {
                        qlabRow("Rate", width: 64) {
                            HStack(spacing: 8) {
                                Slider(value: field(\.rate), in: 0.5...2, step: 0.05)
                                Text("\(cue.rate, specifier: "%.2f")×")
                                    .monospacedDigit()
                                    .frame(width: 42, alignment: .trailing)
                            }
                        }
                        Toggle("Preserve pitch", isOn: field(\.preservePitch))
                            .padding(.leading, 72)
                        Toggle("Integrated fade", isOn: field(\.integratedFade))
                            .padding(.leading, 72)
                        if cue.integratedFade {
                            qlabRow("Curve", width: 64) {
                                Picker("Integrated fade curve", selection: field(\.integratedFadeCurve)) {
                                    ForEach([CurveDto.linear, .equalPower, .logarithmic, .sCurve], id: \.self) { curve in
                                        Text(curve.title).tag(curve)
                                    }
                                }
                                .labelsHidden()
                                .frame(maxWidth: 160)
                            }
                            Toggle("Lock fade to start/end", isOn: field(\.integratedFadeLocked))
                                .padding(.leading, 72)
                            HStack(spacing: 6) {
                                Button("Delete Point") {
                                    guard let idx = selectedEnvelopeIndex,
                                          cue.integratedFadePoints.indices.contains(idx) else { return }
                                    updateCurrent { $0.integratedFadePoints.remove(at: idx) }
                                    selectedEnvelopeIndex = nil
                                }
                                .disabled(selectedEnvelopeIndex == nil)
                                Button("Reset Envelope") {
                                    updateCurrent { $0.integratedFadePoints = [] }
                                    selectedEnvelopeIndex = nil
                                }
                                .disabled(cue.integratedFadePoints.isEmpty)
                            }
                            .padding(.leading, 72)
                            Text("Click the yellow line on the waveform to add envelope points; drag to shape.")
                                .font(.caption)
                                .foregroundStyle(.tertiary)
                                .padding(.leading, 72)
                        }
                    }
                }
            }

        case .audio where page == "Trim":
            QLabTwoColumn {
                VStack(alignment: .leading, spacing: 10) {
                    qlabRow("Trim", width: 54) {
                        HStack(spacing: 8) {
                            Slider(value: field(\.trimDb), in: -60...12)
                            Text(cue.trimDb <= -60 ? "-INF" : (cue.trimDb > 0 ? String(format: "+%.1f dB", cue.trimDb) : String(format: "%.1f dB", cue.trimDb)))
                                .monospacedDigit()
                                .frame(width: 62, alignment: .trailing)
                        }
                    }
                    Button("Reset Trim") { field(\.trimDb).wrappedValue = 0 }
                        .padding(.leading, 62)
                        .disabled(cue.trimDb == 0)
                }
            } right: {
                VStack(alignment: .leading, spacing: 6) {
                    Text("Trim")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondary)
                    Text("Trim is an overall adjustment to the volume of the cue.\n\nTrim can not be changed by Fade cues.")
                        .font(.caption)
                        .foregroundStyle(.tertiary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }

        case .audio:
            QLabTwoColumn {
                VStack(alignment: .leading, spacing: 10) {
                    qlabRow("Master", width: 54) {
                        HStack(spacing: 8) {
                            Slider(value: field(\.masterDb), in: -60...0)
                            Text(cue.masterDb <= -60 ? "-INF" : String(format: "%.1f dB", cue.masterDb))
                                .monospacedDigit()
                                .frame(width: 60, alignment: .trailing)
                        }
                    }
                    HStack(spacing: 6) {
                        Button("Set Default Levels") {
                            updateCurrent {
                                $0.masterDb = 0
                                $0.levelMatrix = diagonalMatrix()
                            }
                        }
                        Button("Set All Silent Levels") {
                            updateCurrent {
                                $0.masterDb = -60
                                $0.levelMatrix = silentMatrix()
                            }
                        }
                    }
                    .padding(.leading, 62)
                    qlabRow("Pan", width: 54) {
                        HStack(spacing: 8) {
                            Text("L").font(.caption2).foregroundStyle(.secondary)
                            Slider(value: field(\.pan), in: -1...1)
                            Text("R").font(.caption2).foregroundStyle(.secondary)
                            Button("Center") { field(\.pan).wrappedValue = 0 }
                        }
                    }
                    Divider()
                    HStack {
                        Text("Output meters")
                            .font(.subheadline.weight(.semibold))
                            .foregroundStyle(.secondary)
                        Spacer()
                        Text(workspace.snapshot.outputLevels.isEmpty ? "Silent" : "Live")
                            .font(.caption)
                            .foregroundStyle(.tertiary)
                    }
                    if workspace.snapshot.outputLevels.isEmpty {
                        Text("Peak meters appear while audio plays.")
                            .font(.caption)
                            .foregroundStyle(.tertiary)
                    } else {
                        ForEach(Array(workspace.snapshot.outputLevels.enumerated()), id: \.offset) { index, level in
                            HStack(spacing: 6) {
                                Text("Out \(index + 1)")
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                                    .frame(width: 38, alignment: .leading)
                                GeometryReader { geometry in
                                    ZStack(alignment: .leading) {
                                        Capsule().fill(.quaternary)
                                        Capsule()
                                            .fill(level >= 0.99 ? Color.red : Color.accentColor)
                                            .frame(width: geometry.size.width * CGFloat(min(max(level, 0), 1)))
                                    }
                                }
                                .frame(height: 5)
                                Text(level.formatted(.number.precision(.fractionLength(0...2))))
                                    .font(.caption2)
                                    .monospacedDigit()
                                    .foregroundStyle(.secondary)
                                    .frame(width: 34, alignment: .trailing)
                            }
                            .accessibilityElement(children: .ignore)
                            .accessibilityLabel("Output \(index + 1) meter")
                            .accessibilityValue(level.formatted(.percent.precision(.fractionLength(0))))
                        }
                    }
                }
            } right: {
                VStack(alignment: .leading, spacing: 8) {
                    HStack(spacing: 8) {
                        Text("Level matrix (dB)")
                            .font(.subheadline.weight(.semibold))
                            .foregroundStyle(.secondary)
                        Text("\(activeRouteCount)/\(totalRouteCount)")
                            .font(.caption)
                            .monospacedDigit()
                            .foregroundStyle(.tertiary)
                            .accessibilityLabel("Active routes")
                            .accessibilityValue("\(activeRouteCount) of \(totalRouteCount) routes above minus 60 decibels")
                        Spacer()
                        Button("All silent") { setMatrix(silentMatrix()) }
                        Button("Diagonal") { setMatrix(diagonalMatrix()) }
                    }
                    if cue.levelMatrix.isEmpty {
                        Text("No patch channels; using master level.")
                            .font(.caption)
                            .foregroundStyle(.tertiary)
                    } else {
                        ScrollView(.horizontal) {
                            VStack(alignment: .leading, spacing: 4) {
                                HStack(spacing: 6) {
                                    Text("").frame(width: 36)
                                    ForEach(0..<levelColumnCount, id: \.self) { column in
                                        Text("Out \(column + 1)")
                                            .font(.caption2)
                                            .foregroundStyle(.secondary)
                                            .frame(width: 54)
                                    }
                                }
                                .accessibilityHidden(true)
                                ForEach(Array(cue.levelMatrix.enumerated()), id: \.offset) { row, gains in
                                    HStack(spacing: 6) {
                                        Text("In \(row + 1)")
                                            .font(.caption)
                                            .foregroundStyle(.secondary)
                                            .frame(width: 36, alignment: .trailing)
                                        ForEach(Array(gains.enumerated()), id: \.offset) { column, gain in
                                            TextField("dB", value: matrixCell(row, column), format: .number.precision(.fractionLength(0...1)))
                                                .labelsHidden()
                                                .multilineTextAlignment(.center)
                                                .monospacedDigit()
                                                .frame(width: 54)
                                                .help("Input \(row + 1) → output \(column + 1)")
                                                .accessibilityLabel("Input \(row + 1) to output \(column + 1)")
                                                .accessibilityValue("\(gain.formatted(.number.precision(.fractionLength(0...1)))) decibels")
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

        case .fade where page == "Levels":
            let active = workspace.snapshot.running.contains { $0.cueId == cue.id }
            FadeLevelsEditor(
                workspace: workspace,
                cue: cue,
                previewAction: {
                    if active {
                        workspace.core.stopCue(cueId: cue.id)
                    } else {
                        workspace.preview(cue.id)
                    }
                    workspace.refresh()
                },
                previewLabel: active ? "Stop" : "Preview",
                previewActive: active,
                previewDisabled: !active && (!workspace.armed(cue) || cue.broken || workspace.snapshot.panicking),
                update: updateCurrent
            )

        case .fade:
            let active = workspace.snapshot.running.contains { $0.cueId == cue.id }
            FadeCurveEditor(
                workspace: workspace,
                cue: cue,
                previewAction: {
                    if active {
                        workspace.core.stopCue(cueId: cue.id)
                    } else {
                        workspace.preview(cue.id)
                    }
                    workspace.refresh()
                },
                previewLabel: active ? "Stop" : "Preview",
                previewActive: active,
                previewDisabled: !active && (!workspace.armed(cue) || cue.broken || workspace.snapshot.panicking),
                update: updateCurrent
            )

        case .control:
            QLabTwoColumn {
                VStack(alignment: .leading, spacing: 10) {
                    qlabRow("Action", width: 64) {
                        Picker("Action", selection: field(\.controlAction)) {
                            Text("Start").tag(ControlActionDto.start)
                            Text("Stop").tag(ControlActionDto.stop)
                            Text("Pause").tag(ControlActionDto.pause)
                            Text("Load").tag(ControlActionDto.load)
                            Text("Reset").tag(ControlActionDto.reset)
                            Text("Go To").tag(ControlActionDto.goTo)
                            Text("Arm").tag(ControlActionDto.arm)
                            Text("Disarm").tag(ControlActionDto.disarm)
                            Text("Devamp").tag(ControlActionDto.devamp)
                            Text("Target").tag(ControlActionDto.target)
                        }
                        .labelsHidden()
                        .frame(maxWidth: 180)
                    }
                }
            } right: {
                VStack(alignment: .leading, spacing: 10) {
                    if cue.controlAction == .load {
                        qlabRow("Load to", width: 72) {
                            TimeField(label: "Load time", seconds: field(\.loadTime))
                                .frame(width: 110)
                        }
                    } else if cue.controlAction == .target {
                        qlabRow("Assign #", width: 72) {
                            TextField("Cue number", text: field(\.assignedNumber))
                                .labelsHidden()
                                .frame(maxWidth: 140)
                        }
                    } else {
                        Text("Operates on the cue chosen in Basics → Target.")
                            .font(.caption)
                            .foregroundStyle(.tertiary)
                    }
                }
            }

        case .group:
            QLabTwoColumn {
                VStack(alignment: .leading, spacing: 8) {
                    Text("Expansion mode")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondary)
                    GroupModeGrid(mode: field(\.groupMode))
                }
            } right: {
                VStack(alignment: .leading, spacing: 8) {
                    Text("How children run")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondary)
                    Text(groupChildrenHelp)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }

        default:
            EmptyView()
        }
    }
}

extension SecondTriggerDto {
    var title: String {
        switch self {
        case .doNothing: "Does nothing"
        case .panic: "Panics"
        case .stop: "Stops"
        case .hardStop: "Hard stops"
        case .hardStopAndRestart: "Hard stops & restarts"
        case .devamp: "Devamps"
        case .playNext: "Plays next (Playlist)"
        case .playPrevious: "Plays previous (Playlist)"
        }
    }
}

extension ContinueDto {
    var title: String {
        switch self {
        case .doNotContinue: "Do not continue"
        case .autoContinue: "Auto-continue"
        case .autoFollow: "Auto-follow"
        }
    }

    var symbol: String {
        switch self {
        case .doNotContinue: "minus"
        case .autoContinue: "arrow.turn.down.right"
        case .autoFollow: "arrow.right.to.line"
        }
    }

    var next: ContinueDto {
        switch self {
        case .doNotContinue: .autoContinue
        case .autoContinue: .autoFollow
        case .autoFollow: .doNotContinue
        }
    }
}

extension CurveDto {
    var title: String {
        switch self {
        case .linear: "Linear"
        case .equalPower: "Equal power"
        case .logarithmic: "Logarithmic"
        case .sCurve: "S-curve"
        }
    }
}

struct TimeField: View {
    let label: String
    @Binding var seconds: Double
    @State private var input: String?
    @FocusState private var focused: Bool

    static func format(_ value: Double) -> String {
        let rounded = (value * 1000).rounded() / 1000
        guard rounded.isFinite else { return String(value) }
        return String(format: "%02.0f:%06.3f", floor(rounded / 60), rounded.truncatingRemainder(dividingBy: 60))
    }

    private func parse(_ text: String) -> Double? {
        let parts = text.replacingOccurrences(of: ",", with: ".").components(separatedBy: ":")
        guard parts.count <= 3 else { return nil }
        var result = 0.0
        for part in parts {
            guard let n = Double(part), n >= 0 else { return nil }
            result = result * 60 + n
        }
        return result.isFinite ? result : nil
    }

    var body: some View {
        TextField(label, text: Binding(get: { input ?? Self.format(seconds) }, set: { text in
            input = text
            if let value = parse(text) { seconds = value }
        }))
        .focused($focused)
        .foregroundStyle(input.map { parse($0) == nil } == true ? Color.red : Color.primary)
        .help("Enter seconds or minutes:seconds.milliseconds")
        .onSubmit { input = nil }
        .onChange(of: focused) { if !$0 { input = nil } }
    }
}

/// Compact schedule preview for a Timeline group. Bars begin at each child's Pre-Wait and run
/// for its scheduled duration (media length for audio, model duration for the rest).
/// Clicking selects the child; dragging a bar left/right edits its Pre-Wait through `updateCue`.
private struct GroupTimelineStrip: View {
    @ObservedObject var workspace: ShowWorkspace
    let children: [CueDto]
    @State private var pixelsPerSecond: CGFloat = 36
    @State private var dragOffsets: [String: CGFloat] = [:]

    private func length(_ cue: CueDto) -> Double {
        let known = workspace.duration(cue)
        if known > 0 { return known }
        if cue.scheduledDurationSecs > 0 { return cue.scheduledDurationSecs }
        return 0.5
    }

    /// Pre-Wait including the in-flight drag, so the bar and ruler follow the pointer.
    private func displayedPreWait(_ child: CueDto) -> Double {
        let offset = Double((dragOffsets[child.id] ?? 0) / pixelsPerSecond)
        return max(0, child.preWaitSecs + offset)
    }

    private var totalSeconds: Double {
        let value = children.reduce(1.0) { current, child in
            max(current, displayedPreWait(child) + length(child))
        }
        return value.isFinite ? max(1, value) : 1
    }

    private var contentWidth: CGFloat {
        max(320, CGFloat(totalSeconds) * pixelsPerSecond + 24)
    }

    private var zoomPercent: Int {
        Int((pixelsPerSecond / 36 * 100).rounded())
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                Label("Timeline", systemImage: "clock")
                    .font(.headline)
                Text(workspace.showMode
                     ? "Read-only in Show Mode. Click a bar to select its cue."
                     : "Drag a bar to change its cue's Pre-Wait.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer(minLength: 8)
                Button {
                    pixelsPerSecond = max(8, pixelsPerSecond / 1.5)
                } label: {
                    Image(systemName: "minus.magnifyingglass")
                }
                .buttonStyle(.borderless)
                .help("Zoom out")
                .accessibilityLabel("Zoom out")
                Text("\(zoomPercent)%")
                    .font(.caption2)
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                    .frame(width: 40)
                Button {
                    pixelsPerSecond = min(240, pixelsPerSecond * 1.5)
                } label: {
                    Image(systemName: "plus.magnifyingglass")
                }
                .buttonStyle(.borderless)
                .help("Zoom in")
                .accessibilityLabel("Zoom in")
            }

            if children.isEmpty {
                Text("Add child cues to see them on the timeline.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                ScrollView(.horizontal) {
                    VStack(alignment: .leading, spacing: 3) {
                        ruler
                        ForEach(children) { child in
                            barRow(child)
                        }
                    }
                    .frame(width: contentWidth, alignment: .leading)
                }
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Timeline preview")
    }

    private var ruler: some View {
        ZStack(alignment: .leading) {
            Rectangle()
                .fill(Color.clear)
                .frame(width: contentWidth, height: 14)
            ForEach(Array(stride(from: 0, through: Int(totalSeconds.rounded(.up)), by: 1)), id: \.self) { second in
                if second % 2 == 0 {
                    Text("\(second)s")
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                        .offset(x: CGFloat(second) * pixelsPerSecond)
                }
            }
        }
        .accessibilityHidden(true)
    }

    private func barRow(_ child: CueDto) -> some View {
        let start = displayedPreWait(child)
        let duration = length(child)
        let offset = CGFloat(start) * pixelsPerSecond
        let width = max(12, CGFloat(duration) * pixelsPerSecond)
        let startText = start.formatted(.number.precision(.fractionLength(0...2)))
        let durationText = duration.formatted(.number.precision(.fractionLength(0...2)))
        let running = workspace.snapshot.running.first { $0.cueId == child.id }
        let fading = workspace.snapshot.running.contains { $0.fadingOut.contains(child.id) }
        return ZStack(alignment: .leading) {
            RoundedRectangle(cornerRadius: 4)
                .fill(.quaternary.opacity(0.35))
                .frame(width: contentWidth, height: 20)
            HStack(spacing: 4) {
                Image(systemName: child.kind.icon.symbol)
                Text(child.number).monospacedDigit()
                Text(child.displayName).lineLimit(1)
                if running != nil {
                    Image(systemName: fading ? "hourglass" : "play.fill")
                        .font(.system(size: 8))
                }
            }
            .font(.caption)
            .padding(.horizontal, 5)
            .frame(width: width, height: 20, alignment: .leading)
            .background(fill(for: child, running: running != nil, fading: fading), in: RoundedRectangle(cornerRadius: 4))
            .overlay {
                RoundedRectangle(cornerRadius: 4)
                    .strokeBorder(
                        running != nil ? Color.accentColor : child.color.tint.opacity(0.75),
                        lineWidth: running != nil ? 2 : 1
                    )
            }
            .contentShape(RoundedRectangle(cornerRadius: 4))
            .offset(x: offset)
            .onTapGesture { workspace.selectedCueID = child.id }
            .gesture(
                DragGesture(minimumDistance: 2)
                    .onChanged { value in
                        guard !workspace.showMode else { return }
                        dragOffsets[child.id] = value.translation.width
                    }
                    .onEnded { value in
                        dragOffsets[child.id] = nil
                        guard !workspace.showMode else { return }
                        let delta = Double(value.translation.width / pixelsPerSecond)
                        guard abs(delta) > 0.001 else { return }
                        let updated = max(0, child.preWaitSecs + delta)
                        workspace.updateEditable(child.id) { $0.preWaitSecs = updated }
                    }
            )
            .help("\(child.number) \(child.displayName) - starts at \(startText) s, lasts \(durationText) s. Drag to change Pre-Wait.")
            .accessibilityLabel("\(child.number) \(child.displayName)")
            .accessibilityValue("Starts at \(startText) seconds, lasts \(durationText) seconds")
            .accessibilityHint(workspace.showMode ? "Selects this cue" : "Selects this cue; drag to change its Pre-Wait")
        }
        .frame(width: contentWidth, height: 20, alignment: .leading)
    }

    private func fill(for child: CueDto, running: Bool, fading: Bool) -> Color {
        if fading { return Color.secondary.opacity(0.22) }
        return child.color.tint.opacity(running ? 0.45 : 0.3)
    }
}
