// SPDX-License-Identifier: GPL-3.0-or-later
// The frame plan: zoom state with its ramps, frames reaching back through trim and cuts, the canvas of a backdrop, and a pointer that
// follows the track.
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;
using Xunit;

namespace Notchly.Core.Tests;

public class RecorderFramePlanTests
{
    private static RecorderPointerTrack Track(double seconds, Func<double, (double X, double Y)> path, params PointerClick[] clicks)
    {
        var samples = new List<PointerSample>();
        for (var t = 0.0; t <= seconds; t += 0.008)
        {
            var (x, y) = path(t);
            samples.Add(new PointerSample(t, x, y));
        }
        return new RecorderPointerTrack { Samples = samples, Clicks = clicks, DisplayScale = 1, SystemScale = 1 };
    }

    private static RecorderTimeline.ZoomSegment Zoom(double start, double end, double amount = 2, double? x = null, double? y = null) =>
        new(Guid.NewGuid(), start, end, amount, x, y);

    [Fact]
    public void ZoomIsOutsideASegmentAndFullInTheMiddle()
    {
        var segments = new[] { Zoom(2, 6) };
        Assert.Equal(0, RecorderFramePlan.ZoomStateAt(0.5, segments).Progress);
        Assert.Equal(1, RecorderFramePlan.ZoomStateAt(4, segments).Progress);
        Assert.Equal(2, RecorderFramePlan.ZoomStateAt(4, segments).Amount);
    }

    [Fact]
    public void ZoomRampsInOverTheRampInAndOutAfterTheEnd()
    {
        var segments = new[] { Zoom(2, 6) };
        var rising = RecorderFramePlan.ZoomStateAt(2 + RecorderMotion.ZoomRampIn / 2, segments).Progress;
        Assert.InRange(rising, 0.01, 0.99);
        var falling = RecorderFramePlan.ZoomStateAt(6 + RecorderMotion.ZoomRampOut / 2, segments).Progress;
        Assert.InRange(falling, 0.01, 0.99);
        Assert.Equal(0, RecorderFramePlan.ZoomStateAt(6 + RecorderMotion.ZoomRampOut + 0.1, segments).Progress);
    }

    [Fact]
    public void TwoZoomsThatTouchHandOverWithoutZoomingOut()
    {
        var segments = new[] { Zoom(1, 3), Zoom(3, 5, 2.5) };
        var state = RecorderFramePlan.ZoomStateAt(3.1, segments);
        Assert.Equal(2.5, state.Amount);
        Assert.Equal(RecorderMotion.Smootherstep(0.1 / RecorderMotion.ZoomRampIn), state.Progress, 6);
    }

    [Fact]
    public void AHandAimedZoomReportsItsFocus()
    {
        var state = RecorderFramePlan.ZoomStateAt(4, [Zoom(2, 6, 2, 0.25, 0.75)]);
        Assert.Equal((0.25, 0.75), state.Focus);
    }

    [Fact]
    public void AnEmptyRecordingHasNoPlan()
    {
        Assert.Null(RecorderFramePlan.Build(new RecorderEditDocument(), new RecorderPointerTrack(), new SizeD(1920, 1080), 30, 0));
        Assert.Null(RecorderFramePlan.Build(new RecorderEditDocument(), new RecorderPointerTrack(), new SizeD(0, 0), 30, 5));
    }

    [Fact]
    public void FramesCoverTheEditedLength()
    {
        var plan = RecorderFramePlan.Build(new RecorderEditDocument(), Track(10, _ => (0.5, 0.5)), new SizeD(1920, 1080), 30, 10)!;
        Assert.Equal(300, plan.FrameCount);
        Assert.Equal(10, plan.OutputDuration, 6);
    }

    [Fact]
    public void CutsAreSkippedByTheSourceTimeOfLaterFrames()
    {
        var document = new RecorderEditDocument { Cuts = [new RecorderTimeline.Cut(2, 4)] };
        var plan = RecorderFramePlan.Build(document, Track(10, _ => (0.5, 0.5)), new SizeD(1920, 1080), 30, 10)!;
        Assert.Equal(240, plan.FrameCount);
        Assert.Equal(1.0, plan.At(30).SourceTime, 3);
        Assert.Equal(5.0, plan.At(90).SourceTime, 3);
    }

    [Fact]
    public void TrimmingShortensTheFrames()
    {
        var document = new RecorderEditDocument { TrimStart = 1, TrimEnd = 3 };
        var plan = RecorderFramePlan.Build(document, Track(10, _ => (0.5, 0.5)), new SizeD(1920, 1080), 30, 10)!;
        Assert.Equal(60, plan.FrameCount);
        Assert.Equal(1.0, plan.At(0).SourceTime, 3);
    }

