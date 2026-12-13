import AppKit
import SwiftUI
import UniformTypeIdentifiers

@main
@MainActor
struct FineQApp: App {
    @StateObject private var workspace = ShowWorkspace()
    @StateObject private var keyboard = KeyboardBindings()
    @NSApplicationDelegateAdaptor(FineQAppDelegate.self) private var delegate

    private var initialWindowSize: CGSize {
        let screen = NSScreen.main?.visibleFrame.size ?? CGSize(width: 1280, height: 900)
        return CGSize(
            width: min(1280, max(780, screen.width - 64)),
            height: min(880, max(520, screen.height - 64))
        )
    }

    var body: some Scene {
        Window("Welcome to fineQ", id: "welcome") {
            WelcomeView(workspace: workspace)
                .modifier(WelcomeWindowTransition(workspace: workspace))
                .onAppear { delegate.workspace = workspace }
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 760, height: 500)

        Window("fineQ", id: "cue-list") {
            CueListView(workspace: workspace, keyboard: keyboard)
                .focusedSceneObject(workspace)
                .onAppear {
                    delegate.workspace = workspace
                    workspace.showsWelcome = false
                }
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(initialWindowSize)
        .commands {
            CueCommands(workspace: workspace, keyboard: keyboard)
            CommandGroup(replacing: .appSettings) {
                Button("Settings…") { workspace.presentedSheet = .settings }
                    .keyboardShortcut(",")
                    .disabled(workspace.showsWelcome)
            }
            CommandGroup(replacing: .newItem) {
                Button("New Show") { workspace.newShow() }
                    .keyboardShortcut("n")
                    .disabled(workspace.showMode)
                Button("Open Show…") { workspace.chooseShow() }
                    .keyboardShortcut("o")
                    .disabled(workspace.showMode)
            }
            CommandGroup(replacing: .saveItem) {
                Button("Save") { workspace.save() }
                    .keyboardShortcut("s")
                    .disabled(workspace.showsWelcome || workspace.snapshot.engineFaulted)
                Button("Save As…") { workspace.save(asNewFile: true) }
                    .keyboardShortcut("s", modifiers: [.command, .shift])
                    .disabled(workspace.showsWelcome || workspace.snapshot.engineFaulted)
            }
            CommandGroup(replacing: .undoRedo) {
                Button("Undo") {
                    if workspace.core.undo() { workspace.refresh() }
                }
                .keyboardShortcut("z")
                .disabled(!workspace.snapshot.canUndo || workspace.showMode)
                Button("Redo") {
                    if workspace.core.redo() { workspace.refresh() }
                }
                .keyboardShortcut("z", modifiers: [.command, .shift])
                .disabled(!workspace.snapshot.canRedo || workspace.showMode)
            }
        }

        Window("Cue Inspector", id: "inspector") {
            CueInspectorView(workspace: workspace)
                .focusedSceneObject(workspace)
                .onAppear { delegate.workspace = workspace }
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 460, height: 480)
    }

}

@MainActor
private struct CueInspectorView: View {
    @ObservedObject var workspace: ShowWorkspace

    private var cue: CueDto? {
        workspace.snapshot.cues.first { $0.id == workspace.selectedCueID }
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Label("Cue Inspector", systemImage: "sidebar.right")
                    .font(.headline)
                    .foregroundStyle(.secondary)
                Spacer(minLength: 8)
                if let cue {
                    Text("\(cue.number)  \(cue.displayName)")
                        .font(.caption)
                        .lineLimit(1)
                        .foregroundStyle(.secondary)
                }
            }
            .padding(.leading, 86)
            .padding(.trailing, 16)
            .frame(height: 34)
            Divider()
            if let cue {
                CueEditor(workspace: workspace, cue: cue, readOnly: workspace.showMode)
                    .id(cue.id)
            } else {
                VStack(spacing: 6) {
                    Image(systemName: "square.dashed")
                        .font(.system(size: 26))
                        .foregroundStyle(.tertiary)
                    Text("Select a cue in the main cue list.")
                        .foregroundStyle(.secondary)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .frame(minWidth: 400, minHeight: 320)
        .background(Color(nsColor: .windowBackgroundColor))
        .toolbar {
            ToolbarItem(placement: .automatic) {
                if let cue {
                    Button {
                        workspace.audition(cue.id)
                    } label: {
                        Label("Audition", systemImage: "ear")
                    }
                    .help("Audition the selected audio cue (⌥V)")
                    .disabled(cue.kind != .audio || cue.broken || !workspace.armed(cue))
                }
            }
        }
    }
}

@MainActor
private struct WelcomeWindowTransition: ViewModifier {
    @ObservedObject var workspace: ShowWorkspace
    @Environment(\.openWindow) private var openWindow
    @Environment(\.dismiss) private var dismiss

    func body(content: Content) -> some View {
        content.onChange(of: workspace.showsWelcome) { showsWelcome in
            guard !showsWelcome else { return }
            openWindow(id: "cue-list")
            dismiss()
        }
    }
}

extension CueDto: Identifiable {}

private struct CueCommands: Commands {
    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject var keyboard: KeyboardBindings
    @Environment(\.openWindow) private var openWindow

