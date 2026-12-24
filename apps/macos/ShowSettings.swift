import AppKit
import SwiftUI

/// Show-scoped playback and remote-control settings.
///
/// OSC listening and MIDI input are session resources, so their switches live here but the
/// saved preference (port, enabled) belongs to the show bundle. Audition playback uses its own
/// output device; when none is chosen it falls back to the cue's normal output.
struct ShowSettingsView: View {
    @ObservedObject var workspace: ShowWorkspace
    @ObservedObject var keyboard: KeyboardBindings
    @ObservedObject private var localization = LocalizationService.shared
    @Environment(\.dismiss) private var dismiss

    @State private var devices: [String: String] = [:]
    @State private var port = 53001
    @State private var panicDuration = 1.0
    @State private var minGoInterval = 0.0
    @State private var recordingCommand: KeyboardCommand?
    @State private var recordingMonitor: Any?

    private var snapshot: Snapshot { workspace.snapshot }

    var body: some View {
        let goKey = keyboard.display(for: .go) ?? "GO"
        let panicKey = keyboard.display(for: .panic) ?? "Panic"
        VStack(spacing: 0) {
            HStack {
                Label(L.t("settings.title"), systemImage: "gearshape")
                    .font(.headline)
                Spacer()
                Button(L.t("common.done")) { dismiss() }
                    .keyboardShortcut(.defaultAction)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 12)
            Divider()

            Form {
                Section(L.t("settings.language_section")) {
                    Picker(
                        L.t("lang.label"),
                        selection: Binding(
                            get: { localization.selectedCode },
                            set: { localization.setLanguage($0) }
                        )
                    ) {
                        ForEach(LocalizationService.supportedLanguages) { language in
                            Text(localization.displayName(for: language))
                                .tag(language.code)
                        }
                    }
                    Text(L.t("settings.language_hint"))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }

                Section(L.t("settings.transport_section")) {
                    LabeledContent("Minimum time between GO") {
                        HStack(spacing: 6) {
                            TextField(
                                "Seconds",
                                value: $minGoInterval,
                                format: .number.precision(.fractionLength(0...2))
                            )
                            .frame(width: 72)
                            .onSubmit(applyMinGoInterval)
                            Text("s").foregroundStyle(.secondary)
                        }
                    }
                    Text("Double-GO protection. The GO button turns red while a GO is suppressed. Applies to GO, \(goKey) and remote GO, not to individual cue triggers.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)

                    Toggle("Require a key up before re-arming GO", isOn: Binding(
                        get: { snapshot.requireKeyUpBeforeRearm },
                        set: { workspace.setRequireKeyUp($0) }
                    ))
                    Text("Holding \(goKey) fires GO once; the key must be released before the next GO.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)

                    LabeledContent("Panic duration") {
                        HStack(spacing: 6) {
                            TextField(
                                "Seconds",
                                value: $panicDuration,
                                format: .number.precision(.fractionLength(0...2))
                            )
                            .frame(width: 72)
                            .onSubmit(applyPanicDuration)
                            Text("s").foregroundStyle(.secondary)
                        }
                    }
                    Text("\(panicKey) fades all running cues out over this duration. A second \(panicKey) hard-stops immediately.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)

                    Toggle("Auto-number new cues", isOn: Binding(
                        get: { snapshot.autoNumberNewCues },
                        set: { workspace.setAutoNumber($0) }
                    ))
                    Toggle("Enable auto-load for new cues", isOn: Binding(
                        get: { snapshot.autoLoadNewCues },
                        set: { workspace.setAutoLoad($0) }
                    ))
                    Toggle("Lock playhead to selection", isOn: Binding(
                        get: { snapshot.lockPlayheadToSelection },
                        set: { workspace.setLockPlayhead($0) }
                    ))
                }

                Section("Remote control") {
                    Toggle("Listen for OSC on 127.0.0.1", isOn: Binding(
                        get: { workspace.oscEnabled },
                        set: { workspace.setOSCEnabled($0) }
                    ))
                    HStack {
                        Text("Listen port")
                        TextField("Port", value: $port, format: .number)
                            .frame(width: 90)
                            .onSubmit(applyPort)
                        Stepper("", value: $port, in: 1024...65535, step: 1)
                            .labelsHidden()
                            .onChange(of: port) { _ in applyPort() }
                        Button("Apply") { applyPort() }
                            .disabled(UInt16(clamping: port) == snapshot.oscListenPort)
                    }
                    Text("fineQ accepts /go, /panic, /stop, /playhead/next|previous and /cue/<number>/start|stop on this Mac. OSC is not exposed to the network.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    Toggle("Enable MIDI input (fineQ Input)", isOn: Binding(
                        get: { workspace.midiEnabled },
                        set: { workspace.midiEnabled = workspace.input.listenMIDI($0) }
                    ))
                    Text("MIDI input switches are session-only; cue trigger assignments are saved with the show.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section("Audition output") {
                    Picker("Audition device", selection: Binding(
                        get: { snapshot.auditionDevice },
                        set: { workspace.setAuditionDevice($0) }
                    )) {
                        Text("Same as cue output").tag(String?.none)
                        if let current = snapshot.auditionDevice, devices[current] == nil {
                            Text("Offline device").tag(Optional(current))
                        }
                        ForEach(devices.keys.sorted(), id: \.self) { uid in
                            Text(devices[uid] ?? uid).tag(Optional(uid))
                        }
                    }
                    Text("Audition plays an audio cue without moving the playhead. Choose a separate device to rehearse privately.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    HStack {
                        Button("Refresh Devices") {
                            devices = ShowOutput.audioDevices()
                            workspace.refreshDevices()
                        }
                        Text("\(devices.count) output device\(devices.count == 1 ? "" : "s") detected")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }

                Section("Performance") {
                    Text("Show Mode is remembered across launches, so a performance Mac reopens read-only.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section("Privacy") {
                    ReportConsentView(reporter: CrashReporter.shared)
                }

                Section("Keyboard") {
                    HStack(spacing: 12) {
                        Text("fineQ operator shortcuts are remappable. Standard File, Edit and Window shortcuts stay fixed.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                        Spacer(minLength: 0)
                        Button("Restore Defaults") { keyboard.resetToDefaults() }
                    }
                    if let message = keyboard.conflictMessage {
                        Label(message, systemImage: "exclamationmark.triangle.fill")
                            .font(.caption)
                            .foregroundStyle(.red)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    ForEach(KeyboardCommand.grouped) { group in
                        Text(group.name.uppercased())
                            .font(.caption2.bold())
                            .foregroundStyle(.secondary)
                        ForEach(group.commands) { command in
                            keyboardRow(command)
                        }
                    }
                }
            }
            .formStyle(.grouped)
        }
        .frame(width: 560, height: 720)
        .background(TransientSheetWindow())
        .onAppear {
            devices = ShowOutput.audioDevices()
            port = Int(snapshot.oscListenPort)
            panicDuration = snapshot.panicDurationSecs
            minGoInterval = snapshot.minGoIntervalSecs
        }
        .onChange(of: snapshot.oscListenPort) { port = Int($0) }
        .onChange(of: snapshot.panicDurationSecs) { panicDuration = $0 }
        .onChange(of: snapshot.minGoIntervalSecs) { minGoInterval = $0 }
        .onDisappear { stopRecording() }
    }

    // MARK: - Keyboard bindings

    private func keyboardRow(_ command: KeyboardCommand) -> some View {
        let isRecording = recordingCommand == command
        return HStack(spacing: 10) {
            Text(command.title)
                .lineLimit(1)
            Spacer(minLength: 8)
            Text(isRecording ? "Press a key…" : (keyboard.display(for: command) ?? "Off"))
                .font(.system(.caption, design: .monospaced))
                .foregroundStyle(
                    isRecording ? Color.accentColor
                        : (keyboard.binding(for: command) == nil ? Color.secondary : Color.primary)
                )
                .frame(minWidth: 92, alignment: .trailing)
            Button(isRecording ? "Cancel" : "Record") {
                isRecording ? stopRecording() : beginRecording(command)
            }
            .disabled(recordingCommand != nil && !isRecording)
            Button("Clear") {
                keyboard.clear(command)
                if isRecording { stopRecording() }
            }
            .disabled(keyboard.binding(for: command) == nil || isRecording)
        }
        .help(isRecording
              ? "Press the new shortcut for \(command.title), or Cancel. Esc is captured as a binding."
              : "Record a new shortcut for \(command.title).")
    }

    private func beginRecording(_ command: KeyboardCommand) {
        stopRecording()
        keyboard.clearMessage()
        recordingCommand = command
        recordingMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { event in
            guard !event.isARepeat, NSApp.modalWindow == nil else { return nil }
            guard let command = recordingCommand else { return event }
            keyboard.set(KeyBinding(event: event), for: command)
            stopRecording()
            return nil
        }
    }

    private func stopRecording() {
        if let monitor = recordingMonitor { NSEvent.removeMonitor(monitor) }
        recordingMonitor = nil
        recordingCommand = nil
    }

    private func applyMinGoInterval() {
        let clamped = min(max(minGoInterval, 0), 60)
        minGoInterval = clamped
        guard (clamped - snapshot.minGoIntervalSecs).magnitude > 0.0001 else { return }
        workspace.setMinGoInterval(clamped)
    }

    private func applyPanicDuration() {
        let clamped = min(max(panicDuration, 0), 60)
        panicDuration = clamped
        guard (clamped - snapshot.panicDurationSecs).magnitude > 0.0001 else { return }
        workspace.setPanicDuration(clamped)
    }

    private func applyPort() {
        let clamped = min(max(port, 1024), 65535)
        port = clamped
        guard UInt16(clamped) != snapshot.oscListenPort else { return }
        workspace.setOSCPort(UInt16(clamped))
    }
}
