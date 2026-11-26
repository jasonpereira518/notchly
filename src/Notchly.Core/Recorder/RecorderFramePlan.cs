// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Recorder/RecorderComposerPlan.swift (makePlan) without its CoreImage plates: everything
// a frame drawer needs before the first frame, solved end to end. The pointer path is smoothed with the future in view, zooms may begin
// before the click that causes them, a spring carries the picture through re-aims, and each finished frame reaches back through the trim
// and the cuts to the moment of the recording it shows. The editor draws a preview frame and the exporter every frame from this one plan.
using Notchly.Core.Capture;
using Notchly.Core.Notch;

namespace Notchly.Core.Recorder;

/// <summary>What one finished frame shows, in the recording's own units: pointer 0...1, zoom 1 or more, travel 0...1 per axis.</summary>
public readonly record struct RecorderFrameState(
    int Frame, double OutputTime, double SourceTime, PointD Pointer, int ShapeIndex, bool PointerVisible, double PointerOpacity,
    double PressScale, double? RingProgress, double Zoom, PointD Travel);

public sealed class RecorderFramePlan
{
    private readonly PointD[] _positions;
    private readonly int[] _shapes;
    private readonly bool[] _visible;
    private readonly double[] _opacity, _press, _ring, _zoom;
    private readonly PointD[] _travel;
    private readonly double[] _sourceTimes;

    private RecorderFramePlan(
        SizeD sourceSize, SizeD canvas, RectD card, double corner, BackdropStyle backdrop, bool hasBackdrop, int frameRate, bool showsPointer,
        bool showsRing, double pointerScale, PointD[] positions, int[] shapes, bool[] visible, double[] opacity, double[] press, double[] ring,
        double[] zoom, PointD[] travel, double[] sourceTimes, IReadOnlyList<RecorderTextOverlay> texts, IReadOnlyList<RecorderImageOverlay> images,
        IReadOnlyList<RecorderBlurRegion> blurs, bool scaleOnly)
    {
        SourceSize = sourceSize; CanvasSize = canvas; Card = card; CardCorner = corner; Backdrop = backdrop; HasBackdrop = hasBackdrop;
        FrameRate = frameRate; ShowsPointer = showsPointer; ShowsClickRing = showsRing; PointerScale = pointerScale;
        _positions = positions; _shapes = shapes; _visible = visible; _opacity = opacity; _press = press; _ring = ring; _zoom = zoom;
        _travel = travel; _sourceTimes = sourceTimes; Texts = texts; Images = images; Blurs = blurs; IsScaleOnly = scaleOnly;
        FrameCount = sourceTimes.Length;
    }

    public SizeD SourceSize { get; }
    public SizeD CanvasSize { get; }
    /// <summary>Where the recording sits inside the canvas, in canvas pixels (top-left origin).</summary>
    public RectD Card { get; }
    /// <summary>The card's corner radius in canvas pixels.</summary>
    public double CardCorner { get; }
    public BackdropStyle Backdrop { get; }
    public bool HasBackdrop { get; }
    public int FrameRate { get; }
    public int FrameCount { get; }
    public bool ShowsPointer { get; }
    public bool ShowsClickRing { get; }
    /// <summary>Pointer size multiplier: the recorded display's scale times the person's size, on the 28 px design arrow.</summary>
    public double PointerScale { get; }
    public IReadOnlyList<RecorderTextOverlay> Texts { get; }
    public IReadOnlyList<RecorderImageOverlay> Images { get; }
    public IReadOnlyList<RecorderBlurRegion> Blurs { get; }
    /// <summary>Nothing changes the picture except its size, so a plain scaled copy is enough.</summary>
    public bool IsScaleOnly { get; }

    public double OutputDuration => FrameCount / (double)Math.Max(1, FrameRate);

    public RecorderFrameState At(int frame)
    {
        var index = Math.Clamp(frame, 0, FrameCount - 1);
        return new RecorderFrameState(index, index / (double)Math.Max(1, FrameRate), _sourceTimes[index], _positions[index], _shapes[index], _visible[index],
            _opacity[index], _press[index], _ring[index] >= 0 ? _ring[index] : null, _zoom[index], _travel[index]);
    }

    /// <summary>The frame an edited-timeline time (seconds) falls on.</summary>
    public int FrameAt(double outputTime) => Math.Clamp((int)Math.Round(outputTime * FrameRate), 0, FrameCount - 1);