    var body: some Commands {
        CommandMenu("Cue") {
            CueActions(
                workspace: workspace,
                keyboard: keyboard,
                id: workspace.selectedCueID,
                shortcuts: true
            )
            Divider()
            Button(keyboard.menuTitle("Preview Selected Cue", .preview)) {
                workspace.preview(workspace.selectedCueID)
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .preview))
            .disabled(!canPreview)
            Button(keyboard.menuTitle("Audition Selected Cue", .audition)) {
                workspace.audition(workspace.selectedCueID)
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .audition))
            .disabled(!canAudition)
            Button(keyboard.menuTitle("Load Last Selected", .load)) {
                workspace.loadLastSelected()
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .load))
            .disabled(workspace.selectedCueID == nil)
            Divider()
            Button(keyboard.menuTitle("Select Cue…", .selectCue)) { selectCueByNumber() }
                .keyboardShortcut(keyboard.menuShortcut(for: .selectCue))
                .disabled(workspace.showsWelcome)
            Button(keyboard.menuTitle("Move Playhead to Cue…", .movePlayhead)) {
                movePlayheadByNumber()
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .movePlayhead))
            .disabled(workspace.showsWelcome)
            Button(keyboard.menuTitle("Next Sequence", .nextSequence)) {
                workspace.core.playheadNextSequence()
                revealPlayhead()
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .nextSequence))
            .disabled(workspace.showsWelcome)
            Button(keyboard.menuTitle("Previous Sequence", .previousSequence)) {
                workspace.core.playheadPrevSequence()
                revealPlayhead()
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .previousSequence))
            .disabled(workspace.showsWelcome)
            Divider()
            Button(keyboard.menuTitle("Show Inspector", .showInspector)) { toggleInspector() }
                .keyboardShortcut(keyboard.menuShortcut(for: .showInspector))
                .disabled(workspace.showsWelcome)
            Divider()
            Button(keyboard.menuTitle("Show Warnings…", .showWarnings)) {
                workspace.presentedSheet = .warnings
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .showWarnings))
            .disabled(workspace.showsWelcome)
            Button(keyboard.menuTitle("Reveal Standby", .revealStandby)) {
                workspace.selectedCueID = workspace.snapshot.playhead
            }
            .keyboardShortcut(keyboard.menuShortcut(for: .revealStandby))
            .disabled(workspace.snapshot.playhead == nil)
            Divider()
            Button(keyboard.menuTitle("Enter Show Mode", .enterShowMode)) { workspace.showMode = true }
                .keyboardShortcut(keyboard.menuShortcut(for: .enterShowMode))
                .disabled(workspace.showsWelcome || workspace.showMode)
            Button(keyboard.menuTitle("Exit Show Mode", .exitShowMode)) { workspace.showMode = false }
                .keyboardShortcut(keyboard.menuShortcut(for: .exitShowMode))
                .disabled(workspace.showsWelcome || !workspace.showMode)
        }
        CommandMenu("Transport") {
            Button(keyboard.menuTitle("Panic All", .panic)) { workspace.panic() }
                .disabled(workspace.snapshot.running.isEmpty && !workspace.snapshot.panicking)
            Button(keyboard.menuTitle("Pause All", .pauseAll)) { workspace.pauseAll() }
                .keyboardShortcut(keyboard.menuShortcut(for: .pauseAll))
                .disabled(workspace.snapshot.running.allSatisfy(\.paused))
            Button(keyboard.menuTitle("Resume All", .resumeAll)) { workspace.resumeAll() }
                .keyboardShortcut(keyboard.menuShortcut(for: .resumeAll))
                .disabled(!workspace.snapshot.running.contains(where: \.paused))
            Button(keyboard.menuTitle("Stop All (Hard Stop)", .stopAll)) { workspace.stopAll() }
                .keyboardShortcut(keyboard.menuShortcut(for: .stopAll))
                .disabled(workspace.snapshot.running.isEmpty)
            Button(keyboard.menuTitle("Reset All", .resetAll)) { workspace.resetAll() }
                .keyboardShortcut(keyboard.menuShortcut(for: .resetAll))
                .disabled(workspace.showsWelcome)
            Divider()
            TransportCueMenu(
                workspace: workspace,
                keyboard: keyboard,
                afterID: workspace.selectedCueID
            )
        }
    }

    private var canPreview: Bool {
        guard let cue = workspace.snapshot.cues.first(where: { $0.id == workspace.selectedCueID }) else {
            return false
        }
        return workspace.armed(cue) && !cue.broken
            && !workspace.snapshot.panicking
            && cue.kind != .wait && cue.kind != .memo
    }

    private var canAudition: Bool {
        guard let cue = workspace.snapshot.cues.first(where: { $0.id == workspace.selectedCueID }) else {
            return false
        }
        return cue.kind == .audio && workspace.armed(cue) && !cue.broken && !workspace.snapshot.panicking
    }

    private func revealPlayhead() {
        workspace.refresh()
        if let playhead = workspace.snapshot.playhead {
            workspace.selectedCueID = playhead
        }
    }

    private func selectCueByNumber() {
        promptForCueNumber(
            title: "Select cue by number",
            informativeText: "Enter the cue number."
        ) { number in
            guard let cue = workspace.snapshot.cues.first(where: { $0.number == number }) else {
                workspace.outputError = "No cue numbered \(number)."
                return
            }
            workspace.selectedCueID = cue.id
        }
    }

    private func movePlayheadByNumber() {
        promptForCueNumber(
            title: "Move the playhead to cue number",
            informativeText: "Enter the cue number."
        ) { number in
            guard let cue = workspace.snapshot.cues.first(where: { $0.number == number }) else {
                workspace.outputError = "No cue numbered \(number)."
                return
            }
            workspace.standby(cue.id)
            workspace.selectedCueID = cue.id
        }
    }

    /// A second `Window` scene is created lazily; reuse the live window when it already exists
    /// so the Show Inspector shortcut toggles instead of stacking copies.
    private func toggleInspector() {
        toggleInspectorWindow { openWindow(id: "inspector") }
    }
}

/// QLab's select/move-playhead prompt: a small modal cue-number field. Shared by the menu
/// commands and the local key monitor (the shortcuts are remappable).
@MainActor
private func promptForCueNumber(
    title: String,
    informativeText: String,
    action: (String) -> Void
) {
    let alert = NSAlert()
    alert.messageText = title
    alert.informativeText = informativeText
    let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 220, height: 24))
    field.placeholderString = "Cue number"
    alert.accessoryView = field
    alert.addButton(withTitle: "Go")
    alert.addButton(withTitle: "Cancel")
    alert.window.initialFirstResponder = field
    guard alert.runModal() == .alertFirstButtonReturn else { return }
    let number = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
    guard !number.isEmpty else { return }
    action(number)
}

@MainActor
private func toggleInspectorWindow(open: () -> Void) {
    if let window = NSApp.windows.first(where: { $0.title.contains("Cue Inspector") }) {
        if window.isVisible {
            window.performClose(nil)
        } else {
            window.makeKeyAndOrderFront(nil)
        }
    } else {
        open()
    }
}

@MainActor
private struct CueActions: View {
    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject var keyboard: KeyboardBindings
    let id: String?
    var shortcuts = false

