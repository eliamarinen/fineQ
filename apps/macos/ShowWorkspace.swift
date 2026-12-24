import AppKit
import AVFoundation
import Combine
import UniformTypeIdentifiers

/// Where a file drop or open request came from. Welcome and Finder/Dock openings create a
/// show when the workspace is still showing the Welcome window, then import audio into it.
enum FileDropSource {
    case cueList
    case welcome
    case external
}

/// The files in one drop, classified before anything touches the show.
struct DroppedFiles {
    var shows: [URL] = []
    var musicue: [URL] = []
    var audio: [URL] = []
    var unsupported: [URL] = []

    var isEmpty: Bool { shows.isEmpty && musicue.isEmpty && audio.isEmpty && unsupported.isEmpty }
}

/// The cue-list window presents at most one sheet at a time.
///
/// A single optional item drives the presentation instead of two independent `Bool`
/// bindings: stacked `.sheet(isPresented:)` modifiers are unsupported by SwiftUI and can
/// present the wrong sheet (or resurrect one) while the scene is being restored at launch.
enum WorkspaceSheet: String, Identifiable {
    case warnings
    case settings
    case musicueImport
    case bulkFade

    var id: String { rawValue }
}

/// Basics inspector field focus targets matching QLab's single-key edit shortcuts.
enum CueEditorField: Equatable {
    case number
    case name
    case notes
    case target
    case preWait
    case duration
    case postWait
}

/// Live progress of running cues, published separately from `Snapshot`.
///
/// The cue list observes `Snapshot`. Republishing the whole snapshot on every clock tick made
/// SwiftUI rebuild and re-diff the entire `Table` 20 times a second, which pegged a CPU core
/// during playback. Progress-only state lives here instead.
///
/// Each cue also gets its own `CueProgress` object. A timing cell observes only its cue's
/// object, so a 10 Hz tick invalidates the cells of the cues that are actually running instead
/// of every row in the table (which made the cost grow with show size).
@MainActor
final class RunningModel: ObservableObject {
    /// Progress of one cue; `nil` while the cue is not running. Observed by that row's cells.
    final class CueProgress: ObservableObject {
        @Published fileprivate(set) var state: RunningDto?

        fileprivate func update(_ next: RunningDto?) {
            if state != next { state = next }
        }
    }

    /// Same values as `Snapshot.running`, refreshed at a display-only rate while cues run.
    /// Observed by the Active Cues popover.
    @Published private(set) var running: [RunningDto] = []

    private var perCue: [String: CueProgress] = [:]
    private var runningIDs: Set<String> = []

    /// Stable observable for one cue's cells. Objects persist after a cue finishes so a cell
    /// keeps its subscription while the row stays on screen.
    func progress(for cueID: String) -> CueProgress {
        if let existing = perCue[cueID] { return existing }
        let created = CueProgress()
        perCue[cueID] = created
        return created
    }

    /// Publishes only when the values actually changed, so a paused or stalled cue costs nothing.
    func replace(with next: [RunningDto]) {
        if running != next { running = next }
        for cue in next {
            progress(for: cue.cueId).update(cue)
        }
        let ids = Set(next.map(\.cueId))
        for id in runningIDs.subtracting(ids) {
            progress(for: id).update(nil)
        }
        runningIDs = ids
    }
}

/// A failure that should open the native error window. It carries only a stable code and a
/// cue-kind token; the exception text and the show name never leave the caller.
struct WorkspaceFailure: Equatable {
    let code: String
    let cueKind: String
    let nonce: Int
}

@MainActor
final class ShowWorkspace: ObservableObject {
    static let fineqShowType = UTType(exportedAs: "app.fineq.show", conformingTo: .package)
    static let musicueType = UTType(filenameExtension: "musicue") ?? UTType(importedAs: "com.musicue.workspace", conformingTo: .zip)
    private static let recentShowsKey = "fineq.recentShowPaths"
    private static let showModeKey = "fineq.showMode"
    private static let maxRecentShows = 8

    let core: Core
    private let output: ShowOutput
    let input = ShowInput()
    @Published var oscEnabled = false
    @Published var midiEnabled = false
    @Published var outputError: String?
    @Published private var lengths: [String: Double] = [:]
    private var mediaPaths: Set<String> = []
    @Published private(set) var snapshot: Snapshot
    /// Display-only progress of running cues. Views that animate progress observe this instead
    /// of `snapshot`, so playback does not rebuild the cue table on every tick.
    let runningModel = RunningModel()
    @Published private(set) var recentShowURLs: [URL] = []
    @Published var selectedCueID: String? {
        didSet { syncSelectionFromPrimary() }
    }
    /// Multi-row selection for bulk actions. `selectedCueID` stays the primary cue used by the
    /// inspector, transport commands and menu shortcuts, and always belongs to this set.
    @Published var selectedCueIDs: Set<String> = [] {
        didSet { syncPrimaryFromSelection() }
    }
    /// Guards the two selection properties from recursive didSet updates.
    private var syncingSelection = false
    /// Groups currently collapsed in the cue list (UI-only; does not touch the show tree or undo).
    @Published var collapsedGroupIDs: Set<String> = []
    @Published var focusNameID: String?
    @Published var focusField: (cueID: String, field: CueEditorField)?
    @Published var showsWelcome = true
    /// Show loading and saving failures that the app-level error window presents. A new
    /// nonce makes every failure observable, even when the code repeats.
    @Published private(set) var lastFailure: WorkspaceFailure?
    private var failureCount = 0
    /// Read-only performance mode. Disables editing, context menus and the cue toolbox.
    /// Persisted so relaunching during a show returns to the same safe mode.
    @Published var showMode = UserDefaults.standard.bool(forKey: ShowWorkspace.showModeKey) {
        didSet { UserDefaults.standard.set(showMode, forKey: Self.showModeKey) }
    }
    /// The one sheet the cue-list window may present (warnings, settings or MusiCue import).
    /// `nil` at launch and after any show replacement, so no modal can appear without an operator action.
    @Published var presentedSheet: WorkspaceSheet?
    /// Source `.musicue` archive currently being previewed in `MusicueImportSheet`.
    @Published var musicueImportURL: URL?
    /// Uptime of the last manual GO, used to debounce external triggers.
    private(set) var lastManualGo: TimeInterval = 0
    /// Finder/Dock open events can arrive through both SwiftUI's `onOpenURL` and the app
    /// delegate; identical URLs within a short window are handled only once.
    private var recentExternalOpens: [String: TimeInterval] = [:]

    init() {
        let output = ShowOutput()
        self.output = output
        core = Core.live(sink: output)
        snapshot = core.snapshot()
        recentShowURLs = Self.loadRecentShowURLs()
        output.workspace = self
        input.workspace = self
        output.reportDevices()
    }

    var hasUnsavedChanges: Bool {
        snapshot.isDirty
    }

