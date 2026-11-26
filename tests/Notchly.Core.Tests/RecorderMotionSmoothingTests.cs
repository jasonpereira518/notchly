// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the pointer smoothing, resampling, click anchoring and shake cases of upstream Tests/RecorderFeatureTests.swift
// ("Screen recorder motion"), plus property checks of the zero-phase filter.
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.Core.Tests;

/// <summary>Small builders and comparisons the recorder motion tests share.</summary>
internal static class MotionFixtures
{
    public static PointerClick Down(double time) => new(time, true);
    public static PointerClick Up(double time) => new(time, false);

    public static PointerSample At(double time, double x, double y, int shape = 0, bool visible = true) => new(time, x, y, shape, visible);

    public static void Near(double expected, double actual, double tolerance) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected} within {tolerance}, got {actual}");

    public static PointD[] Line(int count, double dx, double x0 = 0, double y = 0.5) =>
        Enumerable.Range(0, count).Select(i => new PointD(x0 + i * dx, y)).ToArray();

    /// <summary>Second differences squared: how rough a path is.</summary>
    public static double Roughness(IReadOnlyList<double> values)
    {
        double sum = 0;
        for (var i = 2; i < values.Count; i++)
        {
            var d = values[i] - 2 * values[i - 1] + values[i - 2];
            sum += d * d;
        }
        return sum;
    }

    /// <summary>A repeatable pseudo-random jitter in -1...1 (a linear congruential generator, so the tests never flake).</summary>
    public static double[] Jitter(int count, ulong seed)
    {
        var result = new double[count];
        for (var i = 0; i < count; i++)
        {
            seed = unchecked(seed * 6364136223846793005UL + 1442695040888963407UL);
            result[i] = ((seed >> 33) % 2001) / 1000.0 - 1;
        }
        return result;
    }
}

public class RecorderMotionSmoothingTests
{
    // MARK: one-pole coefficient

    [Fact]
    public void TheOnePoleCoefficientMatchesTheClosedFormAt60Fps() =>
        MotionFixtures.Near(0.18899, RecorderMotion.OnePoleAlpha(2, 1.0 / 60), 0.0001);

    [Fact]
    public void NoSmoothingAtAllPassesTheSignalStraightThrough() =>
        Assert.Equal(1, RecorderMotion.OnePoleAlpha(0, 1.0 / 60));

    [Theory]
    [InlineData(-1, 0.0166)]
    [InlineData(2, 0)]
    [InlineData(2, -0.01)]
    [InlineData(double.NaN, 0.0166)]
    [InlineData(2, double.NaN)]
    public void ANonsenseCutoffOrStepPassesTheSignalThrough(double cutoff, double dt) =>
        Assert.Equal(1, RecorderMotion.OnePoleAlpha(cutoff, dt));

    [Fact]
    public void TheCoefficientIsTheExponentialFormExactly()
    {
        var alpha = RecorderMotion.OnePoleAlpha(4, 0.01);
        Assert.Equal(1 - Math.Exp(-2 * Math.PI * 4 * 0.01), alpha, 12);
    }

    [Fact]
    public void AHigherCutoffGivesALargerCoefficient() =>
        Assert.True(RecorderMotion.OnePoleAlpha(4, 1.0 / 60) > RecorderMotion.OnePoleAlpha(1.2, 1.0 / 60));

    [Fact]
    public void TheWideningFactorIsOneOverTheRootOfRootTwoMinusOne()
    {
        MotionFixtures.Near(1 / Math.Sqrt(Math.Sqrt(2) - 1), RecorderMotion.FiltfiltWidening, 1e-8);
        Assert.Equal(1.553773974, RecorderMotion.FiltfiltWidening);
    }

    // MARK: presets

    [Theory]
    [InlineData(PointerSmoothing.Off, 0)]
    [InlineData(PointerSmoothing.Light, 4.0)]
    [InlineData(PointerSmoothing.Smooth, 2.0)]
    [InlineData(PointerSmoothing.Cinematic, 1.2)]
    public void EachPresetHasItsUpstreamCutoff(PointerSmoothing smoothing, double hertz) =>
        Assert.Equal(hertz, RecorderMotion.Cutoff(smoothing));

