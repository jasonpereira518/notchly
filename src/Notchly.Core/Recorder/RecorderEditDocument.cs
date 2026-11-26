// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Recorder/RecorderEditDocument.swift: everything the editor can change about a
// recording as one value (RecorderEditDocument), the export-speed clock (RecorderExportTiming) and the saved looks
// (RecorderEditPreset). The JSON keeps upstream's camelCase property names so a document reads the same on both platforms.
// Decoding is tolerant: a missing or mistyped field takes the value a new recording would get and an unreadable list entry is
// skipped, where upstream's Codable would reject the whole file. Skipped: nothing; restoringAutomaticZooms takes the generator
// from the caller because click clustering belongs to the motion slice.
using System.Text.Json;
using System.Text.Json.Nodes;
using Notchly.Core.Capture;

namespace Notchly.Core.Recorder;

/// <summary>The three looks the person can land on with one click. Nothing is stored about which one is active: a look is a set of values.</summary>
public enum RecorderLook { Raw, Clean, Studio }

/// <summary>
/// A bounded conversion between the edited timeline and the exported clock. The source clock here is after cuts, not the original
/// recording's clock. The speed is clamped to 0.25...4 and an unusable one is 1.
/// </summary>
public readonly struct RecorderExportTiming
{
    public const double MinimumSpeed = 0.25, MaximumSpeed = 4.0;

    public static readonly IReadOnlyList<double> Presets = [0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4];

    public RecorderExportTiming(double speed)
    {
        Speed = double.IsFinite(speed) && speed > 0 ? Math.Min(MaximumSpeed, Math.Max(MinimumSpeed, speed)) : 1;
    }

    public double Speed { get; }

    /// <summary>The exported clock for a stretch of edited time.</summary>
    public double OutputTime(double sourceSeconds) => sourceSeconds / Speed;

    /// <summary>The inverse: edited time for a moment of the exported clock.</summary>
    public double SourceTime(double outputSeconds) => outputSeconds * Speed;
}

/// <summary>Everything the editor can change about a recording, as one value. A value type on purpose: undo keeps a stack of these.</summary>
public sealed record RecorderEditDocument : IEquatable<RecorderEditDocument>
{
    public const double DefaultGifScale = 75;

    /// <summary>Kept part of the recording, in seconds. An end of zero means "to the end".</summary>
    public double TrimStart { get; init; }
    public double TrimEnd { get; init; }
    public string Quality { get; init; } = RecorderQuality.Balanced.Raw();
    /// <summary>Export only: editing, cuts and overlays stay on their original clock.</summary>
    public double ExportSpeed { get; init; } = 1;
    public bool KeepsSystemAudio { get; init; } = true;
    public string ExportFormat { get; init; } = RecorderExportFormat.Video.Raw();
    public int GifScalePercent { get; init; } = 75;
    public string GifSize { get; init; } = RecorderGifSize.Medium.Raw();
    public int GifFrameRate { get; init; } = 12;
    /// <summary>The background behind the recording, as the same JSON the screenshot tool writes (a <see cref="BackdropStyle"/>).</summary>
    public string Backdrop { get; init; } = "";
    public string Aspect { get; init; } = RecorderAspect.Original.Raw();
    public bool ShowsPointer { get; init; } = true;
    public string PointerSmoothing { get; init; } = Recorder.PointerSmoothing.Smooth.Raw();
    public double PointerSize { get; init; } = 1;
    public bool ShowsClickRing { get; init; } = true;
    public bool ZoomEnabled { get; init; } = true;
    public double ZoomAmount { get; init; } = RecorderSupport.DefaultZoomAmount;
    /// <summary>Whether automatic click zooms stay on the clicked field while typing.</summary>
    public bool ZoomsOnTyping { get; init; }
    /// <summary>Stretches thrown away from the middle, in the recording's own time.</summary>
    public IReadOnlyList<RecorderTimeline.Cut> Cuts { get; init; } = [];
    /// <summary>The lean-ins. Filled once from the clicks when a recording is first opened, and owned by the person from then on.</summary>
    public IReadOnlyList<RecorderTimeline.ZoomSegment> ZoomSegments { get; init; } = [];
    /// <summary>Set the moment the first set is generated, so reopening never regenerates over hand edits (including deleting every zoom).</summary>
    public bool ZoomsGenerated { get; init; }
    public IReadOnlyList<RecorderTextOverlay> Texts { get; init; } = [];
    public IReadOnlyList<RecorderImageOverlay> Images { get; init; } = [];
    public IReadOnlyList<RecorderBlurRegion> Blurs { get; init; } = [];
    public bool KeepsMicrophone { get; init; } = true;
    public double SystemAudioGain { get; init; } = 1;
    public double MicrophoneGain { get; init; } = 1;

