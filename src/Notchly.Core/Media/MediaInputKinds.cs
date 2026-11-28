// SPDX-License-Identifier: GPL-3.0-or-later
// Port of MediaSupport.inputMatchesTool from upstream Sources/Vorssaint/Services/Media/MediaSupport.swift and of the input type lists
// in MediaWorkspaceView.swift / NotchFileToolsSupport.accepts. Deliberate Windows change: macOS asks the file's UTType and checks
// that it conforms to movie/video or image; Windows has no such registry for a path, so the file extension decides. The extension
// tables below are what Windows Imaging Component and Media Foundation read on a stock install, plus the containers that need a
// codec extension (flagged, not hidden).
namespace Notchly.Core.Media;

/// <summary>What a file is to the media tools.</summary>
public enum MediaInputKind { Image, Video, Other }

/// <summary>Whether a video container opens without installing anything on a stock Windows.</summary>
public enum VideoImportability
{
    /// <summary>Not a video the tools know.</summary>
    NotVideo,

    /// <summary>Media Foundation reads it out of the box.</summary>
    Readable,

    /// <summary>A video, but Windows needs an extension (or another decoder) to read it: mkv and webm.</summary>
    NeedsExtension,
}

public static class MediaInputKinds
{
    /// <summary>Image extensions, lower case without the dot.</summary>
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "png", "gif", "bmp", "tif", "tiff", "heic", "heif", "webp", "avif", "jfif", "ico",
    };

    /// <summary>Video extensions, lower case without the dot.</summary>
    public static readonly IReadOnlySet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "m4v", "mov", "wmv", "avi", "mpg", "mpeg", "ts", "mts", "m2ts", "3gp", "mkv", "webm",
    };

    /// <summary>The video extensions Media Foundation reads on a stock Windows.</summary>
    public static readonly IReadOnlySet<string> ReadableVideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "m4v", "mov", "wmv", "avi", "mpg", "mpeg", "3gp", "ts", "mts", "m2ts",
    };

    /// <summary>The video extensions that need a Windows extension to open.</summary>
    public static readonly IReadOnlySet<string> ExtensionVideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mkv", "webm",
    };

    /// <summary>The extension of a path, lower case, without the dot; empty when it has none.</summary>
    public static string Extension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var name = path.AsSpan().TrimEnd(' ');
        var dot = name.LastIndexOf('.');
        var separator = name.LastIndexOfAny('\\', '/');
        if (dot < 0 || dot < separator || dot == name.Length - 1) return "";
        return name[(dot + 1)..].ToString().ToLowerInvariant();
    }

    /// <summary>Whether the path names an image, a video or neither, by its extension.</summary>
    public static MediaInputKind Kind(string? path)
    {
        var extension = Extension(path);
        if (extension.Length == 0) return MediaInputKind.Other;
        if (ImageExtensions.Contains(extension)) return MediaInputKind.Image;
        if (VideoExtensions.Contains(extension)) return MediaInputKind.Video;
        return MediaInputKind.Other;
    }

    /// <summary>
    /// Whether a dropped file fits the selected tool: the video compressor and GIF maker take video, the image compressor and text
    /// extractor take images. Without this, dropping a PDF on the image tool would be accepted by anything that opens it.
    /// </summary>
    public static bool InputMatchesTool(string? path, MediaTool tool) => Kind(path) == tool.InputKind();

    /// <summary>The kind of file a tool takes.</summary>
    public static MediaInputKind InputKind(this MediaTool tool) =>
        tool.UsesVideoDuration() ? MediaInputKind.Video : MediaInputKind.Image;

    /// <summary>Whether Media Foundation reads this video on a stock Windows, needs an extension for it, or it is no video.</summary>
    public static VideoImportability ImportableVideo(string? path)
    {
        var extension = Extension(path);
        if (ReadableVideoExtensions.Contains(extension)) return VideoImportability.Readable;
        if (ExtensionVideoExtensions.Contains(extension)) return VideoImportability.NeedsExtension;
        return VideoImportability.NotVideo;
    }

    /// <summary>
    /// Whether the tool can actually open the file here: it matches the tool, and a video is one Windows reads without an
    /// extension. Use <see cref="InputMatchesTool"/> to decide what a drop zone highlights and this to decide whether to start.
    /// </summary>
    public static bool IsSupportedForTool(string? path, MediaTool tool)
    {
        if (!InputMatchesTool(path, tool)) return false;
        return tool.InputKind() != MediaInputKind.Video || ImportableVideo(path) == VideoImportability.Readable;
    }
}
