// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the media tools' "open in the recording editor" (upstream RecorderTakeStore.importVideo plus the editor hand-off). A video from
// anywhere becomes a take of its own: a private copy as the master, its sound extracted to the computer-sound track, and no pointer or typing
// tracks (the editor opens a take without them). The original file is never touched, and a failed or cancelled import leaves no folder behind.
using System.IO;
using Notchly.App.Platform.Recording;
using Notchly.App.Recorder;
using Notchly.Core.Media;
using Notchly.Core.Recorder;
using Serilog;

namespace Notchly.App.MediaTools;

internal sealed record ImportResult(RecordingTake? Take, string? Failure);

internal static class MediaVideoImporter
{
    public const string NotReadable = "Windows cannot open this kind of video in the editor.";
    public const string NoSpace = "There is not enough free space to open this video in the editor.";
    public const string Unreadable = "This video could not be read.";

    public static async Task<ImportResult> ImportAsync(string path, CancellationToken cancel)
    {
        if (MediaInputKinds.ImportableVideo(path) != VideoImportability.Readable) return new ImportResult(null, NotReadable);
        var facts = await MediaVideoProbe.ProbeAsync(path);
        if (facts is null) return new ImportResult(null, Unreadable);

        var info = new FileInfo(path);
        var root = ScreenRecorderService.TakeRoot();
        Directory.CreateDirectory(root);
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { free = long.MaxValue; }
        var decision = RecorderTakeRules.DecideImport(
            new RecorderImportSource(info.Exists, info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint), info.Exists ? info.Length : 0), free);
        if (decision == RecorderImportDecision.NotEnoughSpace) return new ImportResult(null, NoSpace);
        if (decision != RecorderImportDecision.Allowed) return new ImportResult(null, Unreadable);

        var folder = Path.Combine(root, RecorderTakeRules.FolderName(Guid.NewGuid()));
        var files = new RecorderTakeFiles(folder);
        try
        {
            Directory.CreateDirectory(folder);
            await Task.Run(() => File.Copy(path, files.Video, false), cancel);
            var hasSound = facts.HasAudio && await Task.Run(() => VideoAudioExtractor.Extract(files.Video, files.SystemAudio, cancel), cancel);
            cancel.ThrowIfCancellationRequested();
            var take = new RecordingTake(folder, facts.Duration, facts.DisplayWidth, facts.DisplayHeight, false, hasSound, false, 1.0, facts.Rotation);
            folder = "";
            return new ImportResult(take, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning(e, "Media: the video could not be copied into a take");
            return new ImportResult(null, Unreadable);
        }
        finally
        {
            if (folder.Length > 0) { try { Directory.Delete(folder, true); } catch (IOException) { } }
        }
    }
}