    // ---- Equality (the lists compare by content) ------------------------------------------------

    public bool Equals(RecorderEditDocument? other) =>
        other is not null
        && TrimStart.Equals(other.TrimStart) && TrimEnd.Equals(other.TrimEnd) && Quality == other.Quality
        && ExportSpeed.Equals(other.ExportSpeed) && KeepsSystemAudio == other.KeepsSystemAudio
        && ExportFormat == other.ExportFormat && GifScalePercent == other.GifScalePercent && GifSize == other.GifSize
        && GifFrameRate == other.GifFrameRate && Backdrop == other.Backdrop && Aspect == other.Aspect
        && ShowsPointer == other.ShowsPointer && PointerSmoothing == other.PointerSmoothing && PointerSize.Equals(other.PointerSize)
        && ShowsClickRing == other.ShowsClickRing && ZoomEnabled == other.ZoomEnabled && ZoomAmount.Equals(other.ZoomAmount)
        && ZoomsOnTyping == other.ZoomsOnTyping && ZoomsGenerated == other.ZoomsGenerated
        && Cuts.SequenceEqual(other.Cuts) && ZoomSegments.SequenceEqual(other.ZoomSegments)
        && Texts.SequenceEqual(other.Texts) && Images.SequenceEqual(other.Images) && Blurs.SequenceEqual(other.Blurs)
        && KeepsMicrophone == other.KeepsMicrophone && SystemAudioGain.Equals(other.SystemAudioGain)
        && MicrophoneGain.Equals(other.MicrophoneGain);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(TrimStart); hash.Add(TrimEnd); hash.Add(Quality); hash.Add(ExportSpeed); hash.Add(ExportFormat);
        hash.Add(Backdrop); hash.Add(Aspect); hash.Add(PointerSmoothing); hash.Add(ZoomAmount);
        hash.Add(Cuts.Count); hash.Add(ZoomSegments.Count); hash.Add(Texts.Count); hash.Add(Images.Count); hash.Add(Blurs.Count);
        return hash.ToHashCode();
    }

    // ---- Timeline ---------------------------------------------------------------------------------

    /// <summary>The kept part of a recording of <paramref name="duration"/> seconds.</summary>
    public RecorderTrim Trim(double duration) => RecorderSupport.SanitizedTrim(TrimStart, TrimEnd, duration);

    public IReadOnlyList<RecorderRange> KeptRanges(double duration) =>
        RecorderTimeline.KeptRanges(Trim(duration), RecorderTimeline.Normalized(Cuts, duration));

    /// <summary>The edited video's length: the trim minus the cuts, before export speed.</summary>
    public double OutputDuration(double duration) =>
        RecorderTimeline.OutputDuration(Trim(duration), RecorderTimeline.Normalized(Cuts, duration));

    public RecorderExportTiming ExportTiming => new(ExportSpeed);

    /// <summary>
    /// The exported video's length. Separate from the editor's duration so seeking and undo retain their source-time meaning;
    /// speed is applied after trimming and cutting.
    /// </summary>
    public double ExportDuration(double duration) => ExportTiming.OutputTime(OutputDuration(duration));

    /// <summary>The zooms as they will actually be applied: normalized, and empty when the person switched the whole effect off.</summary>
    public IReadOnlyList<RecorderTimeline.ZoomSegment> ActiveZoomSegments(double duration) =>
        ZoomEnabled ? RecorderTimeline.Normalized(ZoomSegments, duration) : [];

    /// <summary>
    /// Turning automatic zoom back on is an explicit request to recover the click based zooms when the timeline was emptied by
    /// mistake. <paramref name="generate"/> builds them from the clicks (it is handed the sanitised zoom amount); a document that
    /// has zooms, or has zoom switched off, is returned as it is.
    /// </summary>
    public RecorderEditDocument RestoringAutomaticZooms(Func<double, IReadOnlyList<RecorderTimeline.ZoomSegment>> generate)
    {
        if (!ZoomEnabled || ZoomSegments.Count > 0) return this;
        var generated = generate(RecorderSupport.SanitizedZoomAmount(ZoomAmount));
        return generated.Count == 0 ? this : this with { ZoomSegments = generated, ZoomsGenerated = true };
    }

    // ---- Resolved values -------------------------------------------------------------------------

    public BackdropStyle ResolvedBackdrop => BackdropStyle.Decoded(Backdrop);
    public RecorderAspect ResolvedAspect => RecorderSupport.SanitizedAspect(Aspect);
    public PointerSmoothing ResolvedSmoothing => PointerSmoothings.Parse(PointerSmoothing);
    public RecorderQuality ResolvedQuality => RecorderSupport.SanitizedQuality(Quality);
    public RecorderExportFormat ResolvedExportFormat => RecorderExportFormats.Parse(ExportFormat) ?? RecorderExportFormat.Video;
    public int ResolvedGifScalePercent => Math.Min(100, Math.Max(1, GifScalePercent));
    public RecorderGifSize ResolvedGifSize => RecorderSupport.SanitizedGifSize(GifSize);
    public int ResolvedGifFrameRate => RecorderSupport.SanitizedGifFrameRate(GifFrameRate);

    /// <summary>The scale an export of this format applies: the quality preset for video, the percentage for a GIF.</summary>
    public double OutputScale(RecorderExportFormat format) =>
        format == RecorderExportFormat.Video ? ResolvedQuality.OutputScale() : ResolvedGifScalePercent / 100.0;

    // ---- Looks -----------------------------------------------------------------------------------

    /// <summary>The recording with one of the three looks applied; nothing else (trim, cuts, audio, export speed) changes.</summary>
    public RecorderEditDocument Applying(RecorderLook look) => look switch
    {
        // The recording exactly as it happened. The pointer is still drawn, because the capture itself never contains one, but
        // nothing is smoothed and nothing is added.
        RecorderLook.Raw => this with
        {
            Backdrop = "", Aspect = RecorderAspect.Original.Raw(), ShowsPointer = true,
            PointerSmoothing = Recorder.PointerSmoothing.Off.Raw(), ShowsClickRing = false, ZoomEnabled = false,
        },
        RecorderLook.Clean => this with
        {
            Backdrop = "", Aspect = RecorderAspect.Original.Raw(), ShowsPointer = true,
            PointerSmoothing = Recorder.PointerSmoothing.Smooth.Raw(), ShowsClickRing = true, ZoomEnabled = true,
        },
        _ => this with
        {
            Backdrop = new BackdropStyle
            {
                Kind = BackdropKind.Preset, PresetId = BackdropIds.Raw(BackdropId.Graphite), Padding = 0.45, CornerRadius = 0.35,
            }.Encoded(),
            ShowsPointer = true, PointerSmoothing = Recorder.PointerSmoothing.Smooth.Raw(), ShowsClickRing = true, ZoomEnabled = true,
        },
    };

    /// <summary>Whether the look's values are what this document has now.</summary>
    public bool Matches(RecorderLook look)
    {
        var expected = Applying(look);
        return Backdrop == expected.Backdrop && Aspect == expected.Aspect && ShowsPointer == expected.ShowsPointer
            && PointerSmoothing == expected.PointerSmoothing && ShowsClickRing == expected.ShowsClickRing
            && ZoomEnabled == expected.ZoomEnabled;
    }

    // ---- What changed ----------------------------------------------------------------------------

    /// <summary>Whether two documents would draw a different picture. Trim and audio do not, so dragging a handle never rebuilds the preview pipeline.</summary>
    public bool AffectsPicture(RecorderEditDocument other) =>
        Backdrop != other.Backdrop || Aspect != other.Aspect || ShowsPointer != other.ShowsPointer
        || PointerSmoothing != other.PointerSmoothing || !PointerSize.Equals(other.PointerSize)
        || ShowsClickRing != other.ShowsClickRing || ZoomEnabled != other.ZoomEnabled || !ZoomAmount.Equals(other.ZoomAmount)
        || !ZoomSegments.SequenceEqual(other.ZoomSegments) || !Cuts.SequenceEqual(other.Cuts)
        || !Texts.SequenceEqual(other.Texts) || !Images.SequenceEqual(other.Images) || !Blurs.SequenceEqual(other.Blurs);

    /// <summary>Whether the finished video would run differently (cuts or trim); export speed deliberately does not change preview timing.</summary>
    public bool AffectsTiming(RecorderEditDocument other) =>
        !Cuts.SequenceEqual(other.Cuts) || !TrimStart.Equals(other.TrimStart) || !TrimEnd.Equals(other.TrimEnd);

    public bool AffectsAudio(RecorderEditDocument other) =>
        KeepsSystemAudio != other.KeepsSystemAudio || KeepsMicrophone != other.KeepsMicrophone
        || !SystemAudioGain.Equals(other.SystemAudioGain) || !MicrophoneGain.Equals(other.MicrophoneGain);

    /// <summary>True once the person has actually changed something worth warning about before the window closes.</summary>
    public bool IsEdited(double duration)
    {
        var trim = Trim(duration);
        return trim.Start > 0.01 || trim.End < duration - 0.01 || !KeepsSystemAudio || !KeepsMicrophone
            || SystemAudioGain != 1 || MicrophoneGain != 1 || Cuts.Count > 0 || ZoomSegments.Count > 0 || Texts.Count > 0
            || Blurs.Count > 0 || Images.Count > 0 || ExportTiming.Speed != 1;
    }

    /// <summary>A damaged or hand-edited document can never wedge the editor: every field falls back to something usable.</summary>
    public RecorderEditDocument Sanitized(double duration)
    {
        var trim = Trim(duration);
        var backdrop = ResolvedBackdrop;
        return this with
        {
            TrimStart = trim.Start,
            TrimEnd = trim.End,
            Quality = ResolvedQuality.Raw(),
            ExportSpeed = ExportTiming.Speed,
            ExportFormat = ResolvedExportFormat.Raw(),
            GifScalePercent = ResolvedGifScalePercent,
            GifSize = ResolvedGifSize.Raw(),
            GifFrameRate = ResolvedGifFrameRate,
            Aspect = ResolvedAspect.Raw(),
            PointerSmoothing = ResolvedSmoothing.Raw(),
            PointerSize = RecorderSupport.SanitizedPointerSize(PointerSize),
            ZoomAmount = RecorderSupport.SanitizedZoomAmount(ZoomAmount),
            SystemAudioGain = RecorderSupport.SanitizedAudioGain(SystemAudioGain),
            MicrophoneGain = RecorderSupport.SanitizedAudioGain(MicrophoneGain),
            Backdrop = backdrop.Kind == BackdropKind.None ? "" : backdrop.Encoded(),
            Cuts = RecorderTimeline.Normalized(Cuts, duration),
            ZoomSegments = RecorderTimeline.Normalized(ZoomSegments, duration),
            Texts = RecorderTextOverlay.Normalized(Texts, duration),
            Images = RecorderImageOverlay.Normalized(Images, duration),
            Blurs = RecorderBlurRegion.Normalized(Blurs, duration),
        };
    }

    // ---- JSON ------------------------------------------------------------------------------------

    /// <summary>The edit.json text; null when a value cannot be written (a NaN that was never sanitised).</summary>
    public string? Encoded()
    {
        try
        {
            var node = new JsonObject
            {
                ["trimStart"] = TrimStart, ["trimEnd"] = TrimEnd, ["quality"] = Quality, ["exportSpeed"] = ExportSpeed,
                ["keepsSystemAudio"] = KeepsSystemAudio, ["exportFormat"] = ExportFormat, ["gifScalePercent"] = GifScalePercent,
                ["gifSize"] = GifSize, ["gifFrameRate"] = GifFrameRate, ["backdrop"] = Backdrop, ["aspect"] = Aspect,
                ["showsPointer"] = ShowsPointer, ["pointerSmoothing"] = PointerSmoothing, ["pointerSize"] = PointerSize,
                ["showsClickRing"] = ShowsClickRing, ["zoomEnabled"] = ZoomEnabled, ["zoomAmount"] = ZoomAmount,
                ["zoomsOnTyping"] = ZoomsOnTyping,
                ["cuts"] = new JsonArray(Cuts.Select(RecorderEditJson.Write).ToArray()),
                ["zoomSegments"] = new JsonArray(ZoomSegments.Select(RecorderEditJson.Write).ToArray()),
                ["zoomsGenerated"] = ZoomsGenerated,
                ["texts"] = new JsonArray(Texts.Select(RecorderEditJson.Write).ToArray()),
                ["images"] = new JsonArray(Images.Select(RecorderEditJson.Write).ToArray()),
                ["blurs"] = new JsonArray(Blurs.Select(RecorderEditJson.Write).ToArray()),
                ["keepsMicrophone"] = KeepsMicrophone, ["systemAudioGain"] = SystemAudioGain, ["microphoneGain"] = MicrophoneGain,
            };
            return node.ToJsonString();
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>A document read from its edit.json text. Unreadable text opens the recording untouched (the defaults).</summary>
    public static RecorderEditDocument Decoded(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new RecorderEditDocument();
        try
        {
            return JsonNode.Parse(json) is JsonObject root ? FromNode(root) : new RecorderEditDocument();
        }
        catch (JsonException) { return new RecorderEditDocument(); }
    }

    /// <summary>The same from the file's UTF-8 bytes.</summary>
    public static RecorderEditDocument DecodedBytes(byte[]? utf8)
    {
        if (utf8 is null || utf8.Length == 0) return new RecorderEditDocument();
        try { return Decoded(new System.Text.UTF8Encoding(false, true).GetString(utf8)); }
        catch (ArgumentException) { return new RecorderEditDocument(); }
    }

    private static RecorderEditDocument FromNode(JsonObject o)
    {
        var d = new RecorderEditDocument();
        return d with
        {
            TrimStart = RecorderEditJson.Number(o, "trimStart", d.TrimStart),
            TrimEnd = RecorderEditJson.Number(o, "trimEnd", d.TrimEnd),
            Quality = RecorderEditJson.Text(o, "quality", d.Quality),
            ExportSpeed = RecorderEditJson.Number(o, "exportSpeed", d.ExportSpeed),
            KeepsSystemAudio = RecorderEditJson.Flag(o, "keepsSystemAudio", d.KeepsSystemAudio),
            ExportFormat = RecorderEditJson.Text(o, "exportFormat", d.ExportFormat),
            GifScalePercent = RecorderEditJson.Integer(o, "gifScalePercent", d.GifScalePercent),
            GifSize = RecorderEditJson.Text(o, "gifSize", d.GifSize),
            GifFrameRate = RecorderEditJson.Integer(o, "gifFrameRate", d.GifFrameRate),
            Backdrop = RecorderEditJson.Text(o, "backdrop", d.Backdrop),
            Aspect = RecorderEditJson.Text(o, "aspect", d.Aspect),
            ShowsPointer = RecorderEditJson.Flag(o, "showsPointer", d.ShowsPointer),
            PointerSmoothing = RecorderEditJson.Text(o, "pointerSmoothing", d.PointerSmoothing),
            PointerSize = RecorderEditJson.Number(o, "pointerSize", d.PointerSize),
            ShowsClickRing = RecorderEditJson.Flag(o, "showsClickRing", d.ShowsClickRing),
            ZoomEnabled = RecorderEditJson.Flag(o, "zoomEnabled", d.ZoomEnabled),
            ZoomAmount = RecorderEditJson.Number(o, "zoomAmount", d.ZoomAmount),
            ZoomsOnTyping = RecorderEditJson.Flag(o, "zoomsOnTyping", d.ZoomsOnTyping),
            Cuts = RecorderEditJson.StructList(o, "cuts", RecorderEditJson.ReadCut),
            ZoomSegments = RecorderEditJson.List(o, "zoomSegments", RecorderEditJson.ReadZoom),
            ZoomsGenerated = RecorderEditJson.Flag(o, "zoomsGenerated", d.ZoomsGenerated),
            Texts = RecorderEditJson.List(o, "texts", RecorderEditJson.ReadText),
            Images = RecorderEditJson.List(o, "images", RecorderEditJson.ReadImage),
            Blurs = RecorderEditJson.List(o, "blurs", RecorderEditJson.ReadBlur),
            KeepsMicrophone = RecorderEditJson.Flag(o, "keepsMicrophone", d.KeepsMicrophone),
            SystemAudioGain = RecorderEditJson.Number(o, "systemAudioGain", d.SystemAudioGain),
            MicrophoneGain = RecorderEditJson.Number(o, "microphoneGain", d.MicrophoneGain),
        };
    }
}

/// <summary>
/// A named visual starting point, including reusable pictures. Cuts, captions and sound stay with the recording. The picture list is
/// null for presets saved before pictures existed, which leave the recording's own pictures alone.
/// </summary>
public sealed record RecorderEditPreset : IEquatable<RecorderEditPreset>
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Backdrop { get; init; } = "";
    public string Aspect { get; init; } = RecorderAspect.Original.Raw();
    public bool ShowsPointer { get; init; } = true;
    public string PointerSmoothing { get; init; } = Recorder.PointerSmoothing.Smooth.Raw();
    public double PointerSize { get; init; } = 1;
    public bool ShowsClickRing { get; init; } = true;
    public bool ZoomEnabled { get; init; } = true;
    public double ZoomAmount { get; init; } = RecorderSupport.DefaultZoomAmount;
    public IReadOnlyList<RecorderImageOverlay>? Images { get; init; }

    /// <summary>A preset capturing the look half of <paramref name="document"/>.</summary>
    public static RecorderEditPreset From(string name, RecorderEditDocument document, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Name = name,
        Backdrop = document.Backdrop,
        Aspect = document.Aspect,
        ShowsPointer = document.ShowsPointer,
        PointerSmoothing = document.PointerSmoothing,
        PointerSize = document.PointerSize,
        ShowsClickRing = document.ShowsClickRing,
        ZoomEnabled = document.ZoomEnabled,
        ZoomAmount = document.ZoomAmount,
        Images = document.Images,
    };

    /// <summary>The document with this look; its own timeline edits (cuts, captions, sound, export speed) stay.</summary>
    public RecorderEditDocument ApplyingTo(RecorderEditDocument document) => document with
    {
        Backdrop = Backdrop, Aspect = Aspect, ShowsPointer = ShowsPointer, PointerSmoothing = PointerSmoothing,
        PointerSize = PointerSize, ShowsClickRing = ShowsClickRing, ZoomEnabled = ZoomEnabled, ZoomAmount = ZoomAmount,
        Images = Images ?? document.Images,
    };

    public bool Equals(RecorderEditPreset? other) =>
        other is not null && Id == other.Id && Name == other.Name && Backdrop == other.Backdrop && Aspect == other.Aspect
        && ShowsPointer == other.ShowsPointer && PointerSmoothing == other.PointerSmoothing && PointerSize.Equals(other.PointerSize)
        && ShowsClickRing == other.ShowsClickRing && ZoomEnabled == other.ZoomEnabled && ZoomAmount.Equals(other.ZoomAmount)
        && (Images is null ? other.Images is null : other.Images is not null && Images.SequenceEqual(other.Images));

    public override int GetHashCode() => HashCode.Combine(Id, Name, Backdrop, Aspect, ZoomAmount);

    /// <summary>The saved presets from the setting's JSON text; null when the text is not a list of presets (so a caller can keep what it has).</summary>
    public static IReadOnlyList<RecorderEditPreset>? DecodeList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            if (JsonNode.Parse(json) is not JsonArray rows) return null;
            var presets = new List<RecorderEditPreset>();
            foreach (var row in rows)
            {
                if (row is not JsonObject o || RecorderEditJson.ReadPreset(o) is not { } preset) return null;
                presets.Add(preset);
            }
            return presets;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The JSON text the setting stores ("[]" when nothing can be written).</summary>
    public static string EncodeList(IEnumerable<RecorderEditPreset> presets)
    {
        try { return new JsonArray(presets.Select(RecorderEditJson.Write).ToArray()).ToJsonString(); }
        catch (ArgumentException) { return "[]"; }
    }
}

