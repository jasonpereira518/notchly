// SPDX-License-Identifier: GPL-3.0-or-later
// Ports of the timeline block of upstream RecorderFeatureTests and the clock parts of RecorderExportSpeedTests. The zoom evaluation
// (zoomState) and the generated zooms belong to the motion slice and are not ported here.
using Notchly.Core.Recorder;
using static Notchly.Core.Recorder.RecorderTimeline;

namespace Notchly.Core.Tests;

public class RecorderTimelineTests
{
    private static readonly RecorderTrim Whole20 = new(0, 20);
    private static readonly Cut[] OneCut = [new Cut(5, 8)];

    // ---- Kept ranges and the two clocks -------------------------------------------------------------

    [Fact]
    public void ACutInTheMiddleLeavesTheTwoPiecesAroundIt()
    {
        var kept = KeptRanges(Whole20, OneCut);
        Assert.Equal([new RecorderRange(0, 5), new RecorderRange(8, 20)], kept);
    }

    [Fact]
    public void TheFinishedVideoIsShorterByExactlyWhatWasCut() =>
        Assert.Equal(17, OutputDuration(Whole20, OneCut), 3);

    [Fact]
    public void BeforeTheCutTheTwoClocksAgree() =>
        Assert.Equal(4, SourceTime(4, Whole20, OneCut), 3);

    [Fact]
    public void AfterTheCutTheRecordingIsAheadOfTheVideoByTheCutsLength() =>
        Assert.Equal(9, SourceTime(6, Whole20, OneCut), 3);

    [Fact]
    public void AMomentThatWasCutOutDoesNotExistInTheFinishedVideo() =>
        Assert.Null(OutputTime(6.5, Whole20, OneCut));

    [Fact]
    public void AMomentAfterTheCutMapsBackToWhereItReallyLands() =>
        Assert.Equal(9, OutputTime(12, Whole20, OneCut)!.Value, 3);

    [Fact]
    public void TheTwoClocksAreInversesEverywhereTheMomentSurvives()
    {
        for (var step = 0.0; step <= 17.0; step += 0.37)
        {
            var source = SourceTime(step, Whole20, OneCut);
            var back = OutputTime(source, Whole20, OneCut);
            Assert.True(Math.Abs((back ?? -99) - step) < 0.01, $"output {step} -> source {source} -> {back}");
        }
    }

    [Fact]
    public void WithNoCutsTheWholeTrimIsKept()
    {
        Assert.Equal([new RecorderRange(0, 20)], KeptRanges(Whole20, []));
        Assert.Equal(20, OutputDuration(Whole20, []));
    }

    [Fact]
    public void ATrimLimitsTheKeptRanges()
    {
        var kept = KeptRanges(new RecorderTrim(2, 12), [new Cut(4, 6)]);
        Assert.Equal([new RecorderRange(2, 4), new RecorderRange(6, 12)], kept);
    }

    [Fact]
    public void ACutOutsideTheTrimChangesNothing() =>
        Assert.Equal([new RecorderRange(5, 10)], KeptRanges(new RecorderTrim(5, 10), [new Cut(1, 3), new Cut(12, 15)]));

    [Fact]
    public void ACutOverhangingTheTrimEdgesIsClippedToIt() =>
        Assert.Equal([new RecorderRange(5, 6), new RecorderRange(9, 10)], KeptRanges(new RecorderTrim(5, 10), [new Cut(2, 3), new Cut(6, 9)]));

    [Fact]
    public void ACutCoveringTheWholeTrimLeavesNothing()
    {
        Assert.Empty(KeptRanges(Whole20, [new Cut(0, 20)]));
        Assert.Equal(0, OutputDuration(Whole20, [new Cut(0, 20)]));
    }

    [Fact]
    public void AnEmptyTrimKeepsNothing() =>
        Assert.Empty(KeptRanges(new RecorderTrim(3, 3), []));

    [Fact]
    public void UnsortedCutsAreReadInOrder() =>
        Assert.Equal([new RecorderRange(0, 2), new RecorderRange(4, 10), new RecorderRange(12, 20)],
            KeptRanges(Whole20, [new Cut(10, 12), new Cut(2, 4)]));

    [Fact]
    public void TouchingCutsDoNotLeaveASliverBetweenThem() =>
        Assert.Equal([new RecorderRange(0, 2), new RecorderRange(6, 20)], KeptRanges(Whole20, [new Cut(2, 4), new Cut(4, 6)]));

