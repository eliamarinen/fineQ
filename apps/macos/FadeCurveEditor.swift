import AppKit
import SwiftUI

enum FadeCurveMath {
    static func clamp01(_ value: Double) -> Double {
        min(1, max(0, value))
    }

    static func deCasteljau(_ points: [CGPoint], u: Double) -> CGPoint {
        var work = points
        let n = work.count
        guard n > 0 else { return .zero }
        for level in 1..<n {
            for i in 0..<(n - level) {
                let a = work[i]
                let b = work[i + 1]
                work[i] = CGPoint(x: a.x + (b.x - a.x) * u, y: a.y + (b.y - a.y) * u)
            }
        }
        return work[0]
    }

    static func controlPolygon(
        start: CGPoint,
        interior: [FadeCurvePointDto],
        end: CGPoint
    ) -> [CGPoint] {
        [start] + interior.map { CGPoint(x: clamp01($0.x), y: clamp01($0.y)) } + [end]
    }

    static func evaluateBezierAtTime(
        start: CGPoint,
        interior: [FadeCurvePointDto],
        end: CGPoint,
        t: Double
    ) -> Double {
        let t = clamp01(t)
        guard !interior.isEmpty else {
            return start.y + (end.y - start.y) * t
        }
        let polygon = controlPolygon(start: start, interior: interior, end: end)
        var lo = 0.0
        var hi = 1.0
        for _ in 0..<20 {
            let mid = 0.5 * (lo + hi)
            if deCasteljau(polygon, u: mid).x < t {
                lo = mid
            } else {
                hi = mid
            }
        }
        return clamp01(deCasteljau(polygon, u: 0.5 * (lo + hi)).y)
    }

    static func evaluateUp(
        shape: FadeCurveShapeDto,
        intensity: Double,
        customUp: [FadeCurvePointDto],
        t: Double
    ) -> Double {
        let t = clamp01(t)
        switch shape {
        case .linear:
            return t
        case .sCurve:
            return 0.5 - 0.5 * cos(t * .pi)
        case .parametric:
            let clamped = min(20, max(-20, intensity.isFinite ? intensity : 1))
            if clamped > 0 { return 1 - pow(1 - t, 1 + clamped) }
            if clamped < 0 { return pow(t, 1 - clamped) }
            return t
        case .custom:
            return evaluateBezierAtTime(
                start: CGPoint(x: 0, y: 0),
                interior: customUp,
                end: CGPoint(x: 1, y: 1),
                t: t
            )
        }
    }

    static func evaluateDown(
        shape: FadeCurveShapeDto,
        intensity: Double,
        mirror: Bool,
        customUp: [FadeCurvePointDto],
        customDown: [FadeCurvePointDto],
        t: Double
    ) -> Double {
        let t = clamp01(t)
        if case .custom = shape, !mirror {
            return evaluateBezierAtTime(
                start: CGPoint(x: 0, y: 1),
                interior: customDown,
                end: CGPoint(x: 1, y: 0),
                t: t
            )
        }
        // QLab mirrors Fade Down horizontally relative to Fade Up (`down(t) = up(1 - t)`).
        return evaluateUp(shape: shape, intensity: intensity, customUp: customUp, t: 1 - t)
    }

    static func mirrored(_ points: [FadeCurvePointDto]) -> [FadeCurvePointDto] {
        points.map { FadeCurvePointDto(x: clamp01(1 - $0.x), y: clamp01($0.y)) }.reversed()
    }

    /// Evaluates an Audio cue's integrated fade envelope with implicit `(0, 1)` and `(1, 1)` endpoints.
    static func evaluateIntegratedFade(
        points: [FadeCurvePointDto],
        curve: CurveDto,
        t: Double
    ) -> Double {
        let t = clamp01(t)
        let sorted = points
            .map { (x: clamp01($0.x), y: clamp01($0.y)) }
            .sorted { $0.x < $1.x }
        guard !sorted.isEmpty else { return 1.0 }
        let nodes = [(x: 0.0, y: 1.0)] + sorted + [(x: 1.0, y: 1.0)]
        for i in 0..<(nodes.count - 1) {
            let a = nodes[i]
            let b = nodes[i + 1]
            if t <= b.x {
                let span = b.x - a.x
                guard span > 1e-9 else { return b.y }
                let local = clamp01((t - a.x) / span)
                let eased: Double
                switch curve {
                case .linear: eased = local
                case .equalPower: eased = sin(local * .pi / 2)
                case .logarithmic: eased = (exp(4 * local) - 1) / (exp(4) - 1)
                case .sCurve: eased = 0.5 - 0.5 * cos(local * .pi)
                }
                return clamp01(a.y + (b.y - a.y) * eased)
            }
        }
        return 1.0
    }