    var body: some View {
        let cues = workspace.snapshot.cues
        let cue = cues.first { $0.id == id }
        let siblings = cues.filter { $0.parentId == cue?.parentId }
        let running = workspace.snapshot.running.first { $0.cueId == id }
        Group {
            TransportCueMenu(workspace: workspace, keyboard: keyboard, afterID: id, shortcuts: shortcuts)
            Divider()
            Group {
                if let id {
                    Button(keyboard.menuTitle("Start Cue", .startCue)) { workspace.startCue(id) }
                        .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .startCue) : nil)
                        .disabled(cue == nil || (cue.map(workspace.armed) != true) || workspace.snapshot.panicking)
                    Button(keyboard.menuTitle(running?.paused == true ? "Resume Cue" : "Pause Cue", .pauseCue)) {
                        if running?.paused == true {
                            workspace.resume(id)
                        } else {
                            workspace.pause(id)
                        }
                    }
                    .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .pauseCue) : nil)
                    .disabled(running == nil)
                    Button(keyboard.menuTitle("Stop Cue", .stopCue)) { workspace.stopCue(id) }
                        .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .stopCue) : nil)
                        .disabled(running == nil)
                    Divider()
                }
                Button(keyboard.menuTitle("Edit Cue Name", .editName)) { workspace.edit(id) }
                    .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .editName) : nil)
                    .disabled(workspace.showMode)
                Button(keyboard.menuTitle("Duplicate Cue", .duplicateCue)) { workspace.duplicate(id) }
                    .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .duplicateCue) : nil)
                    .disabled(cue == nil || workspace.showMode)
                if let cue, cue.isGroup, !workspace.showMode {
                    Menu("Add Child Cue") {
                        ForEach([KindDto.audio, .fade, .group, .wait, .control, .network, .midi, .memo], id: \.self) { kind in
                            Button(kind.icon.title) {
                                workspace.selectedCueID = workspace.core.addChild(parent: cue.id, kind: kind)
                                workspace.refresh()
                            }
                        }
                    }
                }
                Button(keyboard.menuTitle("Set as Standby", .setStandby)) { workspace.standby(id) }
                    .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .setStandby) : nil)
                    .disabled(id == workspace.snapshot.playhead)
                Button("Load Cue") { workspace.load(id) }
                    .disabled(cue == nil || cue?.broken == true)
                Button("Reset Cue") { workspace.resetCue(id) }
                    .disabled(cue == nil)
                if let target = cue?.targetCueId, cues.contains(where: { $0.id == target }) {
                    Button("Go to Target Cue") { workspace.selectedCueID = target }
                }
                Divider()
                Button(keyboard.menuTitle("Move Cue Up", .moveCueUp)) { move(-1) }
                    .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .moveCueUp) : nil)
                    .disabled(siblings.first?.id == id || workspace.showMode)
                Button(keyboard.menuTitle("Move Cue Down", .moveCueDown)) { move(1) }
                    .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: .moveCueDown) : nil)
                    .disabled(siblings.last?.id == id || workspace.showMode)
                Divider()
                Button("Delete Cue", role: .destructive) {
                    guard !workspace.showMode,
                          let cue,
                          workspace.core.snapshot().running.isEmpty else { return }
                    workspace.core.deleteCue(cueId: cue.id)
                    workspace.refresh()
                    if !workspace.snapshot.cues.contains(where: { $0.id == workspace.selectedCueID }) {
                        workspace.selectedCueID = nil
                    }
                }
                .disabled(!workspace.snapshot.running.isEmpty || workspace.showMode)
            }
            .disabled(cue == nil)
        }
    }

    private func move(_ delta: Int32) {
        guard let id, !workspace.showMode else { return }
        workspace.core.moveCue(cueId: id, delta: delta)
        workspace.refresh()
    }
}

/// Explicit transport-cue creation menu shared by the Cue/Transport menus and cue-row context
/// menus. Each item creates a Control cue with the action already preset, in a single undo step.
/// "Stop Cue" elsewhere means "stop this running cue"; the labels here always say "Add … Cue"
/// so the two are never confused. The cue toolbox shows the same actions as direct icon buttons.
@MainActor
private struct TransportCueMenu: View {
    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject var keyboard: KeyboardBindings
    let afterID: String?
    var shortcuts = false

    var body: some View {
        Menu {
            ForEach(Array(ControlActionDto.transportCuePrimary.enumerated()), id: \.element) { index, action in
                let command = KeyboardCommand.transportCueCommands[index]
                Button(keyboard.menuTitle("Add \(action.transportTitle) Cue", command)) {
                    workspace.addControlCue(action, after: afterID)
                }
                .keyboardShortcut(shortcuts ? keyboard.menuShortcut(for: command) : nil)
            }
            Divider()
            Menu("More Transport Cues…") {
                ForEach(ControlActionDto.transportCueMore, id: \.self) { action in
                    Button("Add \(action.transportTitle) Cue") {
                        workspace.addControlCue(action, after: afterID)
                    }
                }
            }
            Divider()
            Button("Add Generic Control Cue") {
                workspace.addCue(.control, after: afterID)
            }
        } label: {
            Text("Add Transport Cue")
        }
        .disabled(workspace.showMode)
    }
}

@MainActor
private struct CueListView: View {
    private static let mediaCues: [KindDto] = [.audio, .fade]
    private static let sequenceCues: [KindDto] = [.group, .wait, .memo]
    private static let controlCues: [KindDto] = [.control, .network, .midi]

    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject var keyboard: KeyboardBindings
    @Environment(\.openWindow) private var openWindow

    private var core: Core { workspace.core }
    private var snapshot: Snapshot { workspace.snapshot }
    @FocusState private var tableFocused: Bool
    @State private var keyMonitor: Any?
    @State private var showsActiveCues = false
    @State private var dropTargetCueID: String?
    @State private var lastEscape: TimeInterval = 0
    @State private var lastPanicSelected: TimeInterval = 0
    @AppStorage("fineq.cueListTextSize") private var cueTextSize = "medium"
    @AppStorage("fineq.timingShowsRemaining") private var showsRemaining = false

    private var selectedCue: CueDto? {
        snapshot.cues.first { $0.id == workspace.selectedCueID }
    }

