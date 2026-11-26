// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the video, GIF and text half of the types in upstream Sources/Vorssaint/Services/Media/MediaSupport.swift (MediaTool,
// MediaVideoCodec, MediaSizingMode, MediaTrimRange, MediaVideoSizePlan, MediaGIFSizePlan, MediaDurationLoading) and of the option
// structs in MediaService.swift (MediaVideoOptions, MediaGIFOptions, MediaTextOptions). The options gain Load/Save against the
// DefaultsKey.MediaVideo*/MediaGif*/MediaText* keys that upstream reads through @AppStorage in MediaWorkspaceView.swift; a path
// replaces upstream's URL in MediaDurationLoading. The image half (formats, resize, watermark) lives elsewhere in this folder.
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Settings;

namespace Notchly.Core.Media;

/// <summary>The four media tools. Raw values are what mediaLastTool stores.</summary>
public enum MediaTool { VideoCompressor, GifMaker, ImageCompressor, TextExtractor }

/// <summary>Raw values and parsing for <see cref="MediaTool"/>.</summary>
public static class MediaTools
{
    /// <summary>The stored text: "videoCompressor", "gifMaker", "imageCompressor" or "textExtractor".</summary>
    public static string Raw(this MediaTool tool) => EnumRaw.Of(tool);

    /// <summary>A stored tool name; anything unknown is the video compressor (upstream sanitizedTool).</summary>
    public static MediaTool Sanitized(string? raw) => EnumRaw.Parse<MediaTool>(raw) ?? MediaTool.VideoCompressor;

    /// <summary>The tools that read a video and so need its duration before a trim makes sense.</summary>
    public static bool UsesVideoDuration(this MediaTool tool) => tool is MediaTool.VideoCompressor or MediaTool.GifMaker;
}

/// <summary>The codec a video export asks for. Raw values are what mediaVideoCodec stores.</summary>
public enum MediaVideoCodec { H264, Hevc }

/// <summary>Raw values and parsing for <see cref="MediaVideoCodec"/>.</summary>
public static class MediaVideoCodecs
{
    /// <summary>"h264" or "hevc".</summary>
    public static string Raw(this MediaVideoCodec codec) => EnumRaw.Of(codec);

    /// <summary>A stored codec; anything unknown is H.264.</summary>
    public static MediaVideoCodec Sanitized(string? raw) => EnumRaw.Parse<MediaVideoCodec>(raw) ?? MediaVideoCodec.H264;
}

/// <summary>
/// How the video and GIF tools decide what to shrink. <see cref="Resolution"/> picks the output dimension and lets the file weigh
/// whatever it weighs; <see cref="TargetSize"/> picks the weight and derives everything else from it.
/// </summary>
public enum MediaSizingMode { Resolution, TargetSize }

/// <summary>Raw values and parsing for <see cref="MediaSizingMode"/>.</summary>
public static class MediaSizingModes
{
    /// <summary>"resolution" or "targetSize".</summary>
    public static string Raw(this MediaSizingMode mode) => EnumRaw.Of(mode);

    /// <summary>A stored mode; anything unknown is the historical resolution mode.</summary>
    public static MediaSizingMode Sanitized(string? raw) => EnumRaw.Parse<MediaSizingMode>(raw) ?? MediaSizingMode.Resolution;
}

/// <summary>A start and end in seconds within the source.</summary>
public readonly record struct MediaTrimRange(double Start, double End)
{
    /// <summary>The length of the range, never negative.</summary>
    public double Duration => Math.Max(0, End - Start);
}

/// <summary>What one video pass is asked to produce: the frame size and the two bit rates.</summary>
public readonly record struct MediaVideoSizePlan(SizeD Size, int VideoBitRate, int AudioBitRate);

/// <summary>What one GIF pass is asked to produce: the frame width and the frame rate.</summary>
public readonly record struct MediaGifSizePlan(int Width, double Fps);

