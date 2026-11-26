// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the zoom, viewport, travel and focus-cluster cases of upstream Tests/RecorderFeatureTests.swift ("Screen recorder zoom",
// the hand-aimed travel check) and the pure maths of RecorderZoomAimingTests, plus the edge cases of the segment generator.
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.Core.Tests;

public class RecorderMotionZoomTests
{
    private static readonly PointerClick[] Burst = [MotionFixtures.Down(2.0), MotionFixtures.Down(2.4), MotionFixtures.Down(3.1)];

    // MARK: segments from clicks

    [Fact]
    public void ABurstOfClicksIsOneZoomThatHoldsNotAFlicker() =>
        Assert.Single(RecorderMotion.ZoomSegments(Burst, 20));

    [Fact]
    public void TheBurstZoomRunsFromBeforeTheFirstClickToAfterTheLastHold()
    {
        var segment = RecorderMotion.ZoomSegments(Burst, 20)[0];
        MotionFixtures.Near(1.7, segment.Start, 1e-9);
        MotionFixtures.Near(5.6, segment.End, 1e-9);
    }

    [Fact]
    public void TheZoomBeginsBeforeTheClickWhichIsOnlyPossibleOffline() =>
        Assert.True(RecorderMotion.ZoomSegments(Burst, 20)[0].Start < 2.0);

