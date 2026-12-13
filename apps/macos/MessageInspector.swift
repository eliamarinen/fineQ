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
        Form {
            HStack {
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
                Button { refresh() } label: { Label("Refresh ports", systemImage: "arrow.clockwise") }
                    .labelStyle(.iconOnly)
            }
            Text("fineQ Input is the app's trigger listener and is hidden from output destinations.")
                .font(.caption)
                .foregroundStyle(.secondary)
            Picker("Command", selection: $command) {
                Text("Note On").tag(MidiCommand.noteOn)
                Text("Note Off").tag(MidiCommand.noteOff)
                Text("Control Change").tag(MidiCommand.controlChange)
                Text("Program Change").tag(MidiCommand.programChange)
                Text("MIDI Show Control").tag(MidiCommand.showControl)
            }
            if command == .showControl {
                byte("Device ID", $channel)
                byte("Command format", $first)
                byte("Command", $second)
                TextField("Cue number", text: $number)
            } else {
                byte("Channel", $channel, 1...16)
                if command == .programChange {
                    byte("Program", $first)
                } else {
                    byte(command == .controlChange ? "Controller" : "Note", $first)
                    byte(command == .controlChange ? "Value" : "Velocity", $second)
                }
            }
        }
        .frame(maxWidth: 450)
        .onAppear(perform: refresh)
    }

    private func refresh() {
        ports = ShowOutput.destinations().keys
            .filter { $0 != "fineQ Input" }
            .sorted()
    }

    private func byte(_ name: String, _ value: Binding<UInt8>, _ range: ClosedRange<UInt8> = 0...127) -> some View {
        HStack {
            TextField(name, value: value, format: .number)
                .frame(width: 180)
            Stepper(name, value: value, in: range).labelsHidden()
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
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("Destination")
                TextField("Host", text: Binding(get: { host ?? "127.0.0.1" }, set: { host = $0 }))
                Text("Port")
                TextField("Port", value: Binding(get: { port }, set: {
                    if host == nil { host = "127.0.0.1" }
                    port = $0
                }), format: .number.grouping(.never)).frame(width: 76)
            }
            HStack {
                Text("OSC address")
                TextField("/address", text: $address)
            }
            Menu("Add Argument") {
                Button("Integer") { arguments.append(.integer(value: 0)) }
                Button("Float") { arguments.append(.float(value: 0)) }
                Button("String") { arguments.append(.text(value: "")) }
                Button("Boolean") { arguments.append(.boolean(value: true)) }
            }.fixedSize()
            ForEach(Array(cue.arguments.enumerated()), id: \.offset) { index, arg in
                HStack {
                    switch arg {
                    case let .integer(value):
                        TextField("Integer", value: Binding(get: { value }, set: { set(index, .integer(value: $0)) }), format: .number)
                    case let .float(value):
                        TextField("Float", value: Binding(get: { value }, set: { set(index, .float(value: $0)) }), format: .number)
                    case let .text(value):
                        TextField("String", text: Binding(get: { value }, set: { set(index, .text(value: $0)) }))
                    case let .boolean(value):
                        Toggle("Boolean", isOn: Binding(get: { value }, set: { set(index, .boolean(value: $0)) }))
                    }
                    Button { arguments.remove(at: index) } label: {
                        Label("Remove argument", systemImage: "minus.circle")
                    }.labelStyle(.iconOnly)
                }
            }
        }.frame(maxWidth: 540)
    }

    private func set(_ index: Int, _ argument: Argument) {
        guard arguments.indices.contains(index) else { return }
        arguments[index] = argument
    }
}
