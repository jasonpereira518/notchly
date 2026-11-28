// SPDX-License-Identifier: GPL-3.0-or-later
// Port of NotchFileToolsSupport.accepts, optimizationTool and destinationIsOutsideInputs from upstream
// Sources/Vorssaint/Services/Notch/NotchFileToolsSupport.swift (the Files page's drop and archive rules). Deliberate Windows changes:
// a file URL becomes a fully qualified local path (ArchiveSupport.IsArchivableInput), the file's UTType becomes its extension
// (MediaInputKinds), and containment reuses ArchiveSupport.DestinationIsOutsideInputs, which compares normalised paths without
// touching the disk, so a symbolic link or junction is not resolved here (the caller resolves them first). The notch drop area
// geometry and the ditto archiver process of the same file are not ported.
using Notchly.Core.Shelf;

namespace Notchly.Core.Media;

public static class MediaFileTools
{
    /// <summary>
    /// Whether a drop of these files fits the tool: at least one file, every one a local path of the kind the tool takes, and a
    /// single file for everything but the image compressor (several images can be converted in one go, a video is one file).
    /// </summary>
    public static bool Accepts(IReadOnlyCollection<string> paths, MediaTool tool)
    {
        if (paths.Count == 0 || !paths.All(IsLocalPath)) return false;
        if (tool != MediaTool.ImageCompressor && paths.Count != 1) return false;
        return paths.All(path => MediaInputKinds.InputMatchesTool(path, tool));
    }

    /// <summary>
    /// The tool a drop on the Files page's "optimize" zone goes to: the image compressor when every file is an image, else the video
    /// compressor when it is one video, else null.
    /// </summary>
    public static MediaTool? OptimizationTool(IReadOnlyCollection<string> paths)
    {
        if (Accepts(paths, MediaTool.ImageCompressor)) return MediaTool.ImageCompressor;
        if (Accepts(paths, MediaTool.VideoCompressor)) return MediaTool.VideoCompressor;
        return null;
    }

    /// <summary>
    /// Whether an archive written at <paramref name="destination"/> stays out of every input (it would otherwise try to contain
    /// itself). False for no inputs, for anything that is not a local path (a web address cannot reach the archiver), and for an
    /// input that is a whole drive.
    /// </summary>
    public static bool DestinationIsOutsideInputs(string destination, IReadOnlyCollection<string> inputs)
    {
        if (!IsLocalPath(destination) || inputs.Count == 0 || !inputs.All(IsLocalPath)) return false;
        foreach (var input in inputs)
        {
            var root = ShelfStore.NormalizePath(input);
            if (string.Equals(Path.GetPathRoot(root)?.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return ArchiveSupport.DestinationIsOutsideInputs(destination, inputs);
    }

    private static bool IsLocalPath(string? path) => !string.IsNullOrWhiteSpace(path) && ArchiveSupport.IsArchivableInput(path);
}
