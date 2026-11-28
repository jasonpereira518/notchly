// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the video and GIF half of upstream Sources/Vorssaint/Services/Media/MediaSupport.swift (MediaSupport: the sanitisers,
// safeGIFFrameCount, maximumGIFDuration, gifLoopCount, videoSizePlan, targetAudioBitRate, targetRetryScale, targetGIFStartFPS,
// targetGIFStartWidth, gifSizePlan, scaledEvenSize, scaledVideoSize), keeping its numbers. Swift's rounded() rounds halves away from
// zero, so every rounding here is MidpointRounding.AwayFromZero. scaledEvenSize is named ScaledEvenVideoSize so it cannot clash with
// the image helper of the same upstream name.
//
// Deliberate Windows changes: upstream's resolution mode hands the whole job to macOS avconvert presets (avconvertPreset), which
// Windows lacks, so ResolutionBitRate, OutputFrameRate and DisplaySize are new and turn the same "quality" slider into an explicit
// bit rate for the Media Foundation encoder. The target size mode already encodes with an explicit bit rate upstream
// (MediaVideoTargetEncoder), so its plan maths is a straight port.
using Notchly.Core.Notch;

namespace Notchly.Core.Media;

public static class MediaVideoSupport
{
    // MARK: - Limits

    /// <summary>The most frames one GIF may hold.</summary>
    public const int MaximumGifFrames = 300;

    public const int MinimumTargetMegabytes = 1;
    public const int MaximumTargetMegabytes = 512;

    /// <summary>A video budget under this is refused rather than encoded into mush.</summary>
    public const int MinimumTargetVideoBitRate = 240_000;

    public const int MinimumTargetGifWidth = 160;
    public const int MaximumTargetGifWidth = 1600;
    public const double MinimumTargetGifFps = 6;

    /// <summary>A size targeted GIF is written at most this many times.</summary>
    public const int MaximumTargetGifPasses = 4;

    /// <summary>
    /// Muxer overhead plus what rate control overshoots by. Asking the encoder for slightly less than the ceiling is what makes the
    /// first pass land under it instead of just above.
    /// </summary>
    public const double TargetSizeHeadroom = 0.94;

    /// <summary>
    /// Bits a pixel needs before H.264 starts smearing detail. A budget that cannot pay this for every source pixel buys fewer
    /// pixels rather than starving the ones it keeps.
    /// </summary>
    public const double TargetBitsPerPixel = 0.07;

    /// <summary>A tiny frame is worse than a soft one, so scaling stops here on the long edge.</summary>
    public const int TargetLongEdgeFloor = 480;

    /// <summary>The lowest and highest bit rate the resolution mode asks the encoder for.</summary>
    public const int MinimumResolutionBitRate = 250_000;

    public const int MaximumResolutionBitRate = 50_000_000;

    /// <summary>HEVC reaches the same picture at about this share of H.264's bit rate.</summary>
    public const double HevcBitRateFactor = 0.65;

    // MARK: - Sanitisers

    /// <summary>A quality kept within 0.1...1; anything not finite is 0.7.</summary>
    public static double SanitizedQuality(double value) =>
        double.IsFinite(value) ? Math.Min(1, Math.Max(0.1, value)) : 0.7;

    /// <summary>A frame rate rounded and kept within 1...max; anything not finite or not positive is the fallback.</summary>
    public static double SanitizedFps(double value, double fallback = 12, double maxFps = 60)
    {
        if (!double.IsFinite(value) || value <= 0) return fallback;
        return Math.Min(maxFps, Math.Max(1, Round(value)));
    }

    /// <summary>A pixel dimension rounded, kept within min...max and even (H.264 needs even sides); invalid input is the even fallback.</summary>
    public static int SanitizedPixelDimension(double value, int fallback, int min = 64, int max = 7680)
    {
        if (!double.IsFinite(value) || value <= 0) return Even(fallback);
        var clamped = Math.Min(max, Math.Max(min, Round(value)));
        return Even((int)clamped);
    }

    /// <summary>A GIF width kept within the tool's 160...1600; a width that is not positive is the default 720.</summary>
    public static int SanitizedGifWidth(int value) =>
        value > 0 ? Math.Min(MaximumTargetGifWidth, Math.Max(MinimumTargetGifWidth, value)) : 720;

