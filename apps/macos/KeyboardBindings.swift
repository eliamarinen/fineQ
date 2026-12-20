import AppKit
import SwiftUI

/// A physical key plus the modifier chord needed to fire one fineQ operator command.
///
/// The key code is what dispatch matches, so a binding keeps working when a layout changes
/// the character on the key. `characters` is stored for display and for the KeyEquivalent the
/// menus use; `modifierFlags` is the intersection of the shortcut modifiers, so Caps Lock and
/// numeric-pad flags never split otherwise identical bindings.
struct KeyBinding: Codable, Hashable {
    var keyCode: UInt16
    var characters: String
    var modifierFlags: UInt

    static let shortcutModifiers: NSEvent.ModifierFlags = [.command, .option, .control, .shift]
    static let command = NSEvent.ModifierFlags.command.rawValue
    static let option = NSEvent.ModifierFlags.option.rawValue
    static let control = NSEvent.ModifierFlags.control.rawValue
    static let shift = NSEvent.ModifierFlags.shift.rawValue

    init(keyCode: UInt16, characters: String, modifierFlags: UInt) {
        self.keyCode = keyCode
        self.characters = characters
        self.modifierFlags = modifierFlags & Self.shortcutModifiers.rawValue
    }

    init(keyCode: UInt16, characters: String, modifiers: NSEvent.ModifierFlags) {
        self.init(keyCode: keyCode, characters: characters, modifierFlags: modifiers.rawValue)
    }

    init(event: NSEvent) {
        self.init(
            keyCode: event.keyCode,
            characters: event.charactersIgnoringModifiers ?? "",
            modifiers: event.modifierFlags.intersection(Self.shortcutModifiers)
        )
    }

    /// The unshifted character for the physical key (US layout), used for display, menu key
    /// equivalents and reserved-command checks. Shift is carried by `modifiers` instead.
    var baseCharacter: String {
        KeyCodeMap.printable[keyCode]
            ?? KeyCodeMap.named[keyCode]
            ?? characters.lowercased()
    }

    var modifiers: NSEvent.ModifierFlags {
        NSEvent.ModifierFlags(rawValue: modifierFlags)
            .intersection(Self.shortcutModifiers)
    }

    var hasModifiers: Bool { modifierFlags != 0 }

    var modifierGlyphs: String {
        var glyphs = ""
        if modifiers.contains(.control) { glyphs += "⌃" }
        if modifiers.contains(.option) { glyphs += "⌥" }
        if modifiers.contains(.shift) { glyphs += "⇧" }
        if modifiers.contains(.command) { glyphs += "⌘" }
        return glyphs
    }

    /// Human-readable shortcut, e.g. "⇧⌘R", "Esc" or "Space".
    var display: String {
        modifierGlyphs + keyLabel
    }

    var keyLabel: String {
        if let label = KeyCodeMap.labels[keyCode] { return label }
        let base = baseCharacter
        if base.isEmpty { return "Key \(keyCode)" }
        if base.count == 1 { return base.uppercased() }
        return base
    }

    /// Matches key-down and key-up events for this binding. Key code plus exact modifier set
    /// avoids both layout drift and Caps Lock/left-right modifier noise.
    func matches(_ event: NSEvent) -> Bool {
        event.keyCode == keyCode
            && event.modifierFlags.intersection(Self.shortcutModifiers) == modifiers
    }

    var keyEquivalent: KeyEquivalent? {
        switch keyCode {
        case 36, 76: return .return
        case 48: return .tab
        case 49: return .space
        case 51: return .delete
        case 53: return .escape
        case 123: return .leftArrow
        case 124: return .rightArrow
        case 125: return .downArrow
        case 126: return .upArrow
        default:
            guard let first = baseCharacter.first else { return nil }
            return KeyEquivalent(first)
        }
    }

    var eventModifiers: EventModifiers {
        var result: EventModifiers = []
        if modifiers.contains(.command) { result.insert(.command) }
        if modifiers.contains(.option) { result.insert(.option) }
        if modifiers.contains(.control) { result.insert(.control) }
        if modifiers.contains(.shift) { result.insert(.shift) }
        return result
    }

