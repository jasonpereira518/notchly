// SPDX-License-Identifier: GPL-3.0-or-later
// Ports the video and GIF checks of upstream Tests/MediaFeatureTests.swift (sanitisers, GIF limits, sizing mode, size targets,
// retry scale, GIF plan, scaled sizes), keeping their numbers, and covers the new resolution-mode bit rate, frame rate and
// display size helpers that replace avconvert's presets on Windows.
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaVideoSupportTests
{
    private static readonly SizeD FullHd = new(1920, 1080);

    // MARK: - Tools, codecs, sizing modes

    [Fact]
    public void ToolRawValuesAreUpstreamsAndUnknownFallsBackToTheVideoCompressor()
    {
        Assert.Equal("videoCompressor", MediaTool.VideoCompressor.Raw());
        Assert.Equal("gifMaker", MediaTool.GifMaker.Raw());
        Assert.Equal("imageCompressor", MediaTool.ImageCompressor.Raw());
        Assert.Equal("textExtractor", MediaTool.TextExtractor.Raw());
        Assert.Equal(MediaTool.TextExtractor, MediaTools.Sanitized("textExtractor"));
        Assert.Equal(MediaTool.VideoCompressor, MediaTools.Sanitized("nonsense"));
        Assert.Equal(MediaTool.VideoCompressor, MediaTools.Sanitized(null));
        Assert.Equal(MediaTool.VideoCompressor, MediaTools.Sanitized(""));
    }

    [Fact]
    public void SizingModeFallsBackToTheHistoricalResolutionMode()
    {
        Assert.Equal(MediaSizingMode.TargetSize, MediaSizingModes.Sanitized("targetSize"));
        Assert.Equal(MediaSizingMode.Resolution, MediaSizingModes.Sanitized("resolution"));
        Assert.Equal(MediaSizingMode.Resolution, MediaSizingModes.Sanitized("nonsense"));
        Assert.Equal("targetSize", MediaSizingMode.TargetSize.Raw());
        Assert.Equal("resolution", MediaSizingMode.Resolution.Raw());
    }

    [Fact]
    public void CodecRawValuesRoundTripAndUnknownIsH264()
    {
        Assert.Equal("h264", MediaVideoCodec.H264.Raw());
        Assert.Equal("hevc", MediaVideoCodec.Hevc.Raw());
        Assert.Equal(MediaVideoCodec.Hevc, MediaVideoCodecs.Sanitized("hevc"));
        Assert.Equal(MediaVideoCodec.H264, MediaVideoCodecs.Sanitized("av1"));
    }

    [Fact]
    public void OnlyTheVideoToolsReadADuration()
    {
        Assert.True(MediaTool.VideoCompressor.UsesVideoDuration());
        Assert.True(MediaTool.GifMaker.UsesVideoDuration());
        Assert.False(MediaTool.ImageCompressor.UsesVideoDuration());
        Assert.False(MediaTool.TextExtractor.UsesVideoDuration());
    }

    // MARK: - Sanitisers

    [Fact]
    public void QualityIsClampedAndInvalidFallsBack()
    {
        Assert.Equal(0.7, MediaVideoSupport.SanitizedQuality(double.PositiveInfinity), 6);
        Assert.Equal(0.7, MediaVideoSupport.SanitizedQuality(double.NaN), 6);
        Assert.Equal(0.1, MediaVideoSupport.SanitizedQuality(0.02), 6);
        Assert.Equal(1, MediaVideoSupport.SanitizedQuality(2), 6);
        Assert.Equal(0.55, MediaVideoSupport.SanitizedQuality(0.55), 6);
    }

    [Fact]
    public void FpsIsRoundedClampedAndInvalidFallsBack()
    {
        Assert.Equal(60, MediaVideoSupport.SanitizedFps(90), 6);
        Assert.Equal(12, MediaVideoSupport.SanitizedFps(-1), 6);
        Assert.Equal(12, MediaVideoSupport.SanitizedFps(double.NaN), 6);
        Assert.Equal(12, MediaVideoSupport.SanitizedFps(0), 6);
        Assert.Equal(30, MediaVideoSupport.SanitizedFps(0, 30), 6);
        Assert.Equal(1, MediaVideoSupport.SanitizedFps(0.2), 6);
        Assert.Equal(30, MediaVideoSupport.SanitizedFps(45, 12, 30), 6);
        // Swift rounds halves away from zero.
        Assert.Equal(13, MediaVideoSupport.SanitizedFps(12.5), 6);
        Assert.Equal(30, MediaVideoSupport.SanitizedFps(29.97), 6);
    }

    [Fact]
    public void PixelDimensionsStayEvenAndWithinTheRange()
    {
        Assert.Equal(640, MediaVideoSupport.SanitizedPixelDimension(641, 1280));
        Assert.Equal(1280, MediaVideoSupport.SanitizedPixelDimension(double.NaN, 1280));
        Assert.Equal(1280, MediaVideoSupport.SanitizedPixelDimension(-5, 1280));
        Assert.Equal(1280, MediaVideoSupport.SanitizedPixelDimension(0, 1281));
        Assert.Equal(64, MediaVideoSupport.SanitizedPixelDimension(10, 1280));
        Assert.Equal(7680, MediaVideoSupport.SanitizedPixelDimension(99_999, 1280));
        Assert.Equal(7680, MediaVideoSupport.SanitizedPixelDimension(double.MaxValue, 1280));
        Assert.Equal(1000, MediaVideoSupport.SanitizedPixelDimension(1000, 1280, 16, 4000));
    }

    [Fact]
    public void GifWidthIsKeptWithinTheToolRange()
    {
        Assert.Equal(720, MediaVideoSupport.SanitizedGifWidth(720));
        Assert.Equal(160, MediaVideoSupport.SanitizedGifWidth(50));
        Assert.Equal(1600, MediaVideoSupport.SanitizedGifWidth(5000));
        Assert.Equal(720, MediaVideoSupport.SanitizedGifWidth(0));
        Assert.Equal(720, MediaVideoSupport.SanitizedGifWidth(-3));
    }

    [Fact]
    public void TrimClampsNegativeStartAndTreatsZeroEndAsTheDuration()
    {
        Assert.Equal(new MediaTrimRange(0, 3), MediaVideoSupport.SanitizedTrim(-5, 3, 10));
        Assert.Equal(new MediaTrimRange(2, 10), MediaVideoSupport.SanitizedTrim(2, 0, 10));
        // A cleared range exports the whole recording while its duration lookup is pending.
        var untrimmed = MediaVideoSupport.SanitizedTrim(0, 0, 300);
        Assert.Equal(0, untrimmed.Start);
        Assert.Equal(300, untrimmed.End);
    }

    [Fact]
    public void TrimNeverEscapesTheAssetOrInvertsItself()
    {
        Assert.Equal(new MediaTrimRange(0, 0), MediaVideoSupport.SanitizedTrim(1, 5, 0));
        Assert.Equal(new MediaTrimRange(0, 0), MediaVideoSupport.SanitizedTrim(1, 5, double.NaN));
        Assert.Equal(new MediaTrimRange(10, 10), MediaVideoSupport.SanitizedTrim(50, 60, 10));
        Assert.Equal(new MediaTrimRange(4, 4), MediaVideoSupport.SanitizedTrim(4, 2, 10));
        Assert.Equal(new MediaTrimRange(0, 10), MediaVideoSupport.SanitizedTrim(double.NaN, double.PositiveInfinity, 10));
        Assert.Equal(new MediaTrimRange(1, 10), MediaVideoSupport.SanitizedTrim(1, 99, 10));
    }

    [Fact]
    public void TrimDurationIsNeverNegative()
    {
        Assert.Equal(7, new MediaTrimRange(2, 9).Duration);
        Assert.Equal(0, new MediaTrimRange(9, 2).Duration);
        Assert.Equal(0, new MediaTrimRange(0, 0).Duration);
    }

    // MARK: - Target megabytes

    [Fact]
    public void TargetMegabytesAreThousandBasedAndClamped()
    {
        Assert.Equal(20_000_000L, MediaVideoSupport.TargetBytes(20));
        Assert.Equal(1_000_000L, MediaVideoSupport.TargetBytes(0));
        Assert.Equal(1_000_000L, MediaVideoSupport.TargetBytes(-4));
        Assert.Equal(MediaVideoSupport.MaximumTargetMegabytes * 1_000_000L, MediaVideoSupport.TargetBytes(99_999));
        Assert.Equal(512_000_000L, MediaVideoSupport.TargetBytes(512));
    }

    [Fact]
    public void TargetBytesAndMegabytesConvertBothWays()
    {
        Assert.Equal(20, MediaVideoSupport.TargetMegabytes(20_000_000));
        Assert.Equal(1, MediaVideoSupport.TargetMegabytes(0));
        Assert.Equal(1, MediaVideoSupport.TargetMegabytes(-1));
        Assert.Equal(512, MediaVideoSupport.TargetMegabytes(long.MaxValue));
        Assert.Equal(3, MediaVideoSupport.TargetMegabytes(2_500_000));
        Assert.Equal(1_000_000L, MediaVideoSupport.SanitizedTargetBytes(5));
        Assert.Equal(512_000_000L, MediaVideoSupport.SanitizedTargetBytes(900_000_000));
        Assert.Equal(7_300_000L, MediaVideoSupport.SanitizedTargetBytes(7_300_000));
        for (var megabytes = 1; megabytes <= 512; megabytes++)
            Assert.Equal(megabytes, MediaVideoSupport.TargetMegabytes(MediaVideoSupport.TargetBytes(megabytes)));
    }

    // MARK: - GIF limits

    [Fact]
    public void GifFrameCountRejectsUnsafeCountsAndOverflow()
    {
        Assert.Equal(300, MediaVideoSupport.SafeGifFrameCount(25, 12));
        Assert.Null(MediaVideoSupport.SafeGifFrameCount(25.01, 12));
        Assert.Null(MediaVideoSupport.SafeGifFrameCount(double.MaxValue, 30));
        Assert.Null(MediaVideoSupport.SafeGifFrameCount(0, 12));
        Assert.Null(MediaVideoSupport.SafeGifFrameCount(10, 0));
        Assert.Null(MediaVideoSupport.SafeGifFrameCount(double.NaN, 12));
        Assert.Null(MediaVideoSupport.SafeGifFrameCount(10, double.PositiveInfinity));
        Assert.Equal(1, MediaVideoSupport.SafeGifFrameCount(0.01, 12));
        Assert.Equal(13, MediaVideoSupport.SafeGifFrameCount(1.01, 12));
    }

    [Fact]
    public void GifLimitsAreActionableAndNonLoopingOutputOmitsTheRepeat()
    {
        Assert.Equal(25, MediaVideoSupport.MaximumGifDuration(12));
        Assert.Equal(10, MediaVideoSupport.MaximumGifDuration(30));
        Assert.Equal(1, MediaVideoSupport.MaximumGifDuration(0));
        Assert.Equal(1, MediaVideoSupport.MaximumGifDuration(double.NaN));
        Assert.Equal(1, MediaVideoSupport.MaximumGifDuration(1000));
        Assert.Equal(0, MediaVideoSupport.GifLoopCount(true));
        Assert.Null(MediaVideoSupport.GifLoopCount(false));
    }

    [Fact]
    public void TheMaximumDurationAlwaysFitsTheFrameCeiling()
    {
        for (var fps = 1; fps <= 30; fps++)
        {
            var seconds = MediaVideoSupport.MaximumGifDuration(fps);
            Assert.NotNull(MediaVideoSupport.SafeGifFrameCount(seconds, fps));
        }
    }

    // MARK: - Video size plan

    [Fact]
    public void AMinuteOf1080pCanBePlannedIntoTwentyMegabytes()
    {
        var plan = MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, hasAudio: true);
        Assert.NotNull(plan);
        var projectedBytes = (double)(plan.Value.VideoBitRate + plan.Value.AudioBitRate) * 60 / 8;
        Assert.True(projectedBytes <= 20_000_000, "the planned bitrate cannot overrun the target it was derived from");
        Assert.True(projectedBytes >= 18_000_000, "the plan spends the budget instead of undershooting it");
        Assert.True(plan.Value.Size.Width <= 1920 && plan.Value.Size.Height <= 1080, "a size target never upscales the source");
        Assert.Equal(0, (int)plan.Value.Size.Width % 2);
        Assert.Equal(0, (int)plan.Value.Size.Height % 2);
        Assert.Equal(128_000, plan.Value.AudioBitRate);
    }

    [Fact]
    public void ABudgetLargerThanTheSourceNeedsKeepsTheFullResolution()
    {
        var plan = MediaVideoSupport.VideoSizePlan(20_000_000, 5, new SizeD(1280, 720), 30, hasAudio: true);
        Assert.Equal(new SizeD(1280, 720), plan?.Size);
    }

    [Fact]
    public void AnUnreachableTargetFailsPlanningInsteadOfProducingMush()
    {
        Assert.Null(MediaVideoSupport.VideoSizePlan(1_000_000, 120, FullHd, 30, hasAudio: true));
    }

    [Fact]
    public void ScalingStopsAt480OnTheLongEdgeEvenWhenTheBudgetWouldBuyLess()
    {
        var plan = MediaVideoSupport.VideoSizePlan(2_000_000, 60, FullHd, 30, hasAudio: false);
        Assert.Equal(new SizeD(480, 270), plan?.Size);
        Assert.Equal(0, plan?.AudioBitRate);
    }

    [Fact]
    public void PlanningRejectsAClipWithNoDurationNoSizeOrNoBudget()
    {
        Assert.Null(MediaVideoSupport.VideoSizePlan(20_000_000, 0, FullHd, 30, true));
        Assert.Null(MediaVideoSupport.VideoSizePlan(20_000_000, 60, SizeD.Zero, 30, true));
        Assert.Null(MediaVideoSupport.VideoSizePlan(20_000_000, double.NaN, FullHd, 30, true));
        Assert.Null(MediaVideoSupport.VideoSizePlan(20_000_000, 60, new SizeD(1920, -1), 30, true));
        Assert.Null(MediaVideoSupport.VideoSizePlan(0, 60, FullHd, 30, true));
        Assert.Null(MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, true, scale: 0));
        Assert.Null(MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, true, scale: double.NaN));
    }

    [Fact]
    public void ThePlanKeepsTheSourceAspectRatioForPortraitVideo()
    {
        var plan = MediaVideoSupport.VideoSizePlan(5_000_000, 60, new SizeD(1080, 1920), 30, hasAudio: true);
        Assert.NotNull(plan);
        Assert.True(plan.Value.Size.Height > plan.Value.Size.Width);
        Assert.True(plan.Value.Size.Height >= 480);
    }

    [Fact]
    public void AnUnknownFrameRateIsPlannedAtThirty()
    {
        var unknown = MediaVideoSupport.VideoSizePlan(10_000_000, 60, FullHd, 0, hasAudio: true);
        var thirty = MediaVideoSupport.VideoSizePlan(10_000_000, 60, FullHd, 30, hasAudio: true);
        Assert.Equal(thirty, unknown);
    }

    [Fact]
    public void ASmallerScaleNeverBuysMoreOfAnything()
    {
        MediaVideoSizePlan? previous = null;
        foreach (var scale in new[] { 1.0, 0.9, 0.8, 0.6, 0.5, 0.4 })
        {
            var plan = MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, true, scale);
            if (plan is null) break;
            if (previous is { } before)
            {
                Assert.True(plan.Value.VideoBitRate < before.VideoBitRate);
                Assert.True(plan.Value.Size.Width <= before.Size.Width);
            }
            previous = plan;
        }
        Assert.NotNull(previous);
    }

    [Fact]
    public void ScaleAboveOneSpendsNoMoreThanTheBudget()
    {
        var one = MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, true, 1);
        var two = MediaVideoSupport.VideoSizePlan(20_000_000, 60, FullHd, 30, true, 2);
        Assert.Equal(one, two);
    }

    [Fact]
    public void AudioGivesUpHalfItsBitRateWhenTheWholeBudgetIsThin()
    {
        Assert.Equal(128_000, MediaVideoSupport.TargetAudioBitRate(20_000_000, 60));
        Assert.Equal(64_000, MediaVideoSupport.TargetAudioBitRate(2_000_000, 60));
        Assert.Equal(128_000, MediaVideoSupport.TargetAudioBitRate(2_000_000, 0));
        Assert.Equal(128_000, MediaVideoSupport.TargetAudioBitRate(0, 60));
        // 1.2 Mbit/s exactly is not thin.
        Assert.Equal(128_000, MediaVideoSupport.TargetAudioBitRate(9_000_000, 60));
    }

    // MARK: - Retry scale

    [Fact]
    public void AnOvershootRetryScaleIsDerivedFromWhatWasProduced()
    {
        Assert.Equal(0.7833, MediaVideoSupport.TargetRetryScale(1, 24_000_000, 20_000_000)!.Value, 3);
        Assert.InRange(MediaVideoSupport.TargetRetryScale(1, 32_000_000, 20_000_000)!.Value, 0.5874, 0.5876);
    }

    [Fact]
    public void APassThatAlreadyFitsIsNeverRetried()
    {
        Assert.Null(MediaVideoSupport.TargetRetryScale(1, 19_000_000, 20_000_000));
        Assert.Null(MediaVideoSupport.TargetRetryScale(1, 20_000_000, 20_000_000));
        Assert.Null(MediaVideoSupport.TargetRetryScale(1, 0, 20_000_000));
        Assert.Null(MediaVideoSupport.TargetRetryScale(0, 30_000_000, 20_000_000));
        Assert.Null(MediaVideoSupport.TargetRetryScale(double.NaN, 30_000_000, 20_000_000));
        Assert.Null(MediaVideoSupport.TargetRetryScale(1, 30_000_000, 0));
    }

    [Fact]
    public void EveryRetryGivesUpAtLeastATenth()
    {
        Assert.True(MediaVideoSupport.TargetRetryScale(1, 20_000_001, 20_000_000)!.Value <= 0.9);
        Assert.True(MediaVideoSupport.TargetRetryScale(0.5, 20_000_001, 20_000_000)!.Value <= 0.45 + 1e-12);
        for (var actual = 20_000_001L; actual < 80_000_000; actual += 1_234_567)
            Assert.True(MediaVideoSupport.TargetRetryScale(1, actual, 20_000_000)!.Value <= 0.9);
    }

    // MARK: - GIF size plan and start values

    [Fact]
    public void AGifOverItsTargetDropsFramesBeforePixels()
    {
        var plan = MediaVideoSupport.GifSizePlan(720, 15, 12_000_000, 8_000_000);
        Assert.Equal(9, plan?.Fps);
        Assert.Equal(720, plan?.Width);
    }

    [Fact]
    public void OnceTheFrameRateHitsItsFloorTheFrameItselfShrinks()
    {
        var plan = MediaVideoSupport.GifSizePlan(720, 9, 9_000_000, 2_000_000);
        Assert.Equal(MediaVideoSupport.MinimumTargetGifFps, plan?.Fps);
        Assert.True(plan!.Value.Width < 720);
        Assert.Equal(403, plan.Value.Width);
    }

    [Fact]
    public void AGifAtItsFloorOrAlreadyFittingHasNothingLeftToPlan()
    {
        Assert.Null(MediaVideoSupport.GifSizePlan(160, 6, 5_000_000, 1_000_000));
        Assert.Null(MediaVideoSupport.GifSizePlan(720, 15, 1_000_000, 8_000_000));
        Assert.Null(MediaVideoSupport.GifSizePlan(720, 15, 8_000_000, 8_000_000));
        Assert.Null(MediaVideoSupport.GifSizePlan(720, 15, 0, 8_000_000));
        Assert.Null(MediaVideoSupport.GifSizePlan(720, 15, 9_000_000, 0));
    }

    [Fact]
    public void ASizeTargetedGifStartsAtTheHighestRateItsFrameCeilingAllows()
    {
        Assert.Equal(15, MediaVideoSupport.TargetGifStartFps(10));
        Assert.Equal(MediaVideoSupport.MinimumTargetGifFps, MediaVideoSupport.TargetGifStartFps(60));
        Assert.Equal(15, MediaVideoSupport.TargetGifStartFps(0));
        Assert.Equal(10, MediaVideoSupport.TargetGifStartFps(30));
        Assert.Equal(10, MediaVideoSupport.TargetGifStartFps(30, preferred: 20));
        Assert.Equal(20, MediaVideoSupport.TargetGifStartFps(10, preferred: 20));
    }

    [Fact]
    public void ASizeTargetedGifStartsFromTheSourceWidthCappedAtTheToolMaximum()
    {
        Assert.Equal(1600, MediaVideoSupport.TargetGifStartWidth(1920));
        Assert.Equal(640, MediaVideoSupport.TargetGifStartWidth(640));
        Assert.Equal(1600, MediaVideoSupport.TargetGifStartWidth(0));
        Assert.Equal(1600, MediaVideoSupport.TargetGifStartWidth(double.NaN));
        Assert.Equal(160, MediaVideoSupport.TargetGifStartWidth(90));
    }

    [Fact]
    public void TheConstantsKeepUpstreamsNumbers()
    {
        Assert.Equal(300, MediaVideoSupport.MaximumGifFrames);
        Assert.Equal(1, MediaVideoSupport.MinimumTargetMegabytes);
        Assert.Equal(512, MediaVideoSupport.MaximumTargetMegabytes);
        Assert.Equal(240_000, MediaVideoSupport.MinimumTargetVideoBitRate);
        Assert.Equal(160, MediaVideoSupport.MinimumTargetGifWidth);
        Assert.Equal(1600, MediaVideoSupport.MaximumTargetGifWidth);
        Assert.Equal(6, MediaVideoSupport.MinimumTargetGifFps);
        Assert.Equal(4, MediaVideoSupport.MaximumTargetGifPasses);
        Assert.Equal(0.94, MediaVideoSupport.TargetSizeHeadroom);
        Assert.Equal(0.07, MediaVideoSupport.TargetBitsPerPixel);
        Assert.Equal(480, MediaVideoSupport.TargetLongEdgeFloor);
        Assert.Equal(3, MediaTargetEncodePlan.MaximumPasses);
    }

    // MARK: - Scaled sizes

    [Fact]
    public void ScalingKeepsAspectRatioWithEvenDimensions()
    {
        Assert.Equal(new SizeD(1000, 562), MediaVideoSupport.ScaledEvenVideoSize(FullHd, 1000));
        Assert.Equal(FullHd, MediaVideoSupport.ScaledEvenVideoSize(FullHd, 4000));
        Assert.Equal(new SizeD(2, 2), MediaVideoSupport.ScaledEvenVideoSize(new SizeD(1, 1), 1));
        Assert.Equal(new SizeD(562, 1000), MediaVideoSupport.ScaledEvenVideoSize(new SizeD(1080, 1920), 1000));
        Assert.Equal(new SizeD(1920, 1080), MediaVideoSupport.ScaledEvenVideoSize(new SizeD(-1920, -1080), 4000));
    }

    [Fact]
    public void VideoScalingUsesEncoderFriendlyDimensions()
    {
        Assert.Equal(new SizeD(176, 96), MediaVideoSupport.ScaledVideoSize(new SizeD(320, 180), 180));
        Assert.Equal(new SizeD(1920, 1072), MediaVideoSupport.ScaledVideoSize(FullHd, 1920));
        Assert.Equal(new SizeD(16, 16), MediaVideoSupport.ScaledVideoSize(new SizeD(4, 4), 4));
    }

    // MARK: - New on Windows: resolution mode

    [Fact]
    public void ResolutionBitRateFollowsTheBitsPerPixelFormula()
    {
        // 0.04 + 0.14 * 0.5 = 0.11 bits per pixel; 1280 x 720 x 30.
        Assert.Equal((int)Math.Round(0.11 * 1280 * 720 * 30), MediaVideoSupport.ResolutionBitRate(new SizeD(1280, 720), 30, 0.5, MediaVideoCodec.H264));
        // 0.04 at the lowest quality, 0.18 at the highest.
        Assert.Equal((int)Math.Round(0.04 * 1920 * 1080 * 30), MediaVideoSupport.ResolutionBitRate(FullHd, 30, 0, MediaVideoCodec.H264));
        Assert.Equal((int)Math.Round(0.18 * 1920 * 1080 * 30), MediaVideoSupport.ResolutionBitRate(FullHd, 30, 1, MediaVideoCodec.H264));
    }

    [Fact]
    public void HevcNeedsSixtyFivePercentOfTheBitRate()
    {
        var h264 = MediaVideoSupport.ResolutionBitRate(FullHd, 30, 0.7, MediaVideoCodec.H264);
        var hevc = MediaVideoSupport.ResolutionBitRate(FullHd, 30, 0.7, MediaVideoCodec.Hevc);
        Assert.InRange(hevc, h264 * 0.65 - 1, h264 * 0.65 + 1);
        Assert.True(hevc < h264);
    }

    [Fact]
    public void ResolutionBitRateIsClampedToItsRange()
    {
        Assert.Equal(250_000, MediaVideoSupport.ResolutionBitRate(new SizeD(64, 64), 1, 0, MediaVideoCodec.Hevc));
        Assert.Equal(50_000_000, MediaVideoSupport.ResolutionBitRate(new SizeD(7680, 4320), 60, 1, MediaVideoCodec.H264));
        Assert.Equal(250_000, MediaVideoSupport.ResolutionBitRate(SizeD.Zero, 30, 0.7, MediaVideoCodec.H264));
        Assert.Equal(250_000, MediaVideoSupport.ResolutionBitRate(FullHd, 0, 0.7, MediaVideoCodec.H264));
        Assert.Equal(250_000, MediaVideoSupport.ResolutionBitRate(new SizeD(double.NaN, 1080), 30, 0.7, MediaVideoCodec.H264));
        // A quality outside 0...1 is clamped, not extrapolated.
        Assert.Equal(MediaVideoSupport.ResolutionBitRate(FullHd, 30, 1, MediaVideoCodec.H264),
            MediaVideoSupport.ResolutionBitRate(FullHd, 30, 5, MediaVideoCodec.H264));
        Assert.Equal(MediaVideoSupport.ResolutionBitRate(FullHd, 30, 0, MediaVideoCodec.H264),
            MediaVideoSupport.ResolutionBitRate(FullHd, 30, -5, MediaVideoCodec.H264));
        Assert.Equal(MediaVideoSupport.ResolutionBitRate(FullHd, 30, 0.7, MediaVideoCodec.H264),
            MediaVideoSupport.ResolutionBitRate(FullHd, 30, double.NaN, MediaVideoCodec.H264));
    }

    [Theory]
    [InlineData(MediaVideoCodec.H264)]
    [InlineData(MediaVideoCodec.Hevc)]
    public void MoreQualityNeverLowersTheBitRate(MediaVideoCodec codec)
    {
        foreach (var size in new[] { new SizeD(640, 360), new SizeD(1280, 720), FullHd, new SizeD(3840, 2160) })
        {
            var last = 0;
            for (var quality = 0.0; quality <= 1.0001; quality += 0.05)
            {
                var rate = MediaVideoSupport.ResolutionBitRate(size, 30, quality, codec);
                Assert.True(rate >= last, $"{size} q={quality:0.00}: {rate} < {last}");
                last = rate;
            }
        }
    }

    [Theory]
    [InlineData(MediaVideoCodec.H264)]
    [InlineData(MediaVideoCodec.Hevc)]
    public void MorePixelsOrFramesNeverLowerTheBitRate(MediaVideoCodec codec)
    {
        foreach (var quality in new[] { 0.1, 0.5, 0.7, 1.0 })
        {
            var last = 0;
            foreach (var edge in new[] { 160, 320, 640, 960, 1280, 1920, 2560, 3840, 7680 })
            {
                var rate = MediaVideoSupport.ResolutionBitRate(new SizeD(edge, edge * 9 / 16.0), 30, quality, codec);
                Assert.True(rate >= last, $"q={quality} edge={edge}: {rate} < {last}");
                last = rate;
            }
            last = 0;
            foreach (var fps in new[] { 1, 5, 12, 24, 30, 48, 60 })
            {
                var rate = MediaVideoSupport.ResolutionBitRate(FullHd, fps, quality, codec);
                Assert.True(rate >= last, $"q={quality} fps={fps}: {rate} < {last}");
                last = rate;
            }
        }
    }

    [Fact]
    public void TheDefaultSettingsGiveAReasonableBitRate()
    {
        // The shipped defaults: 1280 px, quality 0.68, 30 fps, H.264 -> a bit over 3 Mbit/s.
        var rate = MediaVideoSupport.ResolutionBitRate(new SizeD(1280, 720), 30, 0.68, MediaVideoCodec.H264);
        Assert.InRange(rate, 3_000_000, 4_000_000);
    }

    [Fact]
    public void TheOutputFrameRateNeverExceedsTheSource()
    {
        Assert.Equal(24, MediaVideoSupport.OutputFrameRate(24, 30));
        Assert.Equal(30, MediaVideoSupport.OutputFrameRate(60, 30));
        Assert.Equal(29.97, MediaVideoSupport.OutputFrameRate(29.97, 30), 6);
        Assert.Equal(60, MediaVideoSupport.OutputFrameRate(120, 90));
        for (var source = 1; source <= 120; source += 7)
            foreach (var request in new double[] { 1, 12, 30, 60, 90 })
                Assert.True(MediaVideoSupport.OutputFrameRate(source, request) <= source);
    }

    [Fact]
    public void AnUnknownSourceRateUsesTheSanitisedRequest()
    {
        Assert.Equal(30, MediaVideoSupport.OutputFrameRate(0, 30));
        Assert.Equal(30, MediaVideoSupport.OutputFrameRate(-1, 30));
        Assert.Equal(30, MediaVideoSupport.OutputFrameRate(double.NaN, 30));
        Assert.Equal(60, MediaVideoSupport.OutputFrameRate(0, 99));
        Assert.Equal(30, MediaVideoSupport.OutputFrameRate(0, double.NaN));
        Assert.Equal(1, MediaVideoSupport.OutputFrameRate(0, 0.2));
    }

    [Fact]
    public void ADisplaySizeSwapsForQuarterTurns()
    {
        Assert.Equal(new SizeD(1920, 1080), MediaVideoSupport.DisplaySize(1920, 1080, 0));
        Assert.Equal(new SizeD(1080, 1920), MediaVideoSupport.DisplaySize(1920, 1080, 90));
        Assert.Equal(new SizeD(1920, 1080), MediaVideoSupport.DisplaySize(1920, 1080, 180));
        Assert.Equal(new SizeD(1080, 1920), MediaVideoSupport.DisplaySize(1920, 1080, 270));
        Assert.Equal(new SizeD(1080, 1920), MediaVideoSupport.DisplaySize(1920, 1080, -90));
        Assert.Equal(new SizeD(1080, 1920), MediaVideoSupport.DisplaySize(1920, 1080, 450));
        Assert.Equal(new SizeD(1920, 1080), MediaVideoSupport.DisplaySize(1920, 1080, 360));
    }
}
