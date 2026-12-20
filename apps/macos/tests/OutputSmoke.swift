import AVFoundation
import AppKit
import CoreMIDI
import Darwin

@main
struct OutputSmoke {
    @MainActor static func main() async throws {
        let workspace = ShowWorkspace()
        let core = workspace.core
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("\(UUID()).wav")
        defer { try? FileManager.default.removeItem(at: url) }
        do {
            let format = AVAudioFormat(standardFormatWithSampleRate: 44100, channels: 1)!
            let silence = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 22050)!
            silence.frameLength = 22050
            silence.floatChannelData![0].update(repeating: 0, count: 22050)
            let file = try AVAudioFile(forWriting: url, settings: format.settings)
            try file.write(from: silence)
        }
        let audio = core.addAudioCues(paths: [url.path], afterId: nil)!
        core.go()
        try await Task.sleep(for: .milliseconds(150))
        precondition(workspace.outputError == nil, workspace.outputError ?? "")
        precondition(core.snapshot().activeVoices == 1)
        core.togglePause(cueId: audio)
        try await Task.sleep(for: .milliseconds(550))
        precondition(core.snapshot().running.first?.paused == true)
        core.togglePause(cueId: audio)
        try await Task.sleep(for: .milliseconds(650))
        precondition(core.snapshot().running.isEmpty)
        print("Silent WAV playback, pause, resume and completion passed")
        var looping = core.snapshot().cues[0]
        looping.looping = true
        looping.startSecs = 0.1
        looping.endSecs = 0.2
        looping.rate = 1.5
        looping.pan = -0.5
        looping.deviceUid = ShowOutput.audioDevices().keys.sorted().first
        _ = core.updateCue(dto: looping)
        let fadeID = core.addCue(kind: .fade, afterId: nil)
        var fade = core.snapshot().cues.last!
        fade.targetCueId = audio
        fade.stopTargetWhenDone = true
        fade.durationSecs = 0.15
        _ = core.updateCue(dto: fade)
        core.startCue(cueId: audio)
        try await Task.sleep(for: .milliseconds(350))
        precondition(core.snapshot().activeVoices == 1, workspace.outputError ?? "Loop failed")
        core.startCue(cueId: fadeID)
        try await Task.sleep(for: .milliseconds(350))
        precondition(core.snapshot().activeVoices == 0 && core.snapshot().running.isEmpty)
        print("Device selection, trimmed loop and fade-stop passed")

        // Pausing a Fade cue then pausing/resuming its target must leave the fade paused, and
        // resuming the Fade cue lets the fade-stop finish normally.
        var pausedFade = core.snapshot().cues.first { $0.id == fadeID }!
        pausedFade.durationSecs = 0.8
        pausedFade.stopTargetWhenDone = true
        precondition(core.updateCue(dto: pausedFade))
        var ownerAudio = core.snapshot().cues.first { $0.id == audio }!
        ownerAudio.looping = true
        ownerAudio.startSecs = 0
        ownerAudio.endSecs = 0.3
        ownerAudio.rate = 1.0
        ownerAudio.repeats = 0
        precondition(core.updateCue(dto: ownerAudio))
        core.startCue(cueId: audio)
        core.startCue(cueId: fadeID)
        try await Task.sleep(for: .milliseconds(120))
        core.pauseCue(cueId: fadeID)
        core.pauseCue(cueId: audio)
        core.resumeCue(cueId: audio)
        try await Task.sleep(for: .milliseconds(1000))
        precondition(
            core.snapshot().activeVoices == 1 && core.snapshot().running.contains { $0.cueId == audio },
            "pausing/resuming the target resumed a paused Fade cue"
        )
        core.resumeCue(cueId: fadeID)
        try await Task.sleep(for: .milliseconds(1000))
        precondition(
            core.snapshot().activeVoices == 0 && !core.snapshot().running.contains { $0.cueId == audio },
            "resuming the Fade cue did not finish its fade-stop"
        )
        core.hardStop()
        print("Independent Fade-owner and target pause state passed")

