import AVFoundation
import AudioToolbox
import CoreAudio
import CoreMIDI
import Network

@MainActor
final class ShowOutput: OutputSink {
    weak var workspace: ShowWorkspace?

    /// Pitch-preserving player backed by `AVAudioEngine` + `AVAudioUnitTimePitch`.
    ///
    /// `AVAudioPlayer` changes pitch with `rate`; routing the file through a time-pitch unit
    /// keeps pitch stable while the rate changes, matching QLab's "Preserve pitch" checkbox.
    private final class PitchVoice: @unchecked Sendable {
        private let engine = AVAudioEngine()
        private let node = AVAudioPlayerNode()
        private let timePitch = AVAudioUnitTimePitch()
        private let mixer = AVAudioMixerNode()
        private let file: AVAudioFile
        let fileDuration: Double
        private let startFrame: AVAudioFramePosition
        private let framesPerPass: AVAudioFrameCount
        private var looping: Bool
        private var repeats: Int
        private var finished = false
        private var started = false
        private let startSeconds: Double

        /// Peak levels measured by a tap on the voice's post-fader mixer.
        private let meterLock = NSLock()
        private var meterPeaks: [Float] = []
        private var meterInstalled = false

        init(
            url: URL,
            start: Double,
            end: Double?,
            rate: Double,
            looping: Bool,
            repeats: Int,
            device: String?
        ) throws {
            file = try AVAudioFile(forReading: url)
            let sampleRate = file.processingFormat.sampleRate
            let fileSeconds = sampleRate > 0 ? Double(file.length) / sampleRate : 0
            fileDuration = fileSeconds
            startSeconds = start
            startFrame = AVAudioFramePosition((max(0, start) * sampleRate).rounded())
            let endSeconds = min(end ?? fileSeconds, fileSeconds)
            let endFrame = AVAudioFramePosition((max(0, endSeconds) * sampleRate).rounded())
            framesPerPass = AVAudioFrameCount(max(0, endFrame - startFrame))
            self.looping = looping
            self.repeats = max(0, repeats)
            guard framesPerPass > 0 else { throw OutputError.invalidRange }

            engine.attach(node)
            engine.attach(timePitch)
            engine.attach(mixer)
            engine.connect(node, to: timePitch, format: file.processingFormat)
            engine.connect(timePitch, to: mixer, format: file.processingFormat)
            engine.connect(mixer, to: engine.mainMixerNode, format: file.processingFormat)
            timePitch.pitch = 0
            timePitch.rate = Float(min(max(rate, 0.25), 4.0))

            if let device {
                guard let deviceID = ShowOutput.audioDeviceID(for: device) else {
                    throw OutputError.device
                }
                if let unit = engine.outputNode.audioUnit {
                    var id = deviceID
                    AudioUnitSetProperty(
                        unit,
                        kAudioOutputUnitProperty_CurrentDevice,
                        kAudioUnitScope_Global,
                        0,
                        &id,
                        UInt32(MemoryLayout<AudioDeviceID>.size)
                    )
                }
            }
            engine.prepare()
            installMeter()
            do {
                try engine.start()
            } catch {
                throw OutputError.device
            }
        }

        /// Installs a peak tap after the per-voice mixer (so volume and pan are included).
        /// This is the real signal sent to the output, with no synthesized values.
        private func installMeter() {
            let format = file.processingFormat
            let channels = min(Int(format.channelCount), 2)
            guard channels > 0, !meterInstalled else { return }
            mixer.installTap(onBus: 0, bufferSize: 1024, format: nil) { [weak self] buffer, _ in
                guard let self, let data = buffer.floatChannelData else { return }
                let available = min(channels, Int(buffer.format.channelCount))
                guard available > 0 else { return }
                var peaks = [Float](repeating: 0, count: available)
                let frames = Int(buffer.frameLength)
                for channel in 0..<available {
                    let samples = data[channel]
                    var peak: Float = 0
                    for frame in 0..<frames {
                        peak = max(peak, abs(samples[frame]))
                    }
                    peaks[channel] = peak
                }
                self.meterLock.lock()
                if self.meterPeaks.count != peaks.count {
                    self.meterPeaks = peaks
                } else {
                    for index in peaks.indices {
                        self.meterPeaks[index] = max(self.meterPeaks[index], peaks[index])
                    }
                }
                self.meterLock.unlock()
            }
            meterInstalled = true
        }

