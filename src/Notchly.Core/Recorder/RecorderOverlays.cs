// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the pure parts of upstream Sources/Vorssaint/Services/Recorder/RecorderTextOverlay.swift, RecorderImageOverlay.swift and
// RecorderBlurRegion.swift: the three kinds of block laid over a recording (a caption, a picture, a blur), their ranges, defaults,
// anchors and sanitising. Everything is keyed in the recording's own time. Deliberate change: placement and pixel rects are
// TOP-LEFT origin, y down (upstream hands Core Image's bottom-left space), so no renderer has to flip them.
using Notchly.Core.Capture;
using Notchly.Core.Notch;

namespace Notchly.Core.Recorder;

/// <summary>The nine places a caption or a picture can take: one grid to learn, and a corner mark stays in its corner whatever shape the video ends up.</summary>
public enum RecorderAnchor
{
    TopLeading, Top, TopTrailing,
    Leading, Center, Trailing,
    BottomLeading, Bottom, BottomTrailing,
}

public static class RecorderAnchors
{
    public static string Raw(this RecorderAnchor anchor) => EnumRaw.Of(anchor);

    /// <summary>Unknown text is null so the caller can pick its own default.</summary>
    public static RecorderAnchor? Parse(string? raw) => EnumRaw.Parse<RecorderAnchor>(raw);

    /// <summary>Where the content sits, 0...1 with a top-left origin, before the margin is taken off.</summary>
    public static PointD UnitPoint(this RecorderAnchor anchor) => anchor switch
    {
        RecorderAnchor.TopLeading => new(0, 0),
        RecorderAnchor.Top => new(0.5, 0),
        RecorderAnchor.TopTrailing => new(1, 0),
        RecorderAnchor.Leading => new(0, 0.5),
        RecorderAnchor.Center => new(0.5, 0.5),
        RecorderAnchor.Trailing => new(1, 0.5),
        RecorderAnchor.BottomLeading => new(0, 1),
        RecorderAnchor.Bottom => new(0.5, 1),
        _ => new(1, 1),
    };

    /// <summary>
    /// Where something of <paramref name="contentSize"/> sits on the canvas (its top-left corner, y down), with a margin of 5% of
    /// the short side off every edge it touches. Captions and pictures place the same way, so the nine places mean the same thing
    /// whatever is put in them.
    /// </summary>
    public static PointD Origin(this RecorderAnchor anchor, SizeD contentSize, SizeD canvas)
    {
        var margin = Math.Min(canvas.Width, canvas.Height) * 0.05;
        var point = anchor.UnitPoint();
        return new PointD(
            margin + (canvas.Width - contentSize.Width - margin * 2) * point.X,
            margin + (canvas.Height - contentSize.Height - margin * 2) * point.Y);
    }
}

/// <summary>A short list of colours that are all legible over a screen recording, which an arbitrary colour is not.</summary>
public enum RecorderTextPalette { White, Black, Accent, Yellow, Red, Green }

public static class RecorderTextPalettes
{
    public static string Raw(this RecorderTextPalette palette) => EnumRaw.Of(palette);

    public static RecorderTextPalette? Parse(string? raw) => EnumRaw.Parse<RecorderTextPalette>(raw);

    /// <summary>sRGB components in 0...1.</summary>
    public static (double Red, double Green, double Blue) Components(this RecorderTextPalette palette) => palette switch
    {
        RecorderTextPalette.White => (1, 1, 1),
        RecorderTextPalette.Black => (0.06, 0.06, 0.07),
        RecorderTextPalette.Accent => (0.04, 0.52, 1.00),
        RecorderTextPalette.Yellow => (1.00, 0.80, 0.00),
        RecorderTextPalette.Red => (0.96, 0.26, 0.21),
        _ => (0.20, 0.78, 0.35),
    };
}

/// <summary>
/// The easing a caption or a picture fades with. Upstream keeps this in RecorderMotion (the motion slice); this is the same
/// formula under a slice-A name so the overlays do not depend on that slice.
/// </summary>
public static class RecorderOverlayEasing
{
    public static double Smoothstep(double t)
    {
        var x = Math.Min(1, Math.Max(0, t));
        return x * x * (3 - 2 * x);
    }

