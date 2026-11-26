// SPDX-License-Identifier: GPL-3.0-or-later
// The editor's timeline operations: adding at the playhead, removing, moving and resizing keep to upstream's clamps.
using Notchly.Core.Recorder;
using Xunit;

namespace Notchly.Core.Tests;

public class RecorderEditOpsTests
{
    private const double Duration = 30;

    [Fact]
    public void ACutIsAddedAtThePlayheadForOneSecond()
    {
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Cut, 5, Duration);
        Assert.Equal(new RecorderTimeline.Cut(5, 6), document.Cuts[0]);
        Assert.Equal(RecorderLane.Cut, added!.Value.Lane);
        Assert.Equal(0, added.Value.Index);
    }

    [Fact]
    public void ACutNearTheEndStaysInsideTheRecording()
    {
        var (document, _) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Cut, 29.8, Duration);
        Assert.True(document.Cuts[0].End <= Duration);
        Assert.True(document.Cuts[0].End - document.Cuts[0].Start >= RecorderTimeline.MinimumCut);
    }

    [Fact]
    public void AZoomTakesTheSlotAndSwitchesZoomOn()
    {
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument { ZoomEnabled = false }, RecorderLane.Zoom, 4, Duration);
        Assert.Single(document.ZoomSegments);
        Assert.True(document.ZoomEnabled);
        Assert.Equal(2, document.ZoomSegments[0].End - document.ZoomSegments[0].Start, 6);
        Assert.NotNull(added);
    }

    [Fact]
    public void AZoomIsRefusedWhereThereIsNoRoom()
    {
        var full = new RecorderEditDocument { ZoomSegments = [new RecorderTimeline.ZoomSegment(Guid.NewGuid(), 0, Duration, 2)] };
        var (document, added) = RecorderEditOps.Add(full, RecorderLane.Zoom, 10, Duration);
        Assert.Null(added);
        Assert.Single(document.ZoomSegments);
    }

    [Theory]
    [InlineData(RecorderLane.Text)]
    [InlineData(RecorderLane.Blur)]
    public void BlocksAreAddedWithTheirDefaultLength(RecorderLane lane)
    {
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument(), lane, 10, Duration);
        var item = RecorderEditOps.Items(document, lane).Single();
        Assert.Equal(10, item.Start, 6);
        Assert.Equal(12, item.End, 6);
        Assert.Equal(added!.Value.Id, item.Ref.Id);
    }

    [Fact]
    public void APictureNeedsAFile()
    {
        var (_, none) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Image, 3, Duration);
        Assert.Null(none);
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Image, 3, Duration, @"C:\Pictures\logo.png");
        Assert.NotNull(added);
        Assert.Equal("logo.png", RecorderEditOps.Items(document, RecorderLane.Image).Single().Label);
    }

    [Fact]
    public void RemovingTakesTheItemOut()
    {
        var (withText, added) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Text, 2, Duration);
        Assert.Empty(RecorderEditOps.Remove(withText, added!.Value).Texts);
        var (withCut, cut) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Cut, 2, Duration);
        Assert.Empty(RecorderEditOps.Remove(withCut, cut!.Value).Cuts);
    }

    [Fact]
    public void MovingKeepsTheLengthAndStaysInside()
    {
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Text, 2, Duration);
        var moved = RecorderEditOps.Move(document, added!.Value, 40, Duration);
        var item = RecorderEditOps.Items(moved, RecorderLane.Text).Single();
        Assert.Equal(Duration, item.End, 6);
        Assert.Equal(2, item.End - item.Start, 6);
        var before = RecorderEditOps.Move(document, added.Value, -5, Duration);
        Assert.Equal(0, RecorderEditOps.Items(before, RecorderLane.Text).Single().Start, 6);
    }

    [Fact]
    public void AZoomCannotBeMovedOntoItsNeighbour()
    {
        var first = new RecorderTimeline.ZoomSegment(Guid.NewGuid(), 1, 3, 2);
        var second = new RecorderTimeline.ZoomSegment(Guid.NewGuid(), 5, 7, 2);
        var document = new RecorderEditDocument { ZoomSegments = [first, second] };
        var moved = RecorderEditOps.Move(document, new RecorderItemRef(RecorderLane.Zoom, second.Id, -1), 2, Duration);
        var item = RecorderEditOps.Items(moved, RecorderLane.Zoom).Single(i => i.Ref.Id == second.Id);
        Assert.True(item.Start >= 3);
    }

    [Fact]
    public void ResizingAnEdgeNeverMakesABlockTooShortToGrab()
    {
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Blur, 5, Duration);
        var resized = RecorderEditOps.Resize(document, added!.Value, RecorderTimeline.Edge.End, 5.1, Duration);
        var item = RecorderEditOps.Items(resized, RecorderLane.Blur).Single();
        Assert.True(item.End - item.Start >= RecorderTimeline.MinimumSegment - 1e-9);
    }

    [Fact]
    public void ACutsEdgesStopAtTheMinimumCut()
    {
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Cut, 5, Duration);
        var resized = RecorderEditOps.Resize(document, added!.Value, RecorderTimeline.Edge.Start, 9, Duration);
        var cut = resized.Cuts[0];
        Assert.True(cut.End - cut.Start >= RecorderTimeline.MinimumCut - 1e-9);
        Assert.Equal(cut.End - RecorderTimeline.MinimumCut, cut.Start, 6);
    }

    [Fact]
    public void FindFollowsAnItemByItsReference()
    {
        var (document, added) = RecorderEditOps.Add(new RecorderEditDocument(), RecorderLane.Text, 2, Duration);
        Assert.NotNull(RecorderEditOps.Find(document, added!.Value));
        Assert.Null(RecorderEditOps.Find(RecorderEditOps.Remove(document, added.Value), added.Value));
    }

    [Fact]
    public void ACutIsRelocatedByItsStartAfterTheListIsSorted()
    {
        var document = new RecorderEditDocument { Cuts = [new RecorderTimeline.Cut(8, 9), new RecorderTimeline.Cut(2, 3)] };
        var relocated = RecorderEditOps.RelocateCut(document, 2);
        Assert.Equal(1, relocated!.Value.Index);
    }
}
