// SPDX-License-Identifier: GPL-3.0-or-later
// Ports of the text, picture, blur and edit-document blocks of upstream RecorderFeatureTests, the document parts of
// RecorderExportSpeedTests, and the recorder preset rows of SettingsFileTests (backup portability). Placement tests use the
// Windows top-left origin (upstream's are in Core Image's bottom-left space).
using System.Text.Json.Nodes;
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;
using Notchly.Core.Settings;

namespace Notchly.Core.Tests;

public class RecorderEditDocumentTests
{
    // ---- Captions -----------------------------------------------------------------------------------

    private static readonly RecorderTextOverlay Caption = new("Hello", 2, 6);

    [Fact]
    public void TextIsNotThereBeforeItStartsOrAfterItEnds()
    {
        Assert.Equal(0, Caption.OpacityAt(1.9));
        Assert.Equal(0, Caption.OpacityAt(6.1));
    }

    [Fact]
    public void TextIsSolidInTheMiddleOfItsOwnTime() =>
        Assert.Equal(1, Caption.OpacityAt(4));

    [Theory]
    [InlineData(2.1)]
    [InlineData(5.9)]
    public void TextEasesInAndOutInsteadOfSnapping(double time) =>
        Assert.InRange(Caption.OpacityAt(time), 0.0001, 0.9999);

    [Fact]
    public void ACaptionIsFullyTransparentAtItsVeryFirstInstant() =>
        Assert.Equal(0, Caption.OpacityAt(2));

    [Fact]
    public void AVeryShortCaptionStillGetsToBeVisibleAtItsMiddle() =>
        Assert.True(new RecorderTextOverlay("Hi", 1, 1.3).OpacityAt(1.15) > 0);

    [Fact]
    public void ACaptionTooShortToReadIsNotKept() =>
        Assert.Null(new RecorderTextOverlay("x", 5, 5.05).Sanitized(10));

    [Fact]
    public void ACaptionOfExactlyTheMinimumIsKept() =>
        Assert.NotNull(new RecorderTextOverlay("x", 5, 5.2).Sanitized(10));

    [Fact]
    public void ACaptionThatRunsPastTheRecordingIsBroughtBackInside() =>
        Assert.Equal(10, new RecorderTextOverlay("x", 9, 30).Sanitized(10)!.End);

    [Fact]
    public void AnImpossibleTextSizeIsClampedInsteadOfFillingTheFrame()
    {
        Assert.Equal(RecorderTextOverlay.MaximumSize, new RecorderTextOverlay("x", 1, 3, size: 9).Sanitized(10)!.Size);
        Assert.Equal(RecorderTextOverlay.MinimumSize, new RecorderTextOverlay("x", 1, 3, size: 0).Sanitized(10)!.Size);
        Assert.Equal(RecorderTextOverlay.DefaultSize, new RecorderTextOverlay("x", 1, 3, size: double.NaN).Sanitized(10)!.Size);
    }

    [Fact]
    public void ALongCaptionIsCutAtTwoHundredCharacters()
    {
        var long300 = new string('a', 300);
        Assert.Equal(200, new RecorderTextOverlay(long300, 0, 3).Sanitized(10)!.Text.Length);
    }

    [Fact]
    public void CuttingACaptionNeverSplitsAnEmoji()
    {
        var text = new string('a', 199) + "\U0001F600" + "tail";
        var cut = new RecorderTextOverlay(text, 0, 3).Sanitized(10)!.Text;
        Assert.EndsWith("\U0001F600", cut);
        Assert.Equal(201, cut.Length);
    }

    [Fact]
    public void ACaptionWithNonFiniteTimesIsDropped()
    {
        Assert.Null(new RecorderTextOverlay("x", double.NaN, 3).Sanitized(10));
        Assert.Null(new RecorderTextOverlay("x", 1, double.PositiveInfinity).Sanitized(10));
    }

    [Fact]
    public void ACaptionOfADurationlessRecordingIsDropped() =>
        Assert.Null(Caption.Sanitized(0));

    [Fact]
    public void CaptionsAreSortedByStartAndBrokenOnesDropped()
    {
        var list = RecorderTextOverlay.Normalized(
            [new RecorderTextOverlay("b", 5, 7), new RecorderTextOverlay("bad", 1, 1.01), new RecorderTextOverlay("a", 1, 3)], 10);
        Assert.Equal(["a", "b"], list.Select(t => t.Text));
    }

    [Fact]
    public void ANewCaptionDefaultsToWhiteAtTheBottom()
    {
        Assert.Equal(RecorderAnchor.Bottom, Caption.Anchor);
        Assert.Equal(RecorderTextPalette.White, Caption.Palette);
        Assert.Equal(0.06, Caption.Size);
        Assert.Equal(4, Caption.Duration);
    }

    [Fact]
    public void TheNineAnchorsMeanWhatTheySayCountingDownFromTheTop()
    {
        Assert.Equal(1, RecorderAnchor.Bottom.UnitPoint().Y);
        Assert.Equal(new PointD(0, 0), RecorderAnchor.TopLeading.UnitPoint());
        Assert.Equal(new PointD(0.5, 0.5), RecorderAnchor.Center.UnitPoint());
        Assert.Equal(new PointD(1, 0.5), RecorderAnchor.Trailing.UnitPoint());
        Assert.Equal(9, Enum.GetValues<RecorderAnchor>().Length);
    }

    [Theory]
    [InlineData(RecorderAnchor.TopLeading, 25, 25)]
    [InlineData(RecorderAnchor.Top, 450, 25)]
    [InlineData(RecorderAnchor.TopTrailing, 875, 25)]
    [InlineData(RecorderAnchor.Leading, 25, 225)]
    [InlineData(RecorderAnchor.Center, 450, 225)]
    [InlineData(RecorderAnchor.Trailing, 875, 225)]
    [InlineData(RecorderAnchor.BottomLeading, 25, 425)]
    [InlineData(RecorderAnchor.Bottom, 450, 425)]
    [InlineData(RecorderAnchor.BottomTrailing, 875, 425)]
    public void APlaceKeepsItsMarginOffBothEdgesItTouches(RecorderAnchor anchor, double x, double y) =>
        Assert.Equal(new PointD(x, y), anchor.Origin(new SizeD(100, 50), new SizeD(1000, 500)));

    [Theory]
    [InlineData("topLeading", RecorderAnchor.TopLeading)]
    [InlineData("bottomTrailing", RecorderAnchor.BottomTrailing)]
    [InlineData("center", RecorderAnchor.Center)]
    public void AnchorsKeepUpstreamsRawNames(string raw, RecorderAnchor anchor)
    {
        Assert.Equal(raw, anchor.Raw());
        Assert.Equal(anchor, RecorderAnchors.Parse(raw));
    }

    [Fact]
    public void AnUnknownAnchorNameIsNull() =>
        Assert.Null(RecorderAnchors.Parse("middle"));

    [Fact]
    public void ThePaletteIsAShortListOfLegibleColours()
    {
        Assert.Equal(6, Enum.GetValues<RecorderTextPalette>().Length);
        Assert.Equal((1.0, 1.0, 1.0), RecorderTextPalette.White.Components());
        Assert.Equal((0.04, 0.52, 1.00), RecorderTextPalette.Accent.Components());
        Assert.All(Enum.GetValues<RecorderTextPalette>(), palette =>
        {
            var (r, g, b) = palette.Components();
            Assert.InRange(r, 0, 1);
            Assert.InRange(g, 0, 1);
            Assert.InRange(b, 0, 1);
        });
    }

    [Fact]
    public void PaletteNamesRoundTrip() =>
        Assert.All(Enum.GetValues<RecorderTextPalette>(), p => Assert.Equal(p, RecorderTextPalettes.Parse(p.Raw())));

    // ---- Pictures -----------------------------------------------------------------------------------

    private static readonly RecorderImageOverlay Mark = new(@"C:\Temp\logo.png", 2, 6);

