// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the image half of the types in upstream Sources/Vorssaint/Services/Media/MediaSupport.swift: MediaImageFormat,
// MediaImageResizeKind, MediaImageExactResizeMode, MediaImageResizeMode, MediaImageWatermarkKind/Position/Background,
// MediaImageWatermark, MediaImageRenamePattern, MediaImageOptions and MediaImageProfile. Every default and clamp is upstream's.
// Deliberate changes: a Swift enum with a raw value becomes a C# enum plus a static class (Raw / Sanitized / TryParse, the raw
// strings are upstream's, so a profile exported by the macOS app loads here); the Swift initialisers that sanitise become init
// accessors that sanitise, so `with` keeps the clamps; the UTType of a format has no Core counterpart (callers map the format to
// their codec); the persisted JSON (see MediaImageJson) is tolerant where Swift's synthesised Codable is strict.
using System.Text.Json.Serialization;
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Settings;

namespace Notchly.Core.Media;

/// <summary>The formats the image converter writes. Raw values: jpeg, heic, png, pdf.</summary>
public enum MediaImageFormat { Jpeg, Heic, Png, Pdf }

public static class MediaImageFormats
{
    public static string Raw(this MediaImageFormat value) => EnumRaw.Of(value);

    /// <summary>The file extension without the dot: jpg, heic, png, pdf.</summary>
    public static string FileExtension(this MediaImageFormat value) => value switch
    {
        MediaImageFormat.Heic => "heic",
        MediaImageFormat.Png => "png",
        MediaImageFormat.Pdf => "pdf",
        _ => "jpg",
    };

    /// <summary>The format a stored raw value names; anything unknown is JPEG.</summary>
    public static MediaImageFormat Sanitized(string? raw) => EnumRaw.Parse<MediaImageFormat>(raw) ?? MediaImageFormat.Jpeg;
}

/// <summary>How the converter chooses the output size. Raw values: none, maxDimension, width, height, exact.</summary>
public enum MediaImageResizeKind { None, MaxDimension, Width, Height, Exact }

public static class MediaImageResizeKinds
{
    public static string Raw(this MediaImageResizeKind value) => EnumRaw.Of(value);

    /// <summary>The kind a stored raw value names; anything unknown is the max side.</summary>
    public static MediaImageResizeKind Sanitized(string? raw) => EnumRaw.Parse<MediaImageResizeKind>(raw) ?? MediaImageResizeKind.MaxDimension;
}

/// <summary>What an exact width and height does to a picture of another shape. Raw values: stretch, fit, fill.</summary>
public enum MediaImageExactResizeMode { Stretch, Fit, Fill }

public static class MediaImageExactResizeModes
{
    public static string Raw(this MediaImageExactResizeMode value) => EnumRaw.Of(value);

    public static MediaImageExactResizeMode Sanitized(string? raw) => EnumRaw.Parse<MediaImageExactResizeMode>(raw) ?? MediaImageExactResizeMode.Stretch;
}

/// <summary>What the watermark is made of. Raw values: off, text, logo, textAndLogo.</summary>
public enum MediaImageWatermarkKind { Off, Text, Logo, TextAndLogo }

public static class MediaImageWatermarkKinds
{
    public static string Raw(this MediaImageWatermarkKind value) => EnumRaw.Of(value);

    public static MediaImageWatermarkKind Sanitized(string? raw) => EnumRaw.Parse<MediaImageWatermarkKind>(raw) ?? MediaImageWatermarkKind.Off;

    /// <summary>
    /// The kind once the logo is taken away (a profile travelling to another machine keeps no path): a logo alone becomes off, text
    /// and logo becomes text, or off when the text is blank.
    /// </summary>
    public static MediaImageWatermarkKind WithoutLogo(this MediaImageWatermarkKind value, string text) => value switch
    {
        MediaImageWatermarkKind.Logo => MediaImageWatermarkKind.Off,
        MediaImageWatermarkKind.TextAndLogo => string.IsNullOrWhiteSpace(text) ? MediaImageWatermarkKind.Off : MediaImageWatermarkKind.Text,
        _ => value,
    };
}

/// <summary>Where the watermark sits. Raw values: topLeft, topRight, center, bottomLeft, bottomRight.</summary>
public enum MediaImageWatermarkPosition { TopLeft, TopRight, Center, BottomLeft, BottomRight }

