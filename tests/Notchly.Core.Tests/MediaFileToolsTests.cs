// SPDX-License-Identifier: GPL-3.0-or-later
// The Files page's drop and archive rules (upstream NotchFileToolsSupport.accepts, optimizationTool, destinationIsOutsideInputs).
// Paths are never opened, so none of these touch the disk.
using Notchly.Core.Media;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaFileToolsTests
{
    private static string[] Paths(params string[] paths) => paths;

    // MARK: - accepts

    [Fact]
    public void ASingleVideoFitsTheVideoToolsOnly()
    {
        var clip = Paths(@"C:\a\clip.mp4");
        Assert.True(MediaFileTools.Accepts(clip, MediaTool.VideoCompressor));
        Assert.True(MediaFileTools.Accepts(clip, MediaTool.GifMaker));
        Assert.False(MediaFileTools.Accepts(clip, MediaTool.ImageCompressor));
        Assert.False(MediaFileTools.Accepts(clip, MediaTool.TextExtractor));
    }

    [Fact]
    public void SeveralImagesFitTheImageCompressorButAVideoIsASingleFile()
    {
        var images = Paths(@"C:\a\1.png", @"C:\a\2.JPG", @"C:\a\3.heic");
        Assert.True(MediaFileTools.Accepts(images, MediaTool.ImageCompressor));
        Assert.False(MediaFileTools.Accepts(images, MediaTool.TextExtractor));
        Assert.False(MediaFileTools.Accepts(images, MediaTool.VideoCompressor));
        var clips = Paths(@"C:\a\1.mp4", @"C:\a\2.mp4");
        Assert.False(MediaFileTools.Accepts(clips, MediaTool.VideoCompressor));
        Assert.False(MediaFileTools.Accepts(clips, MediaTool.GifMaker));
    }

    [Fact]
    public void ASingleImageFitsTheTextExtractor()
    {
        Assert.True(MediaFileTools.Accepts(Paths(@"C:\a\scan.png"), MediaTool.TextExtractor));
        Assert.True(MediaFileTools.Accepts(Paths(@"C:\a\scan.png"), MediaTool.ImageCompressor));
    }

    [Fact]
    public void AMixedDropIsRefusedByEveryTool()
    {
        var mixed = Paths(@"C:\a\1.png", @"C:\a\2.mp4");
        foreach (var tool in Enum.GetValues<MediaTool>()) Assert.False(MediaFileTools.Accepts(mixed, tool), tool.ToString());
        var imageAndPdf = Paths(@"C:\a\1.png", @"C:\a\2.pdf");
        Assert.False(MediaFileTools.Accepts(imageAndPdf, MediaTool.ImageCompressor));
    }

    [Fact]
    public void NothingOrUnknownFilesAreRefused()
    {
        foreach (var tool in Enum.GetValues<MediaTool>())
        {
            Assert.False(MediaFileTools.Accepts(Array.Empty<string>(), tool));
            Assert.False(MediaFileTools.Accepts(Paths(@"C:\a\doc.pdf"), tool));
            Assert.False(MediaFileTools.Accepts(Paths(@"C:\a\folder"), tool));
        }
    }

    [Theory]
    [InlineData("photo.png")]
    [InlineData(@"..\photo.png")]
    [InlineData("https://example.com/photo.png")]
    [InlineData("file:///C:/a/photo.png")]
    [InlineData("")]
    public void OnlyFullyQualifiedLocalPathsAreAccepted(string path)
    {
        Assert.False(MediaFileTools.Accepts(Paths(path), MediaTool.ImageCompressor));
        Assert.False(MediaFileTools.Accepts(Paths(@"C:\a\ok.png", path), MediaTool.ImageCompressor));
    }

    [Fact]
    public void AUncPathCountsAsLocalEnough()
    {
        Assert.True(MediaFileTools.Accepts(Paths(@"\\server\share\clip.mp4"), MediaTool.VideoCompressor));
    }

    // MARK: - optimizationTool

    [Fact]
    public void ImagesGoToTheImageCompressorAndOneVideoToTheVideoCompressor()
    {
        Assert.Equal(MediaTool.ImageCompressor, MediaFileTools.OptimizationTool(Paths(@"C:\a\1.png")));
        Assert.Equal(MediaTool.ImageCompressor, MediaFileTools.OptimizationTool(Paths(@"C:\a\1.png", @"C:\a\2.webp")));
        Assert.Equal(MediaTool.VideoCompressor, MediaFileTools.OptimizationTool(Paths(@"C:\a\clip.mov")));
    }

    [Fact]
    public void AnythingElseHasNoOptimizationTool()
    {
        Assert.Null(MediaFileTools.OptimizationTool(Array.Empty<string>()));
        Assert.Null(MediaFileTools.OptimizationTool(Paths(@"C:\a\1.mp4", @"C:\a\2.mp4")));
        Assert.Null(MediaFileTools.OptimizationTool(Paths(@"C:\a\1.png", @"C:\a\2.mp4")));
        Assert.Null(MediaFileTools.OptimizationTool(Paths(@"C:\a\doc.pdf")));
        Assert.Null(MediaFileTools.OptimizationTool(Paths("https://example.com/a.png")));
    }

    [Fact]
    public void AnImageWinsOverAVideoWhenBothWouldDo()
    {
        // An animated GIF is an image; the video tools take it only through the GIF maker's own picker.
        Assert.Equal(MediaTool.ImageCompressor, MediaFileTools.OptimizationTool(Paths(@"C:\a\loop.gif")));
    }

    // MARK: - destinationIsOutsideInputs

    [Fact]
    public void AnArchiveCannotBeWrittenInsideItsSourceFolder()
    {
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source\inside.zip", Paths(@"C:\work\Source")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source\deep\er\inside.zip", Paths(@"C:\work\Source")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source", Paths(@"C:\work\Source")));
    }

    [Fact]
    public void AnArchiveCanBeSavedBesideTheSelectedFile()
    {
        Assert.True(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source\other.zip", Paths(@"C:\work\Source\source.txt")));
        Assert.True(MediaFileTools.DestinationIsOutsideInputs(@"C:\elsewhere\out.zip", Paths(@"C:\work\Source")));
    }

    [Fact]
    public void ASiblingWithTheSamePrefixIsOutside()
    {
        Assert.True(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source2\out.zip", Paths(@"C:\work\Source")));
        Assert.True(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source.zip", Paths(@"C:\work\Source")));
    }

    [Fact]
    public void CaseInsensitivePathAliasesCannotPutAnArchiveInsideItsOwnSource()
    {
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\WORK\source\inside.zip", Paths(@"C:\work\Source")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"c:\work\SOURCE", Paths(@"C:\work\Source")));
    }

    [Fact]
    public void DotDotSegmentsAreNormalisedBeforeComparing()
    {
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Other\..\Source\a.zip", Paths(@"C:\work\Source")));
        Assert.True(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source\..\Other\a.zip", Paths(@"C:\work\Source")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Source\a.zip", Paths(@"C:\work\Other\..\Source\")));
    }

    [Fact]
    public void ADestinationInsideAnyOfSeveralInputsIsRefused()
    {
        var inputs = Paths(@"C:\work\One", @"C:\work\Two");
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Two\a.zip", inputs));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\One\a.zip", inputs));
        Assert.True(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\Three\a.zip", inputs));
    }

    [Fact]
    public void RemoteOrRelativeInputsCannotReachTheArchiver()
    {
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\out.zip", Paths("https://example.com/file")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\out.zip", Paths(@"relative\file.txt")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\out.zip", Paths(@"C:\work\ok.txt", "https://example.com/file")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs("https://example.com/out.zip", Paths(@"C:\work\ok.txt")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"relative\out.zip", Paths(@"C:\work\ok.txt")));
    }

    [Fact]
    public void NoInputsMeansNothingToArchive()
    {
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\out.zip", Array.Empty<string>()));
    }

    [Fact]
    public void AWholeDriveCannotBeAnInput()
    {
        // Upstream refuses "/" because everything lives inside it; the drive root is the same case here.
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"D:\out.zip", Paths(@"C:\")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\out.zip", Paths(@"C:\")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"C:\work\out.zip", Paths(@"C:\work\ok.txt", @"c:\")));
        Assert.False(MediaFileTools.DestinationIsOutsideInputs(@"D:\out.zip", Paths(@"\\server\share")));
    }
}
