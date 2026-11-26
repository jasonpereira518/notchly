// SPDX-License-Identifier: GPL-3.0-or-later
// The JSON of the image profiles, matching the Codable output of upstream Sources/Vorssaint/Services/Media/MediaSupport.swift
// (property names and order, the raw string values, MediaImageRenamePattern as {"rawValue": ...}) so a profile list exported by the
// macOS app loads here and the other way round. Deliberate change: reading is tolerant everywhere. Upstream's synthesised decoders
// throw (and the whole list is then dropped) for a missing key or a value of the wrong type; here a missing, mistyped or unknown
// value takes its default, a non-object entry in the list is skipped, and only text that is not a JSON array at all is refused.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Notchly.Core.Media;

public static class MediaImageJson
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Reads a stored profile list. False (and an empty list) when the text is not a JSON array; entries that are not objects are
    /// skipped and the fields of an object that are missing or invalid take their defaults. The result is not yet sanitised.
    /// </summary>
    public static bool TryParseProfiles(string? raw, out List<MediaImageProfile> profiles)
    {
        profiles = [];
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.Object) profiles.Add(ReadProfile(element));
            }
            return true;
        }
        catch (JsonException)
        {
            profiles = [];
            return false;
        }
    }

    /// <summary>The JSON array of the profiles, in upstream's property order.</summary>
    public static string SerializeProfiles(IEnumerable<MediaImageProfile> profiles) =>
        Write(writer =>
        {
            writer.WriteStartArray();
            foreach (var profile in profiles) WriteProfile(writer, profile);
            writer.WriteEndArray();
        });

    /// <summary>One set of options as JSON.</summary>
    public static string SerializeOptions(MediaImageOptions options) => Write(writer => WriteOptions(writer, options));

    /// <summary>One set of options from JSON; defaults for anything missing, and the defaults themselves for text that is not an object.</summary>
    public static MediaImageOptions ParseOptions(string? raw)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                using var document = JsonDocument.Parse(raw);
                return ReadOptions(document.RootElement);
            }
        }
        catch (JsonException)
        {
        }
        return ReadOptions(default);
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions)) body(writer);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // MARK: Reading

    internal static MediaImageProfile ReadProfile(JsonElement element) =>
        new(Str(element, "id", ""), Str(element, "name", ""), ReadOptions(Child(element, "options")));

    internal static MediaImageOptions ReadOptions(JsonElement element)
    {
        var maxDimension = Int(element, "maxDimension", 1600);
        // A missing resize mode follows the legacy max side, exactly like upstream's initialiser.
        var resize = Child(element, "resizeMode") is { ValueKind: JsonValueKind.Object } resizeElement ? ReadResizeMode(resizeElement) : null;
        return new MediaImageOptions(
            Num(element, "quality", 0.72),
            maxDimension,
            MediaImageFormats.Sanitized(Str(element, "format", "jpeg")),
            Bool(element, "stripMetadata", true),
            resize,
            ReadWatermark(Child(element, "watermark")),
            ReadRenamePattern(Child(element, "renamePattern")),
            MediaImageBackgrounds.Sanitized(Str(element, "background", "transparent")),
            Bool(element, "preserveModificationDate", false));
    }

    internal static MediaImageResizeMode ReadResizeMode(JsonElement element) => new(
        MediaImageResizeKinds.Sanitized(Str(element, "kind", "maxDimension")),
        Int(element, "maxDimension", 1600),
        Int(element, "width", 1600),
        Int(element, "height", 1200),
        MediaImageExactResizeModes.Sanitized(Str(element, "exactMode", "stretch")));

    internal static MediaImageWatermark ReadWatermark(JsonElement element) => new(
        MediaImageWatermarkKinds.Sanitized(Str(element, "kind", "off")),
        Str(element, "text", ""),
        Str(element, "logoPath", ""),
        MediaImageWatermarkPositions.Sanitized(Str(element, "position", "bottomRight")),
        Num(element, "opacity", 0.45),
        Int(element, "margin", 32),
        Num(element, "scale", 0.18));

    /// <summary>{"rawValue": "..."}; a bare string is accepted too.</summary>
    internal static MediaImageRenamePattern ReadRenamePattern(JsonElement element) =>
        element.ValueKind == JsonValueKind.String
            ? new MediaImageRenamePattern(element.GetString() ?? "")
            : new MediaImageRenamePattern(Str(element, "rawValue", ""));

    // MARK: Writing

    internal static void WriteProfile(Utf8JsonWriter writer, MediaImageProfile profile)
    {
        writer.WriteStartObject();
        writer.WriteString("id", profile.Id);
        writer.WriteString("name", profile.Name);
        writer.WritePropertyName("options");
        WriteOptions(writer, profile.Options);
        writer.WriteEndObject();
    }

    internal static void WriteOptions(Utf8JsonWriter writer, MediaImageOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("quality", options.Quality);
        writer.WriteNumber("maxDimension", options.MaxDimension);
        writer.WriteString("format", options.Format.Raw());
        writer.WriteBoolean("stripMetadata", options.StripMetadata);
        writer.WritePropertyName("resizeMode");
        WriteResizeMode(writer, options.ResizeMode);
        writer.WritePropertyName("watermark");
        WriteWatermark(writer, options.Watermark);
        writer.WritePropertyName("renamePattern");
        WriteRenamePattern(writer, options.RenamePattern);
        writer.WriteString("background", options.Background.Raw());
        writer.WriteBoolean("preserveModificationDate", options.PreserveModificationDate);
        writer.WriteEndObject();
    }

    internal static void WriteResizeMode(Utf8JsonWriter writer, MediaImageResizeMode mode)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", mode.Kind.Raw());
        writer.WriteNumber("maxDimension", mode.MaxDimension);
        writer.WriteNumber("width", mode.Width);
        writer.WriteNumber("height", mode.Height);
        writer.WriteString("exactMode", mode.ExactMode.Raw());
        writer.WriteEndObject();
    }

    internal static void WriteWatermark(Utf8JsonWriter writer, MediaImageWatermark watermark)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", watermark.Kind.Raw());
        writer.WriteString("text", watermark.Text);
        writer.WriteString("logoPath", watermark.LogoPath);
        writer.WriteString("position", watermark.Position.Raw());
        writer.WriteNumber("opacity", watermark.Opacity);
        writer.WriteNumber("margin", watermark.Margin);
        writer.WriteNumber("scale", watermark.Scale);
        writer.WriteEndObject();
    }

    internal static void WriteRenamePattern(Utf8JsonWriter writer, MediaImageRenamePattern pattern)
    {
        writer.WriteStartObject();
        writer.WriteString("rawValue", pattern.RawValue);
        writer.WriteEndObject();
    }

    // MARK: Tolerant field readers

    private static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string Str(JsonElement element, string name, string fallback)
    {
        var value = Child(element, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;
    }

    private static bool Bool(JsonElement element, string name, bool fallback)
    {
        var value = Child(element, name);
        return value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => fallback };
    }

    private static double Num(JsonElement element, string name, double fallback)
    {
        var value = Child(element, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : fallback;
    }

    /// <summary>A whole number; a number written with a zero fraction ("1600.0") counts, anything else takes the fallback.</summary>
    private static int Int(JsonElement element, string name, int fallback)
    {
        var value = Child(element, name);
        if (value.ValueKind != JsonValueKind.Number) return fallback;
        if (value.TryGetInt32(out var whole)) return whole;
        return value.TryGetDouble(out var number) && double.IsFinite(number) && number == Math.Floor(number)
            && number >= int.MinValue && number <= int.MaxValue
            ? (int)number
            : fallback;
    }

    // MARK: Converters, so JsonSerializer reads and writes the same JSON

    internal abstract class ElementConverter<T> : JsonConverter<T> where T : class
    {
        protected abstract T Parse(JsonElement element);
        protected abstract void Emit(Utf8JsonWriter writer, T value);

        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            return Parse(document.RootElement);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => Emit(writer, value);
    }

    internal sealed class ResizeModeConverter : ElementConverter<MediaImageResizeMode>
    {
        protected override MediaImageResizeMode Parse(JsonElement element) => ReadResizeMode(element);
        protected override void Emit(Utf8JsonWriter writer, MediaImageResizeMode value) => WriteResizeMode(writer, value);
    }

    internal sealed class WatermarkConverter : ElementConverter<MediaImageWatermark>
    {
        protected override MediaImageWatermark Parse(JsonElement element) => ReadWatermark(element);
        protected override void Emit(Utf8JsonWriter writer, MediaImageWatermark value) => WriteWatermark(writer, value);
    }

    internal sealed class RenamePatternConverter : ElementConverter<MediaImageRenamePattern>
    {
        protected override MediaImageRenamePattern Parse(JsonElement element) => ReadRenamePattern(element);
        protected override void Emit(Utf8JsonWriter writer, MediaImageRenamePattern value) => WriteRenamePattern(writer, value);
    }

    internal sealed class OptionsConverter : ElementConverter<MediaImageOptions>
    {
        protected override MediaImageOptions Parse(JsonElement element) => ReadOptions(element);
        protected override void Emit(Utf8JsonWriter writer, MediaImageOptions value) => WriteOptions(writer, value);
    }

    internal sealed class ProfileConverter : ElementConverter<MediaImageProfile>
    {
        protected override MediaImageProfile Parse(JsonElement element) => ReadProfile(element);
        protected override void Emit(Utf8JsonWriter writer, MediaImageProfile value) => WriteProfile(writer, value);
    }
}
