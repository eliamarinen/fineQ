import AVFoundation
import AppKit
import SwiftUI

/// Compact waveform preview for a local audio file with draggable start and end
/// trim handles. Decoding happens off the main actor; the view shows the file's
/// duration, format, sample rate and channel count.
struct AudioWaveform: View {
    struct PreviewData: Equatable, Sendable {
        var samples: [Float]
        var duration: Double
        var sampleRate: Double
        var channels: Int
        var formatName: String
    }

    private enum LoadError: LocalizedError {
        case notLocal
        case unreadable
        case empty

        var errorDescription: String? {
            switch self {
            case .notLocal: "Only local audio files can be previewed."
            case .unreadable: "The audio file can’t be read."
            case .empty: "The audio file is empty."
            }
        }
    }

    let url: URL?
    @Binding var start: Double
    @Binding var end: Double
    var integratedFade: Bool = false
    var integratedFadeCurve: CurveDto = .linear
    var integratedFadeLocked: Bool = false
    var integratedFadePoints: Binding<[FadeCurvePointDto]> = .constant([])
    var selectedEnvelopeIndex: Binding<Int?> = .constant(nil)
    var height: CGFloat = 72
    var showsHeader: Bool = true

    @State private var preview: PreviewData?
    @State private var loadError: String?
    @State private var isLoading = false
    @State private var draggingEnvelopeIndex: Int?