public static class MediaImageWatermarkPositions
{
    public static string Raw(this MediaImageWatermarkPosition value) => EnumRaw.Of(value);

    public static MediaImageWatermarkPosition Sanitized(string? raw) => EnumRaw.Parse<MediaImageWatermarkPosition>(raw) ?? MediaImageWatermarkPosition.BottomRight;
}

/// <summary>What shows through a transparent picture. Raw values: transparent, white, black.</summary>
public enum MediaImageBackground { Transparent, White, Black }

public static class MediaImageBackgrounds
{
    public static string Raw(this MediaImageBackground value) => EnumRaw.Of(value);

    public static MediaImageBackground Sanitized(string? raw) => EnumRaw.Parse<MediaImageBackground>(raw) ?? MediaImageBackground.Transparent;
}

/// <summary>The resize choice of the converter. Sizes are clamped to 1...20,000 like upstream, whatever sets them.</summary>
[JsonConverter(typeof(MediaImageJson.ResizeModeConverter))]
public sealed record MediaImageResizeMode
{
    private int _maxDimension = 1600;
    private int _width = 1600;
    private int _height = 1200;

    /// <param name="kind">Which of the sizes below applies.</param>
    /// <param name="maxDimension">The longest side when the kind is maxDimension.</param>
    /// <param name="width">The width of the width and exact kinds.</param>
    /// <param name="height">The height of the height and exact kinds.</param>
    /// <param name="exactMode">How an exact size treats a picture of another shape.</param>
    public MediaImageResizeMode(
        MediaImageResizeKind kind = MediaImageResizeKind.MaxDimension,
        int maxDimension = 1600,
        int width = 1600,
        int height = 1200,
        MediaImageExactResizeMode exactMode = MediaImageExactResizeMode.Stretch)
    {
        Kind = kind;
        MaxDimension = maxDimension;
        Width = width;
        Height = height;
        ExactMode = exactMode;
    }

    public MediaImageResizeKind Kind { get; init; }
    public int MaxDimension { get => _maxDimension; init => _maxDimension = MediaImageSupport.SanitizedImageDimension(value, 1600); }
    public int Width { get => _width; init => _width = MediaImageSupport.SanitizedImageDimension(value, 1600); }
    public int Height { get => _height; init => _height = MediaImageSupport.SanitizedImageDimension(value, 1200); }
    public MediaImageExactResizeMode ExactMode { get; init; }

    /// <summary>Keep the source dimensions.</summary>
    public static MediaImageResizeMode None { get; } = new(MediaImageResizeKind.None);

    public static MediaImageResizeMode ForMaxDimension(int value) => new(MediaImageResizeKind.MaxDimension, maxDimension: value);
    public static MediaImageResizeMode ForWidth(int value) => new(MediaImageResizeKind.Width, width: value);
    public static MediaImageResizeMode ForHeight(int value) => new(MediaImageResizeKind.Height, height: value);

    public static MediaImageResizeMode Exact(int width, int height, MediaImageExactResizeMode mode = MediaImageExactResizeMode.Stretch) =>
        new(MediaImageResizeKind.Exact, width: width, height: height, exactMode: mode);

    /// <summary>
    /// The canvas size for a source of the given size: never upscales for the max side, keeps the aspect for width and height, and is
    /// exactly the chosen size for exact. Always whole pixels, at least 1 by 1 (halves round away from zero, as Swift does).
    /// </summary>
    public SizeD TargetSize(SizeD source)
    {
        var sourceWidth = Positive(source.Width);
        var sourceHeight = Positive(source.Height);
        switch (Kind)
        {
            case MediaImageResizeKind.None:
                return MediaImageSupport.IntegralImageSize(sourceWidth, sourceHeight);
            case MediaImageResizeKind.MaxDimension:
            {
                double maxSide = Math.Max(1, MaxDimension);
                var scale = Math.Min(1, maxSide / Math.Max(sourceWidth, sourceHeight));
                return MediaImageSupport.IntegralImageSize(sourceWidth * scale, sourceHeight * scale);
            }
            case MediaImageResizeKind.Width:
            {
                double outWidth = Math.Max(1, Width);
                return MediaImageSupport.IntegralImageSize(outWidth, outWidth * sourceHeight / sourceWidth);
            }
            case MediaImageResizeKind.Height:
            {
                double outHeight = Math.Max(1, Height);
                return MediaImageSupport.IntegralImageSize(outHeight * sourceWidth / sourceHeight, outHeight);
            }
            default:
                return new SizeD(Math.Max(1, Width), Math.Max(1, Height));
        }
    }

