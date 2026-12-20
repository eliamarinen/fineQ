import CoreMIDI
import Foundation

@MainActor
final class ShowInput {
    weak var workspace: ShowWorkspace?
    private var osc: DispatchSourceRead?
    /// Port the live listener is bound to, so replacing a show can keep an unchanged listener
    /// instead of racing the previous socket's asynchronous close.
    private var oscPort: UInt16?
    private var midiClient = MIDIClientRef()
    private var endpoint = MIDIEndpointRef()
    /// Suppress bursts from MIDI (and echoes right after a manual GO).
    private var lastTrigger: TimeInterval = 0
    private var lastRelease: TimeInterval = 0
    private let triggerWindow: TimeInterval = 0.15

    /// Listens for OSC on the show's configured port (default `53001`).
    ///
    /// Standard remote-control commands (`/go`, `/panic`, `/stop`, `/playhead/next|previous`,
    /// `/cue/<number>/start|stop`) and custom per-cue OSC triggers are all resolved in the core.
    func listenOSC(_ enabled: Bool, port: UInt16? = nil) -> Bool {
        let listenPort = port ?? workspace?.snapshot.oscListenPort ?? 53001
        if enabled, osc != nil, oscPort == listenPort {
            // Same port: keep the running socket. The handler reads through the workspace, so
            // it follows a replaced show without a bind/unbind race.
            return true
        }
        osc?.cancel()
        osc = nil
        oscPort = nil
        guard enabled else { return false }
        let fd = Darwin.socket(AF_INET, SOCK_DGRAM, 0)
        guard fd >= 0 else { return false }
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = listenPort.bigEndian
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        let status = withUnsafePointer(to: &address) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard status == 0 else {
            Darwin.close(fd)
            workspace?.setOutputError(
                "Can’t listen on 127.0.0.1:\(listenPort)",
                code: ErrorCode.invalidOperation
            )
            return false
        }
        let source = DispatchSource.makeReadSource(fileDescriptor: fd, queue: .main)
        source.setCancelHandler { Darwin.close(fd) }
        source.setEventHandler { [weak self] in
            guard let self, let workspace = self.workspace, workspace.oscEnabled else { return }
            var buffer = [UInt8](repeating: 0, count: 4097)
            let count = recv(fd, &buffer, 4097, MSG_DONTWAIT)
            guard count > 0, count <= 4096 else { return }
            if workspace.core.handleOscPacket(packet: Data(buffer.prefix(count))) {
                workspace.refresh()
            }
        }
        osc = source
        oscPort = listenPort
        source.resume()
        return true
    }

    func listenMIDI(_ enabled: Bool) -> Bool {
        if midiClient != 0 {
            MIDIClientDispose(midiClient)
            midiClient = 0
            endpoint = 0
        }
        guard enabled else { return false }
        let name = "fineQ Input" as CFString
        guard MIDIClientCreateWithBlock(name, &midiClient, nil) == noErr else {
            workspace?.setOutputError("Couldn’t open CoreMIDI", code: ErrorCode.invalidOperation)
            return false
        }
        let result = MIDIDestinationCreateWithBlock(midiClient, name, &endpoint) { [weak self] list, _ in
            // The packet list lives in CoreMIDI's buffer for the duration of the callback, so
            // walk it in place (a copy of the first packet would make MIDIPacketNext read
            // past the end of that copy for multi-packet lists).
            let messages = Self.midiMessages(in: list)
            guard !messages.isEmpty else { return }
            DispatchQueue.main.async {
                guard let self, self.workspace?.midiEnabled == true else { return }
                for message in messages { self.dispatch(message) }
            }
        }
        if result != noErr {
            workspace?.setOutputError("Couldn’t create fineQ Input", code: ErrorCode.invalidOperation)
        }
        return result == noErr
    }

    private struct MidiMessage {
        let status: UInt8
        let channel: Int
        let number: UInt8
        let value: UInt8
    }

