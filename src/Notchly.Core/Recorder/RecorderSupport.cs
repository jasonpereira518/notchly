// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the policy and geometry half of upstream Sources/Vorssaint/Services/Recorder/RecorderSupport.swift (RecorderSupport enum:
// even sizes, the snapped pixel rect, quality, aspect, canvas and card geometry, trim, GIF sizing, disk thresholds, elapsed label).
// Skipped as macOS-only: the system audio tap timing (CMTime) and the vDSP tap level restore, the staging/commit file calls
// (the take rules and naming live in RecorderTakeRules / RecorderNaming).
using Notchly.Core.Capture;
using Notchly.Core.Notch;

namespace Notchly.Core.Recorder;

/// <summary>Video encoder presets; Small also halves the dimensions. Raw values are what the edit document stores.</summary>
public enum RecorderQuality { Small, Balanced, High }

/// <summary>What an export writes. The raw value "video" is what the edit document stores ("mp4" reads as video too).</summary>
public enum RecorderExportFormat { Video, Gif }

/// <summary>The shape of the finished picture. Original keeps the recording's own proportions.</summary>
public enum RecorderAspect { Original, Wide, Square, Vertical }

/// <summary>The legacy GIF size presets by long edge (420, 600, 800 px).</summary>
public enum RecorderGifSize { Small, Medium, Large }

public static class RecorderQualities
{
    public static string Raw(this RecorderQuality value) => EnumRaw.Of(value);

    /// <summary>Output scale after spatial scaling: Small halves both axes.</summary>
    public static double OutputScale(this RecorderQuality value) => value == RecorderQuality.Small ? 0.5 : 1;

    /// <summary>Video bits per pixel per frame, applied after spatial scaling.</summary>
    public static double BitsPerPixel(this RecorderQuality value) => value switch
    {
        RecorderQuality.Small => 0.05,
        RecorderQuality.High => 0.09,
        _ => 0.06,
    };

    /// <summary>A long group of pictures pays off on a screen that mostly sits still; High keeps it short so scrubbing stays snappy.</summary>
    public static double KeyframeSeconds(this RecorderQuality value) => value == RecorderQuality.High ? 2 : 10;
}

public static class RecorderExportFormats
{
    public static string Raw(this RecorderExportFormat value) => value == RecorderExportFormat.Gif ? "gif" : "video";

    /// <summary>"gif" is a GIF; "video" and the settings value "mp4" are video; anything else is null.</summary>
    public static RecorderExportFormat? Parse(string? raw) => raw switch
    {
        "gif" => RecorderExportFormat.Gif,
        "video" or "mp4" => RecorderExportFormat.Video,
        _ => null,
    };
}

public static class RecorderAspects
{
    public static string Raw(this RecorderAspect value) => EnumRaw.Of(value);

    /// <summary>Width over height, or null for Original.</summary>
    public static double? Ratio(this RecorderAspect value) => value switch
    {
        RecorderAspect.Wide => 16.0 / 9.0,
        RecorderAspect.Square => 1,
        RecorderAspect.Vertical => 9.0 / 16.0,
        _ => null,
    };
}

public static class RecorderGifSizes
{
    public static string Raw(this RecorderGifSize value) => EnumRaw.Of(value);

    public static double LongEdge(this RecorderGifSize value) => value switch
    {
        RecorderGifSize.Small => 420,
        RecorderGifSize.Large => 800,
        _ => 600,
    };
}

/// <summary>The area a recording covers, resolved once when the person confirms it and never recomputed.</summary>
/// <param name="DisplayId">The monitor the area lives on (any stable id the capture layer uses).</param>
/// <param name="WindowId">Set only when a window was clicked, so capture can follow that window's own buffer.</param>
/// <param name="PixelRect">Top-left origin, in the display's pixels, already even on both axes.</param>
/// <param name="AnchorRect">The same area in desktop coordinates, for anchoring panels to it.</param>
/// <param name="Scale">Pixels per DIP of the source display.</param>
public readonly record struct RecorderRegion(long DisplayId, long? WindowId, RectD PixelRect, RectD AnchorRect, double Scale)
{
    public SizeD PixelSize => new(PixelRect.Width, PixelRect.Height);
}

