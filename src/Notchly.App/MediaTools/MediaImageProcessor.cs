// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the image half of upstream's MediaService (processImagesWork, makeProcessedImage, renderImage, drawWatermark, writeImage,
// writePDF) on WIC and WPF drawing. Every size, position and name decision is Core's (Notchly.Core.Media); this file decodes, draws and
// encodes. A picture is written to a hidden partial file and moved into place, so a failure or a cancel never leaves a broken file.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Media;
using Serilog;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Notchly.App.MediaTools;

/// <summary>How one picture of a batch went: where it was written (null when it failed) and why not.</summary>
internal sealed record ImageResult(string Input, string? Output, long OriginalBytes, long OutputBytes, string? Failure)
{
    public bool Succeeded => Output is not null;
}

internal static class MediaImageProcessor
{
    public const string Unreadable = "Windows could not read this picture.";
    public const string TooLarge = "This picture is too large to process.";
    public const string CannotWrite = "Windows cannot write this format on this PC.";

    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    /// <summary>Loads a watermark logo (at most 2,048 pixels on its longest side, as upstream), or null when it cannot be read.</summary>
    public static BitmapSource? LoadLogo(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var decoded = MediaImageSource.Decode(path);
        if (decoded is null) return null;
        var longest = Math.Max(decoded.Width, decoded.Height);
        if (longest <= 2048) return decoded.Pixels;
        var scaled = new TransformedBitmap(decoded.Pixels, new ScaleTransform(2048.0 / longest, 2048.0 / longest));
        scaled.Freeze();
        return scaled;
    }

