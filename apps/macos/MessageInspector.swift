import SwiftUI

struct MidiInspector: View {
    @Binding var destination: String?
    @Binding var command: MidiCommand
    @Binding var channel: UInt8
    @Binding var first: UInt8
    @Binding var second: UInt8
    @Binding var number: String
    @State private var ports: [String] = []

    var body: some View {
        QLabTwoColumn {
            VStack(alignment: .leading, spacing: 10) {
                qlabRow("Destination", width: 82) {
                    HStack(spacing: 6) {
                        Picker("Destination", selection: $destination) {
                            Text("Unpatched").tag(String?.none)
                            if let destination, !ports.contains(destination) {
                                Text(destination == "fineQ Input"
                                     ? "fineQ Input (input only)"
                                     : "\(destination) (offline)")
                                    .tag(Optional(destination))
                            }
                            ForEach(ports, id: \.self) { Text($0).tag(Optional($0)) }
                        }
                        .labelsHidden()
                        Button { refresh() } label: {
                            Image(systemName: "arrow.clockwise")
                        }
                        .buttonStyle(.borderless)
                        .help("Refresh MIDI output ports")
                        .accessibilityLabel("Refresh ports")
                    }
                }
                qlabRow("Command", width: 82) {
                    Picker("Command", selection: $command) {
                        Text("Note On").tag(MidiCommand.noteOn)
                        Text("Note Off").tag(MidiCommand.noteOff)
                        Text("Control Change").tag(MidiCommand.controlChange)
                        Text("Program Change").tag(MidiCommand.programChange)
                        Text("MIDI Show Control").tag(MidiCommand.showControl)
                    }
                    .labelsHidden()
                }
                Text("fineQ Input is reserved for trigger input.")
                    .font(.caption)
                    .foregroundStyle(.tertiary)
                    .padding(.leading, 88)
            }
        } right: {
            VStack(alignment: .leading, spacing: 10) {
                if command == .showControl {
                    byteRow("Device ID", $channel)
                    byteRow("Cmd Format", $first)
                    byteRow("Command", $second)
                    qlabRow("Cue Number", width: 86) {
                        TextField("Cue number", text: $number)
                            .labelsHidden()
                            .frame(maxWidth: 160, alignment: .leading)
                    }
                } else {
                    byteRow("Channel", $channel, 1...16)
                    if command == .programChange {
                        byteRow("Program", $first)
                    } else {
                        byteRow(command == .controlChange ? "Controller" : "Note", $first)
                        byteRow(command == .controlChange ? "Value" : "Velocity", $second)
                    }
                }
            }
        }
        .onAppear(perform: refresh)
    }

    private func refresh() {
        ports = ShowOutput.destinations().keys
            .filter { $0 != "fineQ Input" }
            .sorted()
    }

    private func byteRow(_ name: String, _ value: Binding<UInt8>, _ range: ClosedRange<UInt8> = 0...127) -> some View {
        qlabRow(name, width: 86) {
            HStack(spacing: 4) {
                TextField(name, value: value, format: .number)
                    .labelsHidden()
                    .multilineTextAlignment(.center)
                    .monospacedDigit()
                    .frame(width: 64)
                Stepper(name, value: value, in: range)
                    .labelsHidden()
                Spacer(minLength: 0)
            }
        }
    }
}

struct OscInspector: View {
    let cue: CueDto
    @Binding var host: String?
    @Binding var port: UInt16
    @Binding var address: String
    @Binding var arguments: [Argument]

