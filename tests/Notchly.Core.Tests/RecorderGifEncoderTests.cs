// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for the recorder's GIF encoder (upstream Sources/Vorssaint/Services/Recorder/RecorderGIFWriter.swift, RecorderFastGIFWriter.swift,
// RecorderGIFCodec.c; ports of upstream Tests/RecorderGIFWriterTests.swift and RecorderFastGIFWriterTests.swift). Upstream decodes with
// ImageIO. There is no decoder in the box here, so this file carries a small independent one (LZW decode, frame composition with
// disposal and transparency, delays, loop count) and every encoder test reads the file back through it.
using Notchly.Core.Recorder;
using Xunit;

namespace Notchly.Core.Tests;

// MARK: - A tiny independent GIF decoder

internal sealed class DecodedGifFrame
{
    public int Left, Top, Width, Height, DelayCentiseconds, Disposal;
    public int TransparentIndex = -1;
    public bool HasLocalTable;
    public int TableEntries, MinimumCodeSize;
    public byte[] Indices = Array.Empty<byte>();
    /// <summary>The whole canvas after this frame was drawn, BGRA, opaque where something was drawn.</summary>
    public byte[] Canvas = Array.Empty<byte>();
    public bool CoversCanvas(int width, int height) => Left == 0 && Top == 0 && Width == width && Height == height;
}

internal sealed class DecodedGif
{
    public string Signature = "";
    public int Width, Height;
    public int LoopCount = -1;
    public int GlobalEntries;
    public bool Terminated;
    public List<DecodedGifFrame> Frames = new();
    public long TotalCentiseconds => Frames.Sum(f => (long)f.DelayCentiseconds);
}

internal static class GifTestDecoder
{
    public static DecodedGif Decode(byte[] data)
    {
        var gif = new DecodedGif();
        var o = 0;
        int Byte() => o < data.Length ? data[o++] : throw new InvalidDataException("truncated GIF");
        int Word() => Byte() | Byte() << 8;
        byte[] Take(int n)
        {
            if (o + n > data.Length) throw new InvalidDataException("truncated GIF");
            var r = data[o..(o + n)];
            o += n;
            return r;
        }
        byte[] SubBlocks()
        {
            var all = new List<byte>();
            while (true)
            {
                var n = Byte();
                if (n == 0) return all.ToArray();
                all.AddRange(Take(n));
            }
        }

        gif.Signature = System.Text.Encoding.ASCII.GetString(Take(6));
        gif.Width = Word();
        gif.Height = Word();
        var flags = Byte();
        Byte(); // background
        Byte(); // aspect
        byte[]? global = null;
        if ((flags & 0x80) != 0)
        {
            gif.GlobalEntries = 1 << ((flags & 7) + 1);
            global = Take(gif.GlobalEntries * 3);
        }

        var canvas = new byte[gif.Width * gif.Height * 4];
        byte[]? beforeDraw = null;
        DecodedGifFrame? last = null;
        int pendingDelay = 0, pendingDisposal = 0, pendingTransparent = -1;
        while (true)
        {
            var introducer = Byte();
            if (introducer == 0x3B)
            {
                gif.Terminated = o == data.Length;
                return gif;
            }
            if (introducer == 0x21)
            {
                var label = Byte();
                if (label == 0xF9)
                {
                    Assert.Equal(4, Byte());
                    var packed = Byte();
                    pendingDisposal = packed >> 2 & 7;
                    pendingDelay = Word();
                    var index = Byte();
                    pendingTransparent = (packed & 1) != 0 ? index : -1;
                    Assert.Equal(0, Byte());
                }
                else if (label == 0xFF)
                {
                    var n = Byte();
                    var id = System.Text.Encoding.ASCII.GetString(Take(n));
                    var payload = SubBlocks();
                    if (id == "NETSCAPE2.0" && payload.Length == 3 && payload[0] == 1) gif.LoopCount = payload[1] | payload[2] << 8;
                }
                else SubBlocks();
                continue;
            }
            if (introducer != 0x2C) throw new InvalidDataException($"unknown block 0x{introducer:X2} at {o - 1}");

            // Whatever the previous picture asked for happens before this one is drawn.
            if (last is not null) ApplyDisposal(canvas, beforeDraw, gif, last);
            var frame = new DecodedGifFrame
            {
                Left = Word(), Top = Word(), Width = Word(), Height = Word(),
                DelayCentiseconds = pendingDelay, Disposal = pendingDisposal, TransparentIndex = pendingTransparent,
            };
            var local = Byte();
            var table = global;
            if ((local & 0x80) != 0)
            {
                frame.HasLocalTable = true;
                frame.TableEntries = 1 << ((local & 7) + 1);
                table = Take(frame.TableEntries * 3);
            }
            else frame.TableEntries = gif.GlobalEntries;
            Assert.NotNull(table);
            Assert.True(frame.Left + frame.Width <= gif.Width && frame.Top + frame.Height <= gif.Height, "a picture lies inside the canvas");
            frame.MinimumCodeSize = Byte();
            frame.Indices = LzwDecode(SubBlocks(), frame.MinimumCodeSize, frame.Width * frame.Height);
            beforeDraw = frame.Disposal == 3 ? (byte[])canvas.Clone() : null;
            for (var y = 0; y < frame.Height; y++)
            {
                for (var x = 0; x < frame.Width; x++)
                {
                    int index = frame.Indices[y * frame.Width + x];
                    if (index == frame.TransparentIndex) continue;
                    var p = ((frame.Top + y) * gif.Width + frame.Left + x) * 4;
                    canvas[p] = table![index * 3 + 2];
                    canvas[p + 1] = table[index * 3 + 1];
                    canvas[p + 2] = table[index * 3];
                    canvas[p + 3] = 255;
                }
            }
            frame.Canvas = (byte[])canvas.Clone();
            gif.Frames.Add(frame);
            last = frame;
            pendingDelay = 0;
            pendingDisposal = 0;
            pendingTransparent = -1;
        }
    }

    private static void ApplyDisposal(byte[] canvas, byte[]? before, DecodedGif gif, DecodedGifFrame frame)
    {
        if (frame.Disposal == 2)
        {
            for (var y = 0; y < frame.Height; y++)
                Array.Clear(canvas, ((frame.Top + y) * gif.Width + frame.Left) * 4, frame.Width * 4);
        }
        else if (frame.Disposal == 3 && before is not null) Array.Copy(before, canvas, canvas.Length);
    }