    /// <summary>max(1, abs(value)); a value that is not a number counts as 1.</summary>
    private static double Positive(double value) => double.IsFinite(value) ? Math.Max(1, Math.Abs(value)) : 1;
}

/// <summary>A text and/or logo stamped on the image.</summary>
[JsonConverter(typeof(MediaImageJson.WatermarkConverter))]
public sealed record MediaImageWatermark
{
    private double _opacity = 0.45;
    private int _margin = 32;
    private double _scale = 0.18;

    /// <param name="kind">What the watermark is made of.</param>
    /// <param name="text">The text, drawn when the kind has text and this is not blank.</param>
    /// <param name="logoPath">The logo image, used when the kind has a logo and this is not blank.</param>
    /// <param name="position">The corner or the centre.</param>
    /// <param name="opacity">0.1...1, 0.45 when not a number.</param>
    /// <param name="margin">The gap to the edges in pixels, 0...2000.</param>
    /// <param name="scale">The logo's longest side as a share of the image's shorter side, 0.05...0.8.</param>
    public MediaImageWatermark(
        MediaImageWatermarkKind kind = MediaImageWatermarkKind.Off,
        string text = "",
        string logoPath = "",
        MediaImageWatermarkPosition position = MediaImageWatermarkPosition.BottomRight,
        double opacity = 0.45,
        int margin = 32,
        double scale = 0.18)
    {
        Kind = kind;
        Text = text ?? "";
        LogoPath = logoPath ?? "";
        Position = position;
        Opacity = opacity;
        Margin = margin;
        Scale = scale;
    }

    public MediaImageWatermarkKind Kind { get; init; }
    public string Text { get; init; }
    public string LogoPath { get; init; }
    public MediaImageWatermarkPosition Position { get; init; }
    public double Opacity { get => _opacity; init => _opacity = MediaImageSupport.SanitizedOpacity(value); }
    public int Margin { get => _margin; init => _margin = Math.Min(2000, Math.Max(0, value)); }
    public double Scale { get => _scale; init => _scale = MediaImageSupport.SanitizedWatermarkScale(value); }

    /// <summary>No watermark.</summary>
    public static MediaImageWatermark Off { get; } = new();

    /// <summary>The kind has text and the text is not blank.</summary>
    public bool UsesText => Kind is MediaImageWatermarkKind.Text or MediaImageWatermarkKind.TextAndLogo && !string.IsNullOrWhiteSpace(Text);

    /// <summary>The kind has a logo and its path is not blank.</summary>
    public bool UsesLogo => Kind is MediaImageWatermarkKind.Logo or MediaImageWatermarkKind.TextAndLogo && !string.IsNullOrWhiteSpace(LogoPath);

    public bool IsEnabled => UsesText || UsesLogo;
}

/// <summary>
/// The output name pattern ("{name}-{index:02}"); blank means the source name. Persisted as {"rawValue": "..."} like upstream's
/// synthesised Codable.
/// </summary>
[JsonConverter(typeof(MediaImageJson.RenamePatternConverter))]
public sealed record MediaImageRenamePattern
{
    public MediaImageRenamePattern(string rawValue = "") => RawValue = rawValue ?? "";

    /// <summary>The blank pattern: the source's own name.</summary>
    public static MediaImageRenamePattern Automatic { get; } = new();

    /// <summary>The pattern as stored; never null.</summary>
    public string RawValue { get; init; }

    /// <summary>
    /// The base name (no folder, no extension) for one output: the pattern with its tokens expanded and made safe as a Windows file
    /// name. See <see cref="MediaNaming.ExpandRenamePattern"/>. <paramref name="date"/> defaults to now; its UTC value is formatted.
    /// </summary>
    /// <param name="inputPath">The source file; its name is what {name} means.</param>
    /// <param name="index">1 based position in the batch, for {index} and {counter}.</param>
    /// <param name="size">The output size, for {width} and {height}.</param>
    /// <param name="format">The output format, for {format} and {ext}.</param>
    public string OutputBaseName(string inputPath, int index, SizeD size, MediaImageFormat format, DateTimeOffset? date = null) =>
        MediaNaming.ExpandRenamePattern(RawValue, inputPath, index, date ?? DateTimeOffset.UtcNow, size, format);
}