    public double TextOpacity(int index, int frame) => Texts[index].OpacityAt(_sourceTimes[Math.Clamp(frame, 0, FrameCount - 1)]);
    public double ImageOpacity(int index, int frame) => Images[index].OpacityAt(_sourceTimes[Math.Clamp(frame, 0, FrameCount - 1)]);
    public bool BlurCovers(int index, int frame) => Blurs[index].Covers(_sourceTimes[Math.Clamp(frame, 0, FrameCount - 1)]);

    /// <summary>
    /// The plan for a recording; null when nothing is left to show. <paramref name="outputScale"/> folds the export preset into the
    /// canvas itself (a scaled backdrop stays sharp), and a GIF takes its size from the percentage rules.
    /// </summary>
    public static RecorderFramePlan? Build(RecorderEditDocument document, RecorderPointerTrack track, SizeD sourceSize, int frameRate, double duration,
        double outputScale = 1, RecorderExportFormat format = RecorderExportFormat.Video)
    {
        if (sourceSize.Width <= 0 || sourceSize.Height <= 0 || duration <= 0) return null;
        frameRate = Math.Max(1, frameRate);
        var style = document.ResolvedBackdrop;
        var hasBackdrop = style.Kind != BackdropKind.None;
        var padding = hasBackdrop ? style.Padding * 0.18 : 0;
        var fullCanvas = RecorderSupport.CanvasSize(sourceSize, padding, document.ResolvedAspect, cropsToAspect: !hasBackdrop);
        var scale = double.IsFinite(outputScale) ? Math.Min(1, Math.Max(0.01, outputScale)) : 1;
        var canvas = format == RecorderExportFormat.Gif
            ? RecorderSupport.GifOutputSize(fullCanvas, (int)Math.Round(scale * 100))
            : scale == 1 ? fullCanvas : RecorderSupport.EvenSize(new SizeD(fullCanvas.Width * scale, fullCanvas.Height * scale));
        var card = RecorderSupport.CardRect(canvas, sourceSize, padding, fillsCanvas: !hasBackdrop);
        var showsPointer = document.ShowsPointer && track.Samples.Count > 0;
        var segments = document.ActiveZoomSegments(duration);
        var changesCanvas = hasBackdrop || fullCanvas != RecorderSupport.EvenSize(sourceSize);
        var texts = RecorderTextOverlay.Normalized(document.Texts, duration);
        var images = RecorderImageOverlay.Normalized(document.Images, duration);
        var blurs = RecorderBlurRegion.Normalized(document.Blurs, duration);
        var hasEdits = showsPointer || segments.Count > 0 || changesCanvas || document.Cuts.Count > 0 || texts.Count > 0 || images.Count > 0 || blurs.Count > 0;

        var trim = document.Trim(duration);
        var cuts = RecorderTimeline.Normalized(document.Cuts, duration);
        var outputDuration = RecorderTimeline.OutputDuration(trim, cuts);
        if (outputDuration <= 0) return null;
        var frames = Math.Max(1, (int)Math.Round(outputDuration * frameRate));
        var step = 1.0 / frameRate;

        var raw = RecorderMotion.Resampled(track.Samples, frameRate, duration);
        var source = raw;
        if (showsPointer)
        {
            var smoothed = RecorderMotion.SmoothedPath(raw, document.ResolvedSmoothing, frameRate);
            smoothed = RecorderMotion.Anchored(smoothed, raw, track.Clicks, frameRate);
            // Shaking the mouse to find the pointer is a gesture, not noise.
            for (var i = 0; i < smoothed.Length; i++)
                if (RecorderMotion.IsShaking(raw, i, frameRate)) smoothed[i] = raw[i];
            source = smoothed;
        }
        var sourceShapes = RecorderMotion.ResampledShapes(track.Samples, frameRate, duration);
        var sourceVisible = RecorderMotion.ResampledVisibility(track.Samples, frameRate, duration);
        var clusters = RecorderMotion.FocusClusters(source, frameRate, RecorderSupport.SanitizedZoomAmount(document.ZoomAmount));

        var times = new double[frames];
        for (var i = 0; i < frames; i++) times[i] = RecorderTimeline.SourceTime(i * step, trim, cuts);
        int SourceIndex(double time) => Math.Min(Math.Max(0, (int)Math.Round(time * frameRate)), Math.Max(0, source.Length - 1));

        var positions = new PointD[frames];
        var shapes = new int[frames];
        var visible = new bool[frames];
        for (var i = 0; i < frames; i++)
        {
            var s = SourceIndex(times[i]);
            positions[i] = s < source.Length ? source[s] : new PointD(0, 0);
            shapes[i] = s < sourceShapes.Length ? sourceShapes[s] : 0;
            visible[i] = s >= sourceVisible.Length || sourceVisible[s];
        }

        var zoom = new double[frames];
        var travel = new PointD[frames];
        Array.Fill(zoom, 1);
        Array.Fill(travel, new PointD(0.5, 0.5));
        if (segments.Count > 0)
        {
            var amounts = new double[frames];
            var travelX = new double[frames];
            var travelY = new double[frames];
            var focusCursor = 0;
            for (var i = 0; i < frames; i++)
            {
                var time = times[i];
                var state = ZoomStateAt(time, segments);
                amounts[i] = 1 + (state.Amount - 1) * state.Progress;
                if (state.Focus is { } aimed)
                {
                    travelX[i] = RecorderMotion.ExactTravelParameter(aimed.X, state.Amount);
                    travelY[i] = RecorderMotion.ExactTravelParameter(aimed.Y, state.Amount);
                }
                else
                {
                    var focus = RecorderMotion.Focus(time, clusters, ref focusCursor);
                    travelX[i] = RecorderMotion.TravelParameter(focus.X);
                    travelY[i] = RecorderMotion.TravelParameter(focus.Y);
                }
            }
            // A spring carries its speed through a re-aim, so the picture never restarts a movement it was already making.
            var springAmount = RecorderMotion.Springed(amounts, frameRate);
            var springX = RecorderMotion.Springed(travelX, frameRate);
            var springY = RecorderMotion.Springed(travelY, frameRate);
            for (var i = 0; i < frames; i++)
            {
                zoom[i] = Math.Max(1, springAmount[i]);
                travel[i] = new PointD(springX[i], springY[i]);
            }
        }

        var opacity = new double[frames];
        Array.Fill(opacity, 1);
        var press = new double[frames];
        Array.Fill(press, 1);
        var ring = new double[frames];
        Array.Fill(ring, -1);
        if (showsPointer)
        {
            var sourceOpacity = RecorderMotion.PointerOpacity(source, frameRate);
            int punchCursor = 0, ringCursor = 0;
            for (var i = 0; i < frames; i++)
            {
                var s = SourceIndex(times[i]);
                opacity[i] = s < sourceOpacity.Length ? sourceOpacity[s] : 1;
                press[i] = RecorderMotion.PressScale(times[i], track.Clicks, ref punchCursor);
                if (document.ShowsClickRing && RecorderMotion.RingProgress(times[i], track.Clicks, ref ringCursor) is { } progress) ring[i] = progress;
            }
        }

        var corner = hasBackdrop ? RecorderSupport.CardCorner(style.CornerRadius, new SizeD(card.Width, card.Height)) : 0;
        var pointerScale = Math.Max(0.1, track.DisplayScale) * Math.Max(1, track.SystemScale) * RecorderSupport.SanitizedPointerSize(document.PointerSize);
        return new RecorderFramePlan(RecorderSupport.EvenSize(sourceSize), canvas, card, corner, style, hasBackdrop, frameRate, showsPointer,
            document.ShowsClickRing, pointerScale, positions, shapes, visible, opacity, press, ring, zoom, travel, times, texts, images, blurs, !hasEdits);
    }