/// <summary>The JSON shapes of the edit document's parts, with upstream's property names (UUIDs upper case like Swift writes them).</summary>
internal static class RecorderEditJson
{
    private static string IdText(Guid id) => id.ToString("D").ToUpperInvariant();

    // ---- Writing ----------------------------------------------------------------------------------

    public static JsonNode? Write(RecorderTimeline.Cut cut) => new JsonObject { ["start"] = cut.Start, ["end"] = cut.End };

    public static JsonNode? Write(RecorderTimeline.ZoomSegment zoom)
    {
        var node = new JsonObject { ["id"] = IdText(zoom.Id), ["start"] = zoom.Start, ["end"] = zoom.End, ["amount"] = zoom.Amount };
        if (zoom.FocusX is { } x) node["focusX"] = x;
        if (zoom.FocusY is { } y) node["focusY"] = y;
        return node;
    }

    public static JsonNode? Write(RecorderTextOverlay text) => new JsonObject
    {
        ["id"] = IdText(text.Id), ["text"] = text.Text, ["start"] = text.Start, ["end"] = text.End,
        ["anchor"] = text.Anchor.Raw(), ["size"] = text.Size, ["palette"] = text.Palette.Raw(),
    };

    public static JsonNode? Write(RecorderImageOverlay image) => new JsonObject
    {
        ["id"] = IdText(image.Id), ["path"] = image.Path, ["start"] = image.Start, ["end"] = image.End,
        ["anchor"] = image.Anchor.Raw(), ["size"] = image.Size, ["opacity"] = image.Opacity,
    };