    var keyboardShortcut: KeyboardShortcut? {
        guard let keyEquivalent else { return nil }
        return KeyboardShortcut(keyEquivalent, modifiers: eventModifiers)
    }
}

/// US-layout key code names for the keys fineQ's defaults and editor use. Character keys are
/// resolved from the physical code so a recorded ⇧⌘] displays as "⇧⌘]" rather than "⇧⌘}".
enum KeyCodeMap {
    static let printable: [UInt16: String] = [
        0: "a", 1: "s", 2: "d", 3: "f", 4: "h", 5: "g", 6: "z", 7: "x", 8: "c", 9: "v",
        11: "b", 12: "q", 13: "w", 14: "e", 15: "r", 16: "y", 17: "t",
        18: "1", 19: "2", 20: "3", 21: "4", 22: "6", 23: "5", 24: "=", 25: "9", 26: "7",
        27: "-", 28: "8", 29: "0", 30: "]", 31: "o", 32: "u", 33: "[", 34: "i", 35: "p",
        37: "l", 38: "j", 39: "'", 40: "k", 41: ";", 42: "\\", 43: ",", 44: "/", 45: "n",
        46: "m", 47: ".", 50: "`",
    ]

    static let named: [UInt16: String] = [
        36: "\r", 48: "\t", 49: " ", 51: "\u{7f}", 53: "\u{1b}", 76: "\u{3}", 117: "\u{F728}",
        123: "\u{F702}", 124: "\u{F703}", 125: "\u{F701}", 126: "\u{F700}",
    ]

    static let labels: [UInt16: String] = [
        36: "Return", 48: "Tab", 49: "Space", 51: "Delete", 53: "Esc", 76: "Enter", 117: "⌦",
        123: "←", 124: "→", 125: "↓", 126: "↑",
    ]
}

/// One fineQ-defined shortcut that the operator may remap. Standard File/Edit/Window commands
/// are deliberately absent: they keep their macOS shortcuts.
enum KeyboardCommand: String, CaseIterable, Codable, Identifiable {
    case go
    case panic
    case stopAll
    case pauseAll
    case resumeAll
    case resetAll

    case preview
    case audition
    case auditionGo
    case load
    case pauseSelected
    case flagSelected
    case continueSelected
    case panicSelected
    case startCue
    case pauseCue
    case stopCue
    case editNumber
    case editName
    case editNotes
    case editTarget
    case editPreWait
    case editDuration
    case editPostWait
    case duplicateCue
    case moveCueUp
    case moveCueDown

    case setStandby
    case revealStandby
    case selectCue
    case movePlayhead
    case nextSequence
    case previousSequence
    case expandAllGroups
    case collapseAllGroups

    case showWarnings
    case enterShowMode
    case exitShowMode
    case showInspector

    case addTransportCue1
    case addTransportCue2
    case addTransportCue3
    case addTransportCue4
    case addTransportCue5

    var id: String { rawValue }

