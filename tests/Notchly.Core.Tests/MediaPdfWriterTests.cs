// SPDX-License-Identifier: GPL-3.0-or-later
// Checks of MediaPdfWriter (no upstream counterpart). A small reader in this file walks the output the way a PDF viewer does: the
// startxref pointer, the cross reference table, every offset it lists, the page size, the stream lengths and the embedded JPEG.
using System.Text;
using System.Text.RegularExpressions;
using Notchly.Core.Media;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaPdfWriterTests
{
    // MARK: Fixtures

    /// <summary>A JPEG shaped file: SOI, a JFIF segment, optionally a DHT, the frame header, a scan header, entropy data, EOI.</summary>
    private static byte[] FakeJpeg(int width, int height, int components = 3, byte frameMarker = 0xC0, bool withTable = false, int payload = 300)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        bytes.AddRange([0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00]);
        if (withTable) bytes.AddRange([0xFF, 0xC4, 0x00, 0x05, 0x00, 0x01, 0x02]);
        var frameLength = 8 + 3 * components;
        bytes.AddRange([0xFF, frameMarker, (byte)(frameLength >> 8), (byte)frameLength, 0x08,
            (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components]);
        for (var c = 0; c < components; c++) bytes.AddRange([(byte)(c + 1), 0x11, 0x00]);
        var scanLength = 6 + 2 * components;
        bytes.AddRange([0xFF, 0xDA, (byte)(scanLength >> 8), (byte)scanLength, (byte)components]);
        for (var c = 0; c < components; c++) bytes.AddRange([(byte)(c + 1), 0x00]);
        bytes.AddRange([0x00, 0x3F, 0x00]);
        // Entropy coded data that looks like the PDF syntax around it: it must be carried by length, never by scanning.
        bytes.AddRange(Encoding.ASCII.GetBytes("endstream endobj %%EOF xref startxref "));
        for (var i = 0; i < payload; i++) bytes.Add((byte)(i * 31 % 251));
        bytes.AddRange([0xFF, 0xD9]);
        return [.. bytes];
    }

    private static byte[] Pdf(byte[] jpeg, int width, int height, int components = 3)
    {
        using var stream = new MemoryStream();
        MediaPdfWriter.Write(stream, jpeg, width, height, components);
        return stream.ToArray();
    }

    /// <summary>Bytes to text one to one, so an index in the text is an index in the file.</summary>
    private static string Text(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private sealed record XrefEntry(int Number, long Offset, int Generation, bool InUse);

    private sealed class Parsed
    {
        public required string Text { get; init; }
        public required long StartXref { get; init; }
        public required int Size { get; init; }
        public required List<XrefEntry> Entries { get; init; }
    }

    /// <summary>Reads the file backwards from its last startxref, as a viewer does.</summary>
    private static Parsed Parse(byte[] pdf)
    {
        var text = Text(pdf);
        Assert.EndsWith("%%EOF\n", text);
        var pointer = text.LastIndexOf("startxref\n", StringComparison.Ordinal);
        Assert.True(pointer > 0);
        var after = pointer + "startxref\n".Length;
        var startXref = long.Parse(text[after..text.IndexOf('\n', after)]);

        Assert.Equal("xref\n", text.Substring((int)startXref, 5));
        var header = Regex.Match(text[((int)startXref + 5)..], @"^(\d+) (\d+)\n");
        Assert.True(header.Success);
        var first = int.Parse(header.Groups[1].Value);
        var count = int.Parse(header.Groups[2].Value);
        var entriesStart = (int)startXref + 5 + header.Length;
        var entries = new List<XrefEntry>();
        for (var i = 0; i < count; i++)
        {
            var line = text.Substring(entriesStart + i * 20, 20);
            Assert.Matches(@"^\d{10} \d{5} [nf] \n$", line);
            entries.Add(new XrefEntry(first + i, long.Parse(line[..10]), int.Parse(line.Substring(11, 5)), line[17] == 'n'));
        }
        var trailerStart = entriesStart + count * 20;
        Assert.StartsWith("trailer\n", text[trailerStart..]);
        var size = int.Parse(Regex.Match(text[trailerStart..], @"/Size (\d+)").Groups[1].Value);
        return new Parsed { Text = text, StartXref = startXref, Size = size, Entries = entries };
    }

    /// <summary>The text of one object, from "N 0 obj" to its "endobj", found through the cross reference table.</summary>
    private static string ObjectText(Parsed parsed, int number)
    {
        var entry = parsed.Entries.Single(e => e.Number == number);
        var start = (int)entry.Offset;
        var end = parsed.Text.IndexOf("endobj", start, StringComparison.Ordinal);
        return parsed.Text[start..(end + "endobj".Length)];
    }

    // MARK: Structure

    [Fact]
    public void TheFileStartsWithTheHeaderAndABinaryComment()
    {
        var pdf = Pdf(FakeJpeg(8, 6), 8, 6);
        Assert.Equal("%PDF-1.4\n", Text(pdf)[..9]);
        Assert.Equal((byte)'%', pdf[9]);
        Assert.True(pdf[10] > 127 && pdf[11] > 127 && pdf[12] > 127 && pdf[13] > 127);
        Assert.Equal((byte)'\n', pdf[14]);
    }

    [Fact]
    public void TheFileEndsWithTheEofMarkerAndAStartxrefPointer()
    {
        var parsed = Parse(Pdf(FakeJpeg(8, 6), 8, 6));
        Assert.True(parsed.StartXref > 0);
        Assert.EndsWith("startxref\n" + parsed.StartXref + "\n%%EOF\n", parsed.Text);
    }

    [Fact]
    public void EveryCrossReferenceOffsetPointsAtItsObject()
    {
        var parsed = Parse(Pdf(FakeJpeg(640, 480), 640, 480));
        Assert.Equal(6, parsed.Size);
        Assert.Equal(6, parsed.Entries.Count);
        Assert.Equal(new XrefEntry(0, 0, 65535, false), parsed.Entries[0]);
        foreach (var entry in parsed.Entries.Skip(1))
        {
            Assert.True(entry.InUse);
            Assert.Equal(0, entry.Generation);
            Assert.Equal($"{entry.Number} 0 obj\n", parsed.Text.Substring((int)entry.Offset, $"{entry.Number} 0 obj\n".Length));
        }
        Assert.Equal(parsed.Entries.Skip(1).Select(e => e.Offset).Order().ToList(), parsed.Entries.Skip(1).Select(e => e.Offset).ToList());
        Assert.Equal(parsed.Entries.Count - 1, parsed.Entries.Skip(1).Select(e => e.Offset).Distinct().Count());
    }

    [Fact]
    public void TheCrossReferenceTableStartsWhereStartxrefSays()
    {
        var parsed = Parse(Pdf(FakeJpeg(8, 6), 8, 6));
        Assert.StartsWith("xref\n0 6\n0000000000 65535 f \n", parsed.Text[(int)parsed.StartXref..]);
    }

    [Fact]
    public void EveryObjectIsClosedBeforeTheNextOneStarts()
    {
        var parsed = Parse(Pdf(FakeJpeg(8, 6), 8, 6));
        var offsets = parsed.Entries.Skip(1).Select(e => e.Offset).Append(parsed.StartXref).ToList();
        for (var i = 0; i < offsets.Count - 1; i++)
        {
            var slice = parsed.Text[(int)offsets[i]..(int)offsets[i + 1]];
            Assert.EndsWith("endobj\n", slice);
        }
    }

    [Fact]
    public void TheCatalogPointsAtThePagesAndThePagesAtThePage()
    {
        var parsed = Parse(Pdf(FakeJpeg(8, 6), 8, 6));
        Assert.Contains("/Type /Catalog", ObjectText(parsed, 1));
        Assert.Contains("/Pages 2 0 R", ObjectText(parsed, 1));
        Assert.Contains("/Type /Pages", ObjectText(parsed, 2));
        Assert.Contains("/Kids [3 0 R]", ObjectText(parsed, 2));
        Assert.Contains("/Count 1", ObjectText(parsed, 2));
        Assert.Contains("/Root 1 0 R", parsed.Text[(int)parsed.StartXref..]);
    }

    [Theory]
    [InlineData(640, 480)]
    [InlineData(1, 1)]
    [InlineData(9000, 100)]
    [InlineData(65535, 65535)]
    public void ThePageIsTheSizeOfTheImage(int width, int height)
    {
        var parsed = Parse(Pdf(FakeJpeg(Math.Min(width, 65535), Math.Min(height, 65535)), width, height));
        var page = ObjectText(parsed, 3);
        Assert.Contains("/Type /Page ", page);
        Assert.Contains($"/MediaBox [0 0 {width} {height}]", page);
        Assert.Contains("/Parent 2 0 R", page);
        Assert.Contains("/Contents 5 0 R", page);
        Assert.Contains("/XObject << /Im0 4 0 R >>", page);
    }

    [Fact]
    public void TheImageObjectDescribesAnEightBitDctColourImage()
    {
        var parsed = Parse(Pdf(FakeJpeg(640, 480), 640, 480));
        var image = ObjectText(parsed, 4);
        Assert.Contains("/Type /XObject", image);
        Assert.Contains("/Subtype /Image", image);
        Assert.Contains("/Width 640", image);
        Assert.Contains("/Height 480", image);
        Assert.Contains("/ColorSpace /DeviceRGB", image);
        Assert.Contains("/BitsPerComponent 8", image);
        Assert.Contains("/Filter /DCTDecode", image);
    }

    [Fact]
    public void AGreyImageUsesTheGreyColourSpace()
    {
        var parsed = Parse(Pdf(FakeJpeg(32, 32, components: 1), 32, 32, components: 1));
        var image = ObjectText(parsed, 4);
        Assert.Contains("/ColorSpace /DeviceGray", image);
        Assert.DoesNotContain("DeviceRGB", image);
    }

    [Fact]
    public void TheImageStreamLengthIsExactAndTheJpegIsEmbeddedUnchanged()
    {
        var jpeg = FakeJpeg(640, 480, payload: 5000);
        var pdf = Pdf(jpeg, 640, 480);
        var parsed = Parse(pdf);
        var entry = parsed.Entries.Single(e => e.Number == 4);
        var length = int.Parse(Regex.Match(parsed.Text[(int)entry.Offset..], @"/Length (\d+)").Groups[1].Value);
        Assert.Equal(jpeg.Length, length);
        var streamStart = parsed.Text.IndexOf("stream\n", (int)entry.Offset, StringComparison.Ordinal) + "stream\n".Length;
        Assert.Equal(jpeg, pdf[streamStart..(streamStart + length)]);
        Assert.Equal("\nendstream\nendobj\n", parsed.Text.Substring(streamStart + length, "\nendstream\nendobj\n".Length));
    }

    [Fact]
    public void TheContentStreamDrawsTheImageOverThePageAndItsLengthIsExact()
    {
        var pdf = Pdf(FakeJpeg(640, 480), 640, 480);
        var parsed = Parse(pdf);
        var entry = parsed.Entries.Single(e => e.Number == 5);
        var length = int.Parse(Regex.Match(parsed.Text[(int)entry.Offset..], @"/Length (\d+)").Groups[1].Value);
        var streamStart = parsed.Text.IndexOf("stream\n", (int)entry.Offset, StringComparison.Ordinal) + "stream\n".Length;
        var content = parsed.Text.Substring(streamStart, length);
        Assert.Equal("q 640 0 0 480 0 0 cm /Im0 Do Q\n", content);
        Assert.Equal("endstream\nendobj\n", parsed.Text.Substring(streamStart + length, "endstream\nendobj\n".Length));
    }

    [Fact]
    public void ThePdfSyntaxInsideTheJpegDoesNotConfuseTheStructure()
    {
        // FakeJpeg carries "endstream endobj %%EOF xref startxref" in its data; the table and trailer must still be found at the end.
        var parsed = Parse(Pdf(FakeJpeg(8, 6), 8, 6));
        Assert.Single(Regex.Matches(parsed.Text[(int)parsed.StartXref..], "startxref"));
        Assert.Equal(6, parsed.Entries.Count);
    }

    [Fact]
    public void TheOutputIsDeterministic()
    {
        var jpeg = FakeJpeg(64, 48);
        Assert.Equal(Pdf(jpeg, 64, 48), Pdf(jpeg, 64, 48));
    }

    [Fact]
    public void TheOutputCarriesNoDatesOrProducerStrings()
    {
        var text = Text(Pdf(FakeJpeg(64, 48), 64, 48));
        Assert.DoesNotContain("/CreationDate", text);
        Assert.DoesNotContain("/ModDate", text);
        Assert.DoesNotContain("/Producer", text);
        Assert.DoesNotContain("/ID", text);
    }

    [Fact]
    public void ADifferentImageGivesDifferentOffsetsButTheSameShape()
    {
        var small = Parse(Pdf(FakeJpeg(8, 6, payload: 10), 8, 6));
        var big = Parse(Pdf(FakeJpeg(8, 6, payload: 9000), 8, 6));
        Assert.Equal(small.Entries[1].Offset, big.Entries[1].Offset);
        Assert.Equal(small.Entries[4].Offset, big.Entries[4].Offset);
        Assert.True(big.Entries[5].Offset > small.Entries[5].Offset);
        Assert.True(big.StartXref > small.StartXref);
    }

    [Fact]
    public void WritingNeverSeeksTheStream()
    {
        var jpeg = FakeJpeg(8, 6);
        using var inner = new MemoryStream();
        using var forward = new ForwardOnlyStream(inner);
        MediaPdfWriter.Write(forward, jpeg, 8, 6);
        Assert.Equal(Pdf(jpeg, 8, 6), inner.ToArray());
    }

    [Fact]
    public void WritingAppendsAfterWhatTheStreamAlreadyHolds()
    {
        var jpeg = FakeJpeg(8, 6);
        using var stream = new MemoryStream();
        stream.Write("PREFIX"u8);
        MediaPdfWriter.Write(stream, jpeg, 8, 6);
        var bytes = stream.ToArray();
        Assert.Equal("PREFIX", Text(bytes)[..6]);
        Assert.Equal(Pdf(jpeg, 8, 6), bytes[6..]);
    }

    // MARK: Arguments

    [Fact]
    public void ADataBlockThatIsNotAJpegIsRefused()
    {
        using var stream = new MemoryStream();
        Assert.Throws<ArgumentException>(() => MediaPdfWriter.Write(stream, "not a jpeg"u8.ToArray(), 8, 6));
        Assert.Throws<ArgumentException>(() => MediaPdfWriter.Write(stream, [], 8, 6));
        Assert.Throws<ArgumentException>(() => MediaPdfWriter.Write(stream, [0xFF, 0xD8], 8, 6));
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(0, 6)]
    [InlineData(8, 0)]
    [InlineData(-1, 6)]
    [InlineData(8, -1)]
    public void ASizeThatIsNotPositiveIsRefused(int width, int height)
    {
        using var stream = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaPdfWriter.Write(stream, FakeJpeg(8, 6), width, height));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void OnlyGreyAndColourComponentCountsAreAccepted(int components)
    {
        using var stream = new MemoryStream();
        Assert.Throws<ArgumentException>(() => MediaPdfWriter.Write(stream, FakeJpeg(8, 6), 8, 6, components));
    }

    [Fact]
    public void ANullStreamIsRefused() =>
        Assert.Throws<ArgumentNullException>(() => MediaPdfWriter.Write(null!, FakeJpeg(8, 6), 8, 6));

    [Fact]
    public void WriteJpegReadsTheSizeFromTheJpegItself()
    {
        var jpeg = FakeJpeg(321, 123);
        using var stream = new MemoryStream();
        MediaPdfWriter.WriteJpeg(stream, jpeg);
        Assert.Equal(Pdf(jpeg, 321, 123), stream.ToArray());
        Assert.Contains("/MediaBox [0 0 321 123]", Text(stream.ToArray()));
    }

    [Fact]
    public void WriteJpegUsesTheGreySpaceOfAGreyJpeg()
    {
        using var stream = new MemoryStream();
        MediaPdfWriter.WriteJpeg(stream, FakeJpeg(16, 16, components: 1));
        Assert.Contains("/DeviceGray", Text(stream.ToArray()));
    }

    [Fact]
    public void WriteJpegRefusesWhatItCannotRead()
    {
        using var stream = new MemoryStream();
        Assert.Throws<ArgumentException>(() => MediaPdfWriter.WriteJpeg(stream, "nope"u8.ToArray()));
        Assert.Throws<ArgumentException>(() => MediaPdfWriter.WriteJpeg(stream, FakeJpeg(8, 6, components: 4)));
    }

    // MARK: JpegDimensions

    [Fact]
    public void ABaselineJpegReportsItsSizeAndComponents() =>
        Assert.Equal(new JpegInfo(640, 480, 3), MediaPdfWriter.JpegDimensions(FakeJpeg(640, 480)));

    [Fact]
    public void AGreyJpegReportsOneComponent() =>
        Assert.Equal(new JpegInfo(100, 50, 1), MediaPdfWriter.JpegDimensions(FakeJpeg(100, 50, components: 1)));

    [Fact]
    public void ACmykJpegReportsFourComponents() =>
        Assert.Equal(new JpegInfo(100, 50, 4), MediaPdfWriter.JpegDimensions(FakeJpeg(100, 50, components: 4)));

    [Theory]
    [InlineData((byte)0xC0)]
    [InlineData((byte)0xC1)]
    [InlineData((byte)0xC2)]
    [InlineData((byte)0xC3)]
    [InlineData((byte)0xC5)]
    [InlineData((byte)0xC7)]
    [InlineData((byte)0xC9)]
    [InlineData((byte)0xCB)]
    [InlineData((byte)0xCD)]
    [InlineData((byte)0xCF)]
    public void EveryStartOfFrameMarkerIsRecognised(byte marker) =>
        Assert.Equal(new JpegInfo(1234, 567, 3), MediaPdfWriter.JpegDimensions(FakeJpeg(1234, 567, frameMarker: marker)));

    [Fact]
    public void ATableBeforeTheFrameHeaderIsSkippedNotMistakenForOne() =>
        Assert.Equal(new JpegInfo(800, 600, 3), MediaPdfWriter.JpegDimensions(FakeJpeg(800, 600, withTable: true)));

    [Fact]
    public void SizesAboveTheByteRangeAreReadFromBothBytes() =>
        Assert.Equal(new JpegInfo(40_000, 30_000, 3), MediaPdfWriter.JpegDimensions(FakeJpeg(40_000, 30_000)));

    [Fact]
    public void FillBytesBeforeAMarkerAreSkipped()
    {
        var jpeg = FakeJpeg(64, 48).ToList();
        jpeg.InsertRange(2, [0xFF, 0xFF, 0xFF]);
        Assert.Equal(new JpegInfo(64, 48, 3), MediaPdfWriter.JpegDimensions(jpeg.ToArray()));
    }

    [Fact]
    public void AStandaloneMarkerHasNoLengthToSkip()
    {
        var jpeg = FakeJpeg(64, 48).ToList();
        jpeg.InsertRange(2, [0xFF, 0xD0, 0xFF, 0x01]);
        Assert.Equal(new JpegInfo(64, 48, 3), MediaPdfWriter.JpegDimensions(jpeg.ToArray()));
    }

    [Fact]
    public void ADataBlockThatIsNotAJpegHasNoDimensions()
    {
        Assert.Null(MediaPdfWriter.JpegDimensions([]));
        Assert.Null(MediaPdfWriter.JpegDimensions([0xFF]));
        Assert.Null(MediaPdfWriter.JpegDimensions([0xFF, 0xD8]));
        Assert.Null(MediaPdfWriter.JpegDimensions("\u0089PNG\r\n\u001a\n"u8.ToArray()));
        Assert.Null(MediaPdfWriter.JpegDimensions("GIF89a......"u8.ToArray()));
        Assert.Null(MediaPdfWriter.JpegDimensions("plain text that is long enough"u8.ToArray()));
    }

    [Fact]
    public void AJpegCutBeforeItsFrameHeaderHasNoDimensions()
    {
        var jpeg = FakeJpeg(640, 480);
        var frame = Array.IndexOf(jpeg, (byte)0xC0);
        for (var cut = 2; cut < frame + 9; cut++) Assert.Null(MediaPdfWriter.JpegDimensions(jpeg[..cut]));
        Assert.Equal(new JpegInfo(640, 480, 3), MediaPdfWriter.JpegDimensions(jpeg[..(frame + 9)]));
    }

    [Fact]
    public void AScanBeforeAnyFrameHeaderStopsTheSearch()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x10, 0x00, 0x10, 0x03];
        Assert.Null(MediaPdfWriter.JpegDimensions(jpeg));
    }

    [Fact]
    public void AnEndOfImageBeforeAnyFrameHeaderStopsTheSearch() =>
        Assert.Null(MediaPdfWriter.JpegDimensions([0xFF, 0xD8, 0xFF, 0xD9, 0x00, 0x00]));

    [Fact]
    public void ASegmentWithANonsenseLengthStopsTheSearch()
    {
        Assert.Null(MediaPdfWriter.JpegDimensions([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x01, 0x00, 0x00]));
        Assert.Null(MediaPdfWriter.JpegDimensions([0xFF, 0xD8, 0xFF, 0xE0, 0x7F, 0xFF, 0x00, 0x00]));
    }

    [Fact]
    public void AFrameHeaderDeclaringNoSizeIsRejected()
    {
        Assert.Null(MediaPdfWriter.JpegDimensions(FakeJpeg(0, 480)));
        Assert.Null(MediaPdfWriter.JpegDimensions(FakeJpeg(640, 0)));
    }

    [Fact]
    public void GarbageNeverThrows()
    {
        var random = new Random(7);
        for (var round = 0; round < 500; round++)
        {
            var data = new byte[random.Next(0, 80)];
            random.NextBytes(data);
            if (data.Length > 2 && round % 2 == 0) { data[0] = 0xFF; data[1] = 0xD8; }
            _ = MediaPdfWriter.JpegDimensions(data);
        }
    }

    // MARK: A stream that refuses to seek

    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
    }
}