    [Fact]
    public void ALoneClickHasTheLeadInAndTheHold()
    {
        var segment = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], 20)[0];
        MotionFixtures.Near(2 - RecorderMotion.ZoomLeadIn, segment.Start, 1e-9);
        MotionFixtures.Near(2 + RecorderMotion.ZoomHold, segment.End, 1e-9);
        MotionFixtures.Near(2.8, segment.Duration, 1e-9);
    }

    [Fact]
    public void AClickRightAtTheStartCannotStartBeforeTheRecording()
    {
        var segment = RecorderMotion.ZoomSegments([MotionFixtures.Down(0.1)], 20)[0];
        Assert.Equal(0.001, segment.Start);
    }

    [Fact]
    public void ClicksFarApartGetAZoomEach()
    {
        var segments = RecorderMotion.ZoomSegments([MotionFixtures.Down(2.0), MotionFixtures.Down(12.0)], 20);
        Assert.Equal(2, segments.Count);
        Assert.True(segments[0].End < segments[1].Start);
    }

    [Fact]
    public void ClicksCloserThanTheHoldMerge()
    {
        // The second zoom would start 2.4 s after the first ends: inside the 2.5 s merge gap.
        Assert.Single(RecorderMotion.ZoomSegments([MotionFixtures.Down(2), MotionFixtures.Down(7.2)], 30));
        Assert.Equal(2, RecorderMotion.ZoomSegments([MotionFixtures.Down(2), MotionFixtures.Down(7.5)], 30).Count);
    }

    [Fact]
    public void MergingKeepsTheLaterEnd()
    {
        var segment = RecorderMotion.ZoomSegments([MotionFixtures.Down(2), MotionFixtures.Down(5)], 30)[0];
        MotionFixtures.Near(7.5, segment.End, 1e-9);
    }

    [Fact]
    public void ClicksAreSortedBeforeTheyAreMerged()
    {
        Assert.Equal(RecorderMotion.ZoomSegments(Burst, 20), RecorderMotion.ZoomSegments(Burst.Reverse().ToArray(), 20));
    }

    [Fact]
    public void OnlyPressesCauseAZoomNotReleases() =>
        Assert.Empty(RecorderMotion.ZoomSegments([MotionFixtures.Up(2), MotionFixtures.Up(5)], 20));

    [Fact]
    public void APressAndItsReleaseMakeOneZoomFromThePress()
    {
        var segments = RecorderMotion.ZoomSegments([MotionFixtures.Down(2), MotionFixtures.Up(2.2)], 20);
        Assert.Single(segments);
        MotionFixtures.Near(1.7, segments[0].Start, 1e-9);
    }

    [Fact]
    public void TheClickThatStoppedTheRecordingNeverCausesAZoom() =>
        Assert.Empty(RecorderMotion.ZoomSegments([MotionFixtures.Down(9.6)], 10));

    [Fact]
    public void AClickExactlyAtTheIgnoredTailEdgeIsIgnoredToo() =>
        Assert.Empty(RecorderMotion.ZoomSegments([MotionFixtures.Down(9.0)], 10));

    [Fact]
    public void AClickJustBeforeTheIgnoredTailThatLeavesTooLittleRoomIsDropped() =>
        // Starts at 8.6, must end by 9.2: 0.6 s is under the 0.9 s minimum.
        Assert.Empty(RecorderMotion.ZoomSegments([MotionFixtures.Down(8.9)], 10));

    [Fact]
    public void AZoomIsClampedToTheEndMarginWhenItStillFits()
    {
        var segment = RecorderMotion.ZoomSegments([MotionFixtures.Down(4.0)], 6)[0];
        MotionFixtures.Near(6 - RecorderMotion.ZoomEndMargin, segment.End, 1e-9);
    }

    [Fact]
    public void NoClipEndsInTheMiddleOfAZoom() =>
        Assert.All(RecorderMotion.ZoomSegments(Burst, 20), s => Assert.True(s.End <= 20 - RecorderMotion.ZoomEndMargin + 0.001));

    [Fact]
    public void ARecordingWithNoClicksHasNoZoom() =>
        Assert.Empty(RecorderMotion.ZoomSegments([], 20));

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    public void ARecordingWithNoLengthHasNoZoom(double duration) =>
        Assert.Empty(RecorderMotion.ZoomSegments([MotionFixtures.Down(1)], duration));

    [Fact]
    public void EverySegmentIsAtLeastTheMinimumLong()
    {
        var clicks = Enumerable.Range(0, 40).Select(i => MotionFixtures.Down(1 + i * 4.7)).ToArray();
        Assert.All(RecorderMotion.ZoomSegments(clicks, 200), s => Assert.True(s.Duration >= RecorderMotion.ZoomMinimumDuration));
    }

    [Fact]
    public void SegmentsNeverOverlapAndStayInOrder()
    {
        var clicks = Enumerable.Range(0, 60).Select(i => MotionFixtures.Down(0.5 + i * 3.3)).ToArray();
        var segments = RecorderMotion.ZoomSegments(clicks, 300);
        for (var i = 1; i < segments.Count; i++) Assert.True(segments[i].Start >= segments[i - 1].End);
    }

    // MARK: typing

    [Fact]
    public void TypingAfterAClickKeepsThatZoomOnTheFieldUntilWritingStops()
    {
        var zoom = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], [4, 5, 6], 20);
        Assert.True(zoom[0].End >= 7.39);
    }

    [Fact]
    public void APauseAfterFocusingAFieldDoesNotLoseItsTypingZoom()
    {
        var zoom = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], [9, 10], 20);
        Assert.True(zoom[0].End >= 11.39);
    }

    [Fact]
    public void TypingWithoutAClickNeverInventsAPlaceToZoom() =>
        Assert.Empty(RecorderMotion.ZoomSegments([], [2, 3], 20));

    [Fact]
    public void TypingFarAfterTheLastZoomBelongsToNoZoom()
    {
        // 4.5 + the 8 s continuation window ends at 12.5.
        var zoom = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], [13], 30);
        MotionFixtures.Near(4.5, zoom[0].End, 1e-9);
        var kept = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], [12.4], 30);
        MotionFixtures.Near(12.4 + RecorderMotion.TypingZoomTail, kept[0].End, 1e-9);
    }

    [Fact]
    public void TypingBeforeTheZoomStartsDoesNotExtendIt()
    {
        var zoom = RecorderMotion.ZoomSegments([MotionFixtures.Down(5)], [1.0], 30);
        MotionFixtures.Near(7.5, zoom[0].End, 1e-9);
    }

    [Fact]
    public void TypingTimesAreSortedAndNonFiniteOnesIgnored()
    {
        var a = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], [6, 4, 5], 20);
        var b = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], [4, double.NaN, 5, double.PositiveInfinity, 6], 20);
        Assert.Equal(a, b);
    }

    [Fact]
    public void TypingGoesToTheLatestZoomItBelongsTo()
    {
        var zoom = RecorderMotion.ZoomSegments([MotionFixtures.Down(2), MotionFixtures.Down(20)], [22], 40);
        Assert.Equal(2, zoom.Count);
        MotionFixtures.Near(4.5, zoom[0].End, 1e-9);
        MotionFixtures.Near(22 + RecorderMotion.TypingZoomTail, zoom[1].End, 1e-9);
    }

    [Fact]
    public void LongTypingStaysClampedToTheEndOfTheRecording()
    {
        var zoom = RecorderMotion.ZoomSegments([MotionFixtures.Down(2)], [4, 6, 8, 10, 12, 14], 12);
        MotionFixtures.Near(12 - RecorderMotion.ZoomEndMargin, zoom[0].End, 1e-9);
    }

    [Fact]
    public void NoTypingListIsTheSameAsAnEmptyOne() =>
        Assert.Equal(RecorderMotion.ZoomSegments(Burst, null, 20), RecorderMotion.ZoomSegments(Burst, [], 20));

    [Fact]
    public void TheZoomConstantsAreUpstreams()
    {
        Assert.Equal(0.3, RecorderMotion.ZoomLeadIn);
        Assert.Equal(2.5, RecorderMotion.ZoomHold);
        Assert.Equal(0.9, RecorderMotion.ZoomMinimumDuration);
        Assert.Equal(1.0, RecorderMotion.ZoomIgnoreTail);
        Assert.Equal(0.8, RecorderMotion.ZoomEndMargin);
        Assert.Equal(1.4, RecorderMotion.TypingZoomTail);
        Assert.Equal(8.0, RecorderMotion.TypingZoomContinuation);
        Assert.Equal(0.42, RecorderMotion.ZoomRampIn);
        Assert.Equal(0.65, RecorderMotion.ZoomRampOut);
        Assert.Equal(0.25, RecorderMotion.EdgeBand);
    }

    [Fact]
    public void ASegmentKnowsItsDuration()
    {
        Assert.Equal(4, new MotionZoomSegment(2, 6).Duration);
        Assert.Equal(0, new MotionZoomSegment(6, 2).Duration);
    }

    // MARK: automatic zoom spans for the editor

    [Fact]
    public void ASpanCarriesTheSegmentsTimes()
    {
        var spans = RecorderMotion.AutoZoomSpans(Burst, null, 20, []);
        var segments = RecorderMotion.ZoomSegments(Burst, 20);
        Assert.Equal(segments.Count, spans.Count);
        Assert.Equal(segments[0].Start, spans[0].Start);
        Assert.Equal(segments[0].End, spans[0].End);
    }

    [Fact]
    public void ASpanIsAimedWhereThePointerWasAtTheFirstPress()
    {
        PointerSample[] track = [MotionFixtures.At(0, 0, 0), MotionFixtures.At(10, 1, 0.5)];
        var span = RecorderMotion.AutoZoomSpans([MotionFixtures.Down(2)], null, 20, track)[0];
        MotionFixtures.Near(0.2, span.FocusX, 1e-9);
        MotionFixtures.Near(0.1, span.FocusY, 1e-9);
    }

    [Fact]
    public void AMergedBurstIsAimedAtItsFirstPress()
    {
        PointerSample[] track = [MotionFixtures.At(0, 0, 0), MotionFixtures.At(10, 1, 1)];
        var span = RecorderMotion.AutoZoomSpans(Burst, null, 20, track)[0];
        MotionFixtures.Near(0.2, span.FocusX, 1e-9);
    }

    [Fact]
    public void WithNoTrackASpanAimsAtTheMiddle()
    {
        var span = RecorderMotion.AutoZoomSpans([MotionFixtures.Down(2)], null, 20, [])[0];
        Assert.Equal(0.5, span.FocusX);
        Assert.Equal(0.5, span.FocusY);
    }

    [Fact]
    public void ASpanFocusStaysInsideTheFrame()
    {
        PointerSample[] track = [MotionFixtures.At(0, -0.4, 1.8), MotionFixtures.At(10, -0.4, 1.8)];
        var span = RecorderMotion.AutoZoomSpans([MotionFixtures.Down(2)], null, 20, track)[0];
        Assert.Equal(0, span.FocusX);
        Assert.Equal(1, span.FocusY);
    }

    [Fact]
    public void ASeparateClickMakesASeparateSpanAimedAtItsOwnPlace()
    {
        PointerSample[] track = [MotionFixtures.At(0, 0.1, 0.1), MotionFixtures.At(10, 0.1, 0.1), MotionFixtures.At(10.1, 0.9, 0.8), MotionFixtures.At(30, 0.9, 0.8)];
        var spans = RecorderMotion.AutoZoomSpans([MotionFixtures.Down(5), MotionFixtures.Down(15)], null, 40, track);
        Assert.Equal(2, spans.Count);
        MotionFixtures.Near(0.1, spans[0].FocusX, 1e-9);
        MotionFixtures.Near(0.9, spans[1].FocusX, 1e-9);
        MotionFixtures.Near(0.8, spans[1].FocusY, 1e-9);
    }

    [Fact]
    public void NoClicksGiveNoSpans() =>
        Assert.Empty(RecorderMotion.AutoZoomSpans([], [3, 4], 20, []));

    // MARK: progress

    private static readonly MotionZoomSegment[] OneSegment = [new(2, 6)];

    [Fact]
    public void BeforeTheSegmentThePictureIsUntouched() =>
        Assert.Equal(0, RecorderMotion.ZoomProgress(1.5, OneSegment));

    [Fact]
    public void InTheMiddleOfTheSegmentTheZoomIsFullyIn() =>
        Assert.Equal(1, RecorderMotion.ZoomProgress(4, OneSegment));

    [Fact]
    public void TheZoomEasesInRatherThanCutting()
    {
        var progress = RecorderMotion.ZoomProgress(2.2, OneSegment);
        Assert.True(progress > 0 && progress < 1);
    }

    [Fact]
    public void TheZoomEasesOutRatherThanCutting()
    {
        var progress = RecorderMotion.ZoomProgress(6.3, OneSegment);
        Assert.True(progress > 0 && progress < 1);
    }

    [Fact]
    public void TheRampsAreHalfwayAtTheirMidpoints()
    {
        MotionFixtures.Near(0.5, RecorderMotion.ZoomProgress(2 + 0.21, OneSegment), 1e-9);
        MotionFixtures.Near(0.5, RecorderMotion.ZoomProgress(6 + 0.325, OneSegment), 1e-9);
    }

    [Fact]
    public void TheZoomIsFullyIn_AtTheEndOfTheRampInAndAtTheSegmentEnd()
    {
        MotionFixtures.Near(1, RecorderMotion.ZoomProgress(2.42, OneSegment), 1e-9);
        MotionFixtures.Near(1, RecorderMotion.ZoomProgress(6.0, OneSegment), 1e-9);
    }

    [Fact]
    public void TheZoomIsGoneAfterTheRampOut()
    {
        Assert.Equal(0, RecorderMotion.ZoomProgress(6.65, OneSegment));
        Assert.Equal(0, RecorderMotion.ZoomProgress(9, OneSegment));
    }

    [Fact]
    public void ARampStartsAtNothingAndNeverGoesNegative()
    {
        Assert.Equal(0, RecorderMotion.ZoomProgress(2.0, OneSegment));
        Assert.Equal(0, RecorderMotion.ZoomProgress(1.9995, OneSegment));
    }

    [Fact]
    public void NoSegmentsMeansNoZoom() =>
        Assert.Equal(0, RecorderMotion.ZoomProgress(3, []));

    [Fact]
    public void ProgressRisesThroughTheRampInAndFallsThroughTheRampOut()
    {
        var up = Enumerable.Range(0, 43).Select(i => RecorderMotion.ZoomProgress(2 + i * 0.01, OneSegment)).ToArray();
        var down = Enumerable.Range(0, 66).Select(i => RecorderMotion.ZoomProgress(6 + i * 0.01, OneSegment)).ToArray();
        for (var i = 1; i < up.Length; i++) Assert.True(up[i] >= up[i - 1]);
        for (var i = 1; i < down.Length; i++) Assert.True(down[i] <= down[i - 1]);
    }

    [Fact]
    public void ProgressUsesTheSegmentThatContainsTheMoment()
    {
        MotionZoomSegment[] two = [new(2, 4), new(10, 14)];
        Assert.Equal(1, RecorderMotion.ZoomProgress(12, two));
        Assert.Equal(0, RecorderMotion.ZoomProgress(7, two));
        Assert.Equal(1, RecorderMotion.ZoomProgress(3, two));
    }

    [Fact]
    public void ProgressStaysInZeroToOneEverywhere()
    {
        MotionZoomSegment[] two = [new(2, 4), new(4.2, 8)];
        for (var t = -1.0; t < 12; t += 0.017) Assert.InRange(RecorderMotion.ZoomProgress(t, two), 0, 1);
    }

    // MARK: viewport

    [Theory]
    [InlineData(1.2)]
    [InlineData(1.8)]
    [InlineData(2.5)]
    [InlineData(3.0)]
    public void TheZoomedViewportIsInsideTheFrameByConstruction(double zoom)
    {
        foreach (var travel in new[] { -1.0, 0.0, 0.37, 1.0, 2.0 })
        {
            var origin = RecorderMotion.ViewportOrigin(new PointD(travel, travel), zoom);
            var span = 1 / zoom;
            Assert.True(origin.X >= -1e-9 && origin.X + span <= 1 + 1e-9);
            Assert.True(origin.Y >= -1e-9 && origin.Y + span <= 1 + 1e-9);
        }
    }

    [Fact]
    public void TheOriginIsTravelTimesOneMinusOneOverZoom()
    {
        var origin = RecorderMotion.ViewportOrigin(new PointD(0.5, 1), 4);
        MotionFixtures.Near(0.375, origin.X, 1e-12);
        MotionFixtures.Near(0.75, origin.Y, 1e-12);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0.5)]
    [InlineData(-3)]
    public void WithNoZoomTheViewportIsTheWholeFrame(double zoom) =>
        Assert.Equal(new PointD(0, 0), RecorderMotion.ViewportOrigin(new PointD(0.9, 0.9), zoom));

    [Fact]
    public void APointerNearAnEdgePinsTheViewFlushToItSoCornersStayReachable()
    {
        Assert.Equal(0, RecorderMotion.TravelParameter(0.05));
        Assert.Equal(1, RecorderMotion.TravelParameter(0.95));
    }

    [Fact]
    public void APointerInTheMiddleKeepsTheViewCentred() =>
        MotionFixtures.Near(0.5, RecorderMotion.TravelParameter(0.5), 1e-9);

    [Theory]
    [InlineData(0.25, 0)]
    [InlineData(0.375, 0.25)]
    [InlineData(0.625, 0.75)]
    [InlineData(0.75, 1)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(-3, 0)]
    [InlineData(3, 1)]
    public void TheEdgeBandMapsFocusToTravelLinearly(double focus, double expected) =>
        MotionFixtures.Near(expected, RecorderMotion.TravelParameter(focus), 1e-12);

    [Fact]
    public void ASpotPickedNearTheEdgePinsTheViewToThatEdge() =>
        MotionFixtures.Near(1, RecorderMotion.ExactTravelParameter(0.9, 2), 0.001);

    [Fact]
    public void ASpotPickedInTheMiddleKeepsTheViewCentred() =>
        MotionFixtures.Near(0.5, RecorderMotion.ExactTravelParameter(0.5, 2), 0.001);

    [Theory]
    [InlineData(0.25, 2, 0)]
    [InlineData(0.75, 2, 1)]
    [InlineData(0.3, 4, 0.2333333333)]
    [InlineData(0.5, 4, 0.5)]
    [InlineData(0.0, 4, 0)]
    public void TheExactTravelCentresTheViewOnTheSpotWhereItCan(double focus, double zoom, double expected) =>
        MotionFixtures.Near(expected, RecorderMotion.ExactTravelParameter(focus, zoom), 1e-9);

    [Theory]
    [InlineData(1)]
    [InlineData(0.4)]
    [InlineData(1.00001)]
    public void WhenThereIsNoRoomToTravelTheViewStaysCentred(double zoom) =>
        Assert.Equal(0.5, RecorderMotion.ExactTravelParameter(0.9, zoom));

    [Fact]
    public void AnExactSpotInTheViewportCentreLandsInTheViewport()
    {
        // Whatever zoom, the spot a person chose is inside the visible rectangle that travel produces.
        foreach (var zoom in new[] { 1.5, 2, 3, 5 })
        foreach (var focus in new[] { 0.0, 0.1, 0.5, 0.93, 1.0 })
        {
            var travel = RecorderMotion.ExactTravelParameter(focus, zoom);
            var origin = RecorderMotion.ViewportOrigin(new PointD(travel, travel), zoom);
            Assert.InRange(focus, origin.X - 1e-9, origin.X + 1 / zoom + 1e-9);
        }
    }

    [Fact]
    public void TheAutomaticTravelNeverLeavesZeroToOne()
    {
        for (var focus = -1.0; focus < 2; focus += 0.07) Assert.InRange(RecorderMotion.TravelParameter(focus), 0, 1);
    }

    // MARK: focus clusters

    private static readonly PointD[] ThreePoints = [new(0.1, 0.1), new(0.11, 0.1), new(0.9, 0.9)];

    [Fact]
    public void AJumpAcrossTheScreenStartsANewPlaceToLookAt() =>
        Assert.True(RecorderMotion.FocusClusters(ThreePoints, 60, 2).Count >= 2);

    [Fact]
    public void AtTheStartThePictureLooksWhereThePointerStarted()
    {
        var clusters = RecorderMotion.FocusClusters(ThreePoints, 60, 2);
        Assert.Equal(clusters[0].Center, RecorderMotion.Focus(0, clusters));
    }

    [Fact]
    public void AClusterIsCentredOnItsBox()
    {
        var clusters = RecorderMotion.FocusClusters(ThreePoints, 60, 2);
        MotionFixtures.Near(0.105, clusters[0].Center.X, 1e-12);
        MotionFixtures.Near(0.1, clusters[0].Center.Y, 1e-12);
        Assert.Equal(new PointD(0.9, 0.9), clusters[1].Center);
    }

    [Fact]
    public void ANewClusterStartsAtTheFrameThatBrokeTheBox()
    {
        var clusters = RecorderMotion.FocusClusters(ThreePoints, 60, 2);
        Assert.Equal(0, clusters[0].Time);
        MotionFixtures.Near(2.0 / 60, clusters[1].Time, 1e-12);
    }

    [Fact]
    public void NoPointsMeansNoClustersAndTheMiddleOfTheFrame()
    {
        Assert.Empty(RecorderMotion.FocusClusters([], 60, 2));
        Assert.Equal(new PointD(0.5, 0.5), RecorderMotion.Focus(3, []));
    }

    [Fact]
    public void ASinglePointIsOneClusterAtItself()
    {
        var clusters = RecorderMotion.FocusClusters([new PointD(0.3, 0.8)], 60, 2);
        Assert.Single(clusters);
        Assert.Equal(new MotionFocusCluster(0, new PointD(0.3, 0.8)), clusters[0]);
    }

    [Fact]
    public void TheBoxIsHalfAsWideAsWhatIsVisibleAndSevenTenthsAsTall()
    {
        Assert.Equal(0.5, RecorderMotion.ClusterWidthFraction);
        Assert.Equal(0.7, RecorderMotion.ClusterHeightFraction);
        // At zoom 1 the box is 0.5 wide: a point 0.5 away fits, 0.51 away starts a new cluster.
        Assert.Single(RecorderMotion.FocusClusters([new PointD(0, 0), new PointD(0.25, 0), new PointD(0.5, 0)], 60, 1));
        Assert.Equal(2, RecorderMotion.FocusClusters([new PointD(0, 0), new PointD(0.25, 0), new PointD(0.51, 0)], 60, 1).Count);
        // Height 0.7.
        Assert.Single(RecorderMotion.FocusClusters([new PointD(0, 0), new PointD(0, 0.7)], 60, 1));
        Assert.Equal(2, RecorderMotion.FocusClusters([new PointD(0, 0), new PointD(0, 0.71)], 60, 1).Count);
    }

    [Fact]
    public void ZoomingInShrinksTheBoxSoTheViewFollowsMoreOften()
    {
        var points = Enumerable.Range(0, 100).Select(i => new PointD(i * 0.005, 0.5)).ToArray();
        Assert.True(RecorderMotion.FocusClusters(points, 60, 4).Count > RecorderMotion.FocusClusters(points, 60, 1.5).Count);
    }

    [Fact]
    public void ANoZoomBelowOneIsTreatedAsOne()
    {
        var points = Enumerable.Range(0, 100).Select(i => new PointD(i * 0.005, 0.5)).ToArray();
        Assert.Equal(RecorderMotion.FocusClusters(points, 60, 1), RecorderMotion.FocusClusters(points, 60, 0.2));
    }

    [Fact]
    public void ClusterTimesAreAscending()
    {
        var points = Enumerable.Range(0, 300).Select(i => new PointD((i * 0.037) % 1, (i * 0.011) % 1)).ToArray();
        var clusters = RecorderMotion.FocusClusters(points, 60, 2);
        for (var i = 1; i < clusters.Count; i++) Assert.True(clusters[i].Time > clusters[i - 1].Time);
    }

    [Fact]
    public void EveryPointIsInsideTheBoxOfTheClusterItBelongsTo()
    {
        var points = Enumerable.Range(0, 300).Select(i => new PointD((i * 0.037) % 1, (i * 0.011) % 1)).ToArray();
        var clusters = RecorderMotion.FocusClusters(points, 60, 2);
        for (var f = 0; f < points.Length; f++)
        {
            var center = RecorderMotion.Focus(f / 60.0 + 1e-9, clusters);
            Assert.True(Math.Abs(points[f].X - center.X) <= 0.25 / 2 + 1e-9 && Math.Abs(points[f].Y - center.Y) <= 0.35 / 2 + 1e-9);
        }
    }

    [Fact]
    public void FocusHoldsTheLatestClusterAtOrBeforeTheMoment()
    {
        MotionFocusCluster[] clusters = [new(0, new PointD(0.1, 0.1)), new(1, new PointD(0.5, 0.5)), new(2, new PointD(0.9, 0.9))];
        Assert.Equal(new PointD(0.1, 0.1), RecorderMotion.Focus(0.99, clusters));
        Assert.Equal(new PointD(0.5, 0.5), RecorderMotion.Focus(1, clusters));
        Assert.Equal(new PointD(0.5, 0.5), RecorderMotion.Focus(1.5, clusters));
        Assert.Equal(new PointD(0.9, 0.9), RecorderMotion.Focus(50, clusters));
    }

    [Fact]
    public void AFocusCursorCarriedAcrossFramesAnswersWhatAFreshScanAnswers()
    {
        var points = Enumerable.Range(0, 600).Select(i => new PointD((i * 0.037) % 1, (i * 0.011) % 1)).ToArray();
        var clusters = RecorderMotion.FocusClusters(points, 60, 2);
        var cursor = 0;
        for (var f = 0; f < 700; f++)
            Assert.Equal(RecorderMotion.Focus(f / 60.0, clusters), RecorderMotion.Focus(f / 60.0, clusters, ref cursor));
    }
}