    public static JsonNode? Write(RecorderBlurRegion blur) => new JsonObject
    {
        ["id"] = IdText(blur.Id), ["start"] = blur.Start, ["end"] = blur.End, ["x"] = blur.X, ["y"] = blur.Y,
        ["width"] = blur.Width, ["height"] = blur.Height, ["strength"] = blur.Strength,
    };

    public static JsonNode? Write(RecorderEditPreset preset)
    {
        var node = new JsonObject
        {
            ["id"] = IdText(preset.Id), ["name"] = preset.Name, ["backdrop"] = preset.Backdrop, ["aspect"] = preset.Aspect,
            ["showsPointer"] = preset.ShowsPointer, ["pointerSmoothing"] = preset.PointerSmoothing,
            ["pointerSize"] = preset.PointerSize, ["showsClickRing"] = preset.ShowsClickRing,
            ["zoomEnabled"] = preset.ZoomEnabled, ["zoomAmount"] = preset.ZoomAmount,
        };
        if (preset.Images is { } images) node["images"] = new JsonArray(images.Select(Write).ToArray());
        return node;
    }

    // ---- Reading ----------------------------------------------------------------------------------

    public static double Number(JsonObject o, string key, double fallback) =>
        o[key] is JsonValue v && v.TryGetValue<double>(out var n) && double.IsFinite(n) ? n : fallback;