    var body: some View {
        VStack(spacing: 0) {
            header
            transport
            if workspace.showMode { showModeBanner }
            notices
            Divider()
            cueTools
            Divider()

            VSplitView {
                cueTable
                    .frame(minHeight: 120, idealHeight: 420)
                inspector
                    .frame(minHeight: 225, idealHeight: 245)
            }
        }
        .frame(minWidth: 780, minHeight: 520)
        .background(Color(nsColor: .windowBackgroundColor))
        .ignoresSafeArea(.container, edges: .top)
        .background(CueWindowChrome(edited: workspace.hasUnsavedChanges))
        .navigationTitle("\(workspace.displayTitle) — Main Cue List")
        // Exactly one sheet modifier: stacked `.sheet` modifiers are unsupported by SwiftUI
        // and can present the wrong (or a restored) sheet while the scene is re-created.
        .sheet(item: $workspace.presentedSheet) { sheet in
            switch sheet {
            case .warnings:
                let chooseAudio: ((String) -> Void)? = workspace.showMode
                    ? nil
                    : { cueID in workspace.chooseAudioFile(for: cueID) }
                let chooseTarget: ((String) -> Void)? = workspace.showMode
                    ? nil
                    : { cueID in workspace.chooseTarget(for: cueID) }
                WarningsSheet(
                    snapshot: workspace.snapshot,
                    onSelectCue: { cueID in workspace.selectedCueID = cueID },
                    onChooseAudio: chooseAudio,
                    onSetTarget: chooseTarget
                )
            case .settings:
                ShowSettingsView(workspace: workspace, keyboard: keyboard)
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            // Devices can be plugged or unplugged while fineQ is in the background.
            workspace.refreshDevices()
        }
        .onChange(of: workspace.selectedCueID) { newValue in
            syncPlayheadToSelection(newValue)
        }
        .onChange(of: workspace.snapshot.playhead) { newValue in
            guard workspace.snapshot.lockPlayheadToSelection else { return }
            if workspace.selectedCueID != newValue {
                workspace.selectedCueID = newValue
            }
        }
        .onAppear {
            // A cue list always opens modeless: sheets are transient operator actions, and
            // presentation state left over from scene construction or restoration must not
            // put a modal (e.g. Show Warnings) in front of the operator at launch.
            workspace.presentedSheet = nil
            if workspace.selectedCueID == nil {
                workspace.selectedCueID = workspace.snapshot.playhead
            }
            tableFocused = true
            guard keyMonitor == nil else { return }
            keyMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown, .keyUp]) { event in
                handleKeyEvent(event)
            }
        }
        .onDisappear {
            if let keyMonitor { NSEvent.removeMonitor(keyMonitor) }
            keyMonitor = nil
            // Never leave audio orphaned when the cue-list window closes.
            core.hardStop()
        }
        .task(id: !snapshot.running.isEmpty) {
            // Progress display only: poll the cheap live state at 10 Hz. Rebuilding the whole
            // snapshot here (and republishing it) made SwiftUI re-diff the entire table on every
            // tick, which burned a CPU core for the whole show.
            while !snapshot.running.isEmpty && !Task.isCancelled {
                do {
                    try await Task.sleep(for: .milliseconds(100))
                } catch {
                    return
                }
                workspace.pumpRunning()
            }
        }
    }

    // MARK: - Header and transport

    private var header: some View {
        let brokenCount = snapshot.cues.filter(\.broken).count
        let warningCount = snapshot.cues.filter { !$0.broken && !$0.warnings.isEmpty }.count
        return HStack(spacing: 10) {
            Text("\(workspace.displayTitle) — Main Cue List")
                .font(.headline)
                .foregroundStyle(.secondary)
                .lineLimit(1)
                .allowsHitTesting(false)
            if workspace.showMode {
                Label("SHOW MODE", systemImage: "eye.fill")
                    .font(.caption.bold())
                    .foregroundStyle(.red)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(Color.red.opacity(0.14), in: Capsule())
                    .accessibilityLabel("Show mode is on")
            }
            Spacer(minLength: 8)
            Menu {
                Picker("Cue List Text Size", selection: $cueTextSize) {
                    Text("Small").tag("small")
                    Text("Medium").tag("medium")
                    Text("Large").tag("large")
                }
                .pickerStyle(.inline)
                Divider()
                Picker("Timing display", selection: $showsRemaining) {
                    Text("Elapsed times").tag(false)
                    Text("Remaining times").tag(true)
                }
                .pickerStyle(.inline)
                Divider()
                Button("Show Settings…") { workspace.presentedSheet = .settings }
                    .disabled(workspace.showMode)
            } label: {
                Label("View options", systemImage: "textformat.size")
                    .labelStyle(.iconOnly)
            }
            .fixedSize()
            .help("Cue list text size and timing display")
            .accessibilityLabel("Cue list view options")
            Button {
                workspace.presentedSheet = .warnings
            } label: {
                Label(
                    brokenCount + warningCount == 0
                        ? "Warnings"
                        : "Warnings · \(brokenCount + warningCount)",
                    systemImage: brokenCount + warningCount == 0 ? "checkmark.circle" : "exclamationmark.triangle.fill"
                )
                .font(.caption)
                .foregroundStyle(brokenCount + warningCount == 0 ? Color.secondary : Color.orange)
            }
            .buttonStyle(.plain)
            .help("Review broken cues and configuration warnings (\(keyboard.display(for: .showWarnings) ?? "no shortcut"))")
            .accessibilityLabel("Show warnings")
            .accessibilityValue(brokenCount + warningCount == 0
                               ? "No broken cues; open for details"
                               : "\(brokenCount) broken, \(warningCount) with warnings")
        }
        .padding(.leading, 86)
        .padding(.trailing, 16)
        .frame(maxWidth: .infinity, minHeight: 32, alignment: .leading)
    }

    private var showModeBanner: some View {
        HStack(spacing: 8) {
            Image(systemName: "eye.fill")
                .accessibilityHidden(true)
            Text("SHOW MODE — editing, context menus and the cue toolbox are disabled.")
            Spacer(minLength: 0)
            Button("Exit Show Mode") { workspace.showMode = false }
                .buttonStyle(.link)
        }
        .font(.caption)
        .foregroundStyle(.red)
        .padding(.horizontal, 16)
        .padding(.vertical, 4)
        .background(Color.red.opacity(0.07))
    }

    private var transport: some View {
        let nextCue = snapshot.cues.first { $0.id == snapshot.playhead }
        let protection = snapshot.goBlocked && nextCue != nil

        return VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 14) {
                Button {
                    go(nextCue?.id)
                } label: {
                    Text("GO")
                        .font(.system(size: 39, weight: .regular))
                        .frame(width: 96, height: 61)
                }
                .buttonStyle(.borderedProminent)
                .buttonBorderShape(.roundedRectangle)
                .controlSize(.large)
                .overlay {
                    RoundedRectangle(cornerRadius: 10)
                        .strokeBorder(
                            nextCue == nil
                                ? Color.secondary
                                : (protection
                                    ? Color.red
                                    : (nextCue?.broken == true ? Color.orange : Color.green)),
                            lineWidth: 2
                        )
                }
                .help(goHelp(nextCue: nextCue, blocked: protection))
                .disabled(nextCue == nil || snapshot.panicking || snapshot.engineFaulted)

                VStack(alignment: .leading, spacing: 5) {
                    HStack(spacing: 8) {
                        Label("Standby", systemImage: "arrow.right")
                            .foregroundStyle(.secondary)
                        Text(nextCue.map { "\($0.number)  \($0.displayName)" } ?? "No cue on standby")
                            .fontWeight(.semibold)
                            .lineLimit(1)
                        if nextCue?.broken == true {
                            Text("broken · GO skips it")
                                .font(.caption)
                                .foregroundStyle(.orange)
                        }
                        Spacer(minLength: 0)
                        if snapshot.panicking {
                            Text("Panicking · \(keyboard.display(for: .panic) ?? "Panic") again to hard stop").foregroundStyle(.red)
                        } else if protection {
                            Text("GO blocked").foregroundStyle(.red)
                        } else if !snapshot.running.isEmpty {
                            Button {
                                showsActiveCues.toggle()
                            } label: {
                                Text("\(snapshot.running.count) running")
                                    .monospacedDigit()
                                    .foregroundStyle(.secondary)
                            }
                            .buttonStyle(.plain)
                            .help("Show active cues and controls")
                            .accessibilityLabel("\(snapshot.running.count) cues running")
                            .accessibilityHint("Opens a popover with pause, resume and stop controls")
                            .popover(isPresented: $showsActiveCues, arrowEdge: .bottom) {
                                ActiveCuesView(
                                    snapshot: workspace.snapshot,
                                    live: workspace.runningModel,
                                    onPause: { cueID in workspace.pause(cueID) },
                                    onResume: { cueID in workspace.resume(cueID) },
                                    onStop: { cueID in
                                        core.stopCue(cueId: cueID)
                                        workspace.refresh()
                                    }
                                )
                            }
                        }
                    }
                    .padding(.horizontal, 8)
                    .frame(height: 27)
                    .background(.quaternary, in: RoundedRectangle(cornerRadius: 4))

                    HStack {
                        if let error = workspace.outputError {
                            Label(error, systemImage: "exclamationmark.triangle").help(error)
                            Button { workspace.outputError = nil } label: {
                                Label("Dismiss", systemImage: "xmark.circle").labelStyle(.iconOnly)
                            }.buttonStyle(.plain)
                        } else {
                            Text(nextCue?.notes ?? "")
                        }
                    }
                        .foregroundStyle(workspace.outputError == nil ? Color.secondary : Color.orange)
                        .lineLimit(1)
                        .padding(.horizontal, 8)
                        .frame(maxWidth: .infinity, minHeight: 26, alignment: .leading)
                        .overlay {
                            RoundedRectangle(cornerRadius: 4)
                                .strokeBorder(.quaternary)
                        }
                }
            }

            HStack(spacing: 8) {
                Spacer()
                transportButton("Stop All", symbol: "stop.fill") {
                    workspace.stopAll()
                }
                .disabled(snapshot.running.isEmpty)
                .help("Stop everything immediately, without a panic fade (\(keyboard.display(for: .stopAll) ?? "no shortcut"))")
                transportButton("Panic", symbol: "exclamationmark.octagon.fill") {
                    workspace.panic()
                }
                .disabled(snapshot.running.isEmpty && !snapshot.panicking)
                .help("Fade everything out over the panic duration; press again to hard stop (\(keyboard.display(for: .panic) ?? "no shortcut")).")
            }
            .controlSize(.small)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
    }

    private func goHelp(nextCue: CueDto?, blocked: Bool) -> String {
        if blocked {
            return "GO is blocked by double-GO protection. Release \(keyboard.display(for: .go) ?? "GO") or wait for the minimum GO interval."
        }
        if nextCue?.broken == true {
            return "This cue is broken: GO skips it and advances the playhead."
        }
        return "GO (\(keyboard.display(for: .go) ?? "no shortcut") anywhere in this window, except while typing)"
    }

    private func transportButton(
        _ title: String,
        symbol: String,
        action: @escaping () -> Void
    ) -> some View {
        Button(action: action) {
            Label(title, systemImage: symbol)
                .labelStyle(.titleAndIcon)
                .font(.caption)
        }
        .buttonStyle(.borderless)
        .accessibilityLabel(title)
    }

    @ViewBuilder private var notices: some View {
        if snapshot.engineFaulted {
            notice(
                "Playback engine stopped after an internal error. Saving is disabled; restart fineQ.",
                symbol: "exclamationmark.octagon.fill",
                tint: .red
            )
        }
        if let recovery = snapshot.recoveryNotice {
            HStack(spacing: 8) {
                Label(recovery, systemImage: "clock.arrow.circlepath")
                    .foregroundStyle(.orange)
                    .lineLimit(1)
                Spacer(minLength: 0)
                Button("Dismiss") {
                    core.clearRecoveryNotice()
                    workspace.refresh()
                }
                .buttonStyle(.link)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 5)
        }
    }

    private func notice(_ text: String, symbol: String, tint: Color) -> some View {
        Label(text, systemImage: symbol)
            .foregroundStyle(tint)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 16)
            .padding(.vertical, 5)
    }

    // MARK: - Toolbox

    private var cueTools: some View {
        let selected = selectedCue

        return HStack(spacing: 8) {
            if workspace.showMode {
                Label("Read-only", systemImage: "lock.fill")
                    .foregroundStyle(.secondary)
            } else {
                cueKindTools(Self.mediaCues)
                cueKindTools(Self.sequenceCues)
                cueKindTools([.network, .midi])

                toolGroup {
                    ForEach(TransportCueCommand.primary) { tool in
                        toolButton("Add \(tool.title) Cue", symbol: tool.symbol) {
                            tool.add(to: workspace, after: selected?.id)
                        }
                    }
                }

                toolGroup {
                    ForEach(TransportCueCommand.more) { tool in
                        toolButton("Add \(tool.title) Cue", symbol: tool.symbol) {
                            tool.add(to: workspace, after: selected?.id)
                        }
                    }
                }

                transportExtrasMenu(afterID: selected?.id)
            }

            Spacer()

            Button {
                workspace.showMode.toggle()
            } label: {
                Label(workspace.showMode ? "Exit Show Mode" : "Show Mode",
                      systemImage: workspace.showMode ? "eye.slash" : "eye")
                    .labelStyle(.iconOnly)
                    .font(.system(size: 16))
            }
            .buttonStyle(.bordered)
            .tint(workspace.showMode ? .red : .accentColor)
            .help(workspace.showMode
                  ? "Exit Show Mode (\(keyboard.display(for: .exitShowMode) ?? "no shortcut"))"
                  : "Enter Show Mode (\(keyboard.display(for: .enterShowMode) ?? "no shortcut"))")
            .accessibilityLabel(workspace.showMode ? "Exit Show Mode" : "Enter Show Mode")

            if !workspace.showMode, let selected {
                Menu {
                    CueActions(workspace: workspace, keyboard: keyboard, id: selected.id)
                } label: {
                    Label("Cue Actions", systemImage: "ellipsis.circle")
                        .labelStyle(.iconOnly)
                }
                .fixedSize()
                .help("Cue Actions")
            }
        }
        .controlSize(.large)
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
    }

    /// Compact overflow for the six less common transport actions. Their icons are now direct
    /// buttons too; this labeled menu stays for discoverability and for anyone who does not
    /// recognise the symbols. The wide labeled "Transport Cues" menu is intentionally gone.
    private func transportExtrasMenu(afterID: String?) -> some View {
        Menu {
            ForEach(TransportCueCommand.more) { tool in
                Button {
                    tool.add(to: workspace, after: afterID)
                } label: {
                    Label("Add \(tool.title) Cue", systemImage: tool.symbol)
                }
            }
        } label: {
            Label("More Transport Cues", systemImage: "ellipsis")
                .labelStyle(.iconOnly)
                .font(.system(size: 16))
                .frame(width: 32, height: 32)
                .contentShape(Rectangle())
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .help("More transport cues: Go To, Arm, Disarm, Target, Devamp and generic Control")
        .accessibilityLabel("More transport cues")
    }

    private func cueKindTools(_ kinds: [KindDto]) -> some View {
        toolGroup {
            ForEach(kinds, id: \.self) { kind in
                toolButton("Add \(kind.icon.title) Cue", symbol: kind.icon.symbol) {
                    workspace.selectedCueID = core.addCue(kind: kind, afterId: selectedCue?.id)
                }
            }
        }
    }

    private func toolGroup(@ViewBuilder content: () -> some View) -> some View {
        HStack(spacing: 0, content: content)
            .padding(.horizontal, 3)
            .background(.quaternary, in: RoundedRectangle(cornerRadius: 5))
    }

    private func toolButton(_ title: String, symbol: String, action: @escaping () -> Void) -> some View {
        Button {
            action()
            workspace.refresh()
        } label: {
            Label(title, systemImage: symbol)
                .labelStyle(.iconOnly)
                .font(.system(size: 15))
                .frame(width: 30, height: 32)
                .contentShape(Rectangle())
        }
        .buttonStyle(.borderless)
        .help(title)
    }

    // MARK: - Cue table

    private var rowFontSize: CGFloat {
        switch cueTextSize {
        case "small": 11
        case "large": 14
        default: 12
        }
    }

    /// Wraps every cell of a Group row in the file drop target so dropping anywhere on the
    /// row adds Audio children. Other rows fall through to the table-level drop, which
    /// inserts after the current selection.
    @ViewBuilder
    private func droppable<Content: View>(
        _ cue: CueDto,
        @ViewBuilder content: () -> Content
    ) -> some View {
        if cue.isGroup && !workspace.showMode {
            content().modifier(
                GroupRowDropTarget(
                    workspace: workspace,
                    cueID: cue.id,
                    highlighted: $dropTargetCueID
                )
            )
        } else {
            content()
        }
    }

    private var cueTable: some View {
        Table(snapshot.cues, selection: $workspace.selectedCueID) {
            TableColumn("") { cue in
                droppable(cue) { statusCell(cue) }
            }
            .width(44)
            TableColumn("Number") { cue in
                droppable(cue) {
                    Text(cue.number)
                        .monospacedDigit()
                        .font(.system(size: rowFontSize))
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
                        .font(.system(size: rowFontSize))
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
                        fontSize: rowFontSize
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
                        fontSize: rowFontSize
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
        .accessibilityHint(
            "Accepts audio files and fineQ shows. Audio becomes new Audio cues after the "
                + "selected cue, or inside the Group row it is dropped on."
        )
        .contextMenu(forSelectionType: String.self) { ids in
            if !workspace.showMode {
                if ids.count == 1, let id = ids.first {
                    CueActions(workspace: workspace, keyboard: keyboard, id: id)
                } else if ids.isEmpty {
                    TransportCueMenu(workspace: workspace, keyboard: keyboard, afterID: nil)
                    Divider()
                    ForEach(Self.mediaCues + Self.sequenceCues + Self.controlCues, id: \.self) { kind in
                        Button("Add \(kind.icon.title) Cue") {
                            workspace.selectedCueID = core.addCue(kind: kind, afterId: nil)
                            workspace.refresh()
                        }
                    }
                }
            }
        } primaryAction: { ids in
            guard !workspace.showMode, ids.count == 1 else { return }
            workspace.edit(ids.first)
        }
    }

    private func statusCell(_ cue: CueDto) -> some View {
        HStack(spacing: 4) {
            if cue.id == snapshot.playhead {
                Image(systemName: "arrow.right")
                    .foregroundStyle(Color.accentColor)
                    .accessibilityLabel("Standby")
                    .help("Standby")
            }
            if let running = snapshot.running.first(where: { $0.cueId == cue.id }) {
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
        return HStack(spacing: 6) {
            Image(systemName: icon.symbol)
                .foregroundStyle(cue.color.tint)
                .frame(width: 16)
                .accessibilityLabel(icon.title)
                .help(icon.title)
            if cue.flagged { Image(systemName: "flag.fill").accessibilityLabel("Flagged") }
            if cue.broken {
                Image(systemName: "exclamationmark.triangle")
                    .foregroundStyle(.orange)
                    .accessibilityLabel(cue.kind == .group ? "Child cue is broken" : "Missing target")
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
            Text(cue.displayName)
                .foregroundStyle(workspace.armed(cue) ? Color.primary : Color.secondary)
                .lineLimit(1)
                .truncationMode(.middle)
        }
        .font(.system(size: rowFontSize))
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
            guard let targetID = snapshot.targetOverrides[cue.id] ?? cue.targetCueId else { return "No target" }
            let name = snapshot.cues.first { $0.id == targetID }?.displayName ?? "Missing cue"
            return cue.kind == .control ? "\(String(describing: cue.controlAction).capitalized) → \(name)" : name
        case .group: return cue.summary
        case .wait, .memo:
            return ""
        }
    }

    private func timing(_ seconds: Double) -> some View {
        TimingText(seconds: seconds, fontSize: rowFontSize)
    }

    @ViewBuilder private var inspector: some View {
        if let cue = selectedCue {
            CueEditor(workspace: workspace, cue: cue, readOnly: workspace.showMode).id(cue.id)
        } else {
            Text(workspace.showMode ? "No Cue Selected — Show Mode" : "No Cue Selected")
                .foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    // MARK: - Keyboard

    private static func isTextEntry(_ responder: NSResponder?) -> Bool {
        if responder is NSTextView { return true }
        if let field = responder as? NSTextField, field.isEditable { return true }
        return false
    }

    private func handleKeyEvent(_ event: NSEvent) -> NSEvent? {
        guard let window = event.window,
              window.isKeyWindow,
              window == NSApp.keyWindow,
              window.attachedSheet == nil,
              NSApp.modalWindow == nil,
              !Self.isTextEntry(window.firstResponder) else { return event }

        let flags = event.modifierFlags.intersection([.command, .option, .control, .shift])

        if event.type == .keyUp {
            // Releasing GO re-arms the next key press (QLab's key-up rule), even when the
            // operator remapped GO to a chord.
            if let go = keyboard.binding(for: .go), go.matches(event) {
                workspace.rearmGo()
                return nil
            }
            guard flags.isEmpty,
                  let key = event.charactersIgnoringModifiers?.lowercased() else { return event }
            guard let cue = snapshot.cues.first(where: {
                ($0.hotkey ?? "").lowercased() == key
                    && $0.secondTriggerOnRelease
                    && workspace.armed($0)
            }) else { return event }
            core.releaseCue(cueId: cue.id)
            workspace.refresh()
            return nil
        }

        // Command-modified navigation is not remappable; reserved-chord checks keep custom
        // bindings off these combinations.
        if flags == [.command] {
            switch event.keyCode {
            case 125:
                selectCue(offset: 1)
                return nil
            case 126:
                selectCue(offset: -1)
                return nil
            case 123:
                NotificationCenter.default.post(name: .fineQEditorPreviousTab, object: nil)
                return nil
            case 124:
                NotificationCenter.default.post(name: .fineQEditorNextTab, object: nil)
                return nil
            case 51, 117:
                guard !event.isARepeat else { return nil }
                deleteSelectedCue()
                return nil
            default:
                break
            }
        }
        if flags == [.command, .shift] {
            switch event.keyCode {
            case 125:
                movePlayhead(forward: true)
                return nil
            case 126:
                movePlayhead(forward: false)
                return nil
            default:
                break
            }
        }

        let command = keyboard.command(matching: event)

        if event.isARepeat {
            // Repeats are only meaningful for GO/Panic suppression below.
            return (command == .go || command == .panic) ? nil : event
        }

        if command == .go {
            guard !snapshot.panicking else { return nil }
            workspace.keyGo(snapshot.playhead)
            return nil
        }
        if command == .panic {
            guard !snapshot.running.isEmpty || snapshot.panicking else { return event }
            escapePressed()
            return nil
        }

        // User-assigned hotkeys win over the built-in single-key transport shortcuts.
        if flags.isEmpty,
           let key = event.charactersIgnoringModifiers?.lowercased(),
           let cue = snapshot.cues.first(where: {
               ($0.hotkey ?? "").lowercased() == key && workspace.armed($0)
           }) {
            core.startCue(cueId: cue.id)
            workspace.refresh()
            return nil
        }

        guard let command else { return event }
        performKeyboardCommand(command)
        return nil
    }

    /// Dispatches one remapped operator command. Menu commands use the same store for their
    /// display; consuming the event here prevents the local monitor and the menu from both
    /// firing a modified shortcut.
    private func performKeyboardCommand(_ command: KeyboardCommand) {
        switch command {
        case .go, .panic:
            break // Handled with repeat/guard rules above.
        case .stopAll:
            workspace.stopAll()
        case .pauseAll:
            workspace.pauseAll()
        case .resumeAll:
            workspace.resumeAll()
        case .resetAll:
            workspace.resetAll()
        case .preview:
            workspace.preview(workspace.selectedCueID)
        case .audition:
            workspace.audition(workspace.selectedCueID)
        case .load:
            workspace.loadLastSelected()
        case .pauseSelected:
            togglePauseForSelection()
        case .flagSelected:
            toggleFlagForSelection()
        case .continueSelected:
            cycleContinueForSelection()
        case .panicSelected:
            panicSelectedPressed()
        case .startCue:
            guard let cue = selectedCue, workspace.armed(cue), !snapshot.panicking else { return }
            workspace.startCue(cue.id)
        case .pauseCue:
            guard let id = workspace.selectedCueID,
                  let running = snapshot.running.first(where: { $0.cueId == id }) else { return }
            if running.paused {
                workspace.resume(id)
            } else {
                workspace.pause(id)
            }
        case .stopCue:
            workspace.stopCue(workspace.selectedCueID)
        case .editName:
            guard !workspace.showMode else { return }
            workspace.edit(workspace.selectedCueID)
        case .duplicateCue:
            guard !workspace.showMode else { return }
            workspace.duplicate(workspace.selectedCueID)
        case .moveCueUp:
            guard !workspace.showMode, let cue = selectedCue else { return }
            core.moveCue(cueId: cue.id, delta: -1)
            workspace.refresh()
        case .moveCueDown:
            guard !workspace.showMode, let cue = selectedCue else { return }
            core.moveCue(cueId: cue.id, delta: 1)
            workspace.refresh()
        case .setStandby:
            workspace.standby(workspace.selectedCueID)
        case .revealStandby:
            workspace.selectedCueID = snapshot.playhead
        case .selectCue:
            guard !workspace.showsWelcome else { return }
            promptForCueNumber(title: "Select cue by number", informativeText: "Enter the cue number.") { number in
                guard let cue = snapshot.cues.first(where: { $0.number == number }) else {
                    workspace.outputError = "No cue numbered \(number)."
                    return
                }
                workspace.selectedCueID = cue.id
            }
        case .movePlayhead:
            guard !workspace.showsWelcome else { return }
            promptForCueNumber(
                title: "Move the playhead to cue number",
                informativeText: "Enter the cue number."
            ) { number in
                guard let cue = snapshot.cues.first(where: { $0.number == number }) else {
                    workspace.outputError = "No cue numbered \(number)."
                    return
                }
                workspace.standby(cue.id)
                workspace.selectedCueID = cue.id
            }
        case .nextSequence:
            guard !workspace.showsWelcome else { return }
            stepSequence(forward: true)
        case .previousSequence:
            guard !workspace.showsWelcome else { return }
            stepSequence(forward: false)
        case .showWarnings:
            guard !workspace.showsWelcome else { return }
            workspace.presentedSheet = .warnings
        case .enterShowMode:
            guard !workspace.showsWelcome else { return }
            workspace.showMode = true
        case .exitShowMode:
            guard !workspace.showsWelcome else { return }
            workspace.showMode = false
        case .showInspector:
            guard !workspace.showsWelcome else { return }
            toggleInspectorWindow { openWindow(id: "inspector") }
        case .addTransportCue1, .addTransportCue2, .addTransportCue3, .addTransportCue4, .addTransportCue5:
            guard let action = command.transportAction else { return }
            workspace.addControlCue(action, after: workspace.selectedCueID)
        }
    }

    /// Single Escape panics; a second Escape (or pressing while already panicking) hard stops.
    private func escapePressed() {
        let now = ProcessInfo.processInfo.systemUptime
        if snapshot.panicking || now - lastEscape < 0.6 {
            workspace.stopAll()
        } else {
            workspace.panic()
        }
        lastEscape = now
    }

    /// `S` panics the selected cue; double-tapping `S` hard-stops it.
    private func panicSelectedPressed() {
        let now = ProcessInfo.processInfo.systemUptime
        let doubleTap = now - lastPanicSelected < 0.6
        lastPanicSelected = now
        guard let id = workspace.selectedCueID else { return }
        if doubleTap {
            core.stopCue(cueId: id)
            workspace.refresh()
        } else {
            workspace.panicSelected()
        }
    }

    private func syncPlayheadToSelection(_ newValue: String?) {
        guard workspace.snapshot.lockPlayheadToSelection,
              let newValue,
              workspace.snapshot.playhead != newValue,
              workspace.snapshot.cues.contains(where: { $0.id == newValue }) else { return }
        workspace.standby(newValue)
    }

    private func selectCue(offset: Int) {
        let cues = snapshot.cues
        guard !cues.isEmpty else { return }
        let currentID = workspace.selectedCueID ?? snapshot.playhead
        let index = cues.firstIndex { $0.id == currentID } ?? (offset > 0 ? -1 : cues.count)
        let next = min(max(index + offset, 0), cues.count - 1)
        workspace.selectedCueID = cues[next].id
    }

    private func movePlayhead(forward: Bool) {
        if forward { core.playheadNext() } else { core.playheadPrev() }
        workspace.refresh()
        if workspace.snapshot.lockPlayheadToSelection,
           let playhead = workspace.snapshot.playhead {
            workspace.selectedCueID = playhead
        }
    }

    private func stepSequence(forward: Bool) {
        if forward { core.playheadNextSequence() } else { core.playheadPrevSequence() }
        workspace.refresh()
        if workspace.snapshot.lockPlayheadToSelection {
            workspace.selectedCueID = workspace.snapshot.playhead
        }
    }

    private func deleteSelectedCue() {
        guard !workspace.showMode,
              let cue = selectedCue,
              snapshot.running.isEmpty else { return }
        core.deleteCue(cueId: cue.id)
        workspace.selectedCueID = nil
        workspace.refresh()
    }

    private func togglePauseForSelection() {
        guard let id = workspace.selectedCueID,
              let running = snapshot.running.first(where: { $0.cueId == id }) else { return }
        if running.paused {
            workspace.resume(id)
        } else {
            workspace.pause(id)
        }
    }

    private func toggleFlagForSelection() {
        guard !workspace.showMode, let cue = selectedCue else { return }
        workspace.updateEditable(cue.id) { $0.flagged.toggle() }
    }

    private func cycleContinueForSelection() {
        guard !workspace.showMode,
              let cue = selectedCue,
              !workspace.sequenceLocked(cue) else { return }
        workspace.updateEditable(cue.id) { $0.continueMode = $0.continueMode.next }
    }

    private func go(_ id: String?) {
        guard let id else { return }
        workspace.noteGo()
        core.goIfOnStandby(cueId: id)
        workspace.refresh()
    }
}

/// Monospaced timing label shared by the table cells and the Post-Wait column.
private struct TimingText: View {
    let seconds: Double
    let fontSize: CGFloat

    var body: some View {
        Text(seconds == 0 ? "—" : "\(seconds.formatted(.number.precision(.fractionLength(0...2)))) s")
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
        if let live = progress.state, live.phase == .preWait, live.progress >= 0 {
            let fraction = min(max(live.progress, 0), 1)
            let seconds = showsRemaining
                ? cue.preWaitSecs * (1 - fraction)
                : cue.preWaitSecs * fraction
            TimingText(seconds: seconds, fontSize: fontSize)
        } else {
            TimingText(seconds: cue.preWaitSecs, fontSize: fontSize)
        }
    }
}

/// Duration/Remaining cell with the thin progress bar under it.
private struct DurationCell: View {
    @ObservedObject var progress: RunningModel.CueProgress
    let cue: CueDto
    let total: Double
    let showsRemaining: Bool
    let fontSize: CGFloat

    var body: some View {
        let live = progress.state.flatMap { $0.phase == .action && $0.progress >= 0 ? $0 : nil }
        let seconds: Double = {
            guard let live, total > 0 else { return total }
            let fraction = min(max(live.progress, 0), 1)
            return showsRemaining ? total * (1 - fraction) : total * fraction
        }()
        return Group {
            if cue.looping { Text("∞") }
            else { TimingText(seconds: seconds, fontSize: fontSize) }
        }
            .frame(maxWidth: .infinity, alignment: .trailing)
            .overlay(alignment: .bottomLeading) {
                if let live {
                    GeometryReader { geometry in
                        Rectangle()
                            .fill(live.paused ? Color.secondary : Color.accentColor)
                            .frame(width: geometry.size.width * min(live.progress, 1))
                    }
                    .frame(height: 2)
                    .accessibilityHidden(true)
                }
            }
            .accessibilityValue(live.map {
                showsRemaining
                    ? "\(max(0, total - total * $0.progress).formatted(.number.precision(.fractionLength(0...1)))) seconds remaining"
                    : $0.progress.formatted(.percent)
            } ?? "")
    }
}

/// File drop target for one Group row: audio files become children of the group instead of
/// siblings of the selection. Highlighting is shared so only the hovered row tints.
private struct GroupRowDropTarget: ViewModifier {
    @ObservedObject var workspace: ShowWorkspace
    let cueID: String
    @Binding var highlighted: String?

    func body(content: Content) -> some View {
        content
            .dropDestination(for: URL.self) { urls, _ in
                let handled = workspace.handleDroppedItems(
                    urls,
                    ontoCueID: cueID,
                    source: .cueList
                )
                highlighted = nil
                return handled
            } isTargeted: { targeted in
                if targeted {
                    highlighted = cueID
                } else if highlighted == cueID {
                    highlighted = nil
                }
            }
            .background(
                highlighted == cueID
                    ? Color.accentColor.opacity(0.16)
                    : Color.clear
            )
    }
}

/// Transient sheets (warnings, settings) must never be resurrected by AppKit window state
/// restoration: the operator opens them for a moment, not as part of the next launch.
struct TransientSheetWindow: NSViewRepresentable {
    final class Probe: NSView {
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            window?.isRestorable = false
        }
    }

    func makeNSView(context: Context) -> Probe { Probe() }
    func updateNSView(_ view: Probe, context: Context) {}
}

private struct CueWindowChrome: NSViewRepresentable {
    let edited: Bool

    final class WindowProbe: NSView {
        var edited = false {
            didSet { window?.isDocumentEdited = edited }
        }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            guard let window else { return }
            window.isMovableByWindowBackground = true
            window.titlebarSeparatorStyle = .none
            window.isDocumentEdited = edited
        }
    }

    func makeNSView(context: Context) -> WindowProbe { WindowProbe() }
    func updateNSView(_ view: WindowProbe, context: Context) { view.edited = edited }
}

extension CueDto {
    var displayName: String {
        name.isEmpty ? "Untitled cue" : name
    }
}

extension KindDto {
    var icon: (title: String, symbol: String) {
        switch self {
        case .audio: ("Audio", "speaker.wave.2")
        case .fade: ("Fade", "line.diagonal")
        case .group: ("Group", "folder")
        case .wait: ("Wait", "hourglass")
        case .control: ("Control", "switch.2")
        case .network: ("Network", "network")
        case .midi: ("MIDI", "pianokeys")
        case .memo: ("Memo", "note.text")
        }
    }
}
