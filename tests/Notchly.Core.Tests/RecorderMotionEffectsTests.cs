// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the spring, idle-pointer, press punch and click ring cases of upstream Tests/RecorderFeatureTests.swift, including the
// bit-for-bit comparison of the carried-cursor lookups against the full scan they replaced.
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.Core.Tests;

public class RecorderMotionEffectsTests
{
    // MARK: spring

    [Fact]
    public void TheSpringSettlesOnItsTargetInsteadOfOrbitingIt()
    {
        var spring = new MotionSpring(0);
        for (var i = 0; i < 400; i++) spring.Step(1, 1.0 / 240);
        MotionFixtures.Near(1, spring.Value, 0.02);
    }

    [Fact]
    public void ASpringedTimelineStartsWhereItStartedAndSettlesOnTheTarget()
    {
        var trace = RecorderMotion.Springed([0, 0, .. Enumerable.Repeat(1.0, 40)], 60);
        Assert.Equal(0, trace[0]);
        Assert.True(trace[^1] > 0.9);
    }

    [Fact]
    public void TheSpringIsDampedEnoughNotToFlyPastWhatItWasAskedFor()
    {
        var trace = RecorderMotion.Springed([0, 0, .. Enumerable.Repeat(1.0, 40)], 60);
        Assert.True(trace.Max() <= 1.2);
        Assert.True(trace.Max() <= 1.01);
    }

    [Fact]
    public void TheSpringConstantsAreUpstreams()
    {
        Assert.Equal(200, MotionSpring.Stiffness);
        Assert.Equal(2.25, MotionSpring.Mass);
        Assert.Equal(40, MotionSpring.Damping);
    }

