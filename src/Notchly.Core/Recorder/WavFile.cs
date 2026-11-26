// SPDX-License-Identifier: GPL-3.0-or-later
// No upstream file: the macOS recorder keeps audio inside the movie container (AVFoundation tracks written by RecorderWriter.swift and
// RecorderSystemAudioTap.swift). On Windows each audio source is its own WAV file, written while recording and mixed at export, so this
// is a small RIFF/WAVE reader and writer designed for files a crash can leave unfinished.
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Notchly.Core.Recorder;

/// <summary>The two sample encodings the recorder uses.</summary>
public enum WavSampleFormat
{
    /// <summary>Signed 16 bit little endian integers (WAVE_FORMAT_PCM).</summary>
    Pcm16 = 1,

    /// <summary>32 bit IEEE floats, -1...1 (WAVE_FORMAT_IEEE_FLOAT).</summary>
    Float32 = 3,
}

/// <summary>What a WAV file holds: the sample encoding, the channel count and the rate in Hz.</summary>
public readonly record struct WavFormat(WavSampleFormat SampleFormat, int Channels, int SampleRate)
{
    /// <summary>The recorder's own format: 48 kHz stereo float32.</summary>
    public static WavFormat Recorder { get; } = new(WavSampleFormat.Float32, 2, 48000);

    public int BitsPerSample => SampleFormat == WavSampleFormat.Float32 ? 32 : 16;

    public int BytesPerSample => BitsPerSample / 8;

    /// <summary>Bytes in one frame, one sample of every channel.</summary>
    public int BlockAlign => BytesPerSample * Channels;

    public int BytesPerSecond => BlockAlign * SampleRate;
}

/// <summary>A parsed WAV header.</summary>
/// <param name="Format">The sample format.</param>
/// <param name="DataOffset">Where the first sample byte is in the stream.</param>
/// <param name="DataLength">How many bytes of samples the file really holds, whole frames only.</param>
/// <param name="WasUnfinished">True when the header's sizes were zero, 0xFFFFFFFF or more than the file holds (a crash left them so).</param>
public sealed record WavInfo(WavFormat Format, long DataOffset, long DataLength, bool WasUnfinished)
{
    /// <summary>Whole frames of audio.</summary>
    public long FrameCount => DataLength / Format.BlockAlign;

    public double DurationSeconds => (double)FrameCount / Format.SampleRate;
}

public static class WavFile
{
    private const uint Unfinished = 0xFFFFFFFF;

    /// <summary>The size of the header <see cref="WriteHeader"/> writes: 44 bytes for PCM, 58 for float (it adds an 18 byte fmt and a fact chunk).</summary>
    public static int HeaderSize(WavFormat format) => format.SampleFormat == WavSampleFormat.Float32 ? 12 + 8 + 18 + 8 + 4 + 8 : 44;

    // MARK: - Writing

