// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the image half of upstream Sources/Vorssaint/Services/Media/MediaSupport.swift (MediaSupport enum: the sanitizers, the render
// limits, integralImageSize, imageDecodeMaxPixel, scaledEvenSize, outputGrew, sanitizedImageProfiles, imageDisplaySize) plus the
// drawing-free geometry of MediaService.swift (imageDrawRect, drawWatermark, watermarkOrigin). Pure: no drawing and no file IO; the
// caller supplies a text measuring delegate and does the rendering.
// Deliberate changes: ImageIO's properties dictionary becomes plain numbers (width, height, EXIF orientation); the watermark origin
// is in a top-left, y-down coordinate system like every other Core geometry (upstream's NSPoint is bottom-left, so its "top"
// is the large y there); the whole drawWatermark layout is returned as one plan instead of being drawn.
using Notchly.Core.Capture;
using Notchly.Core.Notch;

namespace Notchly.Core.Media;

/// <summary>Where and how big to draw a watermark. Rectangles are in the output image's pixels, top-left origin.</summary>
/// <param name="Text">The trimmed text; empty when the watermark has none.</param>
/// <param name="LogoRect">Empty (zero size) when the watermark has no logo.</param>
/// <param name="TextRect">The measured text box at <paramref name="FontSize"/>; empty when there is no text.</param>
/// <param name="FontSize">12...96 by default, smaller (down to 8) when the content had to shrink to fit.</param>
/// <param name="Opacity">The sanitised opacity: the logo's alpha and the text's alpha.</param>
/// <param name="ShadowBlur">The text shadow's blur radius.</param>
/// <param name="ShadowAlpha">0.45 times the opacity, the text shadow's black.</param>
/// <param name="Gap">The space between the logo and the text.</param>
/// <param name="Shrink">1, or less when the content was wider than the image minus its margins.</param>
public readonly record struct MediaWatermarkPlan(
    string Text, RectD LogoRect, RectD TextRect, double FontSize, double Opacity, double ShadowBlur, double ShadowAlpha,
    double Gap, double Shrink, SizeD ContentSize, PointD Origin)
{
    public bool HasLogo => LogoRect.Width > 0 && LogoRect.Height > 0;
    public bool HasText => Text.Length > 0;
}

public static class MediaImageSupport
{
    /// <summary>The longest side an image may be rendered at.</summary>
    public const int MaxImageRenderDimension = 20_000;

    /// <summary>The most pixels an image may be rendered with (8192 by 8192).</summary>
    public const int MaxImageRenderPixels = 8_192 * 8_192;

    // MARK: Sanitizers

    /// <summary>0.1...1; 0.7 when not a number.</summary>
    public static double SanitizedQuality(double value) => double.IsFinite(value) ? Math.Min(1, Math.Max(0.1, value)) : 0.7;

    /// <summary>The watermark opacity: 0.1...1; 0.45 when not a number.</summary>
    public static double SanitizedOpacity(double value) => double.IsFinite(value) ? Math.Min(1, Math.Max(0.1, value)) : 0.45;

    /// <summary>The logo size as a share of the image: 0.05...0.8; 0.18 when not a number.</summary>
    public static double SanitizedWatermarkScale(double value) => double.IsFinite(value) ? Math.Min(0.8, Math.Max(0.05, value)) : 0.18;

    /// <summary>A pixel size for video, even and within min...max; the fallback (made even) when not a positive number.</summary>
    public static int SanitizedPixelDimension(double value, int fallback, int min = 64, int max = 7680)
    {
        if (!double.IsFinite(value) || value <= 0) return Even(fallback);
        // Clamp as a double first: a huge value would overflow the integer.
        return Even((int)Math.Min(max, Math.Max(min, RectMath.Rounded(value))));
    }

    /// <summary>An image size field: the fallback when not positive, then min...max (1...20,000).</summary>
    public static int SanitizedImageDimension(int value, int fallback, int min = 1, int max = 20_000)
    {
        var clean = value > 0 ? value : fallback;
        return Math.Min(max, Math.Max(min, clean));
    }