    [Theory]
    [InlineData("off", PointerSmoothing.Off)]
    [InlineData("light", PointerSmoothing.Light)]
    [InlineData("smooth", PointerSmoothing.Smooth)]
    [InlineData("cinematic", PointerSmoothing.Cinematic)]
    [InlineData(null, PointerSmoothing.Smooth)]
    [InlineData("", PointerSmoothing.Smooth)]
    [InlineData("OFF", PointerSmoothing.Smooth)]
    [InlineData("gentle", PointerSmoothing.Smooth)]
    public void AnUnknownPresetFallsBackToTheDefault(string? raw, PointerSmoothing expected) =>
        Assert.Equal(expected, RecorderMotion.SanitizedSmoothing(raw));

    [Fact]
    public void ACalmerPresetHasALowerCutoff() =>
        Assert.True(RecorderMotion.Cutoff(PointerSmoothing.Cinematic) < RecorderMotion.Cutoff(PointerSmoothing.Smooth)
            && RecorderMotion.Cutoff(PointerSmoothing.Smooth) < RecorderMotion.Cutoff(PointerSmoothing.Light));

    // MARK: filtfilt on a step (the hardest case: a causal filter lands late, forward and backward lands on time)

    private static double[] Step() => Enumerable.Range(0, 120).Select(i => i < 60 ? 0.0 : 1.0).ToArray();

    [Fact]
    public void SmoothingReturnsAsManySamplesAsItWasGiven() =>
        Assert.Equal(120, RecorderMotion.Filtfilt(Step(), 0.28).Length);

    [Fact]
    public void TheSmoothedStepCrossesHalfwayAtTheStepNotAfterIt() =>
        MotionFixtures.Near(0.5, RecorderMotion.Filtfilt(Step(), 0.28)[59], 0.2);

    [Fact]
    public void ThePaddedEndsAreNotDraggedTowardTheMiddleOfTheClip()
    {
        var filtered = RecorderMotion.Filtfilt(Step(), 0.28);
        Assert.True(filtered[0] < 0.02 && filtered[119] > 0.98);
    }

    [Fact]
    public void SmoothingAStepNeverOvershootsOrRings()
    {
        var filtered = RecorderMotion.Filtfilt(Step(), 0.28);
        for (var i = 1; i < filtered.Length; i++) Assert.True(filtered[i] >= filtered[i - 1] - 1e-9);
        Assert.All(filtered, v => Assert.InRange(v, -1e-9, 1 + 1e-9));
    }

    [Fact]
    public void TheSmoothedStepIsSymmetricAboutTheStep()
    {
        var filtered = RecorderMotion.Filtfilt(Step(), 0.28);
        // Zero phase: the response before the step mirrors the response after it.
        for (var k = 1; k < 20; k++) MotionFixtures.Near(1, filtered[59 - k] + filtered[60 + k], 1e-9);
    }

