/// Transport-cue creation metadata shared by the cue toolbox, the Cue/Transport menus and the
/// native smoke test. These are pure model helpers (no SwiftUI), so the smoke test can assert
/// that every one-click toolbar button creates the cue it advertises.
extension ControlActionDto {
    /// Actions offered directly as one-click transport cue creation commands.
    static let transportCuePrimary: [ControlActionDto] = [.start, .stop, .pause, .load, .reset]
    /// The remaining preset actions, also shown directly and kept in the compact overflow menu.
    static let transportCueMore: [ControlActionDto] = [.goTo, .arm, .disarm, .target, .devamp]
    /// Every preset action in toolbar order.
    static let transportCueAll: [ControlActionDto] = transportCuePrimary + transportCueMore

    /// Title used in "Add <title> Cue" commands and in the cue's default name.
    var transportTitle: String {
        switch self {
        case .start: "Start"
        case .stop: "Stop"
        case .pause: "Pause"
        case .load: "Load"
        case .reset: "Reset"
        case .goTo: "Go To"
        case .arm: "Arm"
        case .disarm: "Disarm"
        case .devamp: "Devamp"
        case .target: "Target"
        }
    }

    /// SF Symbol for the action. The primary actions mirror the transport buttons that
    /// start, pause and stop playback, plus the loaded-cue and rewind indicators.
    var transportSymbol: String {
        switch self {
        case .start: "play.fill"
        case .stop: "stop.fill"
        case .pause: "pause.fill"
        case .load: "opticaldisc.fill"
        case .reset: "arrow.counterclockwise"
        case .goTo: "arrow.turn.down.right"
        case .arm: "checkmark.shield"
        case .disarm: "xmark.shield"
        case .devamp: "waveform.slash"
        case .target: "scope"
        }
    }
}

/// One icon in the cue toolbox. Most entries preset a Control action; the last one is the
/// generic Control cue, so all six "more" commands are available as direct buttons and in the
/// compact overflow menu.
struct TransportCueCommand: Hashable, Identifiable {
    let action: ControlActionDto?
    let title: String
    let symbol: String

    var id: String { title }

    init(_ action: ControlActionDto) {
        self.action = action
        self.title = action.transportTitle
        self.symbol = action.transportSymbol
    }

    private init(action: ControlActionDto?, title: String, symbol: String) {
        self.action = action
        self.title = title
        self.symbol = symbol
    }

    static let genericControl = TransportCueCommand(
        action: nil,
        title: "Control",
        symbol: "switch.2"
    )

    /// The five original direct buttons.
    static let primary: [TransportCueCommand] = ControlActionDto.transportCuePrimary.map { .init($0) }
    /// The six commands the user asked to promote from the overflow menu to direct icons.
    static let more: [TransportCueCommand] = ControlActionDto.transportCueMore.map { .init($0) } + [genericControl]
    /// Every one-click transport cue button.
    static let all: [TransportCueCommand] = primary + more

    /// Creates the cue after `id` (or appends) in one core edit and returns its id. Show Mode
    /// and edit guards live in ShowWorkspace.
    @MainActor
    @discardableResult
    func add(to workspace: ShowWorkspace, after id: String?) -> String? {
        if let action {
            return workspace.addControlCue(action, after: id)
        }
        return workspace.addCue(.control, after: id)
    }
}