    /// Walks a CoreMIDI packet list in place and returns every channel message it contains.
    ///
    /// The pointer stays inside CoreMIDI's own buffer: `MIDIPacketNext` does offset arithmetic
    /// on that buffer, so iterating a *copy* of the first packet (as an earlier version did)
    /// reads past the end of the copy for multi-packet lists.
    nonisolated private static func midiMessages(in list: UnsafePointer<MIDIPacketList>) -> [MidiMessage] {
        var messages: [MidiMessage] = []
        let count = Int(list.pointee.numPackets)
        guard count > 0 else { return messages }
        let firstOffset = MemoryLayout<MIDIPacketList>.offset(of: \.packet) ?? 8
        let dataOffset = MemoryLayout<MIDIPacket>.offset(of: \.data) ?? 10
        var cursor = UnsafeRawPointer(list)
            .advanced(by: firstOffset)
            .assumingMemoryBound(to: MIDIPacket.self)
        for _ in 0..<count {
            let length = Int(cursor.pointee.length)
            let bytes = UnsafeRawBufferPointer(
                start: UnsafeRawPointer(cursor).advanced(by: dataOffset),
                count: length
            )
            messages.append(contentsOf: parse(bytes))
            cursor = UnsafePointer(MIDIPacketNext(cursor))
        }
        return messages
    }

    /// Parses one MIDI packet's bytes into 3-byte channel messages.
    nonisolated private static func parse(_ bytes: UnsafeRawBufferPointer) -> [MidiMessage] {
        var messages: [MidiMessage] = []
        var index = 0
        while index + 2 < bytes.count {
            let status = bytes[index]
            guard status & 0x80 != 0 else {
                index += 1
                continue
            }
            let channel = Int(status & 0x0F) + 1
            switch status & 0xF0 {
            case 0x80, 0x90, 0xB0:
                messages.append(MidiMessage(status: status, channel: channel,
                                            number: bytes[index + 1], value: bytes[index + 2]))
                index += 3
            case 0xC0, 0xD0:
                index += 2
            case 0xE0:
                index += 3
            default:
                index += 1
            }
        }
        return messages
    }

    private func dispatch(_ message: MidiMessage) {
        let status = message.status & 0xF0
        let isRelease = status == 0x80 || (status == 0x90 && message.value == 0)
        if isRelease {
            release { cue in
                cue.midiTrigger == message.number && cue.triggerChannel == message.channel
                    && !cue.triggerCc && cue.secondTriggerOnRelease
            }
        } else if status == 0xB0 || (status == 0x90 && message.value > 0) {
            trigger { cue in
                cue.midiTrigger == message.number && cue.triggerChannel == message.channel
                    && cue.triggerCc == (status == 0xB0)
            }
        }
    }

    /// Fires only the first armed cue matching one OSC address / MIDI message, and ignores
    /// bursts within the debounce window (including immediately after a manual GO).
    private func trigger(_ matches: (CueDto) -> Bool) {
        guard let workspace, !workspace.showsWelcome else { return }
        let now = ProcessInfo.processInfo.systemUptime
        guard now - lastTrigger >= triggerWindow,
              now - workspace.lastManualGo >= triggerWindow else { return }
        guard let cue = workspace.snapshot.cues.first(where: { matches($0) && workspace.armed($0) }) else { return }
        lastTrigger = now
        workspace.core.startCue(cueId: cue.id)
        workspace.refresh()
    }

    private func release(_ matches: (CueDto) -> Bool) {
        guard let workspace, !workspace.showsWelcome else { return }
        let now = ProcessInfo.processInfo.systemUptime
        guard now - lastRelease >= triggerWindow else { return }
        guard let cue = workspace.snapshot.cues.first(where: { matches($0) && workspace.armed($0) }) else { return }
        lastRelease = now
        workspace.core.releaseCue(cueId: cue.id)
        workspace.refresh()
    }
}