    /// <summary>
    /// Writes the header at the stream's current position. With <paramref name="dataBytes"/> zero the sizes are left as zero, as in a
    /// file whose recording is still going; <see cref="PatchSizes"/> fills them in once it ends.
    /// </summary>
    public static void WriteHeader(Stream stream, WavFormat format, long dataBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Validate(format);
        var header = new byte[HeaderSize(format)];
        var o = 0;
        void Tag(string tag) { for (var i = 0; i < 4; i++) header[o++] = (byte)tag[i]; }
        void U32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(o), v); o += 4; }
        void U16(ushort v) { BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(o), v); o += 2; }

        var isFloat = format.SampleFormat == WavSampleFormat.Float32;
        var data = (uint)Math.Min(dataBytes, uint.MaxValue - 100);
        Tag("RIFF");
        U32(dataBytes == 0 ? 0 : (uint)(header.Length - 8 + dataBytes));
        Tag("WAVE");
        Tag("fmt ");
        U32(isFloat ? 18u : 16u);
        U16((ushort)format.SampleFormat);
        U16((ushort)format.Channels);
        U32((uint)format.SampleRate);
        U32((uint)format.BytesPerSecond);
        U16((ushort)format.BlockAlign);
        U16((ushort)format.BitsPerSample);
        if (isFloat)
        {
            U16(0); // extension size
            Tag("fact");
            U32(4);
            U32((uint)(dataBytes / format.BlockAlign));
        }
        Tag("data");
        U32(dataBytes == 0 ? 0 : data);
        stream.Write(header);
    }

    /// <summary>Appends float samples, little endian, to a float file's data.</summary>
    public static void WriteSamples(Stream stream, ReadOnlySpan<float> samples)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (BitConverter.IsLittleEndian)
        {
            stream.Write(MemoryMarshal.AsBytes(samples));
            return;
        }
        Span<byte> bytes = stackalloc byte[4];
        foreach (var sample in samples)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes, sample);
            stream.Write(bytes);
        }
    }

    /// <summary>Appends 16 bit samples, little endian, to a PCM file's data.</summary>
    public static void WriteSamples(Stream stream, ReadOnlySpan<short> samples)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (BitConverter.IsLittleEndian)
        {
            stream.Write(MemoryMarshal.AsBytes(samples));
            return;
        }
        Span<byte> bytes = stackalloc byte[2];
        foreach (var sample in samples)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes, sample);
            stream.Write(bytes);
        }
    }

    /// <summary>
    /// Fills in the sizes of a file whose header was written with zero sizes, from how long the stream is now: the RIFF size, the data
    /// size and (for float files) the fact chunk's frame count. The stream must be seekable and readable; the position is restored.
    /// </summary>
    public static void PatchSizes(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var restore = stream.Position;
        var info = ReadHeader(stream);
        try
        {
            var length = stream.Length;
            // Only whole frames count: a crash can cut the last frame short.
            var dataBytes = Math.Max(0, length - info.DataOffset);
            dataBytes -= dataBytes % info.Format.BlockAlign;
            if (dataBytes > uint.MaxValue - 100) throw new InvalidDataException("A WAV file holds at most 4 GiB of audio.");
            Span<byte> word = stackalloc byte[4];

            BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)(info.DataOffset + dataBytes - 8));
            stream.Position = 4;
            stream.Write(word);

            BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)dataBytes);
            stream.Position = info.DataOffset - 4;
            stream.Write(word);

            var factOffset = FindChunk(stream, "fact");
            if (factOffset >= 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)(dataBytes / info.Format.BlockAlign));
                stream.Position = factOffset + 8;
                stream.Write(word);
            }
            // Extra bytes of a half written frame stay where they are, outside the sizes.
            stream.Flush();
        }
        finally
        {
            stream.Position = restore;
        }
    }

    // MARK: - Reading

    /// <summary>
    /// Parses the header at the start of the stream. Chunks other than fmt and data are skipped. A data size of zero or 0xFFFFFFFF,
    /// or one larger than the file, is taken as "the rest of the file" (an unfinished recording); the length is then rounded down to whole
    /// frames. The stream is left at the first sample.
    /// </summary>
    /// <exception cref="InvalidDataException">The bytes are not a PCM16 or float32 WAV.</exception>
    public static WavInfo ReadHeader(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        stream.Position = 0;
        Span<byte> riff = stackalloc byte[12];
        ReadExactly(stream, riff);
        if (!riff[..4].SequenceEqual("RIFF"u8) || !riff[8..12].SequenceEqual("WAVE"u8)) throw new InvalidDataException("Not a RIFF/WAVE file.");
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(riff[4..]);
        var unfinished = riffSize is 0 or Unfinished;

        WavFormat? format = null;
        Span<byte> head = stackalloc byte[8];
        while (true)
        {
            if (stream.Read(head) < 8) throw new InvalidDataException("The file has no data chunk.");
            var size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            var start = stream.Position;
            if (head[..4].SequenceEqual("fmt "u8))
            {
                if (size < 16) throw new InvalidDataException("The fmt chunk is too short.");
                var body = new byte[Math.Min(size, 64u)];
                ReadExactly(stream, body);
                format = ParseFormat(body);
            }
            else if (head[..4].SequenceEqual("data"u8))
            {
                if (format is not { } known) throw new InvalidDataException("The data chunk comes before the fmt chunk.");
                var offset = stream.Position;
                var available = Math.Max(0, stream.Length - offset);
                var length = (long)size;
                if (size is 0 or Unfinished || length > available)
                {
                    // Zero is also an honest empty file; the rest of the file is then empty too.
                    unfinished |= size != 0 || available != 0;
                    length = available;
                }
                length -= length % known.BlockAlign;
                return new WavInfo(known, offset, length, unfinished);
            }
            // Chunks are padded to an even size.
            var next = start + size + (size & 1);
            if (next > stream.Length) throw new InvalidDataException("The file has no data chunk.");
            stream.Position = next;
        }
    }

    private static WavFormat ParseFormat(ReadOnlySpan<byte> body)
    {
        var tag = BinaryPrimitives.ReadUInt16LittleEndian(body);
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
        var rate = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
        // WAVE_FORMAT_EXTENSIBLE (what WASAPI hands out) names the real encoding in the first two bytes of its sub format GUID.
        if (tag == 0xFFFE && body.Length >= 26) tag = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]);
        var sample = (tag, bits) switch
        {
            (1, 16) => WavSampleFormat.Pcm16,
            (3, 32) => WavSampleFormat.Float32,
            _ => throw new InvalidDataException($"Unsupported WAV encoding (format {tag}, {bits} bits)."),
        };
        if (channels is < 1 or > 8) throw new InvalidDataException($"Unsupported channel count {channels}.");
        if (rate is < 8000 or > 384000) throw new InvalidDataException($"Unsupported sample rate {rate}.");
        return new WavFormat(sample, channels, (int)rate);
    }

    /// <summary>Reads up to <paramref name="destination"/>.Length samples starting at <paramref name="startFrame"/>, as floats; 16 bit audio is scaled to -1...1. Returns how many samples were read.</summary>
    public static int ReadSamples(Stream stream, WavInfo info, long startFrame, Span<float> destination)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(info);
        if (startFrame < 0) throw new ArgumentOutOfRangeException(nameof(startFrame));
        var channels = info.Format.Channels;
        var wanted = Math.Min((long)destination.Length, (info.FrameCount - startFrame) * channels);
        if (wanted <= 0) return 0;
        var count = (int)wanted;
        stream.Position = info.DataOffset + startFrame * info.Format.BlockAlign;
        if (info.Format.SampleFormat == WavSampleFormat.Float32)
        {
            var bytes = MemoryMarshal.AsBytes(destination[..count]);
            ReadExactly(stream, bytes);
            if (!BitConverter.IsLittleEndian)
            {
                for (var i = 0; i < count; i++) destination[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * 4)..]);
            }
            return count;
        }
        var raw = new byte[count * 2];
        ReadExactly(stream, raw);
        for (var i = 0; i < count; i++) destination[i] = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(i * 2)) / 32768f;
        return count;
    }

    /// <summary>Reads the whole file's samples as floats. Only for short files and tests; the exporter streams through <see cref="AudioWavSource"/>.</summary>
    public static float[] ReadAllSamples(Stream stream, out WavInfo info)
    {
        info = ReadHeader(stream);
        var samples = new float[info.FrameCount * info.Format.Channels];
        ReadSamples(stream, info, 0, samples);
        return samples;
    }

    private static long FindChunk(Stream stream, string tag)
    {
        stream.Position = 12;
        Span<byte> head = stackalloc byte[8];
        while (stream.Position + 8 <= stream.Length)
        {
            var at = stream.Position;
            stream.ReadExactly(head);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (head[0] == tag[0] && head[1] == tag[1] && head[2] == tag[2] && head[3] == tag[3]) return at;
            if (head[..4].SequenceEqual("data"u8)) return -1;
            stream.Position = at + 8 + size + (size & 1);
        }
        return -1;
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        try { stream.ReadExactly(buffer); }
        catch (EndOfStreamException) { throw new InvalidDataException("The WAV file ends inside its header."); }
    }

    private static void Validate(WavFormat format)
    {
        if (!Enum.IsDefined(format.SampleFormat)) throw new ArgumentException("Unknown sample format.", nameof(format));
        if (format.Channels is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(format), "1 to 8 channels.");
        if (format.SampleRate is < 8000 or > 384000) throw new ArgumentOutOfRangeException(nameof(format), "8 kHz to 384 kHz.");
    }
}
