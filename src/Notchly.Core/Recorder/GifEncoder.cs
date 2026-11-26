// SPDX-License-Identifier: GPL-3.0-or-later
// Port by behaviour of upstream Sources/Vorssaint/Services/Recorder/RecorderGIFWriter.swift (the streaming file writer: header with
// the NETSCAPE2.0 loop, the cumulative centisecond clock, chunks that open on a full picture, a local colour table whenever a chunk's
// palette differs from the file's), RecorderFastGIFWriter.swift (the sampled palette per batch, reuse of the previous palette, the
// "far from its colour" rule with one retry pass) and RecorderGIFCodec.c with vendor/cgif (power of two tables of at least four entries
// whose last entry is transparent, the delta rectangle against the previous picture with disposal 1, an unchanged picture as a 1x1
// transparent update). Upstream hands these jobs to ImageIO, Metal and cgif; this encoder does all of them on the CPU.
using System.Buffers;

namespace Notchly.Core.Recorder;

/// <summary>Tuning for <see cref="GifEncoder"/>; the defaults are upstream's.</summary>
public sealed class GifEncoderOptions
{
    /// <summary>Pictures per chunk. Each chunk opens on a full picture. Default 300.</summary>
    public int FramesPerChunk { get; init; } = GifSizing.FramesPerChunk;

    /// <summary>The decoded pixels held at once. Default 500 MiB.</summary>
    public long MaximumPendingBytes { get; init; } = GifSizing.MaximumPendingBytes;

    /// <summary>Pictures sampled for one palette; 0 picks <see cref="GifSizing.BatchSize"/> from the picture size.</summary>
    public int BatchSize { get; init; }

    /// <summary>Pixels sampled per picture for the palette.</summary>
    public int SampleBudget { get; init; } = GifQuantizer.DefaultSampleBudget;

    /// <summary>Worker threads that compress the pictures of a batch; 0 uses the processor count, capped at 8.</summary>
    public int MaxDegreeOfParallelism { get; init; }

    /// <summary>Whether the file asks viewers to play it again and again (the NETSCAPE loop block). Default true; the media tools' GIF maker can turn it off.</summary>
    public bool Loops { get; init; } = true;
}

/// <summary>
/// Writes an animated GIF89a to a stream as pictures arrive. Frames are 8 bit BGRA, top row first, with a stride in bytes; alpha is
/// ignored, as a screen recording is opaque. A few pictures are held at a time (a batch), sampled for a palette of up to 255 colours,
/// mapped to it without dithering, and stored as the rectangle that changed since the picture before.
/// </summary>
/// <remarks>
/// The picture size is fixed by the first frame. The file loops forever. The stream is written only forward and is never read, so
/// it can be a file or a pipe. Call <see cref="Finish"/> to write the trailer; disposing without it leaves an unfinished file.
/// </remarks>
public sealed class GifEncoder : IDisposable
{
    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly int _fps;
    private readonly GifEncoderOptions _options;
    private readonly GifQuantizer _quantizer = new();
    private readonly List<PendingFrame> _pending = new();

    private long _pendingBytes;
    private int _width, _height;
    private int _batchSize, _chunkLength;
    private bool _headerWritten;
    private byte[]? _globalTable;
    private int[]? _lastPalette;
    private byte[]? _lastIndices;
    private int _emitted;
    private int _inChunk;
    private bool _finished;
    private bool _disposed;

    private sealed record PendingFrame(byte[] Bgra, int DelayCentiseconds);