    var displayTitle: String {
        guard let path = snapshot.filePath else { return snapshot.title }
        return URL(fileURLWithPath: path).deletingPathExtension().lastPathComponent
    }

    func edit(_ id: String?) {
        guard let cue = snapshot.cues.first(where: { $0.id == id }) else { return }
        selectedCueID = cue.id
        focusNameID = cue.id
    }

    func editField(_ field: CueEditorField, for id: String?) {
        guard !showMode, let cue = snapshot.cues.first(where: { $0.id == id }) else { return }
        selectedCueID = cue.id
        focusField = (cueID: cue.id, field: field)
    }

    // MARK: - Selection

    /// A direct assignment to the primary cue selects just that cue. Bulk table changes go
    /// through `selectedCueIDs` and keep the primary if it is still part of the selection.
    private func syncSelectionFromPrimary() {
        guard !syncingSelection else { return }
        syncingSelection = true
        defer { syncingSelection = false }
        if let id = selectedCueID {
            ensureAncestorsExpanded(for: id)
            selectedCueIDs = [id]
        } else if !selectedCueIDs.isEmpty {
            selectedCueIDs = []
        }
    }

    private func syncPrimaryFromSelection() {
        guard !syncingSelection else { return }
        syncingSelection = true
        defer { syncingSelection = false }
        guard !selectedCueIDs.isEmpty else {
            if selectedCueID != nil { selectedCueID = nil }
            return
        }
        if let primary = selectedCueID, selectedCueIDs.contains(primary) { return }
        // Keep the primary deterministic: the first selected cue in tree order.
        selectedCueID = snapshot.cues.first { selectedCueIDs.contains($0.id) }?.id
    }

    /// Drops ids that no longer exist after a delete, undo or show replacement.
    private func pruneSelection() {
        let valid = Set(snapshot.cues.map(\.id))
        if !selectedCueIDs.isSubset(of: valid) {
            selectedCueIDs.formIntersection(valid)
        }
        if let primary = selectedCueID, !valid.contains(primary) {
            selectedCueID = snapshot.cues.first { selectedCueIDs.contains($0.id) }?.id
        }
    }

    func standby(_ id: String?) {
        guard let id, snapshot.cues.contains(where: { $0.id == id }) else { return }
        core.setPlayhead(cueId: id)
        refresh()
    }

    func noteGo() {
        lastManualGo = ProcessInfo.processInfo.systemUptime
    }

    /// Keyboard/GO-button GO with the stale-standby guard and key-up re-arm applied.
    @discardableResult
    func keyGo(_ id: String?) -> Bool {
        guard let id else { return false }
        noteGo()
        let fired = core.keyGoIfOnStandby(cueId: id)
        refresh()
        return fired
    }

    /// Space was released: allow the next key press to fire GO again.
    func rearmGo() {
        core.rearmGo()
    }

    func panic() {
        core.panic()
        refresh()
    }

    /// Panic just the selected cue (`S`).
    func panicSelected() {
        guard let id = selectedCueID else { return }
        core.panicCue(cueId: id)
        refresh()
    }

    func hardStopAudio() {
        core.hardStop()
        refresh()
    }

    /// Immediate workspace Stop All (no panic fade).
    func stopAll() {
        core.stopAll()
        refresh()
    }

    /// Workspace Reset All: hard stop, rewind and load the first cue of every list.
    func resetAll() {
        core.resetAll()
        refresh()
        selectedCueID = snapshot.playhead
    }

    /// Starts a cue directly without moving the playhead (the Cue menu's Start Cue action).
    func startCue(_ id: String?) {
        guard let id else { return }
        core.startCue(cueId: id)
        refresh()
    }

    func pause(_ id: String) {
        core.pauseCue(cueId: id)
        refresh()
    }

    func resume(_ id: String) {
        core.resumeCue(cueId: id)
        refresh()
    }

    /// Stops one cue (the clicked row in a context menu, or the selected cue).
    func stopCue(_ id: String?) {
        guard let id else { return }
        core.stopCue(cueId: id)
        refresh()
    }

    func pauseAll() {
        core.pauseAll()
        refresh()
    }

    func resumeAll() {
        core.resumeAll()
        refresh()
    }

    /// Loads the selected cue (and its audio) without starting it or moving the playhead.
    func load(_ id: String?) {
        guard let id else { return }
        core.loadCue(cueId: id, time: 0)
        refresh()
    }

    /// QLab's L: load the most recently selected cue and move the playhead to it.
    func loadLastSelected() {
        guard let id = selectedCueID, snapshot.cues.contains(where: { $0.id == id }) else { return }
        core.setPlayhead(cueId: id)
        core.loadCue(cueId: id, time: 0)
        refresh()
    }

    func resetCue(_ id: String?) {
        guard let id else { return }
        core.resetCue(cueId: id)
        refresh()
    }

    func gotoCue(_ id: String?) {
        guard let id else { return }
        core.gotoCue(cueId: id)
        refresh()
    }

    /// Duplicates a cue subtree in the Rust model (all fields, remapped internal targets)
    /// and selects the clone.
    @discardableResult
    func duplicate(_ id: String?) -> Bool {
        guard let id, let newID = core.duplicateCue(cueId: id) else { return false }
        refresh()
        selectedCueID = newID
        return true
    }

    // MARK: - Moving and deleting

    /// Moves the selected cues to a new parent/position in one core edit. Invalid or
    /// no-op requests leave the show, undo history and selection untouched.
    @discardableResult
    func moveCues(_ ids: Set<String>, parentID: String?, beforeID: String?) -> Bool {
        guard !showMode, !ids.isEmpty else { return false }
        let moving = snapshot.cues.map(\.id).filter { ids.contains($0) }
        guard !moving.isEmpty, !targetsOwnSubtree(ids, parentID: parentID) else { return false }
        let moved = core.moveCues(cueIds: moving, parentId: parentID, beforeId: beforeID)
        guard moved > 0 else { return false }
        if let parentID {
            collapsedGroupIDs.remove(parentID)
        }
        refresh()
        return true
    }

    // MARK: - Group collapse and management

    /// Cues currently visible in the cue list after hiding descendants of collapsed groups.
    var visibleCues: [CueDto] {
        guard !collapsedGroupIDs.isEmpty else { return snapshot.cues }
        let byID = Dictionary(uniqueKeysWithValues: snapshot.cues.map { ($0.id, $0) })
        return snapshot.cues.filter { cue in
            var cursor = cue.parentId
            var visited: Set<String> = []
            while let parentID = cursor, visited.insert(parentID).inserted {
                if collapsedGroupIDs.contains(parentID) { return false }
                cursor = byID[parentID]?.parentId
            }
            return true
        }
    }

    func childCount(for groupID: String) -> Int {
        snapshot.cues.reduce(0) { $0 + ($1.parentId == groupID ? 1 : 0) }
    }

    func isGroupCollapsed(_ groupID: String) -> Bool {
        collapsedGroupIDs.contains(groupID)
    }

