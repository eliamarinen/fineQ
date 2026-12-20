#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Platform;

/// <summary>
/// QLab-matched fade shaping math shared by the WinUI curve editor and NAudio output path.
/// Mirrors <c>crates/fineq-model/src/cue.rs</c> and <c>apps/macos/FadeCurveEditor.swift</c>.
/// </summary>
internal static class FadeCurveMath
{
    internal static double Clamp01(double value) =>
        value < 0 ? 0 : value > 1 ? 1 : value;

    internal static (double X, double Y) DeCasteljau(IReadOnlyList<(double X, double Y)> points, double u)
    {
        var count = points.Count;
        if (count == 0)
        {
            return (0, 0);
        }

        var work = new (double X, double Y)[count];
        for (var i = 0; i < count; i++)
        {
            work[i] = points[i];
        }

        for (var level = 1; level < count; level++)
        {
            for (var i = 0; i < count - level; i++)
            {
                var a = work[i];
                var b = work[i + 1];
                work[i] = (a.X + (b.X - a.X) * u, a.Y + (b.Y - a.Y) * u);
            }
        }

        return work[0];
    }

    internal static List<(double X, double Y)> ControlPolygon(
        (double X, double Y) start,
        IReadOnlyList<FadeCurvePointDto> interior,
        (double X, double Y) end)
    {
        var polygon = new List<(double X, double Y)>(interior.Count + 2) { start };
        foreach (var point in interior)
        {
            polygon.Add((Clamp01(point.X), Clamp01(point.Y)));
        }
        polygon.Add(end);
        return polygon;
    }

    internal static double EvaluateBezierAtTime(
        (double X, double Y) start,
        IReadOnlyList<FadeCurvePointDto> interior,
        (double X, double Y) end,
        double t)
    {
        t = Clamp01(t);
        if (interior.Count == 0)
        {
            return start.Y + (end.Y - start.Y) * t;
        }

        var polygon = ControlPolygon(start, interior, end);
        var lo = 0.0;
        var hi = 1.0;
        for (var i = 0; i < 20; i++)
        {
            var mid = 0.5 * (lo + hi);
            if (DeCasteljau(polygon, mid).X < t)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Clamp01(DeCasteljau(polygon, 0.5 * (lo + hi)).Y);
    }

    internal static double EvaluateUp(
        FadeCurveShapeDto shape,
        double intensity,
        IReadOnlyList<FadeCurvePointDto> customUp,
        double t)
    {
        t = Clamp01(t);
        return shape switch
        {
            FadeCurveShapeDto.Linear => t,
            FadeCurveShapeDto.SCurve => 0.5 - 0.5 * Math.Cos(t * Math.PI),
            FadeCurveShapeDto.Parametric => EvaluateParametric(intensity, t),
            FadeCurveShapeDto.Custom => EvaluateBezierAtTime((0, 0), customUp, (1, 1), t),
            _ => t,
        };
    }

    internal static double EvaluateDown(
        FadeCurveShapeDto shape,
        double intensity,
        bool mirror,
        IReadOnlyList<FadeCurvePointDto> customUp,
        IReadOnlyList<FadeCurvePointDto> customDown,
        double t)
    {
        t = Clamp01(t);
        if (shape == FadeCurveShapeDto.Custom && !mirror)
        {
            return EvaluateBezierAtTime((0, 1), customDown, (1, 0), t);
        }

        // QLab mirrors Fade Down horizontally relative to Fade Up (`down(t) = up(1 - t)`).
        return EvaluateUp(shape, intensity, customUp, 1.0 - t);
    }

    internal static FadeCurvePointDto[] Mirrored(IReadOnlyList<FadeCurvePointDto> points) =>
        points
            .Select(p => new FadeCurvePointDto(Clamp01(1.0 - p.X), Clamp01(p.Y)))
            .Reverse()
            .ToArray();

    /// <summary>Evaluates an Audio cue's integrated fade envelope with implicit (0, 1) and (1, 1) endpoints.</summary>
    internal static double EvaluateIntegratedFade(
        IReadOnlyList<FadeCurvePointDto> points,
        CurveDto curve,
        double t)
    {
        t = Clamp01(t);
        if (points.Count == 0)
        {
            return 1.0;
        }

        var sorted = points
            .Select(p => (X: Clamp01(p.X), Y: Clamp01(p.Y)))
            .OrderBy(p => p.X)
            .ToList();
        var nodes = new List<(double X, double Y)>(sorted.Count + 2) { (0.0, 1.0) };
        nodes.AddRange(sorted);
        nodes.Add((1.0, 1.0));

        for (var i = 0; i < nodes.Count - 1; i++)
        {
            var a = nodes[i];
            var b = nodes[i + 1];
            if (t <= b.X)
            {
                var span = b.X - a.X;
                if (span <= 1e-9)
                {
                    return b.Y;
                }

                var local = Clamp01((t - a.X) / span);
                var eased = curve switch
                {
                    CurveDto.Linear => local,
                    CurveDto.EqualPower => Math.Sin(local * Math.PI / 2.0),
                    CurveDto.Logarithmic => (Math.Exp(4.0 * local) - 1.0) / (Math.Exp(4.0) - 1.0),
                    CurveDto.SCurve => 0.5 - 0.5 * Math.Cos(local * Math.PI),
                    _ => local,
                };
                return Clamp01(a.Y + (b.Y - a.Y) * eased);
            }
        }

        return 1.0;
    }

    internal static float InterpolateGain(float from, float to, FadeCurveSpecDto spec, double t)
    {
        t = Clamp01(t);
        var fromG = Math.Max(0.0, from);
        var toG = Math.Max(0.0, to);
        var goingDown = toG < fromG;
        var y = goingDown
            ? EvaluateDown(spec.Shape, spec.Intensity, spec.MirrorCurves, spec.CustomUpPoints, spec.CustomDownPoints, t)
            : EvaluateUp(spec.Shape, spec.Intensity, spec.CustomUpPoints, t);
        var a = goingDown ? toG : fromG;
        var b = goingDown ? fromG : toG;

        switch (spec.Domain)
        {
            case FadeAudioDomainDto.Linear:
                return (float)(a + (b - a) * y);

            case FadeAudioDomainDto.Slider:
            {
                var sa = Math.Cbrt(a);
                var sb = Math.Cbrt(b);
                var s = sa + (sb - sa) * y;
                return (float)(s * s * s);
            }

            case FadeAudioDomainDto.Decibel:
            {
                const double floorDb = -60.0;
                static double ToDb(double gain) =>
                    gain <= 0.001 ? floorDb : Math.Max(floorDb, 20.0 * Math.Log10(gain));
                var da = ToDb(a);
                var db = ToDb(b);
                var d = da + (db - da) * y;
                return d <= floorDb ? 0f : (float)Math.Pow(10.0, d / 20.0);
            }

            default:
                return (float)(a + (b - a) * y);
        }
    }

    private static double EvaluateParametric(double intensity, double t)
    {
        var clamped = double.IsFinite(intensity) ? Math.Clamp(intensity, -20.0, 20.0) : 1.0;
        if (clamped > 0)
        {
            return 1.0 - Math.Pow(1.0 - t, 1.0 + clamped);
        }
        if (clamped < 0)
        {
            return Math.Pow(t, 1.0 - clamped);
        }
        return t;
    }
}
