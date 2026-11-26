// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the GIF sizing and timing rules of upstream Sources/Vorssaint/Services/Recorder/RecorderSupport.swift (GIFSize, gifFrameCount,
// gifOutputSize, sanitizedGIFFrameRate, evenSize), RecorderGIFWriter.swift (the cumulative centisecond clock, the 300 frame chunk and
// the pending pixel budget) and RecorderFastGIFWriter.swift (the batch size and the canvas limits).
namespace Notchly.Core.Recorder;

/// <summary>The long-edge presets older settings used for the GIF picture size; the editor now stores a scale percent instead.</summary>
public enum GifSizePreset { Small, Medium, Large }

public static class GifSizing
{
    // MARK: - Limits

    /// <summary>The smallest side a GIF picture may have (upstream RecorderSupport.minimumSide).</summary>
    public const int MinimumSide = 32;

    /// <summary>The largest side the encoder accepts (upstream RecorderFastGIFWriter).</summary>
    public const int MaximumSide = 8192;

    /// <summary>The most pixels one picture may have, 8192 x 8192.</summary>
    public const long MaximumPixels = 67_108_864;

    /// <summary>The scale the editor starts a GIF export at.</summary>
    public const int DefaultScalePercent = 75;

    /// <summary>Frames per chunk; each chunk opens on a full picture (upstream RecorderGIFWriter.framesPerChunk).</summary>
    public const int FramesPerChunk = 300;

    /// <summary>The decoded pixels one chunk or batch may hold at once, 500 MiB (upstream maximumPendingBytes).</summary>
    public const long MaximumPendingBytes = 500L * 1024 * 1024;

    /// <summary>The frame rates the editor offers.</summary>
    public static readonly IReadOnlyList<int> FrameRates = new[] { 8, 12, 15 };

    public const int DefaultFrameRate = 12;

    // MARK: - Frame rate, preset

    /// <summary>A stored frame rate, kept within 1...50 and 12 when it is outside that (upstream sanitizedGIFFrameRate).</summary>
    public static int SanitizedFrameRate(int raw) => raw is >= 1 and <= 50 ? raw : DefaultFrameRate;

    /// <summary>A stored scale percent, kept within 1...100 and the default 75 when it is outside that.</summary>
    public static int SanitizedScalePercent(int raw) => raw is >= 1 and <= 100 ? raw : DefaultScalePercent;

    /// <summary>The long edge of a legacy preset: small 420, medium 600, large 800.</summary>
    public static int LongEdge(GifSizePreset preset) => preset switch
    {
        GifSizePreset.Small => 420,
        GifSizePreset.Large => 800,
        _ => 600,
    };

    /// <summary>The raw text the settings store for a preset.</summary>
    public static string Raw(this GifSizePreset preset) => preset switch
    {
        GifSizePreset.Small => "small",
        GifSizePreset.Large => "large",
        _ => "medium",
    };

    /// <summary>A stored preset name; anything unknown is medium (upstream sanitizedGIFSize).</summary>
    public static GifSizePreset ParsePreset(string? raw) => raw switch
    {
        "small" => GifSizePreset.Small,
        "large" => GifSizePreset.Large,
        _ => GifSizePreset.Medium,
    };

    // MARK: - Frame count

    /// <summary>
    /// How many pictures a clip of <paramref name="duration"/> seconds has at <paramref name="fps"/>: its whole frames, at least one,
    /// and none when the duration or rate is unusable (upstream gifFrameCount).
    /// </summary>
    public static int FrameCount(double duration, int fps)
    {
        if (double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0 || fps <= 0) return 0;
        var count = Math.Floor(duration * fps);
        if (double.IsNaN(count) || double.IsInfinity(count) || count >= int.MaxValue) return 0;
        return Math.Max(1, (int)count);
    }

    // MARK: - Output size

    /// <summary>The side length rounded down to an even number, never below 32 (upstream evenSide).</summary>
    public static int EvenSide(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return MinimumSide;
        var rounded = (int)Math.Min(Math.Max(MinimumSide, Math.Floor(value)), int.MaxValue - 1);
        return rounded % 2 == 0 ? rounded : rounded - 1;
    }

