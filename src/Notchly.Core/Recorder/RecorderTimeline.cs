// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Recorder/RecorderTimeline.swift: the editable timeline (cuts, zoom segments, block
// moving and stretching, the two clocks). Skipped because they belong to the motion slice: zoomState (ramp easing) and
// generatedSegments (click clustering); the edit document takes generated segments from the caller instead.
namespace Notchly.Core.Recorder;

/// <summary>A block that can be picked up and stretched on a lane: a caption, a picture, a blur, a zoom. They behave identically on the timeline.</summary>
public interface IRecorderTimelineBlock
{
    Guid Id { get; }
    double Start { get; }
    double End { get; }
    double Duration { get; }
}

/// <summary>A closed stretch of the recording in seconds (upstream's ClosedRange of Double).</summary>
public readonly record struct RecorderRange(double Lower, double Upper)
{
    public double Length => Upper - Lower;
}

/// <summary>
/// The editable timeline: what is kept, what is cut out of the middle, and where the picture leans in. Everything is keyed in the
/// RECORDING's own time, never the finished video's time, which is what makes cutting a piece out of the middle safe: the pointer
/// track, the zooms and anything else keyed to time keep pointing at the same moments, and only <see cref="SourceTime"/> and
/// <see cref="OutputTime"/> know how the two clocks line up.
/// </summary>
public static class RecorderTimeline
{
    /// <summary>A stretch of the recording that is thrown away.</summary>
    public readonly record struct Cut(double Start, double End)
    {
        public double Duration => Math.Max(0, End - Start);
    }

    /// <summary>
    /// One lean-in. Generated from a click to begin with, then owned by whoever touches it: the recorder never quietly regenerates
    /// these. A null focus means follow the pointer, which is what an automatic zoom does.
    /// </summary>
    public sealed record ZoomSegment(Guid Id, double Start, double End, double Amount, double? FocusX = null, double? FocusY = null)
        : IRecorderTimelineBlock
    {
        /// <summary>A new segment with a fresh id.</summary>
        public ZoomSegment(double start, double end, double amount, double? focusX = null, double? focusY = null)
            : this(Guid.NewGuid(), start, end, amount, focusX, focusY) { }

        public double Duration => Math.Max(0, End - Start);

        public bool FollowsPointer => FocusX is null || FocusY is null;

        /// <summary>Where it looks, in the recorded area's own 0...1 space; null when it follows the pointer.</summary>
        public (double X, double Y)? Focus => FocusX is { } x && FocusY is { } y ? (x, y) : null;
    }

    public enum Edge { Start, End }

    /// <summary>Short enough to be a beat, long enough to be seen; a drag that would go below it stops.</summary>
    public const double MinimumSegment = 0.4;

    /// <summary>A cut shorter than this would be invisible and is not a cut.</summary>
    public const double MinimumCut = 0.1;

    /// <summary>A comfortable default length for a block added at the playhead.</summary>
    public const double AddedSegmentLength = 2.0;

    // ---- Normalizing -----------------------------------------------------------------------------

    /// <summary>Cuts in order, merged where they touch, inside the recording, and never so short they would be invisible.</summary>
    public static IReadOnlyList<Cut> Normalized(IEnumerable<Cut> cuts, double duration)
    {
        if (!(duration > 0)) return [];
        var clamped = new List<Cut>();
        foreach (var cut in cuts)
        {
            if (!double.IsFinite(cut.Start) || !double.IsFinite(cut.End)) continue;
            var start = Math.Max(0, Math.Min(cut.Start, duration));
            var end = Math.Max(0, Math.Min(cut.End, duration));
            if (end - start >= MinimumCut) clamped.Add(new Cut(start, end));
        }
        clamped.Sort((a, b) => a.Start.CompareTo(b.Start));

        var merged = new List<Cut>();
        foreach (var cut in clamped)
        {
            if (merged.Count > 0 && cut.Start <= merged[^1].End)
                merged[^1] = merged[^1] with { End = Math.Max(merged[^1].End, cut.End) };
            else
                merged.Add(cut);
        }
        return merged;
    }

    /// <summary>
    /// Zooms in order and never overlapping. An overlap is resolved by moving the later one's start, not by dropping either: the
    /// person put both there on purpose. One that ends up too short is dropped.
    /// </summary>
    public static IReadOnlyList<ZoomSegment> Normalized(IEnumerable<ZoomSegment> segments, double duration)
    {
        if (!(duration > 0)) return [];
        var clamped = new List<ZoomSegment>();
        foreach (var segment in segments)
        {
            if (!double.IsFinite(segment.Start) || !double.IsFinite(segment.End) || !double.IsFinite(segment.Amount)) continue;
            var copy = segment with
            {
                Start = Math.Max(0, Math.Min(segment.Start, duration)),
                End = Math.Max(0, Math.Min(segment.End, duration)),
                Amount = RecorderSupport.SanitizedZoomAmount(segment.Amount),
                FocusX = segment.FocusX is { } x ? Math.Min(1, Math.Max(0, x)) : null,
                FocusY = segment.FocusY is { } y ? Math.Min(1, Math.Max(0, y)) : null,
            };
            if (copy.Duration >= MinimumSegment) clamped.Add(copy);
        }
        // A stable sort keeps equal starts in the order they were added.
        clamped = clamped.OrderBy(s => s.Start).ToList();

        var result = new List<ZoomSegment>();
        foreach (var raw in clamped)
        {
            var segment = raw;
            if (result.Count > 0 && segment.Start < result[^1].End)
            {
                segment = segment with { Start = result[^1].End };
                if (segment.Duration < MinimumSegment) continue;
            }
            result.Add(segment);
        }
        return result;
    }

    // ---- What is kept ----------------------------------------------------------------------------

