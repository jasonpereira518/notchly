// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the GIF sampling clock described in upstream docs/recorder-export-speed.md and used by RecorderExporter.exportGIF: output
// picture n is taken at n / fps on the speed-scaled timeline, which is the edited timeline (trim and cuts already applied) played
// faster or slower. The exporter there reads a composed AVComposition; here the same mapping is plain arithmetic over the kept ranges.
namespace Notchly.Core.Recorder;

/// <summary>
/// Which moment of the recording each exported picture shows. The kept source ranges (trim and cuts already applied) are laid end to
/// end into the edited timeline; the export plays that timeline at <c>speed</c>, so output picture n sits at n/fps seconds of output,
/// which is n/fps*speed seconds into the edited timeline, which this maps back to a source time.
/// </summary>
public sealed class ExportFrameClock
{
    public const double MinimumSpeed = 0.25;
    public const double MaximumSpeed = 4;

    private readonly (double Start, double End)[] _ranges;
    private readonly double[] _editedStart;

    /// <param name="keptRanges">The source ranges that survive trim and cuts, in seconds; empty, backwards or non-finite ones are ignored.</param>
    /// <param name="fps">Pictures per second of output.</param>
    /// <param name="speed">Export speed; unusable values play at 1 and the rest is kept within 0.25...4.</param>
    public ExportFrameClock(IReadOnlyList<(double Start, double End)> keptRanges, int fps, double speed = 1)
    {
        ArgumentNullException.ThrowIfNull(keptRanges);
        if (fps <= 0) throw new ArgumentOutOfRangeException(nameof(fps));
        Fps = fps;
        Speed = SanitizedSpeed(speed);
        var kept = new List<(double Start, double End)>();
        foreach (var (start, end) in keptRanges)
        {
            if (double.IsNaN(start) || double.IsNaN(end) || double.IsInfinity(start) || double.IsInfinity(end)) continue;
            if (end > start) kept.Add((start, end));
        }
        _ranges = kept.ToArray();
        _editedStart = new double[_ranges.Length];
        var edited = 0.0;
        for (var i = 0; i < _ranges.Length; i++)
        {
            _editedStart[i] = edited;
            edited += _ranges[i].End - _ranges[i].Start;
        }
        EditedDuration = edited;
    }

    public int Fps { get; }

    public double Speed { get; }

    /// <summary>The length of the edited timeline: the kept ranges added up, before speed.</summary>
    public double EditedDuration { get; }

    /// <summary>The length of the export: the edited duration divided by the speed.</summary>
    public double OutputDuration => EditedDuration / Speed;

    /// <summary>How many pictures the export has; zero for an entirely cut recording.</summary>
    public int FrameCount => GifSizing.FrameCount(OutputDuration, Fps);

    /// <summary>A speed that is unusable plays at 1; the rest is kept within 0.25...4.</summary>
    public static double SanitizedSpeed(double speed)
    {
        if (double.IsNaN(speed) || double.IsInfinity(speed) || speed <= 0) return 1;
        return Math.Min(MaximumSpeed, Math.Max(MinimumSpeed, speed));
    }

    /// <summary>Where picture <paramref name="index"/> sits on the output timeline, in seconds.</summary>
    public double OutputTime(int index) => (double)index / Fps;

    /// <summary>Where picture <paramref name="index"/> sits on the edited timeline, in seconds: output time times the speed.</summary>
    public double EditedTime(int index) => OutputTime(index) * Speed;

    /// <summary>
    /// The source time of picture <paramref name="index"/>, or null when it is beyond the end of the edited timeline. A time that falls
    /// exactly on the seam of a cut belongs to the range after it.
    /// </summary>
    public double? SourceTime(int index) => SourceTimeForEdited(EditedTime(index));

    /// <summary>Maps a time on the edited timeline back to a time in the source recording; null past the end or before the start.</summary>
    public double? SourceTimeForEdited(double editedTime)
    {
        if (_ranges.Length == 0 || double.IsNaN(editedTime) || editedTime < 0 || editedTime > EditedDuration) return null;
        // The last range whose edited start is not after the time; binary search over the cumulative starts.
        int low = 0, high = _ranges.Length - 1;
        while (low < high)
        {
            var mid = (low + high + 1) >> 1;
            if (_editedStart[mid] <= editedTime) low = mid; else high = mid - 1;
        }
        var range = _ranges[low];
        var offset = editedTime - _editedStart[low];
        return Math.Min(range.End, range.Start + offset);
    }

    /// <summary>The edited time of a source time that lies inside a kept range; null inside a cut or outside the clip.</summary>
    public double? EditedTimeForSource(double sourceTime)
    {
        for (var i = 0; i < _ranges.Length; i++)
        {
            if (sourceTime >= _ranges[i].Start && sourceTime <= _ranges[i].End)
                return _editedStart[i] + (sourceTime - _ranges[i].Start);
        }
        return null;
    }

    /// <summary>The source time of every picture, in order. Pictures past the edited end (rounding at the last frame) hold the final moment.</summary>
    public IEnumerable<double> SourceTimes()
    {
        var count = FrameCount;
        var last = _ranges.Length == 0 ? 0 : _ranges[^1].End;
        for (var i = 0; i < count; i++) yield return SourceTime(i) ?? last;
    }
}