/// <summary>The kept part of a recording in seconds; always inside the recording and never shorter than a moment.</summary>
public readonly record struct RecorderTrim(double Start, double End)
{
    public double Duration => Math.Max(0, End - Start);
}

/// <summary>A displayed video size (even) and the clockwise rotation (0, 90, 180, 270) its player must apply.</summary>
public readonly record struct RecorderVideoGeometry(SizeD Size, int RotationDegrees);

/// <summary>
/// Pure policy and geometry for the screen recorder: everything that can be decided without a capture, a writer or a window.
/// Rects are top-left origin, y down, in pixels.
/// </summary>
public static class RecorderSupport
{
    // ---- What is being recorded ------------------------------------------------------------------

    /// <summary>A start request is only honoured while it is the latest one and the feature is still available.</summary>
    public static bool PendingStartIsAuthorized(int requestGeneration, int currentGeneration, bool featureIsAvailable) =>
        featureIsAvailable && requestGeneration == currentGeneration;

    /// <summary>The app's own windows that stay out of the recording (those not marked protected).</summary>
    public static HashSet<long> ExceptedOwnWindowIds(IEnumerable<long> ownWindowIds, IEnumerable<long> protectedWindowIds)
    {
        var result = new HashSet<long>(ownWindowIds);
        result.ExceptWith(protectedWindowIds);
        return result;
    }

    /// <summary>The smallest side a recording can have.</summary>
    public const double MinimumSide = 32;

    /// <summary>Video encoders reject or silently adjust odd dimensions, so the picked area is snapped before anything else sees it.</summary>
    public static SizeD EvenSize(SizeD size) => new(EvenSide(size.Width), EvenSide(size.Height));

    private static double EvenSide(double value)
    {
        if (!double.IsFinite(value)) return MinimumSide;
        var rounded = Math.Max(MinimumSide, Math.Floor(value));
        return rounded % 2 == 0 ? rounded : rounded - 1;
    }

    /// <summary>
    /// The picked rectangle in whole, even pixels, kept inside the display it came from. It shrinks rather than shifts when it
    /// would overflow, so the area never silently covers something the person did not choose. A broken rect is the whole display.
    /// </summary>
    public static RectD SnappedPixelRect(RectD rect, RectD bounds)
    {
        if (!double.IsFinite(rect.Width) || !double.IsFinite(rect.Height) || !double.IsFinite(rect.X) || !double.IsFinite(rect.Y))
            return new RectD(bounds.X, bounds.Y, EvenSize(bounds.Size()).Width, EvenSize(bounds.Size()).Height);

        var clamped = rect.Intersection(bounds) ?? bounds;
        var x = Math.Floor(clamped.X);
        var y = Math.Floor(clamped.Y);
        var size = EvenSize(clamped.Size());
        if (x + size.Width > bounds.MaxX()) x = Math.Max(bounds.MinX(), Math.Floor(bounds.MaxX() - size.Width));
        if (y + size.Height > bounds.MaxY()) y = Math.Max(bounds.MinY(), Math.Floor(bounds.MaxY() - size.Height));
        size = EvenSize(new SizeD(Math.Min(size.Width, bounds.MaxX() - x), Math.Min(size.Height, bounds.MaxY() - y)));
        return new RectD(x, y, size.Width, size.Height);
    }

    // ---- System audio source (per-app loopback) -------------------------------------------------

