import Foundation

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