    func toggleGroupExpanded(_ groupID: String) {
        if collapsedGroupIDs.contains(groupID) {
            collapsedGroupIDs.remove(groupID)
        } else {
            collapsedGroupIDs.insert(groupID)
        }
    }

    func expandAllGroups() {
        collapsedGroupIDs.removeAll()
    }

    func collapseAllGroups() {
        collapsedGroupIDs = Set(snapshot.cues.filter(\.isGroup).map(\.id))
    }

    func ensureAncestorsExpanded(for cueID: String) {
        guard !collapsedGroupIDs.isEmpty else { return }
        let byID = Dictionary(uniqueKeysWithValues: snapshot.cues.map { ($0.id, $0) })
        var cursor = byID[cueID]?.parentId
        var visited: Set<String> = []
        while let parentID = cursor, visited.insert(parentID).inserted {
            collapsedGroupIDs.remove(parentID)
            cursor = byID[parentID]?.parentId
        }
    }

    /// Creates a new Group cue. When cues are selected (matching QLab's ⌘0 behavior),
    /// wraps the top-most selected cues into the new Group.
    @discardableResult
    func groupSelection() -> String? {
        guard !showMode else { return nil }
        guard snapshot.running.isEmpty else {
            outputError = "Stop all cues before grouping cues."
            return nil
        }
        let ordered = snapshot.cues.map(\.id).filter { selectedCueIDs.contains($0) }
        guard !ordered.isEmpty else {
            return addCue(.group, after: selectedCueID)
        }
        let selectedSet = Set(ordered)
        let byID = Dictionary(uniqueKeysWithValues: snapshot.cues.map { ($0.id, $0) })
        let topLevel = ordered.filter { id in
            var cursor = byID[id]?.parentId
            var visited: Set<String> = []
            while let parentID = cursor, visited.insert(parentID).inserted {
                if selectedSet.contains(parentID) { return false }
                cursor = byID[parentID]?.parentId
            }
            return true
        }
        guard let anchorID = topLevel.first, let anchor = byID[anchorID] else {
            return addCue(.group, after: selectedCueID)
        }
        let groupID = core.addCue(kind: .group, afterId: anchorID)
        _ = core.moveCues(cueIds: [groupID], parentId: anchor.parentId, beforeId: anchorID)
        _ = core.moveCues(cueIds: topLevel, parentId: groupID, beforeId: nil)
        collapsedGroupIDs.remove(groupID)
        refresh()
        selectedCueID = groupID
        return groupID
    }

    /// Moves a group's direct children to its parent and deletes the group.
    func ungroup(_ groupID: String) {
        guard !showMode, snapshot.running.isEmpty else { return }
        guard let group = snapshot.cues.first(where: { $0.id == groupID && $0.isGroup }) else { return }
        let children = snapshot.cues.filter { $0.parentId == groupID }.map(\.id)
        if !children.isEmpty {
            _ = core.moveCues(cueIds: children, parentId: group.parentId, beforeId: groupID)
        }
        core.deleteCue(cueId: groupID)
        collapsedGroupIDs.remove(groupID)
        refresh()
        if let first = children.first {
            selectedCueID = first
        }
    }

    /// Moves child cues up one level to their parent group's parent.
    func moveOutOfGroup(_ ids: Set<String>) {
        guard !showMode, snapshot.running.isEmpty, !ids.isEmpty else { return }
        let grouped = Dictionary(grouping: snapshot.cues.filter { ids.contains($0.id) && $0.parentId != nil }) {
            $0.parentId!
        }
        for (parentID, cues) in grouped {
            guard let parent = snapshot.cues.first(where: { $0.id == parentID }) else { continue }
            let parentSiblings = snapshot.cues.filter { $0.parentId == parent.parentId }
            let parentIndex = parentSiblings.firstIndex { $0.id == parentID }
            var beforeID: String?
            if let idx = parentIndex, idx + 1 < parentSiblings.count {
                beforeID = parentSiblings[idx + 1].id
            }
            _ = moveCues(Set(cues.map(\.id)), parentID: parent.parentId, beforeID: beforeID)
        }
    }

    /// Drop rules: a Group row appends children, any other row inserts before it in its
    /// parent, and a drop on empty table space appends to the root.
    @discardableResult
    func moveSelection(_ ids: Set<String>, onto cueID: String?) -> Bool {
        guard !ids.isEmpty else { return false }
        guard let cueID, let cue = snapshot.cues.first(where: { $0.id == cueID }) else {
            return moveCues(ids, parentID: nil, beforeID: nil)
        }
        if cue.isGroup {
            return moveCues(ids, parentID: cue.id, beforeID: nil)
        }
        return moveCues(ids, parentID: cue.parentId, beforeID: cue.id)
    }

    /// Moves the selected siblings one slot up or down, preserving their relative order.
    /// Cues from different parents move with the primary cue's parent only.
    func nudgeSelection(up: Bool) {
        guard !showMode, let primary = selectedCueID,
              let cue = snapshot.cues.first(where: { $0.id == primary }) else { return }
        let parentID = cue.parentId
        let siblings = snapshot.cues.filter { $0.parentId == parentID }
        let selected = Set(siblings.map(\.id)).intersection(selectedCueIDs)
        guard !selected.isEmpty else { return }
        let positions = siblings.indices.filter { selected.contains(siblings[$0].id) }
        guard let first = positions.first, let last = positions.last else { return }
        if up {
            guard first > 0 else { return }
            _ = moveCues(selected, parentID: parentID, beforeID: siblings[first - 1].id)
        } else {
            guard last + 1 < siblings.count else { return }
            let before = last + 2 < siblings.count ? siblings[last + 2].id : nil
            _ = moveCues(selected, parentID: parentID, beforeID: before)
        }
    }

    /// Deletes every selected cue in one refresh. Refuses while anything is running, matching
    /// the single-cue delete rule.
    func deleteCues(_ ids: Set<String>) {
        guard !showMode, !ids.isEmpty, snapshot.running.isEmpty else { return }
        let doomed = snapshot.cues.filter { ids.contains($0.id) }.reversed()
        guard !doomed.isEmpty else { return }
        if doomed.contains(where: { core.cueNeedsDeleteConfirmation(cueId: $0.id) }) {
            let alert = NSAlert()
            alert.alertStyle = .warning
            alert.messageText = doomed.count == 1 ? "Delete this cue?" : "Delete \(doomed.count) cues?"
            alert.informativeText = doomed.count == 1
                ? (doomed.first?.displayName ?? "")
                : "This removes the selected cues and any children they contain."
            alert.addButton(withTitle: "Delete").keyEquivalent = "\r"
            alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
            guard alert.runModal() == .alertFirstButtonReturn else { return }
        }
        guard !showMode, core.liveState().running.isEmpty else { return }
        for cue in doomed { core.deleteCue(cueId: cue.id) }
        refresh()
    }