    /// <summary>Textbook GIF LZW: the code size grows when the table reaches 2^size, the table stops at 4096 entries.</summary>
    public static byte[] LzwDecode(byte[] data, int minimumCodeSize, int expected)
    {
        var output = new byte[expected];
        var count = 0;
        int clear = 1 << minimumCodeSize, end = clear + 1;
        var prefix = new int[4096];
        var suffix = new byte[4096];
        var length = new int[4096];
        for (var i = 0; i < clear; i++) { suffix[i] = (byte)i; length[i] = 1; prefix[i] = -1; }
        var size = minimumCodeSize + 1;
        var next = end + 1;
        var previous = -1;
        long bits = 0;
        var have = 0;
        var position = 0;
        var scratch = new byte[4097];

        int Write(int code)
        {
            var n = length[code];
            var c = code;
            for (var i = n - 1; i >= 0; i--) { scratch[i] = suffix[c]; c = prefix[c]; }
            if (count + n > expected) throw new InvalidDataException("LZW produced more pixels than the picture holds");
            Array.Copy(scratch, 0, output, count, n);
            count += n;
            return scratch[0];
        }

        while (true)
        {
            while (have < size)
            {
                if (position >= data.Length) goto done;
                bits |= (long)data[position++] << have;
                have += 8;
            }
            var code = (int)(bits & ((1 << size) - 1));
            bits >>= size;
            have -= size;
            if (code == clear)
            {
                size = minimumCodeSize + 1;
                next = end + 1;
                previous = -1;
                continue;
            }
            if (code == end) break;
            if (previous < 0)
            {
                Assert.True(code < clear, "the first code after a clear is a literal");
                Write(code);
                previous = code;
                continue;
            }
            int first;
            if (code < next)
            {
                first = Write(code);
            }
            else if (code == next)
            {
                // The code the encoder has just defined: the previous string followed by its own first pixel.
                var firstOfPrevious = FirstOf(previous, prefix);
                if (next < 4096)
                {
                    prefix[next] = previous;
                    suffix[next] = (byte)firstOfPrevious;
                    length[next] = length[previous] + 1;
                    next++;
                }
                first = Write(code);
                if (next == 1 << size && size < 12) size++;
                previous = code;
                continue;
            }
            else throw new InvalidDataException("LZW code beyond the table");
            if (next < 4096)
            {
                prefix[next] = previous;
                suffix[next] = (byte)first;
                length[next] = length[previous] + 1;
                next++;
            }
            if (next == 1 << size && size < 12) size++;
            previous = code;
        }
        done:
        if (count != expected) throw new InvalidDataException($"LZW produced {count} of {expected} pixels");
        return output;
    }

    private static int FirstOf(int code, int[] prefix)
    {
        while (prefix[code] >= 0) code = prefix[code];
        return code;
    }
}

// MARK: - Test pictures

internal static class GifTestPictures
{
    /// <summary>An opaque BGRA picture, top row first, from a colour function (0xRRGGBB).</summary>
    public static byte[] Make(int width, int height, Func<int, int, int> colour, int stride = 0)
    {
        stride = stride == 0 ? width * 4 : stride;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var c = colour(x, y);
                var p = y * stride + x * 4;
                pixels[p] = (byte)c;
                pixels[p + 1] = (byte)(c >> 8);
                pixels[p + 2] = (byte)(c >> 16);
                pixels[p + 3] = 255;
            }
        }
        return pixels;
    }

    public static byte[] Solid(int width, int height, int rgb) => Make(width, height, (_, _) => rgb);

    /// <summary>The colour at a pixel of a canvas the decoder or <see cref="Make"/> produced, as 0xRRGGBB.</summary>
    public static int At(byte[] bgra, int width, int x, int y, int stride = 0)
    {
        stride = stride == 0 ? width * 4 : stride;
        var p = y * stride + x * 4;
        return bgra[p + 2] << 16 | bgra[p + 1] << 8 | bgra[p];
    }

    /// <summary>The largest per-channel difference between two pictures of the same size; -1 when a decoded pixel was never drawn.</summary>
    public static int MaxError(byte[] expected, byte[] decoded, int width, int height)
    {
        var worst = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = (y * width + x) * 4;
                if (decoded[p + 3] != 255) return -1;
                for (var c = 0; c < 3; c++) worst = Math.Max(worst, Math.Abs(expected[p + c] - decoded[p + c]));
            }
        }
        return worst;
    }

    /// <summary>Well separated colours: at least 36 levels apart in some channel, so a lookup cell never confuses two of them.</summary>
    public static int[] Separated(int count)
    {
        var colours = new List<int>();
        for (var r = 0; r < 8 && colours.Count < count; r++)
            for (var g = 0; g < 8 && colours.Count < count; g++)
                for (var b = 0; b < 8 && colours.Count < count; b++)
                    colours.Add(r * 36 << 16 | g * 36 << 8 | b * 36);
        return colours.ToArray();
    }

    /// <summary>A picture whose pixels cycle through the colours, so every one is sampled and exactly <paramref name="colours"/> long.</summary>
    public static byte[] Cycling(int width, int height, int[] colours, int offset = 0) =>
        Make(width, height, (x, y) => colours[(y * width + x + offset) % colours.Length]);
}

internal sealed class WriteOnlyStream : Stream
{
    public readonly MemoryStream Inner = new();
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Inner.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => Inner.Write(buffer);
}

// MARK: - Tests

public class RecorderGifEncoderTests
{
    private static byte[] Encode(IEnumerable<byte[]> frames, int width, int height, int fps = 12, GifEncoderOptions? options = null)
    {
        var stream = new MemoryStream();
        using (var encoder = new GifEncoder(stream, fps, options))
        {
            foreach (var frame in frames) encoder.AddFrame(frame, width, height, width * 4);
            encoder.Finish();
        }
        return stream.ToArray();
    }

    private static void AssertExact(byte[][] sources, DecodedGif gif, int width, int height)
    {
        Assert.Equal(sources.Length, gif.Frames.Count);
        for (var i = 0; i < sources.Length; i++)
            Assert.Equal(0, GifTestPictures.MaxError(sources[i], gif.Frames[i].Canvas, width, height));
    }

    // MARK: The decoder itself

    [Fact]
    public void TheTestDecoderReadsTheWellKnownTenByTenSampleFromTheGifWalkthrough()
    {
        // The worked example of "What's in a GIF" (Flickinger): 10 x 10, four colours, hand compressed by a third party encoder.
        var bytes = Convert.FromHexString(
            "474946383961" + "0A000A00" + "910000" + "FFFFFF" + "FF0000" + "0000FF" + "000000" + "21F9040000000000"
            + "2C000000000A000A0000" + "02168C2D99872A1CDC33A00275EC95FAA8DE608C04914C0100" + "3B");
        var gif = GifTestDecoder.Decode(bytes);
        Assert.Equal((10, 10), (gif.Width, gif.Height));
        var expected = new[]
        {
            "1111122222", "1111122222", "1111122222", "1110000222", "1110000222",
            "2220000111", "2220000111", "2222211111", "2222211111", "2222211111",
        };
        Assert.Equal(string.Concat(expected), string.Concat(gif.Frames[0].Indices.Select(i => (char)('0' + i))));
    }

    // MARK: Container

    [Fact]
    public void TheFileIsGif89aWithTheCanvasSizeAndATrailer()
    {
        var data = Encode(new[] { GifTestPictures.Solid(40, 30, 0x123456) }, 40, 30);
        var gif = GifTestDecoder.Decode(data);
        Assert.Equal("GIF89a", gif.Signature);
        Assert.Equal(40, gif.Width);
        Assert.Equal(30, gif.Height);
        Assert.True(gif.Terminated);
        Assert.Equal(0x3B, data[^1]);
    }

    [Fact]
    public void TheFileCarriesTheInfiniteNetscapeLoopBlock()
    {
        var data = Encode(new[] { GifTestPictures.Solid(8, 8, 0xFF0000) }, 8, 8);
        var block = new byte[] { 0x21, 0xFF, 11 }.Concat("NETSCAPE2.0"u8.ToArray()).Concat(new byte[] { 3, 1, 0, 0, 0 }).ToArray();
        Assert.True(data.AsSpan().IndexOf(block) > 0);
        Assert.Equal(0, GifTestDecoder.Decode(data).LoopCount);
    }

    [Fact]
    public void AFileWrittenWithoutLoopsHasNoLoopBlock()
    {
        var data = Encode(new[] { GifTestPictures.Solid(8, 8, 0xFF0000) }, 8, 8, options: new GifEncoderOptions { Loops = false });
        Assert.True(data.AsSpan().IndexOf("NETSCAPE2.0"u8) < 0);
        Assert.Equal(-1, GifTestDecoder.Decode(data).LoopCount);
        Assert.True(GifTestDecoder.Decode(data).Terminated);
    }

