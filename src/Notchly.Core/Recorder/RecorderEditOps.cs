// SPDX-License-Identifier: GPL-3.0-or-later
// The timeline editing the recorder's editor does with the mouse, as pure functions over the edit document: what is in each lane, adding
// at the playhead, removing, moving and resizing one item. They use upstream's clamps (RecorderTimeline) so a drag can never produce an
// overlap or a block too short to grab again. Cuts have no id of their own, so a cut is found by its position in the list.
namespace Notchly.Core.Recorder;

public enum RecorderLane { Cut, Zoom, Text, Image, Blur }

/// <summary>Points at one item of a lane: its id, or for a cut its index in the list.</summary>
public readonly record struct RecorderItemRef(RecorderLane Lane, Guid Id, int Index);

public readonly record struct RecorderLaneItem(RecorderItemRef Ref, double Start, double End, string Label);

public static class RecorderEditOps
{
    public static IReadOnlyList<RecorderLaneItem> Items(RecorderEditDocument document, RecorderLane lane) => lane switch
    {
        RecorderLane.Cut => document.Cuts.Select((c, i) => new RecorderLaneItem(new(lane, Guid.Empty, i), c.Start, c.End, "Cut")).ToList(),
        RecorderLane.Zoom => document.ZoomSegments.Select(z => new RecorderLaneItem(new(lane, z.Id, -1), z.Start, z.End, $"{z.Amount:0.0}×")).ToList(),
        RecorderLane.Text => document.Texts.Select(t => new RecorderLaneItem(new(lane, t.Id, -1), t.Start, t.End, t.Text)).ToList(),
        RecorderLane.Image => document.Images.Select(p => new RecorderLaneItem(new(lane, p.Id, -1), p.Start, p.End, FileLabel(p.Path))).ToList(),
        _ => document.Blurs.Select(b => new RecorderLaneItem(new(lane, b.Id, -1), b.Start, b.End, "Blur")).ToList(),
    };

    private static string FileLabel(string path)
    {
        var cut = path.LastIndexOfAny(['\\', '/']);
        return cut >= 0 ? path[(cut + 1)..] : path;
    }

    /// <summary>The item with the given reference, or null.</summary>
    public static RecorderLaneItem? Find(RecorderEditDocument document, RecorderItemRef item) =>
        Items(document, item.Lane).Where(i => item.Lane == RecorderLane.Cut ? i.Ref.Index == item.Index : i.Ref.Id == item.Id).Cast<RecorderLaneItem?>().FirstOrDefault();

    /// <summary>A new item at <paramref name="time"/> with its default length; null when a zoom has nowhere to go.</summary>
    public static (RecorderEditDocument Document, RecorderItemRef? Added) Add(RecorderEditDocument document, RecorderLane lane, double time, double duration, string? imagePath = null)
    {
        if (!(duration > 0)) return (document, null);
        switch (lane)
        {
            case RecorderLane.Cut:
            {
                var start = Math.Max(0, Math.Min(time, duration - 1));
                var cuts = document.Cuts.Append(new RecorderTimeline.Cut(start, Math.Min(duration, start + 1))).ToList();
                var next = document with { Cuts = cuts };
                return (next, new RecorderItemRef(lane, Guid.Empty, cuts.Count - 1));
            }
            case RecorderLane.Zoom:
            {
                if (RecorderTimeline.SlotForNewSegment(time, document.ZoomSegments, duration) is not { } slot) return (document, null);
                var zoom = new RecorderTimeline.ZoomSegment(Guid.NewGuid(), slot.Start, slot.End, RecorderSupport.SanitizedZoomAmount(document.ZoomAmount));
                return (document with { ZoomSegments = document.ZoomSegments.Append(zoom).ToList(), ZoomEnabled = true }, new RecorderItemRef(lane, zoom.Id, -1));
            }
            default:
            {
                var (start, end) = RecorderTimeline.MovedBlock(time, time + RecorderTimeline.AddedSegmentLength, time, duration);
                end = Math.Min(duration, Math.Max(end, start + RecorderTimeline.MinimumSegment));
                if (lane == RecorderLane.Text)
                {
                    var text = new RecorderTextOverlay("Text", start, end);
                    return (document with { Texts = document.Texts.Append(text).ToList() }, new RecorderItemRef(lane, text.Id, -1));
                }
                if (lane == RecorderLane.Image)
                {
                    if (string.IsNullOrEmpty(imagePath)) return (document, null);
                    var image = new RecorderImageOverlay(imagePath, start, end);
                    return (document with { Images = document.Images.Append(image).ToList() }, new RecorderItemRef(lane, image.Id, -1));
                }
                var blur = new RecorderBlurRegion(start, end);
                return (document with { Blurs = document.Blurs.Append(blur).ToList() }, new RecorderItemRef(lane, blur.Id, -1));
            }
        }
    }

    public static RecorderEditDocument Remove(RecorderEditDocument document, RecorderItemRef item) => item.Lane switch
    {
        RecorderLane.Cut => item.Index >= 0 && item.Index < document.Cuts.Count
            ? document with { Cuts = document.Cuts.Where((_, i) => i != item.Index).ToList() } : document,
        RecorderLane.Zoom => document with { ZoomSegments = document.ZoomSegments.Where(z => z.Id != item.Id).ToList() },
        RecorderLane.Text => document with { Texts = document.Texts.Where(t => t.Id != item.Id).ToList() },
        RecorderLane.Image => document with { Images = document.Images.Where(p => p.Id != item.Id).ToList() },
        _ => document with { Blurs = document.Blurs.Where(b => b.Id != item.Id).ToList() },
    };