    /// True when `parentID` is one of the moving cues or sits inside a moving subtree.
    private func targetsOwnSubtree(_ ids: Set<String>, parentID: String?) -> Bool {
        guard let parentID else { return false }
        if ids.contains(parentID) { return true }
        var cursor = snapshot.cues.first { $0.id == parentID }?.parentId
        var visited: Set<String> = []
        while let id = cursor, visited.insert(id).inserted {
            if ids.contains(id) { return true }
            cursor = snapshot.cues.first { $0.id == id }?.parentId
        }
        return false
    }

    /// Adds a cue after `id` (or at the end) and selects it. Show Mode blocks editing.
    // MARK: - Bulk actions

    func selectAllCues() {
        let ids = Set(snapshot.cues.map(\.id))
        selectCueIDs(ids)
    }

    func selectCues(kind: KindDto) {
        let ids = Set(snapshot.cues.filter { $0.kind == kind }.map(\.id))
        selectCueIDs(ids)
    }

    private func selectCueIDs(_ ids: Set<String>) {
        guard !ids.isEmpty else {
            selectedCueIDs = []
            selectedCueID = nil
            return
        }
        for id in ids {
            ensureAncestorsExpanded(for: id)
        }
        selectedCueIDs = ids
        if let first = snapshot.cues.first(where: { ids.contains($0.id) })?.id {
            selectedCueID = first
        }
    }

    func addFadeCuesForAudio(_ audioCueIDs: [String], options: BulkFadeOptions) {
        guard !showMode, !audioCueIDs.isEmpty else { return }
        let targetSet = Set(audioCueIDs)
        // Reverse order ensures each Fade cue lands right after its Audio cue without shifting earlier indices.
        let orderedTargets = snapshot.cues
            .filter { $0.kind == .audio && targetSet.contains($0.id) }
            .reversed()

        var createdIDs: Set<String> = []
        for audio in orderedTargets {
            if let parentID = audio.parentId {
                collapsedGroupIDs.remove(parentID)
            }
            guard let fadeID = addCue(.fade, after: audio.id) else { continue }
            guard let created = snapshot.cues.first(where: { $0.id == fadeID }) else { continue }
            let trimmedPrefix = options.namePrefix.trimmingCharacters(in: .whitespacesAndNewlines)
            let fadeName = trimmedPrefix.isEmpty ? audio.name : "\(trimmedPrefix) — \(audio.name)"
            var updated = created
            updated.name = fadeName
            updated.targetCueId = audio.id
            updated.durationSecs = max(0.0, options.durationSecs)
            updated.fadeToDb = options.fadeToDb
            updated.curve = options.curve
            updated.relative = options.relative
            updated.stopTargetWhenDone = options.stopTargetWhenDone
            updated.preWaitSecs = max(0.0, options.preWaitSecs)
            updated.postWaitSecs = max(0.0, options.postWaitSecs)
            updated.continueMode = options.continueMode
            update(updated)
            createdIDs.insert(fadeID)
        }

        if !createdIDs.isEmpty {
            selectCueIDs(createdIDs)
        }
    }

    @discardableResult
    func addCue(_ kind: KindDto, after id: String? = nil) -> String? {
        guard !showMode else { return nil }
        let newID = core.addCue(kind: kind, afterId: id)
        refresh()
        selectedCueID = newID
        return newID
    }

    /// Adds a Control cue with `action` preset in one core edit (one undo step) and selects it.
    /// This is the explicit Start/Stop/Pause/Load/Reset/… creation path used by the cue tools,
    /// Cue and Transport menus and row context menus.
    @discardableResult
    func addControlCue(_ action: ControlActionDto, after id: String? = nil) -> String? {
        guard !showMode else { return nil }
        let newID = core.addControlCue(action: action, afterId: id)
        refresh()
        selectedCueID = newID
        return newID
    }

    func refresh() {
        let updated = core.snapshot()
        if snapshot != updated {
            if snapshot.cues != updated.cues {
                let paths = Set(updated.cues.compactMap(\.filePath))
                for path in paths.subtracting(mediaPaths) {
                    Task {
                        do {
                            let asset = AVURLAsset(url: URL(fileURLWithPath: path))
                            let length = try await asset.load(.duration).seconds
                            if length.isFinite, mediaPaths.contains(path) { lengths[path] = length }
                        } catch {
                            if mediaPaths.contains(path) {
                                setOutputError(
                                    "Can’t read \(URL(fileURLWithPath: path).lastPathComponent)",
                                    code: ErrorCode.invalidOperation
                                )
                            }
                        }
                    }
                }
                mediaPaths = paths
                lengths = lengths.filter { paths.contains($0.key) }
            }
            snapshot = updated
            runningModel.replace(with: updated.running)
            pruneSelection()
        }
    }

    /// Cheap live refresh used while cues run: updates the progress model and rebuilds the full
    /// snapshot only when the shape of the running set (or a transport flag) changed.
    ///
    /// `core.liveState()` copies a handful of `RunningDto`s under the engine lock; it never
    /// clones the show or converts every cue, so calling it at 10 Hz is inexpensive. A cue
    /// starting, finishing, changing phase, being paused, or GO protection toggling still gets
    /// the full refresh the UI needs for guards, selection and standby display.
    func pumpRunning() {
        let live = core.liveState()
        runningModel.replace(with: live.running)
        if !Self.sameRunningStructure(live.running, snapshot.running)
            || live.goBlocked != snapshot.goBlocked
            || live.panicking != snapshot.panicking
            || live.isDirty != snapshot.isDirty {
            refresh()
        }
    }

    /// Compares everything about the running set except `progress` (the continuously changing
    /// part) to decide whether the full snapshot must be rebuilt.
    private static func sameRunningStructure(_ lhs: [RunningDto], _ rhs: [RunningDto]) -> Bool {
        guard lhs.count == rhs.count else { return false }
        return zip(lhs, rhs).allSatisfy { left, right in
            left.cueId == right.cueId
                && left.phase == right.phase
                && left.paused == right.paused
                && left.audition == right.audition
                && left.playlistOrder == right.playlistOrder
                && left.fadingOut == right.fadingOut
                && (left.progress < 0) == (right.progress < 0)
        }
    }

    /// Action duration used by the cue list, crossfade validation and timeline bars.
    ///
    /// Audio uses the decoded media length (the model only knows it when an explicit end time
    /// is set). Groups are derived from their children so timeline bars are exact instead of
    /// falling back to a placeholder width.
    func duration(_ cue: CueDto) -> Double {
        if cue.kind == .audio {
            guard !cue.looping, let path = cue.filePath, let length = lengths[path] else {
                return max(0, cue.scheduledDurationSecs)
            }
            return max(0, min(length, cue.endSecs ?? length) - cue.startSecs)
                * (1 + Double(cue.repeats)) / max(0.01, cue.rate)
        }
        return scheduledDuration(cue)
    }