    public static int Integer(JsonObject o, string key, int fallback) =>
        o[key] is JsonValue v && v.TryGetValue<double>(out var n) && double.IsFinite(n) && n == Math.Floor(n)
        && n >= int.MinValue && n <= int.MaxValue ? (int)n : fallback;

    public static bool Flag(JsonObject o, string key, bool fallback) =>
        o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    public static string Text(JsonObject o, string key, string fallback) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;

    private static double? OptionalNumber(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<double>(out var n) && double.IsFinite(n) ? n : null;

    private static Guid Id(JsonObject o) =>
        o["id"] is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var id) ? id : Guid.NewGuid();

    /// <summary>A list of parts; an entry that cannot be read is skipped, a missing or mistyped list is empty.</summary>
    public static IReadOnlyList<T> List<T>(JsonObject o, string key, Func<JsonObject, T?> read) where T : class
    {
        if (o[key] is not JsonArray rows) return [];
        return rows.Select(row => row is JsonObject obj ? read(obj) : null).OfType<T>().ToList();
    }

    /// <summary>The same for value-type parts.</summary>
    public static IReadOnlyList<T> StructList<T>(JsonObject o, string key, Func<JsonObject, T?> read) where T : struct
    {
        if (o[key] is not JsonArray rows) return [];
        return rows.Select(row => row is JsonObject obj ? read(obj) : null).Where(item => item is not null).Select(item => item!.Value).ToList();
    }

