import AppKit
import SwiftUI

/// Records the next key press (or key chord, when enabled) into a binding.
///
/// Click the field, press a key, and the normalized value is written to
/// `trigger`. Escape cancels recording and Delete clears the binding. A local
/// event monitor is installed only while recording, so it never interferes
/// with the rest of the app.
struct TriggerCaptureField: View {
    @Binding var trigger: String?
    var placeholder: String = "Record Key"
    var allowsModifiers: Bool = false
    /// Returns a message when the captured value conflicts with something else.
    /// Returning a message leaves the binding unchanged and shows the message.
    var conflictMessage: ((String) -> String?)?

    @State private var capturing = false
    @State private var keyMonitor: Any?
    @State private var flagsMonitor: Any?
    @State private var heldModifiers: NSEvent.ModifierFlags = []
    @State private var notice: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 5) {
                Button {
                    capturing ? endCapture() : beginCapture()
                } label: {
                    HStack(spacing: 6) {
                        Image(systemName: capturing ? "record.circle" : "keyboard")
                            .foregroundStyle(capturing ? Color.accentColor : Color.secondary)
                        Text(capturing ? capturePrompt : displayValue)
                            .foregroundStyle(trigger == nil ? Color.secondary : Color.primary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                        Spacer(minLength: 0)
                        if capturing {
                            Text("esc")
                                .font(.caption2)
                                .foregroundStyle(.tertiary)
                        }
                    }
                    .padding(.horizontal, 7)
                    .frame(minHeight: 24)
                    .background(
                        Color(nsColor: .textBackgroundColor),
                        in: RoundedRectangle(cornerRadius: 5)
                    )
                    .overlay {
                        RoundedRectangle(cornerRadius: 5)
                            .strokeBorder(
                                capturing ? Color.accentColor : Color.secondary.opacity(0.35),
                                lineWidth: capturing ? 2 : 1
                            )
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Keyboard trigger")
                .accessibilityValue(displayValue)
                .help("Click, then press the key to use. Esc cancels, Delete clears.")

                if trigger != nil && !capturing {
                    Button {
                        trigger = nil
                        notice = nil
                    } label: {
                        Image(systemName: "xmark.circle.fill")
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                    .help("Clear")
                    .accessibilityLabel("Clear keyboard trigger")
                }
            }

            if let message = notice {
                Text(message)
                    .font(.caption)
                    .foregroundStyle(.orange)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .onDisappear { endCapture() }
    }

    private var displayValue: String {
        trigger.map(Self.display(for:)) ?? placeholder
    }

    private var capturePrompt: String {
        let modifiers = Self.modifierText(heldModifiers)
        return modifiers.isEmpty ? "Press a key…" : "\(modifiers) Press a key…"
    }

    // MARK: - Event capture

    private func beginCapture() {
        guard !capturing else { return }
        capturing = true
        notice = nil
        heldModifiers = NSEvent.modifierFlags.intersection(.deviceIndependentFlagsMask)

        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { event in
            guard event.window?.isKeyWindow == true, NSApp.modalWindow == nil else { return event }
            return handleKey(event)
        }

        flagsMonitor = NSEvent.addLocalMonitorForEvents(matching: [.flagsChanged]) { event in
            heldModifiers = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
            return event
        }
    }

    private func endCapture() {
        if let monitor = keyMonitor { NSEvent.removeMonitor(monitor) }
        if let monitor = flagsMonitor { NSEvent.removeMonitor(monitor) }
        keyMonitor = nil
        flagsMonitor = nil
        heldModifiers = []
        capturing = false
    }

    private func handleKey(_ event: NSEvent) -> NSEvent? {
        if event.isARepeat { return nil }

        switch event.keyCode {
        case 53: // Escape cancels recording.
            endCapture()
            return nil
        case 51, 117: // Delete and forward delete clear the trigger.
            trigger = nil
            notice = nil
            endCapture()
            return nil
        default:
            break
        }

        let flags = event.modifierFlags.intersection([.command, .option, .control, .shift])
        guard let key = Self.capturedKey(for: event) else {
            NSSound.beep()
            return nil
        }

        let value: String
        if flags.isEmpty {
            value = key.stored
        } else {
            guard allowsModifiers else {
                notice = "Use a single key without Command, Option, Control or Shift."
                endCapture()
                return nil
            }
            value = Self.modifierText(flags) + key.display
        }

        if let message = conflictMessage?(value) {
            notice = message
            endCapture()
            return nil
        }

        trigger = value
        notice = nil
        endCapture()
        return nil
    }

    // MARK: - Key normalization

    private static func capturedKey(for event: NSEvent) -> (stored: String, display: String)? {
        switch event.keyCode {
        case 36, 76: return ("\r", "Return")
        case 48: return ("\t", "Tab")
        case 49: return (" ", "Space")
        case 123: return ("\u{F702}", "←")
        case 124: return ("\u{F703}", "→")
        case 125: return ("\u{F701}", "↓")
        case 126: return ("\u{F700}", "↑")
        case 115: return ("\u{F729}", "Home")
        case 119: return ("\u{F72B}", "End")
        case 116: return ("\u{F72C}", "Page Up")
        case 121: return ("\u{F72D}", "Page Down")
        case 122: return ("\u{F704}", "F1")
        case 120: return ("\u{F705}", "F2")
        case 99: return ("\u{F706}", "F3")
        case 118: return ("\u{F707}", "F4")
        case 96: return ("\u{F708}", "F5")
        case 97: return ("\u{F709}", "F6")
        case 98: return ("\u{F70A}", "F7")
        case 100: return ("\u{F70B}", "F8")
        case 101: return ("\u{F70C}", "F9")
        case 109: return ("\u{F70D}", "F10")
        case 103: return ("\u{F70E}", "F11")
        case 111: return ("\u{F70F}", "F12")
        default: break
        }

        guard let characters = event.charactersIgnoringModifiers, let first = characters.first else {
            return nil
        }
        if first.isNewline || first == "\r" { return ("\r", "Return") }
        if first == "\t" { return ("\t", "Tab") }
        if first.isWhitespace { return (" ", "Space") }
        let scalar = first.unicodeScalars.first?.value ?? 0
        if scalar < 0x20 || scalar == 0x7F { return nil }
        let stored = String(first).lowercased()
        return (stored, stored.uppercased())
    }

    private static func modifierText(_ flags: NSEvent.ModifierFlags) -> String {
        var text = ""
        if flags.contains(.control) { text += "⌃" }
        if flags.contains(.option) { text += "⌥" }
        if flags.contains(.shift) { text += "⇧" }
        if flags.contains(.command) { text += "⌘" }
        return text
    }

    private static func display(for value: String) -> String {
        switch value {
        case " ": return "Space"
        case "\r": return "Return"
        case "\t": return "Tab"
        case "\u{1b}": return "Esc"
        default: break
        }
        if value.count == 1, let scalar = value.unicodeScalars.first, (0xF700...0xF8FF).contains(scalar.value) {
            return functionKeyLabel(scalar.value)
        }
        if value.count == 1 { return value.uppercased() }
        return value
    }

    private static func functionKeyLabel(_ value: UInt32) -> String {
        switch value {
        case 0xF700: return "↑"
        case 0xF701: return "↓"
        case 0xF702: return "←"
        case 0xF703: return "→"
        case 0xF729: return "Home"
        case 0xF72B: return "End"
        case 0xF72C: return "Page Up"
        case 0xF72D: return "Page Down"
        default:
            if value >= 0xF704 && value <= 0xF726 {
                return "F\(value - 0xF704 + 1)"
            }
            return "Key \(value)"
        }
    }
}
