// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Recorder/RecorderPointerTrack.swift and RecorderTypingTrack.swift, as Windows files.
// Deliberate changes: the magic is "NRPT" (typing: "NRTT"), version 1, little endian; the header carries both scales as doubles
// (upstream: floats); there is no PNG shape table, because the pointer image is the PointerShape enum stored as one byte per
// sample; the typing track is binary instead of JSON. Both decoders keep every whole record of a file that a crash cut short.
using System.Buffers.Binary;

namespace Notchly.Core.Recorder;

/// <summary>
/// Where the pointer went, when it was pressed, and which pointer it was, stored next to the master as pointer.bin. Packed binary
/// because it is written while a recording runs (ten minutes at 125 Hz is 75 000 samples, a megabyte here). Positions are
/// normalized to the recorded area, so a later crop or a different export size cannot invalidate the track.
/// </summary>
/// <remarks>
/// Layout, all little endian: header 32 bytes = magic "NRPT", u16 version (1), u16 reserved, u32 sampleCount, u32 clickCount,
/// f64 systemScale, f64 displayScale; then 16-byte samples = f32 time, f32 x, f32 y, u8 shape, u8 visible, u16 reserved; then 8-byte
/// clicks = f32 time, u32 isDown.
/// </remarks>
public sealed record RecorderPointerTrack : IEquatable<RecorderPointerTrack>
{
    public const int HeaderSize = 32, SampleSize = 16, ClickSize = 8;
    public const ushort Version = 1;
    private static ReadOnlySpan<byte> Magic => "NRPT"u8;

    public IReadOnlyList<PointerSample> Samples { get; init; } = [];
    public IReadOnlyList<PointerClick> Clicks { get; init; } = [];

    /// <summary>The pointer size the system was applying (taken from the system, not a preference), so a large pointer is neither missed nor counted twice.</summary>
    public double SystemScale { get; init; } = 1;

    /// <summary>Pixels per DIP of the recorded display, so a pointer measured in DIPs can be drawn at the size it really occupied.</summary>
    public double DisplayScale { get; init; } = 1;

    public bool IsEmpty => Samples.Count == 0;

    public bool Equals(RecorderPointerTrack? other) =>
        other is not null && SystemScale.Equals(other.SystemScale) && DisplayScale.Equals(other.DisplayScale)
        && Samples.SequenceEqual(other.Samples) && Clicks.SequenceEqual(other.Clicks);

    public override int GetHashCode() => HashCode.Combine(Samples.Count, Clicks.Count, SystemScale, DisplayScale);

    /// <summary>The shape a sample shows; an index outside the enum reads as the arrow.</summary>
    public static PointerShape ShapeAt(PointerSample sample) =>
        Enum.IsDefined((PointerShape)sample.ShapeIndex) ? (PointerShape)sample.ShapeIndex : PointerShape.Arrow;