    public static RecorderTimeline.Cut? ReadCut(JsonObject o) =>
        OptionalNumber(o, "start") is { } start && OptionalNumber(o, "end") is { } end ? new RecorderTimeline.Cut(start, end) : null;

    public static RecorderTimeline.ZoomSegment? ReadZoom(JsonObject o) =>
        OptionalNumber(o, "start") is { } start && OptionalNumber(o, "end") is { } end
            ? new RecorderTimeline.ZoomSegment(Id(o), start, end, Number(o, "amount", RecorderSupport.DefaultZoomAmount),
                OptionalNumber(o, "focusX"), OptionalNumber(o, "focusY"))
            : null;

    public static RecorderTextOverlay? ReadText(JsonObject o) =>
        OptionalNumber(o, "start") is { } start && OptionalNumber(o, "end") is { } end
            ? new RecorderTextOverlay(Text(o, "text", ""), start, end,
                RecorderAnchors.Parse(Text(o, "anchor", "")) ?? RecorderAnchor.Bottom,
                Number(o, "size", RecorderTextOverlay.DefaultSize),
                RecorderTextPalettes.Parse(Text(o, "palette", "")) ?? RecorderTextPalette.White, Id(o))
            : null;

    public static RecorderImageOverlay? ReadImage(JsonObject o) =>
        OptionalNumber(o, "start") is { } start && OptionalNumber(o, "end") is { } end
            ? new RecorderImageOverlay(Text(o, "path", ""), start, end,
                RecorderAnchors.Parse(Text(o, "anchor", "")) ?? RecorderAnchor.BottomTrailing,
                Number(o, "size", RecorderImageOverlay.DefaultSize), Number(o, "opacity", 1), Id(o))
            : null;

