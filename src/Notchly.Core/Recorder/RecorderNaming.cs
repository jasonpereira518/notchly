// SPDX-License-Identifier: GPL-3.0-or-later
// Port of RecorderService.saveDestination from upstream Sources/Vorssaint/Services/Recorder/ScreenRecorderService.swift: the configured
// folder when it still exists, otherwise the Desktop, with a unique dated name. Deliberately the same shape the screenshot tool uses
// (ScreenshotNaming), so both tools behave the same way about where things land. Pure: the file system comes in as delegates.
using Notchly.Core.Capture;

namespace Notchly.Core.Recorder;

public static class RecorderNaming
{
    /// <summary>Upstream's default file name prefix before localisation.</summary>
    public const string DefaultPrefix = "Recording";

    /// <summary>"Recording 2026-07-24 at 15.04.09.mp4": locale independent, colon free.</summary>
    public static string FileName(string? prefix, DateTime date, string fileExtension) =>
        ScreenshotNaming.FileName(string.IsNullOrWhiteSpace(prefix) ? DefaultPrefix : prefix, date, fileExtension);

    /// <summary>The configured folder when it exists (a leading "~" and %VARIABLES% expand), otherwise the fallback, otherwise the home folder.</summary>
    public static string ResolveFolder(string? storedFolder, Func<string, bool> directoryExists, string fallbackFolder, string homeFolder) =>
        ScreenshotNaming.ResolveBaseFolder(storedFolder, directoryExists, fallbackFolder, homeFolder);

    /// <summary>The first free "name.ext", "name 2.ext" ... "name 9999.ext" in the folder.</summary>
    public static string UniqueFileName(string name, Func<string, bool> exists) => ScreenshotNaming.UniqueFileName(name, exists);

    /// <summary>The whole save decision: folder, then a dated file name that does not collide there.</summary>
    /// <param name="fileExists">Whether a full path is already taken.</param>
    public static (string Folder, string FileName) ResolveDestination(
        string? storedFolder, string? prefix, DateTime date, string fileExtension,
        string fallbackFolder, string homeFolder, Func<string, bool> directoryExists, Func<string, bool> fileExists)
    {
        var folder = ResolveFolder(storedFolder, directoryExists, fallbackFolder, homeFolder);
        var name = UniqueFileName(FileName(prefix, date, fileExtension), candidate => fileExists(Path.Combine(folder, candidate)));
        return (folder, name);
    }

    /// <summary>
    /// A sibling of the destination an export is written to before it takes the destination's place, so a cancelled or failed
    /// export never damages a file that was already there. It keeps the destination's extension and folder, so putting it in
    /// place is a rename on one volume.
    /// </summary>
    public static string StagingPath(string destination, Guid id)
    {
        var folder = Path.GetDirectoryName(destination) ?? "";
        var name = ".notchly-partial-" + id.ToString("D").ToUpperInvariant() + Path.GetExtension(destination);
        return folder.Length == 0 ? name : Path.Combine(folder, name);
    }
}