    private nonisolated static let bucketCount = 512
    private nonisolated static let windowFrames: AVAudioFrameCount = 4096

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            if showsHeader { header }
            waveform
        }
        .task(id: url) { await load() }
    }

    // MARK: - Header

    private var header: some View {
        HStack(spacing: 8) {
            if isLoading {
                ProgressView()
                    .controlSize(.small)
            }
            if let data = preview {
                Text(Self.time(data.duration))
                    .monospacedDigit()
                Text(Self.describe(data))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            } else if loadError != nil {
                Text("Unavailable")
                    .foregroundStyle(.secondary)
            } else if url == nil {
                Text("No audio file")
                    .foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            if let data = preview, data.duration > 0 {
                Text("\(Self.time(displayStart(data.duration))) – \(Self.time(displayEnd(data.duration)))")
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
            }
        }
        .font(.caption)
    }

    // MARK: - Waveform and handles

    private var waveform: some View {
        GeometryReader { geometry in
            ZStack(alignment: .topLeading) {
                RoundedRectangle(cornerRadius: 5)
                    .fill(Color(nsColor: .textBackgroundColor))

                if let data = preview, data.duration > 0 {
                    let duration = data.duration
                    let width = geometry.size.width
                    let startX = x(for: displayStart(duration), duration: duration, width: width)
                    let endX = x(for: displayEnd(duration), duration: duration, width: width)

                    bars(data)

                    Rectangle()
                        .fill(Color.black.opacity(0.22))
                        .frame(width: max(0, startX), height: geometry.size.height)

                    Rectangle()
                        .fill(Color.black.opacity(0.22))
                        .frame(width: max(0, width - endX), height: geometry.size.height)
                        .offset(x: endX)

                    if integratedFade {
                        envelopeOverlay(size: geometry.size, duration: duration)
                    }

                    handle(isStart: true, x: startX, size: geometry.size, duration: duration)
                    handle(isStart: false, x: endX, size: geometry.size, duration: duration)
                } else {
                    placeholder
                }
            }
            .clipShape(RoundedRectangle(cornerRadius: 5))
            .overlay {
                RoundedRectangle(cornerRadius: 5)
                    .strokeBorder(.quaternary)
            }
            .coordinateSpace(name: "waveform")
        }
        .frame(height: height)
    }

    private func bars(_ data: PreviewData) -> some View {
        Canvas { context, size in
            guard !data.samples.isEmpty else { return }
            let mid = size.height / 2
            let slot = size.width / CGFloat(data.samples.count)
            let barWidth = max(0.75, slot * 0.65)
            let color = Color.accentColor.opacity(0.85)
            for (index, sample) in data.samples.enumerated() {
                let amplitude = CGFloat(max(0, min(1, sample))) * (size.height / 2 - 1)
                let half = max(0.5, amplitude)
                let frame = CGRect(
                    x: (CGFloat(index) + 0.5) * slot - barWidth / 2,
                    y: mid - half,
                    width: barWidth,
                    height: max(1, amplitude * 2)
                )
                context.fill(Path(frame), with: .color(color))
            }
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private var placeholder: some View {
        HStack(spacing: 6) {
            if isLoading {
                ProgressView()
                    .controlSize(.small)
            }
            Text(placeholderMessage)
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var placeholderMessage: String {
        if let message = loadError { return message }
        if isLoading { return "Reading waveform…" }
        if url == nil { return "Choose an audio file to see its waveform." }
        return "No waveform available."
    }

    private static let envelopeYellow = Color(red: 0.96, green: 0.87, blue: 0.16)

    private func envelopeOverlay(size: CGSize, duration: Double) -> some View {
        let origin = integratedFadeLocked ? displayStart(duration) : 0
        let limit = integratedFadeLocked ? displayEnd(duration) : duration
        let span = max(0.001, limit - origin)
        let originX = x(for: origin, duration: duration, width: size.width)
        let limitX = x(for: limit, duration: duration, width: size.width)
        let envWidth = max(1, limitX - originX)
        let padY: CGFloat = 6
        let innerH = max(1, size.height - padY * 2)
        let points = integratedFadePoints.wrappedValue

        return ZStack(alignment: .topLeading) {
            Canvas { context, _ in
                var path = Path()
                let samples = 80
                for i in 0...samples {
                    let t = Double(i) / Double(samples)
                    let y = FadeCurveMath.evaluateIntegratedFade(points: points, curve: integratedFadeCurve, t: t)
                    let pt = CGPoint(x: originX + CGFloat(t) * envWidth, y: padY + CGFloat(1 - y) * innerH)
                    if i == 0 { path.move(to: pt) } else { path.addLine(to: pt) }
                }
                context.stroke(path, with: .color(Self.envelopeYellow), style: StrokeStyle(lineWidth: 2, lineCap: .round, lineJoin: .round))

                // Draw endpoint circles matching QLab's yellow envelope handles.
                for ex in [originX, limitX] {
                    let rect = CGRect(x: ex - 4, y: padY - 4, width: 8, height: 8)
                    context.stroke(Path(ellipseIn: rect), with: .color(Self.envelopeYellow), lineWidth: 1.5)
                }

                for (idx, pt) in points.enumerated() {
                    let cx = originX + CGFloat(FadeCurveMath.clamp01(pt.x)) * envWidth
                    let cy = padY + CGFloat(1 - FadeCurveMath.clamp01(pt.y)) * innerH
                    let rect = CGRect(x: cx - 4.5, y: cy - 4.5, width: 9, height: 9)
                    let circle = Path(ellipseIn: rect)
                    if idx == selectedEnvelopeIndex.wrappedValue {
                        context.fill(circle, with: .color(Self.envelopeYellow))
                    } else {
                        context.fill(circle, with: .color(Color.black.opacity(0.65)))
                        context.stroke(circle, with: .color(Self.envelopeYellow), lineWidth: 1.5)
                    }
                }
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0, coordinateSpace: .named("waveform"))
                    .onChanged { value in
                        let nx = FadeCurveMath.clamp01(Double((value.location.x - originX) / envWidth))
                        let ny = FadeCurveMath.clamp01(Double(1 - (value.location.y - padY) / innerH))
                        var current = integratedFadePoints.wrappedValue
                        if let dragIdx = draggingEnvelopeIndex, current.indices.contains(dragIdx) {
                            current[dragIdx] = FadeCurvePointDto(x: nx, y: ny)
                            integratedFadePoints.wrappedValue = current
                            return
                        }
                        if let existing = current.enumerated().first(where: { (_, pt) in
                            let cx = originX + CGFloat(pt.x) * envWidth
                            let cy = padY + CGFloat(1 - pt.y) * innerH
                            return hypot(cx - value.startLocation.x, cy - value.startLocation.y) <= 12
                        })?.offset {
                            draggingEnvelopeIndex = existing
                            selectedEnvelopeIndex.wrappedValue = existing
                            current[existing] = FadeCurvePointDto(x: nx, y: ny)
                            integratedFadePoints.wrappedValue = current
                        } else {
                            let insertIdx = current.firstIndex(where: { $0.x > nx }) ?? current.count
                            current.insert(FadeCurvePointDto(x: nx, y: ny), at: insertIdx)
                            draggingEnvelopeIndex = insertIdx
                            selectedEnvelopeIndex.wrappedValue = insertIdx
                            integratedFadePoints.wrappedValue = current
                        }
                    }
                    .onEnded { _ in draggingEnvelopeIndex = nil }
            )
            .contextMenu {
                if let idx = selectedEnvelopeIndex.wrappedValue, points.indices.contains(idx) {
                    Button("Delete Selected Envelope Point") {
                        var current = integratedFadePoints.wrappedValue
                        current.remove(at: idx)
                        selectedEnvelopeIndex.wrappedValue = nil
                        integratedFadePoints.wrappedValue = current
                    }
                }
                Button("Reset Envelope") {
                    selectedEnvelopeIndex.wrappedValue = nil
                    integratedFadePoints.wrappedValue = []
                }
            }
            .onDeleteCommand {
                guard let idx = selectedEnvelopeIndex.wrappedValue else { return }
                var current = integratedFadePoints.wrappedValue
                guard current.indices.contains(idx) else { return }
                current.remove(at: idx)
                selectedEnvelopeIndex.wrappedValue = nil
                integratedFadePoints.wrappedValue = current
            }
            .help("Integrated fade envelope (\(String(format: "%.1f", span)) s): click to add a point, drag to shape, or press Delete to remove.")
        }
    }

    private func handle(isStart: Bool, x: CGFloat, size: CGSize, duration: Double) -> some View {
        VStack(spacing: 0) {
            RoundedRectangle(cornerRadius: 2)
                .fill(Color.accentColor)
                .frame(width: 8, height: 11)
            Rectangle()
                .fill(Color.accentColor)
                .frame(width: 2)
                .frame(maxHeight: .infinity)
        }
        .frame(width: 18, height: max(0, size.height))
        .contentShape(Rectangle())
        .offset(x: x - 9)
        .gesture(
            DragGesture(minimumDistance: 0, coordinateSpace: .named("waveform"))
                .onChanged { value in
                    guard duration > 0 else { return }
                    let fraction = Double(value.location.x / max(1, size.width))
                    let seconds = min(max(0, fraction * duration), duration)
                    if isStart {
                        let upper = max(0, min(displayEnd(duration), duration) - 0.001)
                        let newStart = min(seconds, upper)
                        if abs(newStart - start) > 0.0005 { start = newStart }
                    } else {
                        let lower = min(duration, max(0, displayStart(duration)) + 0.001)
                        let newEnd = max(seconds, lower)
                        if abs(newEnd - end) > 0.0005 { end = newEnd }
                    }
                }
        )
        .accessibilityLabel(isStart ? "Start time" : "End time")
        .accessibilityValue(Self.time(isStart ? displayStart(duration) : displayEnd(duration)))
        .accessibilityAdjustableAction { direction in
            adjust(isStart: isStart, direction: direction, duration: duration)
        }
        .help(isStart ? "Drag to set the start time" : "Drag to set the end time")
    }

    private func adjust(isStart: Bool, direction: AccessibilityAdjustmentDirection, duration: Double) {
        let step = 0.1
        switch direction {
        case .increment:
            if isStart {
                start = min(max(0, displayEnd(duration) - 0.001), displayStart(duration) + step)
            } else {
                end = min(duration, displayEnd(duration) + step)
            }
        case .decrement:
            if isStart {
                start = max(0, displayStart(duration) - step)
            } else {
                end = max(displayStart(duration) + 0.001, displayEnd(duration) - step)
            }
        @unknown default:
            break
        }
    }

    private func displayStart(_ duration: Double) -> Double {
        min(max(0, start), duration)
    }

    private func displayEnd(_ duration: Double) -> Double {
        let lower = displayStart(duration)
        guard end > 0, end > start else { return duration }
        return min(max(end, lower), duration)
    }

    private func x(for seconds: Double, duration: Double, width: CGFloat) -> CGFloat {
        guard duration > 0 else { return 0 }
        return CGFloat(min(max(seconds / duration, 0), 1)) * width
    }

    // MARK: - Loading

    private func load() async {
        preview = nil
        loadError = nil
        guard let url = url else {
            isLoading = false
            return
        }
        guard url.isFileURL else {
            isLoading = false
            loadError = LoadError.notLocal.localizedDescription
            return
        }
        isLoading = true
        do {
            let data = try await Self.readPreview(url: url)
            guard !Task.isCancelled else { return }
            preview = data
            loadError = nil
            isLoading = false
        } catch {
            guard !Task.isCancelled else { return }
            loadError = error.localizedDescription
            isLoading = false
        }
    }

    private static func readPreview(url: URL) async throws -> PreviewData {
        try await Task.detached(priority: .utility) {
            try decode(url: url)
        }.value
    }

    private nonisolated static func decode(url: URL) throws -> PreviewData {
        let file = try AVAudioFile(forReading: url)
        let format = file.processingFormat
        let sampleRate = format.sampleRate
        let channels = Int(format.channelCount)
        guard sampleRate > 0, channels > 0 else { throw LoadError.unreadable }

        let totalFrames = file.length
        guard totalFrames > 0 else { throw LoadError.empty }
        guard let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: windowFrames) else {
            throw LoadError.unreadable
        }

        var peaks = [Float](repeating: 0, count: bucketCount)
        for bucket in 0..<bucketCount {
            let position = AVAudioFramePosition(
                Double(totalFrames) * Double(bucket) / Double(bucketCount)
            )
            file.framePosition = min(position, totalFrames - 1)
            let remaining = totalFrames - file.framePosition
            guard remaining > 0 else { break }
            let request = AVAudioFrameCount(min(AVAudioFramePosition(windowFrames), remaining))
            try file.read(into: buffer, frameCount: request)

            let frames = Int(buffer.frameLength)
            guard frames > 0, let data = buffer.floatChannelData else { continue }
            let channelCount = Int(buffer.format.channelCount)
            var peak: Float = 0
            for frame in 0..<frames {
                for channel in 0..<channelCount {
                    peak = max(peak, abs(data[channel][frame]))
                }
            }
            peaks[bucket] = peak
        }

        let maximum = peaks.max() ?? 0
        let samples = maximum > 0
            ? peaks.map { min(1, ($0 / maximum).squareRoot()) }
            : peaks
        let formatName = url.pathExtension.isEmpty ? "Audio" : url.pathExtension.uppercased()

        return PreviewData(
            samples: samples,
            duration: Double(totalFrames) / sampleRate,
            sampleRate: sampleRate,
            channels: channels,
            formatName: formatName
        )
    }

    // MARK: - Formatting

    private static func describe(_ data: PreviewData) -> String {
        let rate = (data.sampleRate / 1000).formatted(.number.precision(.fractionLength(0...1)))
        let channelLabel: String
        switch data.channels {
        case 1: channelLabel = "Mono"
        case 2: channelLabel = "Stereo"
        default: channelLabel = "\(data.channels) ch"
        }
        return "\(data.formatName) · \(rate) kHz · \(channelLabel)"
    }

    private static func time(_ seconds: Double) -> String {
        guard seconds.isFinite else { return "-" }
        let milliseconds = Int((max(0, seconds) * 1000).rounded())
        let minutes = milliseconds / 60_000
        let remainder = Double(milliseconds % 60_000) / 1000
        return String(format: "%d:%06.3f", minutes, remainder)
    }
}