    static func interpolateGain(from: Float, to: Float, spec: FadeCurveSpecDto, t: Double) -> Float {
        let t = clamp01(t)
        let fromG = max(0.0, Double(from))
        let toG = max(0.0, Double(to))
        let goingDown = toG < fromG
        let y = goingDown
            ? evaluateDown(
                shape: spec.shape,
                intensity: spec.intensity,
                mirror: spec.mirrorCurves,
                customUp: spec.customUpPoints,
                customDown: spec.customDownPoints,
                t: t
            )
            : evaluateUp(
                shape: spec.shape,
                intensity: spec.intensity,
                customUp: spec.customUpPoints,
                t: t
            )
        let a = goingDown ? toG : fromG
        let b = goingDown ? fromG : toG
        switch spec.domain {
        case .linear:
            return Float(a + (b - a) * y)
        case .slider:
            let sa = cbrt(a)
            let sb = cbrt(b)
            let s = sa + (sb - sa) * y
            return Float(s * s * s)
        case .decibel:
            let floorDb = -60.0
            let toDb: (Double) -> Double = { g in
                g <= 0.001 ? floorDb : max(floorDb, 20 * log10(g))
            }
            let da = toDb(a)
            let db = toDb(b)
            let d = da + (db - da) * y
            return d <= floorDb ? 0 : Float(pow(10, d / 20))
        }
    }
}

extension FadeCurveShapeDto {
    var title: String {
        switch self {
        case .sCurve: "S-Curve"
        case .custom: "Custom Curve"
        case .parametric: "Parametric Curve"
        case .linear: "Linear Curve"
        }
    }
}

extension FadeAudioDomainDto {
    var title: String {
        switch self {
        case .slider: "Slider"
        case .decibel: "Decibel"
        case .linear: "Linear"
        }
    }
}

@MainActor
struct FadeCurveEditor: View {
    @ObservedObject var workspace: ShowWorkspace
    let cue: CueDto
    let previewAction: () -> Void
    let previewLabel: String
    let previewActive: Bool
    let previewDisabled: Bool
    let update: ((inout CueDto) -> Void) -> Void

    @State private var selectedSide: GraphSide?
    @State private var selectedPointIndex: Int?
    @State private var intensityDraft: String?
    @FocusState private var intensityFocused: Bool

    private enum GraphSide { case up, down }

    private var mirrorLocked: Bool {
        cue.fadeCurveShape != .custom || cue.fadeMirrorCurves
    }