    /// Schedules a group from the durations of its children (media lengths included).
    /// Playlist and Random run children sequentially; Timeline runs them concurrently after
    /// their own pre-wait. Returns `0` when the group's length is indeterminate.
    private func scheduledDuration(_ cue: CueDto) -> Double {
        guard cue.isGroup else { return max(0, cue.scheduledDurationSecs) }
        let children = snapshot.cues.filter { $0.parentId == cue.id }
        guard !children.isEmpty else { return 0 }
        switch cue.groupMode {
        case .timeline:
            // Timeline and Playlist children ignore Post-Wait (their Continue is locked), so a
            // child's span is Pre-Wait + action.
            return children.reduce(0.0) { total, child in
                max(total, max(0, child.preWaitSecs) + duration(child))
            }
        case .playlist:
            return children.reduce(0.0) { total, child in
                total + max(0, child.preWaitSecs) + duration(child)
            }
        default:
            // Start-first and Random groups are manual/indeterminate; show the model estimate.
            return max(0, cue.scheduledDurationSecs)
        }
    }

    func armed(_ cue: CueDto) -> Bool { snapshot.armOverrides[cue.id] ?? cue.armed }

    // MARK: - Inspection helpers

    /// Group mode of the cue's parent, when the cue is a group child.
    func parentMode(of cue: CueDto) -> GroupModeDto? {
        guard let parentID = cue.parentId else { return nil }
        return snapshot.cues.first { $0.id == parentID && $0.isGroup }?.groupMode
    }

    /// Timeline and Playlist groups sequence their children themselves, so Continue and
    /// Post-Wait on a child are ignored by the engine.
    func sequenceLocked(_ cue: CueDto) -> Bool {
        guard let mode = parentMode(of: cue) else { return false }
        return mode == .timeline || mode == .playlist
    }

    /// Cues that can receive a Fade or Control action. QLab fades audio and group cues.
    func targetCandidates(for cue: CueDto) -> [CueDto] {
        snapshot.cues.filter { item in
            guard item.id != cue.id else { return false }
            if cue.kind == .fade { return item.kind == .audio || item.kind == .group }
            return true
        }
    }

    /// QLab displays unnamed Fade cues as `fade <target name>`.
    func autoFadeName(for cue: CueDto) -> String? {
        guard cue.kind == .fade,
              let targetID = snapshot.targetOverrides[cue.id] ?? cue.targetCueId,
              let target = snapshot.cues.first(where: { $0.id == targetID }) else { return nil }
        return "fade \(target.displayName)"
    }

    func displayName(for cue: CueDto) -> String {
        if cue.name.isEmpty, let auto = autoFadeName(for: cue) {
            return auto
        }
        return cue.displayName
    }

    /// First audio cue inside a target cue (inclusive), used by "Set Levels from Target".
    func firstAudioDescendant(of targetID: String) -> CueDto? {
        guard let target = snapshot.cues.first(where: { $0.id == targetID }) else { return nil }
        if target.kind == .audio { return target }
        for child in snapshot.cues where child.parentId == targetID {
            if let found = firstAudioDescendant(of: child.id) { return found }
        }
        return nil
    }

    /// Applies one coherent edit through the existing Core API and refreshes on return.
    @discardableResult
    func updateEditable(_ id: String, _ change: (inout CueDto) -> Void) -> Bool {
        guard !showMode, var cue = snapshot.cues.first(where: { $0.id == id }) else { return false }
        change(&cue)
        let accepted = core.updateCue(dto: cue)
        if !accepted { outputError = "Cue numbers must be non-empty and unique." }
        refresh()
        return accepted
    }

    /// Preview the selected cue on live outputs, skipping pre-wait and continuation.
    /// (Preview never moves the playhead and is not a second trigger.)
    func preview(_ id: String?) {
        guard let cue = snapshot.cues.first(where: { $0.id == id }),
              armed(cue), !cue.broken, !snapshot.panicking else { return }
        core.preview(cueId: cue.id)
        refresh()
    }

    /// Auditions an audio cue on the show's audition device (or its normal output when no
    /// audition device is configured). A second audition of the same cue stops it.
    func audition(_ id: String?) {
        guard let cue = snapshot.cues.first(where: { $0.id == id }),
              cue.kind == .audio,
              armed(cue), !cue.broken, !snapshot.panicking else { return }
        if snapshot.running.contains(where: { $0.cueId == cue.id && $0.audition }) {
            core.stopCue(cueId: cue.id)
        } else {
            core.auditionCue(cueId: cue.id)
        }
        refresh()
    }

    // MARK: - Show settings

    /// Starts or stops the OSC listener and stores the preference in the show.
    func setOSCEnabled(_ enabled: Bool) {
        core.setOscEnabled(enabled: enabled)
        oscEnabled = input.listenOSC(enabled, port: snapshot.oscListenPort)
        refresh()
    }

    /// Changes the OSC listen port and rebinds the listener when it is active.
    func setOSCPort(_ value: UInt16) {
        let port = value == 0 ? 53001 : value
        core.setOscListenPort(port: port)
        if oscEnabled {
            oscEnabled = input.listenOSC(true, port: port)
        }
        refresh()
    }

    /// Routes audition playback to one output device (`nil` = use the cue's own output).
    func setAuditionDevice(_ uid: String?) {
        core.setAuditionDevice(uid: uid)
        refresh()
    }

    /// Double-GO protection interval in seconds (`0` disables it).
    func setMinGoInterval(_ seconds: Double) {
        core.setMinGoInterval(seconds: seconds)
        refresh()
    }

    func setRequireKeyUp(_ required: Bool) {
        core.setRequireKeyUpBeforeRearm(required: required)
        refresh()
    }

    func setPanicDuration(_ seconds: Double) {
        core.setPanicDuration(seconds: seconds)
        refresh()
    }

    func setAutoNumber(_ enabled: Bool) {
        core.setAutoNumberNewCues(enabled: enabled)
        refresh()
    }

    func setAutoLoad(_ enabled: Bool) {
        core.setAutoLoadNewCues(enabled: enabled)
        refresh()
    }

    func setLockPlayhead(_ locked: Bool) {
        core.setLockPlayheadToSelection(locked: locked)
        refresh()
    }

    /// Re-reads the machine's audio devices and MIDI destinations and refreshes broken flags.
    func refreshDevices() {
        output.reportDevices()
        refresh()
    }

    /// Session-only input switches: the show remembers the OSC preference, but the actual
    /// listener is per process and is re-established whenever a show is opened.
    private func applyInputSettings() {
        midiEnabled = input.listenMIDI(false)
        oscEnabled = input.listenOSC(snapshot.oscEnabled, port: snapshot.oscListenPort)
        output.reportDevices()
    }