    /// <summary>
    /// How solid something laid over the picture is at a moment, eased at both ends so it never appears or vanishes on a single
    /// frame. A block too short to hold the whole ramp gets a shorter one rather than none.
    /// </summary>
    public static double Opacity(double time, double start, double end, double fade)
    {
        var duration = end - start;
        if (!(duration > 0) || time < start || time > end) return 0;
        var ramp = Math.Min(fade, duration / 2);
        if (!(ramp > 0)) return 1;
        if (time < start + ramp) return Smoothstep((time - start) / ramp);
        if (time > end - ramp) return Smoothstep((end - time) / ramp);
        return 1;
    }

    /// <summary>A path is absolute when it names a drive, a UNC share or a root; relative paths never resolve against the app's working directory.</summary>
    public static bool IsAbsolutePath(string path)
    {
        if (path.Length == 0 || path.Contains('\0')) return false;
        if (path[0] is '/' or '\\') return true;
        return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
    }
}

/// <summary>A line of text that appears over the recording for a while.</summary>
public sealed record RecorderTextOverlay : IRecorderTimelineBlock
{
    public const double MinimumSize = 0.03, MaximumSize = 0.16, DefaultSize = 0.06;
    public const double DefaultLength = 3.0;
    public const double Fade = 0.25;
    public const int MaximumLength = 200;
    /// <summary>A caption shorter than this is too brief to read and is dropped.</summary>
    public const double MinimumDuration = 0.2;

    public RecorderTextOverlay(string text, double start, double end, RecorderAnchor anchor = RecorderAnchor.Bottom,
        double size = DefaultSize, RecorderTextPalette palette = RecorderTextPalette.White, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        Text = text;
        Start = start;
        End = end;
        Anchor = anchor;
        Size = size;
        Palette = palette;
    }

    public Guid Id { get; init; }
    public string Text { get; init; }
    /// <summary>In the recording's own time, like everything else on the timeline.</summary>
    public double Start { get; init; }
    public double End { get; init; }
    public RecorderAnchor Anchor { get; init; }
    /// <summary>Height of the type as a share of the picture's height.</summary>
    public double Size { get; init; }
    public RecorderTextPalette Palette { get; init; }

    public double Duration => Math.Max(0, End - Start);

    /// <summary>How solid the text is at a moment, eased at both ends so it never appears or vanishes on a single frame.</summary>
    public double OpacityAt(double time) => RecorderOverlayEasing.Opacity(time, Start, End, Fade);

    /// <summary>The caption repaired to fit a recording of <paramref name="recordingDuration"/> seconds, or null when it is not worth keeping.</summary>
    public RecorderTextOverlay? Sanitized(double recordingDuration)
    {
        if (!(recordingDuration > 0) || !double.IsFinite(Start) || !double.IsFinite(End)) return null;
        var copy = this with
        {
            Text = Text.Length > MaximumLength ? TruncateText(Text) : Text,
            Start = Math.Max(0, Math.Min(Start, recordingDuration)),
            End = Math.Max(0, Math.Min(End, recordingDuration)),
            Size = double.IsFinite(Size) ? Math.Min(MaximumSize, Math.Max(MinimumSize, Size)) : DefaultSize,
        };
        return copy.Duration >= MinimumDuration ? copy : null;
    }

    // Counts characters like Swift's String.prefix (grapheme clusters), so an emoji is never cut in half.
    private static string TruncateText(string text)
    {
        var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        var builder = new System.Text.StringBuilder();
        var count = 0;
        while (count < MaximumLength && enumerator.MoveNext())
        {
            builder.Append((string)enumerator.Current);
            count++;
        }
        return builder.ToString();
    }

    public static IReadOnlyList<RecorderTextOverlay> Normalized(IEnumerable<RecorderTextOverlay> overlays, double duration) =>
        overlays.Select(o => o.Sanitized(duration)).OfType<RecorderTextOverlay>().OrderBy(o => o.Start).ToList();
}