    /// <summary>Moves an item so it starts at <paramref name="to"/> (clamped inside the recording and off its neighbours).</summary>
    public static RecorderEditDocument Move(RecorderEditDocument document, RecorderItemRef item, double to, double duration)
    {
        switch (item.Lane)
        {
            case RecorderLane.Cut when item.Index >= 0 && item.Index < document.Cuts.Count:
            {
                var cut = document.Cuts[item.Index];
                var (start, end) = RecorderTimeline.MovedBlock(cut.Start, cut.End, to, duration);
                return document with { Cuts = Replace(document.Cuts, item.Index, new RecorderTimeline.Cut(start, end)) };
            }
            case RecorderLane.Zoom:
                return document with
                {
                    ZoomSegments = document.ZoomSegments.Select(z => z.Id == item.Id ? RecorderTimeline.Moved(z, to, document.ZoomSegments, duration) : z).ToList(),
                };
            case RecorderLane.Text:
                return document with { Texts = document.Texts.Select(t => t.Id == item.Id ? WithRange(t, RecorderTimeline.MovedBlock(t.Start, t.End, to, duration)) : t).ToList() };
            case RecorderLane.Image:
                return document with { Images = document.Images.Select(p => p.Id == item.Id ? WithRange(p, RecorderTimeline.MovedBlock(p.Start, p.End, to, duration)) : p).ToList() };
            case RecorderLane.Blur:
                return document with { Blurs = document.Blurs.Select(b => b.Id == item.Id ? WithRange(b, RecorderTimeline.MovedBlock(b.Start, b.End, to, duration)) : b).ToList() };
            default: return document;
        }
    }

    /// <summary>Drags one edge of an item to <paramref name="time"/>; the other edge stays.</summary>
    public static RecorderEditDocument Resize(RecorderEditDocument document, RecorderItemRef item, RecorderTimeline.Edge edge, double time, double duration)
    {
        switch (item.Lane)
        {
            case RecorderLane.Cut when item.Index >= 0 && item.Index < document.Cuts.Count:
            {
                var cut = document.Cuts[item.Index];
                var start = edge == RecorderTimeline.Edge.Start ? Math.Max(0, Math.Min(time, cut.End - RecorderTimeline.MinimumCut)) : cut.Start;
                var end = edge == RecorderTimeline.Edge.End ? Math.Min(duration, Math.Max(time, cut.Start + RecorderTimeline.MinimumCut)) : cut.End;
                return document with { Cuts = Replace(document.Cuts, item.Index, new RecorderTimeline.Cut(start, end)) };
            }
            case RecorderLane.Zoom:
                return document with
                {
                    ZoomSegments = document.ZoomSegments.Select(z => z.Id == item.Id ? RecorderTimeline.Resized(z, edge, time, document.ZoomSegments, duration) : z).ToList(),
                };
            case RecorderLane.Text:
                return document with { Texts = document.Texts.Select(t => t.Id == item.Id ? WithRange(t, RecorderTimeline.ResizedBlock(t.Start, t.End, edge, time, duration)) : t).ToList() };
            case RecorderLane.Image:
                return document with { Images = document.Images.Select(p => p.Id == item.Id ? WithRange(p, RecorderTimeline.ResizedBlock(p.Start, p.End, edge, time, duration)) : p).ToList() };
            case RecorderLane.Blur:
                return document with { Blurs = document.Blurs.Select(b => b.Id == item.Id ? WithRange(b, RecorderTimeline.ResizedBlock(b.Start, b.End, edge, time, duration)) : b).ToList() };
            default: return document;
        }
    }

    /// <summary>The reference of a cut after the list was normalised (sorted and merged): the cut that now starts nearest <paramref name="start"/>.</summary>
    public static RecorderItemRef? RelocateCut(RecorderEditDocument document, double start)
    {
        var best = -1;
        var distance = double.MaxValue;
        for (var i = 0; i < document.Cuts.Count; i++)
        {
            var d = Math.Abs(document.Cuts[i].Start - start);
            if (d < distance) { distance = d; best = i; }
        }
        return best < 0 ? null : new RecorderItemRef(RecorderLane.Cut, Guid.Empty, best);
    }

    private static IReadOnlyList<RecorderTimeline.Cut> Replace(IReadOnlyList<RecorderTimeline.Cut> cuts, int index, RecorderTimeline.Cut value) =>
        cuts.Select((c, i) => i == index ? value : c).ToList();

    private static RecorderTextOverlay WithRange(RecorderTextOverlay t, (double Start, double End) range) => t with { Start = range.Start, End = range.End };
    private static RecorderImageOverlay WithRange(RecorderImageOverlay p, (double Start, double End) range) => p with { Start = range.Start, End = range.End };
    private static RecorderBlurRegion WithRange(RecorderBlurRegion b, (double Start, double End) range) => b with { Start = range.Start, End = range.End };
}