    // MARK: filtfilt properties

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.28)]
    [InlineData(0.6)]
    public void AConstantSignalStaysConstant(double alpha) =>
        Assert.All(RecorderMotion.Filtfilt(Enumerable.Repeat(0.37, 90).ToArray(), alpha), v => MotionFixtures.Near(0.37, v, 1e-12));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-0.5)]
    [InlineData(1.5)]
    [InlineData(double.NaN)]
    public void AnUnusableCoefficientReturnsTheInputUnchanged(double alpha)
    {
        double[] input = [0, 1, 0.5, 2];
        Assert.Equal(input, RecorderMotion.Filtfilt(input, alpha));
    }

    [Fact]
    public void ZeroOrOneValuesAreReturnedAsTheyAre()
    {
        Assert.Empty(RecorderMotion.Filtfilt([], 0.3));
        Assert.Equal([0.7], RecorderMotion.Filtfilt([0.7], 0.3));
    }

    [Fact]
    public void FiltfiltReturnsACopyNotTheInput()
    {
        double[] input = [0, 1, 0, 1, 0, 1];
        var output = RecorderMotion.Filtfilt(input, 0.3);
        Assert.NotSame(input, output);
        Assert.Equal([0, 1, 0, 1, 0, 1], input);
    }

    [Fact]
    public void ASmoothedStraightConstantSpeedPathHasNoLagAtTheMiddle()
    {
        // A causal one-pole lags a ramp by slope * (1 - a) / a samples; forward then backward cancels that exactly in the interior.
        var ramp = Enumerable.Range(0, 800).Select(i => i * 0.001).ToArray();
        var smoothed = RecorderMotion.Filtfilt(ramp, 0.12);
        for (var i = 300; i < 500; i += 25) MotionFixtures.Near(ramp[i], smoothed[i], 1e-6);
    }

    [Theory]
    [InlineData(PointerSmoothing.Light)]
    [InlineData(PointerSmoothing.Smooth)]
    [InlineData(PointerSmoothing.Cinematic)]
    public void ASmoothedPresetPathStaysCloseToAStraightRawPathInTheMiddle(PointerSmoothing smoothing)
    {
        var raw = MotionFixtures.Line(600, 0.0012, 0.1);
        var smoothed = RecorderMotion.SmoothedPath(raw, smoothing, 60);
        MotionFixtures.Near(raw[300].X, smoothed[300].X, 1e-4);
        MotionFixtures.Near(0.5, smoothed[300].Y, 1e-12);
    }

    [Fact]
    public void SmoothingIsLinear()
    {
        var a = MotionFixtures.Jitter(200, 1);
        var b = MotionFixtures.Jitter(200, 2);
        var sum = a.Zip(b, (x, y) => x + y).ToArray();
        var lhs = RecorderMotion.Filtfilt(sum, 0.2);
        var fa = RecorderMotion.Filtfilt(a, 0.2);
        var fb = RecorderMotion.Filtfilt(b, 0.2);
        for (var i = 0; i < sum.Length; i++) MotionFixtures.Near(fa[i] + fb[i], lhs[i], 1e-9);
    }

    [Fact]
    public void SmoothingStaysInsideTheRangeOfTheInput()
    {
        var noise = MotionFixtures.Jitter(300, 7).Select(v => 0.5 + v * 0.3).ToArray();
        var smoothed = RecorderMotion.Filtfilt(noise, 0.1);
        Assert.All(smoothed, v => Assert.InRange(v, noise.Min() - 1e-9, noise.Max() + 1e-9));
    }

    [Fact]
    public void SmoothingNoiseMakesThePathCalmer()
    {
        var noise = MotionFixtures.Jitter(300, 11);
        Assert.True(MotionFixtures.Roughness(RecorderMotion.Filtfilt(noise, 0.1)) < MotionFixtures.Roughness(noise) / 100);
    }

    // MARK: smoothed path

    [Fact]
    public void OffReturnsTheInputPoints()
    {
        PointD[] points = [new(0.1, 0.2), new(0.5, 0.9), new(0.3, 0.3)];
        Assert.Equal(points, RecorderMotion.SmoothedPath(points, PointerSmoothing.Off, 60));
    }

    [Theory]
    [InlineData(PointerSmoothing.Light)]
    [InlineData(PointerSmoothing.Smooth)]
    [InlineData(PointerSmoothing.Cinematic)]
    public void AFewPointsAreNotSmoothedToNothing(PointerSmoothing smoothing)
    {
        Assert.Empty(RecorderMotion.SmoothedPath([], smoothing, 60));
        PointD[] one = [new(0.4, 0.6)];
        Assert.Equal(one, RecorderMotion.SmoothedPath(one, smoothing, 60));
    }

    [Theory]
    [InlineData(PointerSmoothing.Light)]
    [InlineData(PointerSmoothing.Smooth)]
    [InlineData(PointerSmoothing.Cinematic)]
    public void SmoothingKeepsTheNumberOfFramesAndTheEndsOfAParkedPath(PointerSmoothing smoothing)
    {
        // Parked at both ends with a move between: the ends have nothing to be dragged toward, so they stay put.
        var raw = new PointD[400];
        for (var i = 0; i < raw.Length; i++) raw[i] = new PointD(0.2 + 0.6 * MotionSmoothStep((i - 150) / 100.0), 0.3);
        var smoothed = RecorderMotion.SmoothedPath(raw, smoothing, 60);
        Assert.Equal(raw.Length, smoothed.Length);
        MotionFixtures.Near(raw[0].X, smoothed[0].X, 1e-3);
        MotionFixtures.Near(raw[^1].X, smoothed[^1].X, 1e-3);
        MotionFixtures.Near(0.3, smoothed[0].Y, 1e-12);
    }

    private static double MotionSmoothStep(double t) => RecorderMotion.Smoothstep(t);

    [Fact]
    public void ACalmerPresetMakesAJitteringPathSmoother()
    {
        var noise = MotionFixtures.Jitter(400, 21);
        var raw = noise.Select((v, i) => new PointD(0.5 + v * 0.02, 0.5)).ToArray();
        double Rough(PointerSmoothing s) => MotionFixtures.Roughness(RecorderMotion.SmoothedPath(raw, s, 60).Select(p => p.X).ToArray());
        var rawRough = MotionFixtures.Roughness(raw.Select(p => p.X).ToArray());
        Assert.True(Rough(PointerSmoothing.Light) < rawRough);
        Assert.True(Rough(PointerSmoothing.Smooth) < Rough(PointerSmoothing.Light));
        Assert.True(Rough(PointerSmoothing.Cinematic) < Rough(PointerSmoothing.Smooth));
    }

    [Fact]
    public void XAndYAreSmoothedIndependently()
    {
        var raw = Enumerable.Range(0, 200).Select(i => new PointD(i < 100 ? 0.2 : 0.8, 0.5)).ToArray();
        var smoothed = RecorderMotion.SmoothedPath(raw, PointerSmoothing.Smooth, 60);
        Assert.All(smoothed, p => MotionFixtures.Near(0.5, p.Y, 1e-12));
        Assert.Contains(smoothed, p => p.X > 0.25 && p.X < 0.75);
    }

    [Fact]
    public void TheSameSmoothingAtADifferentFrameRateChangesTheCoefficientNotTheCutoff()
    {
        // The corner frequency is fixed in hertz, so a step takes about as long in seconds at any frame rate.
        double HalfwaySeconds(int fps)
        {
            var raw = Enumerable.Range(0, fps * 6).Select(i => new PointD(i < fps * 3 ? 0 : 1, 0)).ToArray();
            var smoothed = RecorderMotion.SmoothedPath(raw, PointerSmoothing.Smooth, fps);
            return Array.FindIndex(smoothed, p => p.X >= 0.5) / (double)fps;
        }
        MotionFixtures.Near(HalfwaySeconds(30), HalfwaySeconds(60), 0.05);
    }

    // MARK: resampling

    [Fact]
    public void TheTrackIsResampledOntoTheOutputGrid()
    {
        var uniform = RecorderMotion.Resampled([MotionFixtures.At(0, 0, 0), MotionFixtures.At(1, 1, 1)], 10, 1);
        Assert.Equal(10, uniform.Length);
        MotionFixtures.Near(0.5, uniform[5].X, 0.01);
    }

    [Fact]
    public void AnEmptyTrackStillYieldsAFullGridInsteadOfCrashing() =>
        Assert.Equal(10, RecorderMotion.Resampled([], 10, 1).Length);

    [Fact]
    public void AnEmptyTrackResamplesToTheOrigin() =>
        Assert.All(RecorderMotion.Resampled([], 10, 1), p => Assert.Equal(new PointD(0, 0), p));

    [Fact]
    public void ASingleSampleHoldsEverywhere() =>
        Assert.All(RecorderMotion.Resampled([MotionFixtures.At(0.4, 0.3, 0.7)], 30, 2), p => Assert.Equal(new PointD(0.3, 0.7), p));

    [Fact]
    public void PositionsBetweenSamplesAreInterpolatedInTime()
    {
        var path = RecorderMotion.Resampled([MotionFixtures.At(0, 0, 1), MotionFixtures.At(2, 1, 0)], 10, 2);
        for (var i = 0; i < path.Length; i++)
        {
            MotionFixtures.Near(i / 20.0, path[i].X, 1e-9);
            MotionFixtures.Near(1 - i / 20.0, path[i].Y, 1e-9);
        }
    }

    [Fact]
    public void FramesBeforeTheFirstSampleHoldItAndFramesAfterTheLastHoldTheLast()
    {
        var path = RecorderMotion.Resampled([MotionFixtures.At(0.5, 0.2, 0.2), MotionFixtures.At(1, 0.8, 0.8)], 10, 2);
        Assert.Equal(new PointD(0.2, 0.2), path[0]);
        Assert.Equal(new PointD(0.2, 0.2), path[4]);
        Assert.Equal(new PointD(0.8, 0.8), path[10]);
        Assert.Equal(new PointD(0.8, 0.8), path[19]);
    }

    [Fact]
    public void TwoSamplesAtTheSameTimeDoNotDivideByZero()
    {
        var path = RecorderMotion.Resampled([MotionFixtures.At(0, 0.1, 0.1), MotionFixtures.At(0.5, 0.2, 0.2), MotionFixtures.At(0.5, 0.9, 0.9), MotionFixtures.At(1, 1, 1)], 10, 1);
        Assert.All(path, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    }

    [Theory]
    [InlineData(1, 10, 10)]
    [InlineData(1.5, 10, 15)]
    [InlineData(0.04, 10, 1)]
    [InlineData(2.54, 60, 152)]
    [InlineData(0, 60, 1)]
    [InlineData(-3, 60, 1)]
    [InlineData(double.NaN, 60, 1)]
    [InlineData(double.PositiveInfinity, 60, 1)]
    [InlineData(2, 0, 2)]
    [InlineData(2, -5, 2)]
    public void TheGridHasOneFramePerTickAndNeverFewerThanOne(double duration, int frameRate, int expected)
    {
        Assert.Equal(expected, RecorderMotion.FrameCount(duration, frameRate));
        Assert.Equal(expected, RecorderMotion.Resampled([], frameRate, duration).Length);
    }

    [Fact]
    public void ARoundedHalfFrameGoesUpLikeUpstream() =>
        Assert.Equal(3, RecorderMotion.FrameCount(0.25, 10));

    [Fact]
    public void ResamplingIsDeterministic()
    {
        PointerSample[] samples = [MotionFixtures.At(0, 0.1, 0.9), MotionFixtures.At(0.7, 0.4, 0.2), MotionFixtures.At(1.9, 0.8, 0.8)];
        Assert.Equal(RecorderMotion.Resampled(samples, 60, 2), RecorderMotion.Resampled(samples, 60, 2));
    }

    [Fact]
    public void PositionAtInterpolatesAndHoldsAtBothEnds()
    {
        PointerSample[] samples = [MotionFixtures.At(1, 0.2, 0.4), MotionFixtures.At(3, 0.6, 0.0)];
        Assert.Equal(new PointD(0.2, 0.4), RecorderMotion.PositionAt(samples, 0));
        Assert.Equal(new PointD(0.6, 0.0), RecorderMotion.PositionAt(samples, 9));
        var middle = RecorderMotion.PositionAt(samples, 2);
        MotionFixtures.Near(0.4, middle.X, 1e-12);
        MotionFixtures.Near(0.2, middle.Y, 1e-12);
    }

    [Fact]
    public void PositionAtWithNoTrackIsTheMiddleOfTheFrame()
    {
        Assert.Equal(new PointD(0.5, 0.5), RecorderMotion.PositionAt([], 3));
        Assert.Equal(new PointD(0.1, 0.2), RecorderMotion.PositionAt([MotionFixtures.At(5, 0.1, 0.2)], 1));
    }

    [Fact]
    public void PositionAtFindsTheRightSpanAmongMany()
    {
        var samples = Enumerable.Range(0, 101).Select(i => MotionFixtures.At(i * 0.1, i * 0.01, 1 - i * 0.01)).ToArray();
        for (var t = 0.05; t < 10; t += 0.37)
        {
            var at = RecorderMotion.PositionAt(samples, t);
            MotionFixtures.Near(t / 10, at.X, 1e-9);
            MotionFixtures.Near(1 - t / 10, at.Y, 1e-9);
        }
    }

    // MARK: visibility and shapes

    [Fact]
    public void AStretchWhereTheSystemHidTheCursorStaysHiddenInTheVideo()
    {
        PointerSample[] samples = [MotionFixtures.At(0, 0, 0), MotionFixtures.At(1, 0, 0, 0, false)];
        Assert.Equal([true, true, true, true, false, false, false, false], RecorderMotion.ResampledVisibility(samples, 4, 2));
    }

    [Fact]
    public void NoTrackMeansAVisiblePointerEverywhere() =>
        Assert.Equal(new[] { true, true, true }, RecorderMotion.ResampledVisibility([], 3, 1));

    [Fact]
    public void VisibilityComesBackWhenTheSystemShowsThePointerAgain()
    {
        PointerSample[] samples = [MotionFixtures.At(0, 0, 0, 0, false), MotionFixtures.At(0.5, 0, 0, 0, true)];
        Assert.Equal([false, false, true, true], RecorderMotion.ResampledVisibility(samples, 4, 1));
    }

    [Fact]
    public void ShapesAreNearestInTimeAndNeverInterpolated()
    {
        PointerSample[] samples = [MotionFixtures.At(0, 0, 0, 0), MotionFixtures.At(0.5, 0, 0, 1), MotionFixtures.At(0.75, 0, 0, 2)];
        Assert.Equal([0, 0, 0, 0, 1, 1, 2, 2], RecorderMotion.ResampledShapes(samples, 8, 1));
    }

    [Fact]
    public void NoTrackMeansTheArrowEverywhere() =>
        Assert.Equal([0, 0, 0, 0], RecorderMotion.ResampledShapes([], 4, 1));

    [Fact]
    public void ShapeAndVisibilityGridsAreAsLongAsThePointGrid()
    {
        PointerSample[] samples = [MotionFixtures.At(0, 0, 0), MotionFixtures.At(1, 1, 1)];
        var count = RecorderMotion.Resampled(samples, 24, 3.5).Length;
        Assert.Equal(count, RecorderMotion.ResampledShapes(samples, 24, 3.5).Length);
        Assert.Equal(count, RecorderMotion.ResampledVisibility(samples, 24, 3.5).Length);
    }

    // MARK: click anchoring

    private static readonly PointerClick[] Clicks = [MotionFixtures.Down(1.0), MotionFixtures.Up(1.3)];

    [Fact]
    public void AtTheMomentOfThePressThePointerIsExactlyWhereItReallyWas() =>
        Assert.Equal(1, RecorderMotion.AnchorWeight(1.0, Clicks));

    [Fact]
    public void ThroughADragThePointerTracksTheTruthOrWhatIsDraggedComesLoose() =>
        Assert.Equal(1, RecorderMotion.AnchorWeight(1.15, Clicks));

    [Fact]
    public void FarFromAClickTheSmoothedPathIsUsedAsItIs()
    {
        Assert.Equal(0, RecorderMotion.AnchorWeight(0.5, Clicks));
        Assert.Equal(0, RecorderMotion.AnchorWeight(2.0, Clicks));
    }

    [Fact]
    public void TheBlendBackToTheTruthEasesInRatherThanSnapping()
    {
        var weight = RecorderMotion.AnchorWeight(0.94, Clicks);
        Assert.True(weight > 0 && weight < 1);
    }

    [Fact]
    public void TheBlendEasesOutAfterTheRelease()
    {
        var weight = RecorderMotion.AnchorWeight(1.3 + 0.06, Clicks);
        MotionFixtures.Near(0.5, weight, 1e-9);
    }

    [Fact]
    public void TheBlendStartsExactlyOneWindowBeforeAPress()
    {
        Assert.Equal(0, RecorderMotion.AnchorWeight(1.0 - RecorderMotion.ClickAnchorWindow, Clicks));
        Assert.True(RecorderMotion.AnchorWeight(1.0 - RecorderMotion.ClickAnchorWindow + 0.01, Clicks) > 0);
    }

    [Fact]
    public void ARecordingThatEndedMidDragKeepsTrackingToTheEnd() =>
        Assert.Equal(1, RecorderMotion.AnchorWeight(5.0, [MotionFixtures.Down(2.0)]));

    [Fact]
    public void NoClicksNeverAnchor() => Assert.Equal(0, RecorderMotion.AnchorWeight(3, []));

    [Fact]
    public void TheWeightNeverLeavesZeroToOne()
    {
        PointerClick[] clicks = [MotionFixtures.Down(1), MotionFixtures.Up(1.05), MotionFixtures.Down(1.1), MotionFixtures.Up(1.4), MotionFixtures.Down(3)];
        for (var t = 0.0; t < 5; t += 0.013) Assert.InRange(RecorderMotion.AnchorWeight(t, clicks), 0, 1);
    }

    [Fact]
    public void AnchoringPullsTheSmoothedPathBackToTheRawOneAtAPress()
    {
        // A corner right at the press: the low-pass rounds it, the anchor must not.
        var raw = Enumerable.Range(0, 120).Select(f => new PointD(f < 60 ? 0.2 : 0.2 + (f - 60) * 0.01, 0.5)).ToArray();
        var smoothed = RecorderMotion.SmoothedPath(raw, PointerSmoothing.Cinematic, 60);
        Assert.NotEqual(raw[60], smoothed[60]);
        var anchored = RecorderMotion.Anchored(smoothed, raw, [MotionFixtures.Down(1), MotionFixtures.Up(1.2)], 60);
        MotionFixtures.Near(raw[60].X, anchored[60].X, 1e-12);
        MotionFixtures.Near(raw[66].X, anchored[66].X, 1e-12);
        Assert.Equal(smoothed[10], anchored[10]);
    }

    [Fact]
    public void AnchoringWithNoClicksChangesNothing()
    {
        var smoothed = MotionFixtures.Line(30, 0.01);
        var raw = MotionFixtures.Line(30, 0.02);
        Assert.Equal(smoothed, RecorderMotion.Anchored(smoothed, raw, [], 60));
    }

    [Fact]
    public void AnchoringTwoPathsOfDifferentLengthChangesNothing()
    {
        var smoothed = MotionFixtures.Line(30, 0.01);
        Assert.Equal(smoothed, RecorderMotion.Anchored(smoothed, MotionFixtures.Line(29, 0.02), [MotionFixtures.Down(0.1)], 60));
    }

    [Fact]
    public void AnchoringBlendsInTheWindowBeforeAPressAndIsSmoothAtTheEdge()
    {
        var smoothed = Enumerable.Repeat(new PointD(0, 0), 120).ToArray();
        var raw = Enumerable.Repeat(new PointD(1, 1), 120).ToArray();
        var anchored = RecorderMotion.Anchored(smoothed, raw, [MotionFixtures.Down(1), MotionFixtures.Up(1.1)], 60);
        Assert.Equal(new PointD(0, 0), anchored[30]);
        MotionFixtures.Near(1, anchored[60].X, 1e-12);
        Assert.InRange(anchored[56].X, 0.001, 0.999);
        for (var f = 53; f < 60; f++) Assert.True(anchored[f + 1].X >= anchored[f].X);
    }

    [Fact]
    public void ACarriedCursorGivesWhatAFreshScanGives()
    {
        PointerClick[] clicks = [MotionFixtures.Down(0.5), MotionFixtures.Up(0.9), MotionFixtures.Down(2), MotionFixtures.Up(2.05), MotionFixtures.Down(4)];
        var cursor = 0;
        for (var f = 0; f < 400; f++)
        {
            var t = f / 60.0;
            Assert.Equal(RecorderMotion.AnchorWeight(t, clicks), RecorderMotion.AnchorWeight(t, clicks, ref cursor));
        }
    }

    // MARK: shaking

    private static PointD[] Shake(int count, double amplitude) =>
        Enumerable.Range(0, count).Select(i => new PointD(0.5 + (i % 2 == 0 ? amplitude : -amplitude), 0.5)).ToArray();

    [Fact]
    public void ShakingTheMouseToFindThePointerIsDetected() =>
        Assert.True(RecorderMotion.IsShaking(Shake(60, 0.02), 30, 60));

    [Fact]
    public void ASteadyGlideIsNotAShake() =>
        Assert.False(RecorderMotion.IsShaking(MotionFixtures.Line(60, 0.01), 30, 60));

    [Fact]
    public void ATinyWobbleIsNoiseNotAGesture() =>
        Assert.False(RecorderMotion.IsShaking(Shake(60, 0.001), 30, 60));

    [Fact]
    public void ATooShortWindowCannotBeAShake()
    {
        Assert.False(RecorderMotion.IsShaking(Shake(3, 0.05), 1, 60));
        Assert.False(RecorderMotion.IsShaking([], 0, 60));
    }

    [Fact]
    public void ThePointsAroundTheEdgeOfAShakeAreStillJudgedOnTheirOwnWindow()
    {
        var points = MotionFixtures.Line(80, 0.005).Concat(Shake(40, 0.03)).ToArray();
        Assert.False(RecorderMotion.IsShaking(points, 10, 60));
        Assert.True(RecorderMotion.IsShaking(points, 100, 60));
    }

    [Fact]
    public void AtLeastThreeReversalsAreNeeded()
    {
        // Two reversals inside the window (right, left, right) are a stroke, not a shake.
        PointD[] points = [new(0.4, 0.5), new(0.5, 0.5), new(0.4, 0.5), new(0.5, 0.5), new(0.55, 0.5), new(0.6, 0.5), new(0.65, 0.5)];
        Assert.False(RecorderMotion.IsShaking(points, 3, 60));
    }

    [Fact]
    public void ShakeConstantsAreUpstreams()
    {
        Assert.Equal(0.1, RecorderMotion.ShakeWindow);
        Assert.Equal(0.015, RecorderMotion.ShakeDistance);
        Assert.Equal(3, RecorderMotion.ShakeReversals);
    }

    [Fact]
    public void AVerticalOnlyJitterHasNoHorizontalReversalsAndIsNotAShake()
    {
        var points = Enumerable.Range(0, 60).Select(i => new PointD(0.5, 0.5 + (i % 2 == 0 ? 0.03 : -0.03))).ToArray();
        Assert.False(RecorderMotion.IsShaking(points, 30, 60));
    }

    // MARK: easing

    [Fact]
    public void TheEasingRunsFromNothingToEverythingThroughTheMiddle()
    {
        Assert.Equal(0, RecorderMotion.Smoothstep(0));
        Assert.Equal(1, RecorderMotion.Smoothstep(1));
        Assert.Equal(0.5, RecorderMotion.Smoothstep(0.5));
        Assert.Equal(0.5, RecorderMotion.Smootherstep(0.5));
    }

    [Theory]
    [InlineData(-4, 0)]
    [InlineData(9, 1)]
    [InlineData(double.NegativeInfinity, 0)]
    [InlineData(double.PositiveInfinity, 1)]
    [InlineData(double.NaN, 0)]
    public void EasingOutsideItsRangeIsClampedInsteadOfExploding(double t, double expected)
    {
        Assert.Equal(expected, RecorderMotion.Smootherstep(t));
        Assert.Equal(expected, RecorderMotion.Smoothstep(t));
    }

    [Fact]
    public void BothEasingsAreMonotonicOnTheUnitInterval()
    {
        var previousSmooth = 0.0;
        var previousSmoother = 0.0;
        for (var t = 0.0; t <= 1.0001; t += 0.01)
        {
            Assert.True(RecorderMotion.Smoothstep(t) >= previousSmooth);
            Assert.True(RecorderMotion.Smootherstep(t) >= previousSmoother);
            previousSmooth = RecorderMotion.Smoothstep(t);
            previousSmoother = RecorderMotion.Smootherstep(t);
        }
    }

    [Fact]
    public void SmootherstepIsFlatterAtTheEndsThanSmoothstep() =>
        Assert.True(RecorderMotion.Smootherstep(0.1) < RecorderMotion.Smoothstep(0.1));

    [Fact]
    public void BothEasingsAreAntisymmetricAboutTheMiddle()
    {
        for (var t = 0.0; t <= 1; t += 0.05)
        {
            MotionFixtures.Near(1, RecorderMotion.Smoothstep(t) + RecorderMotion.Smoothstep(1 - t), 1e-12);
            MotionFixtures.Near(1, RecorderMotion.Smootherstep(t) + RecorderMotion.Smootherstep(1 - t), 1e-12);
        }
    }
}
