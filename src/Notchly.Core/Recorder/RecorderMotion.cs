// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Recorder/RecorderMotion.swift (every constant and branch kept).
// The maths behind a pointer that glides instead of jittering and a picture that leans in on a click. All of it is pure and offline: the
// recording is already finished, so the smoothing may look at the future as well as the past. Points are 0...1, top-left origin, y down.
using Notchly.Core.Notch;

namespace Notchly.Core.Recorder;

/// <summary>A stretch of time in which the picture is zoomed in (upstream RecorderMotion.ZoomSegment).</summary>
public readonly record struct MotionZoomSegment(double Start, double End)
{
    public double Duration => Math.Max(0, End - Start);
}

/// <summary>The centre of one group of pointer positions, from <see cref="Time"/> on (upstream RecorderMotion.FocusCluster).</summary>
public readonly record struct MotionFocusCluster(double Time, PointD Center);

/// <summary>An automatic zoom the editor can drop into its own timeline: seconds, and a 0...1 focus the zoom aims at.</summary>
public readonly record struct AutoZoomSpan(double Start, double End, double FocusX, double FocusY);

/// <summary>How the click ring looks at one moment (the maths of upstream RecorderComposer.drawRing, in output pixels).</summary>
public readonly record struct MotionRing(double Radius, double LineWidth, double Alpha);

/// <summary>
/// A critically damped spring stepped at a fixed rate. The zoom retargets while it is moving and a spring carries its velocity across a
/// retarget, where a fixed-duration curve would have to restart and pop.
/// </summary>
public struct MotionSpring
{
    public const double Stiffness = 200;
    public const double Mass = 2.25;
    public const double Damping = 40;

    public double Value;
    public double Velocity;

    public MotionSpring(double value, double velocity = 0)
    {
        Value = value;
        Velocity = velocity;
    }

    public void Step(double target, double dt)
    {
        if (!(dt > 0)) return;
        var acceleration = (Stiffness * (target - Value) - Damping * Velocity) / Mass;
        Velocity += acceleration * dt;
        Value += Velocity * dt;
    }
}

public static class RecorderMotion
{
    // MARK: - Uniform grid

    /// <summary>A day of 60 fps is 5.2 million frames; the ceiling only guards against nonsense, upstream would trap.</summary>
    private const double MaxFrames = 10_000_000;

    /// <summary>Output frames for a duration; at least one, and a garbage duration gives one instead of a crash.</summary>
    public static int FrameCount(double duration, int frameRate)
    {
        var scaled = duration * Math.Max(1, frameRate);
        if (!double.IsFinite(scaled)) return 1;
        var rounded = Math.Round(scaled, MidpointRounding.AwayFromZero);
        return (int)Math.Min(MaxFrames, Math.Max(1, rounded));
    }

