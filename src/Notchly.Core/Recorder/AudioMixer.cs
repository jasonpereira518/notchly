// SPDX-License-Identifier: GPL-3.0-or-later
// No upstream file (see WavFile.cs). Upstream lets AVFoundation do this: RecorderComposition.swift lays the kept ranges of the
// recording's audio tracks end to end, scales them for the export speed with spectral time-pitch processing, and applies each track's
// gain and mute through an AVAudioMix. Windows mixes the sources itself, so this is that job in plain arithmetic.
namespace Notchly.Core.Recorder;

/// <summary>One recorded audio source in a mix: where its samples come from, how loud, and whether it is muted.</summary>
public sealed record AudioMixInput(IAudioFrameSource Source, double Gain = 1, bool IsMuted = false)
{
    /// <summary>The gain the mix applies: 0...1, and 0 when muted or when the gain is not a number.</summary>
    public double EffectiveGain => IsMuted || double.IsNaN(Gain) ? 0 : Math.Clamp(Gain, 0, 1);

    /// <summary>An input over interleaved stereo samples in memory.</summary>
    public static AudioMixInput FromSamples(float[] interleavedStereo, double gain = 1, bool isMuted = false) =>
        new(new AudioMemorySource(interleavedStereo), gain, isMuted);
}

/// <summary>
/// What an export hears: the inputs, the source ranges that survive trim and cuts (seconds on the recording timeline, which is where every
/// input starts at zero), and the export speed. The ranges are laid end to end; each cut leaves a 5 ms crossfade at its seam; the
/// result plays at the speed by resampling, so pitch follows speed.
/// </summary>
public sealed class AudioMixPlan
{
    /// <summary>The length of the crossfade at every cut seam.</summary>
    public const double CrossfadeSeconds = 0.005;

    internal readonly record struct Segment(long SourceStart, long Length, long EditedStart, int Crossfade);

    internal Segment[] Segments { get; }

    /// <param name="inputs">The sources to sum; none gives silence.</param>
    /// <param name="keptRanges">Source seconds that stay, in any order; empty, backwards or non-finite ones are dropped, overlapping ones merged.</param>
    /// <param name="speed">Export speed; unusable values play at 1 and the rest is kept within 0.25...4.</param>
    /// <param name="sampleRate">Frames a second of the inputs and of the result.</param>
    public AudioMixPlan(IReadOnlyList<AudioMixInput> inputs, IReadOnlyList<(double Start, double End)> keptRanges, double speed = 1,
        int sampleRate = 48000)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(keptRanges);
        if (sampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        Inputs = inputs;
        Speed = ExportFrameClock.SanitizedSpeed(speed);
        SampleRate = sampleRate;

        var frames = new List<(long Start, long End)>();
        foreach (var (start, end) in keptRanges)
        {
            if (double.IsNaN(start) || double.IsNaN(end) || double.IsInfinity(start) || double.IsInfinity(end)) continue;
            var s = Math.Max(0, (long)Math.Round(start * sampleRate));
            var e = (long)Math.Round(end * sampleRate);
            if (e > s) frames.Add((s, e));
        }
        frames.Sort();
        var merged = new List<(long Start, long End)>();
        foreach (var range in frames)
        {
            if (merged.Count > 0 && range.Start <= merged[^1].End) merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, range.End));
            else merged.Add(range);
        }

        var crossfade = (int)Math.Round(CrossfadeSeconds * sampleRate);
        Segments = new Segment[merged.Count];
        long edited = 0;
        for (var i = 0; i < merged.Count; i++)
        {
            var length = merged[i].End - merged[i].Start;
            Segments[i] = new Segment(merged[i].Start, length, edited, i == 0 ? 0 : (int)Math.Min(crossfade, length));
            edited += length;
        }
        EditedFrames = edited;
        OutputFrames = (long)Math.Floor(edited / Speed + 1e-9);
    }

    public IReadOnlyList<AudioMixInput> Inputs { get; }

    /// <summary>The export speed after clamping.</summary>
    public double Speed { get; }

    public int SampleRate { get; }

    /// <summary>The frames of the edited timeline: the kept ranges added up, before speed.</summary>
    public long EditedFrames { get; }

    /// <summary>The frames the mix produces: the edited frames divided by the speed.</summary>
    public long OutputFrames { get; }

    public double OutputDuration => (double)OutputFrames / SampleRate;

    /// <summary>The number of seams (cuts) that carry a crossfade.</summary>
    public int SeamCount => Math.Max(0, Segments.Length - 1);
}