    /// <summary>At least 2, and even (an odd value loses one): what video encoders need.</summary>
    public static int Even(int value)
    {
        var positive = Math.Max(2, value);
        return positive % 2 == 0 ? positive : positive - 1;
    }

    // MARK: Sizes

    /// <summary>Whole pixels, at least 1 by 1; halves round away from zero.</summary>
    public static SizeD IntegralImageSize(double width, double height) =>
        new(Math.Max(1, RectMath.Rounded(width)), Math.Max(1, RectMath.Rounded(height)));

    /// <summary>
    /// The size a picture is shown at, from the raw pixel size and the EXIF orientation: the orientations 5 to 8 turn the picture a
    /// quarter, so width and height swap. Null for a size that is not positive, finite and below the integer range.
    /// </summary>
    public static SizeD? ImageDisplaySize(double width, double height, int orientation = 1)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return null;
        if (width >= 9.2233720368547758E18 || height >= 9.2233720368547758E18) return null;
        return orientation is >= 5 and <= 8 ? IntegralImageSize(height, width) : IntegralImageSize(width, height);
    }

    /// <summary>A render size is safe within 1...maxDimension on each side and maxPixels in all.</summary>
    public static bool ImageRenderSizeIsSafe(SizeD size, int maxDimension = MaxImageRenderDimension, int maxPixels = MaxImageRenderPixels)
    {
        var width = Math.Abs(size.Width);
        var height = Math.Abs(size.Height);
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1 || width > maxDimension || height > maxDimension)
        {
            return false;
        }
        return width * height <= maxPixels;
    }

    /// <summary>
    /// The longest side to decode a source at: just what the resize needs (so a big photo is not decoded whole to be shrunk), never
    /// more than the source. Exact fit needs the smaller of the two scales, exact fill and stretch the larger. Null when the decode
    /// or the target would break the render limits.
    /// </summary>
    public static int? ImageDecodeMaxPixel(SizeD sourceSize, SizeD targetSize, MediaImageResizeMode resizeMode)
    {
        var sourceWidth = Math.Max(1, Math.Abs(sourceSize.Width));
        var sourceHeight = Math.Max(1, Math.Abs(sourceSize.Height));
        var targetWidth = Math.Max(1, Math.Abs(targetSize.Width));
        var targetHeight = Math.Max(1, Math.Abs(targetSize.Height));
        if (resizeMode.Kind != MediaImageResizeKind.Exact)
        {
            return ImageRenderSizeIsSafe(targetSize) ? Math.Max(1, (int)Math.Ceiling(Math.Max(targetWidth, targetHeight))) : null;
        }
        var horizontalScale = targetWidth / sourceWidth;
        var verticalScale = targetHeight / sourceHeight;
        var requiredScale = resizeMode.ExactMode == MediaImageExactResizeMode.Fit
            ? Math.Min(horizontalScale, verticalScale)
            : Math.Max(horizontalScale, verticalScale);
        var decodeScale = Math.Min(1, Math.Max(0, requiredScale));
        var decoded = new SizeD(sourceWidth * decodeScale, sourceHeight * decodeScale);
        if (!ImageRenderSizeIsSafe(decoded)) return null;
        return Math.Max(1, (int)Math.Ceiling(Math.Max(sourceWidth, sourceHeight) * decodeScale));
    }

    /// <summary>The source scaled to fit the longest side (never up), each side even and at least 2.</summary>
    public static SizeD ScaledEvenSize(SizeD source, int maxDimension)
    {
        var width = Math.Max(1, Math.Abs(source.Width));
        var height = Math.Max(1, Math.Abs(source.Height));
        double maxSide = Math.Max(2, maxDimension);
        var scale = Math.Min(1, maxSide / Math.Max(width, height));
        return new SizeD(Even((int)RectMath.Rounded(width * scale)), Even((int)RectMath.Rounded(height * scale)));
    }

    /// <summary>
    /// Where the picture is drawn on its canvas. Stretch and every other kind fill the canvas; an exact fit shows the whole picture
    /// centred (bars at the sides), an exact fill covers the canvas centred (cropped).
    /// </summary>
    public static RectD ImageDrawRect(SizeD sourceSize, SizeD canvasSize, MediaImageResizeMode resizeMode)
    {
        var canvasRect = new RectD(0, 0, canvasSize.Width, canvasSize.Height);
        if (resizeMode.Kind != MediaImageResizeKind.Exact || resizeMode.ExactMode == MediaImageExactResizeMode.Stretch) return canvasRect;
        var sourceWidth = Math.Max(1, sourceSize.Width);
        var sourceHeight = Math.Max(1, sourceSize.Height);
        var scale = resizeMode.ExactMode == MediaImageExactResizeMode.Fit
            ? Math.Min(canvasSize.Width / sourceWidth, canvasSize.Height / sourceHeight)
            : Math.Max(canvasSize.Width / sourceWidth, canvasSize.Height / sourceHeight);
        var width = sourceWidth * scale;
        var height = sourceHeight * scale;
        return new RectD((canvasSize.Width - width) / 2, (canvasSize.Height - height) / 2, width, height);
    }

    // MARK: Watermark

    /// <summary>
    /// The corner (or centre) a watermark's content box starts at, top-left origin: the margin on the anchored sides, and when the
    /// box does not fit it stays at the margin instead of leaving the canvas on the far side.
    /// </summary>
    public static PointD WatermarkOrigin(MediaImageWatermarkPosition position, SizeD contentSize, SizeD canvasSize, double margin)
    {
        var maxX = Math.Max(margin, canvasSize.Width - contentSize.Width - margin);
        var maxY = Math.Max(margin, canvasSize.Height - contentSize.Height - margin);
        return position switch
        {
            MediaImageWatermarkPosition.TopLeft => new PointD(margin, margin),
            MediaImageWatermarkPosition.TopRight => new PointD(maxX, margin),
            MediaImageWatermarkPosition.Center => new PointD(
                Math.Max(margin, (canvasSize.Width - contentSize.Width) / 2),
                Math.Max(margin, (canvasSize.Height - contentSize.Height) / 2)),
            MediaImageWatermarkPosition.BottomLeft => new PointD(margin, maxY),
            _ => new PointD(maxX, maxY),
        };
    }

    /// <summary>
    /// The whole layout of upstream's drawWatermark without drawing. The logo's longest side is the shorter canvas side times the
    /// scale (at least 12), the text is 4.5% of the shorter side (12...96), the two sit side by side with a gap of 1.5% (at least
    /// 6) and shrink together when wider than the canvas minus its margins. Null when nothing would be drawn: the watermark is off,
    /// or its only part is a logo that did not load (<paramref name="logoPixelSize"/> null or empty).
    /// </summary>
    /// <param name="watermark">The watermark options.</param>
    /// <param name="canvasSize">The output image's size in pixels.</param>
    /// <param name="logoPixelSize">The loaded logo's size, or null when it could not be read.</param>
    /// <param name="measureText">The width and height of the text at a font size, in the caller's text engine.</param>
    public static MediaWatermarkPlan? PlanWatermark(
        MediaImageWatermark watermark, SizeD canvasSize, SizeD? logoPixelSize, Func<string, double, SizeD> measureText)
    {
        if (!watermark.IsEnabled) return null;
        var opacity = SanitizedOpacity(watermark.Opacity);
        var side = Math.Max(1, Math.Min(canvasSize.Width, canvasSize.Height));
        double margin = watermark.Margin;
        var gap = Math.Max(6, side * 0.015);

        var logoSize = SizeD.Zero;
        var hasLogo = false;
        if (watermark.UsesLogo && logoPixelSize is { Width: > 0, Height: > 0 } logo)
        {
            var maxLogoSide = Math.Max(12, side * watermark.Scale);
            var scale = Math.Min(maxLogoSide / logo.Width, maxLogoSide / logo.Height);
            logoSize = new SizeD(logo.Width * scale, logo.Height * scale);
            hasLogo = true;
        }

        var text = watermark.UsesText ? watermark.Text.Trim() : "";
        var hasText = text.Length > 0;
        var fontSize = 0.0;
        var textSize = SizeD.Zero;
        if (hasText)
        {
            fontSize = Math.Max(12, Math.Min(96, side * 0.045));
            textSize = measureText(text, fontSize);
        }
        if (!hasLogo && !hasText) return null;

        var maxContentWidth = Math.Max(1, canvasSize.Width - margin * 2);
        var rawContentWidth = logoSize.Width + (hasLogo && hasText ? gap : 0) + textSize.Width;
        var shrink = rawContentWidth > maxContentWidth ? maxContentWidth / rawContentWidth : 1;
        var shadowBlur = Math.Max(2, fontSize * 0.14);
        if (shrink < 1)
        {
            logoSize = new SizeD(logoSize.Width * shrink, logoSize.Height * shrink);
            if (hasText)
            {
                var baseFont = Math.Max(8, fontSize);
                shadowBlur = Math.Max(1, baseFont * shrink * 0.14);
                fontSize = Math.Max(8, baseFont * shrink);
                textSize = measureText(text, fontSize);
            }
        }

        var contentWidth = logoSize.Width + (hasLogo && hasText ? gap : 0) + textSize.Width;
        var contentHeight = Math.Max(logoSize.Height, textSize.Height);
        var content = new SizeD(contentWidth, contentHeight);
        var origin = WatermarkOrigin(watermark.Position, content, canvasSize, margin);

        var cursorX = origin.X;
        var logoRect = new RectD(0, 0, 0, 0);
        if (hasLogo)
        {
            logoRect = new RectD(cursorX, origin.Y + (contentHeight - logoSize.Height) / 2, logoSize.Width, logoSize.Height);
            cursorX += logoSize.Width + (hasText ? gap : 0);
        }
        var textRect = new RectD(0, 0, 0, 0);
        if (hasText)
        {
            textRect = new RectD(cursorX, origin.Y + (contentHeight - textSize.Height) / 2, textSize.Width, textSize.Height);
        }
        return new MediaWatermarkPlan(text, logoRect, textRect, fontSize, opacity, shadowBlur, 0.45 * opacity, gap, shrink, content, origin);
    }

    // MARK: Results and profiles

    /// <summary>
    /// Whether the result deserves the "came out larger" caption: growth is normal (PDF wraps the image, high quality can beat the
    /// source) but a compressor should say so instead of looking broken. An unknown size (zero) never triggers it.
    /// </summary>
    public static bool OutputGrew(long originalBytes, long outputBytes) => originalBytes > 0 && outputBytes > originalBytes;

    /// <summary>
    /// The profiles with their identities and names repaired: a blank or repeated id gets a new one (the first keeps its own), a
    /// blank name becomes "Profile N" (N the 1 based position). Names and ids are trimmed.
    /// </summary>
    /// <param name="newId">The id source for repairs; a new upper case GUID by default.</param>
    public static List<MediaImageProfile> SanitizedProfiles(IEnumerable<MediaImageProfile> profiles, Func<string>? newId = null)
    {
        newId ??= () => Guid.NewGuid().ToString("D").ToUpperInvariant();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<MediaImageProfile>();
        var offset = 0;
        foreach (var profile in profiles)
        {
            var trimmedId = profile.Id.Trim();
            var id = trimmedId.Length == 0 || seen.Contains(trimmedId) ? newId() : trimmedId;
            seen.Add(id);
            var trimmedName = profile.Name.Trim();
            var name = trimmedName.Length == 0 ? $"Profile {offset + 1}" : trimmedName;
            result.Add(new MediaImageProfile(id, name, profile.Options));
            offset++;
        }
        return result;
    }
}