    var title: String {
        switch self {
        case .go: "GO"
        case .panic: "Panic"
        case .stopAll: "Stop All"
        case .pauseAll: "Pause All"
        case .resumeAll: "Resume All"
        case .resetAll: "Reset All"
        case .preview: "Preview Selected Cue"
        case .audition: "Audition Selected Cue"
        case .auditionGo: "Audition GO"
        case .load: "Load Last Selected Cue"
        case .pauseSelected: "Pause/Resume Running Cue"
        case .flagSelected: "Flag Selected Cue"
        case .continueSelected: "Cycle Continue Mode"
        case .panicSelected: "Panic Selected Cue"
        case .startCue: "Start Selected Cue"
        case .pauseCue: "Pause/Resume Selected Cue"
        case .stopCue: "Stop Selected Cue"
        case .editNumber: "Edit Cue Number"
        case .editName: "Edit Cue Name"
        case .editNotes: "Edit Cue Notes"
        case .editTarget: "Edit Cue Target"
        case .editPreWait: "Edit Cue Pre-Wait"
        case .editDuration: "Edit Cue Duration"
        case .editPostWait: "Edit Cue Post-Wait"
        case .duplicateCue: "Duplicate Cue"
        case .moveCueUp: "Move Cue Up"
        case .moveCueDown: "Move Cue Down"
        case .setStandby: "Set as Standby"
        case .revealStandby: "Reveal Standby"
        case .selectCue: "Select Cue…"
        case .movePlayhead: "Move Playhead to Cue…"
        case .nextSequence: "Next Sequence"
        case .previousSequence: "Previous Sequence"
        case .expandAllGroups: "Expand All Groups"
        case .collapseAllGroups: "Collapse All Groups"
        case .showWarnings: "Show Warnings…"
        case .enterShowMode: "Enter Show Mode"
        case .exitShowMode: "Exit Show Mode"
        case .showInspector: "Show Inspector"
        case .addTransportCue1: "Add Start Cue"
        case .addTransportCue2: "Add Stop Cue"
        case .addTransportCue3: "Add Pause Cue"
        case .addTransportCue4: "Add Load Cue"
        case .addTransportCue5: "Add Reset Cue"
        }
    }

    var group: String {
        switch self {
        case .go, .panic, .stopAll, .pauseAll, .resumeAll, .resetAll:
            "Transport"
        case .preview, .audition, .auditionGo, .load, .pauseSelected, .flagSelected,
             .continueSelected, .panicSelected, .startCue, .pauseCue, .stopCue,
             .editNumber, .editName, .editNotes, .editTarget, .editPreWait,
             .editDuration, .editPostWait, .duplicateCue, .moveCueUp, .moveCueDown:
            "Cue control"
        case .setStandby, .revealStandby, .selectCue, .movePlayhead, .nextSequence,
             .previousSequence, .expandAllGroups, .collapseAllGroups:
            "Standby and navigation"
        case .showWarnings, .enterShowMode, .exitShowMode, .showInspector:
            "Windows and modes"
        case .addTransportCue1, .addTransportCue2, .addTransportCue3, .addTransportCue4,
             .addTransportCue5:
            "Add transport cues"
        }
    }

    /// Preset action for the five "Add Transport Cue 1–5" commands.
    var transportAction: ControlActionDto? {
        switch self {
        case .addTransportCue1: .start
        case .addTransportCue2: .stop
        case .addTransportCue3: .pause
        case .addTransportCue4: .load
        case .addTransportCue5: .reset
        default: nil
        }
    }

    static let transportCueCommands: [KeyboardCommand] = [
        .addTransportCue1, .addTransportCue2, .addTransportCue3, .addTransportCue4, .addTransportCue5,
    ]

    static let groupOrder = [
        "Transport",
        "Cue control",
        "Standby and navigation",
        "Windows and modes",
        "Add transport cues",
    ]

    static var grouped: [KeyboardCommandGroup] {
        groupOrder.map { name in
            KeyboardCommandGroup(name: name, commands: allCases.filter { $0.group == name })
        }
    }
}

struct KeyboardCommandGroup: Identifiable {
    let name: String
    let commands: [KeyboardCommand]
    var id: String { name }
}

/// Persisted, observable store for fineQ's remappable operator shortcuts.
///
/// Defaults match QLab's transport keys. Bindings are stored as JSON in UserDefaults; a missing
/// command means "Off". Setting a binding rejects reserved macOS commands and chords already
/// used by another fineQ command, and exposes a human-readable reason in `conflictMessage`.
@MainActor
final class KeyboardBindings: ObservableObject {
    static let storageKey = "fineq.keyboardBindings.v1"

    @Published private(set) var bindings: [KeyboardCommand: KeyBinding]
    @Published private(set) var conflictMessage: String?

