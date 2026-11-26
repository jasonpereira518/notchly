// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: opens a picture file for the media tools the way upstream's ImageIO calls do (CGImageSource with the orientation applied):
// the size is read from the header first so a huge picture can be refused before it is decoded, and the camera's orientation turns the
// pixels upright. WIC decodes whatever Windows has a codec for (HEIC and WebP need the Store extensions, which are used when present).
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchly.App.MediaTools;

/// <summary>A picture ready to process: upright pixels, the metadata its file carried and the size on disk.</summary>
internal sealed record DecodedImage(BitmapSource Pixels, BitmapMetadata? Metadata, int Orientation, long FileBytes)
{
    public int Width => Pixels.PixelWidth;
    public int Height => Pixels.PixelHeight;
}

internal static class MediaImageSource
{
    /// <summary>The upright size of a picture file and its EXIF orientation, from the header alone; null when Windows cannot read it.</summary>
    public static (int Width, int Height, int Orientation)? Probe(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0];
            var orientation = OrientationOf(frame.Metadata as BitmapMetadata);
            var swap = orientation >= 5;
            return swap ? (frame.PixelHeight, frame.PixelWidth, orientation) : (frame.PixelWidth, frame.PixelHeight, orientation);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or COMException)
        {
            return null;
        }
    }

    /// <summary>The picture, decoded fully and turned upright; null when Windows cannot read it.</summary>
    public static DecodedImage? Decode(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var metadata = frame.Metadata as BitmapMetadata;
            var orientation = OrientationOf(metadata);
            BitmapSource pixels = Upright(frame, orientation);
            if (pixels.CanFreeze) pixels.Freeze();
            return new DecodedImage(pixels, metadata, orientation, bytes.LongLength);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or COMException)
        {
            return null;
        }
    }

    /// <summary>The EXIF orientation (1 to 8; 1 when absent or unreadable).</summary>
    public static int OrientationOf(BitmapMetadata? metadata)
    {
        if (metadata is null) return 1;
        foreach (var query in new[] { "System.Photo.Orientation", "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
        {
            try
            {
                if (metadata.GetQuery(query) is ushort value && value is >= 1 and <= 8) return value;
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or COMException) { }
        }
        return 1;
    }

    /// <summary>The pixels turned and flipped so the picture stands the way the camera meant (EXIF orientation 1 to 8).</summary>
    public static BitmapSource Upright(BitmapSource source, int orientation)
    {
        if (orientation is < 2 or > 8) return source;
        var transform = new TransformGroup();
        // Mirrored cases flip first, then turn clockwise.
        if (orientation is 2 or 4 or 5 or 7) transform.Children.Add(new ScaleTransform(orientation == 4 ? 1 : -1, orientation == 4 ? -1 : 1));
        var turn = orientation switch { 3 => 180, 5 => 270, 6 => 90, 7 => 90, 8 => 270, _ => 0 };
        if (turn != 0) transform.Children.Add(new RotateTransform(turn));
        return new TransformedBitmap(source, transform);
    }
}