    /// Warning action: pick a replacement audio file for a broken audio cue.
    func chooseAudioFile(for cueID: String) {
        guard !showMode, let cue = snapshot.cues.first(where: { $0.id == cueID }) else { return }
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.audio]
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.directoryURL = cue.filePath.map { URL(fileURLWithPath: $0).deletingLastPathComponent() }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        updateEditable(cueID) { $0.filePath = url.path }
    }

    /// Warning action: choose a Fade or Control target with a native picker.
    func chooseTarget(for cueID: String) {
        guard !showMode, let cue = snapshot.cues.first(where: { $0.id == cueID }) else { return }
        let candidates = targetCandidates(for: cue)
        guard !candidates.isEmpty else {
            outputError = cue.kind == .fade
                ? "Add an audio or group cue before choosing a target."
                : "Add another cue before choosing a target."
            return
        }
        let alert = NSAlert()
        alert.messageText = "Choose a target for cue \(cue.number)"
        alert.informativeText = "The target receives this cue's action."
        let popup = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 320, height: 26), pullsDown: false)
        popup.addItems(withTitles: candidates.map { "\($0.number)  \(Self.cueLabel($0))" })
        if let current = cue.targetCueId,
           let index = candidates.firstIndex(where: { $0.id == current }) {
            popup.selectItem(at: index)
        }
        alert.accessoryView = popup
        alert.addButton(withTitle: "Set Target")
        alert.addButton(withTitle: "Cancel")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        let index = popup.indexOfSelectedItem
        guard candidates.indices.contains(index) else { return }
        updateEditable(cueID) { $0.targetCueId = candidates[index].id }
    }

    private static func cueLabel(_ cue: CueDto) -> String {
        cue.name.isEmpty ? "Untitled cue" : cue.name
    }

    @discardableResult
    func newShow() -> Bool {
        guard canReplaceShow() else { return false }
        core.newShow()
        didReplaceShow()
        return true
    }

    @discardableResult
    func chooseShow() -> Bool {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [Self.fineqShowType, Self.musicueType]
        guard panel.runModal() == .OK, let url = panel.url else { return false }
        return openShow(url)
    }

    @discardableResult
    func chooseMusicueToImport() -> Bool {
        guard !showMode else {
            outputError = "Exit Show Mode before importing a MusiCue workspace."
            return false
        }
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [Self.musicueType]
        panel.title = "Import MusiCue Workspace"
        panel.prompt = "Preview"
        guard panel.runModal() == .OK, let url = panel.url else { return false }
        beginMusicueImport(url)
        return true
    }

    func beginMusicueImport(_ url: URL) {
        guard !showMode else {
            outputError = "Exit Show Mode before importing a MusiCue workspace."
            return
        }
        musicueImportURL = url
        presentedSheet = .musicueImport
    }

    func didImportMusicue(_ result: MusicueImportResultDto) {
        didReplaceShow()
        rememberRecentShow(URL(fileURLWithPath: result.bundlePath))
        if !result.warnings.isEmpty {
            outputError = "Imported with \(result.warnings.count) note\(result.warnings.count == 1 ? "" : "s"): \(result.warnings[0])"
        }
    }

    @discardableResult
    func openShow(_ url: URL, reportInline: Bool = false) -> Bool {
        if Self.isMusicueFile(url) {
            beginMusicueImport(url)
            return true
        }
        guard canReplaceShow() else { return false }
        do {
            try core.open(path: url.path)
            didReplaceShow()
            rememberRecentShow(url)
            return true
        } catch {
            // Drops and Finder opens report through the banner; File > Open keeps its alert
            // so the error is impossible to miss when the operator asked for a specific file.
            if reportInline {
                setOutputError(
                    "Couldn’t open “\(url.lastPathComponent)”: \(error.localizedDescription)",
                    code: ErrorCode.showLoadFailed
                )
            } else {
                present(error, code: ErrorCode.showLoadFailed)
            }
            return false
        }
    }

    // MARK: - File drops and open requests

    /// Extensions AVFoundation can read even when LaunchServices reports a dynamic type for
    /// them (notably FLAC on older systems).
    private static let audioExtensions: Set<String> = [
        "wav", "wave", "aif", "aiff", "aifc", "mp3", "m4a", "m4b", "aac",
        "flac", "caf", "au", "snd", "opus", "ogg", "oga",
    ]

    /// Audio media types accepted by the drop targets. `UTType.audio` covers WAV, AIFF, MP3,
    /// M4A/AAC, FLAC, CAF and the other formats AVFoundation can play.
    static func isAudioFile(_ url: URL) -> Bool {
        guard url.isFileURL else { return false }
        let values = try? url.resourceValues(forKeys: [.isRegularFileKey, .contentTypeKey])
        if values?.isRegularFile == false { return false }
        if let type = values?.contentType, type.conforms(to: .audio) { return true }
        if audioExtensions.contains(url.pathExtension.lowercased()) { return true }
        guard let type = UTType(filenameExtension: url.pathExtension) else { return false }
        return type.conforms(to: .audio)
    }

    static func isShowPackage(_ url: URL) -> Bool {
        url.isFileURL && url.pathExtension.lowercased() == "fineq"
    }

    static func isMusicueFile(_ url: URL) -> Bool {
        url.isFileURL && url.pathExtension.lowercased() == "musicue"
    }

    /// Splits one drop into show packages, MusiCue workspaces, audio files and everything else.
    /// Classification is pure so the UI can explain rejected items before changing the show.
    static func classify(_ urls: [URL]) -> DroppedFiles {
        var dropped = DroppedFiles()
        for url in urls {
            if isShowPackage(url) {
                dropped.shows.append(url)
            } else if isMusicueFile(url) {
                dropped.musicue.append(url)
            } else if isAudioFile(url) {
                dropped.audio.append(url)
            } else {
                dropped.unsupported.append(url)
            }
        }
        return dropped
    }

    /// True when importing now would fight a modal dialog or an active text edit (cue name,
    /// notes, search field). Callers surface a non-blocking message instead of stealing focus.
    private var hasActiveEdit: Bool {
        if presentedSheet != nil { return true }
        guard let app = NSApp else { return false }
        if app.modalWindow != nil { return true }
        guard let window = app.keyWindow else { return false }
        if window.attachedSheet != nil { return true }
        if window.firstResponder is NSTextView { return true }
        return (window.firstResponder as? NSTextField)?.isEditable == true
    }

    /// Handles a drop or an "Open With" request.
    ///
    /// - A single show package with no audio opens through the normal `openShow` path.
    /// - Audio files become one Audio cue per file in the current show (or in a brand new
    ///   show when Welcome is on screen), in drop order, after the selection or as children
    ///   of the Group row they were dropped on.
    /// - Anything else is reported through `outputError`; it never becomes a junk cue.
    @discardableResult
    func handleDroppedItems(
        _ urls: [URL],
        ontoCueID: String? = nil,
        source: FileDropSource = .cueList
    ) -> Bool {
        let dropped = Self.classify(urls)
        guard !dropped.isEmpty else { return false }
        if showMode {
            outputError = "Exit Show Mode before opening or importing files."
            return false
        }
        // A show package on its own follows the same path as File > Open Show.
        if dropped.shows.count == 1 && dropped.musicue.isEmpty && dropped.audio.isEmpty {
            let opened = openShow(dropped.shows[0], reportInline: true)
            if opened && !dropped.unsupported.isEmpty {
                outputError = "Skipped \(Self.fileList(dropped.unsupported))."
            }
            return opened
        }
        // A MusiCue workspace opens the preview & convert sheet without altering the current show.
        if dropped.musicue.count == 1 && dropped.shows.isEmpty && dropped.audio.isEmpty {
            beginMusicueImport(dropped.musicue[0])
            if !dropped.unsupported.isEmpty {
                outputError = "Skipped \(Self.fileList(dropped.unsupported))."
            }
            return true
        }

        var audioImported = false
        if !dropped.audio.isEmpty {
            if hasActiveEdit {
                outputError = "Finish the current edit before importing files."
                return false
            }
            if showsWelcome {
                guard newShow() else { return false }
            }
            let groupID = ontoCueID.flatMap { id in
                snapshot.cues.first { $0.id == id && $0.isGroup }?.id
            }
            // Group-row drops append children; every other drop follows the selection.
            let afterID = groupID == nil ? selectedCueID : nil
            if let first = importAudioFiles(dropped.audio, parentID: groupID, afterID: afterID) {
                if let groupID {
                    collapsedGroupIDs.remove(groupID)
                }
                selectedCueID = first
                audioImported = true
            }
        }

        let message = dropMessage(dropped, audioImported: audioImported)
        if !message.isEmpty { outputError = message }
        return audioImported || !message.isEmpty
    }

    /// Finder/Dock opens, deduplicated because both SwiftUI and AppKit may deliver them.
    func handleExternalOpen(_ urls: [URL]) {
        let now = ProcessInfo.processInfo.systemUptime
        recentExternalOpens = recentExternalOpens.filter { now - $0.value < 5 }
        let fresh = urls.filter { url in
            let key = url.standardizedFileURL.path
            if let last = recentExternalOpens[key], now - last < 1 { return false }
            recentExternalOpens[key] = now
            return true
        }
        guard !fresh.isEmpty else { return }
        handleDroppedItems(fresh, source: .external)
    }

    /// Adds one Audio cue per audio file in a single core edit (one undo step) and refreshes.
    /// File stems become cue names; the first new cue id is returned for selection.
    @discardableResult
    func importAudioFiles(
        _ urls: [URL],
        parentID: String? = nil,
        afterID: String? = nil
    ) -> String? {
        let paths = urls.filter(Self.isAudioFile).map(\.path)
        guard !paths.isEmpty else { return nil }
        guard let first = core.addAudioCuesIn(
            parentId: parentID,
            paths: paths,
            afterId: afterID
        ) else {
            setOutputError(
                "Couldn’t add audio cues for the dropped files.",
                code: ErrorCode.invalidOperation
            )
            return nil
        }
        refresh()
        return first
    }

    private func dropMessage(_ dropped: DroppedFiles, audioImported: Bool) -> String {
        var parts: [String] = []
        if !dropped.unsupported.isEmpty {
            parts.append(
                "Skipped \(Self.fileList(dropped.unsupported)). "
                    + "Drop audio files (WAV, MP3, AIFF, FLAC, M4A), a fineQ show (.fineq), or a MusiCue workspace (.musicue)."
            )
        }
        if !dropped.musicue.isEmpty {
            if dropped.musicue.count == 1 {
                parts.append("Drop “\(dropped.musicue[0].lastPathComponent)” by itself to preview and convert it.")
            } else {
                parts.append("Only one MusiCue workspace can be imported at a time.")
            }
        }
        if !dropped.shows.isEmpty && audioImported {
            if dropped.shows.count == 1 {
                parts.append("Drop “\(dropped.shows[0].lastPathComponent)” by itself to open that show.")
            } else {
                parts.append("Only one fineQ show can be opened at a time.")
            }
        } else if dropped.shows.count > 1 {
            parts.append("Only one fineQ show can be opened at a time.")
        }
        return parts.joined(separator: " ")
    }

    private static func fileList(_ urls: [URL]) -> String {
        let names = urls.prefix(3).map { "“\($0.lastPathComponent)”" }
        let suffix = urls.count > 3 ? " and \(urls.count - 3) more" : ""
        return names.joined(separator: ", ") + suffix
    }

    @discardableResult
    func save(asNewFile: Bool = false) -> Bool {
        do {
            if asNewFile || snapshot.filePath == nil {
                let panel = NSSavePanel()
                panel.allowedContentTypes = [Self.fineqShowType]
                panel.nameFieldStringValue = displayTitle
                guard panel.runModal() == .OK, let url = panel.url else { return false }
                let destination = url.pathExtension.lowercased() == "fineq" ? url : url.appendingPathExtension("fineq")
                try core.save(path: destination.path)
            } else {
                try core.saveCurrent()
            }
            refresh()
            if let path = snapshot.filePath {
                rememberRecentShow(URL(fileURLWithPath: path))
            }
            return true
        } catch {
            present(error, code: ErrorCode.showSaveFailed)
            return false
        }
    }

    func clearRecentShows() {
        recentShowURLs = []
        UserDefaults.standard.removeObject(forKey: Self.recentShowsKey)
    }

    func forgetRecentShow(_ url: URL) {
        let entry = url.standardizedFileURL
        recentShowURLs.removeAll { $0.standardizedFileURL == entry }
        persistRecentShowURLs()
    }

    func canReplaceShow() -> Bool {
        refresh()
        guard hasUnsavedChanges else { return true }

        let alert = NSAlert()
        alert.messageText = "Save changes to \(displayTitle)?"
        alert.informativeText = "Unsaved changes will be lost if you don’t save."
        alert.addButton(withTitle: "Save")
        alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
        alert.addButton(withTitle: "Don’t Save")
        switch alert.runModal() {
        case .alertFirstButtonReturn: return save()
        case .alertThirdButtonReturn: return true
        default: return false
        }
    }

    private func didReplaceShow() {
        outputError = nil
        selectedCueID = nil
        presentedSheet = nil
        musicueImportURL = nil
        refresh()
        showsWelcome = false
        // Inputs are session scoped; re-establish them for the newly opened show.
        applyInputSettings()
    }

    private func rememberRecentShow(_ url: URL) {
        let entry = url.standardizedFileURL
        var updated = recentShowURLs.filter { $0.standardizedFileURL != entry }
        updated.insert(entry, at: 0)
        if updated.count > Self.maxRecentShows {
            updated.removeLast(updated.count - Self.maxRecentShows)
        }
        recentShowURLs = updated
        persistRecentShowURLs()
    }

    private func persistRecentShowURLs() {
        UserDefaults.standard.set(recentShowURLs.map(\.path), forKey: Self.recentShowsKey)
    }

    private static func loadRecentShowURLs() -> [URL] {
        let paths = UserDefaults.standard.stringArray(forKey: recentShowsKey) ?? []
        let existing = paths
            .map { URL(fileURLWithPath: $0) }
            .filter { FileManager.default.fileExists(atPath: $0.path) }
        return Array(existing.prefix(maxRecentShows))
    }

    private func present(_: Error, code: String) {
        // The raw exception text can carry a path, a show name or a service message, so it
        // never reaches the error window, the clipboard or the local log. Only the stable
        // code is handed to the app-level error window.
        reportFailure(code)
    }

    /// Sets the inline banner and, when a code is supplied, reports one app-level failure.
    func setOutputError(_ message: String?, code: String? = nil, cueKind: String = "other") {
        let changed = outputError != message
        outputError = message
        guard changed, let code else { return }
        reportFailure(code, cueKind: cueKind)
    }

    /// Raises one app-level failure. The error window deduplicates repeated codes.
    private func reportFailure(_ code: String, cueKind: String = "other") {
        failureCount += 1
        lastFailure = WorkspaceFailure(code: code, cueKind: cueKind, nonce: failureCount)
    }
}