    var body: some View {
        HStack(alignment: .top, spacing: 14) {
            sidebar.frame(width: 176)
            Divider()
            HStack(spacing: 8) {
                FadeCurveGraph(
                    title: "Fade In",
                    isDown: false,
                    duration: cue.durationSecs,
                    shape: cue.fadeCurveShape,
                    intensity: cue.fadeIntensity,
                    mirror: cue.fadeMirrorCurves,
                    upPoints: cue.fadeCustomUpPoints,
                    downPoints: cue.fadeCustomDownPoints,
                    selectedIndex: selectedSide == .up ? selectedPointIndex : nil,
                    onSelect: { idx in
                        selectedSide = idx == nil ? nil : .up
                        selectedPointIndex = idx
                    },
                    onUpdatePoints: { points in
                        update { c in
                            c.fadeCustomUpPoints = points
                            if c.fadeMirrorCurves {
                                c.fadeCustomDownPoints = FadeCurveMath.mirrored(points)
                            }
                        }
                    }
                )

                VStack(spacing: 8) {
                    Spacer()
                    Button {
                        guard cue.fadeCurveShape == .custom else { return }
                        update { c in
                            c.fadeMirrorCurves.toggle()
                            if c.fadeMirrorCurves {
                                c.fadeCustomDownPoints = FadeCurveMath.mirrored(c.fadeCustomUpPoints)
                                if selectedSide == .down {
                                    selectedSide = nil
                                    selectedPointIndex = nil
                                }
                            }
                        }
                    } label: {
                        Image(systemName: mirrorLocked ? "lock.fill" : "lock.open.fill")
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(cue.fadeCurveShape == .custom ? .primary : .secondary)
                            .frame(width: 22, height: 22)
                            .background(Circle().fill(Color.primary.opacity(0.10)))
                    }
                    .buttonStyle(.plain)
                    .disabled(cue.fadeCurveShape != .custom)
                    .help(
                        cue.fadeCurveShape != .custom
                            ? "Fade curve mirroring is automatically enabled for this fade shape."
                            : (cue.fadeMirrorCurves ? "Disable fade curve mirroring." : "Enable fade curve mirroring.")
                    )
                    .accessibilityLabel("Mirror fade curves")
                    Spacer()
                    Image(systemName: "questionmark")
                        .font(.system(size: 10, weight: .bold))
                        .foregroundStyle(.secondary)
                        .frame(width: 18, height: 18)
                        .background(Circle().fill(Color.primary.opacity(0.10)))
                        .help("In Custom Curve mode, click anywhere on a graph to add a Bézier control point, drag to shape, or press Delete to remove the selected point.")
                        .accessibilityLabel("Curve editor help")
                }
                .frame(width: 22)

                FadeCurveGraph(
                    title: "Fade Out",
                    isDown: true,
                    duration: cue.durationSecs,
                    shape: cue.fadeCurveShape,
                    intensity: cue.fadeIntensity,
                    mirror: cue.fadeMirrorCurves,
                    upPoints: cue.fadeCustomUpPoints,
                    downPoints: cue.fadeCustomDownPoints,
                    selectedIndex: selectedSide == .down ? selectedPointIndex : nil,
                    onSelect: { idx in
                        selectedSide = idx == nil ? nil : .down
                        selectedPointIndex = idx
                    },
                    onUpdatePoints: { points in
                        update { c in
                            if c.fadeMirrorCurves {
                                let mirroredUp = FadeCurveMath.mirrored(points)
                                c.fadeCustomUpPoints = mirroredUp
                                c.fadeCustomDownPoints = points
                            } else {
                                c.fadeCustomDownPoints = points
                            }
                        }
                    }
                )
            }
            .frame(maxWidth: .infinity, minHeight: 196, maxHeight: 260)
        }
        .onChange(of: cue.id) { _ in
            selectedSide = nil
            selectedPointIndex = nil
            intensityDraft = nil
        }
        .onChange(of: cue.fadeCurveShape) { shape in
            if shape != .custom {
                selectedSide = nil
                selectedPointIndex = nil
            }
        }
        .onDeleteCommand {
            deleteSelectedPoint()
        }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 10) {
            Picker("Curve shape", selection: Binding(
                get: { cue.fadeCurveShape },
                set: { newShape in
                    update { c in
                        c.fadeCurveShape = newShape
                        if newShape != .custom {
                            c.fadeMirrorCurves = true
                        }
                        c.curve = legacyCurve(for: newShape)
                    }
                }
            )) {
                ForEach([FadeCurveShapeDto.sCurve, .custom, .parametric, .linear], id: \.self) { shape in
                    Text(shape.title).tag(shape)
                }
            }
            .labelsHidden()
            .frame(maxWidth: .infinity)
            .accessibilityLabel("Fade curve type")

            HStack(spacing: 6) {
                Text("Audio Domain:")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .frame(width: 82, alignment: .trailing)
                Picker("Audio Domain", selection: Binding(
                    get: { cue.fadeAudioDomain },
                    set: { domain in update { $0.fadeAudioDomain = domain } }
                )) {
                    ForEach([FadeAudioDomainDto.slider, .decibel, .linear], id: \.self) { domain in
                        Text(domain.title).tag(domain)
                    }
                }
                .labelsHidden()
                .frame(maxWidth: .infinity)
                .help("The domain over which audio volume levels fade.")
            }

            HStack(spacing: 6) {
                Text("Duration:")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .frame(width: 82, alignment: .trailing)
                TimeField(label: "Duration", seconds: Binding(
                    get: { cue.durationSecs },
                    set: { secs in update { $0.durationSecs = max(0, secs) } }
                ))
                .multilineTextAlignment(.center)
                .monospacedDigit()
            }

            if cue.fadeCurveShape == .parametric {
                HStack(spacing: 6) {
                    Text("Intensity:")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .frame(width: 82, alignment: .trailing)
                    TextField("Intensity", text: Binding(
                        get: { intensityDraft ?? String(format: "%.3f", cue.fadeIntensity) },
                        set: { text in
                            intensityDraft = text
                            let normalized = text.replacingOccurrences(of: ",", with: ".")
                            if let val = Double(normalized), val.isFinite {
                                update { $0.fadeIntensity = min(20, max(-20, val)) }
                            }
                        }
                    ))
                    .focused($intensityFocused)
                    .multilineTextAlignment(.center)
                    .monospacedDigit()
                    .onSubmit { intensityDraft = nil }
                    .onChange(of: intensityFocused) { focused in
                        if !focused { intensityDraft = nil }
                    }
                    .help("Controls parametric curve steepness (0 = linear, 1.0 = default).")
                }
            }

            if cue.fadeCurveShape == .custom {
                HStack(spacing: 6) {
                    Button("Delete Point") { deleteSelectedPoint() }
                        .disabled(selectedPointIndex == nil)
                    Button("Reset") {
                        update { c in
                            c.fadeCustomUpPoints = []
                            c.fadeCustomDownPoints = []
                        }
                        selectedSide = nil
                        selectedPointIndex = nil
                    }
                    .disabled(cue.fadeCustomUpPoints.isEmpty && cue.fadeCustomDownPoints.isEmpty)
                }
                .font(.caption)
            }

            Spacer(minLength: 16)

            Toggle("Stop target when done", isOn: Binding(
                get: { cue.stopTargetWhenDone },
                set: { val in update { $0.stopTargetWhenDone = val } }
            ))

            Button(action: previewAction) {
                Label(previewLabel, systemImage: previewActive ? "stop.fill" : "play.fill")
                    .frame(maxWidth: .infinity)
            }
            .disabled(previewDisabled)
            .help("Uses live outputs, skipping pre-wait and continuation")
        }
    }

    private func deleteSelectedPoint() {
        guard cue.fadeCurveShape == .custom,
              let side = selectedSide,
              let idx = selectedPointIndex else { return }
        update { c in
            if side == .up {
                guard c.fadeCustomUpPoints.indices.contains(idx) else { return }
                c.fadeCustomUpPoints.remove(at: idx)
                if c.fadeMirrorCurves {
                    c.fadeCustomDownPoints = FadeCurveMath.mirrored(c.fadeCustomUpPoints)
                }
            } else {
                guard c.fadeCustomDownPoints.indices.contains(idx) else { return }
                c.fadeCustomDownPoints.remove(at: idx)
                if c.fadeMirrorCurves {
                    c.fadeCustomUpPoints = FadeCurveMath.mirrored(c.fadeCustomDownPoints)
                }
            }
        }
        selectedSide = nil
        selectedPointIndex = nil
    }

    private func legacyCurve(for shape: FadeCurveShapeDto) -> CurveDto {
        switch shape {
        case .sCurve, .custom: .sCurve
        case .parametric: .equalPower
        case .linear: .linear
        }
    }
}