    public static RecorderBlurRegion? ReadBlur(JsonObject o) =>
        OptionalNumber(o, "start") is { } start && OptionalNumber(o, "end") is { } end
            && OptionalNumber(o, "x") is { } x && OptionalNumber(o, "y") is { } y
            && OptionalNumber(o, "width") is { } width && OptionalNumber(o, "height") is { } height
            // Blurs saved before the strength existed open at the strength they were drawn with.
            ? new RecorderBlurRegion(start, end, new Notch.RectD(x, y, width, height), Integer(o, "strength", BlurStrength.DefaultLevel), Id(o))
            : null;

    public static RecorderEditPreset? ReadPreset(JsonObject o)
    {
        if (!(o["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var idText) && Guid.TryParse(idText, out var id))) return null;
        if (!(o["name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var name))) return null;
        var d = RecorderEditPreset.From(name, new RecorderEditDocument(), id);
        return d with
        {
            Backdrop = Text(o, "backdrop", d.Backdrop),
            Aspect = Text(o, "aspect", d.Aspect),
            ShowsPointer = Flag(o, "showsPointer", d.ShowsPointer),
            PointerSmoothing = Text(o, "pointerSmoothing", d.PointerSmoothing),
            PointerSize = Number(o, "pointerSize", d.PointerSize),
            ShowsClickRing = Flag(o, "showsClickRing", d.ShowsClickRing),
            ZoomEnabled = Flag(o, "zoomEnabled", d.ZoomEnabled),
            ZoomAmount = Number(o, "zoomAmount", d.ZoomAmount),
            Images = o["images"] is JsonArray ? List(o, "images", ReadImage) : null,
        };
    }
}
