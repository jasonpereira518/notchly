// SPDX-License-Identifier: GPL-3.0-or-later
// Port by behaviour of the LZW stage of upstream Sources/RecorderGIFCodec/vendor/cgif/cgif_raw.c (GIF's variable width LZW, 12 bit
// codes, a clear code when the table fills, data in blocks of at most 255 bytes). Written afresh in C#.
namespace Notchly.Core.Recorder;

/// <summary>A growable byte buffer the GIF blocks are assembled in.</summary>
internal sealed class GifByteBuffer
{
    private byte[] _data;

    public GifByteBuffer(int capacity = 1024) => _data = new byte[Math.Max(16, capacity)];

    public int Length { get; private set; }

    public ReadOnlySpan<byte> AsSpan() => new(_data, 0, Length);

    public byte[] ToArray() => AsSpan().ToArray();

    private void Reserve(int extra)
    {
        if (Length + extra <= _data.Length) return;
        var size = _data.Length;
        while (size < Length + extra) size = size > int.MaxValue / 2 ? int.MaxValue : size * 2;
        Array.Resize(ref _data, size);
    }

    public void Write(byte value)
    {
        Reserve(1);
        _data[Length++] = value;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        Reserve(bytes.Length);
        bytes.CopyTo(_data.AsSpan(Length));
        Length += bytes.Length;
    }

    public void WriteWord(int value)
    {
        Write((byte)(value & 255));
        Write((byte)(value >> 8 & 255));
    }
}

internal static class GifLzw
{
    private const int MaximumCodes = 4096;
    private const int HashBits = 13;
    private const int HashSize = 1 << HashBits;

    /// <summary>
    /// Compresses <paramref name="pixels"/> (palette indices below 2^<paramref name="minimumCodeSize"/>) and writes the LZW minimum
    /// code size byte, the data sub-blocks and the zero block terminator to <paramref name="output"/>.
    /// </summary>
    public static void Compress(ReadOnlySpan<byte> pixels, int minimumCodeSize, GifByteBuffer output)
    {
        if (minimumCodeSize is < 2 or > 8) throw new ArgumentOutOfRangeException(nameof(minimumCodeSize));
        output.Write((byte)minimumCodeSize);

        var block = new byte[255];
        var blockLength = 0;
        uint accumulator = 0;
        var accumulatedBits = 0;

        void FlushBlock()
        {
            if (blockLength == 0) return;
            output.Write((byte)blockLength);
            output.Write(block.AsSpan(0, blockLength));
            blockLength = 0;
        }

        void Emit(int code, int size)
        {
            accumulator |= (uint)code << accumulatedBits;
            accumulatedBits += size;
            while (accumulatedBits >= 8)
            {
                block[blockLength++] = (byte)(accumulator & 255);
                if (blockLength == 255) FlushBlock();
                accumulator >>= 8;
                accumulatedBits -= 8;
            }
        }

        var clear = 1 << minimumCodeSize;
        var endOfInformation = clear + 1;
        var keys = new int[HashSize];
        var values = new ushort[HashSize];
        Array.Fill(keys, -1);
        var next = endOfInformation + 1;
        var codeSize = minimumCodeSize + 1;

        Emit(clear, codeSize);
        if (pixels.Length > 0)
        {
            int prefix = pixels[0];
            for (var i = 1; i < pixels.Length; i++)
            {
                int k = pixels[i];
                var key = prefix << 8 | k;
                var slot = (int)((uint)key * 2654435761u >> (32 - HashBits));
                while (keys[slot] != -1 && keys[slot] != key) slot = (slot + 1) & (HashSize - 1);
                if (keys[slot] == key)
                {
                    prefix = values[slot];
                    continue;
                }
                Emit(prefix, codeSize);
                if (next == MaximumCodes)
                {
                    Emit(clear, codeSize);
                    Array.Fill(keys, -1);
                    next = endOfInformation + 1;
                    codeSize = minimumCodeSize + 1;
                }
                else
                {
                    if (next >= 1 << codeSize) codeSize++;
                    keys[slot] = key;
                    values[slot] = (ushort)next++;
                }
                prefix = k;
            }
            Emit(prefix, codeSize);
        }
        Emit(endOfInformation, codeSize);
        if (accumulatedBits > 0)
        {
            block[blockLength++] = (byte)(accumulator & 255);
            if (blockLength == 255) FlushBlock();
        }
        FlushBlock();
        output.Write(0);
    }
}