    /// <summary>
    /// Whether the next recording writes the PC's sound from the loopback capture. A capture without its source delivers silence,
    /// never an error, so only sound it actually heard earns trust, and a recording where another path heard sound the loopback
    /// missed takes that trust away. A silent recording proves nothing.
    /// </summary>
    public static bool TrustsSystemAudioTap(bool previouslyTrusted, bool tapHeardSound, bool streamHeardSound)
    {
        if (tapHeardSound) return true;
        if (streamHeardSound) return false;
        return previouslyTrusted;
    }

    /// <summary>The one app a recording hears: the owner of the recorded window. Nothing for a display, an area or this app's own windows.</summary>
    public static int? SystemAudioApp(int? windowOwner, int ownProcess) =>
        windowOwner is > 0 && windowOwner != ownProcess ? windowOwner : null;

    /// <summary>Whether an app's capture is made again around its processes as they are now; an empty list keeps the capture it has.</summary>
    public static bool RebuildsAppTap<TProcess>(IReadOnlySet<TProcess> tapped, IReadOnlySet<TProcess> current) =>
        current.Count > 0 && !current.SetEquals(tapped);

    // ---- Frame rate and quality ------------------------------------------------------------------

    public static readonly IReadOnlyList<int> FrameRates = [30, 60];

    /// <summary>An unknown frame rate falls back to the smooth default, 60.</summary>
    public static int SanitizedFrameRate(int raw) => FrameRates.Contains(raw) ? raw : 60;

    /// <summary>An unknown quality falls back to Balanced.</summary>
    public static RecorderQuality SanitizedQuality(string? raw) => EnumRaw.Parse<RecorderQuality>(raw) ?? RecorderQuality.Balanced;

    /// <summary>The bitrate floor and ceiling: a tiny area still gets a usable stream, a full display cannot ask for more than encoders sustain.</summary>
    public const int MinimumBitRate = 800_000, MaximumBitRate = 60_000_000;

    /// <summary>The encoder ceiling for a given output size, clamped to 0.8...60 Mbit/s.</summary>
    public static int AverageBitRate(int width, int height, int fps, RecorderQuality quality)
    {
        var pixels = (double)Math.Max(1, width) * Math.Max(1, height);
        var raw = pixels * Math.Max(1, fps) * quality.BitsPerPixel();
        return (int)RectMath.Rounded(Math.Min(Math.Max(raw, MinimumBitRate), MaximumBitRate));
    }

    /// <summary>The take is the master the editor works from, so it is encoded once at the top preset whatever export quality is picked.</summary>
    public const RecorderQuality TakeQuality = RecorderQuality.High;

    /// <summary>Output size for an export preset, always even.</summary>
    public static SizeD OutputSize(SizeD source, RecorderQuality quality) =>
        EvenSize(new SizeD(source.Width * quality.OutputScale(), source.Height * quality.OutputScale()));

    // ---- Canvas ----------------------------------------------------------------------------------

    /// <summary>An unknown aspect falls back to Original.</summary>
    public static RecorderAspect SanitizedAspect(string? raw) => EnumRaw.Parse<RecorderAspect>(raw) ?? RecorderAspect.Original;

    /// <summary>
    /// Normalizes a movie's orientation: the displayed size (width and height swap for 90 and 270 degrees, then even) and the
    /// rotation snapped to a multiple of 90. Screen recordings are already upright; imported phone movies often are not.
    /// Invalid dimensions give a zero size so callers can refuse the file.
    /// </summary>
    public static RecorderVideoGeometry VideoGeometry(SizeD naturalSize, double rotationDegrees = 0)
    {
        if (!double.IsFinite(naturalSize.Width) || !double.IsFinite(naturalSize.Height)
            || !(naturalSize.Width > 0) || !(naturalSize.Height > 0))
            return new RecorderVideoGeometry(SizeD.Zero, 0);
        var turns = double.IsFinite(rotationDegrees) ? (int)Math.Round(rotationDegrees / 90, MidpointRounding.AwayFromZero) : 0;
        var rotation = (turns % 4 + 4) % 4 * 90;
        var displayed = rotation is 90 or 270 ? new SizeD(naturalSize.Height, naturalSize.Width) : naturalSize;
        return new RecorderVideoGeometry(EvenSize(displayed), rotation);
    }

