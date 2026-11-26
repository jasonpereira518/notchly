// SPDX-License-Identifier: GPL-3.0-or-later
// No upstream counterpart: upstream's image converter gets its PDF from Quartz (MediaService.writePDF). Windows has no such call, so
// this writes the smallest valid PDF 1.4 that holds one picture: a single page the size of the image whose only content is the JPEG,
// stored as it is (DCTDecode), so the picture is neither re-encoded nor grown. The output is deterministic: no dates, no producer
// string, no random id, so the same JPEG always gives the same bytes.
using System.Globalization;
using System.Text;

namespace Notchly.Core.Media;

/// <summary>Width, height and colour component count read from a JPEG's frame header.</summary>
public readonly record struct JpegInfo(int Width, int Height, int Components);

public static class MediaPdfWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// Writes a one page PDF whose page is <paramref name="width"/> by <paramref name="height"/> units (one unit per pixel, so the
    /// page is the image's size at 72 dpi) and shows the JPEG over all of it.
    /// </summary>
    /// <param name="output">Where the PDF goes; written front to back, never seeked.</param>
    /// <param name="jpegData">A complete baseline or progressive JPEG file, embedded unchanged.</param>
    /// <param name="width">The JPEG's width in pixels.</param>
    /// <param name="height">The JPEG's height in pixels.</param>
    /// <param name="components">3 for colour (DeviceRGB) or 1 for grey (DeviceGray).</param>
    /// <exception cref="ArgumentException">The data is not a JPEG, or the component count is not 1 or 3.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The size is not positive.</exception>
    public static void Write(Stream output, ReadOnlySpan<byte> jpegData, int width, int height, int components = 3)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (components is not (1 or 3)) throw new ArgumentException("A JPEG for a PDF has 1 (grey) or 3 (colour) components.", nameof(components));
        if (jpegData.Length < 4 || jpegData[0] != 0xFF || jpegData[1] != 0xD8) throw new ArgumentException("The data is not a JPEG.", nameof(jpegData));

        var w = width.ToString(Invariant);
        var h = height.ToString(Invariant);
        var colorSpace = components == 1 ? "/DeviceGray" : "/DeviceRGB";
        var offsets = new long[6];
        long position = 0;

        void Put(ReadOnlySpan<byte> bytes)
        {
            output.Write(bytes);
            position += bytes.Length;
        }

        void PutText(string text) => Put(Encoding.ASCII.GetBytes(text));

        // The second line is a comment of bytes above 127, which tells file transfer tools that the file is binary.
        Put("%PDF-1.4\n"u8);
        Put([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);

        offsets[1] = position;
        PutText("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        offsets[2] = position;
        PutText("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");

        offsets[3] = position;
        PutText("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + w + " " + h + "] " +
                "/Resources << /XObject << /Im0 4 0 R >> /ProcSet [/PDF /ImageB /ImageC] >> /Contents 5 0 R >>\nendobj\n");

        offsets[4] = position;
        PutText("4 0 obj\n<< /Type /XObject /Subtype /Image /Width " + w + " /Height " + h + " /ColorSpace " + colorSpace +
                " /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpegData.Length.ToString(Invariant) + " >>\nstream\n");
        Put(jpegData);
        PutText("\nendstream\nendobj\n");

        var content = "q " + w + " 0 0 " + h + " 0 0 cm /Im0 Do Q\n";
        offsets[5] = position;
        PutText("5 0 obj\n<< /Length " + content.Length.ToString(Invariant) + " >>\nstream\n" + content + "endstream\nendobj\n");

        var xrefOffset = position;
        var xref = new StringBuilder("xref\n0 6\n0000000000 65535 f \n");
        for (var number = 1; number <= 5; number++)
        {
            // Each entry is exactly 20 bytes: ten digits, a space, five digits, a space, "n", a space and a line feed.
            xref.Append(offsets[number].ToString("D10", Invariant)).Append(" 00000 n \n");
        }
        xref.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n").Append(xrefOffset.ToString(Invariant)).Append("\n%%EOF\n");
        PutText(xref.ToString());
    }

    /// <summary>Reads the size from the JPEG itself, then writes it as <see cref="Write"/> does.</summary>
    /// <exception cref="ArgumentException">The data is not a JPEG whose frame header can be read, or it has neither 1 nor 3 components.</exception>
    public static void WriteJpeg(Stream output, ReadOnlySpan<byte> jpegData)
    {
        var info = JpegDimensions(jpegData) ?? throw new ArgumentException("The data is not a readable JPEG.", nameof(jpegData));
        Write(output, jpegData, info.Width, info.Height, info.Components);
    }

    /// <summary>
    /// The size and component count in a JPEG's start of frame marker (SOF0 to SOF15 except the table markers), found by walking the
    /// segments. Null when the data is not a JPEG, ends before a frame header, reaches the scan first, or declares no size.
    /// </summary>
    public static JpegInfo? JpegDimensions(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return null;
        var position = 2;
        while (position < data.Length)
        {
            // Segments start with 0xFF; any number of 0xFF fill bytes may come before the marker byte.
            if (data[position] != 0xFF) return null;
            while (position < data.Length && data[position] == 0xFF) position++;
            if (position >= data.Length) return null;
            var marker = data[position++];
            if (marker == 0x00 || marker == 0x01 || marker is >= 0xD0 and <= 0xD8) continue; // no length: stuffing, TEM, RSTn, SOI
            if (marker == 0xD9 || marker == 0xDA) return null; // EOI or the scan, before any frame header
            if (position + 2 > data.Length) return null;
            var length = (data[position] << 8) | data[position + 1];
            if (length < 2) return null;
            var isFrame = marker is >= 0xC0 and <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isFrame)
            {
                // length (2), precision (1), height (2), width (2), components (1)
                if (length < 8 || position + 8 > data.Length) return null;
                var height = (data[position + 3] << 8) | data[position + 4];
                var width = (data[position + 5] << 8) | data[position + 6];
                var components = data[position + 7];
                return width > 0 && height > 0 && components > 0 ? new JpegInfo(width, height, components) : null;
            }
            position += length;
        }
        return null;
    }
}