    [Fact]
    public void ThePointerFollowsTheTrack()
    {
        var document = new RecorderEditDocument { PointerSmoothing = PointerSmoothing.Off.Raw() };
        var plan = RecorderFramePlan.Build(document, Track(4, t => (t / 4, 0.5)), new SizeD(1920, 1080), 60, 4)!;
        var middle = plan.At(plan.FrameAt(2));
        Assert.Equal(0.5, middle.Pointer.X, 2);
        Assert.Equal(0.5, middle.Pointer.Y, 2);
        Assert.True(middle.PointerVisible);
    }

    [Fact]
    public void ABackdropAddsPaddingAroundACenteredCard()
    {
        var style = new BackdropStyle { Kind = BackdropKind.Preset, PresetId = BackdropIds.Raw(BackdropId.Graphite), Padding = 0.45, CornerRadius = 0.35 };
        var document = new RecorderEditDocument { Backdrop = style.Encoded() };
        var plan = RecorderFramePlan.Build(document, Track(2, _ => (0.5, 0.5)), new SizeD(1920, 1080), 30, 2)!;
        Assert.True(plan.HasBackdrop);
        Assert.True(plan.CanvasSize.Width > 1920);
        Assert.InRange(Math.Abs((plan.CanvasSize.Width - plan.Card.Width) / 2 - plan.Card.X), 0, 1);
        Assert.True(plan.CardCorner > 0);
    }

    [Fact]
    public void ZoomFollowsTheSegmentAndNeverShrinksBelowOne()
    {
        var document = new RecorderEditDocument { ZoomSegments = [Zoom(1, 3, 2, 0.5, 0.5)] };
        var plan = RecorderFramePlan.Build(document, Track(5, _ => (0.5, 0.5)), new SizeD(1920, 1080), 30, 5)!;
        Assert.True(plan.At(plan.FrameAt(2)).Zoom > 1.8);
        Assert.All(Enumerable.Range(0, plan.FrameCount), frame => Assert.True(plan.At(frame).Zoom >= 1));
        Assert.Equal(1, plan.At(plan.FrameAt(4.5)).Zoom, 2);
    }

    [Fact]
    public void ZoomOffMeansNoZoom()
    {
        var document = new RecorderEditDocument { ZoomEnabled = false, ZoomSegments = [Zoom(1, 3, 2, 0.5, 0.5)] };
        var plan = RecorderFramePlan.Build(document, Track(5, _ => (0.5, 0.5)), new SizeD(1920, 1080), 30, 5)!;
        Assert.All(Enumerable.Range(0, plan.FrameCount), frame => Assert.Equal(1, plan.At(frame).Zoom));
    }

    [Fact]
    public void OverlaysFadeAtTheirEdges()
    {
        var text = new RecorderTextOverlay("Hello", 1, 3);
        var document = new RecorderEditDocument { Texts = [text] };
        var plan = RecorderFramePlan.Build(document, Track(5, _ => (0.5, 0.5)), new SizeD(1920, 1080), 30, 5)!;
        Assert.Equal(1, plan.TextOpacity(0, plan.FrameAt(2)), 3);
        Assert.Equal(0, plan.TextOpacity(0, plan.FrameAt(4)), 3);
    }

    [Fact]
    public void AClickStartsARingAndAPunch()
    {
        var clicks = new[] { new PointerClick(1, true), new PointerClick(1.1, false) };
        var plan = RecorderFramePlan.Build(new RecorderEditDocument(), Track(4, _ => (0.5, 0.5), clicks), new SizeD(1920, 1080), 60, 4)!;
        Assert.NotNull(plan.At(plan.FrameAt(1.1)).RingProgress);
        Assert.Null(plan.At(plan.FrameAt(3)).RingProgress);
        Assert.True(plan.At(plan.FrameAt(1.05)).PressScale < 1);
    }

    [Fact]
    public void ASmallerOutputScaleShrinksTheCanvasAndKeepsItEven()
    {
        var plan = RecorderFramePlan.Build(new RecorderEditDocument(), Track(2, _ => (0.5, 0.5)), new SizeD(1921, 1081), 30, 2, outputScale: 0.5)!;
        Assert.Equal(0, plan.CanvasSize.Width % 2);
        Assert.Equal(0, plan.CanvasSize.Height % 2);
        Assert.True(plan.CanvasSize.Width < 1000);
    }
}