/// <summary>
/// A picture laid over the recording for a while: a logo, a badge, a mark of your own. It names a private copy beside the recording
/// instead of carrying pixels through undo, so moving or replacing the original cannot change the edit.
/// </summary>
public sealed record RecorderImageOverlay : IRecorderTimelineBlock
{
    public const double MinimumSize = 0.04, MaximumSize = 0.6, DefaultSize = 0.18;
    public const double MinimumOpacity = 0.05, MaximumOpacity = 1;
    public const double Fade = 0.25;
    public const double MinimumDuration = 0.2;

    public RecorderImageOverlay(string path, double start, double end, RecorderAnchor anchor = RecorderAnchor.BottomTrailing,
        double size = DefaultSize, double opacity = 1, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        Path = path;
        Start = start;
        End = end;
        Anchor = anchor;
        Size = size;
        Opacity = opacity;
    }

    public Guid Id { get; init; }
    /// <summary>The private copy's absolute path, kept exactly as picked (whitespace included).</summary>
    public string Path { get; init; }
    public double Start { get; init; }
    public double End { get; init; }
    public RecorderAnchor Anchor { get; init; }
    /// <summary>How wide the picture is drawn, as a share of the finished frame's width; its own proportions decide the height.</summary>
    public double Size { get; init; }
    /// <summary>How solid the picture is at its most solid, before the ends are eased.</summary>
    public double Opacity { get; init; }

    public double Duration => Math.Max(0, End - Start);

    /// <summary>How solid the picture is at a moment: what was chosen, eased at both ends.</summary>
    public double OpacityAt(double time) => Opacity * RecorderOverlayEasing.Opacity(time, Start, End, Fade);

    /// <summary>The picture repaired to fit the recording, or null when its path is not absolute or it is too brief to see.</summary>
    public RecorderImageOverlay? Sanitized(double recordingDuration)
    {
        if (!(recordingDuration > 0) || !double.IsFinite(Start) || !double.IsFinite(End)) return null;
        if (!RecorderOverlayEasing.IsAbsolutePath(Path)) return null;
        var copy = this with
        {
            Start = Math.Max(0, Math.Min(Start, recordingDuration)),
            End = Math.Max(0, Math.Min(End, recordingDuration)),
            Size = double.IsFinite(Size) ? Math.Min(MaximumSize, Math.Max(MinimumSize, Size)) : DefaultSize,
            Opacity = double.IsFinite(Opacity) ? Math.Min(MaximumOpacity, Math.Max(MinimumOpacity, Opacity)) : 1,
        };
        return copy.Duration >= MinimumDuration ? copy : null;
    }

    public static IReadOnlyList<RecorderImageOverlay> Normalized(IEnumerable<RecorderImageOverlay> overlays, double duration) =>
        overlays.Select(o => o.Sanitized(duration)).OfType<RecorderImageOverlay>().OrderBy(o => o.Start).ToList();

    /// <summary>The size the picture is drawn at, from its own proportions, never larger than the frame (less the margins) it sits on. Null for unusable geometry.</summary>
    public static SizeD? DrawnSize(SizeD source, double size, SizeD canvas)
    {
        if (!double.IsFinite(source.Width) || !double.IsFinite(source.Height) || !double.IsFinite(canvas.Width)
            || !double.IsFinite(canvas.Height) || !double.IsFinite(size)
            || !(source.Width > 0) || !(source.Height > 0) || !(canvas.Width > 0) || !(canvas.Height > 0) || !(size > 0))
            return null;
        var margin = Math.Min(canvas.Width, canvas.Height) * 0.05;
        double availableW = canvas.Width - 2 * margin, availableH = canvas.Height - 2 * margin;
        var width = canvas.Width * size;
        var height = width * source.Height / source.Width;
        var scale = Math.Min(1, Math.Min(availableW / width, availableH / height));
        width *= scale;
        height *= scale;
        var drawn = new SizeD(RectMath.Rounded(width), RectMath.Rounded(height));
        return drawn.Width >= 1 && drawn.Height >= 1 ? drawn : null;
    }
}