    [Fact]
    public void ASliverOfAMillisecondIsNotAKeptRange() =>
        Assert.Equal([new RecorderRange(5, 20)], KeptRanges(Whole20, [new Cut(0.0005, 5)]));

    [Fact]
    public void WithNothingKeptSourceTimeIsTheTrimStart() =>
        Assert.Equal(3, SourceTime(7, new RecorderTrim(3, 3), []));

    [Fact]
    public void ANegativeOutputTimeIsTheStartOfTheFirstRange() =>
        Assert.Equal(0, SourceTime(-4, Whole20, OneCut));

    [Fact]
    public void AnOutputTimePastTheEndIsTheEndOfTheLastRange() =>
        Assert.Equal(20, SourceTime(99, Whole20, OneCut));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(8, 5)]
    [InlineData(20, 17)]
    public void TheEdgesOfAKeptRangeMapOntoTheVideo(double source, double output) =>
        Assert.Equal(output, OutputTime(source, Whole20, OneCut)!.Value, 6);

    [Fact]
    public void ASourceMomentOutsideEveryRangeHasNoOutputTime()
    {
        Assert.Null(OutputTime(-1, Whole20, OneCut));
        Assert.Null(OutputTime(21, Whole20, OneCut));
        Assert.Null(OutputTime(5, new RecorderTrim(6, 10), []));
    }

    // ---- Normalizing cuts -------------------------------------------------------------------------------

    [Fact]
    public void TwoCutsThatTouchBecomeOne() =>
        Assert.Equal([new Cut(2, 9)], Normalized([new Cut(2, 6), new Cut(5, 9)], 20));

    [Fact]
    public void ACutTooShortToSeeIsNotACut() =>
        Assert.Empty(Normalized([new Cut(3, 3.02)], 20));

    [Fact]
    public void ACutOfExactlyTheMinimumIsKept() =>
        Assert.Single(Normalized([new Cut(3, 3 + MinimumCut)], 20));

    [Fact]
    public void CutsAreOrderedAndClampedInsideTheRecording() =>
        Assert.Equal([new Cut(0, 2), new Cut(10, 20)], Normalized([new Cut(10, 25), new Cut(-5, 2)], 20));

    [Fact]
    public void CutsOfADurationlessRecordingAreDropped()
    {
        Assert.Empty(Normalized([new Cut(1, 2)], 0));
        Assert.Empty(Normalized([new Cut(1, 2)], -3));
    }

    [Fact]
    public void ANonFiniteCutIsDropped() =>
        Assert.Equal([new Cut(1, 2)], Normalized([new Cut(double.NaN, 5), new Cut(1, 2), new Cut(3, double.PositiveInfinity)], 20));

    [Fact]
    public void ACutInsideAnotherIsAbsorbed() =>
        Assert.Equal([new Cut(2, 10)], Normalized([new Cut(2, 10), new Cut(4, 6)], 20));

    [Fact]
    public void ACutKnowsItsDuration()
    {
        Assert.Equal(3, new Cut(5, 8).Duration);
        Assert.Equal(0, new Cut(8, 5).Duration);
    }

    // ---- Normalizing zooms ------------------------------------------------------------------------------

    [Fact]
    public void TwoZoomsThatOverlapArePushedApartInsteadOfOneBeingDropped()
    {
        var tidy = Normalized([new ZoomSegment(1, 4, 2), new ZoomSegment(3, 6, 2)], 20);
        Assert.Equal(2, tidy.Count);
        Assert.True(tidy[0].End <= tidy[1].Start + 0.001);
        Assert.Equal(4, tidy[1].Start);
        Assert.Equal(6, tidy[1].End);
    }

    [Fact]
    public void ALaterZoomSwallowedByAnEarlierOneIsDropped() =>
        Assert.Single(Normalized([new ZoomSegment(1, 8, 2), new ZoomSegment(2, 3, 2)], 20));

    [Fact]
    public void ALaterZoomLeftTooShortByTheOverlapIsDropped() =>
        Assert.Single(Normalized([new ZoomSegment(1, 4, 2), new ZoomSegment(3, 4.2, 2)], 20));

    [Fact]
    public void AZoomTooShortToGrabIsDropped() =>
        Assert.Empty(Normalized([new ZoomSegment(1, 1.3, 2)], 20));

    [Fact]
    public void ZoomsAreSortedClampedAndGivenASaneAmount()
    {
        var result = Normalized([new ZoomSegment(10, 30, 99), new ZoomSegment(-5, 3, 0.1)], 20);
        Assert.Equal(2, result.Count);
        Assert.Equal(0, result[0].Start);
        Assert.Equal(1.2, result[0].Amount);
        Assert.Equal(20, result[1].End);
        Assert.Equal(3.0, result[1].Amount);
    }

    [Fact]
    public void AZoomsFocusIsClampedToTheUnitSquare()
    {
        var zoom = Normalized([new ZoomSegment(0, 3, 2, 1.7, -0.2)], 20).Single();
        Assert.Equal(1, zoom.FocusX);
        Assert.Equal(0, zoom.FocusY);
    }

    [Fact]
    public void AZoomWithNoFocusKeepsFollowingThePointer()
    {
        var zoom = Normalized([new ZoomSegment(0, 3, 2)], 20).Single();
        Assert.True(zoom.FollowsPointer);
        Assert.Null(zoom.Focus);
    }

    [Fact]
    public void AZoomWithHalfAFocusStillFollowsThePointer()
    {
        var zoom = new ZoomSegment(0, 3, 2, 0.4, null);
        Assert.True(zoom.FollowsPointer);
        Assert.Null(zoom.Focus);
    }

    [Fact]
    public void AZoomAimedByHandKeepsItsSpot()
    {
        var zoom = new ZoomSegment(0, 3, 2, 0.9, 0.5);
        Assert.False(zoom.FollowsPointer);
        Assert.Equal((0.9, 0.5), zoom.Focus);
    }

    [Fact]
    public void ANonFiniteZoomIsDropped() =>
        Assert.Empty(Normalized([new ZoomSegment(double.NaN, 3, 2), new ZoomSegment(0, 3, double.NaN)], 20));

    [Fact]
    public void NormalizingKeepsEachZoomsIdentity()
    {
        var zoom = new ZoomSegment(1, 4, 2);
        Assert.Equal(zoom.Id, Normalized([zoom], 20).Single().Id);
    }

    [Fact]
    public void TwoNewZoomsGetDifferentIds() =>
        Assert.NotEqual(new ZoomSegment(0, 1, 2).Id, new ZoomSegment(0, 1, 2).Id);

    [Fact]
    public void ZoomsOfADurationlessRecordingAreDropped() =>
        Assert.Empty(Normalized([new ZoomSegment(0, 3, 2)], 0));

    // ---- Moving and resizing -----------------------------------------------------------------------------

    private static IReadOnlyList<ZoomSegment> Tidy() => Normalized([new ZoomSegment(1, 4, 2), new ZoomSegment(3, 6, 2)], 20);

    [Fact]
    public void DraggingAZoomStopsAtItsNeighbourInsteadOfPushingIt()
    {
        var tidy = Tidy();
        var moved = Moved(tidy[1], 0, tidy, 20);
        Assert.True(moved.Start >= tidy[0].End - 0.001);
        Assert.Equal(4, moved.Start);
    }

    [Fact]
    public void MovingAZoomNeverChangesHowLongItIs()
    {
        var tidy = Tidy();
        var moved = Moved(tidy[1], 0, tidy, 20);
        Assert.Equal(tidy[1].Duration, moved.Duration, 3);
    }

    [Fact]
    public void AZoomCannotBeMovedPastTheEndOfTheRecording()
    {
        var zoom = new ZoomSegment(1, 3, 2);
        var moved = Moved(zoom, 50, [zoom], 20);
        Assert.Equal(18, moved.Start);
        Assert.Equal(20, moved.End);
    }

    [Fact]
    public void AZoomCannotBeMovedBeforeTheStart()
    {
        var zoom = new ZoomSegment(5, 7, 2);
        Assert.Equal(0, Moved(zoom, -9, [zoom], 20).Start);
    }

    [Fact]
    public void AMovedZoomStopsAtTheNextNeighbourToo()
    {
        var a = new ZoomSegment(1, 3, 2);
        var b = new ZoomSegment(10, 12, 2);
        var moved = Moved(a, 9, [a, b], 20);
        Assert.Equal(8, moved.Start);
        Assert.Equal(10, moved.End);
    }

    [Fact]
    public void MovingAZoomKeepsItsIdentityAndAim()
    {
        var zoom = new ZoomSegment(1, 3, 2, 0.2, 0.3);
        var moved = Moved(zoom, 6, [zoom], 20);
        Assert.Equal(zoom.Id, moved.Id);
        Assert.Equal(0.2, moved.FocusX);
    }

    [Fact]
    public void AZoomCannotBeDraggedShorterThanSomethingYouCouldGrabAgain()
    {
        var tidy = Tidy();
        var squeezed = Resized(tidy[0], Edge.End, 1.05, tidy, 20);
        Assert.True(squeezed.Duration >= MinimumSegment - 1e-9);
        Assert.Equal(1 + MinimumSegment, squeezed.End, 9);
    }

    [Fact]
    public void ResizingTheStartEdgeLeavesTheEndWhereItWas()
    {
        var zoom = new ZoomSegment(4, 8, 2);
        var resized = Resized(zoom, Edge.Start, 6, [zoom], 20);
        Assert.Equal(6, resized.Start);
        Assert.Equal(8, resized.End);
    }

    [Fact]
    public void TheStartEdgeStopsAtTheMinimumLength()
    {
        var zoom = new ZoomSegment(4, 8, 2);
        Assert.Equal(8 - MinimumSegment, Resized(zoom, Edge.Start, 9, [zoom], 20).Start, 9);
    }

    [Fact]
    public void TheStartEdgeStopsAtThePreviousNeighbour()
    {
        var a = new ZoomSegment(1, 3, 2);
        var b = new ZoomSegment(5, 8, 2);
        Assert.Equal(3, Resized(b, Edge.Start, 0, [a, b], 20).Start);
    }

    [Fact]
    public void TheEndEdgeStopsAtTheNextNeighbour()
    {
        var a = new ZoomSegment(1, 3, 2);
        var b = new ZoomSegment(5, 8, 2);
        Assert.Equal(5, Resized(a, Edge.End, 19, [a, b], 20).End);
    }

    [Fact]
    public void TheEndEdgeStopsAtTheEndOfTheRecording()
    {
        var zoom = new ZoomSegment(4, 8, 2);
        Assert.Equal(20, Resized(zoom, Edge.End, 99, [zoom], 20).End);
    }

    // ---- Where a new zoom goes ---------------------------------------------------------------------------

    [Fact]
    public void ThereIsRoomForANewZoomInAnEmptyStretch()
    {
        var slot = SlotForNewSegment(10, Tidy(), 20);
        Assert.NotNull(slot);
        Assert.Equal(10, slot!.Value.Start);
        Assert.Equal(10 + AddedSegmentLength, slot.Value.End);
    }

    [Fact]
    public void AddingAZoomInsideAnotherPutsItAfterThatOneNeverOnTopOfIt()
    {
        var tidy = Tidy();
        var slot = SlotForNewSegment(2, tidy, 20);
        Assert.True(slot!.Value.Start >= tidy[0].End - 0.001);
        Assert.Equal(6, slot.Value.Start);
    }

    [Fact]
    public void ANewZoomIsRefusedRatherThanSqueezedWhenThereIsNoRoom()
    {
        var zoom = new ZoomSegment(0, 19.8, 2);
        Assert.Null(SlotForNewSegment(5, [zoom], 20));
    }

    [Fact]
    public void ANewZoomIsShortenedToFitBeforeTheNextOne()
    {
        var next = new ZoomSegment(6, 9, 2);
        var slot = SlotForNewSegment(5, [next], 20)!.Value;
        Assert.Equal(5, slot.Start);
        Assert.Equal(6, slot.End);
    }

    [Fact]
    public void AGapTooSmallBeforeTheNextZoomIsRefused() =>
        Assert.Null(SlotForNewSegment(5.8, [new ZoomSegment(6, 9, 2)], 20));

    [Fact]
    public void ANewZoomAtTheVeryEndIsPulledBackToFit()
    {
        var slot = SlotForNewSegment(10, [], 10)!.Value;
        Assert.Equal(10 - MinimumSegment, slot.Start, 9);
        Assert.Equal(10, slot.End);
    }

    [Fact]
    public void ARecordingTooShortForAZoomHasNoSlot()
    {
        Assert.Null(SlotForNewSegment(0, [], MinimumSegment));
        Assert.Null(SlotForNewSegment(0, [], 0));
    }

    [Fact]
    public void ANewZoomAfterAChainOfZoomsSkipsThemAll()
    {
        var chain = new[] { new ZoomSegment(0, 2, 2), new ZoomSegment(2, 4, 2) };
        Assert.Equal(4, SlotForNewSegment(1, chain, 20)!.Value.Start);
    }

    [Fact]
    public void AZoomDroppedBeforeTimeZeroStartsAtZero() =>
        Assert.Equal(0, SlotForNewSegment(-3, [], 20)!.Value.Start);

    // ---- Caption, picture and blur blocks ----------------------------------------------------------------

    [Fact]
    public void ABlockKeepsItsLengthWhereverItIsDropped()
    {
        var (start, end) = MovedBlock(2, 5, 10, 30);
        Assert.Equal(10, start);
        Assert.Equal(13, end);
    }

    [Fact]
    public void ABlockNeverHangsOffTheEndOfTheRecording()
    {
        var (start, end) = MovedBlock(2, 5, 29, 30);
        Assert.Equal(27, start);
        Assert.Equal(30, end);
    }

    [Fact]
    public void ABlockNeverStartsBeforeZero() =>
        Assert.Equal((0.0, 3.0), MovedBlock(2, 5, -4, 30));

    [Fact]
    public void ABlocksEndCanBeDraggedOnlyUntilItStopsBeingABlock()
    {
        Assert.Equal((2.0, 2 + MinimumSegment), ResizedBlock(2, 5, Edge.End, 1, 30));
        Assert.Equal((2.0, 30.0), ResizedBlock(2, 5, Edge.End, 99, 30));
        Assert.Equal((2.0, 8.0), ResizedBlock(2, 5, Edge.End, 8, 30));
    }

    [Fact]
    public void ABlocksStartCanBeDraggedOnlyUntilItStopsBeingABlock()
    {
        Assert.Equal((5 - MinimumSegment, 5.0), ResizedBlock(2, 5, Edge.Start, 9, 30));
        Assert.Equal((0.0, 5.0), ResizedBlock(2, 5, Edge.Start, -9, 30));
        Assert.Equal((1.0, 5.0), ResizedBlock(2, 5, Edge.Start, 1, 30));
    }

    [Fact]
    public void TheTimelineConstantsMatchUpstream()
    {
        Assert.Equal(0.4, MinimumSegment);
        Assert.Equal(0.1, MinimumCut);
        Assert.Equal(2.0, AddedSegmentLength);
    }

    // ---- Export speed (the clock) ------------------------------------------------------------------------

    [Fact]
    public void RequestedSpeedsAndSafePresetBoundsAreAvailable()
    {
        foreach (var wanted in new[] { 1.0, 1.25, 1.5, 2.0 }) Assert.Contains(wanted, RecorderExportTiming.Presets);
        Assert.All(RecorderExportTiming.Presets, preset =>
            Assert.InRange(preset, RecorderExportTiming.MinimumSpeed, RecorderExportTiming.MaximumSpeed));
    }

    [Fact]
    public void CustomSpeedsAreNotSnappedToPresets() =>
        Assert.Equal(1.37, new RecorderExportTiming(1.37).Speed);

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0)]
    [InlineData(-1)]
    public void InvalidExportSpeedsFallBackToNormalSpeed(double invalid) =>
        Assert.Equal(1, new RecorderExportTiming(invalid).Speed);

    [Theory]
    [InlineData(0.01, 0.25)]
    [InlineData(100, 4)]
    [InlineData(0.25, 0.25)]
    [InlineData(4, 4)]
    public void PositiveOutOfRangeSpeedsAreBounded(double raw, double expected) =>
        Assert.Equal(expected, new RecorderExportTiming(raw).Speed);

    [Fact]
    public void FasterThanNormalTurnsTenEditedSecondsIntoEight() =>
        Assert.Equal(8, new RecorderExportTiming(1.25).OutputTime(10));

    [Fact]
    public void SlowMotionIncreasesDurationInsteadOfDroppingTime() =>
        Assert.Equal(40, new RecorderExportTiming(0.25).OutputTime(10));

    [Theory]
    [InlineData(0.25)]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.37)]
    [InlineData(1.5)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void TheRenderClockReversesExportScalingAtEverySupportedSpeed(double speed)
    {
        var timing = new RecorderExportTiming(speed);
        foreach (var seconds in new[] { 0.0, 0.001, 0.8, 1, 12.345, 3_600 })
            Assert.True(Math.Abs(timing.SourceTime(timing.OutputTime(seconds)) - seconds) < 0.000001);
    }
}