        private func removeMeter() {
            guard meterInstalled else { return }
            mixer.removeTap(onBus: 0)
            meterInstalled = false
        }

        /// Returns the peaks since the previous call and resets the accumulator.
        func takeMeter() -> [Float] {
            meterLock.lock()
            let peaks = meterPeaks
            meterPeaks = Array(repeating: 0, count: peaks.count)
            meterLock.unlock()
            return peaks
        }

        var volume: Float {
            get { mixer.volume }
            set { mixer.volume = newValue }
        }

        var pan: Float {
            get { mixer.pan }
            set { mixer.pan = newValue }
        }

        var hasEnded: Bool { finished }

        var position: Double {
            guard let nodeTime = node.lastRenderTime,
                  let playerTime = node.playerTime(forNodeTime: nodeTime) else {
                return startSeconds
            }
            let elapsed = Double(playerTime.sampleTime) / file.processingFormat.sampleRate
            return startSeconds + max(0, elapsed)
        }

        func start() -> Bool {
            guard !started else {
                node.play()
                return true
            }
            started = true
            schedule()
            node.play()
            return true
        }

        func pause() { node.pause() }

        func resume() -> Bool {
            node.play()
            return true
        }

        func stop() {
            finished = true
            removeMeter()
            node.stop()
            engine.stop()
        }

        func devamp() {
            looping = false
            repeats = 0
        }

        /// Restarts the current pass (used only if the tick loop asks to loop a pitch voice).
        func restart() {
            guard !finished else { return }
            node.stop()
            schedule()
            node.play()
        }

        private func schedule() {
            node.scheduleSegment(
                file,
                startingFrame: startFrame,
                frameCount: framesPerPass,
                at: nil,
                completionCallbackType: .dataPlayedBack
            ) { [weak self] _ in
                DispatchQueue.main.async { self?.segmentPlayed() }
            }
        }

        private func segmentPlayed() {
            guard !finished else { return }
            if looping {
                schedule()
                if !node.isPlaying { node.play() }
                return
            }
            if repeats > 0 {
                repeats -= 1
                schedule()
                if !node.isPlaying { node.play() }
                return
            }
            finished = true
        }
    }

    /// Reads the sample window at the playing file's current position for the AVAudioPlayer
    /// path, which does not expose a signal tap. Levels are the real decoded samples scaled by
    /// the player's volume, not simulated animation.
    private final class FileMeter {
        private let file: AVAudioFile
        private let format: AVAudioFormat
        private let buffer: AVAudioPCMBuffer

        init(url: URL) throws {
            file = try AVAudioFile(forReading: url)
            format = file.processingFormat
            guard let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 2048) else {
                throw OutputError.playback
            }
            self.buffer = buffer
        }