/// <summary>Everything the image converter needs for one run.</summary>
[JsonConverter(typeof(MediaImageJson.OptionsConverter))]
public sealed record MediaImageOptions
{
    private double _quality;
    private int _maxDimension;

    /// <param name="quality">0.1...1, 0.7 when not a number.</param>
    /// <param name="maxDimension">The legacy longest-side field; shares the 1...20,000 range with the resize mode.</param>
    /// <param name="resizeMode">The resize choice; when null it is the max side set by <paramref name="maxDimension"/>.</param>
    public MediaImageOptions(
        double quality,
        int maxDimension,
        MediaImageFormat format,
        bool stripMetadata,
        MediaImageResizeMode? resizeMode = null,
        MediaImageWatermark? watermark = null,
        MediaImageRenamePattern? renamePattern = null,
        MediaImageBackground background = MediaImageBackground.Transparent,
        bool preserveModificationDate = false)
    {
        Quality = quality;
        // Image profiles and their resize mode share one range. Keeping this legacy field on the video-oriented even/7680
        // sanitizer let the two persisted values silently disagree for large image exports.
        MaxDimension = maxDimension;
        Format = format;
        StripMetadata = stripMetadata;
        ResizeMode = resizeMode ?? MediaImageResizeMode.ForMaxDimension(MaxDimension);
        Watermark = watermark ?? MediaImageWatermark.Off;
        RenamePattern = renamePattern ?? MediaImageRenamePattern.Automatic;
        Background = background;
        PreserveModificationDate = preserveModificationDate;
    }

    public double Quality { get => _quality; init => _quality = MediaImageSupport.SanitizedQuality(value); }
    public int MaxDimension { get => _maxDimension; init => _maxDimension = MediaImageSupport.SanitizedImageDimension(value, 1600); }
    public MediaImageFormat Format { get; init; }
    public bool StripMetadata { get; init; }
    public MediaImageResizeMode ResizeMode { get; init; }
    public MediaImageWatermark Watermark { get; init; }
    public MediaImageRenamePattern RenamePattern { get; init; }
    public MediaImageBackground Background { get; init; }
    public bool PreserveModificationDate { get; init; }

    /// <summary>The name of the folder a batch is saved in when "save in a subfolder" is on (upstream "Converted").</summary>
    public const string OutputSubfolderName = "Converted";

    /// <summary>The converter's options as the settings hold them (the keys of upstream's @AppStorage block).</summary>
    public static MediaImageOptions Load(SettingsStore store)
    {
        var resize = new MediaImageResizeMode(
            MediaImageResizeKinds.Sanitized(store.GetString(DefaultsKey.MediaImageResizeKind, "maxDimension")),
            store.GetInt(DefaultsKey.MediaImageMaxDimension, 1600),
            store.GetInt(DefaultsKey.MediaImageResizeWidth, 1600),
            store.GetInt(DefaultsKey.MediaImageResizeHeight, 1200),
            MediaImageExactResizeModes.Sanitized(store.GetString(DefaultsKey.MediaImageExactResizeMode, "stretch")));
        var watermark = new MediaImageWatermark(
            MediaImageWatermarkKinds.Sanitized(store.GetString(DefaultsKey.MediaImageWatermarkKind, "off")),
            store.GetString(DefaultsKey.MediaImageWatermarkText),
            store.GetString(DefaultsKey.MediaImageWatermarkLogoPath),
            MediaImageWatermarkPositions.Sanitized(store.GetString(DefaultsKey.MediaImageWatermarkPosition, "bottomRight")),
            store.GetDouble(DefaultsKey.MediaImageWatermarkOpacity, 0.45),
            store.GetInt(DefaultsKey.MediaImageWatermarkMargin, 32),
            store.GetDouble(DefaultsKey.MediaImageWatermarkScale, 0.18));
        return new MediaImageOptions(
            store.GetDouble(DefaultsKey.MediaImageQuality, 0.72),
            store.GetInt(DefaultsKey.MediaImageMaxDimension, 1600),
            MediaImageFormats.Sanitized(store.GetString(DefaultsKey.MediaImageFormat, "jpeg")),
            store.Get(DefaultsKey.MediaImageStripMetadata, true),
            resize,
            watermark,
            new MediaImageRenamePattern(store.GetString(DefaultsKey.MediaImageRenamePattern)),
            MediaImageBackgrounds.Sanitized(store.GetString(DefaultsKey.MediaImageBackground, "transparent")),
            store.GetBool(DefaultsKey.MediaImagePreserveModificationDate));
    }