    var body: some View {
        QLabTwoColumn {
            VStack(alignment: .leading, spacing: 10) {
                qlabRow("Host", width: 64) {
                    TextField("127.0.0.1", text: Binding(
                        get: { host ?? "127.0.0.1" },
                        set: { host = $0 }
                    ))
                    .labelsHidden()
                }
                qlabRow("Port", width: 64) {
                    TextField("53000", value: Binding(
                        get: { port },
                        set: {
                            if host == nil { host = "127.0.0.1" }
                            port = $0
                        }
                    ), format: .number.grouping(.never))
                    .labelsHidden()
                    .monospacedDigit()
                    .frame(width: 84, alignment: .leading)
                }
                qlabRow("Address", width: 64) {
                    TextField("/address", text: $address)
                        .labelsHidden()
                        .font(.system(size: 12, design: .monospaced))
                }
            }
        } right: {
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 8) {
                    Text("Arguments")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondary)
                    Spacer(minLength: 0)
                    Menu("Add") {
                        Button("Integer") { arguments.append(.integer(value: 0)) }
                        Button("Float") { arguments.append(.float(value: 0)) }
                        Button("String") { arguments.append(.text(value: "")) }
                        Button("Boolean") { arguments.append(.boolean(value: true)) }
                    }
                    .fixedSize()
                }
                if cue.arguments.isEmpty {
                    Text("No arguments.")
                        .font(.caption)
                        .foregroundStyle(.tertiary)
                } else {
                    ForEach(Array(cue.arguments.enumerated()), id: \.offset) { index, arg in
                        HStack(spacing: 8) {
                            Text(argumentTypeLabel(arg))
                                .font(.caption2.monospaced())
                                .foregroundStyle(.secondary)
                                .frame(width: 44, alignment: .trailing)
                            argumentField(index: index, arg: arg)
                            Button {
                                guard arguments.indices.contains(index) else { return }
                                arguments.remove(at: index)
                            } label: {
                                Image(systemName: "minus.circle")
                            }
                            .buttonStyle(.borderless)
                            .help("Remove argument")
                            .accessibilityLabel("Remove argument")
                        }
                    }
                }
            }
        }
    }

    private func argumentTypeLabel(_ arg: Argument) -> String {
        switch arg {
        case .integer: "int"
        case .float: "float"
        case .text: "str"
        case .boolean: "bool"
        }
    }

    @ViewBuilder
    private func argumentField(index: Int, arg: Argument) -> some View {
        switch arg {
        case let .integer(value):
            TextField("Integer", value: Binding(get: { value }, set: { set(index, .integer(value: $0)) }), format: .number)
                .labelsHidden()
                .monospacedDigit()
        case let .float(value):
            TextField("Float", value: Binding(get: { value }, set: { set(index, .float(value: $0)) }), format: .number)
                .labelsHidden()
                .monospacedDigit()
        case let .text(value):
            TextField("String", text: Binding(get: { value }, set: { set(index, .text(value: $0)) }))
                .labelsHidden()
        case let .boolean(value):
            Toggle("True", isOn: Binding(get: { value }, set: { set(index, .boolean(value: $0)) }))
                .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private func set(_ index: Int, _ argument: Argument) {
        guard arguments.indices.contains(index) else { return }
        arguments[index] = argument
    }
}

struct QLabTwoColumn<Left: View, Right: View>: View {
    let spacing: CGFloat
    @ViewBuilder let left: () -> Left
    @ViewBuilder let right: () -> Right

    init(
        spacing: CGFloat = 18,
        @ViewBuilder left: @escaping () -> Left,
        @ViewBuilder right: @escaping () -> Right
    ) {
        self.spacing = spacing
        self.left = left
        self.right = right
    }

    var body: some View {
        HStack(alignment: .top, spacing: spacing) {
            left()
                .frame(maxWidth: .infinity, alignment: .topLeading)
            Divider()
            right()
                .frame(maxWidth: .infinity, alignment: .topLeading)
        }
    }
}

func qlabRow<Content: View>(
    _ label: String,
    width: CGFloat = 78,
    alignment: VerticalAlignment = .center,
    @ViewBuilder content: () -> Content
) -> some View {
    HStack(alignment: alignment, spacing: 8) {
        Text(label + ":")
            .foregroundStyle(.secondary)
            .frame(width: width, alignment: .trailing)
        content()
            .frame(maxWidth: .infinity, alignment: .leading)
    }
    .frame(minHeight: 22)
}