private struct FadeCurveGraph: View {
    let title: String
    let isDown: Bool
    let duration: Double
    let shape: FadeCurveShapeDto
    let intensity: Double
    let mirror: Bool
    let upPoints: [FadeCurvePointDto]
    let downPoints: [FadeCurvePointDto]
    let selectedIndex: Int?
    let onSelect: (Int?) -> Void
    let onUpdatePoints: ([FadeCurvePointDto]) -> Void

    @State private var activeDragIndex: Int?

    private static let curveYellow = Color(red: 0.96, green: 0.87, blue: 0.16)
    private static let polygonStroke = Color(red: 0.56, green: 0.62, blue: 0.92).opacity(0.85)
    private static let gridBackground = Color(white: 0.10)
    private static let gridLine = Color.white.opacity(0.08)

    private var editablePoints: [FadeCurvePointDto] {
        if isDown {
            return mirror ? FadeCurveMath.mirrored(upPoints) : downPoints
        }
        return upPoints
    }

    private var startPoint: CGPoint { CGPoint(x: 0, y: isDown ? 1 : 0) }
    private var endPoint: CGPoint { CGPoint(x: 1, y: isDown ? 0 : 1) }

    var body: some View {
        GeometryReader { geo in
            let w = max(1, geo.size.width)
            let h = max(1, geo.size.height)
            let padX: CGFloat = 4
            let padTop: CGFloat = 6
            let padBottom: CGFloat = 6
            let innerW = max(1, w - padX * 2)
            let innerH = max(1, h - padTop - padBottom)
            let toScreen: (CGPoint) -> CGPoint = { pt in
                CGPoint(x: padX + pt.x * innerW, y: padTop + (1 - pt.y) * innerH)
            }
            let toNorm: (CGPoint) -> FadeCurvePointDto = { pt in
                FadeCurvePointDto(
                    x: FadeCurveMath.clamp01(Double((pt.x - padX) / innerW)),
                    y: FadeCurveMath.clamp01(Double(1 - (pt.y - padTop) / innerH))
                )
            }

            ZStack(alignment: .topLeading) {
                RoundedRectangle(cornerRadius: 4)
                    .fill(Self.gridBackground)
                    .overlay(RoundedRectangle(cornerRadius: 4).strokeBorder(Color.white.opacity(0.12), lineWidth: 1))

                // 10% vertical and 25% horizontal grid lines matching QLab.
                Canvas { context, _ in
                    var grid = Path()
                    for step in 1..<10 {
                        let x = padX + innerW * CGFloat(step) / 10
                        grid.move(to: CGPoint(x: x, y: padTop))
                        grid.addLine(to: CGPoint(x: x, y: padTop + innerH))
                    }
                    for row in 1..<4 {
                        let y = padTop + innerH * CGFloat(row) / 4
                        grid.move(to: CGPoint(x: padX, y: y))
                        grid.addLine(to: CGPoint(x: padX + innerW, y: y))
                    }
                    context.stroke(grid, with: .color(Self.gridLine), lineWidth: 1)

                    if shape == .custom {
                        let polygon = FadeCurveMath.controlPolygon(
                            start: startPoint,
                            interior: editablePoints,
                            end: endPoint
                        )
                        var polyPath = Path()
                        for (idx, pt) in polygon.enumerated() {
                            let sp = toScreen(pt)
                            if idx == 0 { polyPath.move(to: sp) } else { polyPath.addLine(to: sp) }
                        }
                        context.stroke(
                            polyPath,
                            with: .color(Self.polygonStroke),
                            style: StrokeStyle(lineWidth: 1, dash: [3, 3])
                        )
                    }

                    var curvePath = Path()
                    let samples = 72
                    if shape == .custom, !editablePoints.isEmpty {
                        // Draw true parametric Bézier polyline so steep bends match QLab exactly.
                        let polygon = FadeCurveMath.controlPolygon(
                            start: startPoint,
                            interior: editablePoints,
                            end: endPoint
                        )
                        for i in 0...samples {
                            let u = Double(i) / Double(samples)
                            let sp = toScreen(FadeCurveMath.deCasteljau(polygon, u: u))
                            if i == 0 { curvePath.move(to: sp) } else { curvePath.addLine(to: sp) }
                        }
                    } else {
                        for i in 0...samples {
                            let t = Double(i) / Double(samples)
                            let y = isDown
                                ? FadeCurveMath.evaluateDown(
                                    shape: shape,
                                    intensity: intensity,
                                    mirror: mirror,
                                    customUp: upPoints,
                                    customDown: downPoints,
                                    t: t
                                )
                                : FadeCurveMath.evaluateUp(
                                    shape: shape,
                                    intensity: intensity,
                                    customUp: upPoints,
                                    t: t
                                )
                            let sp = toScreen(CGPoint(x: t, y: y))
                            if i == 0 { curvePath.move(to: sp) } else { curvePath.addLine(to: sp) }
                        }
                    }
                    context.stroke(
                        curvePath,
                        with: .color(Self.curveYellow),
                        style: StrokeStyle(lineWidth: 2, lineCap: .round, lineJoin: .round)
                    )

                    if shape == .custom {
                        for (idx, pt) in editablePoints.enumerated() {
                            let center = toScreen(CGPoint(x: pt.x, y: pt.y))
                            let radius: CGFloat = 4.5
                            let rect = CGRect(x: center.x - radius, y: center.y - radius, width: radius * 2, height: radius * 2)
                            let circle = Path(ellipseIn: rect)
                            if idx == selectedIndex {
                                context.fill(circle, with: .color(Self.curveYellow))
                            } else {
                                context.fill(circle, with: .color(Self.gridBackground))
                                context.stroke(circle, with: .color(Self.curveYellow), lineWidth: 1.5)
                            }
                        }
                    }
                }

                // 10% subdivision time labels along the top edge.
                ForEach(0..<10, id: \.self) { step in
                    let secs = max(0, duration) * Double(step) / 10.0
                    Text(String(format: "%.1f", secs))
                        .font(.system(size: 9).monospacedDigit())
                        .foregroundStyle(Color.white.opacity(0.65))
                        .position(x: padX + innerW * CGFloat(step) / 10 + 11, y: 11)
                        .allowsHitTesting(false)
                }

                if shape == .custom, let idx = selectedIndex, editablePoints.indices.contains(idx) {
                    let pt = editablePoints[idx]
                    let time = max(0, duration) * pt.x
                    let mins = Int(time) / 60
                    let secs = time.truncatingRemainder(dividingBy: 60)
                    Text(String(format: "%.1f%% @ %02d:%04.1f", pt.y * 100, mins, secs))
                        .font(.system(size: 10, weight: .semibold).monospacedDigit())
                        .foregroundStyle(Self.curveYellow)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(RoundedRectangle(cornerRadius: 4).fill(Color.black.opacity(0.75)))
                        .position(x: w / 2, y: h - 18)
                        .allowsHitTesting(false)
                }
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        guard shape == .custom else { return }
                        let norm = toNorm(value.location)
                        var current = editablePoints
                        if let dragIdx = activeDragIndex, current.indices.contains(dragIdx) {
                            current[dragIdx] = norm
                            onUpdatePoints(current)
                            return
                        }
                        let hitRadius: CGFloat = 12
                        if let existing = current.enumerated().first(where: { (_, pt) in
                            let sp = toScreen(CGPoint(x: pt.x, y: pt.y))
                            return hypot(sp.x - value.startLocation.x, sp.y - value.startLocation.y) <= hitRadius
                        })?.offset {
                            activeDragIndex = existing
                            onSelect(existing)
                            current[existing] = norm
                            onUpdatePoints(current)
                        } else {
                            // Insert at natural time order so new clicks anywhere refine the control polygon.
                            let insertIdx = current.firstIndex(where: { $0.x > norm.x }) ?? current.count
                            current.insert(norm, at: insertIdx)
                            activeDragIndex = insertIdx
                            onSelect(insertIdx)
                            onUpdatePoints(current)
                        }
                    }
                    .onEnded { _ in
                        activeDragIndex = nil
                    }
            )
            .contextMenu {
                if shape == .custom {
                    if let idx = selectedIndex, editablePoints.indices.contains(idx) {
                        Button("Delete Selected Point") {
                            var current = editablePoints
                            current.remove(at: idx)
                            onSelect(nil)
                            onUpdatePoints(current)
                        }
                    }
                    Button("Reset Curve") {
                        onSelect(nil)
                        onUpdatePoints([])
                    }
                }
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel("\(title) curve graph")
            .accessibilityValue(shape.title)
        }
    }
}