    [Fact]
    public void ASpringAtItsTargetStaysPut()
    {
        var spring = new MotionSpring(0.7);
        for (var i = 0; i < 100; i++) spring.Step(0.7, 1.0 / 240);
        Assert.Equal(0.7, spring.Value);
        Assert.Equal(0, spring.Velocity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(double.NaN)]
    public void ANonPositiveStepDoesNothing(double dt)
    {
        var spring = new MotionSpring(0.2, 3);
        spring.Step(1, dt);
        Assert.Equal(0.2, spring.Value);
        Assert.Equal(3, spring.Velocity);
    }

    [Fact]
    public void OneStepIsSemiImplicitEuler()
    {
        var spring = new MotionSpring(0);
        spring.Step(1, 0.01);
        var velocity = 200 * 1 / 2.25 * 0.01;
        MotionFixtures.Near(velocity, spring.Velocity, 1e-12);
        MotionFixtures.Near(velocity * 0.01, spring.Value, 1e-12);
    }

    [Fact]
    public void ASpringCarriesItsVelocityAcrossARetarget()
    {
        var spring = new MotionSpring(0);
        for (var i = 0; i < 20; i++) spring.Step(1, 1.0 / 240);
        var moving = spring.Velocity;
        Assert.True(moving > 0);
        spring.Step(0, 1.0 / 240);
        // One step toward the new target brakes the motion but does not cancel it: no pop.
        Assert.True(spring.Velocity > 0 && spring.Velocity < moving);
    }

    [Fact]
    public void TheSpringRisesWithoutGoingBackwardOnTheWayUp()
    {
        // Slightly under critical damping, so it may creep a hair past the target and back; the climb itself is monotonic.
        var trace = RecorderMotion.Springed([0, .. Enumerable.Repeat(1.0, 90)], 60);
        for (var i = 1; i < 20; i++) Assert.True(trace[i] >= trace[i - 1] - 1e-12);
    }

    [Fact]
    public void ASpringedTimelineHasAsManyValuesAsTargets() =>
        Assert.Equal(25, RecorderMotion.Springed(Enumerable.Repeat(0.4, 25).ToArray(), 30).Length);

    [Fact]
    public void ATimelineOfOneOrNoneIsReturnedAsItIs()
    {
        Assert.Empty(RecorderMotion.Springed([], 60));
        Assert.Equal([0.3], RecorderMotion.Springed([0.3], 60));
    }

    [Fact]
    public void AConstantTargetNeverMovesTheSpring() =>
        Assert.All(RecorderMotion.Springed(Enumerable.Repeat(1.5, 60).ToArray(), 60), v => Assert.Equal(1.5, v));

    [Fact]
    public void TheSpringedResultDoesNotDependOnTheExportFrameRate()
    {
        // The same half second after a step, at 30 and at 60 fps: fixed substeps keep the two within a whisker.
        var at30 = RecorderMotion.Springed([0, .. Enumerable.Repeat(1.0, 40)], 30);
        var at60 = RecorderMotion.Springed([0, .. Enumerable.Repeat(1.0, 80)], 60);
        MotionFixtures.Near(at30[15], at60[30], 0.01);
        MotionFixtures.Near(at30[5], at60[10], 0.02);
    }

    [Fact]
    public void ASpringedTimelineIsDeterministic() =>
        Assert.Equal(RecorderMotion.Springed([0, 1, 1, 0, 0, 1], 60), RecorderMotion.Springed([0, 1, 1, 0, 0, 1], 60));

    // MARK: pointer standing still

    private static PointD[] ParkedThenMoving()
    {
        var parked = Enumerable.Repeat(new PointD(0.5, 0.5), 60 * 8).ToArray();
        for (var index = 60 * 6; index < parked.Length; index++) parked[index] = new PointD(0.5 + (index - 60 * 6) * 0.01, 0.5);
        return parked;
    }

    [Fact]
    public void EveryFrameGetsAnOpacity()
    {
        var parked = ParkedThenMoving();
        Assert.Equal(parked.Length, RecorderMotion.PointerOpacity(parked, 60).Length);
    }

    [Fact]
    public void APointerThatJustStoppedIsStillSolid() =>
        Assert.True(RecorderMotion.PointerOpacity(ParkedThenMoving(), 60)[10] > 0.95);

    [Fact]
    public void APointerParkedForSecondsIsOutOfTheWay() =>
        Assert.True(RecorderMotion.PointerOpacity(ParkedThenMoving(), 60)[60 * 5] < 0.05);

    [Fact]
    public void ItIsFullyBackTheInstantItMovesNotAfter() =>
        Assert.True(RecorderMotion.PointerOpacity(ParkedThenMoving(), 60)[60 * 6] > 0.95);

    [Fact]
    public void OpacityNeverLeavesItsRange() =>
        Assert.All(RecorderMotion.PointerOpacity(ParkedThenMoving(), 60), v => Assert.InRange(v, 0, 1));

    [Fact]
    public void APointerThatKeepsMovingIsNeverFaded() =>
        Assert.All(RecorderMotion.PointerOpacity(MotionFixtures.Line(120, 0.01), 60), v => Assert.True(v > 0.95));

    [Fact]
    public void TheFadeOutStartsAfterTheDelayAndRunsForTheFadeDuration()
    {
        var opacity = RecorderMotion.PointerOpacity(Enumerable.Repeat(new PointD(0.5, 0.5), 60 * 6).ToArray(), 60);
        Assert.True(opacity[60 * 2] > 0.999);
        MotionFixtures.Near(0.5, opacity[162], 0.01);
        Assert.True(opacity[60 * 3] < 1e-9);
    }

    [Fact]
    public void ThePointerIsBackBeforeItMovesNotAfter()
    {
        var points = Enumerable.Repeat(new PointD(0.5, 0.5), 240).Concat(Enumerable.Range(1, 60).Select(i => new PointD(0.5 + i * 0.01, 0.5))).ToArray();
        var opacity = RecorderMotion.PointerOpacity(points, 60);
        Assert.True(opacity[180] < 0.001);
        Assert.Equal(1, opacity[239], 6);
        Assert.True(opacity[225] > opacity[215]);
    }

    [Fact]
    public void ThePointerComesBackWithinTheFadeInWindowBeforeAMove()
    {
        var points = Enumerable.Repeat(new PointD(0.5, 0.5), 240).Concat(Enumerable.Range(1, 60).Select(i => new PointD(0.5 + i * 0.01, 0.5))).ToArray();
        var opacity = RecorderMotion.PointerOpacity(points, 60);
        // The move begins at frame 240; the fade in lasts 0.25 s = 15 frames, so by frame 225 it has started and by 239 it is done.
        Assert.True(opacity[224] < 0.001);
        Assert.True(opacity[225] > opacity[224]);
        Assert.True(opacity[239] > 0.999);
    }

    [Fact]
    public void TheIdleThresholdSeparatesAParkedPointerFromADriftingOne()
    {
        var parked = Enumerable.Range(0, 300).Select(i => new PointD(0.1 + i * 0.0005, 0.5)).ToArray();
        var drifting = Enumerable.Range(0, 300).Select(i => new PointD(0.1 + i * 0.0007, 0.5)).ToArray();
        Assert.True(RecorderMotion.PointerOpacity(parked, 60)[250] < 0.01);
        Assert.True(RecorderMotion.PointerOpacity(drifting, 60)[250] > 0.99);
    }

    [Fact]
    public void TheTravelThresholdUsesBothAxes()
    {
        var vertical = Enumerable.Range(0, 300).Select(i => new PointD(0.5, 0.1 + i * 0.001)).ToArray();
        Assert.True(RecorderMotion.PointerOpacity(vertical, 60)[250] > 0.99);
    }

    [Fact]
    public void ThereIsNothingToFadeInATrackOfOneOrNone()
    {
        Assert.Equal([1.0], RecorderMotion.PointerOpacity([], 60));
        Assert.Equal([1.0], RecorderMotion.PointerOpacity([new PointD(0.5, 0.5)], 60));
    }

    [Fact]
    public void ADifferentFrameRateKeepsTheFadeInSeconds()
    {
        double FadeSecond(int fps)
        {
            var opacity = RecorderMotion.PointerOpacity(Enumerable.Repeat(new PointD(0.5, 0.5), fps * 6).ToArray(), fps);
            return Array.FindIndex(opacity, v => v < 0.5) / (double)fps;
        }
        MotionFixtures.Near(FadeSecond(30), FadeSecond(60), 0.05);
    }

    [Fact]
    public void TheIdleConstantsAreUpstreams()
    {
        Assert.Equal(2.5, RecorderMotion.IdleDelay);
        Assert.Equal(0.4, RecorderMotion.IdleFadeOut);
        Assert.Equal(0.25, RecorderMotion.IdleFadeIn);
        Assert.Equal(0.0006, RecorderMotion.IdleTravel);
    }

    // MARK: press punch

    private static readonly PointerClick[] Clicks = [MotionFixtures.Down(1.0), MotionFixtures.Up(1.3)];

    [Fact]
    public void ThePointerIsAtItsSmallestExactlyWhileTheButtonIsDown()
    {
        Assert.Equal(RecorderMotion.PressPunchScale, RecorderMotion.PressScale(1.0, Clicks));
        Assert.Equal(RecorderMotion.PressPunchScale, RecorderMotion.PressScale(1.15, Clicks));
        Assert.Equal(RecorderMotion.PressPunchScale, RecorderMotion.PressScale(1.3, Clicks));
    }

    [Fact]
    public void AwayFromAClickThePointerIsItsNormalSize()
    {
        Assert.Equal(1, RecorderMotion.PressScale(0.5, Clicks));
        Assert.Equal(1, RecorderMotion.PressScale(3, Clicks));
        Assert.Equal(1, RecorderMotion.PressScale(2, []));
    }

    [Fact]
    public void ThePressBeginsBeforeTheButtonGoesDown()
    {
        Assert.Equal(1, RecorderMotion.PressScale(1.0 - RecorderMotion.PressPunchWindow, Clicks));
        MotionFixtures.Near(0.9, RecorderMotion.PressScale(1.0 - RecorderMotion.PressPunchWindow / 2, Clicks), 1e-9);
    }

    [Fact]
    public void ThePointerComesBackAfterTheRelease()
    {
        MotionFixtures.Near(0.9, RecorderMotion.PressScale(1.3 + RecorderMotion.PressPunchWindow / 2, Clicks), 1e-9);
        Assert.Equal(1, RecorderMotion.PressScale(1.3 + RecorderMotion.PressPunchWindow + 0.01, Clicks));
    }

    [Fact]
    public void ARecordingThatEndedMidPressStaysPressed() =>
        Assert.Equal(RecorderMotion.PressPunchScale, RecorderMotion.PressScale(9, [MotionFixtures.Down(2)]));

    [Fact]
    public void TheScaleStaysBetweenThePunchAndOne()
    {
        PointerClick[] clicks = [MotionFixtures.Down(1), MotionFixtures.Up(1.02), MotionFixtures.Down(1.05), MotionFixtures.Up(1.4), MotionFixtures.Down(3)];
        for (var t = 0.0; t < 5; t += 0.011) Assert.InRange(RecorderMotion.PressScale(t, clicks), RecorderMotion.PressPunchScale, 1);
    }

    [Fact]
    public void ThePunchConstantsAreUpstreams()
    {
        Assert.Equal(0.13, RecorderMotion.PressPunchWindow);
        Assert.Equal(0.8, RecorderMotion.PressPunchScale);
    }

    // MARK: click ring

    [Fact]
    public void TheRingIsBornAtTheClick() =>
        Assert.Equal(0.0, RecorderMotion.RingProgress(1.0, Clicks));

    [Fact]
    public void TheRingIsGoneWellBeforeTheNextSecond() =>
        Assert.Null(RecorderMotion.RingProgress(2.0, Clicks));

    [Fact]
    public void TheRingGrowsAlongItsDuration()
    {
        MotionFixtures.Near(0.5, RecorderMotion.RingProgress(1.2, Clicks)!.Value, 1e-9);
        MotionFixtures.Near(0.975, RecorderMotion.RingProgress(1.39, Clicks)!.Value, 1e-9);
        Assert.Null(RecorderMotion.RingProgress(1.41, Clicks));
    }

    [Fact]
    public void NothingIsDrawnBeforeTheClickOrForARelease()
    {
        Assert.Null(RecorderMotion.RingProgress(0.99, Clicks));
        Assert.Null(RecorderMotion.RingProgress(1.35, [MotionFixtures.Up(1.3)]));
        Assert.Null(RecorderMotion.RingProgress(1.0, []));
    }

    [Fact]
    public void ABurstOfClicksRestartsTheSameRingInsteadOfStacking()
    {
        PointerClick[] burst = [MotionFixtures.Down(1.0), MotionFixtures.Down(1.2)];
        MotionFixtures.Near(0.125, RecorderMotion.RingProgress(1.25, burst)!.Value, 1e-9);
    }

    [Fact]
    public void TheRingConstantsAreUpstreams()
    {
        Assert.Equal(0.4, RecorderMotion.RingDuration);
        Assert.Equal(22, RecorderMotion.RingRadius);
        Assert.Equal(0.35, RecorderMotion.RingBaseAlpha);
    }

    [Fact]
    public void TheRingStartsAtNothingWithTheThickestStrokeAndTheFaintestFadeBeginning()
    {
        var ring = RecorderMotion.RingAppearance(0, 1);
        Assert.Equal(0, ring.Radius);
        MotionFixtures.Near(2.4, ring.LineWidth, 1e-12);
        MotionFixtures.Near(0.35, ring.Alpha, 1e-12);
    }

    [Fact]
    public void TheRingEndsAtFullRadiusThinAndInvisible()
    {
        var ring = RecorderMotion.RingAppearance(1, 1);
        MotionFixtures.Near(22, ring.Radius, 1e-9);
        MotionFixtures.Near(0.6, ring.LineWidth, 1e-12);
        MotionFixtures.Near(0, ring.Alpha, 1e-12);
    }

    [Fact]
    public void TheRingMidwayHasTheCubicEaseOutRadiusAndTheQuadraticFade()
    {
        var ring = RecorderMotion.RingAppearance(0.5, 1);
        MotionFixtures.Near(22 * 0.875, ring.Radius, 1e-9);
        MotionFixtures.Near(1.2, ring.LineWidth, 1e-9);
        MotionFixtures.Near(0.35 * 0.75, ring.Alpha, 1e-9);
    }

    [Fact]
    public void TheRingScalesWithThePointer()
    {
        var small = RecorderMotion.RingAppearance(0.5, 1);
        var big = RecorderMotion.RingAppearance(0.5, 3);
        MotionFixtures.Near(small.Radius * 3, big.Radius, 1e-9);
        MotionFixtures.Near(small.LineWidth * 3, big.LineWidth, 1e-9);
        Assert.Equal(small.Alpha, big.Alpha);
    }

    [Fact]
    public void TheRingProgressIsClampedBeforeItIsDrawn()
    {
        Assert.Equal(RecorderMotion.RingAppearance(1, 2), RecorderMotion.RingAppearance(7, 2));
        Assert.Equal(RecorderMotion.RingAppearance(0, 2), RecorderMotion.RingAppearance(-3, 2));
    }

    [Fact]
    public void TheRingRadiusOnlyGrowsAndItsAlphaOnlyFalls()
    {
        var previous = RecorderMotion.RingAppearance(0, 1);
        for (var p = 0.02; p <= 1; p += 0.02)
        {
            var ring = RecorderMotion.RingAppearance(p, 1);
            Assert.True(ring.Radius >= previous.Radius && ring.Alpha <= previous.Alpha && ring.LineWidth <= previous.LineWidth);
            previous = ring;
        }
    }

    // MARK: overlays

    [Theory]
    [InlineData(1.9, 0)]
    [InlineData(2.0, 0)]
    [InlineData(2.15, 0.5)]
    [InlineData(2.3, 1)]
    [InlineData(4.0, 1)]
    [InlineData(5.85, 0.5)]
    [InlineData(6.0, 0)]
    [InlineData(6.1, 0)]
    public void AnOverlayIsEasedAtBothEndsSoItNeverAppearsOnASingleFrame(double time, double expected) =>
        MotionFixtures.Near(expected, RecorderMotion.OverlayOpacity(time, 2, 6, 0.3), 1e-9);

    [Fact]
    public void ABlockTooShortForTheWholeRampGetsAShorterOne()
    {
        Assert.Equal(1, RecorderMotion.OverlayOpacity(2.1, 2, 2.2, 0.5), 9);
        MotionFixtures.Near(0.5, RecorderMotion.OverlayOpacity(2.05, 2, 2.2, 0.5), 1e-9);
    }

    [Fact]
    public void WithNoFadeAnOverlayIsFullyThereInsideItsBlock()
    {
        Assert.Equal(1, RecorderMotion.OverlayOpacity(2.0, 2, 6, 0));
        Assert.Equal(1, RecorderMotion.OverlayOpacity(6.0, 2, 6, 0));
    }

    [Theory]
    [InlineData(3, 4, 4)]
    [InlineData(3, 5, 3)]
    [InlineData(3, 3, 3)]
    public void ABlockWithNoLengthIsNeverThere(double time, double start, double end) =>
        Assert.Equal(0, RecorderMotion.OverlayOpacity(time, start, end, 0.3));

    // MARK: carried cursors against the full scan

    private static List<PointerClick> BusyClicks(out double lastTime)
    {
        // A recording with bursts, held buttons, presses never released and one at the very end (same generator as upstream's test).
        var clicks = new List<PointerClick>();
        ulong seed = 0x9E37_79B9_7F4A_7C15;
        var at = 0.05;
        for (var step = 0; step < 300; step++)
        {
            seed = unchecked(seed * 6_364_136_223_846_793_005UL + 1_442_695_040_888_963_407UL);
            at += (double)((seed >> 33) % 37) / 100 + 0.01;
            clicks.Add(new PointerClick(at, true));
            if (step % 7 == 0) continue;
            at += (double)((seed >> 17) % 29) / 100 + 0.005;
            clicks.Add(new PointerClick(at, false));
        }
        at += 0.5;
        clicks.Add(new PointerClick(at, true));
        lastTime = at;
        return clicks;
    }

    private static double ScannedPunch(IReadOnlyList<PointerClick> clicks, double time)
    {
        double weight = 0;
        double? pressedAt = null;
        foreach (var click in clicks)
        {
            if (click.IsDown)
            {
                pressedAt = click.Time;
                if (time >= click.Time - RecorderMotion.PressPunchWindow && time <= click.Time)
                    weight = Math.Max(weight, RecorderMotion.Smoothstep((time - (click.Time - RecorderMotion.PressPunchWindow)) / RecorderMotion.PressPunchWindow));
            }
            else if (pressedAt is { } down)
            {
                if (time >= down && time <= click.Time) weight = 1;
                if (time > click.Time && time <= click.Time + RecorderMotion.PressPunchWindow)
                    weight = Math.Max(weight, RecorderMotion.Smoothstep(1 - (time - click.Time) / RecorderMotion.PressPunchWindow));
                pressedAt = null;
            }
        }
        if (pressedAt is { } open && time >= open) weight = 1;
        return 1 - (1 - RecorderMotion.PressPunchScale) * Math.Min(1, weight);
    }

    private static double? ScannedRing(IReadOnlyList<PointerClick> clicks, double time)
    {
        double? best = null;
        foreach (var click in clicks.Where(c => c.IsDown))
        {
            var elapsed = time - click.Time;
            if (!(elapsed >= 0 && elapsed <= RecorderMotion.RingDuration)) continue;
            best = Math.Min(best ?? elapsed / RecorderMotion.RingDuration, elapsed / RecorderMotion.RingDuration);
        }
        return best;
    }

    private static double ScannedAnchor(IReadOnlyList<PointerClick> clicks, double time)
    {
        double weight = 0;
        double? pressedAt = null;
        foreach (var click in clicks)
        {
            if (click.IsDown)
            {
                pressedAt = click.Time;
            }
            else if (pressedAt is { } down)
            {
                if (time >= down && time <= click.Time) return 1;
                pressedAt = null;
            }
            var distance = Math.Abs(time - click.Time);
            if (!(distance <= RecorderMotion.ClickAnchorWindow)) continue;
            weight = Math.Max(weight, RecorderMotion.Smoothstep(1 - distance / RecorderMotion.ClickAnchorWindow));
        }
        if (pressedAt is { } open && time >= open) return 1;
        return weight;
    }

    private static MotionFocusCluster[] Clusters() =>
        [.. RecorderMotion.FocusClusters([new PointD(0.1, 0.1), new PointD(0.11, 0.1), new PointD(0.9, 0.9)], 60, 2)];

    [Fact]
    public void TheCursorComparisonCoversALongRecordingAndABusyClickList()
    {
        var clicks = BusyClicks(out var last);
        Assert.True((int)((last + 1) * 60) > 5_000 && clicks.Count > 500);
    }

    [Fact]
    public void CarriedOrFreshEveryCursoredLookupAnswersWhatTheFullScanAnswered()
    {
        var clicks = BusyClicks(out var last);
        var clusters = Clusters();
        int punchCursor = 0, ringCursor = 0, anchorCursor = 0, focusCursor = 0;
        var frames = (int)((last + 1) * 60);
        for (var frame = 0; frame < frames; frame++)
        {
            var time = frame / 60.0;
            var punch = ScannedPunch(clicks, time);
            var ring = ScannedRing(clicks, time);
            var anchor = ScannedAnchor(clicks, time);
            Assert.Equal(punch, RecorderMotion.PressScale(time, clicks, ref punchCursor));
            Assert.Equal(ring, RecorderMotion.RingProgress(time, clicks, ref ringCursor));
            Assert.Equal(anchor, RecorderMotion.AnchorWeight(time, clicks, ref anchorCursor));
            Assert.Equal(RecorderMotion.Focus(time, clusters), RecorderMotion.Focus(time, clusters, ref focusCursor));
            Assert.Equal(punch, RecorderMotion.PressScale(time, clicks));
            Assert.Equal(ring, RecorderMotion.RingProgress(time, clicks));
            Assert.Equal(anchor, RecorderMotion.AnchorWeight(time, clicks));
        }
    }

    [Fact]
    public void TheCursorsOnlyEverMoveForward()
    {
        var clicks = BusyClicks(out var last);
        int punch = 0, ring = 0, anchor = 0;
        int previousPunch = 0, previousRing = 0, previousAnchor = 0;
        for (var frame = 0; frame < (int)((last + 1) * 60); frame += 3)
        {
            var time = frame / 60.0;
            RecorderMotion.PressScale(time, clicks, ref punch);
            RecorderMotion.RingProgress(time, clicks, ref ring);
            RecorderMotion.AnchorWeight(time, clicks, ref anchor);
            Assert.True(punch >= previousPunch && ring >= previousRing && anchor >= previousAnchor);
            Assert.True(punch <= clicks.Count && ring <= clicks.Count && anchor <= clicks.Count);
            (previousPunch, previousRing, previousAnchor) = (punch, ring, anchor);
        }
    }
}