    /// <summary>
    /// A trim kept inside the asset. A zero or negative end means "to the end"; an asset with no usable duration gives an empty
    /// range at zero.
    /// </summary>
    public static MediaTrimRange SanitizedTrim(double start, double end, double assetDuration)
    {
        if (!double.IsFinite(assetDuration) || assetDuration <= 0) return new MediaTrimRange(0, 0);
        var cleanStart = double.IsFinite(start) ? Math.Max(0, Math.Min(start, assetDuration)) : 0;
        var proposedEnd = double.IsFinite(end) && end > 0 ? end : assetDuration;
        var cleanEnd = Math.Max(cleanStart, Math.Min(proposedEnd, assetDuration));
        return new MediaTrimRange(cleanStart, cleanEnd);
    }

    /// <summary>A target size in megabytes kept within 1...512.</summary>
    public static int SanitizedTargetMegabytes(int value) =>
        Math.Min(MaximumTargetMegabytes, Math.Max(MinimumTargetMegabytes, value));

    /// <summary>
    /// A target size in bytes. Megabytes are 1000 based, the way a sharing limit is written and the way Explorer reports a file, so a
    /// file that fits a "20 MB" ceiling also fits a 20 MiB one and never the other way around.
    /// </summary>
    public static long TargetBytes(int megabytes) => (long)SanitizedTargetMegabytes(megabytes) * 1_000_000;

    /// <summary>A byte count kept within the 1...512 megabyte range.</summary>
    public static long SanitizedTargetBytes(long bytes) =>
        Math.Min((long)MaximumTargetMegabytes * 1_000_000, Math.Max((long)MinimumTargetMegabytes * 1_000_000, bytes));

    /// <summary>The whole megabytes a byte count stands for (rounded), kept within 1...512; the inverse of <see cref="TargetBytes"/>.</summary>
    public static int TargetMegabytes(long bytes) =>
        SanitizedTargetMegabytes((int)Math.Min(int.MaxValue, Math.Max(0, (long)Math.Round(bytes / 1_000_000.0, MidpointRounding.AwayFromZero))));

    // MARK: - GIF limits

    /// <summary>The frames a GIF of this length and rate needs, or null when that is zero, not finite or above the 300 frame ceiling.</summary>
    public static int? SafeGifFrameCount(double duration, double fps)
    {
        if (!double.IsFinite(duration) || duration <= 0 || !double.IsFinite(fps) || fps <= 0) return null;
        var count = Math.Ceiling(duration * fps);
        if (!double.IsFinite(count) || count < 1 || count > MaximumGifFrames) return null;
        return (int)count;
    }