@MainActor
struct FadeLevelsEditor: View {
    @ObservedObject var workspace: ShowWorkspace
    let cue: CueDto
    let previewAction: () -> Void
    let previewLabel: String
    let previewActive: Bool
    let previewDisabled: Bool
    let update: ((inout CueDto) -> Void) -> Void

    @State private var dbDraft: String?
    @FocusState private var dbFocused: Bool

    private static let activeYellow = Color(red: 0.62, green: 0.60, blue: 0.25)

    private var ceiling: Float { cue.relative ? 60 : 0 }

    private var formattedDb: String {
        if !cue.fadeLevelEnabled { return "" }
        if cue.fadeToDb <= -60 { return "-INF" }
        if cue.relative && cue.fadeToDb > 0 { return String(format: "+%.1f", cue.fadeToDb) }
        return String(format: "%.1f", cue.fadeToDb)
    }

    var body: some View {
        HStack(alignment: .top, spacing: 18) {
            sidebar.frame(width: 176)
            Divider()
            HStack(alignment: .top, spacing: 28) {
                VStack(spacing: 8) {
                    qlabFader
                        .frame(width: 34, height: 156)
                    TextField("", text: Binding(
                        get: { dbDraft ?? formattedDb },
                        set: { text in
                            dbDraft = text
                            let trimmed = text.trimmingCharacters(in: .whitespaces).uppercased()
                            if trimmed.isEmpty {
                                update { $0.fadeLevelEnabled = false }
                                return
                            }
                            if trimmed == "-INF" || trimmed == "INF" {
                                update {
                                    $0.fadeLevelEnabled = true
                                    $0.fadeToDb = -60
                                }
                                return
                            }
                            let cleaned = trimmed.replacingOccurrences(of: "DB", with: "")
                                .replacingOccurrences(of: ",", with: ".")
                                .trimmingCharacters(in: .whitespaces)
                            if let value = Float(cleaned), value.isFinite {
                                update {
                                    $0.fadeLevelEnabled = true
                                    $0.fadeToDb = min(ceiling, max(-60, value))
                                }
                            }
                        }
                    ))
                    .textFieldStyle(.plain)
                    .font(.system(size: 11, weight: .semibold).monospacedDigit())
                    .multilineTextAlignment(.center)
                    .foregroundStyle(cue.fadeLevelEnabled ? Color.white : Color.secondary)
                    .frame(width: 56, height: 22)
                    .background(
                        RoundedRectangle(cornerRadius: 4)
                            .fill(cue.fadeLevelEnabled ? Self.activeYellow : Color(white: 0.14))
                    )
                    .overlay(
                        RoundedRectangle(cornerRadius: 4)
                            .strokeBorder(Color.white.opacity(0.14), lineWidth: 1)
                    )
                    .focused($dbFocused)
                    .onSubmit { dbDraft = nil }
                    .onChange(of: dbFocused) { focused in
                        if !focused { dbDraft = nil }
                    }
                    .onTapGesture {
                        if !cue.fadeLevelEnabled {
                            update {
                                $0.fadeLevelEnabled = true
                                $0.fadeToDb = 0
                            }
                        }
                    }
                    .accessibilityLabel("Target main level")
                    .accessibilityValue(cue.fadeLevelEnabled ? formattedDb : "Inactive")

                    Text("main")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                VStack(alignment: .leading, spacing: 6) {
                    Text(cue.relative ? "Relative mode" : "Absolute mode")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondary)
                    Text(cue.relative
                         ? "Offsets the target's gain when the fade starts (-INF to +60 dB). Output gain is capped at 0 dB."
                         : "Fades the target's main level to the exact dB shown (-INF to 0 dB).")
                        .font(.caption)
                        .foregroundStyle(.tertiary)
                    Text(cue.fadeLevelEnabled
                         ? "Main level is active (yellow). Click Clear Level to leave it untouched."
                         : "Main level is inactive. Drag the fader or click the pill to enable fading.")
                        .font(.caption)
                        .foregroundStyle(.tertiary)
                }
                .padding(.top, 12)
                .frame(maxWidth: 260, alignment: .leading)
                Spacer()
            }
            .padding(.top, 4)
        }
        .onChange(of: cue.id) { _ in dbDraft = nil }
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 8) {
            Button("Set Levels from Target") {
                guard let targetID = workspace.snapshot.targetOverrides[cue.id] ?? cue.targetCueId,
                      let audio = workspace.firstAudioDescendant(of: targetID) else { return }
                update {
                    $0.fadeLevelEnabled = true
                    $0.fadeToDb = min(ceiling, max(-60, audio.masterDb))
                }
            }
            .frame(maxWidth: .infinity)
            .disabled((workspace.snapshot.targetOverrides[cue.id] ?? cue.targetCueId) == nil)

            Button("Set All Silent Levels") {
                update {
                    $0.fadeLevelEnabled = true
                    $0.fadeToDb = -60
                }
            }
            .frame(maxWidth: .infinity)

            Button("Clear Level") {
                update { $0.fadeLevelEnabled = false }
            }
            .frame(maxWidth: .infinity)
            .disabled(!cue.fadeLevelEnabled)

            Spacer(minLength: 16)

            Toggle("Stop target when done", isOn: Binding(
                get: { cue.stopTargetWhenDone },
                set: { val in update { $0.stopTargetWhenDone = val } }
            ))

            Picker("Fading mode", selection: Binding(
                get: { cue.relative },
                set: { isRelative in
                    update { c in
                        c.relative = isRelative
                        if !isRelative && c.fadeToDb > 0 {
                            c.fadeToDb = 0
                        }
                    }
                }
            )) {
                Text("Absolute").tag(false)
                Text("Relative").tag(true)
            }
            .labelsHidden()
            .frame(maxWidth: .infinity)
            .accessibilityLabel("Fading mode")

            Button(action: previewAction) {
                Label(previewLabel, systemImage: previewActive ? "stop.fill" : "play.fill")
                    .frame(maxWidth: .infinity)
            }
            .disabled(previewDisabled)
            .help("Uses live outputs, skipping pre-wait and continuation")
        }
    }

    private var qlabFader: some View {
        GeometryReader { geo in
            let w = geo.size.width
            let h = max(1, geo.size.height)
            let range = Double(ceiling - (-60))
            let norm: Double = cue.fadeLevelEnabled
                ? min(1, max(0, Double(cue.fadeToDb - (-60)) / range))
                : (cue.relative ? 0.5 : 0)
            let thumbY = (1 - norm) * (h - 14) + 7

            ZStack {
                if cue.relative {
                    // QLab's bipolar hourglass track marks 0 dB offset at center.
                    Path { path in
                        let cx = w / 2
                        let halfTop: CGFloat = 5.5
                        let halfMid: CGFloat = 1.8
                        path.move(to: CGPoint(x: cx - halfTop, y: 4))
                        path.addLine(to: CGPoint(x: cx + halfTop, y: 4))
                        path.addLine(to: CGPoint(x: cx + halfMid, y: h / 2))
                        path.addLine(to: CGPoint(x: cx + halfTop, y: h - 4))
                        path.addLine(to: CGPoint(x: cx - halfTop, y: h - 4))
                        path.addLine(to: CGPoint(x: cx - halfMid, y: h / 2))
                        path.closeSubpath()
                    }
                    .fill(Color.white.opacity(0.24))
                } else {
                    Capsule()
                        .fill(Color.white.opacity(0.24))
                        .frame(width: 9, height: h - 8)
                }

                Capsule()
                    .fill(cue.fadeLevelEnabled ? Color(red: 0.96, green: 0.87, blue: 0.16) : Color.white.opacity(0.75))
                    .frame(width: 18, height: 6)
                    .position(x: w / 2, y: thumbY)
            }
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        let frac = min(1, max(0, 1 - Double((value.location.y - 7) / max(1, h - 14))))
                        let db = Float(-60 + frac * range)
                        update {
                            $0.fadeLevelEnabled = true
                            $0.fadeToDb = min(ceiling, max(-60, db))
                        }
                    }
            )
        }
    }
}