    /// <summary>Writes these options to the settings keys <see cref="Load"/> reads. The profile list and the save-in-subfolder switch are separate.</summary>
    public void Save(SettingsStore store)
    {
        store.Set(DefaultsKey.MediaImageQuality, Quality);
        store.Set(DefaultsKey.MediaImageMaxDimension, MaxDimension);
        store.Set(DefaultsKey.MediaImageFormat, Format.Raw());
        store.Set(DefaultsKey.MediaImageStripMetadata, StripMetadata);
        store.Set(DefaultsKey.MediaImageResizeKind, ResizeMode.Kind.Raw());
        store.Set(DefaultsKey.MediaImageResizeWidth, ResizeMode.Width);
        store.Set(DefaultsKey.MediaImageResizeHeight, ResizeMode.Height);
        store.Set(DefaultsKey.MediaImageExactResizeMode, ResizeMode.ExactMode.Raw());
        store.Set(DefaultsKey.MediaImageWatermarkKind, Watermark.Kind.Raw());
        store.Set(DefaultsKey.MediaImageWatermarkText, Watermark.Text);
        store.Set(DefaultsKey.MediaImageWatermarkLogoPath, Watermark.LogoPath);
        store.Set(DefaultsKey.MediaImageWatermarkPosition, Watermark.Position.Raw());
        store.Set(DefaultsKey.MediaImageWatermarkOpacity, Watermark.Opacity);
        store.Set(DefaultsKey.MediaImageWatermarkMargin, Watermark.Margin);
        store.Set(DefaultsKey.MediaImageWatermarkScale, Watermark.Scale);
        store.Set(DefaultsKey.MediaImageRenamePattern, RenamePattern.RawValue);
        store.Set(DefaultsKey.MediaImageBackground, Background.Raw());
        store.Set(DefaultsKey.MediaImagePreserveModificationDate, PreserveModificationDate);
    }

    /// <summary>Whether a batch goes into the "Converted" subfolder of the chosen folder.</summary>
    public static bool LoadSaveInSubfolder(SettingsStore store) => store.GetBool(DefaultsKey.MediaImageSaveInSubfolder);

    public static void SaveSaveInSubfolder(SettingsStore store, bool value) => store.Set(DefaultsKey.MediaImageSaveInSubfolder, value);
}

/// <summary>A named set of converter options. The id is what survives a rename.</summary>
[JsonConverter(typeof(MediaImageJson.ProfileConverter))]
public sealed record MediaImageProfile
{
    /// <param name="id">The profile's identity; a new upper case GUID when null (Swift's UUID().uuidString).</param>
    public MediaImageProfile(string? id, string name, MediaImageOptions options)
    {
        Id = id ?? Guid.NewGuid().ToString("D").ToUpperInvariant();
        Name = name ?? "";
        Options = options;
    }

    public string Id { get; init; }
    public string Name { get; init; }
    public MediaImageOptions Options { get; init; }

    /// <summary>The saved profiles, sanitised (blank names and repeated ids repaired). An unreadable setting is an empty list.</summary>
    public static IReadOnlyList<MediaImageProfile> LoadAll(SettingsStore store) =>
        MediaImageJson.TryParseProfiles(store.GetString(DefaultsKey.MediaImageProfiles, "[]"), out var profiles)
            ? MediaImageSupport.SanitizedProfiles(profiles)
            : [];

    /// <summary>Stores the list as the JSON array upstream keeps in the setting.</summary>
    public static void SaveAll(SettingsStore store, IEnumerable<MediaImageProfile> profiles) =>
        store.Set(DefaultsKey.MediaImageProfiles, MediaImageJson.SerializeProfiles(MediaImageSupport.SanitizedProfiles(profiles)));

    /// <summary>The id of the profile the picker shows as chosen; empty when none.</summary>
    public static string LoadSelectedId(SettingsStore store) => store.GetString(DefaultsKey.MediaImageSelectedProfileId);

    public static void SaveSelectedId(SettingsStore store, string id) => store.Set(DefaultsKey.MediaImageSelectedProfileId, id ?? "");
}
