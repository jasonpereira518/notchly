// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for the GIF sizing and timing rules (upstream RecorderSupport.swift gifFrameCount / gifOutputSize / sanitizedGIFFrameRate,
// RecorderFastGIFWriter.swift's batch size and canvas limits, RecorderGIFWriter.swift's cumulative clock; ports of the GIF cases in
// upstream Tests/RecorderFeatureTests.swift, RecorderExportSpeedTests.swift and RecorderFastGIFWriterTests.swift) and for the export
// frame clock that decides which moment of the recording each picture shows.
using Notchly.Core.Recorder;
using Xunit;

namespace Notchly.Core.Tests;

public class RecorderGifSizingTests
{
    // MARK: Frame count

    [Theory]
    [InlineData(10.0, 12, 120)]
    [InlineData(120.0, 12, 1440)]
    [InlineData(1.0, 12, 12)]
    [InlineData(0.01, 12, 1)]
    [InlineData(0.083, 12, 1)]
    [InlineData(0.084, 12, 1)]
    [InlineData(0.17, 12, 2)]
    [InlineData(30.0, 15, 450)]
    [InlineData(2.5, 8, 20)]
    [InlineData(6.4, 12, 76)]
    public void AClipHasItsWholeFramesAndAtLeastOne(double duration, int fps, int expected)
    {
        Assert.Equal(expected, GifSizing.FrameCount(duration, fps));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.MaxValue)]
    public void AnUnusableDurationHasNoFrames(double duration)
    {
        Assert.Equal(0, GifSizing.FrameCount(duration, 12));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void AnUnusableRateHasNoFrames(int fps)
    {
        Assert.Equal(0, GifSizing.FrameCount(10, fps));
    }

    [Fact]
    public void SpeedScaledGifSamplingMatchesUpstreamsSpeedTests()
    {
        // 30 s at 2x is 15 s of output: 180 frames at 12 fps. 20 s at 0.5x is 40 s: 480 frames. 10 s at 2x is 5 s: 60 frames.
        Assert.Equal(180, GifSizing.FrameCount(30 / 2.0, 12));
        Assert.Equal(480, GifSizing.FrameCount(20 / 0.5, 12));
        Assert.Equal(60, GifSizing.FrameCount(10 / 2.0, 12));
        Assert.Equal(0, GifSizing.FrameCount(0 / 4.0, 12));
    }

    // MARK: Frame rate and scale

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    [InlineData(12, 12)]
    [InlineData(15, 15)]
    [InlineData(24, 24)]
    [InlineData(50, 50)]
    [InlineData(51, 12)]
    [InlineData(99, 12)]
    [InlineData(0, 12)]
    [InlineData(-4, 12)]
    public void AStoredFrameRateIsKeptWithinOneToFifty(int raw, int expected)
    {
        Assert.Equal(expected, GifSizing.SanitizedFrameRate(raw));
    }

    [Theory]
    [InlineData(75, 75)]
    [InlineData(1, 1)]
    [InlineData(100, 100)]
    [InlineData(0, 75)]
    [InlineData(101, 75)]
    [InlineData(-1, 75)]
    public void AStoredScaleIsKeptWithinOneToOneHundred(int raw, int expected)
    {
        Assert.Equal(expected, GifSizing.SanitizedScalePercent(raw));
    }

    [Fact]
    public void TheFrameRatesOfferedAreEightTwelveAndFifteen()
    {
        Assert.Equal(new[] { 8, 12, 15 }, GifSizing.FrameRates);
        Assert.Equal(12, GifSizing.DefaultFrameRate);
    }

    // MARK: Output size

    [Fact]
    public void TheDefaultScaleIsSeventyFivePercent()
    {
        Assert.Equal(75, GifSizing.DefaultScalePercent);
        Assert.Equal((1440, 900), GifSizing.OutputSize(1920, 1200));
    }

    [Theory]
    [InlineData(1920, 1080, 100, 1920, 1080)]
    [InlineData(1920, 1080, 50, 960, 540)]
    [InlineData(1920, 1080, 75, 1440, 810)]
    [InlineData(1001, 603, 100, 1000, 602)]
    [InlineData(1920, 1080, 33, 632, 356)]
    [InlineData(1920, 1080, 1, 56, 32)]
    [InlineData(2940, 1912, 20, 588, 382)]
    public void AScalePercentShrinksBothSidesAndMakesThemEven(double w, double h, int percent, int ew, int eh)
    {
        Assert.Equal((ew, eh), GifSizing.OutputSize(w, h, percent));
    }

    [Theory]
    [InlineData(200, 100, 1, 64, 32)]
    [InlineData(100, 200, 1, 32, 64)]
    [InlineData(64, 64, 10, 32, 32)]
    [InlineData(40, 40, 50, 32, 32)]
    public void TheShortSideNeverShrinksBelowThirtyTwo(double w, double h, int percent, int ew, int eh)
    {
        var (width, height) = GifSizing.OutputSize(w, h, percent);
        Assert.Equal((ew, eh), (width, height));
        Assert.True(Math.Min(width, height) >= 32);
    }

    [Fact]
    public void AGifIsNeverLargerThanItsSource()
    {
        var (w, h) = GifSizing.OutputSize(80, 60, 100);
        Assert.Equal((80, 60), (w, h));
        // A source smaller than the minimum is raised to it: the evening floors at 32 whatever the scale.
        Assert.Equal((32, 32), GifSizing.OutputSize(20, 20, 100));
    }

    [Fact]
    public void ScalePercentOutsideTheRangeIsHeldInside()
    {
        Assert.Equal(GifSizing.OutputSize(1000, 800, 100), GifSizing.OutputSize(1000, 800, 500));
        Assert.Equal(GifSizing.OutputSize(1000, 800, 1), GifSizing.OutputSize(1000, 800, -20));
    }

    [Fact]
    public void ADegenerateSourceStillGivesAnEvenSize()
    {
        Assert.Equal((32, 32), GifSizing.OutputSize(0, 0, 75));
        Assert.Equal((32, 100), GifSizing.OutputSize(double.NaN, 100, 75));
    }

    [Theory]
    [InlineData(32.0, 32)]
    [InlineData(33.9, 32)]
    [InlineData(34.0, 34)]
    [InlineData(35.0, 34)]
    [InlineData(7.0, 32)]
    [InlineData(-3.0, 32)]
    [InlineData(double.NaN, 32)]
    [InlineData(double.PositiveInfinity, 32)]
    [InlineData(1001.7, 1000)]
    public void ASideIsRoundedDownToEvenAndNotBelowThirtyTwo(double value, int expected)
    {
        Assert.Equal(expected, GifSizing.EvenSide(value));
    }

    [Fact]
    public void AnAbsurdlyLargeSideDoesNotOverflow()
    {
        Assert.True(GifSizing.EvenSide(1e30) % 2 == 0);
        Assert.True(GifSizing.EvenSide(1e30) > 0);
    }

    // MARK: Legacy presets

    [Theory]
    [InlineData(GifSizePreset.Small, 420)]
    [InlineData(GifSizePreset.Medium, 600)]
    [InlineData(GifSizePreset.Large, 800)]
    public void ThePresetLongEdgesAreFourTwentySixHundredAndEightHundred(GifSizePreset preset, int edge)
    {
        Assert.Equal(edge, GifSizing.LongEdge(preset));
    }

    [Fact]
    public void ARetinaScreenShrinksToTheMediumPresetsLongEdge()
    {
        // Port of upstream's size test: 2940 x 1912 at medium.
        var (w, h) = GifSizing.OutputSize(2940, 1912, GifSizePreset.Medium);
        Assert.True(Math.Max(w, h) <= 600);
        Assert.True(w % 2 == 0 && h % 2 == 0);
        Assert.Equal((600, 390), (w, h));
    }

    [Fact]
    public void ASmallSourceIsNotEnlargedByAPreset()
    {
        // Port of upstream's check that 200 x 120 stays at its own size under .large.
        Assert.Equal((200, 120), GifSizing.OutputSize(200, 120, GifSizePreset.Large));
    }

    [Theory]
    [InlineData(1000, 2000, GifSizePreset.Small, 210, 420)]
    [InlineData(2000, 1000, GifSizePreset.Large, 800, 400)]
    [InlineData(1920, 1080, GifSizePreset.Small, 420, 236)]
    public void APresetShrinksTheLongEdgeAndKeepsTheAspect(double w, double h, GifSizePreset preset, int ew, int eh)
    {
        Assert.Equal((ew, eh), GifSizing.OutputSize(w, h, preset));
    }

    [Fact]
    public void AnEmptySourceUnderAPresetIsASquareOfItsLongEdge()
    {
        Assert.Equal((420, 420), GifSizing.OutputSize(0, 0, GifSizePreset.Small));
    }

    [Theory]
    [InlineData("small", GifSizePreset.Small)]
    [InlineData("medium", GifSizePreset.Medium)]
    [InlineData("large", GifSizePreset.Large)]
    [InlineData("nonsense", GifSizePreset.Medium)]
    [InlineData("", GifSizePreset.Medium)]
    [InlineData(null, GifSizePreset.Medium)]
    public void AStoredPresetNameFallsBackToMedium(string? raw, GifSizePreset expected)
    {
        Assert.Equal(expected, GifSizing.ParsePreset(raw));
    }

    [Theory]
    [InlineData(GifSizePreset.Small, "small")]
    [InlineData(GifSizePreset.Medium, "medium")]
    [InlineData(GifSizePreset.Large, "large")]
    public void APresetsRawNameRoundTrips(GifSizePreset preset, string raw)
    {
        Assert.Equal(raw, preset.Raw());
        Assert.Equal(preset, GifSizing.ParsePreset(raw));
    }

    // MARK: Limits, batches, chunks

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(8192, 8192, true)]
    [InlineData(8193, 100, false)]
    [InlineData(100, 8193, false)]
    [InlineData(0, 100, false)]
    [InlineData(100, 0, false)]
    [InlineData(-1, 100, false)]
    [InlineData(8192, 8191, true)]
    public void ACanvasIsAtMostEightThousandOneHundredNinetyTwoASide(int w, int h, bool valid)
    {
        Assert.Equal(valid, GifSizing.IsValidCanvas(w, h));
    }

    [Fact]
    public void TheLimitsMatchUpstream()
    {
        Assert.Equal(8192, GifSizing.MaximumSide);
        Assert.Equal(67_108_864L, GifSizing.MaximumPixels);
        Assert.Equal(8192L * 8192, GifSizing.MaximumPixels);
        Assert.Equal(300, GifSizing.FramesPerChunk);
        Assert.Equal(500L * 1024 * 1024, GifSizing.MaximumPendingBytes);
    }

    [Theory]
    [InlineData(640, 480, 16)]
    [InlineData(1920, 1080, 16)]
    [InlineData(2048, 2048, 16)]
    [InlineData(3840, 2160, 14)]
    [InlineData(5120, 2880, 8)]
    [InlineData(7680, 4320, 3)]
    [InlineData(8192, 8192, 1)]
    [InlineData(100, 100, 16)]
    public void ABatchHasSixteenPicturesAtMostAndFewerWhenTheyAreLarge(int w, int h, int expected)
    {
        Assert.Equal(expected, GifSizing.BatchSize(w, h));
    }

    [Fact]
    public void ABatchNeverHoldsMoreThanTheBudgetOfPixels()
    {
        for (var side = 64; side <= 8192; side += 64)
        {
            var batch = GifSizing.BatchSize(side, side);
            Assert.InRange(batch, 1, 16);
            Assert.True(batch == 1 || (long)batch * side * side <= 120_000_000L, $"{side}");
        }
    }

    [Fact]
    public void ADegenerateSizeStillHasABatchOfOne()
    {
        Assert.Equal(1, GifSizing.BatchSize(0, 0));
        Assert.Equal(1, GifSizing.BatchSize(-5, 3));
    }

    [Theory]
    [InlineData(640, 480, 300)]
    [InlineData(1920, 1080, 63)]
    [InlineData(2048, 2048, 31)]
    [InlineData(8192, 8192, 1)]
    public void AChunkFlushesEarlyWhenItsPicturesAreLarge(int w, int h, int expected)
    {
        // Upstream: a 2048 x 2048 RGBA picture is 16 MiB, so 31 fit in 500 MiB and the 32nd flushes.
        Assert.Equal(expected, GifSizing.ChunkLength(w, h));
    }

    // MARK: Delays

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(15)]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(100)]
    public void TheDelaysOfAnyNumberOfPicturesAddUpToTheRoundedClock(int fps)
    {
        long sum = 0;
        for (var n = 1; n <= 3000; n++)
        {
            sum += GifSizing.DelayCentiseconds(n - 1, fps);
            Assert.Equal(GifSizing.TotalCentiseconds(n, fps), sum);
        }
    }

    [Theory]
    [InlineData(12)]
    [InlineData(15)]
    public void AnHourAtTwelveOrFifteenFpsDoesNotDrift(int fps)
    {
        var frames = 3600 * fps;
        long sum = 0;
        for (var n = 0; n < frames; n++) sum += GifSizing.DelayCentiseconds(n, fps);
        Assert.Equal(360_000, sum);
    }

    [Theory]
    [InlineData(12, 8, 9, 8, 8, 9, 8)]
    [InlineData(15, 7, 6, 7, 7, 6, 7)]
    [InlineData(8, 13, 12, 13, 12, 13, 12)]
    [InlineData(10, 10, 10, 10, 10, 10, 10)]
    public void TheFirstDelaysFollowTheRoundedClock(int fps, int d0, int d1, int d2, int d3, int d4, int d5)
    {
        Assert.Equal(new[] { d0, d1, d2, d3, d4, d5 }, Enumerable.Range(0, 6).Select(i => GifSizing.DelayCentiseconds(i, fps)));
    }

    [Fact]
    public void EveryDelayIsAtLeastOneCentisecondUpToOneHundredFps()
    {
        for (var fps = 1; fps <= 100; fps++)
            for (var n = 0; n < 500; n++)
                Assert.True(GifSizing.DelayCentiseconds(n, fps) >= 1, $"{fps} fps picture {n}");
    }

    [Fact]
    public void ADelayNeedsAFrameRate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GifSizing.DelayCentiseconds(0, 0));
    }

    // MARK: Export frame clock

    private static readonly (double Start, double End)[] Whole = { (0, 10) };

    [Fact]
    public void AnUncutRecordingAtNormalSpeedSamplesEverySourceFrameTime()
    {
        var clock = new ExportFrameClock(Whole, 12);
        Assert.Equal(120, clock.FrameCount);
        Assert.Equal(0.0, clock.SourceTime(0));
        Assert.Equal(1.0, clock.SourceTime(12));
        Assert.Equal(5.0, clock.SourceTime(60)!.Value, 9);
    }

    [Fact]
    public void ADoubleSpeedExportSamplesEverySecondSourceFrame()
    {
        // Port of upstream's check that a 2x GIF samples every second normal-speed frame.
        var clock = new ExportFrameClock(Whole, 12, 2);
        Assert.Equal(60, clock.FrameCount);
        Assert.Equal(5.0, clock.OutputDuration);
        Assert.Equal(1.0 / 6, clock.SourceTime(1)!.Value, 9);
        Assert.Equal(0.5, clock.SourceTime(3)!.Value, 9);
    }

    [Fact]
    public void AHalfSpeedExportHoldsEachSourceMomentForTwoFrames()
    {
        var clock = new ExportFrameClock(Whole, 12, 0.5);
        Assert.Equal(240, clock.FrameCount);
        Assert.Equal(1.0 / 24, clock.SourceTime(1)!.Value, 9);
        Assert.Equal(1.0 / 12, clock.SourceTime(2)!.Value, 9);
    }

    [Fact]
    public void TheEndOfACutIsSkippedOverInTheSourceTimes()
    {
        // Kept 2...4 and 6...12: 2 + 6 = 8 s edited. At 1x and 1 fps picture 2 is the first after the cut.
        var clock = new ExportFrameClock(new[] { (2.0, 4.0), (6.0, 12.0) }, 1);
        Assert.Equal(8, clock.FrameCount);
        Assert.Equal(new[] { 2.0, 3.0, 6.0, 7.0, 8.0, 9.0, 10.0, 11.0 }, clock.SourceTimes());
    }

    [Fact]
    public void ASpeedAndACutTogetherMapTheExportClockBackAcrossTheSeam()
    {
        // Port of upstream: kept ranges 2...4 and 6...12 at 1.25x. Output time 2.4 s is edited time 3.0 s, which is source 7.0 s... no:
        // edited 3.0 is 1.0 s into the second range (2 s of the first are used up), so the source time is 6 + 1 = 7.
        var clock = new ExportFrameClock(new[] { (2.0, 4.0), (6.0, 12.0) }, 12, 1.25);
        Assert.Equal(7.0, clock.SourceTimeForEdited(2.4 * 1.25)!.Value, 9);
        Assert.Equal(6.4, clock.OutputDuration, 9);
        Assert.Equal(8.0, clock.EditedDuration);
    }

    [Fact]
    public void ATimeExactlyOnASeamBelongsToTheRangeAfterIt()
    {
        var clock = new ExportFrameClock(new[] { (2.0, 4.0), (6.0, 12.0) }, 1);
        Assert.Equal(6.0, clock.SourceTimeForEdited(2.0));
        Assert.Equal(12.0, clock.SourceTimeForEdited(8.0));
        Assert.Equal(2.0, clock.SourceTimeForEdited(0));
    }

    [Fact]
    public void TimesOutsideTheEditedTimelineHaveNoSourceTime()
    {
        var clock = new ExportFrameClock(new[] { (2.0, 4.0) }, 12);
        Assert.Null(clock.SourceTimeForEdited(-0.1));
        Assert.Null(clock.SourceTimeForEdited(2.1));
        Assert.Null(clock.SourceTimeForEdited(double.NaN));
        Assert.Null(clock.SourceTime(25));
    }

    [Fact]
    public void AnEntirelyCutRecordingHasNoFramesAtAnySpeed()
    {
        foreach (var speed in new[] { 0.25, 1, 4 })
        {
            var clock = new ExportFrameClock(Array.Empty<(double, double)>(), 12, speed);
            Assert.Equal(0, clock.FrameCount);
            Assert.Empty(clock.SourceTimes());
            Assert.Null(clock.SourceTime(0));
        }
    }

    [Theory]
    [InlineData(0.01, 0.25)]
    [InlineData(100.0, 4.0)]
    [InlineData(1.37, 1.37)]
    [InlineData(0.0, 1.0)]
    [InlineData(-1.0, 1.0)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    public void TheSpeedIsKeptWithinQuarterToFourAndUnusableMeansNormal(double speed, double expected)
    {
        Assert.Equal(expected, ExportFrameClock.SanitizedSpeed(speed));
        Assert.Equal(expected, new ExportFrameClock(Whole, 12, speed).Speed);
    }

    [Fact]
    public void BackwardsEmptyAndNonFiniteRangesAreIgnored()
    {
        var clock = new ExportFrameClock(new[] { (5.0, 3.0), (2.0, 2.0), (double.NaN, 4.0), (0.0, double.PositiveInfinity), (1.0, 2.0) }, 10);
        Assert.Equal(1.0, clock.EditedDuration);
        Assert.Equal(10, clock.FrameCount);
        Assert.Equal(1.0, clock.SourceTime(0));
    }

    [Fact]
    public void EveryPictureOfAGifIsInsideAKeptRange()
    {
        var ranges = new[] { (1.0, 2.5), (3.0, 3.4), (5.0, 9.0) };
        foreach (var speed in new[] { 0.25, 0.5, 1, 1.37, 2, 4 })
        {
            var clock = new ExportFrameClock(ranges, 15, speed);
            foreach (var t in clock.SourceTimes())
                Assert.Contains(ranges, r => t >= r.Item1 && t <= r.Item2);
        }
    }

    [Fact]
    public void SourceTimesNeverGoBackwards()
    {
        var clock = new ExportFrameClock(new[] { (1.0, 2.5), (3.0, 3.4), (5.0, 9.0) }, 12, 1.37);
        var last = double.MinValue;
        foreach (var t in clock.SourceTimes())
        {
            Assert.True(t >= last);
            last = t;
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.37)]
    [InlineData(2.0)]
    [InlineData(0.25)]
    public void TheEditedTimeOfASourceTimeIsTheInverseOfItsSourceTime(double speed)
    {
        var clock = new ExportFrameClock(new[] { (2.0, 4.0), (6.0, 12.0) }, 12, speed);
        foreach (var edited in new[] { 0.0, 0.5, 1.99, 2.0, 3.5, 7.9 })
        {
            var source = clock.SourceTimeForEdited(edited)!.Value;
            Assert.Equal(edited, clock.EditedTimeForSource(source)!.Value, 9);
        }
        Assert.Null(clock.EditedTimeForSource(5.0));
        Assert.Null(clock.EditedTimeForSource(13.0));
    }

    [Fact]
    public void TheOutputTimeOfAPictureIsItsIndexOverTheFrameRate()
    {
        var clock = new ExportFrameClock(Whole, 15, 2);
        Assert.Equal(1.0, clock.OutputTime(15));
        Assert.Equal(2.0, clock.EditedTime(15));
    }

    [Fact]
    public void AClockNeedsAFrameRate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExportFrameClock(Whole, 0));
        Assert.Throws<ArgumentNullException>(() => new ExportFrameClock(null!, 12));
    }

    [Fact]
    public void AThirtySecondGifAtFifteenFpsHasFourHundredFiftyPictures()
    {
        // Port of the long-GIF case in upstream's rendering tests.
        var clock = new ExportFrameClock(new[] { (0.0, 30.0) }, 15);
        Assert.Equal(450, clock.FrameCount);
        Assert.Equal(450, clock.SourceTimes().Count());
        Assert.Equal(29.0 + 14.0 / 15, clock.SourceTime(449)!.Value, 9);
    }
}