@MainActor
final class FineQAppDelegate: NSObject, NSApplicationDelegate {
    /// A document opened while the app is launching can arrive before any window exists.
    private var pendingOpenURLs: [URL] = []

    weak var workspace: ShowWorkspace? {
        didSet {
            guard let workspace, !pendingOpenURLs.isEmpty else { return }
            let urls = pendingOpenURLs
            pendingOpenURLs = []
            workspace.handleExternalOpen(urls)
        }
    }

    func applicationWillFinishLaunching(_ notification: Notification) {
        // Put the launch screen up before SwiftUI creates its scenes so no window flashes
        // in front of it. When it finishes, the Welcome window takes over: a fresh launch
        // must never land on the cue list because a window was restored.
        LaunchScreenController.shared.present { [weak self] in
            self?.revealMainWindow()
        }
    }

    /// Hands control from the launch screen to the Welcome window (or to an active show
    /// that was opened while the launch screen was up).
    private func revealMainWindow() {
        defer { NSApp.activate(ignoringOtherApps: true) }

        guard workspace?.showsWelcome ?? true else {
            if let cueList = NSApp.windows.first(where: { $0.identifier?.rawValue == "cue-list" }) {
                cueList.makeKeyAndOrderFront(nil)
            }
            return
        }

        // A restored cue-list window must stay out of the way until the operator opens a
        // show. The Welcome window is reused when it already exists.
        for window in NSApp.windows where window.isCueListWindow {
            window.orderOut(nil)
        }
        NSApp.windows.first(where: \.isWelcomeWindow)?.makeKeyAndOrderFront(nil)
        // If the Welcome scene was not restored, the live cue-list scene opens it.
        NotificationCenter.default.post(name: .fineQLaunchScreenFinished, object: nil)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        // The main menu is usually installed after `applicationWillFinishLaunching`.
        LaunchScreenController.shared.suppressMainMenu()
        NotificationCenter.default.addObserver(
            self,
            selector: #selector(handleRevealMainWindow(_:)),
            name: .fineQRevealMainWindow,
            object: nil
        )
    }