    [Fact]
    public void TheLoopBlockFollowsTheGlobalTableAndPrecedesTheFirstPicture()
    {
        var data = Encode(new[] { GifTestPictures.Solid(8, 8, 0xFF0000) }, 8, 8);
        var loop = data.AsSpan().IndexOf(new byte[] { 0x21, 0xFF, 11 });
        var picture = data.AsSpan().IndexOf(new byte[] { 0x21, 0xF9, 4 });
        Assert.True(loop is > 13 && picture > loop);
        Assert.Equal(0x80 | 0x70 | 1, data[10]);
    }

    [Fact]
    public void EveryPictureHasADisposalOfOneAndATransparentLastEntry()
    {
        var colours = GifTestPictures.Separated(20);
        var gif = GifTestDecoder.Decode(Encode(new[]
        {
            GifTestPictures.Cycling(20, 20, colours), GifTestPictures.Cycling(20, 20, colours, 3),
        }, 20, 20));
        foreach (var frame in gif.Frames)
        {
            Assert.Equal(1, frame.Disposal);
            Assert.Equal(32 - 1, frame.TransparentIndex);
        }
    }

    // MARK: Table sizes

    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 4)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(7, 8)]
    [InlineData(8, 16)]
    [InlineData(15, 16)]
    [InlineData(16, 32)]
    [InlineData(31, 32)]
    [InlineData(100, 128)]
    [InlineData(127, 128)]
    [InlineData(128, 256)]
    [InlineData(255, 256)]
    public void ThePaletteIsAPowerOfTwoOfAtLeastFourWithARoomForTransparent(int colours, int entries)
    {
        var palette = GifTestPictures.Separated(colours);
        var picture = GifTestPictures.Cycling(32, 32, palette);
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, 32, 32));
        Assert.Equal(entries, gif.GlobalEntries);
        Assert.Equal(entries - 1, gif.Frames[0].TransparentIndex);
        Assert.Equal(Math.Max(2, (int)Math.Log2(entries)), gif.Frames[0].MinimumCodeSize);
        Assert.Equal(0, GifTestPictures.MaxError(picture, gif.Frames[0].Canvas, 32, 32));
    }

    [Fact]
    public void ATwoColourPictureNeedsOnlyAFourEntryTableAndATwoBitCode()
    {
        var picture = GifTestPictures.Make(16, 16, (x, _) => x < 8 ? 0x000000 : 0xFFFFFF);
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, 16, 16));
        Assert.Equal(4, gif.GlobalEntries);
        Assert.Equal(2, gif.Frames[0].MinimumCodeSize);
        Assert.Equal(3, gif.Frames[0].TransparentIndex);
    }

    [Fact]
    public void AOneColourPictureStillGetsATableWithTwoColours()
    {
        var picture = GifTestPictures.Solid(16, 16, 0x336699);
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, 16, 16));
        Assert.Equal(4, gif.GlobalEntries);
        Assert.Equal(0, GifTestPictures.MaxError(picture, gif.Frames[0].Canvas, 16, 16));
    }

    // MARK: Round trips

    [Fact]
    public void ThirtyTwoColoursRoundTripExactly()
    {
        var picture = GifTestPictures.Cycling(24, 24, GifTestPictures.Separated(32));
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, 24, 24));
        AssertExact(new[] { picture }, gif, 24, 24);
    }

    [Fact]
    public void ThePaletteHoldsAllTwoHundredFiftyFiveColours()
    {
        var colours = GifTestPictures.Separated(255);
        var picture = GifTestPictures.Cycling(64, 64, colours);
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, 64, 64));
        AssertExact(new[] { picture }, gif, 64, 64);
        var seen = new HashSet<int>();
        for (var y = 0; y < 64; y++)
            for (var x = 0; x < 64; x++) seen.Add(GifTestPictures.At(gif.Frames[0].Canvas, 64, x, y));
        Assert.Equal(255, seen.Count);
    }

    [Fact]
    public void AMovingSquareRoundTripsExactlyAndCompactly()
    {
        const int w = 48, h = 32;
        var frames = Enumerable.Range(0, 12)
            .Select(i => GifTestPictures.Make(w, h, (x, y) => x >= i * 3 && x < i * 3 + 6 && y >= 8 && y < 14 ? 0xFF0000 : 0x0000FF))
            .ToArray();
        var gif = GifTestDecoder.Decode(Encode(frames, w, h));
        AssertExact(frames, gif, w, h);
        Assert.True(gif.Frames[0].CoversCanvas(w, h));
        foreach (var frame in gif.Frames.Skip(1))
        {
            // The square leaves three columns and enters three more: the rectangle is that band, six rows tall.
            Assert.True(frame.Width <= 9 && frame.Height == 6, $"{frame.Width}x{frame.Height}");
        }
    }

    [Fact]
    public void ADeltaRectangleIsTheBoundingBoxOfWhatChanged()
    {
        const int w = 40, h = 40;
        var a = GifTestPictures.Solid(w, h, 0x00FF00);
        var b = GifTestPictures.Make(w, h, (x, y) => (x == 5 && y == 7) || (x == 30 && y == 22) ? 0xFF0000 : 0x00FF00);
        var gif = GifTestDecoder.Decode(Encode(new[] { a, b }, w, h));
        var delta = gif.Frames[1];
        Assert.Equal((5, 7, 26, 16), (delta.Left, delta.Top, delta.Width, delta.Height));
        AssertExact(new[] { a, b }, gif, w, h);
    }

    [Fact]
    public void UnchangedPixelsInsideTheRectangleAreTransparent()
    {
        const int w = 20, h = 20;
        var a = GifTestPictures.Solid(w, h, 0x00FF00);
        var b = GifTestPictures.Make(w, h, (x, y) => (x == 2 && y == 2) || (x == 6 && y == 6) ? 0xFF0000 : 0x00FF00);
        var gif = GifTestDecoder.Decode(Encode(new[] { a, b }, w, h));
        var delta = gif.Frames[1];
        var transparent = delta.TransparentIndex;
        Assert.Equal(delta.Width * delta.Height - 2, delta.Indices.Count(i => i == transparent));
    }

    [Fact]
    public void AnIdenticalPictureIsAOneByOneTransparentUpdate()
    {
        const int w = 24, h = 24;
        var a = GifTestPictures.Cycling(w, h, GifTestPictures.Separated(6));
        var gif = GifTestDecoder.Decode(Encode(new[] { a, a, a }, w, h));
        foreach (var frame in gif.Frames.Skip(1))
        {
            Assert.Equal((0, 0, 1, 1), (frame.Left, frame.Top, frame.Width, frame.Height));
            Assert.Equal(new[] { (byte)frame.TransparentIndex }, frame.Indices);
        }
        AssertExact(new[] { a, a, a }, gif, w, h);
    }

    [Fact]
    public void TheLastRowAndColumnChangingStillRoundTrips()
    {
        const int w = 17, h = 13;
        var a = GifTestPictures.Solid(w, h, 0x202020);
        var b = GifTestPictures.Make(w, h, (x, y) => x == w - 1 && y == h - 1 ? 0xFFFFFF : 0x202020);
        var gif = GifTestDecoder.Decode(Encode(new[] { a, b }, w, h));
        Assert.Equal((w - 1, h - 1, 1, 1), (gif.Frames[1].Left, gif.Frames[1].Top, gif.Frames[1].Width, gif.Frames[1].Height));
        AssertExact(new[] { a, b }, gif, w, h);
    }

    [Fact]
    public void ARowOfPaddingAfterEachRowIsIgnored()
    {
        const int w = 10, h = 6, stride = w * 4 + 12;
        var padded = GifTestPictures.Make(w, h, (x, y) => (x + y) % 2 == 0 ? 0xFF8800 : 0x0088FF, stride);
        var plain = GifTestPictures.Make(w, h, (x, y) => (x + y) % 2 == 0 ? 0xFF8800 : 0x0088FF);
        var stream = new MemoryStream();
        using (var encoder = new GifEncoder(stream, 12))
        {
            encoder.AddFrame(padded, w, h, stride);
            encoder.Finish();
        }
        AssertExact(new[] { plain }, GifTestDecoder.Decode(stream.ToArray()), w, h);
    }

    [Fact]
    public void AlphaIsIgnoredBecauseARecordingIsOpaque()
    {
        var picture = GifTestPictures.Solid(8, 8, 0x808080);
        for (var i = 3; i < picture.Length; i += 4) picture[i] = 17;
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, 8, 8));
        Assert.Equal(0x808080, GifTestPictures.At(gif.Frames[0].Canvas, 8, 3, 3));
        Assert.Equal(255, gif.Frames[0].Canvas[3]);
    }

    [Fact]
    public void ATallNarrowAndAWidePictureBothRoundTrip()
    {
        foreach (var (w, h) in new[] { (1, 300), (300, 1), (2, 2), (1, 1) })
        {
            var pictures = new[]
            {
                GifTestPictures.Make(w, h, (x, y) => (x + y) % 3 == 0 ? 0xFF0000 : 0x00FF00),
                GifTestPictures.Make(w, h, (x, y) => (x + y) % 3 == 1 ? 0xFF0000 : 0x00FF00),
            };
            AssertExact(pictures, GifTestDecoder.Decode(Encode(pictures, w, h)), w, h);
        }
    }

    [Fact]
    public void NoisyDataBeyondFourThousandCodesRoundTripsThroughTheLzwTableReset()
    {
        // 200 x 200 of 40 colours in a pseudo random order: the table fills many times over.
        var colours = GifTestPictures.Separated(40);
        var seed = 12345u;
        var picture = GifTestPictures.Make(200, 200, (_, _) =>
        {
            seed = seed * 1664525u + 1013904223u;
            return colours[(int)(seed >> 16) % colours.Length];
        });
        AssertExact(new[] { picture }, GifTestDecoder.Decode(Encode(new[] { picture }, 200, 200)), 200, 200);
    }

    [Fact]
    public void LongRunsOfOneColourCompressAndRoundTrip()
    {
        var picture = GifTestPictures.Solid(512, 512, 0x445566);
        var data = Encode(new[] { picture }, 512, 512);
        Assert.True(data.Length < 4000, $"{data.Length} bytes");
        AssertExact(new[] { picture }, GifTestDecoder.Decode(data), 512, 512);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void LzwRoundTripsRandomIndicesAtEveryMinimumCodeSize(int minimumCodeSize)
    {
        var random = new Random(minimumCodeSize * 31);
        var alphabet = 1 << minimumCodeSize;
        foreach (var length in new[] { 1, 2, 3, 100, 5000, 70000 })
        {
            var pixels = new byte[length];
            for (var i = 0; i < length; i++) pixels[i] = (byte)random.Next(alphabet);
            var buffer = new GifByteBuffer();
            GifLzw.Compress(pixels, minimumCodeSize, buffer);
            var data = buffer.ToArray();
            Assert.Equal(minimumCodeSize, data[0]);
            Assert.Equal(0, data[^1]);
            // Skip the code size byte, collect the sub-blocks.
            var body = new List<byte>();
            var o = 1;
            while (data[o] != 0)
            {
                Assert.True(data[o] <= 255);
                body.AddRange(data[(o + 1)..(o + 1 + data[o])]);
                o += 1 + data[o];
            }
            Assert.Equal(pixels, GifTestDecoder.LzwDecode(body.ToArray(), minimumCodeSize, length));
        }
    }

    [Fact]
    public void LzwOfAnEmptyPictureStillTerminates()
    {
        var buffer = new GifByteBuffer();
        GifLzw.Compress(ReadOnlySpan<byte>.Empty, 2, buffer);
        var data = buffer.ToArray();
        Assert.Equal(2, data[0]);
        Assert.Equal(0, data[^1]);
    }

    [Fact]
    public void LzwRejectsACodeSizeOutsideTwoToEight()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GifLzw.Compress(new byte[4], 1, new GifByteBuffer()));
        Assert.Throws<ArgumentOutOfRangeException>(() => GifLzw.Compress(new byte[4], 9, new GifByteBuffer()));
    }

    // MARK: More than 255 colours

    [Fact]
    public void ARichPictureIsQuantisedWithinTheQuantiserError()
    {
        const int w = 96, h = 96;
        // A smooth gradient of 9216 different colours.
        var picture = GifTestPictures.Make(w, h, (x, y) => (x * 255 / (w - 1)) << 16 | (y * 255 / (h - 1)) << 8 | ((x + y) * 255 / (w + h - 2)));
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, w, h));
        Assert.Equal(256, gif.GlobalEntries);
        var error = GifTestPictures.MaxError(picture, gif.Frames[0].Canvas, w, h);
        Assert.InRange(error, 0, 31);
    }

    [Fact]
    public void ARichPictureUsesNoMoreThanTwoHundredFiftyFiveColours()
    {
        const int w = 96, h = 96;
        var picture = GifTestPictures.Make(w, h, (x, y) => x * 2 << 16 | y * 2 << 8 | (x * y) % 256);
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, w, h));
        var used = new HashSet<int>();
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) used.Add(GifTestPictures.At(gif.Frames[0].Canvas, w, x, y));
        Assert.InRange(used.Count, 2, 255);
    }

    [Fact]
    public void ARandomNoisePictureStaysWithinTheLookupError()
    {
        const int w = 64, h = 64;
        var random = new Random(7);
        var picture = GifTestPictures.Make(w, h, (_, _) => random.Next(0x1000000));
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, w, h));
        var sum = 0L;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var p = (y * w + x) * 4;
                sum += Math.Abs(picture[p] - gif.Frames[0].Canvas[p]) + Math.Abs(picture[p + 1] - gif.Frames[0].Canvas[p + 1])
                       + Math.Abs(picture[p + 2] - gif.Frames[0].Canvas[p + 2]);
            }
        // Noise is the worst case for 255 colours; the mean error per channel must stay modest.
        Assert.True(sum / (w * h * 3.0) < 40, $"{sum / (w * h * 3.0)}");
    }

    [Fact]
    public void ARichClipDecodesEveryFrameWithinTheQuantiserError()
    {
        const int w = 64, h = 48;
        var frames = Enumerable.Range(0, 20).Select(i => GifTestPictures.Make(w, h, (x, y) =>
            Math.Min(255, x * 4 + i * 3) << 16 | Math.Min(255, y * 5) << 8 | ((x + y + i * 7) * 3) % 256)).ToArray();
        var gif = GifTestDecoder.Decode(Encode(frames, w, h));
        Assert.Equal(20, gif.Frames.Count);
        for (var i = 0; i < frames.Length; i++)
            Assert.InRange(GifTestPictures.MaxError(frames[i], gif.Frames[i].Canvas, w, h), 0, 64);
    }

    // MARK: The "far from its colour" rule

    /// <summary>
    /// A 512 x 512 picture of 32 pixel blocks cycling through the colours, with one pixel at (0, 0) of its own colour. The sample grid
    /// of a picture that size takes only odd coordinates, so that pixel is never sampled and the palette is exactly the block colours.
    /// </summary>
    private static byte[] Detail(int[] blockColours, int pixelRgb) => GifTestPictures.Make(512, 512, (x, y) =>
        x == 0 && y == 0 ? pixelRgb : blockColours[(x / 32 + y / 32) % blockColours.Length]);

    /// <summary>Seventeen colours: (100, 100, 100) and sixteen light ones far from it, so the tolerance is the larger 31.</summary>
    private static int[] SeventeenColours() =>
        new[] { 0x646464 }.Concat(Enumerable.Range(0, 16).Select(k => 0xE000E0 | k * 10 << 8)).ToArray();

    private static int DecodedAtOrigin(byte[] picture) =>
        GifTestPictures.At(GifTestDecoder.Decode(Encode(new[] { picture }, 512, 512)).Frames[0].Canvas, 512, 0, 0);

    [Fact]
    public void APixelThirtyOneLevelsAwayIsMappedNotAdded()
    {
        // 17 colours: over 16, so the tolerance is 31. The odd pixel is 31 away from (100, 100, 100) in blue.
        Assert.Equal(0x646464, DecodedAtOrigin(Detail(SeventeenColours(), 0x646464 + 31)));
    }

    [Fact]
    public void APixelThirtyTwoLevelsAwayJoinsThePalette()
    {
        Assert.Equal(0x646464 + 32, DecodedAtOrigin(Detail(SeventeenColours(), 0x646464 + 32)));
    }

    [Fact]
    public void ARedPixelThirtyOneLevelsAwayIsAlsoMapped()
    {
        Assert.Equal(0x646464, DecodedAtOrigin(Detail(SeventeenColours(), 0x646464 + (31 << 16))));
        Assert.Equal(0x646464 + (32 << 16), DecodedAtOrigin(Detail(SeventeenColours(), 0x646464 + (32 << 16))));
    }

    [Fact]
    public void AFewColoursUseTheTighterToleranceOfFour()
    {
        // Two colours: tolerance 4. A pixel 5 levels away is added, one 4 levels away is not.
        var blocks = new[] { 0x102030, 0xE0D0C0 };
        Assert.Equal(0x102030 + 5, DecodedAtOrigin(Detail(blocks, 0x102030 + 5)));
        Assert.Equal(0x102030, DecodedAtOrigin(Detail(blocks, 0x102030 + 4)));
    }

    [Fact]
    public void SixteenColoursStillUseTheTighterTolerance()
    {
        var blocks = new[] { 0x102030 }.Concat(Enumerable.Range(0, 15).Select(k => 0xC00000 | k * 8 << 8 | 0xC0)).ToArray();
        Assert.Equal(16, blocks.Length);
        Assert.Equal(0x102030 + 5, DecodedAtOrigin(Detail(blocks, 0x102030 + 5)));
    }

    [Fact]
    public void AThinLineMissedByTheSampleGridIsRecoveredByTheRetryPass()
    {
        // Port of upstream's thin-line test: one red column on white, 1024x128, every other column sampled and column 256 is not.
        const int w = 1024, h = 128;
        var picture = GifTestPictures.Make(w, h, (x, _) => x == 256 ? 0xFF0000 : 0xFFFFFF);
        var gif = GifTestDecoder.Decode(Encode(new[] { picture }, w, h));
        Assert.Equal(0xFFFFFF, GifTestPictures.At(gif.Frames[0].Canvas, w, 255, 5));
        Assert.Equal(0xFF0000, GifTestPictures.At(gif.Frames[0].Canvas, w, 256, 5));
        Assert.Equal(0xFFFFFF, GifTestPictures.At(gif.Frames[0].Canvas, w, 257, 5));
    }

    [Fact]
    public void AnUnchangedDetailedPictureStaysADeltaAcrossBatchBoundaries()
    {
        const int w = 1024, h = 128;
        var picture = GifTestPictures.Make(w, h, (x, _) => x == 256 ? 0xFF0000 : 0xFFFFFF);
        var batch = GifSizing.BatchSize(w, h);
        var gif = GifTestDecoder.Decode(Encode(Enumerable.Repeat(picture, batch + 1), w, h));
        Assert.Equal(batch + 1, gif.Frames.Count);
        Assert.All(gif.Frames.Skip(1), f => Assert.Equal((1, 1), (f.Width, f.Height)));
        Assert.Equal(0xFF0000, GifTestPictures.At(gif.Frames[^1].Canvas, w, 256, 0));
        Assert.Equal(0xFFFFFF, GifTestPictures.At(gif.Frames[^1].Canvas, w, 257, 0));
    }

    // MARK: Delays

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(15)]
    [InlineData(24)]
    [InlineData(30)]
    public void TheDelaysOfAClipAddUpToItsRoundedLength(int fps)
    {
        var picture = GifTestPictures.Solid(8, 8, 0x808080);
        var gif = GifTestDecoder.Decode(Encode(Enumerable.Repeat(picture, 450), 8, 8, fps));
        Assert.Equal((long)Math.Round(450 * 100.0 / fps, MidpointRounding.AwayFromZero), gif.TotalCentiseconds);
        var expected = 100.0 / fps;
        Assert.All(gif.Frames, f => Assert.InRange(f.DelayCentiseconds, (int)Math.Floor(expected), (int)Math.Ceiling(expected)));
    }

    [Fact]
    public void ADelayAtTwelveFpsFollowsTheEightNineEightPattern()
    {
        var picture = GifTestPictures.Solid(8, 8, 0x808080);
        var gif = GifTestDecoder.Decode(Encode(Enumerable.Repeat(picture, 6), 8, 8, 12));
        Assert.Equal(new[] { 8, 9, 8, 8, 9, 8 }, gif.Frames.Select(f => f.DelayCentiseconds));
    }

    [Fact]
    public void AnExplicitDelayOverridesTheClock()
    {
        var stream = new MemoryStream();
        using (var encoder = new GifEncoder(stream, 12))
        {
            var picture = GifTestPictures.Solid(8, 8, 0x808080);
            encoder.AddFrame(picture, 8, 8, 32, 50);
            encoder.AddFrame(picture, 8, 8, 32, 7);
            encoder.AddFrame(picture, 8, 8, 32);
            encoder.Finish();
        }
        // The clock counts pictures, so the third picture uses the delay of index 2.
        Assert.Equal(new[] { 50, 7, 8 }, GifTestDecoder.Decode(stream.ToArray()).Frames.Select(f => f.DelayCentiseconds));
    }

    [Fact]
    public void ADelayOutsideTheWordRangeIsRefused()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        var picture = GifTestPictures.Solid(8, 8, 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => encoder.AddFrame(picture, 8, 8, 32, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => encoder.AddFrame(picture, 8, 8, 32, 65536));
    }

    // MARK: Chunks and palettes

    [Fact]
    public void EachChunkOpensOnAFullPicture()
    {
        const int w = 40, h = 24;
        var frames = Enumerable.Range(0, 10).Select(i => GifTestPictures.Make(w, h, (x, y) => x == i && y == 3 ? 0xFF0000 : 0x0000FF)).ToArray();
        var gif = GifTestDecoder.Decode(Encode(frames, w, h, 12, new GifEncoderOptions { FramesPerChunk = 3, BatchSize = 2 }));
        AssertExact(frames, gif, w, h);
        for (var i = 0; i < 10; i++)
            Assert.Equal(i % 3 == 0, gif.Frames[i].CoversCanvas(w, h));
    }

    [Fact]
    public void ThreeHundredFramesPerChunkIsTheDefault()
    {
        const int w = 16, h = 16;
        var frames = Enumerable.Range(0, 305).Select(i => GifTestPictures.Make(w, h, (x, y) => x == i % w && y == 0 ? 0xFF0000 : 0x0000FF)).ToArray();
        var gif = GifTestDecoder.Decode(Encode(frames, w, h));
        Assert.Equal(305, gif.Frames.Count);
        Assert.True(gif.Frames[0].CoversCanvas(w, h));
        Assert.True(gif.Frames[300].CoversCanvas(w, h));
        Assert.False(gif.Frames[299].CoversCanvas(w, h));
        Assert.False(gif.Frames[301].CoversCanvas(w, h));
        Assert.Equal(0, GifTestPictures.MaxError(frames[304], gif.Frames[304].Canvas, w, h));
    }

    [Fact]
    public void AClipOfFourHundredFiftyFramesSurvivesTheChunkBoundary()
    {
        // Port of upstream's 450 frame, two palette animation: one picture red/blue, the other green, alternating.
        const int w = 24, h = 24;
        var a = GifTestPictures.Make(w, h, (x, _) => x < 12 ? 0xFF0000 : 0x0000FF);
        var b = GifTestPictures.Make(w, h, (x, _) => x < 12 ? 0x00FF00 : 0xFFFF00);
        var frames = Enumerable.Range(0, 450).Select(i => i % 2 == 0 ? a : b).ToArray();
        var gif = GifTestDecoder.Decode(Encode(frames, w, h, 15));
        AssertExact(frames, gif, w, h);
        Assert.Equal(0, gif.LoopCount);
        Assert.Equal(450 * 100 / 15, gif.TotalCentiseconds);
    }

    [Fact]
    public void APaletteChangeMidClipCarriesALocalTableAndStartsAFullPicture()
    {
        const int w = 32, h = 32;
        var first = GifTestPictures.Separated(6).Take(3).ToArray();
        var second = GifTestPictures.Separated(60).Skip(40).Take(5).ToArray();
        var frames = new List<byte[]>();
        for (var i = 0; i < 8; i++) frames.Add(GifTestPictures.Cycling(w, h, first, i));
        for (var i = 0; i < 8; i++) frames.Add(GifTestPictures.Cycling(w, h, second, i));
        var gif = GifTestDecoder.Decode(Encode(frames, w, h, 12, new GifEncoderOptions { BatchSize = 4 }));
        AssertExact(frames.ToArray(), gif, w, h);
        Assert.All(gif.Frames.Take(8), f => Assert.False(f.HasLocalTable));
        // The switch to a different palette is a whole new picture with its own table.
        Assert.True(gif.Frames[8].CoversCanvas(w, h));
        Assert.True(gif.Frames[8].HasLocalTable);
        Assert.Equal(8, gif.Frames[8].TableEntries);
    }

    [Fact]
    public void ASubsetOfThePreviousPaletteReusesItWithoutALocalTable()
    {
        const int w = 32, h = 32;
        var all = GifTestPictures.Separated(6);
        var frames = new List<byte[]>();
        for (var i = 0; i < 4; i++) frames.Add(GifTestPictures.Cycling(w, h, all, i));
        for (var i = 0; i < 4; i++) frames.Add(GifTestPictures.Cycling(w, h, all.Take(3).ToArray(), i));
        var gif = GifTestDecoder.Decode(Encode(frames, w, h, 12, new GifEncoderOptions { BatchSize = 4 }));
        AssertExact(frames.ToArray(), gif, w, h);
        Assert.All(gif.Frames, f => Assert.False(f.HasLocalTable));
        Assert.Equal(8, gif.GlobalEntries);
    }

    [Fact]
    public void AStillClipKeepsOneTableAndOnePictureWhateverTheBatches()
    {
        const int w = 64, h = 64;
        var still = GifTestPictures.Cycling(w, h, GifTestPictures.Separated(10));
        var gif = GifTestDecoder.Decode(Encode(Enumerable.Repeat(still, 40), w, h, 12, new GifEncoderOptions { BatchSize = 5 }));
        Assert.All(gif.Frames, f => Assert.False(f.HasLocalTable));
        Assert.All(gif.Frames.Skip(1), f => Assert.Equal(1, f.Width * f.Height));
        Assert.Equal(0, GifTestPictures.MaxError(still, gif.Frames[^1].Canvas, w, h));
    }

    [Fact]
    public void ANewColourAfterAFewBatchesStillDecodesExactly()
    {
        const int w = 32, h = 32;
        var colours = GifTestPictures.Separated(10);
        var frames = new List<byte[]>();
        for (var i = 0; i < 6; i++) frames.Add(GifTestPictures.Cycling(w, h, colours.Take(4).ToArray(), i));
        for (var i = 0; i < 6; i++) frames.Add(GifTestPictures.Cycling(w, h, colours.Take(7).ToArray(), i));
        for (var i = 0; i < 6; i++) frames.Add(GifTestPictures.Cycling(w, h, colours, i));
        var gif = GifTestDecoder.Decode(Encode(frames, w, h, 12, new GifEncoderOptions { BatchSize = 3 }));
        AssertExact(frames.ToArray(), gif, w, h);
    }

    [Fact]
    public void ManyPaletteChangesAcrossChunksAllDecodeExactly()
    {
        const int w = 24, h = 24;
        var random = new Random(3);
        var frames = new List<byte[]>();
        for (var i = 0; i < 60; i++)
        {
            var colours = GifTestPictures.Separated(30).OrderBy(_ => random.Next()).Take(2 + i / 6).ToArray();
            frames.Add(GifTestPictures.Cycling(w, h, colours, i));
        }
        var gif = GifTestDecoder.Decode(Encode(frames, w, h, 12, new GifEncoderOptions { BatchSize = 4, FramesPerChunk = 7 }));
        AssertExact(frames.ToArray(), gif, w, h);
    }

    // MARK: Memory and flushing

    [Fact]
    public void ThePendingByteBudgetFlushesBeforeTheEndOfTheClip()
    {
        // Port of upstream's large frame test at a small scale: a budget of three 64x64 pictures.
        const int w = 64, h = 64;
        var stream = new MemoryStream();
        var encoder = new GifEncoder(stream, 12, new GifEncoderOptions { MaximumPendingBytes = 3L * w * h * 4, BatchSize = 100 });
        var picture = GifTestPictures.Solid(w, h, 0x112233);
        encoder.AddFrame(picture, w, h, w * 4);
        encoder.AddFrame(picture, w, h, w * 4);
        Assert.Equal(0, stream.Length);
        encoder.AddFrame(picture, w, h, w * 4);
        Assert.True(stream.Length > 0);
        Assert.Equal(3, encoder.FramesWritten);
        encoder.AddFrame(picture, w, h, w * 4);
        encoder.Finish();
        Assert.Equal(4, GifTestDecoder.Decode(stream.ToArray()).Frames.Count);
    }

    [Fact]
    public void AFrameThatWouldOverflowTheBudgetFlushesTheOnesBeforeIt()
    {
        const int w = 64, h = 64;
        var stream = new MemoryStream();
        var encoder = new GifEncoder(stream, 12, new GifEncoderOptions { MaximumPendingBytes = 2L * w * h * 4 + 100, BatchSize = 100 });
        var picture = GifTestPictures.Solid(w, h, 0x112233);
        encoder.AddFrame(picture, w, h, w * 4);
        encoder.AddFrame(picture, w, h, w * 4);
        Assert.Equal(0, stream.Length);
        encoder.AddFrame(picture, w, h, w * 4);
        Assert.Equal(2, encoder.FramesWritten);
        encoder.Finish();
        Assert.Equal(3, GifTestDecoder.Decode(stream.ToArray()).Frames.Count);
    }

    [Fact]
    public void FramesAreWrittenAsBatchesFill()
    {
        var stream = new MemoryStream();
        using var encoder = new GifEncoder(stream, 12, new GifEncoderOptions { BatchSize = 4 });
        var picture = GifTestPictures.Solid(16, 16, 0x112233);
        for (var i = 0; i < 3; i++) encoder.AddFrame(picture, 16, 16, 64);
        Assert.Equal(0, encoder.FramesWritten);
        encoder.AddFrame(picture, 16, 16, 64);
        Assert.Equal(4, encoder.FramesWritten);
        Assert.Equal(4, encoder.FrameCount);
    }

    [Fact]
    public void ABatchSizeFromTheOptionsOverridesThePictureSizeRule()
    {
        var stream = new MemoryStream();
        using var encoder = new GifEncoder(stream, 12, new GifEncoderOptions { BatchSize = 2 });
        var picture = GifTestPictures.Solid(16, 16, 0x112233);
        encoder.AddFrame(picture, 16, 16, 64);
        encoder.AddFrame(picture, 16, 16, 64);
        Assert.Equal(2, encoder.FramesWritten);
    }

    // MARK: Determinism and streams

    [Fact]
    public void TheOutputDoesNotDependOnTheNumberOfWorkers()
    {
        const int w = 48, h = 48;
        var frames = Enumerable.Range(0, 24).Select(i => GifTestPictures.Make(w, h, (x, y) => (x * 5 + i) % 256 << 16 | y * 5 << 8 | (x + y) % 256)).ToArray();
        var single = Encode(frames, w, h, 12, new GifEncoderOptions { MaxDegreeOfParallelism = 1 });
        var many = Encode(frames, w, h, 12, new GifEncoderOptions { MaxDegreeOfParallelism = 8 });
        Assert.Equal(single, many);
    }

    [Fact]
    public void TheSameFramesAlwaysMakeTheSameBytes()
    {
        var frames = Enumerable.Range(0, 5).Select(i => GifTestPictures.Cycling(30, 30, GifTestPictures.Separated(9), i)).ToArray();
        Assert.Equal(Encode(frames, 30, 30), Encode(frames, 30, 30));
    }

    [Fact]
    public void AStreamThatCannotSeekOrReadIsEnough()
    {
        var stream = new WriteOnlyStream();
        using (var encoder = new GifEncoder(stream, 12))
        {
            encoder.AddFrame(GifTestPictures.Solid(8, 8, 0xABCDEF), 8, 8, 32);
            encoder.Finish();
        }
        Assert.Equal(0xABCDEF, GifTestPictures.At(GifTestDecoder.Decode(stream.Inner.ToArray()).Frames[0].Canvas, 8, 0, 0));
    }

    [Fact]
    public void DisposingKeepsTheStreamOpenUnlessToldOtherwise()
    {
        var kept = new MemoryStream();
        new GifEncoder(kept, 12).Dispose();
        kept.WriteByte(1);
        var closed = new MemoryStream();
        new GifEncoder(closed, 12, leaveOpen: false).Dispose();
        Assert.Throws<ObjectDisposedException>(() => closed.WriteByte(1));
    }

    [Fact]
    public void ThePictureSizeIsKnownAfterTheFirstFrame()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        Assert.Equal((0, 0), (encoder.Width, encoder.Height));
        encoder.AddFrame(GifTestPictures.Solid(20, 10, 0), 20, 10, 80);
        Assert.Equal((20, 10), (encoder.Width, encoder.Height));
    }

    // MARK: Errors

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(101)]
    public void AFrameRateOutsideOneToOneHundredIsRefused(int fps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GifEncoder(new MemoryStream(), fps));
    }

    [Fact]
    public void AChunkOfNoFramesIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GifEncoder(new MemoryStream(), 12, new GifEncoderOptions { FramesPerChunk = 0 }));
    }

    [Fact]
    public void ChangingThePictureSizeFailsInsteadOfCorruptingTheCanvas()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        encoder.AddFrame(GifTestPictures.Solid(16, 16, 0), 16, 16, 64);
        Assert.Throws<InvalidOperationException>(() => encoder.AddFrame(GifTestPictures.Solid(32, 16, 0), 32, 16, 128));
    }

    [Fact]
    public void AGifWithNoPicturesCannotBeFinished()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        Assert.Throws<InvalidOperationException>(encoder.Finish);
    }

    [Fact]
    public void AFinishedGifRejectsNewFramesAndASecondFinish()
    {
        var encoder = new GifEncoder(new MemoryStream(), 12);
        encoder.AddFrame(GifTestPictures.Solid(8, 8, 0), 8, 8, 32);
        encoder.Finish();
        Assert.Throws<InvalidOperationException>(() => encoder.AddFrame(GifTestPictures.Solid(8, 8, 0), 8, 8, 32));
        Assert.Throws<InvalidOperationException>(encoder.Finish);
    }

    [Fact]
    public void ADisposedEncoderRejectsNewFrames()
    {
        var encoder = new GifEncoder(new MemoryStream(), 12);
        encoder.Dispose();
        Assert.Throws<InvalidOperationException>(() => encoder.AddFrame(GifTestPictures.Solid(8, 8, 0), 8, 8, 32));
    }

    [Fact]
    public void ADisposedUnfinishedFileHasNoTrailer()
    {
        var stream = new MemoryStream();
        using (var encoder = new GifEncoder(stream, 12, new GifEncoderOptions { BatchSize = 1 }))
            encoder.AddFrame(GifTestPictures.Solid(8, 8, 0), 8, 8, 32);
        Assert.NotEqual(0x3B, stream.ToArray()[^1]);
    }

    [Fact]
    public void AStrideShorterThanARowIsRefused()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        Assert.Throws<ArgumentException>(() => encoder.AddFrame(new byte[1000], 16, 4, 60));
    }

    [Fact]
    public void ABufferSmallerThanThePictureIsRefused()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        Assert.Throws<ArgumentException>(() => encoder.AddFrame(new byte[16 * 4 * 3], 16, 4, 64));
    }

    [Fact]
    public void ABufferWithoutTheLastRowsPaddingIsAccepted()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        encoder.AddFrame(new byte[8 * 4 * 8 + 4 * 7 + 0], 8, 8, 8 * 4 + 4);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    [InlineData(-1, 4)]
    public void ASideOfZeroOrLessIsRefused(int width, int height)
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        Assert.Throws<ArgumentException>(() => encoder.AddFrame(new byte[64], width, height, Math.Max(4, width * 4)));
    }

    [Fact]
    public void APictureBeyondTheSideLimitIsRefused()
    {
        using var encoder = new GifEncoder(new MemoryStream(), 12);
        var wide = new byte[8193 * 4];
        Assert.Throws<ArgumentException>(() => encoder.AddFrame(wide, 8193, 1, 8193 * 4));
    }

    // MARK: Quantiser

    [Fact]
    public void FewColoursArePassedThroughExactlyMostUsedFirst()
    {
        var q = new GifQuantizer();
        q.Add(0x111111, 5);
        q.Add(0x222222, 50);
        q.Add(0x333333, 20);
        Assert.Equal(new[] { 0x222222, 0x333333, 0x111111 }, q.BuildPalette());
        Assert.Equal(3, q.DistinctColors);
        Assert.Equal(75, q.SampleCount);
    }

    [Fact]
    public void AnEmptyQuantiserHasAnEmptyPalette()
    {
        Assert.Empty(new GifQuantizer().BuildPalette());
    }

    [Fact]
    public void ClearingForgetsEveryColour()
    {
        var q = new GifQuantizer();
        q.Add(1);
        q.Clear();
        Assert.Equal(0, q.DistinctColors);
        Assert.Equal(0, q.SampleCount);
        Assert.Empty(q.BuildPalette());
    }

    [Fact]
    public void ManyColoursAreCutDownToTheMaximum()
    {
        var q = new GifQuantizer();
        for (var i = 0; i < 5000; i++) q.Add(i * 3331 % 0x1000000);
        var palette = q.BuildPalette();
        Assert.Equal(255, palette.Length);
        Assert.Equal(palette.Length, palette.Distinct().Count());
    }

    [Fact]
    public void ThePaletteSizeCanBeCappedLower()
    {
        var q = new GifQuantizer();
        for (var i = 0; i < 2000; i++) q.Add(i * 7919 % 0x1000000);
        Assert.Equal(16, q.BuildPalette(16).Length);
        Assert.Equal(255, q.BuildPalette(1000).Length);
    }

    [Fact]
    public void MedianCutKeepsTheDominantColourNearItsTrueValue()
    {
        var q = new GifQuantizer();
        for (var i = 0; i < 300; i++) q.Add(0xFF0000 | i % 256, 100);
        for (var i = 0; i < 300; i++) q.Add(i % 256 << 8, 1);
        var palette = q.BuildPalette();
        Assert.Contains(palette, c => c >> 16 >= 0xFE && (c >> 8 & 255) < 3);
    }

    [Fact]
    public void TheQuantiserIsDeterministic()
    {
        int[] Build()
        {
            var q = new GifQuantizer();
            var random = new Random(11);
            for (var i = 0; i < 4000; i++) q.Add(random.Next(0x1000000), random.Next(1, 9));
            return q.BuildPalette();
        }
        Assert.Equal(Build(), Build());
    }

    [Fact]
    public void ASmallFrameIsSampledWholly()
    {
        var q = new GifQuantizer();
        var picture = GifTestPictures.Make(16, 16, (x, y) => y * 16 + x);
        q.AddFrame(picture, 16, 16, 64);
        Assert.Equal(256, q.DistinctColors);
    }

    [Fact]
    public void ALargeFrameIsSampledOnAGridWithinTheBudget()
    {
        var q = new GifQuantizer();
        var picture = GifTestPictures.Solid(512, 512, 0x010203);
        q.AddFrame(picture, 512, 512, 2048, 1 << 14);
        Assert.InRange(q.SampleCount, 1, 1 << 14);
        Assert.Equal(1, q.DistinctColors);
    }

    [Fact]
    public void ASampleBudgetOfOnePicksASinglePixelInsideThePicture()
    {
        var q = new GifQuantizer();
        q.AddFrame(GifTestPictures.Solid(16, 16, 0x0A0B0C), 16, 16, 64, 1);
        Assert.Equal(1, q.SampleCount);
    }

    [Fact]
    public void ZeroOrNegativeCountsAreIgnored()
    {
        var q = new GifQuantizer();
        q.Add(5, 0);
        q.Add(5, -2);
        Assert.Equal(0, q.DistinctColors);
    }

    [Fact]
    public void TheHighByteOfAColourIsMaskedOff()
    {
        var q = new GifQuantizer();
        q.Add(unchecked((int)0xFF123456));
        Assert.Equal(new[] { 0x123456 }, q.BuildPalette());
    }

    // MARK: Colour lookup

    [Fact]
    public void ALookupNamesTheNearestPaletteEntry()
    {
        var lookup = new GifColorLookup(new[] { 0x000000, 0xFFFFFF, 0xFF0000 });
        Assert.Equal(0, lookup.IndexOf(10, 10, 10));
        Assert.Equal(1, lookup.IndexOf(240, 240, 240));
        Assert.Equal(2, lookup.IndexOf(250, 20, 10));
        Assert.Equal(0, lookup.IndexOf(0, 0, 0));
        Assert.Equal(1, lookup.IndexOf(255, 255, 255));
        Assert.Equal(2, lookup.IndexOf(255, 0, 0));
    }

    [Fact]
    public void TheErrorWeightsPreferGreenOverRedOverBlue()
    {
        // Mid grey is equally far from (128+d, 128, 128) variants; the weights decide which channel's error costs more.
        var lookup = new GifColorLookup(new[] { 0x808080 ^ 0x300000, 0x808080 ^ 0x000030 });
        // A grey is 0x30 off in red from entry 0 and 0x30 off in blue from entry 1; red costs 2x, blue 1x, so blue's entry wins.
        Assert.Equal(1, lookup.IndexOf(0x80, 0x80, 0x80));
        var green = new GifColorLookup(new[] { 0x808080 ^ 0x003000, 0x808080 ^ 0x300000 });
        Assert.Equal(1, green.IndexOf(0x80, 0x80, 0x80));
    }

    [Fact]
    public void ATieGoesToTheEarlierEntry()
    {
        var lookup = new GifColorLookup(new[] { 0x808080, 0x808080 });
        Assert.Equal(0, lookup.IndexOf(0x80, 0x80, 0x80));
    }

    [Fact]
    public void AddingAnEntryMovesOnlyTheCellsItIsCloserTo()
    {
        var lookup = new GifColorLookup(new[] { 0x000000, 0xFFFFFF });
        Assert.Equal(0, lookup.IndexOf(250, 0, 0));
        lookup.Add(0xFF0000);
        Assert.Equal(2, lookup.IndexOf(250, 0, 0));
        Assert.Equal(0, lookup.IndexOf(5, 5, 5));
        Assert.Equal(1, lookup.IndexOf(250, 250, 250));
        Assert.Equal(3, lookup.Count);
        Assert.True(lookup.Contains(0xFF0000));
    }

    [Fact]
    public void AnIncrementalLookupEqualsOneBuiltInOneGo()
    {
        var colours = GifTestPictures.Separated(40);
        var built = new GifColorLookup(colours);
        var grown = new GifColorLookup(colours.Take(10).ToArray());
        foreach (var c in colours.Skip(10)) grown.Add(c);
        for (var cell = 0; cell < GifColorLookup.CellCount; cell += 7)
            Assert.Equal(built.IndexOfCell(cell), grown.IndexOfCell(cell));
    }

    [Fact]
    public void ALookupRefusesAPaletteBeyond255()
    {
        var lookup = new GifColorLookup(Enumerable.Range(0, 255).Select(i => i * 0x010101).ToArray());
        Assert.Throws<InvalidOperationException>(() => lookup.Add(0x123456));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(255, 63)]
    [InlineData(128, 32)]
    [InlineData(4, 1)]
    [InlineData(3, 1)]
    [InlineData(2, 0)]
    public void ASixBitCellRoundsTheChannelLikeUpstreamsKernel(int channel, int cell)
    {
        Assert.Equal(cell << 12 | cell << 6 | cell, GifColorLookup.Cell(channel, channel, channel));
    }

    [Theory]
    [InlineData(100, 100, 100, 100, 100, 100, 4, false)]
    [InlineData(100, 100, 100, 104, 100, 100, 4, false)]
    [InlineData(100, 100, 100, 105, 100, 100, 4, true)]
    [InlineData(100, 100, 100, 100, 69, 100, 31, false)]
    [InlineData(100, 100, 100, 100, 68, 100, 31, true)]
    [InlineData(100, 100, 100, 100, 100, 131, 31, false)]
    [InlineData(100, 100, 100, 100, 100, 132, 31, true)]
    public void AColourIsFarWhenAnyChannelExceedsTheTolerance(int r, int g, int b, int cr, int cg, int cb, int tolerance, bool far)
    {
        Assert.Equal(far, GifColorLookup.IsFarFrom(r, g, b, cr << 16 | cg << 8 | cb, tolerance));
    }
}