    /// <summary>
    /// How far zoomed, and where aimed, at a moment of the recording. A segment that has ended keeps easing out for the ramp-out; two
    /// that touch hand over directly, so the picture never zooms all the way back out between them.
    /// </summary>
    public static (double Progress, double Amount, (double X, double Y)? Focus) ZoomStateAt(double time, IReadOnlyList<RecorderTimeline.ZoomSegment> segments)
    {
        RecorderTimeline.ZoomSegment? fadingOut = null;
        foreach (var segment in segments)
        {
            if (time >= segment.Start - 0.001 && time <= segment.End) return StateOf(segment, time);
            if (time > segment.End && time <= segment.End + RecorderMotion.ZoomRampOut) fadingOut = segment;
        }
        return fadingOut is null ? (0, 1, null) : StateOf(fadingOut, time);
    }

    private static (double Progress, double Amount, (double X, double Y)? Focus) StateOf(RecorderTimeline.ZoomSegment segment, double time)
    {
        var rampIn = Math.Min(RecorderMotion.ZoomRampIn, segment.Duration / 2);
        double progress;
        if (time >= segment.End) progress = RecorderMotion.Smootherstep(1 - (time - segment.End) / RecorderMotion.ZoomRampOut);
        else if (rampIn > 0 && time <= segment.Start + rampIn) progress = RecorderMotion.Smootherstep((time - segment.Start) / rampIn);
        else progress = 1;
        return (progress, segment.Amount, segment.Focus);
    }
}