        func levels(at seconds: Double) -> [Float] {
            let sampleRate = format.sampleRate
            guard sampleRate > 0 else { return [] }
            let position = AVAudioFramePosition(max(0, seconds) * sampleRate)
            guard position >= 0, position < file.length else { return [] }
            let count = AVAudioFrameCount(min(2048, file.length - position))
            guard count > 0 else { return [] }
            file.framePosition = position
            buffer.frameLength = 0
            do {
                try file.read(into: buffer, frameCount: count)
            } catch {
                return []
            }
            guard let data = buffer.floatChannelData else { return [] }
            let channels = min(Int(buffer.format.channelCount), 2)
            guard channels > 0 else { return [] }
            var peaks = [Float](repeating: 0, count: channels)
            for channel in 0..<channels {
                let samples = data[channel]
                var peak: Float = 0
                for frame in 0..<Int(buffer.frameLength) {
                    peak = max(peak, abs(samples[frame]))
                }
                peaks[channel] = peak
            }
            return peaks
        }
    }

    private enum Player {
        case system(AVAudioPlayer)
        case pitch(PitchVoice)

        var volume: Float {
            switch self {
            case .system(let player): return player.volume
            case .pitch(let voice): return voice.volume
            }
        }

        func setVolume(_ value: Float) {
            switch self {
            case .system(let player): player.volume = value
            case .pitch(let voice): voice.volume = value
            }
        }

        func setPan(_ value: Float) {
            switch self {
            case .system(let player): player.pan = value
            case .pitch(let voice): voice.pan = value
            }
        }

        func play() -> Bool {
            switch self {
            case .system(let player): return player.play()
            case .pitch(let voice): return voice.start()
            }
        }

        func pause() {
            switch self {
            case .system(let player): player.pause()
            case .pitch(let voice): voice.pause()
            }
        }

        func resume() -> Bool {
            switch self {
            case .system(let player): return player.play()
            case .pitch(let voice): return voice.resume()
            }
        }

        func stop() {
            switch self {
            case .system(let player): player.stop()
            case .pitch(let voice): voice.stop()
            }
        }

        var hasEnded: Bool {
            switch self {
            case .system(let player): return !player.isPlaying
            case .pitch(let voice): return voice.hasEnded
            }
        }

        var position: Double {
            switch self {
            case .system(let player): return player.currentTime
            case .pitch(let voice): return voice.position
            }
        }

        func restart(from start: Double) -> Bool {
            switch self {
            case .system(let player):
                player.currentTime = start
                return player.play()
            case .pitch(let voice):
                voice.restart()
                return true
            }
        }

        func devamp() {
            switch self {
            case .system(let player): player.numberOfLoops = 0
            case .pitch(let voice): voice.devamp()
            }
        }
    }

    private struct IntegratedFade {
        let curve: CurveDto
        let locked: Bool
        let points: [FadeCurvePointDto]
    }

    private struct Voice {
        let player: Player
        let token: UInt64
        let start: Double
        let end: Double
        let fileDuration: Double
        var levelGain: Float
        let trimGain: Float
        let integratedFade: IntegratedFade?
        var repeats: Int
        var paused = false
    }

    private struct Fade {
        let id: String
        let from: Float
        let to: Float
        let duration: Double
        let curve: CurveDto
        let spec: FadeCurveSpecDto?
        let stop: Bool
        var elapsed = 0.0
        var ownerPaused = false

        var gain: Float {
            let t = duration > 0 ? min(1, elapsed / duration) : 1
            if let spec {
                return FadeCurveMath.interpolateGain(from: from, to: to, spec: spec, t: t)
            }
            let position: Double
            switch curve {
            case .linear: position = t
            case .equalPower: position = from > to ? 1 - cos(t * .pi / 2) : sin(t * .pi / 2)
            case .logarithmic: position = (exp(4 * t) - 1) / (exp(4) - 1)
            case .sCurve: position = 0.5 - 0.5 * cos(t * .pi)
            }
            return from + (to - from) * Float(position)
        }
    }

    private var voices: [String: Voice] = [:]
    private var loaded: [String: AVAudioPlayer] = [:]
    /// Decoded-sample meters for `AVAudioPlayer` voices (engine taps are used for pitch voices).
    private var meterFiles: [String: FileMeter] = [:]
    /// Fades are keyed by the *target cue* so target pauses can freeze their fade while the
    /// owning Fade cue keeps independent pause state.
    private var fades: [String: Fade] = [:]
    private var timer: Timer?
    private var lastTick = 0.0
    private var lastMeterReport = 0.0
    private var client = MIDIClientRef()
    private var port = MIDIPortRef()
    private var reportedDevices = false

    nonisolated func enqueue(event: OutputEvent) {
        DispatchQueue.main.async { [weak self] in self?.handle(event) }
    }

    /// Reports the currently attached audio devices and MIDI destinations to the core so
    /// broken/warning checks can flag offline outputs. Safe to call repeatedly.
    func reportDevices() {
        guard let core = workspace?.core else { return }
        core.reportOutputDevices(
            audioDeviceUids: Array(Self.audioDevices().keys),
            midiDestinations: Array(Self.destinations().keys)
        )
        reportedDevices = true
    }

    private func report(_ id: String, _ message: String, code: String) {
        let number = workspace?.snapshot.cues.first { $0.id == id }?.number ?? "?"
        workspace?.setOutputError("Cue \(number): \(message)", code: code)
    }

    private func handle(_ event: OutputEvent) {
        if !reportedDevices { reportDevices() }
        switch event {
        case let .devamp(id):
            voices[id]?.player.devamp()
            voices[id]?.repeats = 0
        case let .audio(id, token, path, start, end, rate, looping, level, trimDb, integratedFade, integratedFadeCurve, integratedFadeLocked, integratedFadePoints, loadOnly, device, pan, repeats, preservePitch, _):
            do {
                guard !path.isEmpty else { throw OutputError.missingFile }
                let url = URL(fileURLWithPath: path)
                let baseLevel = Self.gain(level)
                let trimGain: Float = trimDb <= -60 ? 0 : pow(10, min(12, trimDb) / 20)
                let env: IntegratedFade? = integratedFade
                    ? IntegratedFade(curve: integratedFadeCurve, locked: integratedFadeLocked, points: integratedFadePoints)
                    : nil
                let initialEnv = Float(env.map { FadeCurveMath.evaluateIntegratedFade(points: $0.points, curve: $0.curve, t: 0) } ?? 1.0)
                let limit: Double
                if preservePitch && !loadOnly {
                    do {
                        let pitch = try PitchVoice(
                            url: url,
                            start: start,
                            end: end,
                            rate: rate,
                            looping: looping,
                            repeats: Int(repeats),
                            device: device
                        )
                        pitch.volume = min(1, baseLevel * trimGain * initialEnv)
                        pitch.pan = pan
                        guard pitch.start() else { throw OutputError.playback }
                        voices[id] = Voice(
                            player: .pitch(pitch),
                            token: token,
                            start: start,
                            end: .infinity,
                            fileDuration: min(end ?? pitch.fileDuration, pitch.fileDuration),
                            levelGain: baseLevel,
                            trimGain: trimGain,
                            integratedFade: env,
                            repeats: 0
                        )
                        startClock()
                        return
                    } catch let error as OutputError {
                        if case .device = error { throw error }
                        // Preserve pitch is not usable here: report it and keep playing rather
                        // than silently ignoring the setting.
                        report(
                            id,
                            "Preserve Pitch is unavailable (\(error.localizedDescription)); playing with rate-based pitch.",
                            code: ErrorCode.audioOutputFailed
                        )
                    }
                }

                let cached = loaded.removeValue(forKey: id)
                let player: AVAudioPlayer
                if let cached, cached.url == url, cached.currentDevice == device || device == nil && cached.currentDevice == nil { player = cached }
                else { player = try AVAudioPlayer(contentsOf: url) }
                limit = min(end ?? player.duration, player.duration)
                guard start >= 0, start < limit, (0.5...2).contains(rate) else {
                    throw OutputError.invalidRange
                }
                if let device {
                    let devices = Self.audioDevices()
                    let uid = devices[device] != nil ? device : devices.first { $0.value == device }?.key
                    guard let uid else { throw OutputError.device }
                    player.currentDevice = uid
                }
                player.pan = pan
                player.enableRate = true
                player.rate = Float(rate)
                player.currentTime = start
                player.volume = min(1, baseLevel * trimGain * initialEnv)
                let nativeLoop = start == 0 && end == nil
                let count = looping ? -1 : Int(repeats)
                player.numberOfLoops = nativeLoop ? count : 0
                guard player.prepareToPlay() else { throw OutputError.playback }
                if loadOnly {
                    loaded[id] = player
                    return
                }
                guard player.play() else { throw OutputError.playback }
                voices[id] = Voice(
                    player: .system(player),
                    token: token,
                    start: start,
                    end: nativeLoop ? .infinity : limit,
                    fileDuration: player.duration,
                    levelGain: baseLevel,
                    trimGain: trimGain,
                    integratedFade: env,
                    repeats: nativeLoop ? 0 : count
                )
                meterFiles[id] = try? FileMeter(url: url)
                startClock()
            } catch {
                let code: String
                if let outputError = error as? OutputError, case .device = outputError {
                    code = ErrorCode.audioDeviceLost
                } else {
                    code = ErrorCode.audioOutputFailed
                }
                report(id, error.localizedDescription, code: code)
                if !loadOnly { workspace?.core.audioFinished(id: id, token: token) }
            }
        case let .fade(id, target, db, duration, curve, relative, stop, fromDb, spec):
            guard let voice = voices[target] else { return }
            // Fade cues act on `levelGain` only so Trim remains immutable across fades.
            let from = fromDb.map(Self.gain) ?? voice.levelGain
            if fromDb != nil {
                voices[target]?.levelGain = from
                voice.player.setVolume(min(1, from * voice.trimGain))
            }
            let to = relative
                ? (db <= -60 ? 0 : min(1, from * pow(10, db / 20)))
                : Self.gain(db)
            fades[target] = Fade(
                id: id,
                from: from,
                to: to,
                duration: duration,
                curve: curve,
                spec: spec,
                stop: stop
            )
        case let .pause(id, paused):
            if let voice = voices[id] {
                voices[id]?.paused = paused
                if paused { voice.player.pause() }
                else if !voice.player.resume() {
                    finish(id)
                    report(id, "Couldn’t resume audio", code: ErrorCode.audioOutputFailed)
                }
            }
            // Target pauses freeze the voice (and its fades) in tick. Only the owning Fade cue
            // toggles ownerPaused, so pausing one does not overwrite the other's state.
            for key in fades.keys where fades[key]?.id == id {
                fades[key]?.ownerPaused = paused
            }
        case let .stop(id):
            voices.removeValue(forKey: id)?.player.stop()
            loaded.removeValue(forKey: id)?.stop()
            meterFiles[id] = nil
            fades = fades.filter { $0.key != id && $0.value.id != id }
        case let .panic(duration):
            _ = duration
            fades.removeAll()
            for voice in voices.values { voice.player.setVolume(0) }
        case .stopAll:
            for voice in voices.values { voice.player.stop() }
            voices.removeAll()
            loaded.removeAll()
            meterFiles.removeAll()
            fades.removeAll()
            workspace?.core.reportOutputLevels(levels: [])
        case let .osc(id, host, port, packet):
            let localPort = UInt16(workspace?.snapshot.oscListenPort ?? 53001)
            guard !(workspace?.oscEnabled == true && port == localPort && ["localhost", "127.0.0.1", "::1"].contains(host.lowercased())),
                  !host.isEmpty, port != 0, let destination = NWEndpoint.Port(rawValue: port),
                  packet.first == 47 else {
                report(id, "Check the OSC address, host and port", code: ErrorCode.audioOutputFailed)
                return
            }
            let connection = NWConnection(host: NWEndpoint.Host(host), port: destination, using: .udp)
            connection.start(queue: .main)
            connection.send(content: packet, completion: .contentProcessed { [weak self] error in
                if let error {
                    Task { @MainActor in
                        self?.report(
                            id,
                            error.localizedDescription,
                            code: ErrorCode.audioOutputFailed
                        )
                    }
                }
                connection.cancel()
            })
            DispatchQueue.main.asyncAfter(deadline: .now() + 3) { connection.cancel() }
        case let .midi(id, destination, packet):
            guard let destination, destination != "fineQ Input", let endpoint = Self.destinations()[destination] else {
                report(
                    id,
                    "Choose an available MIDI destination in Settings",
                    code: ErrorCode.audioOutputFailed
                )
                return
            }
            if client == 0 { MIDIClientCreateWithBlock("fineQ" as CFString, &client, nil) }
            if port == 0 { MIDIOutputPortCreate(client, "fineQ Out" as CFString, &port) }
            guard port != 0, (1...256).contains(packet.count) else {
                report(id, "Invalid MIDI packet or unavailable port", code: ErrorCode.audioOutputFailed)
                return
            }
            var list = MIDIPacketList()
            let status = withUnsafeMutablePointer(to: &list) { pointer in
                let first = MIDIPacketListInit(pointer)
                return packet.withUnsafeBytes { bytes -> OSStatus in
                    guard let base = bytes.bindMemory(to: UInt8.self).baseAddress else { return OSStatus(paramErr) }
                    _ = MIDIPacketListAdd(pointer, MemoryLayout<MIDIPacketList>.size, first, 0, bytes.count, base)
                    return MIDISend(port, endpoint, pointer)
                }
            }
            if status != noErr {
                report(id, "Couldn’t send MIDI message", code: ErrorCode.audioOutputFailed)
            }
        }
    }

    private func rel_from_known(_ value: Float?) -> Bool { value != nil }

    nonisolated static func audioDevices() -> [String: String] {
        var result: [String: String] = [:]
        for device in audioDeviceList() {
            result[device.uid] = device.name
        }
        return result
    }

    /// `(uid, display name, AudioDeviceID)` for every device with output streams.
    nonisolated static func audioDeviceList() -> [(uid: String, name: String, id: AudioDeviceID)] {
        var property = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDevices,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        var size: UInt32 = 0
        let system = AudioObjectID(kAudioObjectSystemObject)
        guard AudioObjectGetPropertyDataSize(system, &property, 0, nil, &size) == noErr else { return [] }
        var devices = [AudioDeviceID](repeating: 0, count: Int(size) / MemoryLayout<AudioDeviceID>.size)
        guard AudioObjectGetPropertyData(system, &property, 0, nil, &size, &devices) == noErr else { return [] }
        var result: [(uid: String, name: String, id: AudioDeviceID)] = []
        for device in devices {
            property.mScope = kAudioDevicePropertyScopeOutput
            property.mSelector = kAudioDevicePropertyStreams
            guard AudioObjectGetPropertyDataSize(device, &property, 0, nil, &size) == noErr, size > 0 else { continue }
            func string(_ selector: AudioObjectPropertySelector) -> String? {
                property.mScope = kAudioObjectPropertyScopeGlobal
                property.mSelector = selector
                var ref: Unmanaged<CFString>?
                var bytes = UInt32(MemoryLayout.size(ofValue: ref))
                guard AudioObjectGetPropertyData(device, &property, 0, nil, &bytes, &ref) == noErr else { return nil }
                return ref?.takeRetainedValue() as String?
            }
            if let uid = string(kAudioDevicePropertyDeviceUID), let name = string(kAudioObjectPropertyName) {
                result.append((uid: uid, name: name, id: device))
            }
        }
        return result
    }

    /// Resolves a device UID or display name (as stored by patches) to an `AudioDeviceID`.
    nonisolated static func audioDeviceID(for device: String) -> AudioDeviceID? {
        audioDeviceList().first { $0.uid == device || $0.name == device }?.id
    }

    nonisolated static func destinations() -> [String: MIDIEndpointRef] {
        var result: [String: MIDIEndpointRef] = [:]
        for i in 0..<MIDIGetNumberOfDestinations() {
            let endpoint = MIDIGetDestination(i)
            var name: Unmanaged<CFString>?
            if MIDIObjectGetStringProperty(endpoint, kMIDIPropertyDisplayName, &name) == noErr, let name {
                result[name.takeRetainedValue() as String] = endpoint
            }
        }
        return result
    }

    nonisolated private static func gain(_ db: Float) -> Float {
        db <= -60 ? 0 : min(1, pow(10, db / 20))
    }

    private func startClock() {
        guard timer == nil else { return }
        lastTick = ProcessInfo.processInfo.systemUptime
        let clock = Timer(timeInterval: 0.01, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        timer = clock
        RunLoop.main.add(clock, forMode: .common)
    }

    private func finish(_ id: String) {
        guard let voice = voices.removeValue(forKey: id) else { return }
        voice.player.stop()
        meterFiles[id] = nil
        fades.removeValue(forKey: id)
        workspace?.core.audioFinished(id: id, token: voice.token)
    }

    private func tick() {
        let now = ProcessInfo.processInfo.systemUptime
        let delta = now - lastTick
        lastTick = now
        for (id, voice) in voices {
            let player = voice.player
            var levelGain = voice.levelGain
            var fadeAdvanced = false
            // A target pause freezes the voice and its fades without overwriting a paused Fade
            // cue's owner state, so a fade-stop cannot cut off a paused cue or resume early.
            if var fade = fades[id], !fade.ownerPaused, !voice.paused {
                fadeAdvanced = true
                fade.elapsed += delta
                levelGain = fade.gain
                voices[id]?.levelGain = levelGain
                if fade.elapsed >= fade.duration {
                    fades[id] = nil
                    if fade.stop {
                        if !voice.paused { finish(id) }
                        continue
                    }
                } else {
                    fades[id] = fade
                }
            }
            var envGain: Float = 1.0
            if let env = voice.integratedFade {
                let endBound = voice.end.isFinite ? voice.end : voice.fileDuration
                let origin = env.locked ? voice.start : 0.0
                let span = max(0.001, endBound - origin)
                let t = min(1, max(0, (player.position - origin) / span))
                envGain = Float(FadeCurveMath.evaluateIntegratedFade(points: env.points, curve: env.curve, t: t))
            }
            if fadeAdvanced || fades[id] != nil || voice.integratedFade != nil {
                player.setVolume(min(1, levelGain * voice.trimGain * envGain))
            }
            // Trimmed regions end before the file does; AVAudioPlayer reports `isPlaying`
            // until the whole file stops, so compare the playhead with the trim point too.
            let reachedEnd = player.hasEnded
                || (voice.end.isFinite && player.position >= voice.end)
            if !voice.paused && reachedEnd {
                if voice.repeats != 0 {
                    if voice.repeats > 0 { voices[id]?.repeats -= 1 }
                    if !player.restart(from: voice.start) {
                        finish(id)
                        report(id, "Couldn’t loop audio", code: ErrorCode.audioOutputFailed)
                    }
                } else {
                    finish(id)
                }
            }
        }
        if now - lastMeterReport >= 0.05 {
            lastMeterReport = now
            reportMeters()
        }
        if voices.isEmpty {
            meterFiles.removeAll()
            workspace?.core.reportOutputLevels(levels: [])
            timer?.invalidate()
            timer = nil
        }
    }

    /// Aggregates the real peak levels of every active voice and publishes them to the core.
    private func reportMeters() {
        var levels: [Float] = []
        for (id, voice) in voices {
            let peaks: [Float]
            switch voice.player {
            case .pitch(let pitch):
                peaks = pitch.takeMeter()
            case .system(let player):
                peaks = (voice.paused ? [] : meterFiles[id]?.levels(at: player.currentTime) ?? [])
                    .map { $0 * player.volume }
            }
            for (index, peak) in peaks.enumerated() {
                while levels.count <= index { levels.append(0) }
                levels[index] = max(levels[index], peak)
            }
        }
        workspace?.core.reportOutputLevels(levels: levels)
    }
}

private enum OutputError: LocalizedError {
    case missingFile, invalidRange, playback, device
    var errorDescription: String? {
        switch self {
        case .missingFile: "Choose an audio file"
        case .invalidRange: "Check start, end and playback rate"
        case .playback: "Couldn’t start audio output"
        case .device: "Audio output is offline. Choose a device in I/O."
        }
    }
}