    /// <param name="output">Where the file goes. Written forward only.</param>
    /// <param name="fps">The frame rate whose cumulative clock sets each picture's delay, 1...100.</param>
    /// <param name="options">Tuning; null takes the defaults.</param>
    /// <param name="leaveOpen">Whether the stream stays open when the encoder is disposed.</param>
    public GifEncoder(Stream output, int fps, GifEncoderOptions? options = null, bool leaveOpen = true)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (fps is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(fps), "A GIF plays 1 to 100 pictures a second.");
        _options = options ?? new GifEncoderOptions();
        if (_options.FramesPerChunk < 1) throw new ArgumentOutOfRangeException(nameof(options), "A chunk needs at least one picture.");
        _output = output;
        _fps = fps;
        _leaveOpen = leaveOpen;
    }

    /// <summary>The picture size; 0 until the first frame arrives.</summary>
    public int Width => _width;

    public int Height => _height;

    /// <summary>How many pictures have been added, written or not.</summary>
    public int FrameCount { get; private set; }

    /// <summary>How many pictures have been written to the stream.</summary>
    public int FramesWritten => _emitted;

    /// <summary>Adds a picture that plays for the next delay on the cumulative clock of the frame rate.</summary>
    public void AddFrame(ReadOnlySpan<byte> bgra, int width, int height, int stride) =>
        AddFrame(bgra, width, height, stride, GifSizing.DelayCentiseconds(FrameCount, _fps));

    /// <summary>Adds a picture that plays for <paramref name="delayCentiseconds"/> (0...65535).</summary>
    public void AddFrame(ReadOnlySpan<byte> bgra, int width, int height, int stride, int delayCentiseconds)
    {
        if (_finished || _disposed) throw new InvalidOperationException("The GIF is already finished.");
        if (delayCentiseconds is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(delayCentiseconds));
        if (stride < width * 4L) throw new ArgumentException("The stride is shorter than a row of pixels.", nameof(stride));
        if (width < 1 || height < 1 || bgra.Length < (long)stride * (height - 1) + (long)width * 4)
            throw new ArgumentException("The pixel buffer is smaller than the picture it describes.", nameof(bgra));
        if (_width == 0)
        {
            if (!GifSizing.IsValidCanvas(width, height))
                throw new ArgumentException($"A GIF picture is at most {GifSizing.MaximumSide} pixels a side and {GifSizing.MaximumPixels} in all.");
            _width = width;
            _height = height;
            _batchSize = _options.BatchSize > 0 ? _options.BatchSize : GifSizing.BatchSize(width, height);
            _chunkLength = Math.Min(_options.FramesPerChunk, GifSizing.ChunkLength(width, height));
        }
        else if (width != _width || height != _height)
        {
            throw new InvalidOperationException("Every picture of a GIF has the size of the first.");
        }

        var bytes = (long)width * height * 4;
        if (_pending.Count > 0 && _pendingBytes + bytes > _options.MaximumPendingBytes) FlushBatch();

        var copy = ArrayPool<byte>.Shared.Rent((int)bytes);
        var rowBytes = width * 4;
        for (var y = 0; y < height; y++) bgra.Slice(y * stride, rowBytes).CopyTo(copy.AsSpan(y * rowBytes, rowBytes));
        _quantizer.AddFrame(copy, width, height, rowBytes, _options.SampleBudget);
        _pending.Add(new PendingFrame(copy, delayCentiseconds));
        _pendingBytes += bytes;
        FrameCount++;
        if (_pending.Count >= _batchSize || _pendingBytes >= _options.MaximumPendingBytes) FlushBatch();
    }

    /// <summary>Writes the pictures still held and the trailer. A GIF with no pictures cannot be finished.</summary>
    public void Finish()
    {
        if (_finished || _disposed) throw new InvalidOperationException("The GIF is already finished.");
        FlushBatch();
        if (_emitted == 0) throw new InvalidOperationException("A GIF needs at least one picture.");
        _output.WriteByte(0x3B);
        _output.Flush();
        _finished = true;
        ReleasePending();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleasePending();
        if (!_leaveOpen) _output.Dispose();
    }

    private void ReleasePending()
    {
        foreach (var frame in _pending) ArrayPool<byte>.Shared.Return(frame.Bgra);
        _pending.Clear();
        _pendingBytes = 0;
        _lastIndices = null;
    }

    // MARK: - Batches

    private void FlushBatch()
    {
        if (_pending.Count == 0) return;
        try
        {
            EncodeBatch();
        }
        finally
        {
            foreach (var frame in _pending) ArrayPool<byte>.Shared.Return(frame.Bgra);
            _pending.Clear();
            _pendingBytes = 0;
            _quantizer.Clear();
        }
    }

    private void EncodeBatch()
    {
        var sampled = _quantizer.BuildPalette();
        // A palette made only of colours the last one has is replaced by the last one, so a still picture keeps one table and
        // its pictures stay deltas.
        if (_lastPalette is { } previousPalette && sampled.All(c => Array.IndexOf(previousPalette, c) >= 0)) sampled = previousPalette;
        var lookup = new GifColorLookup(sampled.Length == 0 ? new[] { 0 } : sampled);

        var pixelCount = _width * _height;
        var indexed = new List<byte[]>(_pending.Count);
        foreach (var frame in _pending) indexed.Add(MapFrame(frame.Bgra, lookup, pixelCount));

        var palette = lookup.Palette.ToList();
        // A one colour picture still needs a second entry; the encoder's table has at least two colours.
        if (palette.Count == 1) palette.Add(palette[0]);
        var entries = 4;
        while (entries <= palette.Count && entries < 256) entries *= 2;
        var transparent = entries - 1;
        var table = new byte[entries * 3];
        for (var i = 0; i < palette.Count; i++)
        {
            table[i * 3] = (byte)(palette[i] >> 16);
            table[i * 3 + 1] = (byte)(palette[i] >> 8);
            table[i * 3 + 2] = (byte)palette[i];
        }

        // Which pictures may be deltas: the previous picture must have been drawn with a palette this one starts with.
        var continuesLast = _lastPalette is not null && _lastIndices is not null && StartsWith(palette, _lastPalette);
        var count = _pending.Count;
        var previous = new byte[]?[count];
        for (var i = 0; i < count; i++)
        {
            var chunkStart = _inChunk == 0;
            _inChunk = (_inChunk + 1) % _chunkLength;
            var canDelta = !chunkStart && (i > 0 || continuesLast);
            previous[i] = canDelta ? (i > 0 ? indexed[i - 1] : _lastIndices) : null;
        }

        var blocks = new byte[count][];
        var workers = _options.MaxDegreeOfParallelism > 0 ? _options.MaxDegreeOfParallelism : Math.Min(8, Environment.ProcessorCount);
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, workers) }, i =>
        {
            blocks[i] = EncodePicture(indexed[i], previous[i], entries, transparent, _pending[i].DelayCentiseconds, table);
        });

        if (!_headerWritten) WriteHeader(table, entries);
        foreach (var block in blocks) _output.Write(block, 0, block.Length);
        _emitted += count;

        _lastPalette = palette.ToArray();
        _lastIndices = indexed[count - 1];
    }

    private static bool StartsWith(List<int> palette, int[] prefix)
    {
        if (prefix.Length > palette.Count) return false;
        for (var i = 0; i < prefix.Length; i++)
        {
            if (palette[i] != prefix[i]) return false;
        }
        return true;
    }

    // MARK: - Mapping

    /// <summary>
    /// Maps one picture to palette indices. A pixel more than 31 levels from its entry (4 when the palette has 16 colours or fewer)
    /// adds its own colour to the palette, and the picture is mapped once more with the larger palette: upstream's two passes.
    /// </summary>
    private byte[] MapFrame(byte[] bgra, GifColorLookup lookup, int pixelCount)
    {
        var indices = new byte[pixelCount];
        var tolerance = lookup.Count <= 16 ? 4 : 31;
        var misses = MapPass(bgra, indices, lookup, tolerance, collectMisses: true, out var missBins);
        if (!misses || lookup.Count >= GifQuantizer.MaximumColors) return indices;

        var added = false;
        for (var bin = 0; bin < missBins.Length && lookup.Count < GifQuantizer.MaximumColors; bin++)
        {
            if (missBins[bin] == 0) continue;
            var rgb = missBins[bin] - 1;
            if (lookup.Contains(rgb)) continue;
            lookup.Add(rgb);
            added = true;
        }
        if (!added) return indices;
        // Only colours were appended, so indices from the first pass stay valid; every pixel is checked again against the new table.
        MapPass(bgra, indices, lookup, 31, collectMisses: false, out _);
        return indices;
    }

    private static bool MapPass(byte[] bgra, byte[] indices, GifColorLookup lookup, int tolerance, bool collectMisses, out int[] missBins)
    {
        missBins = collectMisses ? new int[8 * 8 * 8] : Array.Empty<int>();
        var any = false;
        var span = bgra.AsSpan(0, indices.Length * 4);
        for (var i = 0; i < indices.Length; i++)
        {
            int b = span[i * 4], g = span[i * 4 + 1], r = span[i * 4 + 2];
            var index = lookup.IndexOf(r, g, b);
            indices[i] = index;
            if (!collectMisses) continue;
            if (!GifColorLookup.IsFarFrom(r, g, b, lookup[index], tolerance)) continue;
            // The first word of upstream's miss buffer flags transparency; here every colour of a bin is a candidate and the
            // largest packed value wins, as upstream's atomic max does.
            var bin = (r >> 5) << 6 | (g >> 5) << 3 | (b >> 5);
            var packed = (r << 16 | g << 8 | b) + 1;
            if (packed > missBins[bin]) missBins[bin] = packed;
            any = true;
        }
        return any;
    }

    // MARK: - Writing

    private void WriteHeader(byte[] table, int entries)
    {
        var header = new GifByteBuffer(64 + table.Length);
        header.Write("GIF89a"u8);
        header.WriteWord(_width);
        header.WriteWord(_height);
        // Global table present, 8 bits per colour, unsorted, and the table's size.
        header.Write((byte)(0x80 | 0x70 | TableSizeBits(entries)));
        header.Write(0); // background colour index
        header.Write(0); // pixel aspect ratio
        header.Write(table);
        // Loop forever, matching the previous exporter (the media tools' GIF maker can ask for a single play).
        if (_options.Loops)
        {
            header.Write(new byte[] { 0x21, 0xFF, 11 });
            header.Write("NETSCAPE2.0"u8);
            header.Write(new byte[] { 3, 1, 0, 0, 0 });
        }
        _output.Write(header.AsSpan());
        _globalTable = table;
        _headerWritten = true;
    }

    private static int TableSizeBits(int entries) => System.Numerics.BitOperations.Log2((uint)entries) - 1;

    /// <summary>
    /// One picture as its blocks: the graphic control extension, the image descriptor with a local table when the palette differs from
    /// the file's, and the LZW data of the changed rectangle.
    /// </summary>
    private byte[] EncodePicture(byte[] indices, byte[]? previous, int entries, int transparent, int delay, byte[] table)
    {
        int left = 0, top = 0, rectWidth = _width, rectHeight = _height;
        var width = _width;
        var rectangle = indices;
        byte[]? rented = null;
        if (previous is not null)
        {
            var (l, t, r, b) = ChangedBounds(indices, previous, width, _height);
            if (l < 0)
            {
                // An unchanged picture is a transparent 1x1 update: it keeps its delay and draws nothing.
                left = top = 0;
                rectWidth = rectHeight = 1;
                rented = ArrayPool<byte>.Shared.Rent(1);
                rented[0] = (byte)transparent;
                rectangle = rented;
            }
            else
            {
                left = l;
                top = t;
                rectWidth = r - l + 1;
                rectHeight = b - t + 1;
                rented = ArrayPool<byte>.Shared.Rent(rectWidth * rectHeight);
                var o = 0;
                for (var y = t; y <= b; y++)
                {
                    var row = y * width;
                    for (var x = l; x <= r; x++, o++)
                    {
                        var value = indices[row + x];
                        rented[o] = value == previous[row + x] ? (byte)transparent : value;
                    }
                }
                rectangle = rented;
            }
        }

        try
        {
            var buffer = new GifByteBuffer(Math.Max(256, rectWidth * rectHeight / 4));
            // Graphic control extension: disposal 1 (leave in place), transparency on, the delay, the transparent index.
            buffer.Write(new byte[] { 0x21, 0xF9, 4, (1 << 2) | 1 });
            buffer.WriteWord(delay);
            buffer.Write((byte)transparent);
            buffer.Write(0);
            // Image descriptor.
            var local = !table.AsSpan().SequenceEqual(_globalTable ?? table);
            buffer.Write(0x2C);
            buffer.WriteWord(left);
            buffer.WriteWord(top);
            buffer.WriteWord(rectWidth);
            buffer.WriteWord(rectHeight);
            buffer.Write((byte)(local ? 0x80 | TableSizeBits(entries) : 0));
            if (local) buffer.Write(table);
            GifLzw.Compress(rectangle.AsSpan(0, rectWidth * rectHeight), Math.Max(2, TableSizeBits(entries) + 1), buffer);
            return buffer.ToArray();
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>The bounding box of the pixels that differ, or (-1, ...) when none do.</summary>
    private static (int Left, int Top, int Right, int Bottom) ChangedBounds(byte[] current, byte[] previous, int width, int height)
    {
        int left = width, top = -1, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            var now = current.AsSpan(y * width, width);
            var before = previous.AsSpan(y * width, width);
            var first = now.CommonPrefixLength(before);
            if (first == width) continue;
            var last = width - 1;
            while (now[last] == before[last]) last--;
            if (top < 0) top = y;
            bottom = y;
            if (first < left) left = first;
            if (last > right) right = last;
        }
        return top < 0 ? (-1, -1, -1, -1) : (left, top, right, bottom);
    }
}