    @objc private func handleRevealMainWindow(_ notification: Notification) {
        guard !LaunchScreenController.shared.isActive else { return }
        DispatchQueue.main.async { [weak self] in
            guard let self, !LaunchScreenController.shared.isActive else { return }
            NSApp.unhide(nil)
            let predicate: (NSWindow) -> Bool = (self.workspace?.showsWelcome ?? true)
                ? { $0.isWelcomeWindow }
                : { $0.isCueListWindow }
            if let window = NSApp.windows.first(where: predicate) {
                window.revealAndFocus()
                NSApp.activate(ignoringOtherApps: true)
            }
        }
    }

    /// macOS can order the Welcome scene back on screen when an "Open With" event arrives,
    /// even though a show is already active. A show in progress must keep its cue list in
    /// front, so close the Welcome window whenever the app reactivates in that state.
    func applicationDidBecomeActive(_ notification: Notification) {
        closeWelcomeIfShowIsActive()
    }

    private func closeWelcomeIfShowIsActive() {
        guard let workspace, !workspace.showsWelcome else { return }
        DispatchQueue.main.async {
            for window in NSApp.windows where window.isWelcomeWindow {
                window.close()
            }
        }
    }

    /// Finder, Dock and "Open With" requests. `.fineq` packages open the show; audio files
    /// are imported into the current show (or a new show when Welcome is on screen).
    func application(_ application: NSApplication, open urls: [URL]) {
        route(urls)
    }

    func application(_ sender: NSApplication, openFiles filenames: [String]) {
        route(filenames.map { URL(fileURLWithPath: $0) })
        sender.reply(toOpenOrPrint: .success)
    }

    private func route(_ urls: [URL]) {
        guard !urls.isEmpty else { return }
        if let workspace {
            workspace.handleExternalOpen(urls)
            closeWelcomeIfShowIsActive()
        } else {
            pendingOpenURLs.append(contentsOf: urls)
        }
    }

    /// Activating the app (Dock click, Finder "Open With") must not resurrect the Welcome
    /// window over the cue list; bring the window that matches the current state forward.
    func applicationShouldHandleReopen(
        _ sender: NSApplication,
        hasVisibleWindows flag: Bool
    ) -> Bool {
        if LaunchScreenController.shared.isActive {
            LaunchScreenController.shared.bringToFront()
            return false
        }
        guard let workspace else { return true }
        let predicate: (NSWindow) -> Bool = workspace.showsWelcome
            ? { $0.isWelcomeWindow }
            : { $0.isCueListWindow }
        if let window = sender.windows.first(where: predicate) {
            window.revealAndFocus()
            return false
        }
        return true
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        // Quit requests, including AppleEvent quits from the Dock, wait for the launch
        // screen to hand over.
        if LaunchScreenController.shared.isActive { return .terminateCancel }
        guard let workspace else { return .terminateNow }
        guard workspace.canReplaceShow() else { return .terminateCancel }
        // Hard-stop before the process exits so no audio survives the quit.
        workspace.hardStopAudio()
        return .terminateNow
    }

    func applicationWillTerminate(_ notification: Notification) {
        workspace?.hardStopAudio()
    }
}

extension NSWindow {
    var isWelcomeWindow: Bool {
        identifier?.rawValue.hasPrefix("welcome") == true || title == "Welcome to fineQ"
    }

    var isCueListWindow: Bool {
        identifier?.rawValue.hasPrefix("cue-list") == true || title.contains("Main Cue List")
    }

    func revealAndFocus() {
        if isMiniaturized { deminiaturize(nil) }
        makeKeyAndOrderFront(nil)
    }
}

extension CueDto {
    var displayName: String {
        name.isEmpty ? "Untitled cue" : name
    }
}