    /// <summary>
    /// The stretches of the recording that survive the trim and the cuts, in order. This is the list an export turns into a
    /// composition and the list the two clocks are derived from. Slivers of a millisecond or less are dropped.
    /// </summary>
    public static IReadOnlyList<RecorderRange> KeptRanges(RecorderTrim trim, IEnumerable<Cut> cuts)
    {
        if (!(trim.Duration > 0)) return [];
        var ranges = new List<RecorderRange>();
        var cursor = trim.Start;
        foreach (var cut in cuts.OrderBy(c => c.Start))
        {
            var start = Math.Max(cut.Start, trim.Start);
            var end = Math.Min(cut.End, trim.End);
            if (!(end > start)) continue;
            if (start > cursor) ranges.Add(new RecorderRange(cursor, start));
            cursor = Math.Max(cursor, end);
        }
        if (trim.End > cursor) ranges.Add(new RecorderRange(cursor, trim.End));
        return ranges.Where(r => r.Length > 0.001).ToList();
    }

    /// <summary>How long the finished video is before export speed: the trim minus the cuts.</summary>
    public static double OutputDuration(RecorderTrim trim, IEnumerable<Cut> cuts) =>
        KeptRanges(trim, cuts).Sum(r => r.Length);

    /// <summary>Finished-video time to recording time; the composer draws frames the player asks for in finished-video time.</summary>
    public static double SourceTime(double output, RecorderTrim trim, IEnumerable<Cut> cuts)
    {
        var ranges = KeptRanges(trim, cuts);
        if (ranges.Count == 0) return trim.Start;
        var remaining = Math.Max(0, output);
        foreach (var range in ranges)
        {
            var span = range.Length;
            if (remaining <= span) return range.Lower + remaining;
            remaining -= span;
        }
        return ranges[^1].Upper;
    }

    /// <summary>Recording time to finished-video time, or null when that moment was cut out and does not exist in the finished video.</summary>
    public static double? OutputTime(double source, RecorderTrim trim, IEnumerable<Cut> cuts)
    {
        double elapsed = 0;
        foreach (var range in KeptRanges(trim, cuts))
        {
            if (source < range.Lower) return null;
            if (source <= range.Upper) return elapsed + (source - range.Lower);
            elapsed += range.Length;
        }
        return null;
    }

    // ---- Editing blocks --------------------------------------------------------------------------

    /// <summary>
    /// Where a new zoom should go when the person adds one at the playhead: a comfortable default length, pushed off anything
    /// already there, and refused (null) rather than squeezed when there is genuinely no room.
    /// </summary>
    public static (double Start, double End)? SlotForNewSegment(double time, IEnumerable<ZoomSegment> existing, double duration)
    {
        if (!(duration > MinimumSegment)) return null;
        var ordered = existing.OrderBy(s => s.Start);
        var start = Math.Max(0, Math.Min(time, duration - MinimumSegment));
        // The gap the playhead is standing in.
        var limit = duration;
        foreach (var segment in ordered)
        {
            if (segment.End <= start) continue;
            if (segment.Start <= start)
            {
                // Standing inside a zoom: the new one starts where it ends.
                start = segment.End;
                continue;
            }
            limit = segment.Start;
            break;
        }
        if (limit - start < MinimumSegment) return null;
        return (start, Math.Min(limit, start + AddedSegmentLength));
    }

    private static (double Lower, double Upper) Neighbours(ZoomSegment segment, IEnumerable<ZoomSegment> others, double duration)
    {
        double lower = 0, upper = duration;
        foreach (var other in others)
        {
            if (other.Id == segment.Id) continue;
            if (other.End <= segment.Start) lower = Math.Max(lower, other.End);
            if (other.Start >= segment.End) upper = Math.Min(upper, other.Start);
        }
        return (lower, upper);
    }

    /// <summary>Moving a whole segment, kept inside the recording and off its neighbours, so a drag can never produce an overlap to resolve later.</summary>
    public static ZoomSegment Moved(ZoomSegment segment, double start, IEnumerable<ZoomSegment> among, double duration)
    {
        var span = segment.Duration;
        var (lower, upper) = Neighbours(segment, among, duration);
        var moved = Math.Max(lower, Math.Min(start, upper - span));
        return segment with { Start = moved, End = moved + span };
    }

    /// <summary>Dragging one edge: the opposite edge stays put and the segment can never be shortened past the point where it could be grabbed again.</summary>
    public static ZoomSegment Resized(ZoomSegment segment, Edge edge, double time, IEnumerable<ZoomSegment> among, double duration)
    {
        var (lower, upper) = Neighbours(segment, among, duration);
        return edge == Edge.Start
            ? segment with { Start = Math.Max(lower, Math.Min(time, segment.End - MinimumSegment)) }
            : segment with { End = Math.Min(upper, Math.Max(time, segment.Start + MinimumSegment)) };
    }

    /// <summary>A caption, picture or blur dropped at <paramref name="start"/> keeps its length and never hangs off the end of the recording.</summary>
    public static (double Start, double End) MovedBlock(double start, double end, double to, double duration)
    {
        var span = Math.Max(0, end - start);
        var clamped = Math.Max(0, Math.Min(to, duration - span));
        return (clamped, clamped + span);
    }

    /// <summary>Either end of a caption, picture or blur can be dragged only until the block would stop being a block (0.4 s), which keeps a lane grabbable.</summary>
    public static (double Start, double End) ResizedBlock(double start, double end, Edge edge, double time, double duration) =>
        edge == Edge.Start
            ? (Math.Max(0, Math.Min(time, end - MinimumSegment)), end)
            : (start, Math.Min(duration, Math.Max(time, start + MinimumSegment)));
}