    /// <summary>Nothing is ever encoded larger than this on its long edge.</summary>
    public const double MaximumCanvasEdge = 3840;

    /// <summary>
    /// The whole picture, background included. With a background the canvas grows around the recording, so a margin never costs
    /// sharpness. Without one, choosing a shape crops the largest centred frame from the source.
    /// </summary>
    public static SizeD CanvasSize(SizeD source, double padding, RecorderAspect aspect, bool cropsToAspect = false)
    {
        if (!(source.Width > 0) || !(source.Height > 0)) return EvenSize(source);
        var margin = Math.Min(0.35, Math.Max(0, padding));
        var inner = 1 - 2 * margin;
        if (!(inner > 0.05)) return EvenSize(source);
        var width = source.Width / inner;
        var height = source.Height / inner;
        if (aspect.Ratio() is { } ratio)
        {
            if (cropsToAspect)
            {
                if (width / height > ratio) width = height * ratio;
                else height = width / ratio;
            }
            else
            {
                // A visible background grows the short side instead of cutting away the recording it is meant to frame.
                if (width / height < ratio) width = height * ratio;
                else height = width / ratio;
            }
        }
        var longest = Math.Max(width, height);
        if (longest > MaximumCanvasEdge)
        {
            var factor = MaximumCanvasEdge / longest;
            width *= factor;
            height *= factor;
        }
        return EvenSize(new SizeD(width, height));
    }

    /// <summary>
    /// Where the recording sits inside the canvas: centred and keeping its own proportions. A crop covers the canvas and lets the
    /// excess hang outside; a framed recording fits wholly inside its available area.
    /// </summary>
    public static RectD CardRect(SizeD canvas, SizeD source, double padding, bool fillsCanvas = false)
    {
        if (!(source.Width > 0) || !(source.Height > 0) || !(canvas.Width > 0) || !(canvas.Height > 0))
            return new RectD(0, 0, canvas.Width, canvas.Height);
        var margin = Math.Min(0.35, Math.Max(0, padding));
        var availableWidth = canvas.Width * (1 - 2 * margin);
        var availableHeight = canvas.Height * (1 - 2 * margin);
        double fx = availableWidth / source.Width, fy = availableHeight / source.Height;
        var factor = fillsCanvas ? Math.Max(fx, fy) : Math.Min(fx, fy);
        var width = RectMath.Rounded(source.Width * factor);
        var height = RectMath.Rounded(source.Height * factor);
        return new RectD(RectMath.Rounded((canvas.Width - width) / 2), RectMath.Rounded((canvas.Height - height) / 2), width, height);
    }

    /// <summary>How round the recording's corners are: a share (0...1) of the card's short side, up to 9%.</summary>
    public static double CardCorner(double factor, SizeD cardSize)
    {
        var clamped = Math.Min(1, Math.Max(0, factor));
        return RectMath.Rounded(clamped * Math.Min(cardSize.Width, cardSize.Height) * 0.09);
    }

    public const double PointerSizeMin = 0.5, PointerSizeMax = 2.0;
    public const double ZoomAmountMin = 1.2, ZoomAmountMax = 3.0, DefaultZoomAmount = 1.8;
    public const double AudioGainMin = 0, AudioGainMax = 1;

    public static double SanitizedPointerSize(double raw) =>
        double.IsFinite(raw) ? Math.Min(PointerSizeMax, Math.Max(PointerSizeMin, raw)) : 1;

    public static double SanitizedZoomAmount(double raw) =>
        double.IsFinite(raw) ? Math.Min(ZoomAmountMax, Math.Max(ZoomAmountMin, raw)) : DefaultZoomAmount;

