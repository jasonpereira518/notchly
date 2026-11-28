// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the naming, rename and staging checks of upstream Tests/MediaFeatureTests.swift, over strings and an exists delegate instead
// of a scratch folder, plus the Windows file name rules (invalid characters, reserved device names, the 255 character cap).
using System.Globalization;
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaNamingTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "notchly-media-naming-tests");

    private static string In(string name) => Path.Combine(Root, name);

    private static Func<string, bool> Existing(params string[] paths)
    {
        var taken = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        return taken.Contains;
    }

    private static readonly Func<string, bool> NothingExists = _ => false;

    // 2024-01-01 00:00:00 UTC
    private static readonly DateTimeOffset RenameDate = DateTimeOffset.FromUnixTimeSeconds(1_704_067_200);

    private static bool HasLoneSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(text[i])) return true;
        }
        return false;
    }

    // MARK: Rename pattern

    [Fact]
    public void TheRenamePatternExpandsDateTimeExtensionAndPaddedCounterTokens()
    {
        var pattern = new MediaImageRenamePattern("{name}-{counter:03}-{date}-{time}-{width}x{height}-{ext}");
        Assert.Equal("Photo One-007-20240101-000000-800x600-png",
            pattern.OutputBaseName(In("Photo One.tiff"), 7, new SizeD(800, 600), MediaImageFormat.Png, RenameDate));
    }

    [Fact]
    public void TheRenamePatternExpandsDatetime() =>
        Assert.Equal("20240101-000000-2",
            new MediaImageRenamePattern("{datetime}-{index}").OutputBaseName(In("a.jpg"), 2, new SizeD(1, 1), MediaImageFormat.Jpeg, RenameDate));

    [Fact]
    public void TheRenamePatternRemovesPathSeparators() =>
        Assert.Equal("bad-name",
            new MediaImageRenamePattern("../bad/name").OutputBaseName(In("a.jpg"), 1, new SizeD(1, 1), MediaImageFormat.Jpeg));

    [Fact]
    public void ABlankPatternMeansTheSourceName()
    {
        Assert.Equal("Photo", MediaImageRenamePattern.Automatic.OutputBaseName(In("Photo.heic"), 1, new SizeD(1, 1), MediaImageFormat.Png));
        Assert.Equal("Photo", new MediaImageRenamePattern("   ").OutputBaseName(In("Photo.heic"), 1, new SizeD(1, 1), MediaImageFormat.Png));
    }

    [Fact]
    public void FormatAndExtensionTokensUseTheFormatsFileExtension()
    {
        var pattern = new MediaImageRenamePattern("{format}.{ext}");
        Assert.Equal("jpg.jpg", pattern.OutputBaseName(In("a.png"), 1, new SizeD(1, 1), MediaImageFormat.Jpeg));
        Assert.Equal("heic.heic", pattern.OutputBaseName(In("a.png"), 1, new SizeD(1, 1), MediaImageFormat.Heic));
        Assert.Equal("pdf.pdf", pattern.OutputBaseName(In("a.png"), 1, new SizeD(1, 1), MediaImageFormat.Pdf));
    }

    [Fact]
    public void EveryPaddedIndexAndCounterFormExpands()
    {
        var size = new SizeD(1, 1);
        Assert.Equal("5-05-005-0005-00005-000005",
            new MediaImageRenamePattern("{index}-{index:02}-{index:03}-{index:04}-{index:05}-{index:06}").OutputBaseName(In("a.png"), 5, size, MediaImageFormat.Png));
        Assert.Equal("5-05-005-0005-00005-000005",
            new MediaImageRenamePattern("{counter}-{counter:02}-{counter:03}-{counter:04}-{counter:05}-{counter:06}").OutputBaseName(In("a.png"), 5, size, MediaImageFormat.Png));
        Assert.Equal("1234567", new MediaImageRenamePattern("{index:03}").OutputBaseName(In("a.png"), 1_234_567, size, MediaImageFormat.Png));
    }

    [Fact]
    public void AnIndexBelowOneCountsAsOne()
    {
        var pattern = new MediaImageRenamePattern("{index:02}-{counter}");
        Assert.Equal("01-1", pattern.OutputBaseName(In("a.png"), 0, new SizeD(1, 1), MediaImageFormat.Png));
        Assert.Equal("01-1", pattern.OutputBaseName(In("a.png"), -9, new SizeD(1, 1), MediaImageFormat.Png));
    }

    [Fact]
    public void WidthAndHeightRoundAndNeverDropBelowOne()
    {
        var pattern = new MediaImageRenamePattern("{width}x{height}");
        Assert.Equal("3x1", pattern.OutputBaseName(In("a.png"), 1, new SizeD(2.5, 0.4), MediaImageFormat.Png));
        Assert.Equal("1x1", pattern.OutputBaseName(In("a.png"), 1, new SizeD(double.NaN, 0), MediaImageFormat.Png));
    }

    [Fact]
    public void DatesAreFormattedFromTheUtcValueInTheInvariantCulture()
    {
        var plusTwo = new DateTimeOffset(2024, 1, 1, 1, 30, 5, TimeSpan.FromHours(2)); // 2023-12-31 23:30:05 UTC
        var pattern = new MediaImageRenamePattern("{date}_{time}_{datetime}");
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // The Thai calendar counts years from 543 BC: a culture sensitive formatter would write 2567.
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            Assert.Equal("20231231_233005_20231231-233005",
                pattern.OutputBaseName(In("a.png"), 1, new SizeD(1, 1), MediaImageFormat.Png, plusTwo));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void WithoutADateTheRenamePatternUsesNow()
    {
        var name = new MediaImageRenamePattern("{date}").OutputBaseName(In("a.png"), 1, new SizeD(1, 1), MediaImageFormat.Png);
        Assert.Equal(8, name.Length);
        Assert.True(name.All(char.IsAsciiDigit));
    }

    [Fact]
    public void AnUnknownTokenStaysAsText() =>
        Assert.Equal("{nope}", new MediaImageRenamePattern("{nope}").OutputBaseName(In("a.png"), 1, new SizeD(1, 1), MediaImageFormat.Png));

    [Fact]
    public void APatternOfOnlyDotsBecomesOutput() =>
        Assert.Equal("Output", new MediaImageRenamePattern("...").OutputBaseName(In("Photo.png"), 1, new SizeD(1, 1), MediaImageFormat.Png));

    [Fact]
    public void TokensBroughtInByTheSourceNameAreExpandedByLaterOnesLikeUpstream() =>
        Assert.Equal("7", new MediaImageRenamePattern("{name}").OutputBaseName(In("{index}.png"), 7, new SizeD(1, 1), MediaImageFormat.Png));

    [Fact]
    public void ARenamePatternIsMadeSafeForWindows()
    {
        Assert.Equal("a-b-c", new MediaImageRenamePattern("a<b>c").OutputBaseName(In("x.png"), 1, new SizeD(1, 1), MediaImageFormat.Png));
        Assert.Equal("CON_", new MediaImageRenamePattern("CON").OutputBaseName(In("x.png"), 1, new SizeD(1, 1), MediaImageFormat.Png));
    }

    // MARK: Sanitised base names

    [Fact]
    public void FileNameLengthIsCappedInCharactersAndNeverSplitsASurrogatePair()
    {
        var emojiName = MediaNaming.SanitizedFileBaseName(string.Concat(Enumerable.Repeat("\U0001F642", 200)), "png", 4);
        Assert.True(emojiName.Length <= 247);
        Assert.False(HasLoneSurrogate(emojiName));
        Assert.Equal(0, emojiName.Length % 2);
        Assert.Equal(246, emojiName.Length); // 123 whole emoji
    }

    [Theory]
    [InlineData("", 255)]
    [InlineData("png", 251)]
    [InlineData("jpeg", 250)]
    public void NameAndExtensionTogetherFitTheWindowsLimit(string extension, int expectedBaseLength)
    {
        var name = MediaNaming.SanitizedFileBaseName(new string('a', 400), extension);
        Assert.Equal(expectedBaseLength, name.Length);
        Assert.True(name.Length + (extension.Length == 0 ? 0 : extension.Length + 1) <= 255);
    }

    [Fact]
    public void TheCollisionSuffixReservationShortensTheName() =>
        Assert.Equal(247, MediaNaming.SanitizedFileBaseName(new string('a', 400), "png", 4).Length);

    [Fact]
    public void ANameShortEnoughIsLeftAlone() =>
        Assert.Equal("Holiday photos", MediaNaming.SanitizedFileBaseName("Holiday photos", "png", 4));

    [Fact]
    public void ACutNameLosesTheDotsDashesAndSpacesItEndsOn()
    {
        var value = new string('a', 250) + " - . " + new string('b', 20);
        var name = MediaNaming.SanitizedFileBaseName(value, "png");
        Assert.Equal(new string('a', 250), name);
    }

    [Theory]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j", "a-b-c-d-e-f-g-h-i-j")]
    [InlineData("a//b", "a--b")]
    [InlineData("tab\there", "tab-here")]
    [InlineData("line\r\nbreak", "line--break")]
    [InlineData("nul\0char", "nul-char")]
    [InlineData("bell\a", "bell")]
    public void InvalidFileNameCharactersAndControlsBecomeDashes(string input, string expected) =>
        Assert.Equal(expected, MediaNaming.SanitizedFileBaseName(input));

    [Theory]
    [InlineData("  Photo  ", "Photo")]
    [InlineData("name. . ", "name")]
    [InlineData("name...", "name")]
    [InlineData("...name", "name")]
    [InlineData("-- name --", "name")]
    [InlineData(".hidden", "hidden")]
    [InlineData("a.b", "a.b")]
    [InlineData("a b", "a b")]
    public void SurroundingWhitespaceDotsAndDashesAreTrimmed(string input, string expected) =>
        Assert.Equal(expected, MediaNaming.SanitizedFileBaseName(input));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData("- . -")]
    [InlineData("\0\0")]
    public void NothingVisibleBecomesOutput(string input) => Assert.Equal("Output", MediaNaming.SanitizedFileBaseName(input));

    [Fact]
    public void ANullNameBecomesOutput() => Assert.Equal("Output", MediaNaming.SanitizedFileBaseName(null));

    [Theory]
    [InlineData("CON", "CON_")]
    [InlineData("con", "con_")]
    [InlineData("PRN", "PRN_")]
    [InlineData("Aux", "Aux_")]
    [InlineData("NUL", "NUL_")]
    [InlineData("COM1", "COM1_")]
    [InlineData("com9", "com9_")]
    [InlineData("LPT1", "LPT1_")]
    [InlineData("lpt9", "lpt9_")]
    [InlineData("CON.backup", "CON_.backup")]
    [InlineData("nul.tar", "nul_.tar")]
    [InlineData("CON .x", "CON_ .x")]
    public void ReservedDeviceNamesGetAnUnderscore(string input, string expected) =>
        Assert.Equal(expected, MediaNaming.SanitizedFileBaseName(input));

    [Theory]
    [InlineData("CONSOLE")]
    [InlineData("COM10")]
    [InlineData("COM0")]
    [InlineData("LPT")]
    [InlineData("My CON")]
    [InlineData("x.CON")]
    [InlineData("AUXILIARY")]
    public void NamesThatOnlyLookLikeDevicesAreLeftAlone(string input) =>
        Assert.Equal(input, MediaNaming.SanitizedFileBaseName(input));

    [Fact]
    public void AReservedNameStaysWithinTheCapAfterTheUnderscoreIsAdded()
    {
        var name = MediaNaming.SanitizedFileBaseName("CON." + new string('x', 400), "png", 4);
        Assert.True(name.Length <= 247);
        Assert.StartsWith("CON_.", name);
    }

    [Fact]
    public void AReservedNameAsAnOutputGetsItsUnderscoreBeforeTheExtension() =>
        Assert.Equal(Path.Combine(Root, "AUX_.png"), MediaNaming.OutputPathIn(Root, "AUX", "png"));

    // MARK: Output paths

    [Fact]
    public void MediaOutputNamesKeepClearSuffixes() =>
        Assert.Equal(In("Clip-compressed.mp4"), MediaNaming.OutputPath(In("Clip.mov"), "-compressed", "mp4"));

    [Fact]
    public void GifOutputStripsALeadingDotFromTheSourceName() =>
        Assert.Equal(In("Clip.gif"), MediaNaming.OutputPath(In(".Clip.mov"), "", "gif"));

    [Fact]
    public void GifOutputStaysVisibleForExtensionLookingSourceNames() =>
        Assert.Equal(In("mov.gif"), MediaNaming.OutputPath(In(".mov"), "", "gif"));

    [Fact]
    public void GifOutputFallsBackWhenTheVisibleSourceNameIsEmpty() =>
        Assert.Equal(In("Output.gif"), MediaNaming.OutputPath(In("..."), "", "gif"));

    [Theory]
    [InlineData("Clip.mov", "Clip")]
    [InlineData("Clip.tar.gz", "Clip.tar")]
    [InlineData("  Spaced  .png", "Spaced")]
    [InlineData(".Clip.mov", "Clip")]
    [InlineData("...dots.png", "dots")]
    [InlineData(".mov", "mov")]
    [InlineData("noextension", "noextension")]
    [InlineData("trailing.", "trailing.")]
    [InlineData("...", "Output")]
    [InlineData(".", "Output")]
    public void TheVisibleBaseNameDropsTheExtensionAndLeadingDots(string fileName, string expected) =>
        Assert.Equal(expected, MediaNaming.VisibleOutputBaseName(In(fileName)));

    [Fact]
    public void TheVisibleBaseNameWorksForEitherSeparatorAndForBareNames()
    {
        Assert.Equal("Clip", MediaNaming.VisibleOutputBaseName("C:/videos/Clip.mov"));
        Assert.Equal("Clip", MediaNaming.VisibleOutputBaseName(@"C:\videos\Clip.mov"));
        Assert.Equal("Clip", MediaNaming.VisibleOutputBaseName("Clip.mov"));
    }

    [Fact]
    public void ABareInputNameGivesABareOutputName() => Assert.Equal("Clip-x.gif", MediaNaming.OutputPath("Clip.mov", "-x", "gif"));

    [Fact]
    public void ADriveRootInputKeepsItsSeparator() =>
        Assert.Equal(@"C:\Clip.gif", MediaNaming.OutputPath(@"C:\Clip.mov", "", "gif"));

    [Fact]
    public void TheSuffixIsPartOfTheSanitisedName() =>
        Assert.Equal(In("Clip-a-b.mp4"), MediaNaming.OutputPath(In("Clip.mov"), "-a:b", "mp4"));

    [Fact]
    public void AnOutputWithoutAnExtensionHasNoDot() =>
        Assert.Equal(In("Name"), MediaNaming.OutputPathIn(Root, "Name", ""));

    [Fact]
    public void ForceVisibleAppliesToAnythingNotStartingWithADot()
    {
        Assert.True(MediaNaming.ShouldForceVisibleOutput(In("Visible.gif")));
        Assert.False(MediaNaming.ShouldForceVisibleOutput(In(".Manual.gif")));
        Assert.False(MediaNaming.ShouldForceVisibleOutput(In(".notchly-partial-X.mp4")));
        Assert.False(MediaNaming.ShouldForceVisibleOutput(""));
    }

    // MARK: Unique output paths

    [Fact]
    public void ImageBatchOutputNamesAvoidOverwritingExistingFiles()
    {
        Assert.Equal(In("Export.png"), MediaNaming.UniqueOutputPathIn(Root, "Export", "png", NothingExists));
        Assert.Equal(In("Export 2.png"), MediaNaming.UniqueOutputPathIn(Root, "Export", "png", Existing(In("Export.png"))));
        Assert.Equal(In("Export 3.png"), MediaNaming.UniqueOutputPathIn(Root, "Export", "png", Existing(In("Export.png"), In("Export 2.png"))));
    }

    [Fact]
    public void ExistingFilesAreComparedIgnoringCaseByTheCallersFileSystem() =>
        Assert.Equal(In("Export 2.png"), MediaNaming.UniqueOutputPathIn(Root, "Export", "png", Existing(In("EXPORT.PNG"))));

    [Fact]
    public void ImageBatchOutputNamesAvoidPathsAlreadyReservedInTheCurrentRun() =>
        Assert.Equal(In("Reserved 2.png"),
            MediaNaming.UniqueOutputPathIn(Root, "Reserved", "png", NothingExists, [In("Reserved.png")]));

    [Fact]
    public void ReservedPathsAreMatchedByNormalisedPathIgnoringCase() =>
        Assert.Equal(In("Reserved 2.png"),
            MediaNaming.UniqueOutputPathIn(Root, "Reserved", "png", NothingExists, [Root.ToUpperInvariant() + "/./RESERVED.PNG"]));

    [Fact]
    public void ImageOutputNamingNeverFallsBackToAnOccupiedPath()
    {
        var occupied = Enumerable.Range(1, 1_000).Select(index => In(index == 1 ? "Crowded.png" : $"Crowded {index}.png")).ToList();
        Assert.Equal(In("Crowded 1001.png"), MediaNaming.UniqueOutputPathIn(Root, "Crowded", "png", NothingExists, occupied));
        Assert.Equal(In("Crowded 1001.png"), MediaNaming.UniqueOutputPathIn(Root, "Crowded", "png", Existing([.. occupied])));
    }

    [Fact]
    public void LargeCollisionSuffixesRemainUniqueWithoutExceedingFileNameLimits()
    {
        var longBaseName = string.Concat(Enumerable.Repeat("\U0001F600", 140));
        var candidate = MediaNaming.OutputPathIn(Root, longBaseName, "png");
        Assert.True(Path.GetFileName(candidate).Length <= 255);
        var candidateBase = Path.GetFileNameWithoutExtension(candidate);
        var occupied = new List<string> { candidate };
        for (var index = 2; index <= 999; index++) occupied.Add(Path.Combine(Root, $"{candidateBase} {index}.png"));

        var unique = MediaNaming.UniqueOutputPathIn(Root, longBaseName, "png", NothingExists, occupied);
        var fileName = Path.GetFileName(unique);
        Assert.True(fileName.Length <= 255);
        Assert.False(HasLoneSurrogate(fileName));
        Assert.DoesNotContain(unique, occupied, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ACollisionSuffixIsCountedAgainstTheCapEvenWhenTheNameFillsIt()
    {
        var name = new string('n', 300);
        var first = MediaNaming.OutputPathIn(Root, name, "png");
        var second = MediaNaming.UniqueOutputPathIn(Root, name, "png", Existing(first));
        Assert.True(Path.GetFileName(first).Length <= 255);
        Assert.True(Path.GetFileName(second).Length <= 255);
        Assert.EndsWith(" 2.png", second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AFreeInputPathIsReturnedAsIs() =>
        Assert.Equal(In("Clip-small.mp4"), MediaNaming.UniqueOutputPath(In("Clip.mov"), "-small", "mp4", NothingExists));

    [Fact]
    public void ATakenInputPathGetsANumber() =>
        Assert.Equal(In("Clip-small 2.mp4"), MediaNaming.UniqueOutputPath(In("Clip.mov"), "-small", "mp4", Existing(In("Clip-small.mp4"))));

    [Fact]
    public void ImageRenamePatternsApplyToBothSingleAndBatchOutputs()
    {
        var options = new MediaImageOptions(0.8, 1600, MediaImageFormat.Png, true, MediaImageResizeMode.None,
            renamePattern: new MediaImageRenamePattern("{name}-{index:02}"));
        Assert.Equal(In("First-01.png"),
            MediaNaming.ImageOutputPath(In("First.jpg"), Root, options, 1, new SizeD(9000, 100), NothingExists));
        Assert.Equal(In("Second-02.png"),
            MediaNaming.ImageOutputPath(In("Second.jpg"), Root, options, 2, new SizeD(320, 200), NothingExists));
    }

    [Fact]
    public void ImageOutputsUseTheFormatsExtensionAndAvoidCollisions()
    {
        var options = new MediaImageOptions(0.8, 1600, MediaImageFormat.Jpeg, true);
        Assert.Equal(In("Photo.jpg"), MediaNaming.ImageOutputPath(In("Photo.png"), Root, options, 1, new SizeD(10, 10), NothingExists));
        Assert.Equal(In("Photo 2.jpg"),
            MediaNaming.ImageOutputPath(In("Photo.png"), Root, options, 1, new SizeD(10, 10), Existing(In("Photo.jpg"))));
        Assert.Equal(In("Photo 2.jpg"),
            MediaNaming.ImageOutputPath(In("Photo.png"), Root, options, 1, new SizeD(10, 10), NothingExists, [In("Photo.jpg")]));
    }

    [Fact]
    public void ImageOutputsCanUseTheSizeAndDateInTheirName()
    {
        var options = new MediaImageOptions(0.8, 1600, MediaImageFormat.Heic, true, renamePattern: new MediaImageRenamePattern("{name}_{width}x{height}_{date}"));
        Assert.Equal(In("Shot_640x480_20240101.heic"),
            MediaNaming.ImageOutputPath(In("Shot.png"), Root, options, 1, new SizeD(640, 480), NothingExists, null, RenameDate));
    }

    [Fact]
    public void ABatchGoesToTheConvertedSubfolderWhenAsked()
    {
        Assert.Equal(Root, MediaNaming.ImageOutputDirectory(Root, false));
        Assert.Equal(Path.Combine(Root, "Converted"), MediaNaming.ImageOutputDirectory(Root, true));
        Assert.Equal("Converted", MediaImageOptions.OutputSubfolderName);
    }

    // MARK: Replacing an extension

    [Fact]
    public void ChangingImageFormatUpdatesAManualOutputExtensionWithoutOverwritingACollision() =>
        Assert.Equal(In("Chosen 2.png"),
            MediaNaming.OutputPathByReplacingExtension(In("Chosen.jpg"), "png", Existing(In("Chosen.png"))));

    [Fact]
    public void ChangingTheExtensionOfAFreeNameJustReplacesIt() =>
        Assert.Equal(In("Chosen.png"), MediaNaming.OutputPathByReplacingExtension(In("Chosen.jpg"), "png", NothingExists));

    [Fact]
    public void ANameWithTheRightExtensionIsLeftAloneEvenWhenTheFileExists()
    {
        Assert.Equal(In("Chosen.png"), MediaNaming.OutputPathByReplacingExtension(In("Chosen.png"), "png", _ => true));
        Assert.Equal(In("Chosen.PNG"), MediaNaming.OutputPathByReplacingExtension(In("Chosen.PNG"), "png", _ => true));
    }

    [Fact]
    public void ANameWithoutAnExtensionGainsOne() =>
        Assert.Equal(In("Chosen.pdf"), MediaNaming.OutputPathByReplacingExtension(In("Chosen"), "pdf", NothingExists));

    // MARK: Provider order

    [Fact]
    public void ConcurrentImageDropsKeepThePersonsProviderOrder()
    {
        var ordered = MediaNaming.PathsInProviderOrder(
        [
            (2, In("Third.png")),
            (0, In("First.png")),
            (1, In("Second.png")),
        ]);
        Assert.Equal([In("First.png"), In("Second.png"), In("Third.png")], ordered);
    }

    [Fact]
    public void ProviderOrderOfNothingIsNothing() => Assert.Empty(MediaNaming.PathsInProviderOrder([]));

    // MARK: Staging and same-item checks

    [Fact]
    public void AStagedOutputIsAHiddenSiblingKeepingTheExtension()
    {
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        var staged = MediaNaming.TemporaryOutputPath(In("Result.mp4"), id);
        Assert.Equal(In(".notchly-partial-0F8FAD5B-D9CB-469F-A165-70867728950E.mp4"), staged);
        Assert.Equal(Path.GetDirectoryName(In("Result.mp4")), Path.GetDirectoryName(staged));
    }

    [Fact]
    public void AStagedOutputOfABareNameStaysBare() =>
        Assert.Equal(".notchly-partial-0F8FAD5B-D9CB-469F-A165-70867728950E.png",
            MediaNaming.TemporaryOutputPath("Result.png", Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e")));

    [Fact]
    public void DifferentRunsStageToDifferentNames() =>
        Assert.NotEqual(MediaNaming.TemporaryOutputPath(In("a.gif"), Guid.NewGuid()), MediaNaming.TemporaryOutputPath(In("a.gif"), Guid.NewGuid()));

    [Theory]
    [InlineData(@"C:\Media\Original.png", @"C:\Media\Original.png", true)]
    [InlineData(@"C:\Media\Original.png", @"c:\media\ORIGINAL.PNG", true)]
    [InlineData(@"C:\Media\Original.png", "C:/Media/Original.png", true)]
    [InlineData(@"C:\Media\Original.png", @"C:\Media\\Original.png", true)]
    [InlineData(@"C:\Media\Original.png", @"C:\Media\.\Original.png", true)]
    [InlineData(@"C:\Media\Sub\..\Original.png", @"C:\Media\Original.png", true)]
    [InlineData(@"C:\Media\Original.png", @"C:\Media\Original.png\", true)]
    [InlineData(@"\\server\share\a.png", @"\\SERVER\share\a.png", true)]
    [InlineData(@"C:\Media\Original.png", @"C:\Media\Destination.png", false)]
    [InlineData(@"C:\Media\Original.png", @"D:\Media\Original.png", false)]
    [InlineData(@"C:\Media\Original.png", @"C:\Media\Original.png.bak", false)]
    [InlineData(@"\\server\share\a.png", @"\server\share\a.png", false)]
    [InlineData("", "", false)]
    [InlineData(@"C:\a.png", "", false)]
    [InlineData("   ", "   ", false)]
    public void MediaOutputsRejectTheInputItselfByPath(string left, string right, bool expected)
    {
        Assert.Equal(expected, MediaNaming.PathsReferToSameItem(left, right));
        Assert.Equal(expected, MediaNaming.PathsReferToSameItem(right, left));
    }

    [Fact]
    public void NullPathsNeverReferToTheSameItem()
    {
        Assert.False(MediaNaming.PathsReferToSameItem(null, null));
        Assert.False(MediaNaming.PathsReferToSameItem(@"C:\a", null));
    }

    [Theory]
    [InlineData(@"C:/a//b/./c/../d", @"C:\a\b\d")]
    [InlineData(@"C:\a\b\", @"C:\a\b")]
    [InlineData(@"\a\b", @"\a\b")]
    [InlineData(@"\\srv\share\x", @"\\srv\share\x")]
    [InlineData(@"..\a", @"..\a")]
    [InlineData(@"C:\..\a", @"C:\a")]
    [InlineData(@"\..\a", @"\a")]
    [InlineData("rel/dir/file", @"rel\dir\file")]
    public void PathsAreNormalisedWithoutTouchingTheFileSystem(string input, string expected) =>
        Assert.Equal(expected, MediaNaming.NormalizedPath(input));
}
