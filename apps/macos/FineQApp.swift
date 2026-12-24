import AppKit
import SwiftUI
import UniformTypeIdentifiers

@main
@MainActor
struct FineQApp: App {
    @StateObject private var workspace = ShowWorkspace()
    @StateObject private var keyboard = KeyboardBindings()
    @NSApplicationDelegateAdaptor(FineQAppDelegate.self) private var delegate

    init() {
        Updater.shared.scheduleAutomaticCheck()
        // Local crash capture and the termination heartbeat start unconditionally; network
        // enrollment and uploads wait for the opt-in in Settings.
        CrashReporter.shared.start()
    }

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
                .onAppear {
                    delegate.workspace = workspace
                    ErrorCenter.shared.windowDidAppear()
                }
                .onReceive(NotificationCenter.default.publisher(for: .fineQLaunchScreenFinished)) { _ in
                    ErrorCenter.shared.windowDidAppear()
                }
                .onChange(of: workspace.lastFailure) { failure in
                    guard let failure else { return }
                    ErrorCenter.shared.reportFailure(code: failure.code, cueKind: failure.cueKind)
                }
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 760, height: 500)

        Window("fineQ", id: "cue-list") {
            CueListView(workspace: workspace, keyboard: keyboard)
                .focusedSceneObject(workspace)
                .modifier(LaunchScreenHandoff(workspace: workspace))
                .onAppear {
                    delegate.workspace = workspace
                    // A restored cue-list window must not end the Welcome flow during the
                    // launch screen; real openings set `showsWelcome` themselves.
                    if LaunchScreenController.shared.hasFinished {
                        workspace.showsWelcome = false
                    }
                    ErrorCenter.shared.windowDidAppear()
                }
                .onReceive(NotificationCenter.default.publisher(for: .fineQLaunchScreenFinished)) { _ in
                    ErrorCenter.shared.windowDidAppear()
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
            CommandGroup(after: .appInfo) {
                Button("Check for Updates…") { Updater.shared.checkForUpdates(interactive: true) }
            }
            CommandGroup(replacing: .newItem) {
                Button("New Show") { workspace.newShow() }
                    .keyboardShortcut("n")
                    .disabled(workspace.showMode)
                Button("Open Show…") { workspace.chooseShow() }
                    .keyboardShortcut("o")
                    .disabled(workspace.showMode)
                Button("Import MusiCue Workspace…") { workspace.chooseMusicueToImport() }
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
func toggleInspectorWindow(open: () -> Void) {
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
struct CueActions: View {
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
            if !workspace.showMode {
                BulkCueMenu(workspace: workspace)
            }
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
                if let cue, cue.isGroup {
                    Button(workspace.isGroupCollapsed(cue.id) ? "Expand Group" : "Collapse Group") {
                        workspace.toggleGroupExpanded(cue.id)
                    }
                    if !workspace.showMode {
                        Menu("Add Child Cue") {
                            ForEach([KindDto.audio, .fade, .group, .wait, .control, .network, .midi, .memo], id: \.self) { kind in
                                Button(kind.icon.title) {
                                    workspace.selectedCueID = workspace.core.addChild(parent: cue.id, kind: kind)
                                    workspace.collapsedGroupIDs.remove(cue.id)
                                    workspace.refresh()
                                }
                            }
                        }
                        Button("Ungroup") {
                            workspace.ungroup(cue.id)
                        }
                        .disabled(!workspace.snapshot.running.isEmpty)
                    }
                }
                if !workspace.showMode, let cue {
                    Button("Group Selected Cue") {
                        workspace.groupSelection()
                    }
                    .disabled(!workspace.snapshot.running.isEmpty)
                    if cue.parentId != nil {
                        Button("Move Out of Group") {
                            workspace.moveOutOfGroup([cue.id])
                        }
                        .disabled(!workspace.snapshot.running.isEmpty)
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
struct TransportCueMenu: View {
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
    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject var keyboard: KeyboardBindings
    @Environment(\.openWindow) private var openWindow

    private var core: Core { workspace.core }
    private var snapshot: Snapshot { workspace.snapshot }
    @FocusState private var tableFocused: Bool
    @State private var keyMonitor: Any?
    @State private var showsActiveCues = false
    @State private var showsShowModeInfo = false
    @State private var lastEscape: TimeInterval = 0
    @State private var lastPanicSelected: TimeInterval = 0
    @AppStorage("fineq.cueListTextSize") private var cueTextSize = "medium"
    @AppStorage("fineq.timingShowsRemaining") private var showsRemaining = false
    @State private var engineFaultReported = false
    private var selectedCue: CueDto? {
        snapshot.cues.first { $0.id == workspace.selectedCueID }
    }

    var body: some View {
        VStack(spacing: 0) {
            header
            transport
            notices
            Divider()
            cueTools
            Divider()

            VSplitView {
                CueListTable(
                    workspace: workspace,
                    keyboard: keyboard,
                    selection: $workspace.selectedCueIDs,
                    showsRemaining: showsRemaining,
                    fontSize: rowFontSize,
                    tableFocused: $tableFocused
                )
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
        .dropDestination(for: URL.self) { urls, _ in
            guard !workspace.showMode else { return false }
            return workspace.handleDroppedItems(urls, source: .cueList)
        } isTargeted: { _ in }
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
            case .musicueImport:
                if let url = workspace.musicueImportURL {
                    MusicueImportSheet(workspace: workspace, sourceURL: url)
                }
            case .bulkFade:
                BulkFadeSheet(workspace: workspace)
            }
        }
        .onChange(of: workspace.snapshot.engineFaulted) { faulted in
            if faulted {
                guard !engineFaultReported else { return }
                engineFaultReported = true
                ErrorCenter.shared.reportFailure(code: ErrorCode.engineFaulted)
            } else {
                engineFaultReported = false
            }
        }
        .onChange(of: workspace.lastFailure) { failure in
            guard let failure else { return }
            ErrorCenter.shared.reportFailure(code: failure.code, cueKind: failure.cueKind)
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
            // A restored faulted show reports once; the notice waits until a window is up.
            if workspace.snapshot.engineFaulted, !engineFaultReported {
                engineFaultReported = true
                ErrorCenter.shared.reportFailure(code: ErrorCode.engineFaulted)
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
            // Poll the cheap live state at 10 Hz for playback progress, and at 2 Hz while idle
            // so autosave dirty changes still reach the window chrome. Rebuilding the whole
            // snapshot on every tick used to re-diff the entire table and burn a CPU core.
            while !Task.isCancelled {
                let interval: Duration = snapshot.running.isEmpty
                    ? .milliseconds(500)
                    : .milliseconds(100)
                do {
                    try await Task.sleep(for: interval)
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
                Button {
                    showsShowModeInfo.toggle()
                } label: {
                    HStack(spacing: 4) {
                        Image(systemName: "eye")
                            .font(.system(size: 11, weight: .semibold))
                            .accessibilityHidden(true)
                        Text("SHOW MODE")
                    }
                    .font(.caption.bold())
                    .foregroundStyle(.white)
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(Color.accentColor, in: Capsule())
                }
                .buttonStyle(.plain)
                .help("Show Mode is on. Click for details.")
                .accessibilityLabel("Show mode is on")
                .accessibilityHint("Opens an explanation of Show Mode and how to exit")
                .popover(isPresented: $showsShowModeInfo, arrowEdge: .top) {
                    showModeInfo
                }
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

    private var showModeInfo: some View {
        VStack(alignment: .leading, spacing: 10) {
            Label("Show Mode", systemImage: "eye.fill")
                .font(.headline)
                .foregroundStyle(Color.accentColor)
            Text("Editing, the cue toolbox and context menus are read-only while Show Mode is on.")
            Text("GO and transport controls stay available, and Escape still triggers Panic.")
            Text("Exit from the Show Mode button in the tool strip, the Show Mode menu item, or with \(keyboard.display(for: .exitShowMode) ?? "the shortcut set in Settings").")
                .foregroundStyle(.secondary)
            Button("Exit Show Mode") {
                showsShowModeInfo = false
                workspace.showMode = false
            }
        }
        .font(.callout)
        .multilineTextAlignment(.leading)
        .frame(width: 320, alignment: .leading)
        .padding(16)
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
                cueKindTools(CueKindGroup.media)
                cueKindTools(CueKindGroup.sequence)
                cueKindTools(CueKindGroup.control)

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

            ShowModeToggle(
                isShowMode: $workspace.showMode,
                enterShortcut: keyboard.display(for: .enterShowMode),
                exitShortcut: keyboard.display(for: .exitShowMode)
            )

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
        .frame(minHeight: 50)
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

    @ViewBuilder private var inspector: some View {
        if let cue = selectedCue {
            CueEditor(workspace: workspace, cue: cue, readOnly: workspace.showMode).id(cue.id)
        } else {
            Text(workspace.showMode ? "No Cue Selected (Show Mode)" : "No Cue Selected")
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
            case 29: // ⌘0: Group (wraps selected cues like QLab)
                guard !event.isARepeat, !workspace.showMode else { return nil }
                workspace.groupSelection()
                return nil
            case 18: // ⌘1: Audio
                guard !event.isARepeat, !workspace.showMode else { return nil }
                workspace.addCue(.audio, after: workspace.selectedCueID)
                return nil
            case 26: // ⌘7: Fade
                guard !event.isARepeat, !workspace.showMode else { return nil }
                workspace.addCue(.fade, after: workspace.selectedCueID)
                return nil
            case 28: // ⌘8: Network
                guard !event.isARepeat, !workspace.showMode else { return nil }
                workspace.addCue(.network, after: workspace.selectedCueID)
                return nil
            case 25: // ⌘9: MIDI
                guard !event.isARepeat, !workspace.showMode else { return nil }
                workspace.addCue(.midi, after: workspace.selectedCueID)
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
        case .auditionGo:
            if let playhead = snapshot.playhead {
                workspace.audition(playhead)
            }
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
        case .editNumber:
            workspace.editField(.number, for: workspace.selectedCueID)
        case .editName:
            guard !workspace.showMode else { return }
            workspace.edit(workspace.selectedCueID)
        case .editNotes:
            workspace.editField(.notes, for: workspace.selectedCueID)
        case .editTarget:
            workspace.editField(.target, for: workspace.selectedCueID)
        case .editPreWait:
            workspace.editField(.preWait, for: workspace.selectedCueID)
        case .editDuration:
            workspace.editField(.duration, for: workspace.selectedCueID)
        case .editPostWait:
            workspace.editField(.postWait, for: workspace.selectedCueID)
        case .duplicateCue:
            guard !workspace.showMode else { return }
            workspace.duplicate(workspace.selectedCueID)
        case .moveCueUp:
            guard !workspace.showMode else { return }
            workspace.nudgeSelection(up: true)
        case .moveCueDown:
            guard !workspace.showMode else { return }
            workspace.nudgeSelection(up: false)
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
        case .expandAllGroups:
            workspace.expandAllGroups()
        case .collapseAllGroups:
            workspace.collapseAllGroups()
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
        let cues = workspace.visibleCues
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
        guard !workspace.showMode, snapshot.running.isEmpty else { return }
        workspace.deleteCues(workspace.selectedCueIDs)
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

extension KindDto {
    var icon: (title: String, symbol: String) {
        switch self {
        case .audio: ("Audio", "speaker.wave.2")
        case .fade: ("Fade", "chart.xyaxis.line")
        case .group: ("Group", "folder")
        case .wait: ("Wait", "hourglass")
        case .control: ("Control", "switch.2")
        case .network: ("Network", "network")
        case .midi: ("MIDI", "pianokeys")
        case .memo: ("Memo", "note.text")
        }
    }
}

/// Explicit macOS 13+ sliding Edit / View toggle for Show Mode. Avoids AppKit bezel
/// styling glitches on SDK 15.5 builds.
private struct ShowModeToggle: View {
    @Binding var isShowMode: Bool
    let enterShortcut: String?
    let exitShortcut: String?
    @State private var hovered = false

    private let trackShape = RoundedRectangle(cornerRadius: 7, style: .continuous)
    private let thumbShape = RoundedRectangle(cornerRadius: 5, style: .continuous)

    var body: some View {
        Button {
            isShowMode.toggle()
        } label: {
            ZStack(alignment: .leading) {
                thumbShape
                    .fill(isShowMode ? Color.accentColor : Color.primary.opacity(hovered ? 0.22 : 0.17))
                    .overlay {
                        thumbShape.strokeBorder(
                            isShowMode ? Color.white.opacity(0.22) : Color.primary.opacity(0.22),
                            lineWidth: 1
                        )
                    }
                    .frame(width: 28, height: 26)
                    .offset(x: isShowMode ? 28 : 0)

                HStack(spacing: 0) {
                    Image(systemName: "pencil")
                        .font(.system(size: 13, weight: isShowMode ? .regular : .semibold))
                        .foregroundStyle(isShowMode ? Color.secondary : Color.primary)
                        .frame(width: 28, height: 26)

                    Image(systemName: "eye")
                        .font(.system(size: 12.5, weight: isShowMode ? .semibold : .regular))
                        .foregroundStyle(isShowMode ? Color.white : Color.secondary)
                        .frame(width: 28, height: 26)
                }
            }
            .animation(.spring(response: 0.22, dampingFraction: 0.85), value: isShowMode)
            .padding(3)
            .background(Color.primary.opacity(hovered ? 0.11 : 0.08), in: trackShape)
            .overlay {
                trackShape.strokeBorder(Color.primary.opacity(0.16), lineWidth: 1)
            }
            .contentShape(trackShape)
        }
        .buttonStyle(.plain)
        .onHover { hovered = $0 }
        .help(isShowMode
              ? "Show Mode (view only). Click to edit (\(exitShortcut ?? "no shortcut"))"
              : "Edit Mode. Click to enter Show Mode (\(enterShortcut ?? "no shortcut"))")
        .accessibilityElement(children: .ignore)
        .accessibilityAddTraits(.isButton)
        .accessibilityLabel("Show Mode")
        .accessibilityValue(isShowMode ? "View only" : "Editing")
        .accessibilityHint(isShowMode ? "Returns to Edit Mode" : "Enters Show Mode")
    }
}