    public static double SanitizedAudioGain(double raw) =>
        double.IsFinite(raw) ? Math.Min(AudioGainMax, Math.Max(AudioGainMin, raw)) : 1;

    /// <summary>
    /// How coarse the mosaic under a blur is, in the recording's own pixels: sized from the area's short side so a strip around
    /// one line of text gets blocks taller than its letters while a big area is not turned into four squares. The strength
    /// scales it around the default level (the screenshot editor's 1...5 scale).
    /// </summary>
    public static double BlurBlockSize(SizeD area, int strength = BlurStrength.DefaultLevel)
    {
        var side = Math.Min(area.Width, area.Height);
        var baseSize = double.IsFinite(side) && side > 0 ? Math.Min(48, Math.Max(8, RectMath.Rounded(side / 3))) : 8;
        return Math.Max(2, RectMath.Rounded(baseSize * BlurStrength.BlockFactor(strength)));
    }

    /// <summary>
    /// A point on the stage turned into the recorded picture's own 0...1 space (top-left origin). The picture is letterboxed
    /// inside the stage, so the empty bands come off first. Not clamped: the caller decides what a point outside the picture means.
    /// </summary>
    public static PointD? UnitPoint(PointD location, SizeD viewSize, SizeD sourceSize)
    {
        if (!(sourceSize.Width > 0) || !(sourceSize.Height > 0) || !(viewSize.Width > 0) || !(viewSize.Height > 0)) return null;
        var fit = Math.Min(viewSize.Width / sourceSize.Width, viewSize.Height / sourceSize.Height);
        double shownW = sourceSize.Width * fit, shownH = sourceSize.Height * fit;
        double originX = (viewSize.Width - shownW) / 2, originY = (viewSize.Height - shownH) / 2;
        return new PointD((location.X - originX) / shownW, (location.Y - originY) / shownH);
    }

    /// <summary>
    /// How big the drawn pointer is in the recording's own pixels: tied to the picture's height so it reads the same on a small area
    /// and a whole 4K display, times the size the person set and the system pointer scale they were using while recording.
    /// </summary>
    public static double PointerPixelSize(SizeD sourceSize, double userScale, double systemScale)
    {
        var baseSize = Math.Max(24, sourceSize.Height * 0.028);
        return RectMath.Rounded(baseSize * SanitizedPointerSize(userScale) * Math.Max(1, systemScale));
    }

    // ---- Elapsed time ----------------------------------------------------------------------------

    /// <summary>"0:07" while short, "1:02:03" past an hour; the head field never carries a leading zero, the way a player shows a position.</summary>
    public static string ElapsedLabel(int seconds)
    {
        var total = Math.Max(0, seconds);
        int hours = total / 3600, minutes = total % 3600 / 60, secs = total % 60;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return hours > 0 ? string.Create(inv, $"{hours}:{minutes:00}:{secs:00}") : string.Create(inv, $"{minutes}:{secs:00}");
    }

    // ---- Trim and filmstrip ----------------------------------------------------------------------

    /// <summary>A clip can never be shorter than this, so dragging both handles together cannot make an empty file.</summary>
    public const double MinimumTrimSeconds = 0.2;

    /// <summary>The kept part, inside the recording. An end of zero means the whole recording; the handle dragged too far gives way.</summary>
    public static RecorderTrim SanitizedTrim(double start, double end, double duration)
    {
        if (!(duration > 0) || !double.IsFinite(duration)) return new RecorderTrim(0, 0);
        var floorEnd = double.IsFinite(end) && end > 0 ? Math.Min(end, duration) : duration;
        var cappedStart = double.IsFinite(start) ? Math.Max(0, Math.Min(start, duration)) : 0;
        var span = Math.Min(MinimumTrimSeconds, duration);
        if (floorEnd - cappedStart < span)
        {
            var clampedStart = Math.Max(0, Math.Min(cappedStart, duration - span));
            return new RecorderTrim(clampedStart, clampedStart + span);
        }
        return new RecorderTrim(cappedStart, floorEnd);
    }

