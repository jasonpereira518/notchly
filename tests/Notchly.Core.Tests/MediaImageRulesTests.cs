// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the image checks of upstream Tests/MediaFeatureTests.swift (formats, resize targets, render limits, decode sizes, sanitizers),
// plus the drawing-free geometry of MediaService.swift (draw rect, watermark layout) that upstream only exercised by looking at pixels.
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaImageRulesTests
{
    // MARK: Formats and raw values

    [Fact]
    public void TheImageFormatsKeepUpstreamsRawValuesAndExtensions()
    {
        Assert.Equal(MediaImageFormat.Pdf, MediaImageFormats.Sanitized("pdf"));
        Assert.Equal("pdf", MediaImageFormat.Pdf.FileExtension());
        Assert.Equal("jpg", MediaImageFormat.Jpeg.FileExtension());
        Assert.Equal("heic", MediaImageFormat.Heic.FileExtension());
        Assert.Equal("png", MediaImageFormat.Png.FileExtension());
        Assert.Equal(["jpeg", "heic", "png", "pdf"], new[] { MediaImageFormat.Jpeg, MediaImageFormat.Heic, MediaImageFormat.Png, MediaImageFormat.Pdf }.Select(f => f.Raw()));
    }

    [Theory]
    [InlineData("bmp")]
    [InlineData("")]
    [InlineData("PNG")]
    [InlineData("jpg")]
    public void AnUnknownImageFormatFallsBackToJpeg(string raw)
    {
        Assert.Equal(MediaImageFormat.Jpeg, MediaImageFormats.Sanitized(raw));
        Assert.Equal(MediaImageFormat.Jpeg, MediaImageFormats.Sanitized(null));
    }

    [Fact]
    public void TheOtherEnumsSanitiseKnownValuesAndFallBackLikeUpstream()
    {
        Assert.Equal(MediaImageResizeKind.Height, MediaImageResizeKinds.Sanitized("height"));
        Assert.Equal(MediaImageResizeKind.MaxDimension, MediaImageResizeKinds.Sanitized("wild"));
        Assert.Equal(MediaImageResizeKind.MaxDimension, MediaImageResizeKinds.Sanitized(null));
        Assert.Equal(MediaImageExactResizeMode.Fill, MediaImageExactResizeModes.Sanitized("fill"));
        Assert.Equal(MediaImageExactResizeMode.Stretch, MediaImageExactResizeModes.Sanitized("wild"));
        Assert.Equal(MediaImageBackground.Black, MediaImageBackgrounds.Sanitized("black"));
        Assert.Equal(MediaImageBackground.Transparent, MediaImageBackgrounds.Sanitized("mystery"));
        Assert.Equal(MediaImageWatermarkKind.TextAndLogo, MediaImageWatermarkKinds.Sanitized("textAndLogo"));
        Assert.Equal(MediaImageWatermarkKind.Off, MediaImageWatermarkKinds.Sanitized("textandlogo"));
        Assert.Equal(MediaImageWatermarkPosition.TopLeft, MediaImageWatermarkPositions.Sanitized("topLeft"));
        Assert.Equal(MediaImageWatermarkPosition.BottomRight, MediaImageWatermarkPositions.Sanitized("middle"));
    }

    [Fact]
    public void EveryEnumValueRoundTripsThroughItsRawString()
    {
        foreach (var kind in Enum.GetValues<MediaImageResizeKind>()) Assert.Equal(kind, MediaImageResizeKinds.Sanitized(kind.Raw()));
        foreach (var mode in Enum.GetValues<MediaImageExactResizeMode>()) Assert.Equal(mode, MediaImageExactResizeModes.Sanitized(mode.Raw()));
        foreach (var kind in Enum.GetValues<MediaImageWatermarkKind>()) Assert.Equal(kind, MediaImageWatermarkKinds.Sanitized(kind.Raw()));
        foreach (var position in Enum.GetValues<MediaImageWatermarkPosition>()) Assert.Equal(position, MediaImageWatermarkPositions.Sanitized(position.Raw()));
        foreach (var background in Enum.GetValues<MediaImageBackground>()) Assert.Equal(background, MediaImageBackgrounds.Sanitized(background.Raw()));
        Assert.Equal("maxDimension", MediaImageResizeKind.MaxDimension.Raw());
        Assert.Equal("textAndLogo", MediaImageWatermarkKind.TextAndLogo.Raw());
        Assert.Equal("bottomRight", MediaImageWatermarkPosition.BottomRight.Raw());
    }

    [Fact]
    public void TakingTheLogoAwayLeavesWhatTheTextCanStillShow()
    {
        Assert.Equal(MediaImageWatermarkKind.Off, MediaImageWatermarkKind.Logo.WithoutLogo("anything"));
        Assert.Equal(MediaImageWatermarkKind.Text, MediaImageWatermarkKind.TextAndLogo.WithoutLogo("Sample"));
        Assert.Equal(MediaImageWatermarkKind.Off, MediaImageWatermarkKind.TextAndLogo.WithoutLogo("   \t "));
        Assert.Equal(MediaImageWatermarkKind.Off, MediaImageWatermarkKind.TextAndLogo.WithoutLogo(""));
        Assert.Equal(MediaImageWatermarkKind.Text, MediaImageWatermarkKind.Text.WithoutLogo(""));
        Assert.Equal(MediaImageWatermarkKind.Off, MediaImageWatermarkKind.Off.WithoutLogo("Sample"));
    }

    // MARK: Resize target sizes

    [Fact]
    public void ResizeCanPreserveTheSourceDimensions() =>
        Assert.Equal(new SizeD(123, 45), MediaImageResizeMode.None.TargetSize(new SizeD(123, 45)));

    [Fact]
    public void MaxSideResizeKeepsTheAspectRatio() =>
        Assert.Equal(new SizeD(1000, 563), MediaImageResizeMode.ForMaxDimension(1000).TargetSize(new SizeD(1920, 1080)));

    [Fact]
    public void MaxSideResizeNeverUpscales() =>
        Assert.Equal(new SizeD(640, 480), MediaImageResizeMode.ForMaxDimension(1600).TargetSize(new SizeD(640, 480)));

    [Fact]
    public void WidthResizeCalculatesTheProportionalHeight() =>
        Assert.Equal(new SizeD(800, 600), MediaImageResizeMode.ForWidth(800).TargetSize(new SizeD(1600, 1200)));

    [Fact]
    public void HeightResizeCalculatesTheProportionalWidth() =>
        Assert.Equal(new SizeD(667, 500), MediaImageResizeMode.ForHeight(500).TargetSize(new SizeD(1600, 1200)));

    [Fact]
    public void ExactResizeUsesTheCustomDimensions() =>
        Assert.Equal(new SizeD(321, 123), MediaImageResizeMode.Exact(321, 123).TargetSize(new SizeD(1600, 1200)));

    [Fact]
    public void ExactFitAndFillStoreTheirBehaviourWithoutChangingTheTargetCanvas()
    {
        var exactFill = MediaImageResizeMode.Exact(320, 180, MediaImageExactResizeMode.Fill);
        Assert.Equal(MediaImageExactResizeMode.Fill, exactFill.ExactMode);
        Assert.Equal(new SizeD(320, 180), exactFill.TargetSize(new SizeD(1600, 1200)));
    }

    [Fact]
    public void ATinyOrDegenerateSourceStillGivesAtLeastOnePixel()
    {
        Assert.Equal(new SizeD(1, 1), MediaImageResizeMode.None.TargetSize(new SizeD(0, 0)));
        Assert.Equal(new SizeD(1, 1), MediaImageResizeMode.ForMaxDimension(1600).TargetSize(new SizeD(double.NaN, double.PositiveInfinity)));
        Assert.Equal(new SizeD(1, 1), MediaImageResizeMode.ForWidth(1).TargetSize(new SizeD(5000, 1)));
        Assert.Equal(new SizeD(10, 1), MediaImageResizeMode.ForWidth(10).TargetSize(new SizeD(5000, 1)));
    }

    [Fact]
    public void ANegativeSourceSizeIsTakenByItsMagnitude() =>
        Assert.Equal(new SizeD(800, 600), MediaImageResizeMode.ForWidth(800).TargetSize(new SizeD(-1600, -1200)));

    [Fact]
    public void HalfPixelsRoundAwayFromZeroLikeSwift()
    {
        // 10x5 shrunk to a max side of 5 is 5x2.5: Swift's rounded() gives 3, banker's rounding would give 2.
        Assert.Equal(new SizeD(5, 3), MediaImageResizeMode.ForMaxDimension(5).TargetSize(new SizeD(10, 5)));
        Assert.Equal(new SizeD(3, 1), MediaImageSupport.IntegralImageSize(2.5, 0.4));
    }

    [Fact]
    public void ResizeFieldsShareOneRangeAndFallBackWhenNotPositive()
    {
        var mode = new MediaImageResizeMode(MediaImageResizeKind.Exact, maxDimension: 0, width: -5, height: 99_999);
        Assert.Equal(1600, mode.MaxDimension);
        Assert.Equal(1600, mode.Width);
        Assert.Equal(20_000, mode.Height);
        Assert.Equal(1200, new MediaImageResizeMode(height: 0).Height);
        Assert.Equal(20_000, MediaImageResizeMode.ForMaxDimension(1_000_000).MaxDimension);
    }

    [Fact]
    public void WithKeepsTheClampsOfAResizeMode()
    {
        var mode = MediaImageResizeMode.ForWidth(800) with { Width = 50_000, Height = -1 };
        Assert.Equal(20_000, mode.Width);
        Assert.Equal(1200, mode.Height);
    }

    [Fact]
    public void ResizeModesCompareByValue()
    {
        Assert.Equal(MediaImageResizeMode.ForWidth(800), MediaImageResizeMode.ForWidth(800));
        Assert.NotEqual(MediaImageResizeMode.ForWidth(800), MediaImageResizeMode.ForHeight(800));
        Assert.Equal(MediaImageResizeKind.None, MediaImageResizeMode.None.Kind);
    }

    // MARK: Render limits

    [Fact]
    public void RenderSafetyAcceptsAWideImageWithoutChangingItsDimensions() =>
        Assert.True(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(9_000, 100)));

    [Fact]
    public void RenderSafetyRejectsAnAllocationAboveThePixelBudget() =>
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(9_000, 9_000)));

    [Fact]
    public void RenderSafetyRejectsDimensionsAboveTheSupportedBound()
    {
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(20_001, 1)));
        Assert.True(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(20_000, 1)));
    }

    [Fact]
    public void RenderSafetyHasTheUpstreamLimitsAndRejectsNonsense()
    {
        Assert.Equal(20_000, MediaImageSupport.MaxImageRenderDimension);
        Assert.Equal(8_192 * 8_192, MediaImageSupport.MaxImageRenderPixels);
        Assert.True(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(8_192, 8_192)));
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(8_193, 8_192)));
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(0.5, 100)));
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(double.NaN, 100)));
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(100, double.PositiveInfinity)));
        Assert.True(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(-100, -100)));
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(100, 100), maxDimension: 50));
        Assert.False(MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(100, 100), maxPixels: 9_999));
    }

    // MARK: Display size

    [Fact]
    public void ImageDimensionsFollowTheSourceOrientationUsedByTheRenderer()
    {
        Assert.Equal(new SizeD(480, 640), MediaImageSupport.ImageDisplaySize(640, 480, 6));
        Assert.Equal(new SizeD(640, 480), MediaImageSupport.ImageDisplaySize(640, 480));
        Assert.Equal(new SizeD(640, 480), MediaImageSupport.ImageDisplaySize(640, 480, 4));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void TheQuarterTurnOrientationsSwapWidthAndHeight(int orientation) =>
        Assert.Equal(new SizeD(30, 100), MediaImageSupport.ImageDisplaySize(100, 30, orientation));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(0)]
    [InlineData(9)]
    public void TheOtherOrientationsKeepWidthAndHeight(int orientation) =>
        Assert.Equal(new SizeD(100, 30), MediaImageSupport.ImageDisplaySize(100, 30, orientation));

    [Fact]
    public void MalformedFiniteImageDimensionsAreRejectedBeforeIntegerConversion()
    {
        Assert.Null(MediaImageSupport.ImageDisplaySize(double.MaxValue, 1, 6));
        Assert.Null(MediaImageSupport.ImageDisplaySize(1, 1e19));
        Assert.Null(MediaImageSupport.ImageDisplaySize(0, 10));
        Assert.Null(MediaImageSupport.ImageDisplaySize(10, -1));
        Assert.Null(MediaImageSupport.ImageDisplaySize(double.NaN, 10));
        Assert.Null(MediaImageSupport.ImageDisplaySize(10, double.PositiveInfinity));
    }

    // MARK: Decode size

    [Fact]
    public void ExactFitDecodesOnlyThePixelsNeededForTheFittedImage() =>
        Assert.Equal(100, MediaImageSupport.ImageDecodeMaxPixel(
            new SizeD(1_000, 100), new SizeD(100, 100), MediaImageResizeMode.Exact(100, 100, MediaImageExactResizeMode.Fit)));

    [Fact]
    public void ExactFillAndStretchRetainEnoughSourceDetailBeforeRendering()
    {
        Assert.Equal(1_000, MediaImageSupport.ImageDecodeMaxPixel(
            new SizeD(1_000, 100), new SizeD(100, 100), MediaImageResizeMode.Exact(100, 100, MediaImageExactResizeMode.Fill)));
        Assert.Equal(1_000, MediaImageSupport.ImageDecodeMaxPixel(
            new SizeD(1_000, 100), new SizeD(100, 100), MediaImageResizeMode.Exact(100, 100, MediaImageExactResizeMode.Stretch)));
    }

    [Fact]
    public void ImageFillRefusesASourceDecodeThatWouldExceedTheSafeRenderBudget() =>
        Assert.Null(MediaImageSupport.ImageDecodeMaxPixel(
            new SizeD(100_000, 1_000), new SizeD(1_000, 1_000), MediaImageResizeMode.Exact(1_000, 1_000, MediaImageExactResizeMode.Fill)));

    [Fact]
    public void ADecodeNeverAsksForMoreThanTheSource() =>
        Assert.Equal(200, MediaImageSupport.ImageDecodeMaxPixel(
            new SizeD(200, 100), new SizeD(2_000, 2_000), MediaImageResizeMode.Exact(2_000, 2_000, MediaImageExactResizeMode.Fill)));

    [Fact]
    public void ANonExactResizeDecodesAtTheTargetsLongSide()
    {
        var mode = MediaImageResizeMode.ForMaxDimension(1000);
        Assert.Equal(1000, MediaImageSupport.ImageDecodeMaxPixel(new SizeD(4000, 3000), mode.TargetSize(new SizeD(4000, 3000)), mode));
        Assert.Equal(563, MediaImageSupport.ImageDecodeMaxPixel(new SizeD(10, 10), new SizeD(562.2, 100), mode));
        Assert.Null(MediaImageSupport.ImageDecodeMaxPixel(new SizeD(10, 10), new SizeD(9_000, 9_000), mode));
        Assert.Null(MediaImageSupport.ImageDecodeMaxPixel(new SizeD(10, 10), new SizeD(0, 0), mode));
    }

    // MARK: Sanitizers

    [Fact]
    public void MediaQualityFallsBackAndClamps()
    {
        Assert.Equal(0.7, MediaImageSupport.SanitizedQuality(double.PositiveInfinity), 9);
        Assert.Equal(0.7, MediaImageSupport.SanitizedQuality(double.NaN), 9);
        Assert.Equal(0.1, MediaImageSupport.SanitizedQuality(0.02), 9);
        Assert.Equal(1, MediaImageSupport.SanitizedQuality(2), 9);
        Assert.Equal(0.72, MediaImageSupport.SanitizedQuality(0.72), 9);
    }

    [Fact]
    public void WatermarkOpacityAndScaleClampToTheirRanges()
    {
        Assert.Equal(0.45, MediaImageSupport.SanitizedOpacity(double.NaN), 9);
        Assert.Equal(0.1, MediaImageSupport.SanitizedOpacity(0), 9);
        Assert.Equal(1, MediaImageSupport.SanitizedOpacity(7), 9);
        Assert.Equal(0.18, MediaImageSupport.SanitizedWatermarkScale(double.NegativeInfinity), 9);
        Assert.Equal(0.05, MediaImageSupport.SanitizedWatermarkScale(0), 9);
        Assert.Equal(0.8, MediaImageSupport.SanitizedWatermarkScale(3), 9);
        Assert.Equal(0.3, MediaImageSupport.SanitizedWatermarkScale(0.3), 9);
    }

    [Fact]
    public void MediaPixelDimensionsStayEven()
    {
        Assert.Equal(640, MediaImageSupport.SanitizedPixelDimension(641, 1280));
        Assert.Equal(1280, MediaImageSupport.SanitizedPixelDimension(0, 1280));
        Assert.Equal(1280, MediaImageSupport.SanitizedPixelDimension(double.NaN, 1281));
        Assert.Equal(64, MediaImageSupport.SanitizedPixelDimension(10, 1280));
        Assert.Equal(7680, MediaImageSupport.SanitizedPixelDimension(1e300, 1280));
        Assert.Equal(8, MediaImageSupport.SanitizedPixelDimension(8.4, 1280, min: 2, max: 100));
    }

    [Fact]
    public void ImageDimensionsFallBackWhenNotPositiveAndClampToTheRange()
    {
        Assert.Equal(1600, MediaImageSupport.SanitizedImageDimension(0, 1600));
        Assert.Equal(1200, MediaImageSupport.SanitizedImageDimension(-4, 1200));
        Assert.Equal(20_000, MediaImageSupport.SanitizedImageDimension(25_000, 1600));
        Assert.Equal(12_000, MediaImageSupport.SanitizedImageDimension(12_000, 1600));
        Assert.Equal(5, MediaImageSupport.SanitizedImageDimension(1, 1600, min: 5));
        Assert.Equal(1, MediaImageSupport.SanitizedImageDimension(0, 0));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    [InlineData(641, 640)]
    [InlineData(-9, 2)]
    public void EvenIsAtLeastTwoAndNeverOdd(int value, int expected) => Assert.Equal(expected, MediaImageSupport.Even(value));

    [Fact]
    public void MediaScalingKeepsAspectRatioWithEvenDimensions()
    {
        Assert.Equal(new SizeD(1000, 562), MediaImageSupport.ScaledEvenSize(new SizeD(1920, 1080), 1000));
        Assert.Equal(new SizeD(1920, 1080), MediaImageSupport.ScaledEvenSize(new SizeD(1920, 1080), 4000));
        Assert.Equal(new SizeD(2, 2), MediaImageSupport.ScaledEvenSize(new SizeD(1, 1), 1));
        Assert.Equal(new SizeD(2, 2), MediaImageSupport.ScaledEvenSize(new SizeD(0, 0), 100));
    }

    [Fact]
    public void ImageOptionsOnlyKeepTheLegacyMaxSideInTheSharedRange()
    {
        var options = new MediaImageOptions(0.8, 12_000, MediaImageFormat.Jpeg, true);
        Assert.Equal(12_000, options.MaxDimension);
        Assert.Equal(12_000, options.ResizeMode.MaxDimension);
        Assert.Equal(MediaImageResizeKind.MaxDimension, options.ResizeMode.Kind);
        Assert.Equal(20_000, new MediaImageOptions(0.8, 30_000, MediaImageFormat.Jpeg, true).ResizeMode.MaxDimension);
        Assert.Equal(1600, new MediaImageOptions(0.8, 0, MediaImageFormat.Jpeg, true).MaxDimension);
        Assert.Equal(0.1, new MediaImageOptions(0, 1, MediaImageFormat.Png, false).Quality, 9);
    }

    [Fact]
    public void ImageOptionsDefaultToNoWatermarkAnAutomaticNameAndATransparentBackground()
    {
        var options = new MediaImageOptions(0.8, 1600, MediaImageFormat.Png, false);
        Assert.Equal(MediaImageWatermark.Off, options.Watermark);
        Assert.Equal(MediaImageRenamePattern.Automatic, options.RenamePattern);
        Assert.Equal(MediaImageBackground.Transparent, options.Background);
        Assert.False(options.PreserveModificationDate);
    }

    // MARK: Watermark model

    [Fact]
    public void AWatermarkKeepsAMarginOfZeroChosenInTheStepper() =>
        Assert.Equal(0, new MediaImageWatermark(MediaImageWatermarkKind.Text, "Sample", margin: 0).Margin);

    [Fact]
    public void WatermarkMarginDefaultsTo32AndKeepsChosenValuesWithin2000()
    {
        Assert.Equal(32, new MediaImageWatermark().Margin);
        Assert.Equal(48, new MediaImageWatermark(margin: 48).Margin);
        Assert.Equal(2000, new MediaImageWatermark(margin: 5_000).Margin);
        Assert.Equal(0, new MediaImageWatermark(margin: -3).Margin);
    }

    [Fact]
    public void AWatermarkHasUpstreamsDefaults()
    {
        var watermark = new MediaImageWatermark();
        Assert.Equal(MediaImageWatermarkKind.Off, watermark.Kind);
        Assert.Equal("", watermark.Text);
        Assert.Equal("", watermark.LogoPath);
        Assert.Equal(MediaImageWatermarkPosition.BottomRight, watermark.Position);
        Assert.Equal(0.45, watermark.Opacity, 9);
        Assert.Equal(0.18, watermark.Scale, 9);
        Assert.False(watermark.IsEnabled);
    }

    [Fact]
    public void WithKeepsTheClampsOfAWatermark()
    {
        var watermark = new MediaImageWatermark() with { Margin = 9_999, Opacity = 0, Scale = 5 };
        Assert.Equal(2000, watermark.Margin);
        Assert.Equal(0.1, watermark.Opacity, 9);
        Assert.Equal(0.8, watermark.Scale, 9);
    }

    [Fact]
    public void ABlankTextOrLogoDoesNotEnableAWatermark()
    {
        Assert.False(new MediaImageWatermark(MediaImageWatermarkKind.Text, "   ").IsEnabled);
        Assert.False(new MediaImageWatermark(MediaImageWatermarkKind.Logo, logoPath: " ").IsEnabled);
        Assert.False(new MediaImageWatermark(MediaImageWatermarkKind.Off, "Sample", "C:\\logo.png").IsEnabled);
        Assert.True(new MediaImageWatermark(MediaImageWatermarkKind.Text, "Sample").UsesText);
        Assert.False(new MediaImageWatermark(MediaImageWatermarkKind.Text, "Sample", "C:\\logo.png").UsesLogo);
        Assert.True(new MediaImageWatermark(MediaImageWatermarkKind.TextAndLogo, "Sample", "C:\\logo.png").IsEnabled);
        Assert.True(new MediaImageWatermark(MediaImageWatermarkKind.TextAndLogo, "", "C:\\logo.png").UsesLogo);
        Assert.False(new MediaImageWatermark(MediaImageWatermarkKind.TextAndLogo, "", "C:\\logo.png").UsesText);
    }

    // MARK: Draw rect

    [Fact]
    public void StretchAndTheOtherKindsFillTheWholeCanvas()
    {
        var canvas = new SizeD(320, 180);
        var whole = new RectD(0, 0, 320, 180);
        Assert.Equal(whole, MediaImageSupport.ImageDrawRect(new SizeD(1000, 100), canvas, MediaImageResizeMode.Exact(320, 180)));
        Assert.Equal(whole, MediaImageSupport.ImageDrawRect(new SizeD(1000, 100), canvas, MediaImageResizeMode.ForWidth(320)));
        Assert.Equal(whole, MediaImageSupport.ImageDrawRect(new SizeD(1000, 100), canvas, MediaImageResizeMode.None));
    }

    [Fact]
    public void ExactFitShowsTheWholePictureCentredWithBars()
    {
        var rect = MediaImageSupport.ImageDrawRect(
            new SizeD(1000, 100), new SizeD(200, 200), MediaImageResizeMode.Exact(200, 200, MediaImageExactResizeMode.Fit));
        Assert.Equal(new RectD(0, 90, 200, 20), rect);
    }

    [Fact]
    public void ExactFillCoversTheCanvasCropped()
    {
        var rect = MediaImageSupport.ImageDrawRect(
            new SizeD(1000, 100), new SizeD(200, 200), MediaImageResizeMode.Exact(200, 200, MediaImageExactResizeMode.Fill));
        Assert.Equal(new RectD(-900, 0, 2000, 200), rect);
    }

    [Fact]
    public void ExactFitOfATallPictureLeavesBarsAtTheSides()
    {
        var rect = MediaImageSupport.ImageDrawRect(
            new SizeD(100, 400), new SizeD(200, 200), MediaImageResizeMode.Exact(200, 200, MediaImageExactResizeMode.Fit));
        Assert.Equal(new RectD(75, 0, 50, 200), rect);
    }

    // MARK: Watermark origin (top-left coordinates)

    [Theory]
    [InlineData(MediaImageWatermarkPosition.TopLeft, 32, 32)]
    [InlineData(MediaImageWatermarkPosition.TopRight, 868, 32)]
    [InlineData(MediaImageWatermarkPosition.BottomLeft, 32, 668)]
    [InlineData(MediaImageWatermarkPosition.BottomRight, 868, 668)]
    [InlineData(MediaImageWatermarkPosition.Center, 450, 350)]
    public void TheWatermarkSitsAtItsCornerOrTheCentre(MediaImageWatermarkPosition position, double x, double y)
    {
        var origin = MediaImageSupport.WatermarkOrigin(position, new SizeD(100, 100), new SizeD(1000, 800), 32);
        Assert.Equal(x, origin.X, 9);
        Assert.Equal(y, origin.Y, 9);
    }

    [Fact]
    public void AWatermarkThatDoesNotFitStaysAtTheMargin()
    {
        var origin = MediaImageSupport.WatermarkOrigin(MediaImageWatermarkPosition.BottomRight, new SizeD(500, 500), new SizeD(400, 300), 32);
        Assert.Equal(new PointD(32, 32), origin);
        var centre = MediaImageSupport.WatermarkOrigin(MediaImageWatermarkPosition.Center, new SizeD(500, 500), new SizeD(400, 300), 32);
        Assert.Equal(new PointD(32, 32), centre);
    }

    // MARK: Watermark plan

    private static SizeD Measure(string text, double font) => new(text.Length * font * 0.5, font * 1.2);

    [Fact]
    public void ATextWatermarkIsSizedFromTheShorterSide()
    {
        var plan = MediaImageSupport.PlanWatermark(
            new MediaImageWatermark(MediaImageWatermarkKind.Text, "  Sample  "), new SizeD(1000, 800), null, Measure);
        Assert.NotNull(plan);
        var p = plan.Value;
        Assert.Equal("Sample", p.Text);
        Assert.False(p.HasLogo);
        Assert.True(p.HasText);
        Assert.Equal(36, p.FontSize, 9);                // 800 * 0.045
        Assert.Equal(0.45, p.Opacity, 9);
        Assert.Equal(0.45 * 0.45, p.ShadowAlpha, 9);
        Assert.Equal(5.04, p.ShadowBlur, 9);            // 36 * 0.14
        Assert.Equal(12, p.Gap, 9);                     // 800 * 0.015
        Assert.Equal(1, p.Shrink, 9);
        Assert.Equal(860, p.TextRect.X, 9);             // 1000 - 108 - 32
        Assert.Equal(724.8, p.TextRect.Y, 9);           // 800 - 43.2 - 32
        Assert.Equal(108, p.TextRect.Width, 9);
        Assert.Equal(43.2, p.TextRect.Height, 9);
    }

    [Fact]
    public void ALogoIsFittedToTheScaleTimesTheShorterSideAndCentredBesideTheText()
    {
        var watermark = new MediaImageWatermark(MediaImageWatermarkKind.TextAndLogo, "Sample", "C:\\logo.png");
        var plan = MediaImageSupport.PlanWatermark(watermark, new SizeD(1000, 800), new SizeD(200, 100), Measure)!.Value;
        Assert.True(plan.HasLogo);
        Assert.Equal(144, plan.LogoRect.Width, 9);      // 800 * 0.18 is the longest side
        Assert.Equal(72, plan.LogoRect.Height, 9);
        Assert.Equal(704, plan.LogoRect.X, 9);          // 1000 - (144 + 12 + 108) - 32
        Assert.Equal(696, plan.LogoRect.Y, 9);          // 800 - 72 - 32
        Assert.Equal(860, plan.TextRect.X, 9);          // after the logo and the gap
        Assert.Equal(710.4, plan.TextRect.Y, 9);        // centred on the logo's height
        Assert.Equal(new SizeD(264, 72).Width, plan.ContentSize.Width, 9);
        Assert.Equal(72, plan.ContentSize.Height, 9);
    }

    [Fact]
    public void ALogoAloneHasNoTextBox()
    {
        var watermark = new MediaImageWatermark(MediaImageWatermarkKind.Logo, logoPath: "C:\\logo.png", position: MediaImageWatermarkPosition.TopLeft);
        var plan = MediaImageSupport.PlanWatermark(watermark, new SizeD(1000, 800), new SizeD(100, 100), Measure)!.Value;
        Assert.False(plan.HasText);
        Assert.Equal(32, plan.LogoRect.X, 9);
        Assert.Equal(32, plan.LogoRect.Y, 9);
        Assert.Equal(144, plan.LogoRect.Width, 9);
        Assert.Equal(144, plan.LogoRect.Height, 9);
        Assert.Equal(0, plan.TextRect.Width);
    }

    [Fact]
    public void ALogoNeverGetsASideBelow12Pixels()
    {
        var watermark = new MediaImageWatermark(MediaImageWatermarkKind.Logo, logoPath: "C:\\logo.png", scale: 0.05);
        var plan = MediaImageSupport.PlanWatermark(watermark, new SizeD(100, 100), new SizeD(50, 50), Measure)!.Value;
        Assert.Equal(12, plan.LogoRect.Width, 9);
    }

    [Fact]
    public void WideContentShrinksToFitBetweenTheMargins()
    {
        // Text one em wide per character: 31 characters at 13.5 is 418.5 wide, but 400 - 2 * 32 leaves 336.
        var watermark = new MediaImageWatermark(MediaImageWatermarkKind.Text, "A very long watermark text here");
        var plan = MediaImageSupport.PlanWatermark(watermark, new SizeD(400, 300), null, (text, font) => new SizeD(text.Length * font, font))!.Value;
        Assert.Equal(336 / 418.5, plan.Shrink, 9);
        Assert.Equal(13.5 * 336 / 418.5, plan.FontSize, 9);
        Assert.Equal(336, plan.TextRect.Width, 6);
        Assert.Equal(32, plan.TextRect.X, 6);
        Assert.Equal(13.5 * 336 / 418.5 * 0.14, plan.ShadowBlur, 9);
    }

    [Fact]
    public void ShrinkingNeverGoesBelowAnEightPointFont()
    {
        var watermark = new MediaImageWatermark(MediaImageWatermarkKind.Text, new string('W', 400), margin: 0);
        var plan = MediaImageSupport.PlanWatermark(watermark, new SizeD(100, 100), null, (text, font) => new SizeD(text.Length * font, font))!.Value;
        Assert.Equal(8, plan.FontSize, 9);
    }

    [Fact]
    public void AnOpacityOutsideTheRangeIsClampedInThePlan()
    {
        var watermark = new MediaImageWatermark(MediaImageWatermarkKind.Text, "Sample") with { Opacity = 9 };
        var plan = MediaImageSupport.PlanWatermark(watermark, new SizeD(500, 500), null, Measure)!.Value;
        Assert.Equal(1, plan.Opacity, 9);
        Assert.Equal(0.45, plan.ShadowAlpha, 9);
    }

    [Fact]
    public void TheTextSizeHasFloorAndCeiling()
    {
        var watermark = new MediaImageWatermark(MediaImageWatermarkKind.Text, "x");
        Assert.Equal(12, MediaImageSupport.PlanWatermark(watermark, new SizeD(100, 100), null, Measure)!.Value.FontSize, 9);
        Assert.Equal(96, MediaImageSupport.PlanWatermark(watermark, new SizeD(8000, 8000), null, Measure)!.Value.FontSize, 9);
    }

    [Fact]
    public void NothingIsPlannedWhenThereIsNothingToDraw()
    {
        Assert.Null(MediaImageSupport.PlanWatermark(MediaImageWatermark.Off, new SizeD(100, 100), null, Measure));
        var logoOnly = new MediaImageWatermark(MediaImageWatermarkKind.Logo, logoPath: "C:\\logo.png");
        Assert.Null(MediaImageSupport.PlanWatermark(logoOnly, new SizeD(100, 100), null, Measure));
        Assert.Null(MediaImageSupport.PlanWatermark(logoOnly, new SizeD(100, 100), new SizeD(0, 10), Measure));
        var textAndMissingLogo = new MediaImageWatermark(MediaImageWatermarkKind.TextAndLogo, "Hi", "C:\\logo.png");
        var plan = MediaImageSupport.PlanWatermark(textAndMissingLogo, new SizeD(500, 500), null, Measure)!.Value;
        Assert.False(plan.HasLogo);
        Assert.True(plan.HasText);
    }

    // MARK: Output grew

    [Theory]
    [InlineData(1000, 1001, true)]
    [InlineData(1000, 1000, false)]
    [InlineData(1000, 500, false)]
    [InlineData(0, 500, false)]
    [InlineData(-1, 500, false)]
    [InlineData(1000, 0, false)]
    public void OutputGrewOnlyWhenBothSizesAreKnownAndTheResultIsLarger(long original, long output, bool expected) =>
        Assert.Equal(expected, MediaImageSupport.OutputGrew(original, output));
}
