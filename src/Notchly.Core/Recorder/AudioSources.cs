// SPDX-License-Identifier: GPL-3.0-or-later
// No upstream file (see WavFile.cs): Windows keeps each recorded audio source as its own 48 kHz stereo WAV, so the exporter, the
// timeline waveform and the tests need one way to read samples from memory or from a WAV, and one way to convert to and from 16 bit.
using System.Buffers;

namespace Notchly.Core.Recorder;

/// <summary>Receives blocks of interleaved samples as they are produced; the span is valid only during the call.</summary>
public delegate void AudioSampleSink(ReadOnlySpan<float> interleaved);

/// <summary>A source of interleaved stereo float frames at the recorder's sample rate, addressed by frame number.</summary>
public interface IAudioFrameSource
{
    /// <summary>How many frames the source holds.</summary>
    long FrameCount { get; }

    /// <summary>
    /// Fills <paramref name="stereo"/> (two samples a frame, left first) with frames from <paramref name="startFrame"/>. Frames beyond
    /// the end of the source are silence. Returns how many frames came from the source itself.
    /// </summary>
    int ReadFrames(long startFrame, Span<float> stereo);
}

/// <summary>Interleaved stereo samples in memory.</summary>
public sealed class AudioMemorySource : IAudioFrameSource
{
    private readonly ReadOnlyMemory<float> _samples;

    public AudioMemorySource(ReadOnlyMemory<float> interleavedStereo)
    {
        if (interleavedStereo.Length % 2 != 0) throw new ArgumentException("Stereo samples come in pairs.", nameof(interleavedStereo));
        _samples = interleavedStereo;
    }

    public long FrameCount => _samples.Length / 2;

    public int ReadFrames(long startFrame, Span<float> stereo)
    {
        var frames = stereo.Length / 2;
        var available = (int)Math.Clamp(FrameCount - startFrame, 0, frames);
        if (available > 0) _samples.Span.Slice((int)(startFrame * 2), available * 2).CopyTo(stereo);
        stereo[(available * 2)..].Clear();
        return available;
    }
}

/// <summary>
/// A WAV file read through a stream: float32 or PCM16, mono or stereo (mono is played to both sides, more channels keep the first
/// two). Nothing is loaded up front, so an hour of audio costs only the block being mixed.
/// </summary>
public sealed class AudioWavSource : IAudioFrameSource, IDisposable
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private float[] _scratch = Array.Empty<float>();

    public AudioWavSource(Stream stream, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _stream = stream;
        _leaveOpen = leaveOpen;
        Info = WavFile.ReadHeader(stream);
    }

    public WavInfo Info { get; }

    public long FrameCount => Info.FrameCount;

    public int ReadFrames(long startFrame, Span<float> stereo)
    {
        var frames = stereo.Length / 2;
        var available = (int)Math.Clamp(FrameCount - startFrame, 0, frames);
        var channels = Info.Format.Channels;
        if (available > 0)
        {
            if (channels == 2)
            {
                WavFile.ReadSamples(_stream, Info, startFrame, stereo[..(available * 2)]);
            }
            else
            {
                var need = available * channels;
                if (_scratch.Length < need) _scratch = new float[need];
                WavFile.ReadSamples(_stream, Info, startFrame, _scratch.AsSpan(0, need));
                for (var i = 0; i < available; i++)
                {
                    var left = _scratch[i * channels];
                    stereo[i * 2] = left;
                    stereo[i * 2 + 1] = channels == 1 ? left : _scratch[i * channels + 1];
                }
            }
        }
        stereo[(available * 2)..].Clear();
        return available;
    }

    public void Dispose()
    {
        if (!_leaveOpen) _stream.Dispose();
    }
}

/// <summary>Conversion between float samples and 16 bit integers: scaled by 32768, rounded to the nearest, no dither.</summary>
public static class AudioPcm16
{
    /// <summary>The 16 bit value of a float sample: round(x * 32768), held within -32768...32767. NaN is silence.</summary>
    public static short FromFloat(float sample)
    {
        if (float.IsNaN(sample)) return 0;
        var scaled = MathF.Round(sample * 32768f, MidpointRounding.AwayFromZero);
        return scaled >= 32767f ? (short)32767 : scaled <= -32768f ? (short)-32768 : (short)scaled;
    }

    public static float ToFloat(short sample) => sample / 32768f;

    public static void FromFloat(ReadOnlySpan<float> source, Span<short> destination)
    {
        if (destination.Length < source.Length) throw new ArgumentException("The destination is shorter than the source.", nameof(destination));
        for (var i = 0; i < source.Length; i++) destination[i] = FromFloat(source[i]);
    }

    public static void ToFloat(ReadOnlySpan<short> source, Span<float> destination)
    {
        if (destination.Length < source.Length) throw new ArgumentException("The destination is shorter than the source.", nameof(destination));
        for (var i = 0; i < source.Length; i++) destination[i] = ToFloat(source[i]);
    }

    /// <summary>Converts a long run of floats to 16 bit in blocks and hands each block to <paramref name="write"/>, without a copy of the whole.</summary>
    public static void Convert(ReadOnlySpan<float> source, Action<ReadOnlySpan<short>> write, int blockSamples = 8192)
    {
        ArgumentNullException.ThrowIfNull(write);
        var buffer = ArrayPool<short>.Shared.Rent(blockSamples);
        try
        {
            for (var offset = 0; offset < source.Length; offset += blockSamples)
            {
                var n = Math.Min(blockSamples, source.Length - offset);
                FromFloat(source.Slice(offset, n), buffer);
                write(buffer.AsSpan(0, n));
            }
        }
        finally
        {
            ArrayPool<short>.Shared.Return(buffer);
        }
    }
}