    public byte[] Encoded()
    {
        var data = new byte[HeaderSize + Samples.Count * SampleSize + Clicks.Count * ClickSize];
        var span = data.AsSpan();
        Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], Version);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)Samples.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)Clicks.Count);
        BinaryPrimitives.WriteDoubleLittleEndian(span[16..], SystemScale);
        BinaryPrimitives.WriteDoubleLittleEndian(span[24..], DisplayScale);
        var offset = HeaderSize;
        foreach (var sample in Samples)
        {
            BinaryPrimitives.WriteSingleLittleEndian(span[offset..], (float)sample.Time);
            BinaryPrimitives.WriteSingleLittleEndian(span[(offset + 4)..], (float)sample.X);
            BinaryPrimitives.WriteSingleLittleEndian(span[(offset + 8)..], (float)sample.Y);
            span[offset + 12] = (byte)Math.Clamp(sample.ShapeIndex, 0, 255);
            span[offset + 13] = sample.IsVisible ? (byte)1 : (byte)0;
            offset += SampleSize;
        }
        foreach (var click in Clicks)
        {
            BinaryPrimitives.WriteSingleLittleEndian(span[offset..], (float)click.Time);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 4)..], click.IsDown ? 1u : 0u);
            offset += ClickSize;
        }
        return data;
    }

    /// <summary>
    /// Reads a track. A file cut short by a crash mid flush is truncated, not corrupt: every whole record is kept and the rest is
    /// dropped. Nothing, a wrong magic or a wrong version is an empty track; non finite records are skipped.
    /// </summary>
    public static RecorderPointerTrack Decoded(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || !data[..4].SequenceEqual(Magic)
            || BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) != Version)
            return new RecorderPointerTrack();

        var declaredSamples = (long)BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        var declaredClicks = (long)BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        var system = BinaryPrimitives.ReadDoubleLittleEndian(data[16..]);
        var display = BinaryPrimitives.ReadDoubleLittleEndian(data[24..]);

        var offset = HeaderSize;
        var sampleLimit = (int)Math.Min(declaredSamples, Math.Max(0, (data.Length - offset) / SampleSize));
        var samples = new List<PointerSample>(sampleLimit);
        for (var i = 0; i < sampleLimit; i++, offset += SampleSize)
        {
            float t = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
            float x = BinaryPrimitives.ReadSingleLittleEndian(data[(offset + 4)..]);
            float y = BinaryPrimitives.ReadSingleLittleEndian(data[(offset + 8)..]);
            if (!float.IsFinite(t) || !float.IsFinite(x) || !float.IsFinite(y)) continue;
            samples.Add(new PointerSample(t, x, y, data[offset + 12], data[offset + 13] != 0));
        }

        var clickLimit = (int)Math.Min(declaredClicks, Math.Max(0, (data.Length - offset) / ClickSize));
        var clicks = new List<PointerClick>(clickLimit);
        for (var i = 0; i < clickLimit; i++, offset += ClickSize)
        {
            float t = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
            var down = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..]);
            if (float.IsFinite(t)) clicks.Add(new PointerClick(t, down != 0));
        }

        return new RecorderPointerTrack
        {
            Samples = samples,
            Clicks = clicks,
            SystemScale = double.IsFinite(system) && system > 0 ? system : 1,
            DisplayScale = double.IsFinite(display) && display > 0 ? display : 1,
        };
    }

    /// <summary>The same for a file's bytes; null (no file) is no track.</summary>
    public static RecorderPointerTrack Decoded(byte[]? data) => data is null ? new RecorderPointerTrack() : Decoded(data.AsSpan());
}

/// <summary>
/// Moments when typing happened during one recording (typing.bin). No key or text is kept, only when a key went down, in seconds
/// from the start of the recording with pauses removed.
/// </summary>
/// <remarks>Layout, little endian: magic "NRTT", u16 version (1), u16 reserved, u32 count, then count f64 times.</remarks>
public sealed record RecorderTypingTrack : IEquatable<RecorderTypingTrack>
{
    public const int HeaderSize = 12, TimeSize = 8;
    public const ushort Version = 1;
    private static ReadOnlySpan<byte> Magic => "NRTT"u8;

    public IReadOnlyList<double> Times { get; init; } = [];

    public bool IsEmpty => Times.Count == 0;

    public bool Equals(RecorderTypingTrack? other) => other is not null && Times.SequenceEqual(other.Times);

    public override int GetHashCode() => Times.Count;

    public byte[] Encoded()
    {
        var data = new byte[HeaderSize + Times.Count * TimeSize];
        var span = data.AsSpan();
        Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], Version);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)Times.Count);
        var offset = HeaderSize;
        foreach (var time in Times)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(span[offset..], time);
            offset += TimeSize;
        }
        return data;
    }

    /// <summary>Reads a track, keeping every whole time of a truncated file; a wrong magic or version, or no file, is an empty track. Non finite times are skipped.</summary>
    public static RecorderTypingTrack Decoded(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || !data[..4].SequenceEqual(Magic)
            || BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) != Version)
            return new RecorderTypingTrack();
        var declared = (long)BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        var limit = (int)Math.Min(declared, Math.Max(0, (data.Length - HeaderSize) / TimeSize));
        var times = new List<double>(limit);
        for (var i = 0; i < limit; i++)
        {
            var time = BinaryPrimitives.ReadDoubleLittleEndian(data[(HeaderSize + i * TimeSize)..]);
            if (double.IsFinite(time)) times.Add(time);
        }
        return new RecorderTypingTrack { Times = times };
    }

    public static RecorderTypingTrack Decoded(byte[]? data) => data is null ? new RecorderTypingTrack() : Decoded(data.AsSpan());
}