        // Preserve-pitch voices play through AVAudioEngine with a live meter tap; exercise the
        // tap path so a meter installation/removal regression fails here rather than on stage.
        var pitchCue = core.snapshot().cues.first { $0.id == audio }!
        pitchCue.preservePitch = true
        pitchCue.looping = false
        pitchCue.startSecs = 0
        pitchCue.endSecs = 0.3
        pitchCue.rate = 1.0
        pitchCue.repeats = 0
        precondition(core.updateCue(dto: pitchCue))
        core.startCue(cueId: audio)
        try await Task.sleep(for: .milliseconds(150))
        precondition(core.snapshot().activeVoices == 1, workspace.outputError ?? "Pitch voice failed")
        core.hardStop()
        try await Task.sleep(for: .milliseconds(80))
        precondition(core.snapshot().outputLevels.isEmpty)
        print("Preserve-pitch engine tap and meter teardown passed")

        let socket = Darwin.socket(AF_INET, SOCK_DGRAM, 0)
        defer { Darwin.close(socket) }
        var local = sockaddr_in()
        local.sin_family = sa_family_t(AF_INET)
        local.sin_addr.s_addr = inet_addr("127.0.0.1")
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        withUnsafeMutablePointer(to: &local) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                precondition(bind(socket, $0, length) == 0)
                precondition(getsockname(socket, $0, &length) == 0)
            }
        }
        let network = core.addCue(kind: .network, afterId: nil)
        var osc = core.snapshot().cues.last!
        osc.oscHost = "127.0.0.1"
        osc.oscPort = UInt16(bigEndian: local.sin_port)
        osc.oscAddress = "/test"
        osc.arguments = [.integer(value: 42)]
        _ = core.updateCue(dto: osc)
        core.startCue(cueId: network)
        try await Task.sleep(for: .milliseconds(300))
        var bytes = [UInt8](repeating: 0, count: 128)
        let count = recv(socket, &bytes, 128, MSG_DONTWAIT)
        precondition(count == 16 && bytes[15] == 42 && bytes[9] == 105)
        print("OSC loopback passed")

        var client = MIDIClientRef()
        var endpoint = MIDIEndpointRef()
        let name = "fineQ Test \(UUID())"
        let received = DispatchSemaphore(value: 0)
        precondition(MIDIClientCreateWithBlock(name as CFString, &client, nil) == noErr)
        defer { MIDIClientDispose(client) }
        let status = MIDIDestinationCreateWithBlock(client, name as CFString, &endpoint) { packets, _ in
            let packet = packets.pointee.packet
            if packet.length == 3 && packet.data.0 == 0x92 && packet.data.1 == 63 && packet.data.2 == 81 {
                received.signal()
            }
        }
        precondition(status == noErr)
        defer { MIDIEndpointDispose(endpoint) }
        let midi = core.addCue(kind: .midi, afterId: nil)
        var message = core.snapshot().cues.last!
        message.midiDestination = ShowOutput.destinations().first { $0.value == endpoint }!.key
        message.channel = 3
        message.byteOne = 63
        message.byteTwo = 81
        _ = core.updateCue(dto: message)
        core.startCue(cueId: midi)
        try await Task.sleep(for: .milliseconds(300))
        precondition(received.wait(timeout: .now()) == .success, workspace.outputError ?? "No MIDI packet")
        print("CoreMIDI virtual destination passed")

        let wait = core.addCue(kind: .wait, afterId: nil)
        var trigger = core.snapshot().cues.last!
        trigger.oscTrigger = "/test"
        trigger.triggerChannel = 3
        trigger.midiTrigger = 63
        _ = core.updateCue(dto: trigger)
        workspace.showsWelcome = false
        workspace.refresh()
        workspace.oscEnabled = workspace.input.listenOSC(true)
        precondition(workspace.oscEnabled)
        local.sin_port = UInt16(53001).bigEndian
        withUnsafePointer(to: &local) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                precondition(sendto(socket, bytes, count, 0, $0, length) == count)
            }
        }
        try await Task.sleep(for: .milliseconds(200))
        precondition(core.snapshot().running.contains { $0.cueId == wait })
        core.hardStop()
        workspace.oscEnabled = workspace.input.listenOSC(false)
        workspace.midiEnabled = workspace.input.listenMIDI(true)
        precondition(workspace.midiEnabled)
        let input = ShowOutput.destinations().first { $0.key == "fineQ Input" }!.value
        var output = MIDIPortRef()
        precondition(MIDIOutputPortCreate(client, "test" as CFString, &output) == noErr)
        var packet = MIDIPacketList()
        packet.numPackets = 1
        packet.packet.length = 3
        packet.packet.data.0 = 0x92
        packet.packet.data.1 = 63
        packet.packet.data.2 = 81
        precondition(MIDISend(output, input, &packet) == noErr)
        try await Task.sleep(for: .milliseconds(200))
        precondition(core.snapshot().running.contains { $0.cueId == wait })
        workspace.midiEnabled = workspace.input.listenMIDI(false)
        core.hardStop()
        print("Local OSC and MIDI input triggers passed")

        // Audition plays on the audition device without moving the playhead, and the snapshot
        // reports the running cue as an audition.
        let auditionDevice = ShowOutput.audioDevices().keys.sorted().first
        core.setAuditionDevice(uid: auditionDevice)
        workspace.showsWelcome = false
        workspace.refresh()
        workspace.audition(audio)
        try await Task.sleep(for: .milliseconds(150))
        precondition(
            core.snapshot().running.contains { $0.cueId == audio && $0.audition },
            workspace.outputError ?? "Audition did not start"
        )
        workspace.audition(audio)
        try await Task.sleep(for: .milliseconds(60))
        precondition(!core.snapshot().running.contains { $0.cueId == audio })
        precondition(core.snapshot().outputLevels.isEmpty, "meters should clear when idle")
        core.hardStop()
        print("Audition routing and meter reset passed")

        let show = url.deletingPathExtension().appendingPathExtension("fineq")
        defer { try? FileManager.default.removeItem(at: show) }
        let before = core.snapshot().cues
        try core.save(path: show.path)
        core.newShow()
        try core.open(path: show.path)
        let after = core.snapshot().cues
        precondition(after.count == before.count)
        // Referenced media is copied into <show>.fineq/audio/ and stored bundle-relative, so the
        // resolved file path changes on reopen. Every other cue field must survive untouched.
        for (old, new) in zip(before, after) {
            var old = old
            old.filePath = new.filePath
            precondition(old == new, "Cue settings changed across save and reopen")
        }
        for cue in after {
            guard let path = cue.filePath else { continue }
            precondition(FileManager.default.fileExists(atPath: path), "Missing bundled media: \(path)")
        }
        print("Cue settings and bundled media survived save and reopen")

        // Show settings live in the bundle and are restored on open.
        core.setOscEnabled(enabled: false)
        core.setOscListenPort(port: 54001)
        core.setAuditionDevice(uid: "Test Audition")
        try core.saveCurrent()
        core.newShow()
        try core.open(path: show.path)
        let settings = core.snapshot()
        precondition(!settings.oscEnabled)
        precondition(settings.oscListenPort == 54001)
        precondition(settings.auditionDevice == "Test Audition")
        precondition(settings.filePath == show.path, "bundle path is remembered after save")
        print("Show settings and bundle path survived save and reopen")

        // Transport rules: GO moves the playhead at trigger time past the whole sequence and
        // never re-fires at the end; Reset All rewinds and loads the first cue; key-up re-arm
        // and the minimum GO interval guard GO; Load/GoTo never start; explicit pause/resume
        // and stop-all are guarded.
        core.newShow()
        func setWait(_ id: String, duration: Double, continueMode: ContinueDto = .doNotContinue) {
            guard var cue = core.snapshot().cues.first(where: { $0.id == id }) else { return }
            cue.durationSecs = duration
            cue.continueMode = continueMode
            precondition(core.updateCue(dto: cue), "wait cue edit")
        }
        let first = core.addCue(kind: .wait, afterId: nil)
        setWait(first, duration: 0.1, continueMode: .autoContinue)
        let second = core.addCue(kind: .wait, afterId: nil)
        setWait(second, duration: 0.1, continueMode: .autoContinue)
        let third = core.addCue(kind: .wait, afterId: nil)
        setWait(third, duration: 5.0)
        let nextCue = core.addCue(kind: .wait, afterId: nil)
        setWait(nextCue, duration: 5.0)

        core.setPlayhead(cueId: first)
        precondition(!core.snapshot().goBlocked)
        core.go()
        precondition(
            core.snapshot().playhead == nextCue,
            "GO advances the playhead past the whole auto-continue sequence"
        )
        try await Task.sleep(for: .milliseconds(400))
        precondition(
            core.snapshot().playhead == nextCue,
            "finishing the sequence never re-fires GO"
        )
        precondition(core.snapshot().running.contains { $0.cueId == third })
        core.hardStop()

        core.resetAll()
        let reset = core.snapshot()
        precondition(reset.playhead == first, "Reset All rewinds to the first cue")
        precondition(reset.running.isEmpty)
        precondition(
            reset.cues.first { $0.id == first }!.loaded,
            "Reset All loads the first cue"
        )

        precondition(core.keyGoIfOnStandby(cueId: first), "key GO fires")
        precondition(core.snapshot().playhead == nextCue)
        precondition(
            !core.keyGoIfOnStandby(cueId: nextCue),
            "the GO key must be released before it can fire again"
        )
        core.rearmGo()
        precondition(core.keyGoIfOnStandby(cueId: nextCue), "key GO is re-armed after key up")
        precondition(core.snapshot().playhead == nil)
        core.hardStop()

        core.resetAll()
        core.setMinGoInterval(seconds: 0.4)
        core.go()
        precondition(core.snapshot().playhead == nextCue)
        precondition(core.snapshot().goBlocked, "double-GO protection is active")
        core.go()
        precondition(core.snapshot().playhead == nextCue, "a blocked GO does nothing")
        try await Task.sleep(for: .milliseconds(500))
        precondition(!core.snapshot().goBlocked, "protection expires after the interval")
        core.setMinGoInterval(seconds: 0)
        core.hardStop()

        core.setPlayhead(cueId: nextCue)
        core.loadCue(cueId: first, time: 0)
        precondition(core.snapshot().cues.first { $0.id == first }!.loaded)
        precondition(core.snapshot().playhead == nextCue, "Load never moves the playhead")
        precondition(core.snapshot().running.isEmpty, "Load never starts the cue")
        core.resetCue(cueId: first)
        precondition(!core.snapshot().cues.first { $0.id == first }!.loaded)
        core.gotoCue(cueId: first)
        precondition(core.snapshot().playhead == first, "GoTo moves the playhead")
        precondition(core.snapshot().running.isEmpty, "GoTo never starts the cue")

        core.preview(cueId: third) // Wait cues have no output: preview is a no-op.
        precondition(core.snapshot().running.isEmpty)
        core.startCue(cueId: third)
        core.startCue(cueId: nextCue)
        precondition(core.snapshot().running.count == 2)
        core.pauseAll()
        precondition(core.snapshot().running.allSatisfy(\.paused), "Pause All pauses every cue")
        core.resumeAll()
        precondition(core.snapshot().running.allSatisfy { !$0.paused }, "Resume All resumes")
        core.pauseCue(cueId: "not-a-cue") // stale ids are a no-op
        core.stopAll()
        precondition(core.snapshot().running.isEmpty, "Stop All hard-stops")

        core.setRequireKeyUpBeforeRearm(required: false)
        core.setLockPlayheadToSelection(locked: false)
        core.setAutoNumberNewCues(enabled: false)
        core.setAutoLoadNewCues(enabled: true)
        let configured = core.snapshot()
        precondition(!configured.requireKeyUpBeforeRearm)
        precondition(!configured.lockPlayheadToSelection)
        precondition(!configured.autoNumberNewCues)
        precondition(configured.autoLoadNewCues)
        let blank = core.addCue(kind: .memo, afterId: nil)
        let blankCue = core.snapshot().cues.first { $0.id == blank }!
        precondition(blankCue.number.isEmpty, "auto-numbering off leaves numbers blank")
        precondition(blankCue.autoLoad, "new cues inherit auto-load")
        core.setRequireKeyUpBeforeRearm(required: true)
        core.setLockPlayheadToSelection(locked: true)
        core.setAutoNumberNewCues(enabled: true)
        core.setAutoLoadNewCues(enabled: false)
        core.hardStop()
        print("Transport: GO/sequence, key-up, double-GO, reset, load, pause and stop rules passed")

        // The eleven direct toolbar transport-cue buttons: the five original presets plus the six
        // promoted commands (Go To, Arm, Disarm, Target, Devamp and generic Control). Each creates
        // the advertised Control cue in a single undo step, inserts it beside the selection and
        // selects it. The compact "…" overflow iterates the same `more` list.
        workspace.showMode = false
        workspace.showsWelcome = false
        core.newShow()
        workspace.refresh()
        let anchor = core.addCue(kind: .memo, afterId: nil)
        core.setPlayhead(cueId: anchor)
        workspace.refresh()

        precondition(TransportCueCommand.primary.count == 5)
        precondition(TransportCueCommand.more.count == 6)
        precondition(
            TransportCueCommand.more.map(\.title) == ["Go To", "Arm", "Disarm", "Target", "Devamp", "Control"],
            "the six promoted transport commands are listed in toolbar order"
        )
        precondition(Set(TransportCueCommand.all.map(\.title)).count == 11)
        precondition(
            TransportCueCommand.all.allSatisfy { !$0.symbol.isEmpty },
            "each direct transport button has an SF Symbol"
        )
        precondition(TransportCueCommand.more.compactMap(\.action) == ControlActionDto.transportCueMore)
        precondition(
            ControlActionDto.transportCueAll
                == ControlActionDto.transportCuePrimary + ControlActionDto.transportCueMore
        )

        for tool in TransportCueCommand.all {
            workspace.selectedCueID = anchor
            let id = tool.add(to: workspace, after: workspace.selectedCueID)
            precondition(id != nil, "\(tool.title) button creates a cue")
            let cue = core.snapshot().cues.first { $0.id == id }!
            precondition(cue.kind == .control)
            if let action = tool.action {
                precondition(cue.controlAction == action)
                precondition(cue.name == "New \(action.transportTitle) cue")
            } else {
                precondition(cue.controlAction == ControlActionDto.start)
                precondition(cue.name == "New Control cue")
            }
            precondition(cue.targetCueId == nil, "new transport cues have no target")
            precondition(workspace.selectedCueID == id, "the new cue is selected")
            precondition(
                core.snapshot().cues.first { $0.id == anchor }!.depth == cue.depth,
                "the new cue sits beside the selection"
            )
            precondition(core.undo(), "creating a transport cue is one undo step")
            precondition(!core.snapshot().cues.contains { $0.id == id })
            workspace.refresh()
        }

        // Show Mode blocks creating cues from the toolbar and the menus.
        workspace.selectedCueID = anchor
        workspace.showMode = true
        precondition(workspace.addControlCue(.stop) == nil)
        precondition(TransportCueCommand.genericControl.add(to: workspace, after: nil) == nil)
        workspace.showMode = false
        workspace.selectedCueID = nil
        let appended = workspace.addControlCue(.reset)
        precondition(appended != nil)
        precondition(
            core.snapshot().cues.last?.id == appended,
            "a transport cue without a selection appends at the end"
        )
        print("Toolbar transport cue actions: all 11 presets including the six promoted commands passed")

        // Multi-selection and row moves. The primary cue follows the selection set, moves use
        // one core edit and one undo step, and drop targets follow the list rules.
        core.newShow()
        workspace.refresh()
        workspace.showsWelcome = false
        workspace.showMode = false

        let m1 = core.addCue(kind: .memo, afterId: nil)
        let m2 = core.addCue(kind: .memo, afterId: m1)
        let m3 = core.addCue(kind: .memo, afterId: m2)
        workspace.refresh()

        workspace.selectedCueID = m1
        precondition(workspace.selectedCueIDs == [m1], "a primary selection seeds the multi-selection")
        workspace.selectedCueIDs = [m1, m3]
        precondition(workspace.selectedCueID == m1, "the primary stays in tree order")
        workspace.selectedCueID = m3
        precondition(workspace.selectedCueIDs == [m3], "changing the primary collapses extra selection")

        precondition(workspace.moveCues([m3], parentID: nil, beforeID: m1), "moving before a root cue succeeds")
        workspace.refresh()
        precondition(
            core.snapshot().cues.map(\.id) == [m3, m1, m2],
            "moveCues inserts before the anchor cue"
        )
        precondition(core.undo(), "a cue move is one undo step")
        workspace.refresh()
        precondition(
            core.snapshot().cues.map(\.id) == [m1, m2, m3],
            "undo restores the original row order"
        )

        let parentGroup = core.addCue(kind: .group, afterId: nil)
        workspace.refresh()
        precondition(workspace.moveSelection([m2], onto: parentGroup), "a drop on a Group appends a child")
        workspace.refresh()
        precondition(
            core.snapshot().cues.first { $0.id == m2 }?.parentId == parentGroup,
            "the dropped cue is now inside the Group"
        )
        precondition(workspace.moveSelection([m2], onto: m3), "a drop on a row inserts before it")
        workspace.refresh()
        let moved = core.snapshot().cues.first { $0.id == m2 }!
        precondition(moved.parentId == nil && moved.depth == 0, "the cue returned to the root")
        let rootOrder = core.snapshot().cues.map(\.id)
        precondition(
            rootOrder.firstIndex(of: m2)! < rootOrder.firstIndex(of: m3)!,
            "the cue sits before the drop row"
        )
        precondition(
            !workspace.moveSelection([parentGroup], onto: parentGroup),
            "a Group cannot be dropped into itself"
        )

        workspace.selectedCueIDs = [m1, m2]
        workspace.deleteCues(workspace.selectedCueIDs)
        precondition(
            !core.snapshot().cues.contains { $0.id == m1 || $0.id == m2 },
            "multi-selection delete removes every selected cue"
        )
        precondition(workspace.selectedCueIDs.isEmpty, "stale ids leave the selection")
        precondition(workspace.selectedCueID == nil, "the primary cue clears after delete")
        print("Multi-selection: primary sync, reorder, reparent, drop-before and multi-delete passed")


        // Remappable operator shortcuts are persisted, observable and conflict-checked. The
        // smoke target cannot host the SwiftUI toolbar or the global header row, so the removed
        // Reset/Pause/Resume header buttons are verified with OCU against the running app; here
        // we assert the shortcuts that preserve their functionality in the Transport menu.
        let suite = "fineq.keyboard-smoke-\(UUID())"
        let keyboardDefaults = UserDefaults(suiteName: suite)!
        defer { keyboardDefaults.removePersistentDomain(forName: suite) }
        let keys = KeyboardBindings(defaults: keyboardDefaults)

        precondition(keys.binding(for: .go)?.display == "Space")
        precondition(keys.binding(for: .panic)?.display == "Esc")
        precondition(keys.binding(for: .stopAll)?.display == "⌘.")
        precondition(keys.binding(for: .pauseAll)?.display == "[")
        precondition(keys.binding(for: .resumeAll)?.display == "]")
        precondition(keys.binding(for: .resetAll)?.display == "⇧⌘R")
        precondition(keys.binding(for: .preview)?.display == "V")
        precondition(keys.binding(for: .audition)?.display == "⌥V")
        precondition(keys.binding(for: .startCue)?.display == "⌘Return")
        precondition(keys.binding(for: .pauseCue)?.display == "⌥⌘P")
        precondition(keys.binding(for: .stopCue)?.display == "⌥⌘.")
        precondition(keys.binding(for: .editName)?.display == "Q")
        precondition(keys.binding(for: .duplicateCue)?.display == "⌘D")
        precondition(keys.binding(for: .moveCueUp)?.display == "⌥⌘↑")
        precondition(keys.binding(for: .moveCueDown)?.display == "⌥⌘↓")
        precondition(keys.binding(for: .setStandby)?.display == "⌘L")
        precondition(keys.binding(for: .selectCue)?.display == "⌘J")
        precondition(keys.binding(for: .movePlayhead)?.display == "⇧⌘J")
        precondition(keys.binding(for: .nextSequence)?.display == "=")
        precondition(keys.binding(for: .previousSequence)?.display == "-")
        precondition(keys.binding(for: .showWarnings)?.display == "⌘B")
        precondition(keys.binding(for: .enterShowMode)?.display == "⇧⌘]")
        precondition(keys.binding(for: .exitShowMode)?.display == "⇧⌘[")
        precondition(keys.binding(for: .showInspector)?.display == "⌘I")
        precondition(keys.binding(for: .addTransportCue1)?.display == "⌥⌘1")
        precondition(keys.binding(for: .addTransportCue5)?.display == "⌥⌘5")

        // Every remappable command has a unique default chord.
        precondition(KeyboardCommand.allCases.allSatisfy { keys.binding(for: $0) != nil })
        let defaultChords = Set(KeyboardCommand.allCases.map { command in
            let binding = keys.binding(for: command)!
            return "\(binding.keyCode)-\(binding.modifierFlags)"
        })
        precondition(defaultChords.count == KeyboardCommand.allCases.count)

        // Remap Preview to G: display, dispatch and persistence follow the store.
        precondition(keys.set(KeyBinding(keyCode: 5, characters: "g", modifiers: []), for: .preview))
        let gEvent = NSEvent.keyEvent(
            with: .keyDown,
            location: .zero,
            modifierFlags: [],
            timestamp: 0,
            windowNumber: 0,
            context: nil,
            characters: "g",
            charactersIgnoringModifiers: "g",
            isARepeat: false,
            keyCode: 5
        )!
        precondition(keys.command(matching: gEvent) == .preview)
        precondition(keys.menuTitle("Preview Selected Cue", .preview) == "Preview Selected Cue (G)")
        precondition(keys.set(
            KeyBinding(keyCode: 5, characters: "g", modifiers: [.command, .shift]),
            for: .preview
        ))
        precondition(keys.menuShortcut(for: .preview) != nil)

        // Custom-binding and reserved-macOS conflicts are rejected with a reason.
        precondition(!keys.set(KeyBinding(keyCode: 49, characters: " ", modifiers: []), for: .audition))
        precondition(keys.conflictMessage?.contains("GO") == true)
        precondition(!keys.set(KeyBinding(keyCode: 1, characters: "s", modifiers: [.command]), for: .preview))
        precondition(keys.conflictMessage?.contains("reserved") == true)

        // A fresh store restores the custom binding; Restore Defaults returns QLab-like chords.
        let restored = KeyboardBindings(defaults: keyboardDefaults)
        precondition(restored.binding(for: .preview)?.modifiers == [.command, .shift])
        restored.resetToDefaults()
        precondition(restored.binding(for: .preview)?.display == "V")
        precondition(restored.binding(for: .resetAll)?.display == "⇧⌘R")
        precondition(restored.set(nil, for: .nextSequence))
        precondition(restored.binding(for: .nextSequence) == nil, "a cleared binding is Off")
        print("Remappable keyboard bindings, conflict checks and persistence passed")

        // File drops: classification, batch import into a Group, one undo step, and
        // non-blocking feedback for files that are not audio or shows.
        let unsupported = FileManager.default.temporaryDirectory
            .appendingPathComponent("drop-\(UUID()).txt")
        try "not audio".write(to: unsupported, atomically: true, encoding: .utf8)
        defer { try? FileManager.default.removeItem(at: unsupported) }

        let classified = ShowWorkspace.classify([
            url,
            unsupported,
            URL(fileURLWithPath: show.path),
        ])
        precondition(classified.audio == [url])
        precondition(classified.unsupported == [unsupported])
        precondition(classified.shows.map(\.path) == [show.path])
        precondition(ShowWorkspace.classify([]).isEmpty)
        precondition(!ShowWorkspace.isAudioFile(unsupported))
        precondition(ShowWorkspace.isAudioFile(URL(fileURLWithPath: "/tmp/missing.flac")))
        precondition(!ShowWorkspace.isAudioFile(URL(fileURLWithPath: "/tmp/notes.txt")))
        precondition(ShowWorkspace.isShowPackage(URL(fileURLWithPath: show.path)))

        let group = core.addCue(kind: .group, afterId: nil)
        workspace.refresh()
        let cueCount = core.snapshot().cues.count
        precondition(!workspace.handleDroppedItems([], source: .cueList))
        precondition(core.snapshot().cues.count == cueCount, "empty drops must not edit the show")

        workspace.outputError = nil
        precondition(workspace.handleDroppedItems([url, unsupported], ontoCueID: group))
        var dropped = core.snapshot()
        let children = dropped.cues.filter { $0.parentId == group }
        precondition(children.count == 1, "only the audio file becomes a cue")
        precondition(children[0].kind == .audio)
        precondition(children[0].name == url.deletingPathExtension().lastPathComponent)
        precondition(children[0].filePath != nil)
        precondition(workspace.selectedCueID == children[0].id, "the first new cue is selected")
        precondition(
            workspace.outputError?.contains("drop-") == true,
            workspace.outputError ?? "unsupported drop should be reported"
        )
        precondition(core.undo(), "the whole batch is one undo step")
        dropped = core.snapshot()
        precondition(!dropped.cues.contains { $0.id == children[0].id })

        workspace.outputError = nil
        let beforeMixed = core.snapshot().cues.count
        precondition(workspace.handleDroppedItems([url, URL(fileURLWithPath: show.path)]))
        precondition(core.snapshot().cues.count == beforeMixed + 1)
        precondition(
            workspace.outputError?.contains(".fineq") == true
                || workspace.outputError?.contains("by itself") == true,
            workspace.outputError ?? "mixed show + audio drop should explain the show was not opened"
        )

        let welcome = ShowWorkspace()
        precondition(welcome.showsWelcome)
        precondition(welcome.handleDroppedItems([url], source: .welcome))
        precondition(!welcome.showsWelcome, "welcome audio drops transition to the cue list")
        precondition(welcome.snapshot.cues.count == 1)
        precondition(welcome.snapshot.cues[0].kind == .audio)
        welcome.core.hardStop()
        print("File drop classification, group import, undo and mixed handling passed")
    }
}
