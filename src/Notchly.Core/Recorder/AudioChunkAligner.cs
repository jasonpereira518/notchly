// SPDX-License-Identifier: GPL-3.0-or-later
// No upstream file (see WavFile.cs). Upstream appends audio buffers to AVAssetWriter inputs with their presentation timestamps and
// RecorderSampleTiming.swift / the pause clock shift them over pauses. WAV files have no timestamps, so this places each captured
// chunk at its place in the recording by writing silence for gaps, so a sample's position in the file is its time in the recording.
namespace Notchly.Core.Recorder;

/// <summary>
/// Turns chunks that carry the host clock's time into a continuous run of samples on the recording timeline. Each chunk says when its
/// first frame was captured (seconds on the host clock, such as the QPC time WASAPI reports) and how many frames it holds; a mapping
/// turns host time into recording time, which is host time with the pauses taken out (null while paused). The sink receives exactly the
/// samples that belong in the file, in order, with silence where nothing was captured.
/// </summary>
/// <remarks>
/// Every chunk is placed by its own timestamp against the total already written, so the error never accumulates: a device clock that is
/// a little slow or fast adds a gap or an overlap of a few frames now and then, and these are absorbed while they stay within the
/// tolerance (5 ms) and corrected as soon as they pass it. An hour in, the file is still within the tolerance of the real time.
/// </remarks>
public sealed class AudioChunkAligner
{
    /// <summary>A gap or overlap up to this long is jitter, not a gap in the audio.</summary>
    public const double DefaultToleranceSeconds = 0.005;

    private const int SilenceBlockFrames = 4800;

    private readonly Func<double, double?> _hostToRecording;
    private readonly AudioSampleSink _sink;
    private readonly int _channels;
    private readonly long _toleranceFrames;
    private readonly float[] _silence;

    /// <param name="hostToRecording">Recording seconds for a host time, or null when that moment was inside a pause.</param>
    /// <param name="sink">Receives the aligned samples, interleaved.</param>
    /// <param name="sampleRate">Frames a second.</param>
    /// <param name="channels">Samples a frame.</param>
    /// <param name="toleranceSeconds">How much jitter is absorbed rather than corrected.</param>
    public AudioChunkAligner(Func<double, double?> hostToRecording, AudioSampleSink sink, int sampleRate = 48000, int channels = 2,
        double toleranceSeconds = DefaultToleranceSeconds)
    {
        ArgumentNullException.ThrowIfNull(hostToRecording);
        ArgumentNullException.ThrowIfNull(sink);
        if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
        if (double.IsNaN(toleranceSeconds) || toleranceSeconds < 0) throw new ArgumentOutOfRangeException(nameof(toleranceSeconds));
        _hostToRecording = hostToRecording;
        _sink = sink;
        SampleRate = sampleRate;
        _channels = channels;
        _toleranceFrames = (long)Math.Round(toleranceSeconds * sampleRate);
        _silence = new float[SilenceBlockFrames * channels];
    }

    public int SampleRate { get; }

    /// <summary>Frames given to the sink so far: the recording timeline's length covered.</summary>
    public long FramesWritten { get; private set; }

    /// <summary>Frames of silence the aligner made for gaps and for padding.</summary>
    public long SilenceFrames { get; private set; }

    /// <summary>Frames left out because they were captured while paused or overlapped what was written.</summary>
    public long DroppedFrames { get; private set; }

    /// <summary>The recording time the written audio reaches, in seconds.</summary>
    public double WrittenSeconds => (double)FramesWritten / SampleRate;

    /// <summary>Places one captured chunk. Chunks must come in the order they were captured.</summary>
    /// <param name="hostStartSeconds">The host clock time of the chunk's first frame.</param>
    /// <param name="interleaved">The chunk's samples, interleaved.</param>
    public void Add(double hostStartSeconds, ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / _channels;
        if (frames == 0) return;

        long first = 0;
        var count = frames;
        var startTime = Map(hostStartSeconds, 0);
        var endTime = Map(hostStartSeconds, frames - 1);
        if (startTime is null && endTime is null)
        {
            DroppedFrames += frames;
            return;
        }
        if (startTime is null)
        {
            // The chunk began inside a pause and ended after it: keep what came after the pause.
            var lo = 0;
            var hi = frames - 1;
            while (hi - lo > 1)
            {
                var mid = (lo + hi) / 2;
                if (Map(hostStartSeconds, mid) is null) lo = mid; else hi = mid;
            }
            first = hi;
            count = frames - hi;
            startTime = Map(hostStartSeconds, hi);
        }
        else if (endTime is null)
        {
            // The chunk began before a pause and ran into it: keep what came before.
            var lo = 0;
            var hi = frames - 1;
            while (hi - lo > 1)
            {
                var mid = (lo + hi) / 2;
                if (Map(hostStartSeconds, mid) is null) hi = mid; else lo = mid;
            }
            count = hi;
        }
        DroppedFrames += frames - count;

        var position = (long)Math.Round(startTime!.Value * SampleRate);
        var gap = position - FramesWritten;
        if (gap > _toleranceFrames)
        {
            WriteSilence(gap);
        }
        else if (gap < -_toleranceFrames)
        {
            // Overlap past the tolerance: the earlier part of this chunk is already in the file.
            var skip = -gap;
            if (skip >= count)
            {
                DroppedFrames += count;
                return;
            }
            first += skip;
            count -= (int)skip;
            DroppedFrames += skip;
        }
        _sink(interleaved.Slice((int)first * _channels, count * _channels));
        FramesWritten += count;
    }

    /// <summary>Appends silence until the audio reaches <paramref name="recordingSeconds"/>; does nothing when it already does.</summary>
    public void PadTo(double recordingSeconds)
    {
        if (double.IsNaN(recordingSeconds) || double.IsInfinity(recordingSeconds)) return;
        var target = (long)Math.Round(recordingSeconds * SampleRate);
        if (target > FramesWritten) WriteSilence(target - FramesWritten);
    }

    private double? Map(double hostStart, int frameOffset) => _hostToRecording(hostStart + (double)frameOffset / SampleRate);

    private void WriteSilence(long frames)
    {
        var remaining = frames;
        while (remaining > 0)
        {
            var n = (int)Math.Min(remaining, SilenceBlockFrames);
            _sink(_silence.AsSpan(0, n * _channels));
            remaining -= n;
        }
        FramesWritten += frames;
        SilenceFrames += frames;
    }
}