/// <summary>
/// Renders an <see cref="AudioMixPlan"/> to interleaved 48 kHz stereo floats. Reading is sequential and in blocks; every buffer is made
/// when the mixer is, so rendering does not allocate. Not thread safe.
/// </summary>
public sealed class AudioMixer
{
    /// <summary>Peaks above this are bent toward 0 dBFS; everything below passes through untouched (-0.45 dBFS).</summary>
    public const float LimiterKnee = 0.95f;

    private const int BlockFrames = 4096;

    private readonly AudioMixPlan _plan;
    private readonly float[] _edited, _fade, _scratch;
    private long _position;

    public AudioMixer(AudioMixPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _plan = plan;
        var edited = (int)Math.Ceiling(BlockFrames * plan.Speed) + 3;
        _edited = new float[edited * 2];
        _fade = new float[Math.Max(edited, 1) * 2];
        _scratch = new float[Math.Max(edited, 1) * 2];
    }

    public AudioMixPlan Plan => _plan;

    /// <summary>The next output frame to be read.</summary>
    public long Position => _position;

    public long OutputFrames => _plan.OutputFrames;

    /// <summary>Starts again from the first frame.</summary>
    public void Reset() => _position = 0;

    /// <summary>Moves the next read to an output frame, held within the mix.</summary>
    public void Seek(long outputFrame) => _position = Math.Clamp(outputFrame, 0, _plan.OutputFrames);

    /// <summary>Fills <paramref name="destination"/> (two samples a frame) with the next frames; returns how many frames it wrote, fewer at the end.</summary>
    public int Read(Span<float> destination)
    {
        var wanted = (int)Math.Min(destination.Length / 2, _plan.OutputFrames - _position);
        var done = 0;
        while (done < wanted)
        {
            var n = Math.Min(BlockFrames, wanted - done);
            RenderBlock(_position, n, destination.Slice(done * 2, n * 2));
            _position += n;
            done += n;
        }
        return done;
    }