    [Fact]
    public void APictureIsNotThereBeforeItStartsOrAfterItEnds()
    {
        Assert.Equal(0, Mark.OpacityAt(1.9));
        Assert.Equal(0, Mark.OpacityAt(6.1));
    }

    [Fact]
    public void APictureIsAtFullStrengthInTheMiddleOfItsOwnTime() =>
        Assert.Equal(1, Mark.OpacityAt(4));

    [Fact]
    public void APictureEasesInLikeACaption() =>
        Assert.InRange(Mark.OpacityAt(2.1), 0.0001, 0.9999);

    [Fact]
    public void APictureNeverGoesPastTheStrengthItWasGiven() =>
        Assert.Equal(0.5, new RecorderImageOverlay(@"C:\logo.png", 0, 10, opacity: 0.5).OpacityAt(5), 6);

    [Fact]
    public void APictureWithNoFileBehindItIsDropped() =>
        Assert.Null(new RecorderImageOverlay("   ", 1, 5).Sanitized(10));

    [Fact]
    public void APictureThatRunsPastTheRecordingIsBroughtBackInside() =>
        Assert.Equal(10, new RecorderImageOverlay(@"C:\logo.png", 9, 30).Sanitized(10)!.End);

    [Fact]
    public void APictureTooBriefToSeeIsNotKept() =>
        Assert.Null(new RecorderImageOverlay(@"C:\logo.png", 5, 5.05).Sanitized(10));

    [Fact]
    public void AnImpossiblePictureSizeIsClamped()
    {
        Assert.Equal(RecorderImageOverlay.MaximumSize, new RecorderImageOverlay(@"C:\logo.png", 1, 5, size: 9).Sanitized(10)!.Size);
        Assert.Equal(RecorderImageOverlay.MinimumSize, new RecorderImageOverlay(@"C:\logo.png", 1, 5, size: 0).Sanitized(10)!.Size);
        Assert.Equal(RecorderImageOverlay.DefaultSize, new RecorderImageOverlay(@"C:\logo.png", 1, 5, size: double.NaN).Sanitized(10)!.Size);
    }

    [Fact]
    public void APictureTurnedInvisibleKeepsTheLeastStrengthThatCanStillBeSeen()
    {
        Assert.Equal(RecorderImageOverlay.MinimumOpacity, new RecorderImageOverlay(@"C:\logo.png", 1, 5, opacity: 0).Sanitized(10)!.Opacity);
        Assert.Equal(1, new RecorderImageOverlay(@"C:\logo.png", 1, 5, opacity: 4).Sanitized(10)!.Opacity);
        Assert.Equal(1, new RecorderImageOverlay(@"C:\logo.png", 1, 5, opacity: double.NaN).Sanitized(10)!.Opacity);
    }