    private let defaults: UserDefaults

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        self.bindings = Self.defaultBindings
        load()
    }

    /// The shortcuts that dispatch locally rather than through the menu bar.
    func binding(for command: KeyboardCommand) -> KeyBinding? {
        bindings[command]
    }

    func display(for command: KeyboardCommand) -> String? {
        bindings[command]?.display
    }

    /// Menu title with an inline shortcut only for unmodified keys. Modified bindings use a real
    /// menu key equivalent; unmodified ones must not become menu equivalents or they would fire
    /// while typing in a cue name.
    func menuTitle(_ title: String, _ command: KeyboardCommand) -> String {
        guard let binding = bindings[command], !binding.hasModifiers else { return title }
        return "\(title) (\(binding.display))"
    }

    /// A native menu shortcut only when modifiers are present. The local key monitor consumes
    /// these events first, so the menu and the monitor never both fire.
    func menuShortcut(for command: KeyboardCommand) -> KeyboardShortcut? {
        guard let binding = bindings[command], binding.hasModifiers else { return nil }
        return binding.keyboardShortcut
    }

    func command(matching event: NSEvent) -> KeyboardCommand? {
        bindings.first { $0.value.matches(event) }?.key
    }

    /// Rejects reserved macOS commands and chords used by another fineQ command. Passing
    /// `nil` clears the binding (Off). Returns the reason on rejection.
    @discardableResult
    func set(_ binding: KeyBinding?, for command: KeyboardCommand) -> Bool {
        conflictMessage = nil
        guard let binding else {
            bindings.removeValue(forKey: command)
            save()
            return true
        }
        if let reason = Self.reservedReason(for: binding) {
            conflictMessage = "\(binding.display) is reserved: \(reason)."
            return false
        }
        if let other = bindings.first(where: {
            $0.key != command && $0.value.keyCode == binding.keyCode
                && $0.value.modifierFlags == binding.modifierFlags
        }) {
            conflictMessage = "\(binding.display) is already used by \(other.key.title)."
            return false
        }
        bindings[command] = binding
        save()
        return true
    }

    @discardableResult
    func clear(_ command: KeyboardCommand) -> Bool {
        set(nil, for: command)
    }

    func resetToDefaults() {
        bindings = Self.defaultBindings
        conflictMessage = nil
        save()
    }

    func clearMessage() {
        conflictMessage = nil
    }

    // MARK: - Reserved macOS commands

    private struct ReservedChord: Hashable {
        let character: String
        let modifiers: UInt
    }

    private static let reservedChords: [ReservedChord] = {
        let commandOnly = ["n", "o", "s", "z", "q", "w", "c", "v", "x", "a", "f", "h", "m", "t", ",", "`", "\t", " "]
        var chords = commandOnly.map { ReservedChord(character: $0, modifiers: KeyBinding.command) }
        chords.append(ReservedChord(character: "\r", modifiers: KeyBinding.command | KeyBinding.shift))
        chords += [
            ReservedChord(character: "s", modifiers: KeyBinding.command | KeyBinding.shift),
            ReservedChord(character: "z", modifiers: KeyBinding.command | KeyBinding.shift),
            ReservedChord(character: "\u{F700}", modifiers: KeyBinding.command),
            ReservedChord(character: "\u{F701}", modifiers: KeyBinding.command),
            ReservedChord(character: "\u{F702}", modifiers: KeyBinding.command),
            ReservedChord(character: "\u{F703}", modifiers: KeyBinding.command),
            ReservedChord(character: "\u{F700}", modifiers: KeyBinding.command | KeyBinding.shift),
            ReservedChord(character: "\u{F701}", modifiers: KeyBinding.command | KeyBinding.shift),
            ReservedChord(character: "\u{7f}", modifiers: KeyBinding.command),
            ReservedChord(character: "\u{F728}", modifiers: KeyBinding.command),
        ]
        return chords
    }()

    private static func reservedReason(for binding: KeyBinding) -> String? {
        let chord = ReservedChord(
            character: binding.baseCharacter,
            modifiers: binding.modifierFlags
        )
        guard reservedChords.contains(chord) else { return nil }
        let name: String
        switch chord.character {
        case "n": name = "New"
        case "o": name = "Open"
        case "s": name = "Save"
        case "z": name = "Undo"
        case "q": name = "Quit"
        case "w": name = "Close"
        case "c": name = "Copy"
        case "v": name = "Paste"
        case "x": name = "Cut"
        case "a": name = "Select All"
        case "f": name = "Find"
        case "h": name = "Hide"
        case "m": name = "Minimize"
        case "t": name = "New Tab"
        case ",": name = "Settings"
        case "\r": name = "Save As"
        case "\u{F700}", "\u{F701}", "\u{F702}", "\u{F703}",
             "\u{7f}", "\u{F728}": name = "Cue list navigation"
        default: name = "standard macOS"
        }
        return "it belongs to \(name)"
    }

    // MARK: - Defaults and persistence

    private static func binding(
        _ code: UInt16,
        _ characters: String,
        _ modifiers: NSEvent.ModifierFlags = []
    ) -> KeyBinding {
        KeyBinding(keyCode: code, characters: characters, modifiers: modifiers)
    }

    /// QLab-like defaults. `Reveal Standby` mirrors Set as Standby with Shift because QLab has
    /// no dedicated key for it and Shift-Command-L is otherwise unused.
    static let defaultBindings: [KeyboardCommand: KeyBinding] = [
        .go: binding(49, " "),
        .panic: binding(53, "\u{1b}"),
        .stopAll: binding(47, ".", [.command]),
        .pauseAll: binding(33, "["),
        .resumeAll: binding(30, "]"),
        .resetAll: binding(15, "r", [.command, .shift]),

        .preview: binding(9, "v"),
        .audition: binding(9, "v", [.option]),
        .auditionGo: binding(49, " ", [.option]),
        .load: binding(37, "l"),
        .pauseSelected: binding(35, "p"),
        .flagSelected: binding(3, "f"),
        .continueSelected: binding(8, "c"),
        .panicSelected: binding(1, "s"),
        .startCue: binding(36, "\r", [.command]),
        .pauseCue: binding(35, "p", [.command, .option]),
        .stopCue: binding(47, ".", [.command, .option]),
        .editNumber: binding(45, "n"),
        .editName: binding(12, "q"),
        .editNotes: binding(31, "o"),
        .editTarget: binding(17, "t"),
        .editPreWait: binding(14, "e"),
        .editDuration: binding(2, "d"),
        .editPostWait: binding(13, "w"),
        .duplicateCue: binding(2, "d", [.command]),
        .moveCueUp: binding(126, "\u{F700}", [.command, .option]),
        .moveCueDown: binding(125, "\u{F701}", [.command, .option]),

        .setStandby: binding(37, "l", [.command]),
        .revealStandby: binding(37, "l", [.command, .shift]),
        .selectCue: binding(38, "j", [.command]),
        .movePlayhead: binding(38, "j", [.command, .shift]),
        .nextSequence: binding(24, "="),
        .previousSequence: binding(27, "-"),
        .expandAllGroups: binding(47, ".", [.shift]),
        .collapseAllGroups: binding(43, ",", [.shift]),

        .showWarnings: binding(11, "b", [.command]),
        .enterShowMode: binding(30, "]", [.command, .shift]),
        .exitShowMode: binding(33, "[", [.command, .shift]),
        .showInspector: binding(34, "i", [.command]),

        .addTransportCue1: binding(18, "1", [.command, .option]),
        .addTransportCue2: binding(19, "2", [.command, .option]),
        .addTransportCue3: binding(20, "3", [.command, .option]),
        .addTransportCue4: binding(21, "4", [.command, .option]),
        .addTransportCue5: binding(23, "5", [.command, .option]),
    ]

    private func load() {
        guard let data = defaults.data(forKey: Self.storageKey),
              let stored = try? JSONDecoder().decode([String: KeyBinding].self, from: data) else {
            return
        }
        var restored: [KeyboardCommand: KeyBinding] = [:]
        for (raw, binding) in stored {
            guard let command = KeyboardCommand(rawValue: raw) else { continue }
            restored[command] = binding
        }
        bindings = restored
    }

    private func save() {
        let stored = Dictionary(uniqueKeysWithValues: bindings.map { ($0.key.rawValue, $0.value) })
        guard let data = try? JSONEncoder().encode(stored) else { return }
        defaults.set(data, forKey: Self.storageKey)
    }
}