    /// <summary>Both sides made whole, even, and at least 32.</summary>
    public static (int Width, int Height) EvenSize(double width, double height) => (EvenSide(width), EvenSide(height));

    /// <summary>
    /// The picture size for a scale percent (default 75). Both axes shrink by the same factor, raised when the percent would make the
    /// short side smaller than 32 pixels, then made even (upstream gifOutputSize(source:scalePercent:)).
    /// </summary>
    public static (int Width, int Height) OutputSize(double sourceWidth, double sourceHeight, int scalePercent = DefaultScalePercent)
    {
        var requested = Math.Min(100, Math.Max(1, scalePercent)) / 100.0;
        var shortest = Math.Min(sourceWidth, sourceHeight);
        if (double.IsNaN(shortest) || double.IsInfinity(shortest) || shortest <= 0) return EvenSize(sourceWidth, sourceHeight);
        var scale = Math.Min(1, Math.Max(requested, MinimumSide / shortest));
        return EvenSize(sourceWidth * scale, sourceHeight * scale);
    }

    /// <summary>
    /// The picture size for a legacy long-edge preset: the long edge shrinks to the preset and never grows (upstream
    /// gifOutputSize(source:size:)).
    /// </summary>
    public static (int Width, int Height) OutputSize(double sourceWidth, double sourceHeight, GifSizePreset preset)
    {
        var edge = LongEdge(preset);
        var longest = Math.Max(sourceWidth, sourceHeight);
        if (double.IsNaN(longest) || longest <= 0) return (edge, edge);
        var factor = Math.Min(1, edge / longest);
        return EvenSize(sourceWidth * factor, sourceHeight * factor);
    }

    /// <summary>Whether the encoder takes a picture of this size: both sides 1...8192 and at most 67,108,864 pixels.</summary>
    public static bool IsValidCanvas(int width, int height) =>
        width >= 1 && height >= 1 && width <= MaximumSide && height <= MaximumSide && (long)width * height <= MaximumPixels;

    // MARK: - Batches and chunks

    /// <summary>
    /// How many pictures are sampled for one palette and held at once: 16 at most, fewer for large pictures so the pending pixels stay
    /// near 500 MiB (upstream framesPerBatch, min(16, max(1, 120,000,000 / (w*h)))).
    /// </summary>
    public static int BatchSize(int width, int height)
    {
        if (width <= 0 || height <= 0) return 1;
        return (int)Math.Min(16, Math.Max(1, 120_000_000L / ((long)width * height)));
    }

    /// <summary>
    /// How many pictures one chunk may hold: 300, fewer when the pictures are so large that 300 would exceed the pending pixel
    /// budget (upstream flushes early in that case).
    /// </summary>
    public static int ChunkLength(int width, int height)
    {
        if (width <= 0 || height <= 0) return FramesPerChunk;
        var bytes = (long)width * height * 4;
        return (int)Math.Min(FramesPerChunk, Math.Max(1, MaximumPendingBytes / bytes));
    }

    // MARK: - Delays

    /// <summary>
    /// The delay of picture <paramref name="index"/> in centiseconds. The cumulative clock is rounded rather than each delay, so 12
    /// and 15 fps do not drift over a long recording: the delays of n pictures always add up to round(n * 100 / fps).
    /// </summary>
    public static int DelayCentiseconds(int index, int fps)
    {
        if (fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
        var start = Math.Round(index * 100.0 / fps, MidpointRounding.AwayFromZero);
        var end = Math.Round((index + 1) * 100.0 / fps, MidpointRounding.AwayFromZero);
        return (int)(end - start);
    }

    /// <summary>The playing time of the first <paramref name="frames"/> pictures, in centiseconds.</summary>
    public static long TotalCentiseconds(int frames, int fps) =>
        (long)Math.Round(frames * 100.0 / fps, MidpointRounding.AwayFromZero);
}