/// <summary>The video compressor's settings (upstream MediaVideoOptions). <see cref="TargetBytes"/> only matters in target size mode.</summary>
public sealed record MediaVideoOptions(
    double Start,
    double End,
    double Quality,
    int MaxDimension,
    double Fps,
    bool KeepAudio,
    MediaVideoCodec Codec,
    MediaSizingMode Sizing = MediaSizingMode.Resolution,
    long TargetBytes = 0)
{
    /// <summary>
    /// Reads the saved settings, sanitised the way the tool uses them. The size target is stored in megabytes
    /// (<see cref="DefaultsKey.MediaVideoTargetMegabytes"/>) and becomes bytes here, 1000 based.
    /// </summary>
    public static MediaVideoOptions Load(SettingsStore store) => new(
        Start: FiniteOrZero(store.GetDouble(DefaultsKey.MediaVideoStart)),
        End: FiniteOrZero(store.GetDouble(DefaultsKey.MediaVideoEnd)),
        Quality: MediaVideoSupport.SanitizedQuality(store.GetDouble(DefaultsKey.MediaVideoQuality, 0.68)),
        MaxDimension: MediaVideoSupport.SanitizedPixelDimension(store.GetInt(DefaultsKey.MediaVideoMaxDimension, 1280), 1280),
        Fps: MediaVideoSupport.SanitizedFps(store.GetDouble(DefaultsKey.MediaVideoFps, 30), 30),
        KeepAudio: store.Get(DefaultsKey.MediaVideoKeepAudio, true),
        Codec: MediaVideoCodecs.Sanitized(store.GetString(DefaultsKey.MediaVideoCodec, "h264")),
        Sizing: MediaSizingModes.Sanitized(store.GetString(DefaultsKey.MediaVideoSizing, "resolution")),
        TargetBytes: MediaVideoSupport.TargetBytes(store.GetInt(DefaultsKey.MediaVideoTargetMegabytes, 20)));

    /// <summary>
    /// Writes the settings back. A zero <see cref="TargetBytes"/> (resolution mode never sets one) leaves the saved megabytes alone
    /// instead of overwriting them with the minimum.
    /// </summary>
    public void Save(SettingsStore store)
    {
        store.Set(DefaultsKey.MediaVideoStart, FiniteOrZero(Start));
        store.Set(DefaultsKey.MediaVideoEnd, FiniteOrZero(End));
        store.Set(DefaultsKey.MediaVideoQuality, MediaVideoSupport.SanitizedQuality(Quality));
        store.Set(DefaultsKey.MediaVideoMaxDimension, MediaVideoSupport.SanitizedPixelDimension(MaxDimension, 1280));
        store.Set(DefaultsKey.MediaVideoFps, MediaVideoSupport.SanitizedFps(Fps, 30));
        store.Set(DefaultsKey.MediaVideoKeepAudio, KeepAudio);
        store.Set(DefaultsKey.MediaVideoCodec, Codec.Raw());
        store.Set(DefaultsKey.MediaVideoSizing, Sizing.Raw());
        if (TargetBytes > 0) store.Set(DefaultsKey.MediaVideoTargetMegabytes, MediaVideoSupport.TargetMegabytes(TargetBytes));
    }

    internal static double FiniteOrZero(double value) => double.IsFinite(value) ? Math.Max(0, value) : 0;
}

/// <summary>The GIF maker's settings (upstream MediaGIFOptions).</summary>
public sealed record MediaGifOptions(
    double Start,
    double End,
    double Quality,
    int Width,
    double Fps,
    bool Loops,
    MediaSizingMode Sizing = MediaSizingMode.Resolution,
    long TargetBytes = 0)
{
    /// <summary>Reads the saved settings, with the width kept to the tool's 160...1600 range and the rate to 1...30.</summary>
    public static MediaGifOptions Load(SettingsStore store) => new(
        Start: MediaVideoOptions.FiniteOrZero(store.GetDouble(DefaultsKey.MediaGifStart)),
        End: MediaVideoOptions.FiniteOrZero(store.GetDouble(DefaultsKey.MediaGifEnd)),
        Quality: MediaVideoSupport.SanitizedQuality(store.GetDouble(DefaultsKey.MediaGifQuality, 0.74)),
        Width: MediaVideoSupport.SanitizedGifWidth(store.GetInt(DefaultsKey.MediaGifWidth, 720)),
        Fps: MediaVideoSupport.SanitizedFps(store.GetDouble(DefaultsKey.MediaGifFps, 12), 12, 30),
        Loops: store.Get(DefaultsKey.MediaGifLoops, true),
        Sizing: MediaSizingModes.Sanitized(store.GetString(DefaultsKey.MediaGifSizing, "resolution")),
        TargetBytes: MediaVideoSupport.TargetBytes(store.GetInt(DefaultsKey.MediaGifTargetMegabytes, 10)));

    /// <summary>Writes the settings back; a zero <see cref="TargetBytes"/> leaves the saved megabytes alone.</summary>
    public void Save(SettingsStore store)
    {
        store.Set(DefaultsKey.MediaGifStart, MediaVideoOptions.FiniteOrZero(Start));
        store.Set(DefaultsKey.MediaGifEnd, MediaVideoOptions.FiniteOrZero(End));
        store.Set(DefaultsKey.MediaGifQuality, MediaVideoSupport.SanitizedQuality(Quality));
        store.Set(DefaultsKey.MediaGifWidth, MediaVideoSupport.SanitizedGifWidth(Width));
        store.Set(DefaultsKey.MediaGifFps, MediaVideoSupport.SanitizedFps(Fps, 12, 30));
        store.Set(DefaultsKey.MediaGifLoops, Loops);
        store.Set(DefaultsKey.MediaGifSizing, Sizing.Raw());
        if (TargetBytes > 0) store.Set(DefaultsKey.MediaGifTargetMegabytes, MediaVideoSupport.TargetMegabytes(TargetBytes));
    }
}

