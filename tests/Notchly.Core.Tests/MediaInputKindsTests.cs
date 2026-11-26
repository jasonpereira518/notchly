// SPDX-License-Identifier: GPL-3.0-or-later
// The extension tables that replace upstream's UTType checks (MediaSupport.inputMatchesTool, the open panel filter).
using Notchly.Core.Media;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaInputKindsTests
{
    [Theory]
    [InlineData(@"C:\a\photo.jpg")]
    [InlineData(@"C:\a\photo.JPEG")]
    [InlineData(@"C:\a\photo.png")]
    [InlineData(@"C:\a\anim.gif")]
    [InlineData(@"C:\a\x.bmp")]
    [InlineData(@"C:\a\x.tif")]
    [InlineData(@"C:\a\x.TIFF")]
    [InlineData(@"C:\a\x.heic")]
    [InlineData(@"C:\a\x.heif")]
    [InlineData(@"C:\a\x.webp")]
    [InlineData(@"C:\a\x.avif")]
    [InlineData(@"C:\a\x.jfif")]
    [InlineData(@"C:\a\x.ico")]
    public void ImageExtensionsAreImages(string path) => Assert.Equal(MediaInputKind.Image, MediaInputKinds.Kind(path));

    [Theory]
    [InlineData(@"C:\a\clip.mp4")]
    [InlineData(@"C:\a\clip.M4V")]
    [InlineData(@"C:\a\clip.mov")]
    [InlineData(@"C:\a\clip.wmv")]
    [InlineData(@"C:\a\clip.avi")]
    [InlineData(@"C:\a\clip.mpg")]
    [InlineData(@"C:\a\clip.mpeg")]
    [InlineData(@"C:\a\clip.ts")]
    [InlineData(@"C:\a\clip.mts")]
    [InlineData(@"C:\a\clip.m2ts")]
    [InlineData(@"C:\a\clip.3gp")]
    [InlineData(@"C:\a\clip.mkv")]
    [InlineData(@"C:\a\clip.webm")]
    public void VideoExtensionsAreVideos(string path) => Assert.Equal(MediaInputKind.Video, MediaInputKinds.Kind(path));

    [Theory]
    [InlineData(@"C:\a\doc.pdf")]
    [InlineData(@"C:\a\notes.txt")]
    [InlineData(@"C:\a\archive.zip")]
    [InlineData(@"C:\a\noextension")]
    [InlineData(@"C:\a\trailingdot.")]
    [InlineData(@"C:\a.b\noextension")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void EverythingElseIsOther(string? path) => Assert.Equal(MediaInputKind.Other, MediaInputKinds.Kind(path));

    [Fact]
    public void TheExtensionIsTakenFromTheLastDotOfTheLastSegment()
    {
        Assert.Equal("png", MediaInputKinds.Extension(@"C:\a.b\photo.final.PNG"));
        Assert.Equal("", MediaInputKinds.Extension(@"C:\a.b\photo"));
        Assert.Equal("mp4", MediaInputKinds.Extension("D:/clips/take 1.mp4"));
        Assert.Equal("gif", MediaInputKinds.Extension(@"C:\a\x.gif "));
        Assert.Equal("", MediaInputKinds.Extension(null));
    }

    [Fact]
    public void AHiddenStyleNameWithOnlyAnExtensionStillCountsByItsExtension()
    {
        // Upstream's ".mov" fixture is a name, not a file type; Windows reads the text after the last dot.
        Assert.Equal(MediaInputKind.Video, MediaInputKinds.Kind(@"C:\a\.mov"));
    }

    [Fact]
    public void VideoToolsTakeVideoAndImageToolsTakeImages()
    {
        Assert.True(MediaInputKinds.InputMatchesTool(@"C:\a\clip.mp4", MediaTool.VideoCompressor));
        Assert.True(MediaInputKinds.InputMatchesTool(@"C:\a\clip.mp4", MediaTool.GifMaker));
        Assert.False(MediaInputKinds.InputMatchesTool(@"C:\a\clip.mp4", MediaTool.ImageCompressor));
        Assert.False(MediaInputKinds.InputMatchesTool(@"C:\a\clip.mp4", MediaTool.TextExtractor));
        Assert.True(MediaInputKinds.InputMatchesTool(@"C:\a\x.png", MediaTool.ImageCompressor));
        Assert.True(MediaInputKinds.InputMatchesTool(@"C:\a\x.png", MediaTool.TextExtractor));
        Assert.False(MediaInputKinds.InputMatchesTool(@"C:\a\x.png", MediaTool.VideoCompressor));
        Assert.False(MediaInputKinds.InputMatchesTool(@"C:\a\x.png", MediaTool.GifMaker));
    }

    [Theory]
    [InlineData(MediaTool.VideoCompressor)]
    [InlineData(MediaTool.GifMaker)]
    [InlineData(MediaTool.ImageCompressor)]
    [InlineData(MediaTool.TextExtractor)]
    public void NoToolTakesAPdfOrAnUnknownFile(MediaTool tool)
    {
        // Without this a PDF dropped on the image tool would be rasterised by anything that opens it.
        Assert.False(MediaInputKinds.InputMatchesTool(@"C:\a\doc.pdf", tool));
        Assert.False(MediaInputKinds.InputMatchesTool(@"C:\a\noextension", tool));
        Assert.False(MediaInputKinds.InputMatchesTool(null, tool));
        Assert.False(MediaInputKinds.IsSupportedForTool(@"C:\a\doc.pdf", tool));
    }

    [Fact]
    public void EachToolNamesTheKindItTakes()
    {
        Assert.Equal(MediaInputKind.Video, MediaTool.VideoCompressor.InputKind());
        Assert.Equal(MediaInputKind.Video, MediaTool.GifMaker.InputKind());
        Assert.Equal(MediaInputKind.Image, MediaTool.ImageCompressor.InputKind());
        Assert.Equal(MediaInputKind.Image, MediaTool.TextExtractor.InputKind());
    }

    [Theory]
    [InlineData("mp4")]
    [InlineData("m4v")]
    [InlineData("mov")]
    [InlineData("wmv")]
    [InlineData("avi")]
    [InlineData("mpg")]
    [InlineData("mpeg")]
    [InlineData("3gp")]
    [InlineData("ts")]
    [InlineData("mts")]
    [InlineData("m2ts")]
    public void MediaFoundationReadsTheseOnAStockWindows(string extension) =>
        Assert.Equal(VideoImportability.Readable, MediaInputKinds.ImportableVideo(@"C:\a\clip." + extension));

    [Theory]
    [InlineData("mkv")]
    [InlineData("webm")]
    [InlineData("MKV")]
    public void MatroskaAndWebmNeedAnExtension(string extension) =>
        Assert.Equal(VideoImportability.NeedsExtension, MediaInputKinds.ImportableVideo(@"C:\a\clip." + extension));

    [Theory]
    [InlineData(@"C:\a\x.png")]
    [InlineData(@"C:\a\x.pdf")]
    [InlineData(@"C:\a\noextension")]
    [InlineData(null)]
    public void NonVideosAreNotImportableVideo(string? path) =>
        Assert.Equal(VideoImportability.NotVideo, MediaInputKinds.ImportableVideo(path));

    [Fact]
    public void EveryVideoExtensionIsEitherReadableOrNeedsAnExtensionNeverBoth()
    {
        foreach (var extension in MediaInputKinds.VideoExtensions)
        {
            var readable = MediaInputKinds.ReadableVideoExtensions.Contains(extension);
            var needs = MediaInputKinds.ExtensionVideoExtensions.Contains(extension);
            Assert.True(readable ^ needs, extension);
        }
        Assert.Equal(MediaInputKinds.VideoExtensions.Count,
            MediaInputKinds.ReadableVideoExtensions.Count + MediaInputKinds.ExtensionVideoExtensions.Count);
    }

    [Fact]
    public void ImageAndVideoTablesDoNotOverlap()
    {
        Assert.Empty(MediaInputKinds.ImageExtensions.Intersect(MediaInputKinds.VideoExtensions, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(13, MediaInputKinds.ImageExtensions.Count);
        Assert.Equal(13, MediaInputKinds.VideoExtensions.Count);
    }

    [Fact]
    public void ASupportedFileMatchesTheToolAndOpensWithoutAnExtension()
    {
        Assert.True(MediaInputKinds.IsSupportedForTool(@"C:\a\clip.mp4", MediaTool.VideoCompressor));
        Assert.True(MediaInputKinds.IsSupportedForTool(@"C:\a\clip.wmv", MediaTool.GifMaker));
        Assert.False(MediaInputKinds.IsSupportedForTool(@"C:\a\clip.mkv", MediaTool.VideoCompressor));
        Assert.False(MediaInputKinds.IsSupportedForTool(@"C:\a\clip.webm", MediaTool.GifMaker));
        Assert.True(MediaInputKinds.InputMatchesTool(@"C:\a\clip.mkv", MediaTool.VideoCompressor));
        Assert.True(MediaInputKinds.IsSupportedForTool(@"C:\a\x.heic", MediaTool.ImageCompressor));
        Assert.True(MediaInputKinds.IsSupportedForTool(@"C:\a\x.png", MediaTool.TextExtractor));
        Assert.False(MediaInputKinds.IsSupportedForTool(@"C:\a\clip.mp4", MediaTool.ImageCompressor));
    }
}
