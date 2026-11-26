// SPDX-License-Identifier: GPL-3.0-or-later
// The measured-pass planners that stand in for upstream MediaVideoTargetEncoder.encode and the GIF loop of
// MediaService.makeGIFWork: a simulated encoder reports how big each pass came out, and the planner must converge or stop.
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaTargetPlanTests
{
    private static readonly SizeD FullHd = new(1920, 1080);

    /// <summary>An encoder whose files are <paramref name="overshoot"/> times what the plan budgeted.</summary>
    private static long SimulatedBytes(MediaVideoSizePlan plan, double duration, double overshoot) =>
        (long)Math.Ceiling((plan.VideoBitRate + plan.AudioBitRate) * duration / 8 * overshoot);

    // MARK: - Video

    [Fact]
    public void AFirstPassThatFitsIsDoneImmediately()
    {
        var plan = new MediaTargetEncodePlan(20_000_000, 60, FullHd, 30, true);
        var first = plan.Start();
        Assert.Equal(MediaTargetStatus.Encode, first.Status);
        Assert.NotNull(first.Plan);
        var done = plan.Report(19_000_000);
        Assert.Equal(MediaTargetStatus.Done, done.Status);
        Assert.Equal(19_000_000, done.Bytes);
        Assert.True(done.IsTerminal);
        Assert.False(done.IsFailure);
        Assert.Equal(1, plan.PassesReported);
        Assert.True(plan.IsFinished);
    }

    [Fact]
    public void AFileExactlyAtTheTargetFits()
    {
        var plan = new MediaTargetEncodePlan(20_000_000, 60, FullHd, 30, true);
        plan.Start();
        Assert.Equal(MediaTargetStatus.Done, plan.Report(20_000_000).Status);
    }

    [Fact]
    public void TheFirstPassIsTheFullScaleVideoSizePlan()
    {
        var plan = new MediaTargetEncodePlan(20_000_000, 60, FullHd, 30, true);
        var expected = MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, true, 1);
        Assert.Equal(expected, plan.Start().Plan);
        Assert.Equal(1, plan.Scale);
    }

    [Fact]
    public void AnOvershootGetsASmallerScaleDerivedFromTheMeasuredSize()
    {
        var plan = new MediaTargetEncodePlan(20_000_000, 60, FullHd, 30, true);
        var first = plan.Start().Plan!.Value;
        var retry = plan.Report(24_000_000);
        Assert.Equal(MediaTargetStatus.Encode, retry.Status);
        Assert.Equal(0.7833, plan.Scale, 3);
        Assert.True(retry.Plan!.Value.VideoBitRate < first.VideoBitRate);
        Assert.Equal(MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, true, plan.Scale), retry.Plan);
    }

    [Fact]
    public void ASimulatedEncoderThirtyPercentOverBudgetReachesTheTargetWithinThePassLimit()
    {
        var passes = new List<MediaVideoSizePlan>();
        var result = MediaTargetEncodePlan.Run(20_000_000, 60, FullHd, 30, true, plan =>
        {
            passes.Add(plan);
            return SimulatedBytes(plan, 60, 1.3);
        });
        Assert.Equal(MediaTargetStatus.Done, result.Status);
        Assert.True(result.Bytes <= 20_000_000);
        Assert.InRange(passes.Count, 2, MediaTargetEncodePlan.MaximumPasses);
    }

    [Theory]
    [InlineData(20_000_000, 60, 1920, 1080, true)]
    [InlineData(50_000_000, 120, 1920, 1080, true)]
    [InlineData(10_000_000, 30, 1280, 720, false)]
    [InlineData(100_000_000, 300, 3840, 2160, true)]
    [InlineData(8_000_000, 20, 1080, 1920, true)]
    [InlineData(25_000_000, 600, 1920, 1080, false)]
    public void ThirtyPercentOverBudgetConvergesForRealisticClips(long target, double duration, int width, int height, bool audio)
    {
        var count = 0;
        var result = MediaTargetEncodePlan.Run(target, duration, new SizeD(width, height), 30, audio, plan =>
        {
            count++;
            return SimulatedBytes(plan, duration, 1.3);
        });
        Assert.Equal(MediaTargetStatus.Done, result.Status);
        Assert.True(result.Bytes <= target);
        Assert.True(count <= MediaTargetEncodePlan.MaximumPasses);
    }

    [Fact]
    public void AnEncoderThatLandsOnTheBudgetNeedsOnePass()
    {
        var count = 0;
        var result = MediaTargetEncodePlan.Run(20_000_000, 60, FullHd, 30, true, plan =>
        {
            count++;
            return SimulatedBytes(plan, 60, 1.0);
        });
        Assert.Equal(MediaTargetStatus.Done, result.Status);
        Assert.Equal(1, count);
    }

    [Fact]
    public void AnEncoderThatAlwaysOvershootsGivesUpAfterThreePasses()
    {
        var count = 0;
        var result = MediaTargetEncodePlan.Run(20_000_000, 60, FullHd, 30, true, plan =>
        {
            count++;
            return 30_000_000;
        });
        Assert.Equal(MediaTargetStatus.GaveUp, result.Status);
        Assert.True(result.IsFailure);
        Assert.Equal(3, count);
        Assert.Equal(30_000_000, result.Bytes);
        Assert.Null(result.Plan);
    }

    [Fact]
    public void EachRetryAsksForLessThanThePassBefore()
    {
        var rates = new List<int>();
        MediaTargetEncodePlan.Run(20_000_000, 60, FullHd, 30, true, plan =>
        {
            rates.Add(plan.VideoBitRate);
            return 30_000_000;
        });
        Assert.Equal(3, rates.Count);
        Assert.True(rates[1] < rates[0]);
        Assert.True(rates[2] < rates[1]);
    }

    [Fact]
    public void ABudgetTooThinToPlanIsTargetTooSmallBeforeAnyPass()
    {
        var plan = new MediaTargetEncodePlan(1_000_000, 120, FullHd, 30, true);
        var step = plan.Start();
        Assert.Equal(MediaTargetStatus.TargetTooSmall, step.Status);
        Assert.True(step.IsFailure);
        Assert.Equal(0, plan.PassesReported);
        Assert.True(plan.IsFinished);
    }

    [Fact]
    public void ARetryThatCannotBePlannedIsTargetTooSmall()
    {
        // A budget that plans at full scale (250 kbit/s of video) but not after a retry.
        var plan = new MediaTargetEncodePlan(2_000_000, 60, FullHd, 30, false);
        Assert.Equal(MediaTargetStatus.Encode, plan.Start().Status);
        // A huge overshoot drops the scale under the 240 kbit/s floor.
        var step = plan.Report(40_000_000);
        Assert.Equal(MediaTargetStatus.TargetTooSmall, step.Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void NoDurationOrNoTargetCannotBePlanned(double duration)
    {
        Assert.Equal(MediaTargetStatus.TargetTooSmall, new MediaTargetEncodePlan(20_000_000, duration, FullHd, 30, true).Start().Status);
        Assert.Equal(MediaTargetStatus.TargetTooSmall, new MediaTargetEncodePlan(0, 60, FullHd, 30, true).Start().Status);
        Assert.Equal(MediaTargetStatus.TargetTooSmall, new MediaTargetEncodePlan(20_000_000, 60, SizeD.Zero, 30, true).Start().Status);
    }

    [Fact]
    public void ReportingWithoutAPassWaitingIsAMisuse()
    {
        var plan = new MediaTargetEncodePlan(20_000_000, 60, FullHd, 30, true);
        Assert.Throws<InvalidOperationException>(() => plan.Report(1));
        plan.Start();
        Assert.Throws<InvalidOperationException>(() => plan.Start());
        plan.Report(1);
        Assert.Throws<InvalidOperationException>(() => plan.Report(1));
        Assert.Throws<InvalidOperationException>(() => plan.Start());
    }

    [Fact]
    public void ThePlannerNeverAsksForMoreThanThePassLimit()
    {
        foreach (var overshoot in new[] { 1.0, 1.05, 1.3, 1.8, 3, 10 })
        {
            var count = 0;
            var result = MediaTargetEncodePlan.Run(20_000_000, 60, FullHd, 30, true, plan =>
            {
                count++;
                return SimulatedBytes(plan, 60, overshoot);
            });
            Assert.True(count <= MediaTargetEncodePlan.MaximumPasses, $"overshoot {overshoot}");
            Assert.True(result.IsTerminal);
        }
    }

    [Fact]
    public void AMonotoneEncoderNeverGetsWorseAcrossPasses()
    {
        var sizes = new List<long>();
        MediaTargetEncodePlan.Run(20_000_000, 60, FullHd, 30, true, plan =>
        {
            var bytes = SimulatedBytes(plan, 60, 1.6);
            sizes.Add(bytes);
            return bytes;
        });
        for (var i = 1; i < sizes.Count; i++) Assert.True(sizes[i] < sizes[i - 1]);
    }

    // MARK: - GIF

    [Fact]
    public void AGifStartsFromTheSourceWidthAndTheHighestRate()
    {
        var plan = new MediaTargetGifPlan(8_000_000, 10, 1920);
        var first = plan.Start();
        Assert.Equal(MediaTargetStatus.Encode, first.Status);
        Assert.Equal(new MediaGifSizePlan(1600, 15), first.Plan);
    }

    [Fact]
    public void AGifThatFitsOnItsFirstPassIsDone()
    {
        var plan = new MediaTargetGifPlan(8_000_000, 10, 640);
        Assert.Equal(new MediaGifSizePlan(640, 15), plan.Start().Plan);
        var done = plan.Report(5_000_000);
        Assert.Equal(MediaTargetStatus.Done, done.Status);
        Assert.Equal(5_000_000, done.Bytes);
        Assert.Equal(1, plan.PassesReported);
    }

    [Fact]
    public void AGifOverTargetDropsFramesFirstThenPixels()
    {
        var plan = new MediaTargetGifPlan(8_000_000, 10, 720);
        plan.Start();
        var second = plan.Report(12_000_000);
        Assert.Equal(new MediaGifSizePlan(720, 9), second.Plan);
        var third = plan.Report(9_000_000);
        Assert.Equal(MediaTargetStatus.Encode, third.Status);
        // 9M against an 8M target: 9 fps x 0.8356 -> 8 fps, and the rest of the saving comes from the width.
        Assert.Equal(8, third.Plan!.Value.Fps);
        Assert.Equal(698, third.Plan.Value.Width);
    }

    [Fact]
    public void AGifOverTargetEveryTimeGivesUpAfterFourPasses()
    {
        var plan = new MediaTargetGifPlan(1_000_000, 10, 1920);
        var step = plan.Start();
        var count = 0;
        while (step.Status == MediaTargetStatus.Encode)
        {
            count++;
            step = plan.Report(9_000_000);
        }
        Assert.Equal(MediaVideoSupport.MaximumTargetGifPasses, count);
        Assert.Equal(MediaTargetStatus.GaveUp, step.Status);
        Assert.True(step.IsFailure);
    }

    [Fact]
    public void AGifAtBothFloorsHasNothingLeftToShrink()
    {
        var plan = new MediaTargetGifPlan(1_000_000, 40, 160);
        Assert.Equal(new MediaGifSizePlan(160, 7), plan.Start().Plan);
        // 40 s allows 7 fps; first overshoot lowers to the 6 fps floor, the next has nowhere to go.
        var second = plan.Report(5_000_000);
        Assert.Equal(MediaTargetStatus.Encode, second.Status);
        Assert.Equal(6, second.Plan!.Value.Fps);
        var third = plan.Report(5_000_000);
        Assert.Equal(MediaTargetStatus.TargetTooSmall, third.Status);
        Assert.True(third.IsFailure);
    }

    [Fact]
    public void AGifTooLongForTheFrameCeilingNeverStarts()
    {
        var plan = new MediaTargetGifPlan(8_000_000, 120, 1280);
        var step = plan.Start();
        Assert.Equal(MediaTargetStatus.TooLong, step.Status);
        Assert.True(step.IsFailure);
        Assert.Equal(MediaTargetStatus.TooLong, MediaTargetGifPlan.Run(8_000_000, 51, 1280, _ => 0).Status);
        Assert.NotEqual(MediaTargetStatus.TooLong, MediaTargetGifPlan.Run(8_000_000, 50, 1280, _ => 0).Status);
    }

    [Fact]
    public void AGifPlanKeepsEveryPassWithinTheFrameCeiling()
    {
        foreach (var overshoot in new[] { 1.2, 2.0, 4.0 })
        {
            MediaTargetGifPlan.Run(2_000_000, 20, 1920, plan =>
            {
                Assert.NotNull(MediaVideoSupport.SafeGifFrameCount(20, plan.Fps));
                Assert.InRange(plan.Width, MediaVideoSupport.MinimumTargetGifWidth, MediaVideoSupport.MaximumTargetGifWidth);
                return (long)(plan.Width * plan.Width * plan.Fps * 0.9 * overshoot);
            });
        }
    }

    [Fact]
    public void ASimulatedGifWhoseWeightIsFramesTimesPixelsReachesItsTarget()
    {
        // A GIF weighs about pixels x frames; this one is 1.3x its budget at the first pass.
        const long target = 8_000_000;
        const double duration = 12;
        var start = new MediaGifSizePlan(MediaVideoSupport.TargetGifStartWidth(1920), MediaVideoSupport.TargetGifStartFps(duration));
        var perUnit = target * 1.3 / (start.Width * (start.Width * 9 / 16.0) * start.Fps * duration);
        var count = 0;
        var result = MediaTargetGifPlan.Run(target, duration, 1920, plan =>
        {
            count++;
            return (long)(plan.Width * (plan.Width * 9 / 16.0) * plan.Fps * duration * perUnit);
        });
        Assert.Equal(MediaTargetStatus.Done, result.Status);
        Assert.True(count <= MediaVideoSupport.MaximumTargetGifPasses);
        Assert.True(result.Bytes <= target);
    }

    [Fact]
    public void GifReportingOutOfOrderIsAMisuse()
    {
        var plan = new MediaTargetGifPlan(8_000_000, 10, 640);
        Assert.Throws<InvalidOperationException>(() => plan.Report(1));
        plan.Start();
        Assert.Throws<InvalidOperationException>(() => plan.Start());
        plan.Report(1);
        Assert.True(plan.IsFinished);
        Assert.Throws<InvalidOperationException>(() => plan.Report(1));
    }
}