    /// <summary>Evenly spaced sample times across the recording, taken at the middle of each thumbnail's slot.</summary>
    public static IReadOnlyList<double> FilmstripTimes(double duration, int count)
    {
        if (!(duration > 0) || count <= 0) return [];
        return Enumerable.Range(0, count).Select(index => (index + 0.5) / count * duration).ToList();
    }

    // ---- GIF -------------------------------------------------------------------------------------

    public static readonly IReadOnlyList<int> GifFrameRates = [8, 12, 15];

    /// <summary>Any rate from 1 to 50 is kept (a custom value); anything else is the default 12.</summary>
    public static int SanitizedGifFrameRate(int raw) => raw is >= 1 and <= 50 ? raw : 12;

    /// <summary>An unknown legacy size falls back to Medium.</summary>
    public static RecorderGifSize SanitizedGifSize(string? raw) => EnumRaw.Parse<RecorderGifSize>(raw) ?? RecorderGifSize.Medium;

    /// <summary>One frame per tick of the GIF's own rate, at least one; zero for a length that is not a usable number.</summary>
    public static int GifFrameCount(double duration, int fps)
    {
        if (!double.IsFinite(duration) || !(duration > 0) || fps <= 0) return 0;
        var count = Math.Floor(duration * fps);
        if (!double.IsFinite(count) || !(count < int.MaxValue)) return 0;
        return Math.Max(1, (int)count);
    }

    /// <summary>Raises both axes uniformly when the requested scale is too small for the encoder, preserving the aspect before even rounding.</summary>
    public static SizeD GifOutputSize(SizeD source, int scalePercent)
    {
        var requested = Math.Min(100, Math.Max(1, scalePercent)) / 100.0;
        var shortest = Math.Min(source.Width, source.Height);
        if (!double.IsFinite(shortest) || !(shortest > 0)) return EvenSize(source);
        var scale = Math.Min(1, Math.Max(requested, MinimumSide / shortest));
        return EvenSize(new SizeD(source.Width * scale, source.Height * scale));
    }

    /// <summary>A legacy GIF size: scaled down to the preset's long edge, never blown up, always even.</summary>
    public static SizeD GifOutputSize(SizeD source, RecorderGifSize size)
    {
        var longest = Math.Max(source.Width, source.Height);
        if (!(longest > 0)) return new SizeD(size.LongEdge(), size.LongEdge());
        var factor = Math.Min(1, size.LongEdge() / longest);
        return EvenSize(new SizeD(source.Width * factor, source.Height * factor));
    }

    // ---- Disk ------------------------------------------------------------------------------------

    /// <summary>Refusing to start beats filling the disk mid recording: a floor to begin at all, and a lower floor that stops a running one.</summary>
    public const long MinimumFreeBytesToStart = 2_000_000_000;
    public const long MinimumFreeBytesToContinue = 500_000_000;

    public static bool CanStart(long freeBytes) => freeBytes >= MinimumFreeBytesToStart;

    public static bool ShouldStopForDisk(long freeBytes) => freeBytes < MinimumFreeBytesToContinue;

    /// <summary>Rough size of one second of master, used only to tell the person what a long recording will cost before they start one.</summary>
    public static long EstimatedBytesPerSecond(SizeD pixelSize, int fps)
    {
        var bits = AverageBitRate((int)pixelSize.Width, (int)pixelSize.Height, fps, TakeQuality);
        return (long)(bits / 8.0);
    }

    // ---- Countdown -------------------------------------------------------------------------------

    /// <summary>The recorder's countdown uses the screenshot tool's allowed delays (0, 3, 5, 10 s); anything else means none.</summary>
    public static int SanitizedCountdown(int raw) => ScreenshotSupport.SanitizedDelay(raw);
}
