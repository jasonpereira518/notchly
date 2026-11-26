// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Recorder/RecorderSampleTiming.swift: shifting a sample buffer's timestamps onto the
// recording's clock without changing its cadence. Upstream works on CMSampleBuffer and CMSyncConvertTime; here a buffer is its list
// of timing entries and a clock is a linear mapping onto the shared QPC-seconds clock. The data itself never moves.
namespace Notchly.Core.Recorder;

/// <summary>
/// One timing entry of a sample buffer, in seconds. A missing (or non finite) timestamp or duration is "invalid", for example the
/// unknown duration of a video frame; invalid values are carried through unchanged. A PCM buffer is one entry whose duration is per sample.
/// </summary>
public readonly record struct RecorderSampleTime(double? Presentation, double? Decode = null, double? Duration = null);

/// <summary>A linear clock relation: <c>SourceAnchor</c> on the source clock is <c>TargetAnchor</c> on the target, at <c>Rate</c> target seconds per source second.</summary>
public readonly record struct RecorderClockMapping(double SourceAnchor, double TargetAnchor, double Rate = 1)
{
    /// <summary>The same instant on the target clock.</summary>
    public double Convert(double sourceTime) => TargetAnchor + (sourceTime - SourceAnchor) * Rate;
}

public static class RecorderSampleTiming
{
    private static bool IsNumeric(double? value) => value is { } v && double.IsFinite(v);

    /// <summary>
    /// Converts a buffer's first presentation time from one clock to another and shifts every entry by the same offset, so the
    /// epoch changes but audio samples are not stretched. Null when the buffer has no valid presentation time.
    /// </summary>
    public static IReadOnlyList<RecorderSampleTime>? Converted(IReadOnlyList<RecorderSampleTime> entries, RecorderClockMapping mapping)
    {
        if (entries.Count == 0 || !IsNumeric(entries[0].Presentation)) return null;
        return Retimed(entries, mapping.Convert(entries[0].Presentation!.Value));
    }

    /// <summary>
    /// Shifts timestamps without changing the cadence: the first entry's presentation time lands on <paramref name="time"/>, every
    /// other valid presentation and decode time moves by the same offset, durations stay. Null for an empty buffer, an invalid
    /// first presentation time or an invalid destination.
    /// </summary>
    public static IReadOnlyList<RecorderSampleTime>? Retimed(IReadOnlyList<RecorderSampleTime> entries, double time)
    {
        if (entries.Count == 0 || !IsNumeric(entries[0].Presentation) || !double.IsFinite(time)) return null;
        var offset = time - entries[0].Presentation!.Value;
        return entries.Select(entry => entry with
        {
            Presentation = IsNumeric(entry.Presentation) ? entry.Presentation + offset : entry.Presentation,
            Decode = IsNumeric(entry.Decode) ? entry.Decode + offset : entry.Decode,
        }).ToList();
    }

    /// <summary>When the audio frame at <paramref name="index"/> of a buffer that starts at <paramref name="start"/> plays, at its sample rate.</summary>
    public static double AudioFrameTime(double start, int index, int sampleRate) => start + (double)index / sampleRate;
}
