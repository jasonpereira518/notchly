// SPDX-License-Identifier: GPL-3.0-or-later
// No upstream file (see WavFile.cs). Upstream draws the timeline's audio waveform from AVAssetReader samples; this reduces recorded
// samples to the minimum and maximum of each horizontal bin so any UI can draw the same picture from a WAV on Windows.
namespace Notchly.Core.Recorder;

/// <summary>The lowest and highest sample of one bin, each within -1...1.</summary>
public readonly record struct WaveformBin(float Min, float Max)
{
    /// <summary>The larger of the two magnitudes: how tall the bin draws from the centre line.</summary>
    public float Peak => Math.Max(Math.Abs(Min), Math.Abs(Max));
}

public static class WaveformPeaks
{
    /// <summary>
    /// Reduces interleaved samples to <paramref name="bins"/> bins of equal length in frames (every channel counts toward a bin's range).
    /// With fewer frames than bins each bin still covers one frame (neighbouring bins share it), so a short clip is stretched across the width. No samples give silent bins. Samples are held to -1...1.
    /// </summary>
    public static WaveformBin[] Compute(ReadOnlySpan<float> samples, int bins, int channels = 1)
    {
        if (bins < 0) throw new ArgumentOutOfRangeException(nameof(bins));
        var result = new WaveformBin[bins];
        Compute(samples, result, channels);
        return result;
    }

    public static void Compute(ReadOnlySpan<float> samples, Span<WaveformBin> destination, int channels = 1)
    {
        if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
        var frames = samples.Length / channels;
        var bins = destination.Length;
        for (var b = 0; b < bins; b++)
        {
            var (start, end) = BinFrames(b, bins, frames);
            if (start >= frames)
            {
                destination[b] = default;
                continue;
            }
            float min = float.MaxValue, max = float.MinValue;
            for (var i = (int)start * channels; i < (int)end * channels; i++)
            {
                var v = float.IsNaN(samples[i]) ? 0 : samples[i];
                if (v < min) min = v;
                if (v > max) max = v;
            }
            destination[b] = new WaveformBin(Clamp(min), Clamp(max));
        }
    }

    /// <summary>
    /// The same reduction over a source of stereo frames (a WAV of any length), read in blocks. Both channels count. The frame range
    /// of every bin is the same as for <see cref="Compute(ReadOnlySpan{float}, int, int)"/> over the whole file.
    /// </summary>
    public static WaveformBin[] Compute(IAudioFrameSource source, int bins, int blockFrames = 16384)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (bins < 0) throw new ArgumentOutOfRangeException(nameof(bins));
        var frames = source.FrameCount;
        var result = new WaveformBin[bins];
        var buffer = new float[Math.Max(1, blockFrames) * 2];
        for (var b = 0; b < bins; b++)
        {
            var (start, end) = BinFrames(b, bins, frames);
            if (start >= frames) continue;
            float min = float.MaxValue, max = float.MinValue;
            for (var at = start; at < end; at += blockFrames)
            {
                var n = (int)Math.Min(blockFrames, end - at);
                source.ReadFrames(at, buffer.AsSpan(0, n * 2));
                for (var i = 0; i < n * 2; i++)
                {
                    var v = float.IsNaN(buffer[i]) ? 0 : buffer[i];
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }
            result[b] = new WaveformBin(Clamp(min), Clamp(max));
        }
        return result;
    }

    /// <summary>The frames [start, end) that bin <paramref name="bin"/> of <paramref name="bins"/> covers in a file of <paramref name="frames"/>.</summary>
    public static (long Start, long End) BinFrames(int bin, int bins, long frames)
    {
        var start = frames * bin / bins;
        var end = Math.Max(start + 1, frames * (bin + 1) / bins);
        return (start, Math.Min(end, frames));
    }

    private static float Clamp(float v) => float.IsNaN(v) ? 0 : Math.Clamp(v, -1f, 1f);
}