    /// <summary>Renders everything that is left to a sink, <paramref name="blockFrames"/> frames at a time.</summary>
    public void Render(AudioSampleSink sink, int blockFrames = 4800)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var buffer = new float[Math.Max(1, blockFrames) * 2];
        while (true)
        {
            var frames = Read(buffer);
            if (frames == 0) return;
            sink(buffer.AsSpan(0, frames * 2));
        }
    }

    /// <summary>The whole mix in one array. Only for short mixes and tests.</summary>
    public static float[] RenderAll(AudioMixPlan plan)
    {
        if (plan.OutputFrames * 2 > Array.MaxLength) throw new InvalidOperationException("The mix is too long to hold in memory.");
        var all = new float[plan.OutputFrames * 2];
        new AudioMixer(plan).Read(all);
        return all;
    }

    /// <summary>
    /// Keeps a sample within ±1: unchanged up to the knee at 0.95, then a smooth curve that approaches 1 and does not pass it, however
    /// loud the sum of the inputs gets. Not a number is silence.
    /// </summary>
    public static float SoftLimit(float x)
    {
        if (float.IsNaN(x)) return 0;
        var magnitude = MathF.Abs(x);
        if (magnitude <= LimiterKnee) return x;
        var room = 1 - LimiterKnee;
        var limited = LimiterKnee + room * MathF.Tanh((magnitude - LimiterKnee) / room);
        limited = Math.Min(limited, 1f);
        return x < 0 ? -limited : limited;
    }

    // MARK: - Rendering

    private void RenderBlock(long outputStart, int frames, Span<float> destination)
    {
        var speed = _plan.Speed;
        if (speed == 1)
        {
            RenderEdited(outputStart, frames, destination);
        }
        else
        {
            var first = (long)Math.Floor(outputStart * speed);
            var lastNeeded = (long)Math.Floor((outputStart + frames - 1) * speed) + 1;
            lastNeeded = Math.Min(lastNeeded, _plan.EditedFrames - 1);
            var count = (int)(lastNeeded - first + 1);
            RenderEdited(first, count, _edited);
            for (var i = 0; i < frames; i++)
            {
                var position = (outputStart + i) * speed;
                var floor = Math.Floor(position);
                var fraction = (float)(position - floor);
                var k = (int)((long)floor - first);
                var k1 = Math.Min(k + 1, count - 1);
                var l0 = _edited[k * 2];
                var r0 = _edited[k * 2 + 1];
                destination[i * 2] = l0 + (_edited[k1 * 2] - l0) * fraction;
                destination[i * 2 + 1] = r0 + (_edited[k1 * 2 + 1] - r0) * fraction;
            }
        }
        for (var i = 0; i < frames * 2; i++) destination[i] = SoftLimit(destination[i]);
    }

    /// <summary>Fills edited-timeline frames [<paramref name="start"/>, start + count) with the summed inputs, the crossfades included.</summary>
    private void RenderEdited(long start, int count, Span<float> destination)
    {
        var segments = _plan.Segments;
        // The last segment that begins at or before the first frame.
        int low = 0, high = segments.Length - 1;
        while (low < high)
        {
            var mid = (low + high + 1) >> 1;
            if (segments[mid].EditedStart <= start) low = mid; else high = mid - 1;
        }
        var written = 0;
        for (var s = low; s < segments.Length && written < count; s++)
        {
            var segment = segments[s];
            var offset = start + written - segment.EditedStart;
            var available = (int)Math.Min(segment.Length - offset, count - written);
            if (available <= 0) continue;
            var target = destination.Slice(written * 2, available * 2);

            var fading = 0;
            if (offset < segment.Crossfade) fading = (int)Math.Min(available, segment.Crossfade - offset);
            if (fading > 0)
            {
                // The seam: the end of the range before it carries on for a moment while this range fades in.
                var previous = segments[s - 1];
                var outgoing = _fade.AsSpan(0, fading * 2);
                Mix(segment.SourceStart + offset, fading, target[..(fading * 2)]);
                Mix(previous.SourceStart + previous.Length + offset, fading, outgoing);
                for (var i = 0; i < fading; i++)
                {
                    var weight = (float)(offset + i) / segment.Crossfade;
                    target[i * 2] = outgoing[i * 2] * (1 - weight) + target[i * 2] * weight;
                    target[i * 2 + 1] = outgoing[i * 2 + 1] * (1 - weight) + target[i * 2 + 1] * weight;
                }
            }
            if (available > fading) Mix(segment.SourceStart + offset + fading, available - fading, target[(fading * 2)..]);
            written += available;
        }
        // Past the end of the edited timeline (only reachable by rounding) there is nothing to play.
        if (written < count) destination.Slice(written * 2, (count - written) * 2).Clear();
    }

    /// <summary>Sums every audible input's frames from <paramref name="sourceFrame"/> into <paramref name="destination"/>, each at its gain.</summary>
    private void Mix(long sourceFrame, int frames, Span<float> destination)
    {
        var target = destination[..(frames * 2)];
        target.Clear();
        var inputs = _plan.Inputs;
        for (var n = 0; n < inputs.Count; n++)
        {
            var input = inputs[n];
            var gain = (float)input.EffectiveGain;
            if (gain <= 0) continue;
            var piece = _scratch.AsSpan(0, frames * 2);
            if (input.Source.ReadFrames(sourceFrame, piece) == 0) continue;
            if (gain == 1) for (var i = 0; i < target.Length; i++) target[i] += piece[i];
            else for (var i = 0; i < target.Length; i++) target[i] += piece[i] * gain;
        }
    }
}