/// <summary>
/// A part of the picture kept unreadable for a while: a name, an address, a number that should not travel with the video. The area
/// lives in the recorded picture's own 0...1 space (top-left origin), like a zoom's focus, so it stays on the same pixels whatever
/// shape, quality or zoom the finished video ends up with. Unlike a caption it never fades: a blur that eases in shows what it hides.
/// </summary>
public sealed record RecorderBlurRegion : IRecorderTimelineBlock
{
    /// <summary>Where a new blur lands before the person draws its area: in the middle, big enough to be seen, never the whole picture.</summary>
    public static readonly RectD DefaultRect = new(0.35, 0.4, 0.3, 0.2);

    /// <summary>Smaller than this and an area cannot be seen or grabbed again.</summary>
    public const double MinimumSide = 0.01;
    public const double MinimumDuration = 0.2;

    public RecorderBlurRegion(double start, double end, RectD? rect = null, int strength = BlurStrength.DefaultLevel, Guid? id = null)
    {
        var area = rect ?? DefaultRect;
        Id = id ?? Guid.NewGuid();
        Start = start;
        End = end;
        X = area.X;
        Y = area.Y;
        Width = area.Width;
        Height = area.Height;
        Strength = strength;
    }

    public Guid Id { get; init; }
    public double Start { get; init; }
    public double End { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    /// <summary>How hard the area is hidden, on the screenshot editor's 1...5 scale.</summary>
    public int Strength { get; init; }

    public double Duration => Math.Max(0, End - Start);

    /// <summary>Where the blur sits, in the recorded picture's 0...1 top-left space.</summary>
    public RectD Rect => new(X, Y, Width, Height);

    /// <summary>Hard edges on purpose: what is hidden is hidden on every frame it covers, and there is no frame where it is half there.</summary>
    public bool Covers(double time) => time >= Start && time <= End;

    /// <summary>The area in whole pixels of a picture of <paramref name="size"/> (top-left origin, y down), widened to cover every touched pixel.</summary>
    public RectD PixelRect(SizeD size) =>
        new RectD(X * size.Width, Y * size.Height, Width * size.Width, Height * size.Height).Integral();

    /// <summary>The drawn area, clamped inside the picture and never so thin that it vanishes; null when it is not an area at all.</summary>
    public static RectD? NormalizedRect(PointD first, PointD second)
    {
        static double Clamp(double value) => Math.Min(1, Math.Max(0, value));
        var minX = Clamp(Math.Min(first.X, second.X));
        var maxX = Clamp(Math.Max(first.X, second.X));
        var minY = Clamp(Math.Min(first.Y, second.Y));
        var maxY = Clamp(Math.Max(first.Y, second.Y));
        var rect = new RectD(minX, minY, maxX - minX, maxY - minY);
        return rect.Width >= MinimumSide && rect.Height >= MinimumSide ? rect : null;
    }

    /// <summary>The blur repaired to fit the recording, or null when its time or area is not worth keeping.</summary>
    public RecorderBlurRegion? Sanitized(double recordingDuration)
    {
        if (!(recordingDuration > 0) || !double.IsFinite(Start) || !double.IsFinite(End)
            || !double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) || !double.IsFinite(Height))
            return null;
        var copy = this with { Start = Math.Max(0, Math.Min(Start, recordingDuration)), End = Math.Max(0, Math.Min(End, recordingDuration)) };
        if (copy.Duration < MinimumDuration) return null;
        if (NormalizedRect(new PointD(X, Y), new PointD(X + Width, Y + Height)) is not { } rect) return null;
        return copy with { X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height, Strength = BlurStrength.Sanitized(Strength) };
    }

    public static IReadOnlyList<RecorderBlurRegion> Normalized(IEnumerable<RecorderBlurRegion> regions, double duration) =>
        regions.Select(r => r.Sanitized(duration)).OfType<RecorderBlurRegion>().OrderBy(r => r.Start).ToList();
}
