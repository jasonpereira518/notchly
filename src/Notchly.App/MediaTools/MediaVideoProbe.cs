// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: what the media tools need to know about a video before they touch it (upstream loads the AVAsset's duration, natural
// size, preferred transform and frame rate). The shell's property handlers answer from the file header without decoding anything.
using System.IO;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Notchly.App.MediaTools;

/// <summary>A video's facts: its stored size, the clockwise turn that stands it upright, its length, frame rate and whether it has sound.</summary>
internal sealed record VideoFacts(int Width, int Height, int Rotation, TimeSpan Duration, double FrameRate, bool HasAudio, long Bytes)
{
    /// <summary>The size it is shown at (width and height swap for a sideways phone video).</summary>
    public int DisplayWidth => Rotation is 90 or 270 ? Height : Width;

    public int DisplayHeight => Rotation is 90 or 270 ? Width : Height;
}

internal static class MediaVideoProbe
{
    /// <summary>Reads a video's header; null when Windows does not know the file as a video.</summary>
    public static async Task<VideoFacts?> ProbeAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
            var video = await file.Properties.GetVideoPropertiesAsync();
            if (video.Width == 0 || video.Height == 0) return null;
            var extra = await file.Properties.RetrievePropertiesAsync(["System.Video.FrameRate", "System.Audio.SampleRate", "System.Audio.ChannelCount"]);
            var frameRate = extra.TryGetValue("System.Video.FrameRate", out var rate) && rate is uint thousandths ? thousandths / 1000.0 : 0;
            var hasAudio = extra.TryGetValue("System.Audio.SampleRate", out var hertz) && hertz is uint and > 0
                           || extra.TryGetValue("System.Audio.ChannelCount", out var channels) && channels is uint and > 0;
            // Windows reports the file's own rotation flag, which Media Foundation defines counter-clockwise (measured with the system
            // transcoder: a file flagged 90 is shown with its top-left corner at the bottom-left). The turn to show it upright is the
            // clockwise complement.
            var rotation = video.Orientation switch
            {
                VideoOrientation.Rotate90 => 270,
                VideoOrientation.Rotate180 => 180,
                VideoOrientation.Rotate270 => 90,
                _ => 0,
            };
            return new VideoFacts((int)video.Width, (int)video.Height, rotation, video.Duration, frameRate, hasAudio, new FileInfo(path).Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return null;
        }
    }
}
