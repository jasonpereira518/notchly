// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the GIF maker of upstream's MediaService (makeGIFWork, writeGIF). Upstream asks AVAssetImageGenerator for one picture per
// frame and ImageIO for the GIF; here the Media Foundation frame reader supplies the pictures (turned upright, scaled by area averaging) and
// Core's GIF encoder writes the file. A size target runs Core's measured passes: narrower and slower until it fits, at most four.
using System.IO;
using Notchly.App.Platform.Recording;
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.App.MediaTools;

internal static class MediaGifMaker
{
    public const string TooLong = "This clip is too long for a GIF at this frame rate. Trim it or lower the frame rate.";

    /// <summary>Makes <paramref name="output"/> (a path that does not exist yet); throws <see cref="MediaToolException"/> or <see cref="OperationCanceledException"/>.</summary>
    public static async Task<VideoOutcome> RunAsync(string input, string output, MediaGifOptions options, IProgress<double>? progress, CancellationToken cancel)
    {
        var started = DateTime.UtcNow;
        var facts = await MediaVideoProbe.ProbeAsync(input) ?? throw new MediaToolException(MediaToolException.Unsupported);
        var trim = MediaVideoSupport.SanitizedTrim(options.Start, options.End, facts.Duration.TotalSeconds);
        if (trim.Duration <= 0) throw new MediaToolException(MediaToolException.Unsupported);
        var display = new SizeD(facts.DisplayWidth, facts.DisplayHeight);
        var directory = Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".";
        Directory.CreateDirectory(directory);
        var staged = MediaNaming.TemporaryOutputPath(output, Guid.NewGuid());
        try
        {
            await Task.Run(() =>
            {
                if (options.Sizing == MediaSizingMode.TargetSize)
                {
                    var passes = 0;
                    var step = MediaTargetGifPlan.Run(options.TargetBytes, trim.Duration, display.Width, plan =>
                    {
                        var fraction = passes++ / (double)MediaVideoSupport.MaximumTargetGifPasses;
                        Write(input, staged, facts, trim, plan.Width, plan.Fps, options, new Progress<double>(p => progress?.Report(fraction + p / MediaVideoSupport.MaximumTargetGifPasses)), cancel);
                        return new FileInfo(staged).Length;
                    });
                    if (step.Status == MediaTargetStatus.TooLong) throw new MediaToolException(TooLong);
                    if (step.Status != MediaTargetStatus.Done) throw new MediaToolException(MediaToolException.TargetTooSmall);
                }
                else
                {
                    Write(input, staged, facts, trim, options.Width, MediaVideoSupport.SanitizedFps(options.Fps, 12, 30), options, progress, cancel);
                }
            }, cancel);
            cancel.ThrowIfCancellationRequested();
            File.Move(staged, output, false);
            staged = "";
            progress?.Report(1);
            return new VideoOutcome(output, facts.Bytes, new FileInfo(output).Length, (DateTime.UtcNow - started).TotalSeconds);
        }
        finally
        {
            if (staged.Length > 0) { try { File.Delete(staged); } catch (IOException) { } }
        }
    }

    private static void Write(string input, string staged, VideoFacts facts, MediaTrimRange trim, int maxDimension, double requestedFps,
        MediaGifOptions options, IProgress<double>? progress, CancellationToken cancel)
    {
        var fps = Math.Clamp((int)Math.Round(requestedFps), 1, 30);
        var count = MediaVideoSupport.SafeGifFrameCount(trim.Duration, fps) ?? throw new MediaToolException(TooLong);
        var size = MediaVideoSupport.ScaledEvenVideoSize(new SizeD(facts.DisplayWidth, facts.DisplayHeight), Math.Max(2, maxDimension));
        int width = (int)size.Width, height = (int)size.Height;
        using var frames = SequentialFrames.Open(input, facts.Rotation) ?? throw new MediaToolException(MediaToolException.Unsupported);
        var scaled = new byte[width * height * 4];
        var step = options.Quality < 0.5 ? 1 + (int)Math.Round((0.5 - options.Quality) * 12) : 1;
        using var file = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None);
        using var encoder = new GifEncoder(file, fps, new GifEncoderOptions { Loops = options.Loops });
        for (var i = 0; i < count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var at = Math.Min(trim.End, trim.Start + i / (double)fps);
            var frame = frames.FrameAt(at) ?? throw new MediaToolException(MediaToolException.Unsupported);
            if (frame.Width == width && frame.Height == height) Buffer.BlockCopy(frame.Bgra, 0, scaled, 0, scaled.Length);
            else FrameScaler.Scale(frame.Bgra, frame.Width, frame.Height, scaled, width, height);
            if (step > 1) FrameScaler.Posterize(scaled, step);
            encoder.AddFrame(scaled, width, height, width * 4);
            progress?.Report(0.98 * (i + 1) / count);
        }
        encoder.Finish();
    }
}

/// <summary>Plain pixel work on top-down BGRA pictures.</summary>
internal static class FrameScaler
{
    /// <summary>Scales by averaging the source pixels each target pixel covers (a box filter, which keeps text legible when shrinking).</summary>
    public static void Scale(byte[] source, int sourceWidth, int sourceHeight, byte[] target, int width, int height)
    {
        var columns = new int[width + 1];
        for (var x = 0; x <= width; x++) columns[x] = (int)((long)x * sourceWidth / width);
        for (var y = 0; y < height; y++)
        {
            var top = (int)((long)y * sourceHeight / height);
            var bottom = Math.Max(top + 1, (int)((long)(y + 1) * sourceHeight / height));
            for (var x = 0; x < width; x++)
            {
                var left = columns[x];
                var right = Math.Max(left + 1, columns[x + 1]);
                long b = 0, g = 0, r = 0;
                for (var sy = top; sy < bottom; sy++)
                {
                    var offset = (sy * sourceWidth + left) * 4;
                    for (var sx = left; sx < right; sx++, offset += 4) { b += source[offset]; g += source[offset + 1]; r += source[offset + 2]; }
                }
                var n = (bottom - top) * (right - left);
                var o = (y * width + x) * 4;
                target[o] = (byte)(b / n);
                target[o + 1] = (byte)(g / n);
                target[o + 2] = (byte)(r / n);
                target[o + 3] = 255;
            }
        }
    }

    /// <summary>Snaps every colour value to a multiple of <paramref name="step"/>, which lets a GIF's compression do more.</summary>
    public static void Posterize(byte[] pixels, int step)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(pixels[i] / step * step);
            pixels[i + 1] = (byte)(pixels[i + 1] / step * step);
            pixels[i + 2] = (byte)(pixels[i + 2] / step * step);
        }
    }
}