    /// <summary>The picture resized, on its background and watermarked, as upstream's renderImage does. Must run on an STA thread.</summary>
    public static BitmapSource Render(BitmapSource source, MediaImageOptions options, BitmapSource? logo)
    {
        var sourceSize = new SizeD(source.PixelWidth, source.PixelHeight);
        var target = options.ResizeMode.TargetSize(sourceSize);
        var canvasWidth = Math.Max(1, (int)Math.Round(target.Width));
        var canvasHeight = Math.Max(1, (int)Math.Round(target.Height));
        var canvas = new SizeD(canvasWidth, canvasHeight);
        var forceOpaque = options.Format is MediaImageFormat.Jpeg or MediaImageFormat.Pdf;

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            var fill = options.Background switch
            {
                MediaImageBackground.White => Colors.White,
                MediaImageBackground.Black => Colors.Black,
                _ => forceOpaque ? Colors.White : (Color?)null,
            };
            if (fill is { } color) dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, canvasWidth, canvasHeight));
            var draw = MediaImageSupport.ImageDrawRect(sourceSize, canvas, options.ResizeMode);
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, canvasWidth, canvasHeight)));
            dc.DrawImage(source, new Rect(draw.X, draw.Y, draw.Width, draw.Height));
            dc.Pop();
            DrawWatermark(dc, options.Watermark, logo, canvas);
        }
        var bitmap = new RenderTargetBitmap(canvasWidth, canvasHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static FormattedText Text(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush, 1);

    /// <summary>Draws the watermark where Core's plan puts it: the logo at the opacity, the text white with a soft dark shadow.</summary>
    public static void DrawWatermark(DrawingContext dc, MediaImageWatermark watermark, BitmapSource? logo, SizeD canvas)
    {
        var plan = MediaImageSupport.PlanWatermark(watermark, canvas, logo is null ? null : new SizeD(logo.PixelWidth, logo.PixelHeight),
            (text, size) => { var measured = Text(text, size, Brushes.White); return new SizeD(measured.WidthIncludingTrailingWhitespace, measured.Height); });
        if (plan is not { } p) return;
        if (p.HasLogo && logo is not null)
        {
            dc.PushOpacity(p.Opacity);
            dc.DrawImage(logo, new Rect(p.LogoRect.X, p.LogoRect.Y, p.LogoRect.Width, p.LogoRect.Height));
            dc.Pop();
        }
        if (!p.HasText) return;
        var origin = new Point(p.TextRect.X, p.TextRect.Y);
        var shadow = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * p.ShadowAlpha), 0, 0, 0));
        // WPF has no cheap blur on a drawing context: two offset dark copies stand in for the shadow.
        dc.DrawText(Text(p.Text, p.FontSize, shadow), new Point(origin.X, origin.Y + 1.5));
        dc.DrawText(Text(p.Text, p.FontSize, shadow), new Point(origin.X + 0.5, origin.Y + 1));
        dc.DrawText(Text(p.Text, p.FontSize, new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * p.Opacity), 255, 255, 255))), origin);
    }

    /// <summary>Encodes the picture in the chosen format (JPEG, PNG or PDF here; HEIC goes through <see cref="EncodeHeicAsync"/>).</summary>
    public static byte[] Encode(BitmapSource image, MediaImageOptions options, BitmapMetadata? metadata)
    {
        var quality = MediaImageSupport.SanitizedQuality(options.Quality);
        if (options.Format == MediaImageFormat.Pdf)
        {
            var jpeg = EncodeFrame(new JpegBitmapEncoder { QualityLevel = Level(quality) }, image, null);
            var info = MediaPdfWriter.JpegDimensions(jpeg) ?? throw new InvalidOperationException("The encoded picture is not a JPEG.");
            using var pdf = new MemoryStream();
            MediaPdfWriter.Write(pdf, jpeg, info.Width, info.Height, info.Components);
            return pdf.ToArray();
        }
        System.Windows.Media.Imaging.BitmapEncoder encoder = options.Format == MediaImageFormat.Png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = Level(quality) };
        var kept = options.StripMetadata ? null : UprightMetadata(metadata);
        if (kept is not null)
        {
            try { return EncodeFrame(encoder, image, kept); }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or IOException or System.Runtime.InteropServices.COMException)
            {
                // Metadata from one format does not always fit another: the picture matters more than its tags.
                Log.Debug(e, "Media: the picture's metadata could not be kept");
                encoder = options.Format == MediaImageFormat.Png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = Level(quality) };
            }
        }
        return EncodeFrame(encoder, image, null);
    }

    private static int Level(double quality) => Math.Clamp((int)Math.Round(quality * 100), 10, 100);

    private static byte[] EncodeFrame(System.Windows.Media.Imaging.BitmapEncoder encoder, BitmapSource image, BitmapMetadata? metadata)
    {
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image, null, metadata, null));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>The source's tags with the orientation reset (the pixels are already upright), or null when there is nothing to keep.</summary>
    private static BitmapMetadata? UprightMetadata(BitmapMetadata? metadata)
    {
        if (metadata is null) return null;
        try
        {
            var copy = metadata.Clone();
            try { copy.SetQuery("/app1/ifd/{ushort=274}", (ushort)1); }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) { }
            return copy;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Encodes as HEIC with the HEIF image extension; null when Windows cannot (no extension, or the picture is refused).</summary>
    public static async Task<byte[]?> EncodeHeicAsync(BitmapSource image, double quality)
    {
        if (!MediaCapabilities.HeicEncoderAvailable) return null;
        try
        {
            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
            converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
            using var software = SoftwareBitmap.CreateCopyFromBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(pixels),
                BitmapPixelFormat.Bgra8, converted.PixelWidth, converted.PixelHeight, BitmapAlphaMode.Straight);
            using var stream = new InMemoryRandomAccessStream();
            var properties = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue((float)MediaImageSupport.SanitizedQuality(quality), Windows.Foundation.PropertyType.Single) };
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.HeifEncoderId, stream, properties);
            encoder.SetSoftwareBitmap(software);
            await encoder.FlushAsync();
            var bytes = new byte[stream.Size];
            stream.Seek(0);
            using var reader = new DataReader(stream);
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch (Exception e)
        {
            Log.Warning(e, "Media: HEIC encoding failed");
            return null;
        }
    }

    /// <summary>
    /// Processes a batch one picture at a time and writes each to <paramref name="outputDirectory"/> (or its "Converted" folder).
    /// One failing picture never stops the rest. Reports the fraction done.
    /// </summary>
    public static Task<IReadOnlyList<ImageResult>> RunAsync(IReadOnlyList<string> inputs, string outputDirectory, MediaImageOptions options,
        bool saveInSubfolder, IProgress<double>? progress, CancellationToken cancel) =>
        StaRunner.Run<IReadOnlyList<ImageResult>>(() =>
        {
            var results = new List<ImageResult>();
            var directory = MediaNaming.ImageOutputDirectory(outputDirectory, saveInSubfolder);
            var logo = options.Watermark.UsesLogo ? LoadLogo(options.Watermark.LogoPath) : null;
            var reserved = new List<string>();
            for (var i = 0; i < inputs.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report((double)i / inputs.Count);
                var result = ProcessOne(inputs[i], i + 1, directory, options, logo, reserved, cancel);
                if (result.Output is not null) reserved.Add(result.Output);
                results.Add(result);
            }
            progress?.Report(1);
            return results;
        });

    private static ImageResult ProcessOne(string input, int index, string directory, MediaImageOptions options, BitmapSource? logo,
        List<string> reserved, CancellationToken cancel)
    {
        long original = 0;
        try { original = new FileInfo(input).Length; } catch (IOException) { }
        var staged = "";
        try
        {
            if (MediaImageSource.Probe(input) is not { } probe) return new ImageResult(input, null, original, 0, Unreadable);
            var sourceSize = new SizeD(probe.Width, probe.Height);
            if (!MediaImageSupport.ImageRenderSizeIsSafe(sourceSize) || !MediaImageSupport.ImageRenderSizeIsSafe(options.ResizeMode.TargetSize(sourceSize)))
                return new ImageResult(input, null, original, 0, TooLarge);
            if (MediaImageSource.Decode(input) is not { } decoded) return new ImageResult(input, null, original, 0, Unreadable);
            cancel.ThrowIfCancellationRequested();
            var rendered = Render(decoded.Pixels, options, logo);
            cancel.ThrowIfCancellationRequested();

            byte[]? bytes;
            if (options.Format == MediaImageFormat.Heic) bytes = EncodeHeicAsync(rendered, options.Quality).GetAwaiter().GetResult();
            else bytes = Encode(rendered, options, decoded.Metadata);
            if (bytes is null) return new ImageResult(input, null, original, 0, CannotWrite);

            Directory.CreateDirectory(directory);
            var output = MediaNaming.ImageOutputPath(input, directory, options, index, new SizeD(rendered.PixelWidth, rendered.PixelHeight),
                p => File.Exists(p) || Directory.Exists(p), reserved);
            staged = MediaNaming.TemporaryOutputPath(output, Guid.NewGuid());
            File.WriteAllBytes(staged, bytes);
            File.Move(staged, output, false);
            staged = "";
            if (options.PreserveModificationDate)
            {
                try { File.SetLastWriteTime(output, File.GetLastWriteTime(input)); } catch (IOException) { }
            }
            return new ImageResult(input, output, original, bytes.LongLength, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            Log.Warning(e, "Media: {Input} could not be processed", input);
            return new ImageResult(input, null, original, 0, e is IOException or UnauthorizedAccessException ? "The result could not be saved here." : Unreadable);
        }
        finally
        {
            if (staged.Length > 0) { try { File.Delete(staged); } catch (IOException) { } }
        }
    }
}