    /// <summary>The longest clip in whole seconds a GIF at this rate can hold, never under 1.</summary>
    public static int MaximumGifDuration(double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0) return 1;
        return Math.Max(1, (int)Math.Floor(MaximumGifFrames / fps));
    }

    /// <summary>The repeat count to write: 0 loops forever, null omits the repeat metadata so the GIF plays once.</summary>
    public static int? GifLoopCount(bool loops) => loops ? 0 : null;

    // MARK: - Target size: video

    /// <summary>
    /// A file size is a bit rate multiplied by a duration, so a target size is a bit rate budget. The budget then decides how many
    /// pixels are worth keeping, which is why this returns a size the caller did not pick. Null when the clip has no duration or
    /// size, or the budget is under <see cref="MinimumTargetVideoBitRate"/>.
    /// </summary>
    /// <param name="scale">The share of the budget to spend; retries lower it (see <see cref="TargetRetryScale"/>).</param>
    public static MediaVideoSizePlan? VideoSizePlan(long targetBytes, double duration, SizeD sourceSize, double frameRate,
        bool hasAudio, double scale = 1)
    {
        if (targetBytes <= 0
            || !double.IsFinite(duration) || duration <= 0
            || !double.IsFinite(sourceSize.Width) || !double.IsFinite(sourceSize.Height)
            || sourceSize.Width <= 0 || sourceSize.Height <= 0
            || !double.IsFinite(scale) || scale <= 0) return null;

        var fps = SanitizedFps(frameRate, 30);
        var audio = hasAudio ? TargetAudioBitRate(targetBytes, duration) : 0;
        var budget = (long)Math.Floor(targetBytes * 8.0 * TargetSizeHeadroom / duration) - audio;
        var video = (long)(budget * Math.Min(1, scale));
        if (video < MinimumTargetVideoBitRate) return null;

        var affordablePixels = video / (fps * TargetBitsPerPixel);
        var sourcePixels = sourceSize.Width * sourceSize.Height;
        var longestEdge = Math.Max(sourceSize.Width, sourceSize.Height);
        var ratio = Math.Min(1, Math.Sqrt(affordablePixels / sourcePixels));
        var floorRatio = Math.Min(1, TargetLongEdgeFloor / longestEdge);
        var maxDimension = (int)Round(longestEdge * Math.Max(ratio, floorRatio));
        return new MediaVideoSizePlan(ScaledEvenVideoSize(sourceSize, maxDimension),
            (int)Math.Min(int.MaxValue, video), audio);
    }

    /// <summary>Audio gives up half its bit rate (64 kbit/s, else 128) when the whole budget is under 1.2 Mbit/s.</summary>
    public static int TargetAudioBitRate(long targetBytes, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0 || targetBytes <= 0) return 128_000;
        return targetBytes * 8.0 / duration < 1_200_000 ? 64_000 : 128_000;
    }

    /// <summary>
    /// One pass of rate control lands near the budget, not on it. A pass that overshoots derives the next scale from what it
    /// actually produced, and gives up at least a tenth so the sequence always converges. Null when the pass already fits or the
    /// numbers are unusable.
    /// </summary>
    public static double? TargetRetryScale(double current, long actualBytes, long targetBytes)
    {
        if (!double.IsFinite(current) || current <= 0 || actualBytes <= 0 || targetBytes <= 0 || actualBytes <= targetBytes) return null;
        var next = current * targetBytes / actualBytes * TargetSizeHeadroom;
        if (!double.IsFinite(next) || next <= 0) return null;
        return Math.Min(current * 0.9, next);
    }

    // MARK: - Target size: GIF

    /// <summary>
    /// Aiming at a size means no frame rate was picked, so the first pass takes the highest one the frame ceiling allows (up to
    /// <paramref name="preferred"/>) and the measured passes take it down from there. Never under 6.
    /// </summary>
    public static double TargetGifStartFps(double duration, double preferred = 15)
    {
        if (!double.IsFinite(duration) || duration <= 0) return preferred;
        var fitting = Math.Floor(MaximumGifFrames / duration);
        return Math.Max(MinimumTargetGifFps, Math.Min(preferred, fitting));
    }

    /// <summary>The width a size targeted GIF starts at: the source width kept within 160...1600, 1600 when it is unknown.</summary>
    public static int TargetGifStartWidth(double sourceWidth)
    {
        if (!double.IsFinite(sourceWidth) || sourceWidth <= 0) return MaximumTargetGifWidth;
        return Math.Max(MinimumTargetGifWidth, (int)Math.Min(MaximumTargetGifWidth, Round(sourceWidth)));
    }

    /// <summary>
    /// A GIF has no bit rate to aim at: its weight is frames times pixels, so overshooting is corrected by dropping frames first,
    /// since motion survives a lower rate better than detail survives a smaller frame. Null when the GIF already fits or is
    /// already at both floors.
    /// </summary>
    public static MediaGifSizePlan? GifSizePlan(int width, double fps, long actualBytes, long targetBytes)
    {
        if (actualBytes <= 0 || targetBytes <= 0 || actualBytes <= targetBytes) return null;
        var currentWidth = Math.Max(1, width);
        var currentFps = SanitizedFps(fps, 12, 30);
        var ratio = Math.Min(0.9, targetBytes * TargetSizeHeadroom / actualBytes);
        var nextFps = Math.Max(MinimumTargetGifFps, Round(currentFps * ratio));
        var remaining = Math.Min(1, ratio / (nextFps / currentFps));
        var nextWidth = Math.Max(MinimumTargetGifWidth, (int)Round(currentWidth * Math.Sqrt(remaining)));
        if (nextWidth >= currentWidth && nextFps >= currentFps) return null;
        return new MediaGifSizePlan(nextWidth, nextFps);
    }

    // MARK: - Sizes

    /// <summary>
    /// The source scaled so its long edge is at most <paramref name="maxDimension"/> (never upscaled), both sides rounded and made
    /// even (upstream scaledEvenSize).
    /// </summary>
    public static SizeD ScaledEvenVideoSize(SizeD source, int maxDimension)
    {
        var width = Math.Max(1, Math.Abs(source.Width));
        var height = Math.Max(1, Math.Abs(source.Height));
        double maxSide = Math.Max(2, maxDimension);
        var scale = Math.Min(1, maxSide / Math.Max(width, height));
        return new SizeD(Even(Math.Max(2, (int)Round(width * scale))), Even(Math.Max(2, (int)Round(height * scale))));
    }

    /// <summary>The same size with both sides rounded down to a multiple of 16, the way the encoder likes them (upstream scaledVideoSize).</summary>
    public static SizeD ScaledVideoSize(SizeD source, int maxDimension)
    {
        var size = ScaledEvenVideoSize(source, maxDimension);
        return new SizeD(MultipleOf16((int)size.Width), MultipleOf16((int)size.Height));
    }

    // MARK: - New on Windows: resolution mode

    /// <summary>
    /// The video bit rate the resolution mode asks the encoder for. Upstream hands the quality slider to avconvert presets; here the
    /// slider sets the bits a pixel gets, 0.04 at the lowest quality up to 0.18 at the highest, times the pixels per second. HEVC
    /// needs 65 percent of that, and the result is kept within 250 kbit/s ... 50 Mbit/s. A size or frame rate that is not a positive
    /// finite number gets the minimum; a quality that is not finite counts as 0.7.
    /// </summary>
    public static int ResolutionBitRate(SizeD outputSize, double fps, double quality, MediaVideoCodec codec)
    {
        if (!double.IsFinite(outputSize.Width) || !double.IsFinite(outputSize.Height) || !double.IsFinite(fps)
            || outputSize.Width <= 0 || outputSize.Height <= 0 || fps <= 0) return MinimumResolutionBitRate;
        var clean = double.IsFinite(quality) ? Math.Clamp(quality, 0, 1) : 0.7;
        var bitsPerPixel = 0.04 + 0.14 * clean;
        var rate = bitsPerPixel * outputSize.Width * outputSize.Height * fps;
        if (codec == MediaVideoCodec.Hevc) rate *= HevcBitRateFactor;
        return (int)Math.Round(Math.Clamp(rate, MinimumResolutionBitRate, MaximumResolutionBitRate), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The frame rate to encode at: the request kept within 1...60 (30 when it is not usable), never above the source's own. A
    /// source rate that is unknown (zero, negative or not finite) leaves the request as it is.
    /// </summary>
    public static double OutputFrameRate(double sourceFps, double requestedFps)
    {
        var request = SanitizedFps(requestedFps, 30);
        if (!double.IsFinite(sourceFps) || sourceFps <= 0) return request;
        return Math.Min(request, sourceFps);
    }

    /// <summary>
    /// The size a viewer sees: the stored frame size, with width and height swapped when the file says to rotate it a quarter turn
    /// (90 or 270 degrees, negatives and multiples of 360 included). Media Foundation reports the rotation as metadata, as
    /// preferredTransform does upstream.
    /// </summary>
    public static SizeD DisplaySize(int width, int height, int orientationDegrees)
    {
        var w = Math.Abs((double)width);
        var h = Math.Abs((double)height);
        var turn = ((orientationDegrees % 360) + 360) % 360;
        return turn is 90 or 270 ? new SizeD(h, w) : new SizeD(w, h);
    }

    // MARK: - Helpers

    private static double Round(double value) => Math.Round(value, MidpointRounding.AwayFromZero);

    private static int Even(int value)
    {
        var positive = Math.Max(2, value);
        return positive % 2 == 0 ? positive : positive - 1;
    }

    private static int MultipleOf16(int value) => Math.Max(16, Math.Max(16, value) / 16 * 16);
}

// MARK: - Pass planners

/// <summary>What a planner wants next.</summary>
public enum MediaTargetStatus
{
    /// <summary>Encode one pass with the plan, measure the file it wrote, and report the size.</summary>
    Encode,

    /// <summary>The last pass fit under the target; <see cref="MediaTargetStep{TPlan}.Bytes"/> is its size.</summary>
    Done,

    /// <summary>The target cannot be reached: the budget is too thin to plan at all, or a GIF is already at both floors.</summary>
    TargetTooSmall,

    /// <summary>Every allowed pass overshot the target.</summary>
    GaveUp,

    /// <summary>A GIF would need more frames than the 300 frame ceiling even at its lowest rate (a trim that is too long).</summary>
    TooLong,
}

/// <summary>A planner's answer: what to do next, and the plan to encode with when that is <see cref="MediaTargetStatus.Encode"/>.</summary>
public readonly record struct MediaTargetStep<TPlan>(MediaTargetStatus Status, TPlan? Plan = default, long Bytes = 0)
    where TPlan : struct
{
    /// <summary>True when the planner has nothing more to ask for.</summary>
    public bool IsTerminal => Status != MediaTargetStatus.Encode;

    /// <summary>True when the run ended without a file at or under the target.</summary>
    public bool IsFailure => Status is MediaTargetStatus.TargetTooSmall or MediaTargetStatus.GaveUp or MediaTargetStatus.TooLong;
}

/// <summary>
/// The pass loop of upstream MediaVideoTargetEncoder.encode as a pure planner. Rate control lands near the budget rather than on
/// it, so the encoder writes a pass, measures the file and reports the size; a pass that overshoots hands the next one a smaller
/// scale of the budget (<see cref="MediaVideoSupport.TargetRetryScale"/>). Upstream reports both a planning refusal and running out
/// of passes as one targetTooSmall failure; here they are <see cref="MediaTargetStatus.TargetTooSmall"/> and
/// <see cref="MediaTargetStatus.GaveUp"/> so a caller can word them differently, and both are failures.
/// </summary>
public sealed class MediaTargetEncodePlan
{
    /// <summary>The most passes one encode may take.</summary>
    public const int MaximumPasses = 3;

    private readonly long _targetBytes;
    private readonly double _duration;
    private readonly SizeD _displaySize;
    private readonly double _frameRate;
    private readonly bool _hasAudio;
    private bool _awaitingReport;

    public MediaTargetEncodePlan(long targetBytes, double duration, SizeD displaySize, double frameRate, bool hasAudio)
    {
        _targetBytes = targetBytes;
        _duration = duration;
        _displaySize = displaySize;
        _frameRate = frameRate;
        _hasAudio = hasAudio;
    }

    /// <summary>The passes whose size has been reported so far.</summary>
    public int PassesReported { get; private set; }

    /// <summary>The share of the budget the current (or last) pass spends.</summary>
    public double Scale { get; private set; } = 1;

    /// <summary>True once a terminal step was returned.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>The first pass: a plan at full scale, or <see cref="MediaTargetStatus.TargetTooSmall"/> when the budget cannot be planned.</summary>
    public MediaTargetStep<MediaVideoSizePlan> Start()
    {
        if (_awaitingReport || PassesReported > 0 || IsFinished) throw new InvalidOperationException("The plan has already started.");
        return Plan();
    }

    /// <summary>
    /// Reports the size of the file the last pass wrote. A file at or under the target is <see cref="MediaTargetStatus.Done"/>; a
    /// bigger one gets a retry at a smaller scale while passes remain, else <see cref="MediaTargetStatus.GaveUp"/>.
    /// </summary>
    public MediaTargetStep<MediaVideoSizePlan> Report(long measuredBytes)
    {
        if (!_awaitingReport) throw new InvalidOperationException("There is no pass waiting for a size.");
        _awaitingReport = false;
        PassesReported++;
        if (measuredBytes <= _targetBytes) return Finish(new(MediaTargetStatus.Done, null, measuredBytes));
        if (PassesReported >= MaximumPasses || MediaVideoSupport.TargetRetryScale(Scale, measuredBytes, _targetBytes) is not { } next)
            return Finish(new(MediaTargetStatus.GaveUp, null, measuredBytes));
        Scale = next;
        return Plan();
    }

    /// <summary>
    /// Runs the whole loop: <paramref name="encodePass"/> writes one pass for a plan and returns the size of the file. The result
    /// is the terminal step.
    /// </summary>
    public static MediaTargetStep<MediaVideoSizePlan> Run(long targetBytes, double duration, SizeD displaySize, double frameRate,
        bool hasAudio, Func<MediaVideoSizePlan, long> encodePass)
    {
        var plan = new MediaTargetEncodePlan(targetBytes, duration, displaySize, frameRate, hasAudio);
        var step = plan.Start();
        while (step.Status == MediaTargetStatus.Encode) step = plan.Report(encodePass(step.Plan!.Value));
        return step;
    }

    private MediaTargetStep<MediaVideoSizePlan> Plan()
    {
        if (MediaVideoSupport.VideoSizePlan(_targetBytes, _duration, _displaySize, _frameRate, _hasAudio, Scale) is not { } plan)
            return Finish(new(MediaTargetStatus.TargetTooSmall, null, 0));
        _awaitingReport = true;
        return new(MediaTargetStatus.Encode, plan, 0);
    }

    private MediaTargetStep<MediaVideoSizePlan> Finish(MediaTargetStep<MediaVideoSizePlan> step)
    {
        IsFinished = true;
        return step;
    }
}

/// <summary>
/// The measured passes of upstream MediaService.makeGIFWork for a size target. A GIF has no bit rate, so the first pass starts from
/// the source width and the highest allowed rate and each overshoot is turned into a smaller rate and width by
/// <see cref="MediaVideoSupport.GifSizePlan"/>. At most <see cref="MediaVideoSupport.MaximumTargetGifPasses"/> passes are written.
/// Upstream reports "nothing left to shrink" and "out of passes" as one targetTooSmall failure; here the first is
/// <see cref="MediaTargetStatus.TargetTooSmall"/> and the second <see cref="MediaTargetStatus.GaveUp"/>.
/// </summary>
public sealed class MediaTargetGifPlan
{
    private readonly long _targetBytes;
    private readonly double _duration;
    private readonly double _sourceWidth;
    private MediaGifSizePlan _current;
    private bool _awaitingReport;

    /// <param name="targetBytes">The size to stay under.</param>
    /// <param name="duration">The trimmed length in seconds.</param>
    /// <param name="sourceWidth">The picture width the viewer sees (see <see cref="MediaVideoSupport.DisplaySize"/>); 0 when unknown.</param>
    public MediaTargetGifPlan(long targetBytes, double duration, double sourceWidth)
    {
        _targetBytes = targetBytes;
        _duration = duration;
        _sourceWidth = sourceWidth;
    }

    /// <summary>The passes whose size has been reported so far.</summary>
    public int PassesReported { get; private set; }

    /// <summary>True once a terminal step was returned.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>
    /// The first pass, or <see cref="MediaTargetStatus.TooLong"/> when even the lowest rate would need more than 300 frames.
    /// </summary>
    public MediaTargetStep<MediaGifSizePlan> Start()
    {
        if (_awaitingReport || PassesReported > 0 || IsFinished) throw new InvalidOperationException("The plan has already started.");
        var first = new MediaGifSizePlan(MediaVideoSupport.TargetGifStartWidth(_sourceWidth), MediaVideoSupport.TargetGifStartFps(_duration));
        return Offer(first);
    }

    /// <summary>
    /// Reports the size of the GIF the last pass wrote: at or under the target is <see cref="MediaTargetStatus.Done"/>; a bigger one
    /// gets a smaller plan while passes remain and there is something left to shrink.
    /// </summary>
    public MediaTargetStep<MediaGifSizePlan> Report(long measuredBytes)
    {
        if (!_awaitingReport) throw new InvalidOperationException("There is no pass waiting for a size.");
        _awaitingReport = false;
        PassesReported++;
        if (measuredBytes <= _targetBytes) return Finish(new(MediaTargetStatus.Done, null, measuredBytes));
        if (PassesReported >= MediaVideoSupport.MaximumTargetGifPasses) return Finish(new(MediaTargetStatus.GaveUp, null, measuredBytes));
        if (MediaVideoSupport.GifSizePlan(_current.Width, _current.Fps, measuredBytes, _targetBytes) is not { } next)
            return Finish(new(MediaTargetStatus.TargetTooSmall, null, measuredBytes));
        return Offer(next);
    }

    /// <summary>
    /// Runs the whole loop: <paramref name="writePass"/> writes one GIF for a plan and returns the size of the file. The result is
    /// the terminal step.
    /// </summary>
    public static MediaTargetStep<MediaGifSizePlan> Run(long targetBytes, double duration, double sourceWidth,
        Func<MediaGifSizePlan, long> writePass)
    {
        var plan = new MediaTargetGifPlan(targetBytes, duration, sourceWidth);
        var step = plan.Start();
        while (step.Status == MediaTargetStatus.Encode) step = plan.Report(writePass(step.Plan!.Value));
        return step;
    }

    private MediaTargetStep<MediaGifSizePlan> Offer(MediaGifSizePlan plan)
    {
        if (MediaVideoSupport.SafeGifFrameCount(_duration, plan.Fps) is null) return Finish(new(MediaTargetStatus.TooLong, null, 0));
        _current = plan;
        _awaitingReport = true;
        return new(MediaTargetStatus.Encode, plan, 0);
    }

    private MediaTargetStep<MediaGifSizePlan> Finish(MediaTargetStep<MediaGifSizePlan> step)
    {
        IsFinished = true;
        return step;
    }
}