    [Theory]
    [InlineData(@"C:\a\b.png", true)]
    [InlineData(@"c:/a/b.png", true)]
    [InlineData(@"\\server\share\b.png", true)]
    [InlineData("/tmp/logo.png", true)]
    [InlineData(@"\rooted.png", true)]
    [InlineData("relative.png", false)]
    [InlineData(@"sub\relative.png", false)]
    [InlineData(@"C:relative.png", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("C:\\a\0b.png", false)]
    public void OnlyAnAbsolutePathCanNameAPicture(string path, bool absolute)
    {
        Assert.Equal(absolute, RecorderOverlayEasing.IsAbsolutePath(path));
        Assert.Equal(absolute, new RecorderImageOverlay(path, 0, 2).Sanitized(3) is not null);
    }

    [Fact]
    public void APickedFilenameKeepsItsActualWhitespace() =>
        Assert.Equal(@"C:\tmp\picture.png ", new RecorderImageOverlay(@"C:\tmp\picture.png ", 0, 2).Sanitized(3)!.Path);

    [Fact]
    public void ADrawnPictureIsItsShareOfTheFramesWidthInItsOwnProportions() =>
        Assert.Equal(new SizeD(500, 250), RecorderImageOverlay.DrawnSize(new SizeD(200, 100), 0.5, new SizeD(1000, 500)));

    [Fact]
    public void APictureTallerThanTheFrameIsBroughtDownInsteadOfHangingOffIt() =>
        Assert.Equal(new SizeD(45, 450), RecorderImageOverlay.DrawnSize(new SizeD(100, 1000), 0.6, new SizeD(1000, 500)));

    [Theory]
    [InlineData(1000, 500, 100, 1000)]
    [InlineData(1000, 500, 1000, 100)]
    [InlineData(500, 1000, 100, 1000)]
    [InlineData(500, 1000, 1000, 100)]
    public void TheEntirePictureFitsInsideItsMarginsAtEveryAnchorAndAspect(double cw, double ch, double sw, double sh)
    {
        var canvas = new SizeD(cw, ch);
        var margin = Math.Min(cw, ch) * 0.05;
        foreach (var anchor in Enum.GetValues<RecorderAnchor>())
        {
            var drawn = RecorderImageOverlay.DrawnSize(new SizeD(sw, sh), 0.6, canvas) ?? SizeD.Zero;
            var origin = anchor.Origin(drawn, canvas);
            Assert.True(drawn.Width > 0 && drawn.Height > 0);
            Assert.True(origin.X >= margin - 1e-9 && origin.Y >= margin - 1e-9, $"{anchor} {origin}");
            Assert.True(origin.X + drawn.Width <= cw - margin + 1e-9, $"{anchor} right");
            Assert.True(origin.Y + drawn.Height <= ch - margin + 1e-9, $"{anchor} bottom");
        }
    }

    [Fact]
    public void NonFinitePictureGeometryCannotReachTheRenderer() =>
        Assert.Null(RecorderImageOverlay.DrawnSize(new SizeD(10, 10), double.NaN, new SizeD(500, 500)));

    [Fact]
    public void APictureWithNoSizeOfItsOwnIsNotDrawn() =>
        Assert.Null(RecorderImageOverlay.DrawnSize(SizeD.Zero, 0.2, new SizeD(1000, 500)));

    [Fact]
    public void APictureOnAnEmptyCanvasIsNotDrawn() =>
        Assert.Null(RecorderImageOverlay.DrawnSize(new SizeD(10, 10), 0.2, SizeD.Zero));

    [Fact]
    public void ADrawnPictureThatRoundsToNothingIsNotDrawn() =>
        Assert.Null(RecorderImageOverlay.DrawnSize(new SizeD(100000, 1), 0.0001, new SizeD(1000, 500)));

    [Fact]
    public void PicturesAreSortedAndBrokenOnesDropped()
    {
        var list = RecorderImageOverlay.Normalized(
            [new RecorderImageOverlay(@"C:\b.png", 4, 6), new RecorderImageOverlay("bad", 0, 5), new RecorderImageOverlay(@"C:\a.png", 1, 3)], 10);
        Assert.Equal([@"C:\a.png", @"C:\b.png"], list.Select(i => i.Path));
    }

    [Fact]
    public void ANewPictureDefaultsToTheBottomTrailingCorner()
    {
        Assert.Equal(RecorderAnchor.BottomTrailing, Mark.Anchor);
        Assert.Equal(0.18, Mark.Size);
        Assert.Equal(1, Mark.Opacity);
    }

    // ---- Blurs --------------------------------------------------------------------------------------

    private static readonly RecorderBlurRegion Blur = new(2, 6, new RectD(0.1, 0.2, 0.3, 0.1));

    [Fact]
    public void ABlurHidesItsAreaOnEveryFrameOfItsBlock()
    {
        Assert.True(Blur.Covers(2));
        Assert.True(Blur.Covers(4));
        Assert.True(Blur.Covers(6));
        Assert.False(Blur.Covers(1.99));
        Assert.False(Blur.Covers(6.01));
    }

    [Fact]
    public void TheAreaIsCountedFromTheTopOfThePicture() =>
        Assert.Equal(new RectD(100, 100, 300, 50), Blur.PixelRect(new SizeD(1000, 500)));

    [Fact]
    public void ThePixelRectWidensToCoverEveryTouchedPixel()
    {
        var odd = new RecorderBlurRegion(0, 3, new RectD(0.1234, 0.1234, 0.2, 0.2));
        var rect = odd.PixelRect(new SizeD(100, 100));
        Assert.Equal(new RectD(12, 12, 21, 21), rect);
    }

    [Fact]
    public void ABlurTooShortToMatterIsNotKept() =>
        Assert.Null(new RecorderBlurRegion(1, 1.1).Sanitized(10));

    [Fact]
    public void ABlurThatRunsPastTheRecordingIsBroughtBackInside() =>
        Assert.Equal(10, new RecorderBlurRegion(8, 30).Sanitized(10)!.End);

    [Fact]
    public void AnAreaDrawnPastTheEdgeIsClampedToThePicture()
    {
        var spilled = new RecorderBlurRegion(1, 3, new RectD(-0.2, 0.9, 0.5, 0.5)).Sanitized(10)!;
        Assert.Equal(0, spilled.X, 9);
        Assert.Equal(0.9, spilled.Y, 9);
        Assert.Equal(0.3, spilled.Width, 9);
        Assert.Equal(0.1, spilled.Height, 9);
    }

    [Fact]
    public void ALineIsNotAnAreaAndIsDroppedRatherThanDrawn() =>
        Assert.Null(new RecorderBlurRegion(1, 3, new RectD(0.5, 0.5, 0, 0.2)).Sanitized(10));

    [Fact]
    public void ADragInAnyDirectionProducesTheSameArea()
    {
        var backwards = RecorderBlurRegion.NormalizedRect(new PointD(0.8, 0.7), new PointD(0.2, 0.3))!.Value;
        Assert.Equal(0.2, backwards.X, 9);
        Assert.Equal(0.3, backwards.Y, 9);
        Assert.Equal(0.6, backwards.Width, 9);
        Assert.Equal(0.4, backwards.Height, 9);
        Assert.Equal(backwards, RecorderBlurRegion.NormalizedRect(new PointD(0.2, 0.3), new PointD(0.8, 0.7))!.Value);
    }

    [Fact]
    public void ADragTooThinToBeSeenLeavesTheBlurWhereItWas() =>
        Assert.Null(RecorderBlurRegion.NormalizedRect(new PointD(0.5, 0.5), new PointD(0.502, 0.9)));

    [Fact]
    public void ADragPastThePictureIsClampedToItsEdges()
    {
        var rect = RecorderBlurRegion.NormalizedRect(new PointD(-1, -1), new PointD(2, 2))!.Value;
        Assert.Equal(new RectD(0, 0, 1, 1), rect);
    }

    [Fact]
    public void ANewBlurLandsInTheMiddleUntilItsAreaIsDrawn() =>
        Assert.Equal(new RectD(0.35, 0.4, 0.3, 0.2), new RecorderBlurRegion(0, 5).Rect);

    [Fact]
    public void ABlurStartsAtTheOldStrengthAndADamagedStrengthIsBroughtInRange()
    {
        Assert.Equal(BlurStrength.DefaultLevel, Blur.Strength);
        Assert.Equal(5, new RecorderBlurRegion(1, 3, strength: 9).Sanitized(10)!.Strength);
        Assert.Equal(1, new RecorderBlurRegion(1, 3, strength: -4).Sanitized(10)!.Strength);
    }

    [Fact]
    public void ABlursStrengthIsSavedWithTheRecording()
    {
        var strong = new RecorderBlurRegion(2, 6, strength: 5);
        var round = RecorderEditDocument.Decoded(new RecorderEditDocument { Blurs = [strong] }.Encoded());
        Assert.Equal(5, round.Blurs.First().Strength);
    }

    [Fact]
    public void ABlurSavedBeforeStrengthExistedOpensAtTheStrengthItWasDrawnWith()
    {
        const string legacy = """{"blurs":[{"id":"7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11","start":1,"end":4,"x":0.1,"y":0.1,"width":0.2,"height":0.2}]}""";
        var blur = RecorderEditDocument.Decoded(legacy).Blurs.Single();
        Assert.Equal(BlurStrength.DefaultLevel, blur.Strength);
        Assert.Equal(4, blur.End);
        Assert.Equal(Guid.Parse("7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11"), blur.Id);
    }

    [Fact]
    public void BlursAreSortedAndBrokenOnesDropped()
    {
        var list = RecorderBlurRegion.Normalized([new RecorderBlurRegion(5, 8), new RecorderBlurRegion(4, 4.05), new RecorderBlurRegion(1, 3)], 10);
        Assert.Equal([1.0, 5.0], list.Select(b => b.Start));
    }

    [Fact]
    public void ABlurWithANonFiniteAreaIsDropped() =>
        Assert.Null(new RecorderBlurRegion(1, 3, new RectD(double.NaN, 0.1, 0.2, 0.2)).Sanitized(10));

    // ---- Documents: defaults, round trips and tolerance ---------------------------------------------------------

    [Fact]
    public void ADefaultDocumentHasTheValuesANewRecordingGets()
    {
        var doc = new RecorderEditDocument();
        Assert.Equal(0, doc.TrimStart);
        Assert.Equal(0, doc.TrimEnd);
        Assert.Equal("balanced", doc.Quality);
        Assert.Equal(1, doc.ExportSpeed);
        Assert.True(doc.KeepsSystemAudio);
        Assert.Equal("video", doc.ExportFormat);
        Assert.Equal(75, doc.GifScalePercent);
        Assert.Equal("medium", doc.GifSize);
        Assert.Equal(12, doc.GifFrameRate);
        Assert.Equal("", doc.Backdrop);
        Assert.Equal("original", doc.Aspect);
        Assert.True(doc.ShowsPointer);
        Assert.Equal("smooth", doc.PointerSmoothing);
        Assert.Equal(1, doc.PointerSize);
        Assert.True(doc.ShowsClickRing);
        Assert.True(doc.ZoomEnabled);
        Assert.Equal(1.8, doc.ZoomAmount);
        Assert.False(doc.ZoomsOnTyping);
        Assert.Empty(doc.Cuts);
        Assert.Empty(doc.ZoomSegments);
        Assert.False(doc.ZoomsGenerated);
        Assert.Empty(doc.Texts);
        Assert.Empty(doc.Images);
        Assert.Empty(doc.Blurs);
        Assert.True(doc.KeepsMicrophone);
        Assert.Equal(1, doc.SystemAudioGain);
        Assert.Equal(1, doc.MicrophoneGain);
    }

    [Fact]
    public void ARecordingNobodyTouchedIsNotTreatedAsEdited()
    {
        var doc = new RecorderEditDocument();
        Assert.False(doc.IsEdited(12));
        Assert.False(doc.ZoomsOnTyping);
    }

    [Fact]
    public void MovingAHandleMarksTheRecordingAsEdited()
    {
        Assert.True(new RecorderEditDocument { TrimStart = 3 }.IsEdited(12));
        Assert.True(new RecorderEditDocument { TrimEnd = 8 }.IsEdited(12));
    }

    [Fact]
    public void AnyContentOrAudioChangeCountsAsAnEdit()
    {
        Assert.True(new RecorderEditDocument { KeepsSystemAudio = false }.IsEdited(12));
        Assert.True(new RecorderEditDocument { KeepsMicrophone = false }.IsEdited(12));
        Assert.True(new RecorderEditDocument { SystemAudioGain = 0.5 }.IsEdited(12));
        Assert.True(new RecorderEditDocument { MicrophoneGain = 0.5 }.IsEdited(12));
        Assert.True(new RecorderEditDocument { Cuts = [new RecorderTimeline.Cut(1, 2)] }.IsEdited(12));
        Assert.True(new RecorderEditDocument { ZoomSegments = [new RecorderTimeline.ZoomSegment(1, 3, 2)] }.IsEdited(12));
        Assert.True(new RecorderEditDocument { Texts = [Caption] }.IsEdited(12));
        Assert.True(new RecorderEditDocument { Images = [Mark] }.IsEdited(12));
        Assert.True(new RecorderEditDocument { Blurs = [Blur] }.IsEdited(12));
        Assert.True(new RecorderEditDocument { ExportSpeed = 1.25 }.IsEdited(10));
    }

    [Fact]
    public void ADamagedEditIsRepairedInsteadOfWedgingTheEditor()
    {
        var repaired = new RecorderEditDocument { TrimStart = 100, TrimEnd = -5 }.Sanitized(12);
        Assert.True(repaired.TrimStart >= 0 && repaired.TrimEnd <= 12);
        Assert.True(repaired.Trim(12).Duration > 0);
    }

    [Fact]
    public void AnEditWrittenNextToTheRecordingComesBackExactlyAsItWas()
    {
        var doc = new RecorderEditDocument
        {
            TrimStart = 1, TrimEnd = 4, KeepsSystemAudio = false, ZoomsOnTyping = true, KeepsMicrophone = false,
            SystemAudioGain = 0.6, MicrophoneGain = 1.5,
        };
        var back = RecorderEditDocument.Decoded(doc.Encoded());
        Assert.Equal(doc, back);
        Assert.Equal(1, back.TrimStart);
        Assert.Equal(1.5, back.MicrophoneGain);
        Assert.True(back.ZoomsOnTyping);
    }

    [Fact]
    public void ADocumentWithEveryListRoundTrips()
    {
        var doc = new RecorderEditDocument
        {
            Quality = "high", ExportFormat = "gif", GifScalePercent = 37, GifFrameRate = 24, GifSize = "large",
            Aspect = "wide", PointerSmoothing = "cinematic", PointerSize = 1.5, ZoomAmount = 2.4, ZoomsGenerated = true,
            Backdrop = new BackdropStyle { Kind = BackdropKind.Preset, PresetId = "ocean", Padding = 0.3 }.Encoded(),
            Cuts = [new RecorderTimeline.Cut(2, 4)],
            ZoomSegments = [new RecorderTimeline.ZoomSegment(1, 3, 2.2, 0.2, 0.3), new RecorderTimeline.ZoomSegment(5, 7, 1.5)],
            Texts = [new RecorderTextOverlay("Héllo \U0001F600", 1, 3, RecorderAnchor.TopTrailing, 0.1, RecorderTextPalette.Yellow)],
            Images = [new RecorderImageOverlay(@"C:\Users\me\logo.png", 0, 5, RecorderAnchor.Center, 0.3, 0.7)],
            Blurs = [new RecorderBlurRegion(1, 2, new RectD(0.1, 0.2, 0.3, 0.4), 4)],
        };
        Assert.Equal(doc, RecorderEditDocument.Decoded(doc.Encoded()));
    }

    [Fact]
    public void TheJsonUsesUpstreamsCamelCaseNames()
    {
        var json = JsonNode.Parse(new RecorderEditDocument
        {
            ZoomSegments = [new RecorderTimeline.ZoomSegment(1, 3, 2, 0.2, 0.3)],
            Texts = [Caption], Images = [Mark], Blurs = [Blur], Cuts = [new RecorderTimeline.Cut(1, 2)],
        }.Encoded()!)!.AsObject();
        foreach (var key in new[]
        {
            "trimStart", "trimEnd", "quality", "exportSpeed", "keepsSystemAudio", "exportFormat", "gifScalePercent", "gifSize",
            "gifFrameRate", "backdrop", "aspect", "showsPointer", "pointerSmoothing", "pointerSize", "showsClickRing", "zoomEnabled",
            "zoomAmount", "zoomsOnTyping", "cuts", "zoomSegments", "zoomsGenerated", "texts", "images", "blurs", "keepsMicrophone",
            "systemAudioGain", "microphoneGain",
        })
            Assert.True(json.ContainsKey(key), key);
        Assert.Equal(27, json.Count);
        var zoom = json["zoomSegments"]![0]!.AsObject();
        Assert.Equal(["id", "start", "end", "amount", "focusX", "focusY"], zoom.Select(p => p.Key));
        Assert.Equal(["id", "text", "start", "end", "anchor", "size", "palette"], json["texts"]![0]!.AsObject().Select(p => p.Key));
        Assert.Equal(["id", "path", "start", "end", "anchor", "size", "opacity"], json["images"]![0]!.AsObject().Select(p => p.Key));
        Assert.Equal(["id", "start", "end", "x", "y", "width", "height", "strength"], json["blurs"]![0]!.AsObject().Select(p => p.Key));
        Assert.Equal(["start", "end"], json["cuts"]![0]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void AZoomWithoutAFocusOmitsTheFocusKeys()
    {
        var json = JsonNode.Parse(new RecorderEditDocument { ZoomSegments = [new RecorderTimeline.ZoomSegment(1, 3, 2)] }.Encoded()!)!;
        var zoom = json["zoomSegments"]![0]!.AsObject();
        Assert.False(zoom.ContainsKey("focusX"));
        Assert.False(zoom.ContainsKey("focusY"));
    }

    [Fact]
    public void IdsAreWrittenUpperCaseLikeSwiftWritesThem()
    {
        var id = Guid.Parse("7f2b1e0c-8b3a-4e43-9c66-0a8e0d8e2d11");
        var json = JsonNode.Parse(new RecorderEditDocument { Blurs = [new RecorderBlurRegion(0, 2, id: id)] }.Encoded()!)!;
        Assert.Equal("7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11", json["blurs"]![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void ADocumentWritesUpstreamsRawValuesForItsChoices()
    {
        var json = JsonNode.Parse(new RecorderEditDocument().Applying(RecorderLook.Raw).Encoded()!)!;
        Assert.Equal("off", json["pointerSmoothing"]!.GetValue<string>());
        Assert.Equal("original", json["aspect"]!.GetValue<string>());
        Assert.Equal("balanced", json["quality"]!.GetValue<string>());
        Assert.Equal("video", json["exportFormat"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("{\"trimStart\":")]
    public void AnUnreadableEditOpensTheRecordingUntouchedInsteadOfFailing(string text) =>
        Assert.Equal(new RecorderEditDocument(), RecorderEditDocument.Decoded(text));

    [Fact]
    public void NoEditFileAtAllIsTheDefaultDocument()
    {
        Assert.Equal(new RecorderEditDocument(), RecorderEditDocument.Decoded((string?)null));
        Assert.Equal(new RecorderEditDocument(), RecorderEditDocument.DecodedBytes(null));
        Assert.Equal(new RecorderEditDocument(), RecorderEditDocument.DecodedBytes([]));
    }

    [Fact]
    public void BytesThatAreNotUtf8AreTheDefaultDocument() =>
        Assert.Equal(new RecorderEditDocument(), RecorderEditDocument.DecodedBytes([0xFF, 0xFE, 0x7B, 0x80]));

    [Fact]
    public void TheDocumentReadsFromTheFilesUtf8Bytes()
    {
        var doc = new RecorderEditDocument { TrimStart = 2, Texts = [new RecorderTextOverlay("Ünï", 0, 3)] };
        Assert.Equal(doc, RecorderEditDocument.DecodedBytes(System.Text.Encoding.UTF8.GetBytes(doc.Encoded()!)));
    }

    [Fact]
    public void ALegacyDocumentWithOneFieldKeepsItAndDefaultsTheRest()
    {
        var legacy = RecorderEditDocument.Decoded("""{"gifFrameRate":24}""");
        Assert.Equal(RecorderExportFormat.Video, legacy.ResolvedExportFormat);
        Assert.Equal(75, legacy.ResolvedGifScalePercent);
        Assert.Equal(24, legacy.ResolvedGifFrameRate);
    }

    [Fact]
    public void OlderEditDocumentsRetainTheirEditsAndDefaultToNormalSpeed()
    {
        var legacy = RecorderEditDocument.Decoded("""{"trimStart":2,"trimEnd":12,"keepsSystemAudio":false}""");
        Assert.Equal(1, legacy.ExportSpeed);
        Assert.Equal(2, legacy.TrimStart);
        Assert.Equal(12, legacy.TrimEnd);
        Assert.False(legacy.KeepsSystemAudio);
    }

    [Fact]
    public void AMistypedFieldTakesTheNewRecordingValueWithoutLosingTheRest()
    {
        var doc = RecorderEditDocument.Decoded("""{"trimStart":"soon","trimEnd":9,"showsPointer":"yes","gifFrameRate":2.5,"quality":7,"cuts":"none"}""");
        Assert.Equal(0, doc.TrimStart);
        Assert.Equal(9, doc.TrimEnd);
        Assert.True(doc.ShowsPointer);
        Assert.Equal(12, doc.GifFrameRate);
        Assert.Equal("balanced", doc.Quality);
        Assert.Empty(doc.Cuts);
    }

    [Fact]
    public void AnEntryThatCannotBeReadIsSkippedAndTheRestKept()
    {
        var doc = RecorderEditDocument.Decoded("""
            {"cuts":[{"start":1,"end":2},{"start":"x"},7,{"end":3}],
             "texts":[{"text":"keep","start":0,"end":2},{"text":"no times"}],
             "zoomSegments":[{"start":1,"end":3,"amount":2},null]}
            """);
        Assert.Equal([new RecorderTimeline.Cut(1, 2)], doc.Cuts);
        Assert.Equal(["keep"], doc.Texts.Select(t => t.Text));
        Assert.Single(doc.ZoomSegments);
    }

    [Fact]
    public void AnUnknownAnchorOrPaletteTakesTheDefaultInsteadOfFailingTheDocument()
    {
        var doc = RecorderEditDocument.Decoded("""
            {"texts":[{"text":"a","start":0,"end":2,"anchor":"sideways","palette":"mauve"}],
             "images":[{"path":"C:\\a.png","start":0,"end":2,"anchor":"nowhere"}]}
            """);
        Assert.Equal(RecorderAnchor.Bottom, doc.Texts[0].Anchor);
        Assert.Equal(RecorderTextPalette.White, doc.Texts[0].Palette);
        Assert.Equal(RecorderAnchor.BottomTrailing, doc.Images[0].Anchor);
    }

    [Fact]
    public void AnOverlayWithoutAnIdGetsOne()
    {
        var doc = RecorderEditDocument.Decoded("""{"texts":[{"text":"a","start":0,"end":2}]}""");
        Assert.NotEqual(Guid.Empty, doc.Texts[0].Id);
    }

    [Fact]
    public void UnknownExtraFieldsAreIgnored() =>
        Assert.Equal(3, RecorderEditDocument.Decoded("""{"futureThing":{"a":1},"trimStart":3}""").TrimStart);

    [Fact]
    public void ANonFiniteValueCannotBeWritten() =>
        Assert.Null(new RecorderEditDocument { ZoomAmount = double.NaN }.Encoded());

    [Fact]
    public void ACustomExportSpeedRoundTripsWithCutsAndAudioSettings()
    {
        var custom = new RecorderEditDocument
        {
            TrimStart = 2, TrimEnd = 12, ExportSpeed = 1.37, KeepsSystemAudio = false,
            Cuts = [new RecorderTimeline.Cut(4, 6)], MicrophoneGain = 0.5,
        };
        Assert.Equal(custom, RecorderEditDocument.Decoded(custom.Encoded()));
    }

    [Fact]
    public void DocumentsWithSameContentAreEqualAndDifferentContentIsNot()
    {
        var a = new RecorderEditDocument { Cuts = [new RecorderTimeline.Cut(1, 2)] };
        var b = new RecorderEditDocument { Cuts = [new RecorderTimeline.Cut(1, 2)] };
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, a with { Cuts = [new RecorderTimeline.Cut(1, 3)] });
        Assert.NotEqual(a, a with { Texts = [Caption] });
    }

    // ---- Documents: export values --------------------------------------------------------------------------

    [Fact]
    public void VideoAndGifRetainIndependentScales()
    {
        var doc = new RecorderEditDocument { ExportFormat = "gif", GifScalePercent = 37, GifFrameRate = 24, Quality = "high" };
        Assert.Equal(1, doc.OutputScale(RecorderExportFormat.Video));
        Assert.Equal(0.37, doc.OutputScale(RecorderExportFormat.Gif));
        Assert.Equal(0.5, (doc with { Quality = "small" }).OutputScale(RecorderExportFormat.Video));
    }

    [Fact]
    public void FormatCustomGifScaleAndFpsRoundTrip()
    {
        var doc = new RecorderEditDocument { ExportFormat = "gif", GifScalePercent = 37, GifFrameRate = 24, Quality = "high" };
        Assert.Equal(doc, RecorderEditDocument.Decoded(doc.Encoded()));
    }

    [Fact]
    public void InvalidExportValuesFallBackOrClamp()
    {
        var repaired = new RecorderEditDocument { ExportFormat = "invalid", GifScalePercent = 999, GifFrameRate = 51 }.Sanitized(12);
        Assert.Equal("video", repaired.ExportFormat);
        Assert.Equal(100, repaired.GifScalePercent);
        Assert.Equal(12, repaired.GifFrameRate);
    }

    [Fact]
    public void GifSettingsEnforceBothRangeBoundaries()
    {
        var doc = new RecorderEditDocument { GifScalePercent = -1, GifFrameRate = 0 };
        Assert.Equal(1, doc.ResolvedGifScalePercent);
        Assert.Equal(12, doc.ResolvedGifFrameRate);
        Assert.Equal(1, RecorderSupport.SanitizedGifFrameRate(1));
        Assert.Equal(50, RecorderSupport.SanitizedGifFrameRate(50));
    }

    [Fact]
    public void TheSettingsValueMp4ReadsAsVideoInADocument() =>
        Assert.Equal(RecorderExportFormat.Video, new RecorderEditDocument { ExportFormat = "mp4" }.ResolvedExportFormat);

    [Fact]
    public void NewRecordingsRetainNormalExportSpeed()
    {
        var original = new RecorderEditDocument();
        Assert.Equal(1, original.ExportSpeed);
        Assert.Equal(10, original.ExportDuration(10));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0)]
    [InlineData(-1)]
    public void SanitizingRemovesInvalidExportSpeeds(double invalid) =>
        Assert.Equal(1, new RecorderEditDocument { ExportSpeed = invalid }.Sanitized(10).ExportSpeed);

    private static readonly RecorderEditDocument Custom = new()
    {
        TrimStart = 2, TrimEnd = 12, ExportSpeed = 1.37, KeepsSystemAudio = false,
        Cuts = [new RecorderTimeline.Cut(4, 6)], MicrophoneGain = 0.5,
    };

    [Fact]
    public void SpeedIsAppliedAfterTrimmingAndCutsNotBefore()
    {
        var accelerated = Custom with { ExportSpeed = 1.25 };
        Assert.Equal(8, accelerated.OutputDuration(20));
        Assert.Equal(6.4, accelerated.ExportDuration(20), 6);
    }

    [Fact]
    public void ExportSpeedNeverRewritesTheSourceRanges()
    {
        var accelerated = Custom with { ExportSpeed = 1.25 };
        Assert.Equal([new RecorderRange(2, 4), new RecorderRange(6, 12)], accelerated.KeptRanges(20));
    }

    [Fact]
    public void OverlayLookupMapsTheExportClockBackAcrossACut()
    {
        var accelerated = Custom with { ExportSpeed = 1.25 };
        var source = RecorderTimeline.SourceTime(
            accelerated.ExportTiming.SourceTime(2.4), accelerated.Trim(20), accelerated.Cuts);
        Assert.Equal(7, source, 6);
    }

    [Fact]
    public void PreviewDurationIsUnchangedEvenWhenTheExportIsSlowed()
    {
        var slowed = Custom with { ExportSpeed = 0.5 };
        Assert.Equal(8, slowed.OutputDuration(20));
        Assert.Equal(16, slowed.ExportDuration(20));
    }

    [Fact]
    public void ExportOnlyChangesDoNotRebuildPreviewTimingPictureOrAudio()
    {
        var accelerated = Custom with { ExportSpeed = 1.25 };
        var slowed = accelerated with { ExportSpeed = 0.5 };
        Assert.False(accelerated.AffectsTiming(slowed));
        Assert.False(accelerated.AffectsPicture(slowed));
        Assert.False(accelerated.AffectsAudio(slowed));
        Assert.NotEqual(accelerated, slowed);
    }

    [Fact]
    public void ChangingOnlyTheExportSpeedCountsAsAnEdit() =>
        Assert.True(new RecorderEditDocument { ExportSpeed = 1.25 }.IsEdited(10));

    [Fact]
    public void VisualLooksAndPresetsLeaveTheExportSpeedAlone()
    {
        Assert.Equal(1.37, Custom.Applying(RecorderLook.Studio).ExportSpeed);
        Assert.Equal(1.37, RecorderEditPreset.From("Look", new RecorderEditDocument()).ApplyingTo(Custom).ExportSpeed);
    }

    [Fact]
    public void GifSamplingUsesTheAcceleratedOutputDuration()
    {
        var faster = new RecorderEditDocument { ExportSpeed = 2 };
        var slower = new RecorderEditDocument { ExportSpeed = 0.5 };
        Assert.Equal(180, RecorderSupport.GifFrameCount(faster.ExportDuration(30), 12));
        Assert.Equal(480, RecorderSupport.GifFrameCount(slower.ExportDuration(20), 12));
        Assert.Equal(60, RecorderSupport.GifFrameCount(faster.ExportDuration(10), 12));
    }

    [Fact]
    public void AnEntirelyCutRecordingStaysEmptyAtAnySpeed() =>
        Assert.Equal(0, new RecorderEditDocument { ExportSpeed = 4, Cuts = [new RecorderTimeline.Cut(0, 10)] }.ExportDuration(10));

    // ---- Documents: zooms ---------------------------------------------------------------------------------

    private static readonly IReadOnlyList<RecorderTimeline.ZoomSegment> Generated = [new RecorderTimeline.ZoomSegment(2, 5, 1.8)];

    [Fact]
    public void TurningAutomaticZoomBackOnRecoversAZoomThatWasDeleted()
    {
        double? asked = null;
        var recovered = new RecorderEditDocument { ZoomEnabled = true, ZoomsGenerated = true }
            .RestoringAutomaticZooms(amount => { asked = amount; return Generated; });
        Assert.Equal(Generated, recovered.ZoomSegments);
        Assert.True(recovered.ZoomsGenerated);
        Assert.Equal(1.8, asked);
    }

    [Fact]
    public void TheGeneratorIsHandedTheSanitisedZoomAmount()
    {
        double? asked = null;
        new RecorderEditDocument { ZoomAmount = 99 }.RestoringAutomaticZooms(amount => { asked = amount; return Generated; });
        Assert.Equal(3.0, asked);
    }

    [Fact]
    public void ARecordingWithAutomaticZoomsOffStartsWithoutZooms()
    {
        var called = false;
        var doc = new RecorderEditDocument { ZoomEnabled = false }.RestoringAutomaticZooms(_ => { called = true; return Generated; });
        Assert.Empty(doc.ZoomSegments);
        Assert.False(called);
    }

    [Fact]
    public void RecoveringNeverReplacesAZoomThatIsStillOnTheTimeline()
    {
        var intentional = new RecorderTimeline.ZoomSegment(2, 4, 2.2, 0.2, 0.3);
        var doc = new RecorderEditDocument { ZoomEnabled = true, ZoomSegments = [intentional] };
        var called = false;
        var result = doc.RestoringAutomaticZooms(_ => { called = true; return Generated; });
        Assert.Equal([intentional], result.ZoomSegments);
        Assert.False(called);
    }

    [Fact]
    public void NothingGeneratedLeavesTheDocumentAsItWas()
    {
        var doc = new RecorderEditDocument { ZoomEnabled = true };
        Assert.Same(doc, doc.RestoringAutomaticZooms(_ => []));
    }

    [Fact]
    public void ActiveZoomsAreNormalizedAndEmptyWhenTheEffectIsOff()
    {
        var doc = new RecorderEditDocument
        {
            ZoomSegments = [new RecorderTimeline.ZoomSegment(1, 4, 2), new RecorderTimeline.ZoomSegment(3, 6, 2)],
        };
        Assert.Equal(2, doc.ActiveZoomSegments(20).Count);
        Assert.Empty((doc with { ZoomEnabled = false }).ActiveZoomSegments(20));
    }

    // ---- Documents: looks ---------------------------------------------------------------------------------

    [Fact]
    public void TheStudioLookTurnsOnEverythingItPromises()
    {
        var studio = new RecorderEditDocument().Applying(RecorderLook.Studio);
        Assert.True(studio.ZoomEnabled && studio.ShowsPointer && studio.ShowsClickRing);
        Assert.NotEqual("", studio.Backdrop);
        var backdrop = studio.ResolvedBackdrop;
        Assert.Equal(BackdropKind.Preset, backdrop.Kind);
        Assert.Equal("graphite", backdrop.PresetId);
        Assert.Equal(0.45, backdrop.Padding);
        Assert.Equal(0.35, backdrop.CornerRadius);
    }

    [Fact]
    public void TheRawLookLeavesTheRecordingExactlyAsItWas()
    {
        var bare = new RecorderEditDocument().Applying(RecorderLook.Raw);
        Assert.False(bare.ZoomEnabled);
        Assert.False(bare.ShowsClickRing);
        Assert.Equal("", bare.Backdrop);
    }

    [Fact]
    public void RawStillDrawsThePointerButEasesNothing()
    {
        var bare = new RecorderEditDocument().Applying(RecorderLook.Raw);
        Assert.True(bare.ShowsPointer);
        Assert.Equal(PointerSmoothing.Off, bare.ResolvedSmoothing);
    }

    [Fact]
    public void TheCleanLookSmoothsAndZoomsWithoutPuttingAnythingBehindIt()
    {
        var clean = new RecorderEditDocument().Applying(RecorderLook.Clean);
        Assert.True(clean.ZoomEnabled);
        Assert.Equal("", clean.Backdrop);
        Assert.Equal(PointerSmoothing.Smooth, clean.ResolvedSmoothing);
    }

    [Fact]
    public void ALookOnlyChangesLookValues()
    {
        var edited = new RecorderEditDocument { TrimStart = 1, Cuts = [new RecorderTimeline.Cut(1, 2)], Texts = [Caption], PointerSize = 1.6 };
        var studio = edited.Applying(RecorderLook.Studio);
        Assert.Equal(edited.TrimStart, studio.TrimStart);
        Assert.Equal(edited.Cuts, studio.Cuts);
        Assert.Equal(edited.Texts, studio.Texts);
        Assert.Equal(1.6, studio.PointerSize);
    }

    [Theory]
    [InlineData(RecorderLook.Raw)]
    [InlineData(RecorderLook.Clean)]
    [InlineData(RecorderLook.Studio)]
    public void ADocumentMatchesTheLookJustApplied(RecorderLook look)
    {
        var doc = new RecorderEditDocument().Applying(look);
        Assert.True(doc.Matches(look));
        foreach (var other in Enum.GetValues<RecorderLook>().Where(l => l != look))
            Assert.False(doc.Matches(other));
    }

    [Fact]
    public void ChangingAValueAfterALookNoLongerMatchesIt()
    {
        var studio = new RecorderEditDocument().Applying(RecorderLook.Studio);
        Assert.False((studio with { ZoomEnabled = false }).Matches(RecorderLook.Studio));
    }

    // ---- Documents: what changed --------------------------------------------------------------------------

    [Fact]
    public void AddingAPictureRedrawsThePreviewWithoutRebuildingTheTimeline()
    {
        var marked = RecorderEditDocument.Decoded(new RecorderEditDocument { Images = [Mark] }.Encoded());
        Assert.Equal([Mark], marked.Images);
        Assert.True(new RecorderEditDocument().AffectsPicture(marked));
        Assert.False(new RecorderEditDocument().AffectsTiming(marked));
        Assert.True(marked.IsEdited(10));
    }

    [Fact]
    public void AddingABlurRedrawsThePreviewWithoutRebuildingTheTimeline()
    {
        var blurred = RecorderEditDocument.Decoded(new RecorderEditDocument { Blurs = [Blur] }.Encoded());
        Assert.Equal([Blur], blurred.Blurs);
        Assert.True(new RecorderEditDocument().AffectsPicture(blurred));
        Assert.False(new RecorderEditDocument().AffectsTiming(blurred));
        Assert.True(blurred.IsEdited(10));
    }

    [Fact]
    public void CutsAndTrimRebuildTheTimeline()
    {
        var plain = new RecorderEditDocument();
        Assert.True(plain.AffectsTiming(plain with { TrimStart = 1 }));
        Assert.True(plain.AffectsTiming(plain with { TrimEnd = 5 }));
        Assert.True(plain.AffectsTiming(plain with { Cuts = [new RecorderTimeline.Cut(1, 2)] }));
        Assert.False(plain.AffectsTiming(plain with { KeepsMicrophone = false }));
    }

    [Fact]
    public void DraggingATrimHandleNeverRebuildsThePicture() =>
        Assert.False(new RecorderEditDocument().AffectsPicture(new RecorderEditDocument { TrimStart = 3 }));

    [Fact]
    public void AudioChangesAreTheOnlyOnesThatAffectAudio()
    {
        var plain = new RecorderEditDocument();
        Assert.True(plain.AffectsAudio(plain with { KeepsSystemAudio = false }));
        Assert.True(plain.AffectsAudio(plain with { KeepsMicrophone = false }));
        Assert.True(plain.AffectsAudio(plain with { SystemAudioGain = 0.4 }));
        Assert.True(plain.AffectsAudio(plain with { MicrophoneGain = 0.4 }));
        Assert.False(plain.AffectsAudio(plain with { ZoomAmount = 2 }));
    }

    [Fact]
    public void EveryLookValueAffectsThePicture()
    {
        var plain = new RecorderEditDocument();
        Assert.True(plain.AffectsPicture(plain with { Backdrop = "x" }));
        Assert.True(plain.AffectsPicture(plain with { Aspect = "wide" }));
        Assert.True(plain.AffectsPicture(plain with { ShowsPointer = false }));
        Assert.True(plain.AffectsPicture(plain with { PointerSmoothing = "off" }));
        Assert.True(plain.AffectsPicture(plain with { PointerSize = 2 }));
        Assert.True(plain.AffectsPicture(plain with { ShowsClickRing = false }));
        Assert.True(plain.AffectsPicture(plain with { ZoomEnabled = false }));
        Assert.True(plain.AffectsPicture(plain with { ZoomAmount = 2.5 }));
        Assert.True(plain.AffectsPicture(plain with { Texts = [Caption] }));
    }

    // ---- Documents: sanitising ----------------------------------------------------------------------------

    [Fact]
    public void SanitisingBringsEveryFieldBackToSomethingUsable()
    {
        var wrecked = new RecorderEditDocument
        {
            Quality = "ultra", Aspect = "tall", PointerSmoothing = "wobbly", PointerSize = 99, ZoomAmount = 0,
            SystemAudioGain = 9, MicrophoneGain = -3, GifSize = "huge", Backdrop = "not json",
        }.Sanitized(10);
        Assert.Equal("balanced", wrecked.Quality);
        Assert.Equal("original", wrecked.Aspect);
        Assert.Equal("smooth", wrecked.PointerSmoothing);
        Assert.Equal(2, wrecked.PointerSize);
        Assert.Equal(1.2, wrecked.ZoomAmount);
        Assert.Equal(1, wrecked.SystemAudioGain);
        Assert.Equal(0, wrecked.MicrophoneGain);
        Assert.Equal("medium", wrecked.GifSize);
        Assert.Equal("", wrecked.Backdrop);
    }

    [Fact]
    public void ASanitisedDocumentKeepsAValidBackdrop()
    {
        var backdrop = new BackdropStyle { Kind = BackdropKind.Preset, PresetId = "sunset", Padding = 0.2 }.Encoded();
        Assert.Equal(backdrop, new RecorderEditDocument { Backdrop = backdrop }.Sanitized(10).Backdrop);
    }

    [Fact]
    public void SanitisingNormalizesTheTimelineAndOverlayLists()
    {
        var doc = new RecorderEditDocument
        {
            Cuts = [new RecorderTimeline.Cut(2, 6), new RecorderTimeline.Cut(5, 9), new RecorderTimeline.Cut(15, 15.01)],
            ZoomSegments = [new RecorderTimeline.ZoomSegment(1, 4, 2), new RecorderTimeline.ZoomSegment(3, 6, 2)],
            Texts = [new RecorderTextOverlay("x", 5, 5.05)],
            Images = [new RecorderImageOverlay("", 1, 5)],
            Blurs = [new RecorderBlurRegion(4, 4.05)],
        }.Sanitized(10);
        Assert.Equal([new RecorderTimeline.Cut(2, 9)], doc.Cuts);
        Assert.Equal(2, doc.ZoomSegments.Count);
        Assert.Empty(doc.Texts);
        Assert.Empty(doc.Images);
        Assert.Empty(doc.Blurs);
    }

    [Fact]
    public void ADamagedPictureBlurOrCaptionIsDroppedByTheSameRepairThatFixesEveryOtherField()
    {
        Assert.Empty(new RecorderEditDocument { Images = [new RecorderImageOverlay("", 1, 5)] }.Sanitized(10).Images);
        Assert.Empty(new RecorderEditDocument { Blurs = [new RecorderBlurRegion(4, 4.05)] }.Sanitized(10).Blurs);
    }

    [Fact]
    public void SanitisingIsIdempotent()
    {
        var once = new RecorderEditDocument { TrimStart = 50, ExportSpeed = 99, GifScalePercent = 500 }.Sanitized(10);
        Assert.Equal(once, once.Sanitized(10));
    }

    [Fact]
    public void TheTrimOfADocumentIsInsideTheRecording()
    {
        var trim = new RecorderEditDocument { TrimStart = 2, TrimEnd = 99 }.Trim(12);
        Assert.Equal(new RecorderTrim(2, 12), trim);
    }

    // ---- Presets ------------------------------------------------------------------------------------------

    [Fact]
    public void AnEditorPresetChangesTheLookWithoutTouchingTimelineEdits()
    {
        var styled = new RecorderEditDocument { Backdrop = "style", ZoomAmount = 2.4, Texts = [new RecorderTextOverlay("Keep", 0, 1)] };
        var preset = RecorderEditPreset.From("Demo", styled);
        styled = styled with { Backdrop = "other", Texts = [.. styled.Texts, new RecorderTextOverlay("Also keep", 1, 2)] };
        var applied = preset.ApplyingTo(styled);
        Assert.Equal("style", applied.Backdrop);
        Assert.Equal(2.4, applied.ZoomAmount);
        Assert.Equal(2, applied.Texts.Count);
    }

    [Fact]
    public void APresetFromOlderVersionsLeavesTheRecordingsPicturesAlone()
    {
        var withPicture = new RecorderEditDocument { Images = [Mark] };
        var legacy = RecorderEditPreset.From("Old", new RecorderEditDocument()) with { Images = null };
        Assert.Equal([Mark], legacy.ApplyingTo(withPicture).Images);
    }

    [Fact]
    public void APresetWithPicturesReplacesTheRecordingsPictures()
    {
        var other = new RecorderImageOverlay(@"C:\other.png", 0, 3);
        var preset = RecorderEditPreset.From("Brand", new RecorderEditDocument { Images = [other] });
        Assert.Equal([other], preset.ApplyingTo(new RecorderEditDocument { Images = [Mark] }).Images);
    }

    [Fact]
    public void APresetCapturesTheLookHalfOfADocument()
    {
        var doc = new RecorderEditDocument
        {
            Backdrop = "b", Aspect = "wide", ShowsPointer = false, PointerSmoothing = "light", PointerSize = 1.4,
            ShowsClickRing = false, ZoomEnabled = false, ZoomAmount = 2.2,
        };
        var preset = RecorderEditPreset.From("P", doc);
        Assert.Equal("P", preset.Name);
        Assert.Equal(doc.Aspect, preset.Aspect);
        Assert.Equal(doc.ZoomAmount, preset.ZoomAmount);
        Assert.Equal(doc.PointerSize, preset.PointerSize);
        Assert.False(preset.ShowsPointer);
        Assert.False(preset.ShowsClickRing);
    }

    [Fact]
    public void ARenamedPresetKeepsItsIdentity()
    {
        var preset = RecorderEditPreset.From("A", new RecorderEditDocument());
        Assert.Equal(preset.Id, (preset with { Name = "B" }).Id);
    }

    [Fact]
    public void PresetListsRoundTripThroughTheSetting()
    {
        var presets = new[]
        {
            RecorderEditPreset.From("Work", new RecorderEditDocument { Images = [Mark] }),
            RecorderEditPreset.From("Plain", new RecorderEditDocument()) with { Images = null },
        };
        Assert.Equal(presets, RecorderEditPreset.DecodeList(RecorderEditPreset.EncodeList(presets)));
    }

    [Fact]
    public void ThePresetJsonUsesUpstreamsNames()
    {
        var json = JsonNode.Parse(RecorderEditPreset.EncodeList([RecorderEditPreset.From("A", new RecorderEditDocument { Images = [Mark] })]))!;
        Assert.Equal(
            ["id", "name", "backdrop", "aspect", "showsPointer", "pointerSmoothing", "pointerSize", "showsClickRing", "zoomEnabled", "zoomAmount", "images"],
            json[0]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void APresetWithNoPictureListOmitsTheKey()
    {
        var json = JsonNode.Parse(RecorderEditPreset.EncodeList([RecorderEditPreset.From("A", new RecorderEditDocument()) with { Images = null }]))!;
        Assert.False(json[0]!.AsObject().ContainsKey("images"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("  ")]
    public void NothingOrAnEmptyListIsNoPresets(string text) =>
        Assert.Empty(RecorderEditPreset.DecodeList(text)!);

    [Theory]
    [InlineData("broken")]
    [InlineData("{}")]
    [InlineData("[1,2]")]
    [InlineData("[{\"name\":\"no id\"}]")]
    [InlineData("[{\"id\":\"not a guid\",\"name\":\"x\"}]")]
    [InlineData("[{\"id\":\"7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11\"}]")]
    public void AnythingThatIsNotAListOfPresetsIsNull(string text) =>
        Assert.Null(RecorderEditPreset.DecodeList(text));

    // ---- Backup portability -------------------------------------------------------------------------------

    private static SettingsStore Store()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        return store;
    }

    private static string PresetsWithPicture(Guid id, string path = @"C:\Private\logo.png") =>
        RecorderEditPreset.EncodeList([RecorderEditPreset.From("Work", new RecorderEditDocument { Images = [new RecorderImageOverlay(path, 0, 3)] }, id)]);

    [Fact]
    public void ABackupKeepsAPresetsLookButNeverItsPicturePath()
    {
        var store = Store();
        store.Set(DefaultsKey.RecorderEditorPresets, PresetsWithPicture(Guid.NewGuid()));
        var json = SettingsBackup.Export(store);
        Assert.DoesNotContain("logo.png", json);
        Assert.DoesNotContain("Private", json);
        Assert.Contains("Work", json);
    }

    [Fact]
    public void ThePortablePresetsAreTheSameLooksWithoutPictures()
    {
        var id = Guid.NewGuid();
        var portable = RecorderEditPreset.DecodeList(RecorderPresetPortability.PortablePresets(PresetsWithPicture(id)))!;
        Assert.Single(portable);
        Assert.Equal(id, portable[0].Id);
        Assert.Equal("Work", portable[0].Name);
        Assert.Null(portable[0].Images);
    }

    [Fact]
    public void ADamagedPresetSettingExportsAsAnEmptyList() =>
        Assert.Equal("[]", RecorderPresetPortability.PortablePresets("broken"));

    [Fact]
    public void ADefaultStoreExportsAnEmptyPresetList()
    {
        var json = SettingsBackup.Export(Store());
        Assert.Equal("[]", JsonNode.Parse(json)!["settings"]![DefaultsKey.RecorderEditorPresets]!.GetValue<string>());
    }

    [Fact]
    public void ImportingBackIntoThisPcKeepsThePicturesItAlreadyOwns()
    {
        var id = Guid.NewGuid();
        var store = Store();
        store.Set(DefaultsKey.RecorderEditorPresets, PresetsWithPicture(id));
        var backup = SettingsBackup.Export(store);

        SettingsBackup.Import(store, backup);

        var after = RecorderEditPreset.DecodeList(store.GetString(DefaultsKey.RecorderEditorPresets))!;
        Assert.Equal(@"C:\Private\logo.png", after.Single().Images!.Single().Path);
    }

    [Fact]
    public void ImportingOnAnotherPcGivesPresetsNoPicturePaths()
    {
        var id = Guid.NewGuid();
        var source = Store();
        source.Set(DefaultsKey.RecorderEditorPresets, PresetsWithPicture(id));
        var backup = SettingsBackup.Export(source);

        var other = Store();
        SettingsBackup.Import(other, backup);

        var after = RecorderEditPreset.DecodeList(other.GetString(DefaultsKey.RecorderEditorPresets))!;
        Assert.Equal("Work", after.Single().Name);
        Assert.Null(after.Single().Images);
    }

    [Fact]
    public void AHandEditedPicturePathInABackupIsNeverRestored()
    {
        var id = Guid.NewGuid();
        var restored = PresetsWithPicture(id, @"C:\Windows\System32\secret.png");
        var local = PresetsWithPicture(id, @"C:\Mine\logo.png");
        var result = RecorderEditPreset.DecodeList(RecorderPresetPortability.RestoredPresets(restored, local))!;
        Assert.Equal(@"C:\Mine\logo.png", result.Single().Images!.Single().Path);
        var elsewhere = RecorderEditPreset.DecodeList(RecorderPresetPortability.RestoredPresets(restored, "[]"))!;
        Assert.Null(elsewhere.Single().Images);
    }

    [Fact]
    public void ARestoredPresetTakesPicturesOnlyFromThePresetWithTheSameId()
    {
        var mine = Guid.NewGuid();
        var theirs = Guid.NewGuid();
        var restored = RecorderEditPreset.EncodeList([RecorderEditPreset.From("Theirs", new RecorderEditDocument(), theirs) with { Images = null }]);
        var result = RecorderEditPreset.DecodeList(RecorderPresetPortability.RestoredPresets(restored, PresetsWithPicture(mine)))!;
        Assert.Null(result.Single().Images);
    }

    [Theory]
    [InlineData("broken")]
    [InlineData("{}")]
    [InlineData("[1]")]
    public void InvalidRecorderPresetsInABackupPreserveTheSavedCollection(string invalid)
    {
        var store = Store();
        var local = PresetsWithPicture(Guid.NewGuid());
        store.Set(DefaultsKey.RecorderEditorPresets, local);
        var backup = JsonNode.Parse(SettingsBackup.Export(store))!;
        backup["settings"]![DefaultsKey.RecorderEditorPresets] = invalid;

        SettingsBackup.Import(store, backup.ToJsonString());

        Assert.Equal(local, store.GetString(DefaultsKey.RecorderEditorPresets));
    }

    [Fact]
    public void InvalidPresetsAndNoLocalPresetsRestoreAsAnEmptyList() =>
        Assert.Equal("[]", RecorderPresetPortability.RestoredPresets("broken", "also broken"));

    [Fact]
    public void AnEmptyRestoredValueClearsThePresets() =>
        Assert.Equal("[]", RecorderPresetPortability.RestoredPresets("", PresetsWithPicture(Guid.NewGuid())));
}