/// <summary>
/// The text extractor's settings (upstream MediaTextOptions). The languages come from the app language, not from a stored key, so
/// <see cref="Load"/> takes them; equality compares them element by element.
/// </summary>
public sealed record MediaTextOptions(bool Accurate, bool LanguageCorrection, IReadOnlyList<string> RecognitionLanguages)
{
    /// <summary>Reads the two stored switches and pairs them with the given recognition languages.</summary>
    public static MediaTextOptions Load(SettingsStore store, IEnumerable<string> recognitionLanguages) => new(
        store.Get(DefaultsKey.MediaTextAccurate, true),
        store.Get(DefaultsKey.MediaTextLanguageCorrection, true),
        recognitionLanguages.ToArray());

    /// <summary>Writes the two switches back.</summary>
    public void Save(SettingsStore store)
    {
        store.Set(DefaultsKey.MediaTextAccurate, Accurate);
        store.Set(DefaultsKey.MediaTextLanguageCorrection, LanguageCorrection);
    }

    public bool Equals(MediaTextOptions? other) =>
        other is not null && Accurate == other.Accurate && LanguageCorrection == other.LanguageCorrection
        && RecognitionLanguages.SequenceEqual(other.RecognitionLanguages);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Accurate);
        hash.Add(LanguageCorrection);
        foreach (var language in RecognitionLanguages) hash.Add(language);
        return hash.ToHashCode();
    }
}

/// <summary>
/// A cancelled duration lookup stays resumable, while a successful one stays attached to its input and tool instead of resetting
/// a user's trim (upstream MediaDurationLoading).
/// </summary>
public sealed class MediaDurationLoading
{
    /// <summary>One lookup. Two requests for the same input are different requests, so a stale reply cannot pass for a new one.</summary>
    public sealed record Request(string Path, MediaTool Tool)
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private Request? _loaded;

    /// <summary>The lookup whose reply is still awaited, if any.</summary>
    public Request? Pending { get; private set; }

    /// <summary>Forgets both the pending and the loaded lookup.</summary>
    public void Reset()
    {
        _loaded = null;
        Pending = null;
    }

    /// <summary>Drops the pending lookup; the loaded one stays, so a finished input keeps its trim.</summary>
    public void Cancel() => Pending = null;

    /// <summary>
    /// Starts a lookup for a video tool, or returns null when there is nothing to look up: no input, a tool that does not read
    /// a duration (which also clears any pending lookup), or an input and tool whose duration was already loaded.
    /// </summary>
    public Request? Start(string? path, MediaTool tool)
    {
        if (path is null || !tool.UsesVideoDuration())
        {
            Reset();
            return null;
        }
        if (_loaded is { } loaded && loaded.Path == path && loaded.Tool == tool) return null;
        var request = new Request(path, tool);
        Pending = request;
        return request;
    }

    /// <summary>
    /// Accepts the reply of the pending lookup and returns the duration rounded to a tenth of a second, or null when the reply is
    /// stale, missing, not finite or not positive (the lookup then stays retryable).
    /// </summary>
    public double? Finish(Request request, double? duration)
    {
        if (!Equals(Pending, request)) return null;
        Pending = null;
        if (duration is not { } value || !double.IsFinite(value) || value <= 0) return null;
        var rounded = Math.Round(value * 10, MidpointRounding.AwayFromZero) / 10;
        if (!double.IsFinite(rounded) || rounded <= 0) return null;
        _loaded = request;
        return rounded;
    }
}