    /// <summary>The samples arrive whenever the sampler ran; the filter needs an even spacing. Linear in time is enough.</summary>
    public static PointD[] Resampled(IReadOnlyList<PointerSample> samples, int frameRate, double duration)
    {
        var count = FrameCount(duration, frameRate);
        if (samples.Count == 0) return new PointD[count];
        var first = samples[0];
        var result = new PointD[count];
        if (samples.Count == 1)
        {
            Array.Fill(result, new PointD(first.X, first.Y));
            return result;
        }
        var cursor = 0;
        var step = 1.0 / Math.Max(1, frameRate);
        for (var index = 0; index < count; index++)
        {
            var time = index * step;
            while (cursor + 1 < samples.Count && samples[cursor + 1].Time <= time) cursor++;
            if (cursor + 1 >= samples.Count)
            {
                var last = samples[^1];
                result[index] = new PointD(last.X, last.Y);
                continue;
            }
            var a = samples[cursor];
            var b = samples[cursor + 1];
            var span = b.Time - a.Time;
            var t = span > 0 ? Math.Min(1, Math.Max(0, (time - a.Time) / span)) : 0;
            result[index] = new PointD(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }
        return result;
    }

    /// <summary>Whether a pointer was on screen at each output frame. Nearest in time, like the shape.</summary>
    public static bool[] ResampledVisibility(IReadOnlyList<PointerSample> samples, int frameRate, double duration)
    {
        var count = FrameCount(duration, frameRate);
        var result = new bool[count];
        if (samples.Count == 0)
        {
            Array.Fill(result, true);
            return result;
        }
        var cursor = 0;
        var step = 1.0 / Math.Max(1, frameRate);
        for (var index = 0; index < count; index++)
        {
            var time = index * step;
            while (cursor + 1 < samples.Count && samples[cursor + 1].Time <= time) cursor++;
            result[index] = samples[cursor].IsVisible;
        }
        return result;
    }

    /// <summary>Which pointer image is on screen at each output frame. Nearest in time, never interpolated.</summary>
    public static int[] ResampledShapes(IReadOnlyList<PointerSample> samples, int frameRate, double duration)
    {
        var count = FrameCount(duration, frameRate);
        var result = new int[count];
        if (samples.Count == 0) return result;
        var cursor = 0;
        var step = 1.0 / Math.Max(1, frameRate);
        for (var index = 0; index < count; index++)
        {
            var time = index * step;
            while (cursor + 1 < samples.Count && samples[cursor + 1].Time <= time) cursor++;
            result[index] = samples[cursor].ShapeIndex;
        }
        return result;
    }

    /// <summary>The pointer position at a time, interpolated and held at both ends; the middle of the frame when there is no track.</summary>
    public static PointD PositionAt(IReadOnlyList<PointerSample> samples, double time)
    {
        if (samples.Count == 0) return new PointD(0.5, 0.5);
        if (samples.Count == 1 || !(time > samples[0].Time)) return new PointD(samples[0].X, samples[0].Y);
        if (time >= samples[^1].Time) return new PointD(samples[^1].X, samples[^1].Y);
        var low = 0;
        var high = samples.Count - 1;
        while (high - low > 1)
        {
            var mid = (low + high) / 2;
            if (samples[mid].Time <= time) low = mid; else high = mid;
        }
        var a = samples[low];
        var b = samples[high];
        var span = b.Time - a.Time;
        var t = span > 0 ? Math.Min(1, Math.Max(0, (time - a.Time) / span)) : 0;
        return new PointD(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    // MARK: - Zero-phase smoothing

    /// <summary>How far a smoothing preset lets the pointer lag behind the truth, as a cutoff in hertz. Lower is calmer.</summary>
    public static double Cutoff(PointerSmoothing smoothing) => smoothing switch
    {
        PointerSmoothing.Off => 0,
        PointerSmoothing.Light => 4.0,
        PointerSmoothing.Cinematic => 1.2,
        _ => 2.0,
    };

    /// <summary>Unknown or missing text falls back to the default, smooth.</summary>
    public static PointerSmoothing SanitizedSmoothing(string? raw) => PointerSmoothings.Parse(raw);

    /// <summary>
    /// Forward then backward gives zero phase but squares the magnitude response, so each pass is set wider than the cutoff wanted.
    /// The factor is exact: 1 / sqrt(sqrt(2) - 1).
    /// </summary>
    public const double FiltfiltWidening = 1.553773974;

    public static double OnePoleAlpha(double cutoff, double dt)
    {
        if (!(cutoff > 0) || !(dt > 0)) return 1;
        return 1 - Math.Exp(-2 * Math.PI * cutoff * dt);
    }

    /// <summary>Forward then backward, the ends padded by the first and last value so the backward pass does not drag the start toward the middle.</summary>
    public static double[] Filtfilt(IReadOnlyList<double> values, double alpha)
    {
        if (values.Count <= 1 || !(alpha > 0) || !(alpha < 1)) return values.ToArray();
        var padding = Math.Min(values.Count, Math.Max(1, (int)Math.Round(3 / alpha, MidpointRounding.AwayFromZero)));
        var padded = new double[values.Count + 2 * padding];
        Array.Fill(padded, values[0], 0, padding);
        for (var i = 0; i < values.Count; i++) padded[padding + i] = values[i];
        Array.Fill(padded, values[^1], padding + values.Count, padding);

        var carry = padded[0];
        for (var index = 0; index < padded.Length; index++)
        {
            carry += alpha * (padded[index] - carry);
            padded[index] = carry;
        }
        carry = padded[^1];
        for (var index = padded.Length - 1; index >= 0; index--)
        {
            carry += alpha * (padded[index] - carry);
            padded[index] = carry;
        }
        var result = new double[values.Count];
        Array.Copy(padded, padding, result, 0, values.Count);
        return result;
    }

    public static PointD[] SmoothedPath(IReadOnlyList<PointD> points, PointerSmoothing smoothing, int frameRate)
    {
        if (smoothing == PointerSmoothing.Off || points.Count <= 1) return points.ToArray();
        var dt = 1.0 / Math.Max(1, frameRate);
        var alpha = OnePoleAlpha(Cutoff(smoothing) * FiltfiltWidening, dt);
        var xs = Filtfilt(points.Select(p => p.X).ToArray(), alpha);
        var ys = Filtfilt(points.Select(p => p.Y).ToArray(), alpha);
        var result = new PointD[points.Count];
        for (var i = 0; i < result.Length; i++) result[i] = new PointD(xs[i], ys[i]);
        return result;
    }

    // MARK: - Click anchoring

    /// <summary>
    /// A plain low-pass rounds corners, so the smoothed pointer is not on the button at the instant it is pressed. Around every press the
    /// path is blended back to the truth, and for the whole press-to-release it is the truth.
    /// </summary>
    public const double ClickAnchorWindow = 0.12;

    public static double AnchorWeight(double time, IReadOnlyList<PointerClick> clicks)
    {
        var cursor = 0;
        return AnchorWeight(time, clicks, ref cursor);
    }

    /// <summary>
    /// Needs <paramref name="clicks"/> in ascending time order and, when <paramref name="cursor"/> is carried across calls, ascending
    /// <paramref name="time"/> too. It steps only past a release: a press weighs on every moment until its release arrives.
    /// </summary>
    public static double AnchorWeight(double time, IReadOnlyList<PointerClick> clicks, ref int cursor)
    {
        double weight = 0;
        double? pressedAt = null;
        var settled = cursor;
        var index = cursor;
        while (index < clicks.Count)
        {
            var click = clicks[index];
            if (pressedAt is null && click.Time > time + ClickAnchorWindow) break;
            index++;
            if (click.IsDown)
            {
                pressedAt = click.Time;
            }
            else
            {
                if (pressedAt is { } down)
                {
                    if (time >= down && time <= click.Time) weight = 1;
                    pressedAt = null;
                }
                if (click.Time + ClickAnchorWindow < time) settled = index;
            }
            var distance = Math.Abs(time - click.Time);
            if (!(distance <= ClickAnchorWindow)) continue;
            weight = Math.Max(weight, Smoothstep(1 - distance / ClickAnchorWindow));
        }
        cursor = settled;
        // A press with no matching release: the recording ended mid-drag. Only the last click can be one.
        if (clicks.Count > 0 && clicks[^1].IsDown && time >= clicks[^1].Time) return 1;
        return weight;
    }

    public static PointD[] Anchored(IReadOnlyList<PointD> smoothed, IReadOnlyList<PointD> raw, IReadOnlyList<PointerClick> clicks, int frameRate)
    {
        if (clicks.Count == 0 || smoothed.Count != raw.Count) return smoothed.ToArray();
        var step = 1.0 / Math.Max(1, frameRate);
        var cursor = 0;
        var result = new PointD[smoothed.Count];
        for (var index = 0; index < result.Length; index++)
        {
            var weight = AnchorWeight(index * step, clicks, ref cursor);
            result[index] = weight > 0
                ? new PointD(smoothed[index].X + (raw[index].X - smoothed[index].X) * weight,
                             smoothed[index].Y + (raw[index].Y - smoothed[index].Y) * weight)
                : smoothed[index];
        }
        return result;
    }

    // MARK: - Shaking

    /// <summary>Shaking the mouse to find the pointer is a gesture, not noise: inside a shake the raw path is used untouched.</summary>
    public const double ShakeWindow = 0.1;
    public const double ShakeDistance = 0.015;
    public const int ShakeReversals = 3;

    public static bool IsShaking(IReadOnlyList<PointD> points, int around, int frameRate)
    {
        var span = Math.Max(2, (int)Math.Round(ShakeWindow * Math.Max(1, frameRate), MidpointRounding.AwayFromZero));
        var lower = Math.Max(0, around - span / 2);
        var upper = Math.Min(points.Count - 1, around + span / 2);
        if (upper - lower < 3) return false;

        double travel = 0;
        var reversals = 0;
        var previousSign = 0;
        for (var i = lower + 1; i <= upper; i++)
        {
            var dx = points[i].X - points[i - 1].X;
            var dy = points[i].Y - points[i - 1].Y;
            travel += Math.Sqrt(dx * dx + dy * dy);
            var sign = dx > 0 ? 1 : (dx < 0 ? -1 : 0);
            if (sign != 0 && previousSign != 0 && sign != previousSign) reversals++;
            if (sign != 0) previousSign = sign;
        }
        return travel > ShakeDistance * 4 && reversals >= ShakeReversals;
    }

    // MARK: - Easing

    private static double Clamp01(double t) => t >= 1 ? 1 : (t > 0 ? t : 0);

    public static double Smoothstep(double t)
    {
        var x = Clamp01(t);
        return x * x * (3 - 2 * x);
    }

    /// <summary>Second derivative zero at both ends too: the one that reads as expensive, so it drives the zoom amount.</summary>
    public static double Smootherstep(double t)
    {
        var x = Clamp01(t);
        return x * x * x * (10 - 15 * x + 6 * x * x);
    }

    /// <summary>
    /// How solid something laid over the picture is at a moment, eased at both ends so it never appears or vanishes on a single frame.
    /// A block too short to hold the whole ramp gets a shorter one rather than none.
    /// </summary>
    public static double OverlayOpacity(double time, double start, double end, double fade)
    {
        var duration = end - start;
        if (!(duration > 0) || !(time >= start) || !(time <= end)) return 0;
        var ramp = Math.Min(fade, duration / 2);
        if (!(ramp > 0)) return 1;
        if (time < start + ramp) return Smoothstep((time - start) / ramp);
        if (time > end - ramp) return Smoothstep((end - time) / ramp);
        return 1;
    }

    // MARK: - Zoom segments

    /// <summary>Because the recording is finished, the zoom can start before the click that causes it: pre-roll makes it look deliberate.</summary>
    public const double ZoomLeadIn = 0.3;
    public const double ZoomHold = 2.5;
    public const double ZoomMinimumDuration = 0.9;
    /// <summary>The press that stops the recording must never cause a zoom.</summary>
    public const double ZoomIgnoreTail = 1.0;
    public const double ZoomEndMargin = 0.8;
    /// <summary>Typing after a click belongs to that click's zoom; the wider start window covers the pause between focusing and writing.</summary>
    public const double TypingZoomTail = 1.4;
    public const double TypingZoomContinuation = 8.0;

    public static IReadOnlyList<MotionZoomSegment> ZoomSegments(IReadOnlyList<PointerClick> clicks, IReadOnlyList<double>? typingTimes, double duration)
    {
        if (!(duration > 0)) return [];
        var presses = clicks.Where(c => c.IsDown && c.Time < duration - ZoomIgnoreTail).Select(c => c.Time).OrderBy(t => t).ToList();
        if (presses.Count == 0) return [];

        var starts = new List<double>();
        var ends = new List<double>();
        foreach (var press in presses)
        {
            var start = Math.Max(0.001, press - ZoomLeadIn);
            var end = press + ZoomHold;
            if (ends.Count > 0 && start - ends[^1] <= ZoomHold)
            {
                // A burst of clicks is one zoom that holds, not a flicker.
                ends[^1] = Math.Max(ends[^1], end);
            }
            else
            {
                starts.Add(start);
                ends.Add(end);
            }
        }
        foreach (var time in (typingTimes ?? []).Where(double.IsFinite).OrderBy(t => t))
        {
            var index = -1;
            for (var i = starts.Count - 1; i >= 0; i--)
            {
                if (time >= starts[i] && time <= ends[i] + TypingZoomContinuation) { index = i; break; }
            }
            if (index < 0) continue;
            ends[index] = Math.Max(ends[index], time + TypingZoomTail);
        }
        var limit = Math.Max(0, duration - ZoomEndMargin);
        var result = new List<MotionZoomSegment>();
        for (var i = 0; i < starts.Count; i++)
        {
            var clamped = new MotionZoomSegment(starts[i], Math.Min(ends[i], limit));
            if (clamped.Duration >= ZoomMinimumDuration) result.Add(clamped);
        }
        return result;
    }

    public static IReadOnlyList<MotionZoomSegment> ZoomSegments(IReadOnlyList<PointerClick> clicks, double duration) =>
        ZoomSegments(clicks, null, duration);

    /// <summary>
    /// The automatic zooms as plain spans for the editor to drop into its timeline. Upstream's automatic zoom has no fixed aim, it
    /// follows the pointer; a span carries one, so each is aimed where the pointer was at the first press inside it (the middle of the
    /// frame when there is no track).
    /// </summary>
    public static IReadOnlyList<AutoZoomSpan> AutoZoomSpans(IReadOnlyList<PointerClick> clicks, IReadOnlyList<double>? typingTimes,
        double duration, IReadOnlyList<PointerSample> samples)
    {
        var presses = clicks.Where(c => c.IsDown).Select(c => c.Time).OrderBy(t => t).ToList();
        var result = new List<AutoZoomSpan>();
        foreach (var segment in ZoomSegments(clicks, typingTimes, duration))
        {
            var anchor = segment.Start;
            foreach (var press in presses)
            {
                if (press >= segment.Start - 0.001 && press <= segment.End) { anchor = press; break; }
            }
            var at = PositionAt(samples, anchor);
            result.Add(new AutoZoomSpan(segment.Start, segment.End, Clamp01(at.X), Clamp01(at.Y)));
        }
        return result;
    }

    /// <summary>How far into the zoom the picture is at a moment: 0 outside, 1 while it holds, eased in and out at the edges.</summary>
    public const double ZoomRampIn = 0.42;
    public const double ZoomRampOut = 0.65;

    public static double ZoomProgress(double time, IReadOnlyList<MotionZoomSegment> segments)
    {
        foreach (var segment in segments)
        {
            if (!(time >= segment.Start - 0.001 && time <= segment.End + ZoomRampOut)) continue;
            if (time <= segment.Start + ZoomRampIn) return Smootherstep((time - segment.Start) / ZoomRampIn);
            if (time >= segment.End) return Smootherstep(1 - (time - segment.End) / ZoomRampOut);
            return 1;
        }
        return 0;
    }

    // MARK: - Viewport

    /// <summary>
    /// The zoomed viewport is parameterized by where it sits in its own travel range rather than by an absolute origin, so it is inside
    /// the frame by construction: no clamping afterwards, and no visible sticking when the pointer reaches an edge.
    /// </summary>
    public const double EdgeBand = 0.25;

    public static double TravelParameter(double focus) => Clamp01((focus - EdgeBand) / (1 - 2 * EdgeBand));

    /// <summary>
    /// Travel for a spot somebody aimed at by hand. Deliberately not the automatic formula, whose edge band would quietly move a
    /// hand-picked target sitting near an edge.
    /// </summary>
    public static double ExactTravelParameter(double focus, double zoom)
    {
        var visible = 1 / Math.Max(1, zoom);
        var span = 1 - visible;
        if (!(span > 0.0001)) return 0.5;
        return Clamp01((focus - visible / 2) / span);
    }

    /// <summary>Top-left origin of the visible part of the frame, in 0...1.</summary>
    public static PointD ViewportOrigin(PointD travel, double zoom)
    {
        var span = Math.Max(0, 1 - 1 / Math.Max(1, zoom));
        return new PointD(Clamp01(travel.X) * span, Clamp01(travel.Y) * span);
    }

    // MARK: - Focus clusters

    /// <summary>
    /// Aiming at the live pointer makes the picture drift constantly and reads as seasickness. Samples are grouped into boxes sized as
    /// a fraction of what is currently visible, wider than tall on purpose: sideways travel reads as normal, vertical does not.
    /// </summary>
    public const double ClusterWidthFraction = 0.5;
    public const double ClusterHeightFraction = 0.7;

    public static IReadOnlyList<MotionFocusCluster> FocusClusters(IReadOnlyList<PointD> points, int frameRate, double zoom)
    {
        if (points.Count == 0) return [];
        var step = 1.0 / Math.Max(1, frameRate);
        var maxWidth = ClusterWidthFraction / Math.Max(1, zoom);
        var maxHeight = ClusterHeightFraction / Math.Max(1, zoom);

        var clusters = new List<MotionFocusCluster>();
        double minX = points[0].X, maxX = points[0].X, minY = points[0].Y, maxY = points[0].Y;
        double startedAt = 0;
        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            var grownMinX = Math.Min(minX, point.X);
            var grownMaxX = Math.Max(maxX, point.X);
            var grownMinY = Math.Min(minY, point.Y);
            var grownMaxY = Math.Max(maxY, point.Y);
            if (grownMaxX - grownMinX <= maxWidth && grownMaxY - grownMinY <= maxHeight)
            {
                minX = grownMinX; maxX = grownMaxX; minY = grownMinY; maxY = grownMaxY;
                continue;
            }
            clusters.Add(new MotionFocusCluster(startedAt, new PointD(minX + (maxX - minX) / 2, minY + (maxY - minY) / 2)));
            minX = maxX = point.X;
            minY = maxY = point.Y;
            startedAt = index * step;
        }
        clusters.Add(new MotionFocusCluster(startedAt, new PointD(minX + (maxX - minX) / 2, minY + (maxY - minY) / 2)));
        return clusters;
    }

    public static PointD Focus(double time, IReadOnlyList<MotionFocusCluster> clusters)
    {
        var cursor = 0;
        return Focus(time, clusters, ref cursor);
    }

    /// <summary>Needs <paramref name="clusters"/> in ascending time order and, when the cursor is carried, ascending time too.</summary>
    public static PointD Focus(double time, IReadOnlyList<MotionFocusCluster> clusters, ref int cursor)
    {
        if (clusters.Count == 0) return new PointD(0.5, 0.5);
        var current = cursor == 0 ? clusters[0].Center : clusters[cursor - 1].Center;
        while (cursor < clusters.Count && clusters[cursor].Time <= time)
        {
            current = clusters[cursor].Center;
            cursor++;
        }
        return current;
    }

    // MARK: - Spring

    /// <summary>Runs a spring over a whole timeline in fixed small steps, so the result is identical at whatever frame rate the export uses.</summary>
    public static double[] Springed(IReadOnlyList<double> targets, int frameRate)
    {
        if (targets.Count <= 1) return targets.ToArray();
        var frameStep = 1.0 / Math.Max(1, frameRate);
        const double substep = 1.0 / 240.0;
        var spring = new MotionSpring(targets[0]);
        var result = new double[targets.Count];
        for (var i = 0; i < targets.Count; i++)
        {
            double elapsed = 0;
            while (elapsed < frameStep)
            {
                spring.Step(targets[i], Math.Min(substep, frameStep - elapsed));
                elapsed += substep;
            }
            result[i] = spring.Value;
        }
        return result;
    }

    // MARK: - Standing still

    /// <summary>
    /// A pointer parked in a corner for the whole video is what makes a recording look like a recording. It fades out after a while of
    /// not moving and comes back before it moves again, possible only because the whole path is known before any of it is drawn.
    /// </summary>
    public const double IdleDelay = 2.5;
    public const double IdleFadeOut = 0.4;
    public const double IdleFadeIn = 0.25;
    /// <summary>Below this much travel per frame the pointer counts as parked.</summary>
    public const double IdleTravel = 0.0006;

    public static double[] PointerOpacity(IReadOnlyList<PointD> points, int frameRate)
    {
        if (points.Count <= 1)
        {
            var single = new double[Math.Max(1, points.Count)];
            Array.Fill(single, 1.0);
            return single;
        }
        var step = 1.0 / Math.Max(1, frameRate);

        // How long the pointer has been still at each frame, and how long until it moves again: the fade in has to finish before the move.
        var stillFor = new double[points.Count];
        for (var index = 1; index < points.Count; index++)
        {
            var dx = points[index].X - points[index - 1].X;
            var dy = points[index].Y - points[index - 1].Y;
            var moved = Math.Sqrt(dx * dx + dy * dy) > IdleTravel;
            stillFor[index] = moved ? 0 : stillFor[index - 1] + step;
        }
        var untilMoves = new double[points.Count];
        Array.Fill(untilMoves, double.MaxValue);
        for (var index = points.Count - 2; index >= 0; index--)
        {
            untilMoves[index] = stillFor[index + 1] == 0 ? 0 : untilMoves[index + 1] + step;
        }

        var result = new double[points.Count];
        for (var index = 0; index < result.Length; index++)
        {
            var waking = untilMoves[index] <= IdleFadeIn ? 1 - untilMoves[index] / IdleFadeIn : 0;
            var sleeping = stillFor[index] <= IdleDelay ? 0 : Math.Min(1, (stillFor[index] - IdleDelay) / IdleFadeOut);
            var hidden = Math.Max(0, sleeping - waking);
            result[index] = 1 - Smoothstep(hidden);
        }
        return result;
    }

    // MARK: - Click feedback

    /// <summary>The pointer presses in and comes back: a physical click for one multiply, and it can begin before the button goes down.</summary>
    public const double PressPunchWindow = 0.13;
    public const double PressPunchScale = 0.8;

    public static double PressScale(double time, IReadOnlyList<PointerClick> clicks)
    {
        var cursor = 0;
        return PressScale(time, clicks, ref cursor);
    }

    /// <summary>Needs <paramref name="clicks"/> in ascending time order and, when the cursor is carried, ascending time too.</summary>
    public static double PressScale(double time, IReadOnlyList<PointerClick> clicks, ref int cursor)
    {
        var weight = PunchWeight(time, clicks, ref cursor);
        return 1 - (1 - PressPunchScale) * weight;
    }

    private static double PunchWeight(double time, IReadOnlyList<PointerClick> clicks, ref int cursor)
    {
        double weight = 0;
        double? pressedAt = null;
        var settled = cursor;
        var index = cursor;
        while (index < clicks.Count)
        {
            var click = clicks[index];
            if (pressedAt is null && click.Time > time + PressPunchWindow) break;
            index++;
            if (click.IsDown)
            {
                pressedAt = click.Time;
                if (time >= click.Time - PressPunchWindow && time <= click.Time)
                {
                    weight = Math.Max(weight, Smoothstep((time - (click.Time - PressPunchWindow)) / PressPunchWindow));
                }
            }
            else
            {
                if (pressedAt is { } down)
                {
                    if (time >= down && time <= click.Time) weight = 1;
                    if (time > click.Time && time <= click.Time + PressPunchWindow)
                    {
                        weight = Math.Max(weight, Smoothstep(1 - (time - click.Time) / PressPunchWindow));
                    }
                    pressedAt = null;
                }
                if (click.Time + PressPunchWindow < time) settled = index;
            }
        }
        cursor = settled;
        // A press with no release can only be the last click; read it off the list.
        if (clicks.Count > 0 && clicks[^1].IsDown && time >= clicks[^1].Time) weight = 1;
        return Math.Min(1, weight);
    }

    /// <summary>One thin ring, born where the click landed, growing and fading out.</summary>
    public const double RingDuration = 0.4;
    public const double RingRadius = 22;
    public const double RingBaseAlpha = 0.35;

    /// <summary>How far along the ring is, or null when there is nothing to draw.</summary>
    public static double? RingProgress(double time, IReadOnlyList<PointerClick> clicks)
    {
        var cursor = 0;
        return RingProgress(time, clicks, ref cursor);
    }

    /// <summary>Needs <paramref name="clicks"/> in ascending time order and, when the cursor is carried, ascending time too.</summary>
    public static double? RingProgress(double time, IReadOnlyList<PointerClick> clicks, ref int cursor)
    {
        double? best = null;
        var index = cursor;
        while (index < clicks.Count)
        {
            var click = clicks[index];
            var elapsed = time - click.Time;
            if (elapsed < 0) break;
            index++;
            if (elapsed > RingDuration) { cursor = index; continue; }
            if (!click.IsDown) continue;
            var progress = elapsed / RingDuration;
            // A burst of clicks restarts the same ring instead of stacking.
            best = Math.Min(best ?? progress, progress);
        }
        return best;
    }

    /// <summary>
    /// The ring at a progress, in output pixels. <paramref name="unit"/> ties it to the pointer (the pointer's pixel size / 34 upstream)
    /// so it stays in proportion at any recording size. Radius eases out cubically, the stroke thins and the alpha falls with p squared.
    /// </summary>
    public static MotionRing RingAppearance(double progress, double unit)
    {
        var p = Clamp01(progress);
        var eased = 1 - Math.Pow(1 - p, 3);
        return new MotionRing(RingRadius * unit * eased, Math.Max(0.6, 2.4 * (1 - p)) * unit, RingBaseAlpha * (1 - p * p));
    }
}
