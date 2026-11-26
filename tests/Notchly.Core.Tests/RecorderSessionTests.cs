// SPDX-License-Identifier: GPL-3.0-or-later
// Ports of upstream RecorderFeatureTests (the geometry and policy block, the pause timeline, the start gate, quality, trim, filmstrip, GIF
// and disk rows, the canvas block), RecorderSampleTimingTests (the clock part), RecorderWriterTests.checkClock and
// RecorderPreparationTests (as pure decisions). AVFoundation, SwiftUI, defaults wiring and permission rows are skipped.
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.Core.Tests;

public class RecorderSessionTests
{
    // ---- Start gate -------------------------------------------------------------------------------

    [Fact]
    public void TheStartGateAdmitsOneAuthorizedStart()
    {
        var gate = new RecorderStartGate();
        Assert.True(gate.Begin());
        Assert.True(gate.IsAuthorized);
        Assert.False(gate.Begin());
    }

    [Fact]
    public void StopOwnsTheWriterWhenItWinsTheStartRace()
    {
        var gate = new RecorderStartGate();
        Assert.True(gate.Begin());
        Assert.True(gate.CancelAndClaimStop());
        Assert.False(gate.ClaimStartFailure());
        Assert.False(gate.IsAuthorized);
    }

    [Fact]
    public void AFailedStartOwnsTheWriterWhenItWinsTheStopRace()
    {
        var gate = new RecorderStartGate();
        Assert.True(gate.Begin());
        Assert.True(gate.ClaimStartFailure());
        Assert.False(gate.CancelAndClaimStop());
        gate.Finish();
    }

    [Fact]
    public void ACancelledGateAdmitsNoStart()
    {
        var gate = new RecorderStartGate();
        gate.CancelAndClaimStop();
        Assert.False(gate.Begin());
        Assert.False(gate.IsAuthorized);
    }

    [Fact]
    public async Task StopWaitsWhileTheStartIsSuspendedAndResumesWhenItUnwinds()
    {
        var gate = new RecorderStartGate();
        gate.Begin();
        gate.CancelAndClaimStop();
        var waiting = gate.WaitUntilFinishedAsync();
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);
        gate.Finish();
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(gate.IsAuthorized);
    }

    [Fact]
    public void WaitingWithNoStartInFlightCompletesAtOnce()
    {
        var gate = new RecorderStartGate();
        Assert.True(gate.WaitUntilFinishedAsync().IsCompleted);
        Assert.True(gate.WaitUntilFinished(TimeSpan.Zero));
    }

    [Fact]
    public void FinishingWithoutAStartChangesNothing()
    {
        var gate = new RecorderStartGate();
        gate.Finish();
        Assert.True(gate.Begin());
    }

    [Fact]
    public async Task EveryWaiterIsReleasedByOneFinish()
    {
        var gate = new RecorderStartGate();
        gate.Begin();
        var waiters = Enumerable.Range(0, 5).Select(_ => gate.WaitUntilFinishedAsync()).ToArray();
        Assert.All(waiters, task => Assert.False(task.IsCompleted));
        gate.Finish();
        await Task.WhenAll(waiters).WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void ABlockingWaitTimesOutWhileTheStartIsStillInFlight()
    {
        var gate = new RecorderStartGate();
        gate.Begin();
        Assert.False(gate.WaitUntilFinished(TimeSpan.FromMilliseconds(30)));
    }

    [Fact]
    public void ExactlyOneThreadClaimsTheWriter()
    {
        for (var round = 0; round < 50; round++)
        {
            var gate = new RecorderStartGate();
            gate.Begin();
            var claims = new bool[2];
            Parallel.Invoke(
                () => claims[0] = gate.ClaimStartFailure(),
                () => claims[1] = gate.CancelAndClaimStop());
            Assert.Equal(1, claims.Count(claimed => claimed));
        }
    }

    // ---- Capture lifecycle ------------------------------------------------------------------------

    [Fact]
    public void CaptureAcceptsSamplesOnlyWhileItsOneStartIsActive()
    {
        var capture = new RecorderCaptureLifecycle();
        Assert.False(capture.AcceptsSamples);
        Assert.True(capture.BeginStart());
        Assert.True(capture.AcceptsSamples);
        Assert.False(capture.IsRunning);
        Assert.True(capture.DidStart());
        Assert.True(capture.IsRunning);
    }

    [Fact]
    public void CaptureStaysTerminalAfterStop()
    {
        var capture = new RecorderCaptureLifecycle();
        capture.BeginStart();
        capture.DidStart();
        capture.Stop();
        Assert.False(capture.AcceptsSamples);
        Assert.False(capture.IsRunning);
        Assert.False(capture.BeginStart());
        Assert.False(capture.DidStart());
    }

    [Fact]
    public void CaptureCannotStartTwiceOrFinishStartingWithoutBeginning()
    {
        var capture = new RecorderCaptureLifecycle();
        Assert.False(capture.DidStart());
        Assert.True(capture.BeginStart());
        Assert.False(capture.BeginStart());
    }

    [Fact]
    public void AnIdleCaptureCanBeStoppedAndNeverRevives()
    {
        var capture = new RecorderCaptureLifecycle();
        capture.Stop();
        Assert.False(capture.BeginStart());
    }

    // ---- Pause timeline ---------------------------------------------------------------------------

    [Fact]
    public void ARecordingEntersOnePauseOnlyOnce()
    {
        var timeline = new RecorderPauseTimeline();
        Assert.True(timeline.Pause(3));
        Assert.False(timeline.Pause(4));
        Assert.True(timeline.IsPaused);
    }

    [Fact]
    public void AnOpenPauseFreezesElapsedTimeAndDiscardsSamples()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(3);
        Assert.Equal(3, timeline.Elapsed(0, 7));
        Assert.Null(timeline.SampleTime(5, 0.01, 0));
    }

    [Fact]
    public void ARecordingResumesAnOpenPauseOnlyOnce()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(3);
        Assert.True(timeline.Resume(8));
        Assert.False(timeline.Resume(9));
        Assert.False(timeline.IsPaused);
    }

    [Fact]
    public void VideoAudioAndEventTimeCloseThePausedGapExactly()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(3);
        timeline.Resume(8);
        Assert.Equal(2, timeline.SampleTime(2, 0.01, 0));
        Assert.Equal(3, timeline.SampleTime(8, 0.01, 0));
        Assert.Equal(5, timeline.EventTime(10, 0));
    }

    [Fact]
    public void AnAudioBufferCrossingThePauseEdgeIsDroppedInsteadOfOverlapping()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(3);
        timeline.Resume(8);
        Assert.Null(timeline.SampleTime(2.99, 0.02, 0));
    }

    [Fact]
    public void ALateSampleFromBeforeTheOriginStaysOut()
    {
        var timeline = new RecorderPauseTimeline();
        Assert.Null(timeline.SampleTime(-0.01, 0.01, 0));
    }

    [Fact]
    public void SeveralPausesStayExcludedFromEveryTrack()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(3);
        timeline.Resume(8);
        timeline.Pause(12);
        timeline.Resume(14);
        Assert.Null(timeline.EventTime(13, 0));
        Assert.Equal(9, timeline.Elapsed(0, 16));
    }

    [Fact]
    public void AnEventAtTheInstantAPauseEndsIsKeptButOneAtItsStartIsNot()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(3);
        timeline.Resume(8);
        Assert.Null(timeline.EventTime(3, 0));
        Assert.Equal(3, timeline.EventTime(8, 0));
    }

    [Fact]
    public void ANonFiniteTimeNeverPausesOrResumes()
    {
        var timeline = new RecorderPauseTimeline();
        Assert.False(timeline.Pause(double.NaN));
        Assert.False(timeline.Pause(double.PositiveInfinity));
        Assert.False(timeline.Resume(1));
        timeline.Pause(1);
        Assert.False(timeline.Resume(double.NaN));
        Assert.True(timeline.IsPaused);
    }

    [Fact]
    public void AResumeBeforeThePauseStartCountsAsAnEmptyPause()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(5);
        timeline.Resume(4);
        Assert.Equal(7, timeline.Elapsed(0, 7));
    }

    [Theory]
    [InlineData(double.NaN, 5)]
    [InlineData(0, double.NaN)]
    [InlineData(5, 5)]
    [InlineData(5, 1)]
    public void ElapsedIsZeroWhenTimeDoesNotMoveForward(double origin, double time) =>
        Assert.Equal(0, new RecorderPauseTimeline().Elapsed(origin, time));

    [Fact]
    public void ElapsedCountsFromAnOriginThatIsNotZero()
    {
        var timeline = new RecorderPauseTimeline();
        timeline.Pause(110);
        timeline.Resume(120);
        Assert.Equal(15, timeline.Elapsed(100, 125));
    }

    // ---- Pause clock ------------------------------------------------------------------------------

    [Fact]
    public void ASessionThatHasNotBegunAdmitsNoEventsOrPauses()
    {
        var clock = new RecorderPauseClock();
        Assert.Null(clock.EventTime(100));
        Assert.Null(clock.SampleTime(100, 0.01));
        Assert.Equal(0, clock.Elapsed(100));
        Assert.False(clock.Pause(100));
    }

    [Fact]
    public void TheSharedOriginRequiresAFiniteTimestamp()
    {
        var clock = new RecorderPauseClock();
        Assert.False(clock.Begin(double.NaN));
        Assert.False(clock.Begin(double.PositiveInfinity));
        Assert.True(clock.Begin(100));
    }

    [Fact]
    public void StartingALaterSourceCannotResetTheOriginOrElapsedDisplay()
    {
        var clock = new RecorderPauseClock();
        clock.Begin(100);
        Assert.False(clock.Begin(100.3));
        Assert.Equal(0.3, clock.Elapsed(100.3), 4);
    }

    [Fact]
    public void EventsAndSamplesPrecedingTheRecordingAreRejected()
    {
        var clock = new RecorderPauseClock();
        clock.Begin(100);
        Assert.Null(clock.EventTime(99.9));
        Assert.Null(clock.SampleTime(99.9, 0.01));
    }

    [Fact]
    public void PausingFreezesTheSharedElapsedDisplayAndDiscardsEvents()
    {
        var clock = new RecorderPauseClock();
        clock.Begin(100);
        Assert.True(clock.Pause(110));
        Assert.True(clock.IsPaused);
        Assert.Equal(10, clock.Elapsed(115));
        Assert.Null(clock.EventTime(115));
    }

    [Fact]
    public void SamplesEventsAndElapsedDisplayRemoveTheSamePause()
    {
        var clock = new RecorderPauseClock();
        clock.Begin(100);
        clock.Pause(110);
        Assert.True(clock.Resume(120));
        Assert.False(clock.IsPaused);
        Assert.Equal(11, clock.SampleTime(121, 0.01));
        Assert.Equal(11, clock.EventTime(121));
        Assert.Equal(11, clock.Elapsed(121));
    }

    [Fact]
    public void TheClockIsSafeToUseFromManyThreads()
    {
        var clock = new RecorderPauseClock();
        clock.Begin(0);
        Parallel.For(0, 2000, i =>
        {
            if (i % 100 == 0) { clock.Pause(i); clock.Resume(i + 1); }
            clock.Elapsed(i);
            clock.EventTime(i);
        });
        Assert.False(clock.IsPaused);
    }

    // ---- Pending start (RecorderPreparationTests, as pure decisions) --------------------------------

    [Theory]
    [InlineData(4, 4, true, true)]
    [InlineData(4, 5, true, false)]
    [InlineData(4, 4, false, false)]
    [InlineData(1, 2, false, false)]
    public void ALateResponseCannotStartACancelledOrUninstalledRecorder(int request, int current, bool available, bool expected) =>
        Assert.Equal(expected, RecorderSupport.PendingStartIsAuthorized(request, current, available));

    [Fact]
    public void OnlyTheProtectedOwnWindowsAreKeptInTheRecording()
    {
        var excepted = RecorderSupport.ExceptedOwnWindowIds([1, 2, 3], [2]);
        Assert.Equal(new HashSet<long> { 1, 3 }, excepted);
    }

    // ---- Even sizes and the snapped rect ------------------------------------------------------------

    private static readonly RectD Display = new(0, 0, 2940, 1912);

    [Fact]
    public void APickedAreaIsSnappedToEvenPixels()
    {
        var odd = RecorderSupport.SnappedPixelRect(new RectD(10.7, 20.2, 641.4, 401.9), Display);
        Assert.Equal(0, odd.Width % 2);
        Assert.Equal(0, odd.Height % 2);
        Assert.Equal(640, odd.Width);
        Assert.Equal(400, odd.Height);
    }

    [Fact]
    public void SnappingMovesTheOriginToWholePixelsWithoutShiftingTheArea()
    {
        var odd = RecorderSupport.SnappedPixelRect(new RectD(10.7, 20.2, 641.4, 401.9), Display);
        Assert.Equal(10, odd.X);
        Assert.Equal(20, odd.Y);
    }

    [Fact]
    public void AnAreaThatRunsOffTheDisplayIsBroughtBackInside()
    {
        var overflowing = RecorderSupport.SnappedPixelRect(new RectD(2900, 1900, 400, 400), Display);
        Assert.True(overflowing.X >= Display.X && overflowing.Y >= Display.Y);
        Assert.True(overflowing.Right <= Display.Right && overflowing.Bottom <= Display.Bottom);
    }

    [Fact]
    public void AClampedAreaNeverCollapsesBelowTheSmallestRecordableSize()
    {
        var overflowing = RecorderSupport.SnappedPixelRect(new RectD(2900, 1900, 400, 400), Display);
        Assert.True(overflowing.Width >= RecorderSupport.MinimumSide);
        Assert.True(overflowing.Height >= RecorderSupport.MinimumSide);
    }

    [Fact]
    public void ABrokenRectangleFallsBackToTheWholeDisplay()
    {
        var broken = RecorderSupport.SnappedPixelRect(new RectD(double.NaN, 0, 100, 100), Display);
        Assert.Equal(new RectD(0, 0, 2940, 1912), broken);
    }

    [Fact]
    public void AnAreaEntirelyOutsideTheDisplayBecomesTheDisplay()
    {
        var far = RecorderSupport.SnappedPixelRect(new RectD(5000, 5000, 100, 100), Display);
        Assert.Equal(new RectD(0, 0, 2940, 1912), far);
    }

    [Fact]
    public void AnAreaInsideTheDisplayWithEvenSidesIsKeptExactly()
    {
        var rect = new RectD(100, 200, 640, 480);
        Assert.Equal(rect, RecorderSupport.SnappedPixelRect(rect, Display));
    }

    [Fact]
    public void ADisplayWithAnOffsetOriginKeepsTheAreaInsideIt()
    {
        var second = new RectD(1920, 0, 1920, 1080);
        var snapped = RecorderSupport.SnappedPixelRect(new RectD(3800, 1000, 400, 400), second);
        Assert.True(snapped.X >= second.X && snapped.Right <= second.Right);
        Assert.True(snapped.Y >= second.Y && snapped.Bottom <= second.Bottom);
    }

    [Theory]
    [InlineData(641, 401, 640, 400)]
    [InlineData(640, 400, 640, 400)]
    [InlineData(31, 20, 32, 32)]
    [InlineData(33, 33, 32, 32)]
    [InlineData(35, 99.9, 34, 98)]
    [InlineData(1921, 1081, 1920, 1080)]
    public void EvenSizeRoundsDownToEvenAndNeverBelowTheMinimum(double w, double h, double ew, double eh) =>
        Assert.Equal(new SizeD(ew, eh), RecorderSupport.EvenSize(new SizeD(w, h)));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-10)]
    public void ANonFiniteOrNegativeSideBecomesTheMinimum(double side) =>
        Assert.Equal(new SizeD(32, 32), RecorderSupport.EvenSize(new SizeD(side, side)));

    // ---- Elapsed label ----------------------------------------------------------------------------

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(7, "0:07")]
    [InlineData(59, "0:59")]
    [InlineData(60, "1:00")]
    [InlineData(754, "12:34")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3723, "1:02:03")]
    [InlineData(36000, "10:00:00")]
    [InlineData(-5, "0:00")]
    public void ElapsedTimeReadsLikeAPlayerPosition(int seconds, string expected) =>
        Assert.Equal(expected, RecorderSupport.ElapsedLabel(seconds));

    // ---- System audio source ------------------------------------------------------------------------

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, true, true)]
    public void ACaptureIsTrustedOnlyForSoundItActuallyHeard(bool previously, bool tap, bool stream, bool expected) =>
        Assert.Equal(expected, RecorderSupport.TrustsSystemAudioTap(previously, tap, stream));

    [Theory]
    [InlineData(null, 50, null)]
    [InlineData(50, 50, null)]
    [InlineData(0, 50, null)]
    [InlineData(-4, 50, null)]
    [InlineData(77, 50, 77)]
    public void AWindowRecordingHearsTheAppThatOwnsTheWindow(int? owner, int own, int? expected) =>
        Assert.Equal(expected, RecorderSupport.SystemAudioApp(owner, own));

    [Fact]
    public void AnAppsCaptureIsMadeAgainOnlyWhenItsProcessesReallyChanged()
    {
        Assert.False(RecorderSupport.RebuildsAppTap<uint>(new HashSet<uint> { 4, 9 }, new HashSet<uint> { 9, 4 }));
        Assert.False(RecorderSupport.RebuildsAppTap<uint>(new HashSet<uint> { 4 }, new HashSet<uint>()));
        Assert.True(RecorderSupport.RebuildsAppTap<uint>(new HashSet<uint> { 4 }, new HashSet<uint> { 4, 9 }));
        Assert.True(RecorderSupport.RebuildsAppTap<uint>(new HashSet<uint> { 4, 9 }, new HashSet<uint> { 4 }));
    }

    // ---- Frame rate and quality ----------------------------------------------------------------------

    [Theory]
    [InlineData(60, 60)]
    [InlineData(30, 30)]
    [InlineData(144, 60)]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    public void AnUnknownFrameRateFallsBackToTheSmoothDefault(int raw, int expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedFrameRate(raw));

    [Theory]
    [InlineData("high", RecorderQuality.High)]
    [InlineData("small", RecorderQuality.Small)]
    [InlineData("balanced", RecorderQuality.Balanced)]
    [InlineData("nonsense", RecorderQuality.Balanced)]
    [InlineData("", RecorderQuality.Balanced)]
    [InlineData(null, RecorderQuality.Balanced)]
    [InlineData("High", RecorderQuality.Balanced)]
    public void AnUnknownQualityFallsBackToBalanced(string? raw, RecorderQuality expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedQuality(raw));

    [Theory]
    [InlineData(RecorderQuality.Small, "small", 0.5, 0.05, 10)]
    [InlineData(RecorderQuality.Balanced, "balanced", 1, 0.06, 10)]
    [InlineData(RecorderQuality.High, "high", 1, 0.09, 2)]
    public void EachQualityPresetHasItsOwnNumbers(RecorderQuality quality, string raw, double scale, double bitsPerPixel, double keyframes)
    {
        Assert.Equal(raw, quality.Raw());
        Assert.Equal(scale, quality.OutputScale());
        Assert.Equal(bitsPerPixel, quality.BitsPerPixel());
        Assert.Equal(keyframes, quality.KeyframeSeconds());
    }

    [Fact]
    public void TheMasterTakeIsAlwaysEncodedAtTheTopPreset() =>
        Assert.Equal(RecorderQuality.High, RecorderSupport.TakeQuality);

    [Fact]
    public void TheSmallPresetHalvesThePictureAndStaysOnEvenPixels() =>
        Assert.Equal(new SizeD(1470, 956), RecorderSupport.OutputSize(new SizeD(2940, 1912), RecorderQuality.Small));

    [Theory]
    [InlineData(RecorderQuality.High)]
    [InlineData(RecorderQuality.Balanced)]
    public void FullQualityPresetsKeepEveryPixel(RecorderQuality quality) =>
        Assert.Equal(new SizeD(2940, 1912), RecorderSupport.OutputSize(new SizeD(2940, 1912), quality));

    [Fact]
    public void ThePresetsUseProgressivelySmallerDimensionsAndBitRates()
    {
        var high = RecorderSupport.AverageBitRate(2940, 1912, 60, RecorderQuality.High);
        var balanced = RecorderSupport.AverageBitRate(2940, 1912, 60, RecorderQuality.Balanced);
        var small = RecorderSupport.AverageBitRate(1470, 956, 60, RecorderQuality.Small);
        Assert.True(high > balanced && balanced > small);
        Assert.Equal(30_354_912, high);
        Assert.Equal(20_236_608, balanced);
        Assert.Equal(4_215_960, small);
    }

    [Fact]
    public void EvenATinyAreaGetsAUsableStream() =>
        Assert.Equal(800_000, RecorderSupport.AverageBitRate(64, 64, 30, RecorderQuality.Small));

    [Fact]
    public void NoPresetAsksForMoreThanTheEncoderSustains() =>
        Assert.Equal(60_000_000, RecorderSupport.AverageBitRate(7680, 4320, 60, RecorderQuality.High));

    [Fact]
    public void ZeroOrNegativeDimensionsAreTreatedAsOnePixel() =>
        Assert.Equal(800_000, RecorderSupport.AverageBitRate(0, -5, 0, RecorderQuality.High));

    [Theory]
    [InlineData(RecorderExportFormat.Video, "video")]
    [InlineData(RecorderExportFormat.Gif, "gif")]
    public void ExportFormatsKeepUpstreamsRawValues(RecorderExportFormat format, string raw)
    {
        Assert.Equal(raw, format.Raw());
        Assert.Equal(format, RecorderExportFormats.Parse(raw));
    }

    [Fact]
    public void TheSettingsValueMp4ReadsAsVideoAndUnknownTextIsNull()
    {
        Assert.Equal(RecorderExportFormat.Video, RecorderExportFormats.Parse("mp4"));
        Assert.Null(RecorderExportFormats.Parse("avi"));
        Assert.Null(RecorderExportFormats.Parse(null));
    }

    // ---- Countdown ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 3)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(4, 0)]
    [InlineData(-3, 0)]
    [InlineData(99, 0)]
    public void TheCountdownIsOneOfTheAllowedDelays(int raw, int expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedCountdown(raw));

    // ---- Aspect -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("original", RecorderAspect.Original)]
    [InlineData("wide", RecorderAspect.Wide)]
    [InlineData("square", RecorderAspect.Square)]
    [InlineData("vertical", RecorderAspect.Vertical)]
    [InlineData("tall", RecorderAspect.Original)]
    [InlineData(null, RecorderAspect.Original)]
    public void AnAspectReadsBackAndAnUnknownOneIsOriginal(string? raw, RecorderAspect expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedAspect(raw));

    [Fact]
    public void TheShapesHaveTheirRatios()
    {
        Assert.Null(RecorderAspect.Original.Ratio());
        Assert.Equal(16.0 / 9.0, RecorderAspect.Wide.Ratio());
        Assert.Equal(1.0, RecorderAspect.Square.Ratio());
        Assert.Equal(9.0 / 16.0, RecorderAspect.Vertical.Ratio());
    }

    // ---- Canvas -------------------------------------------------------------------------------------

    [Fact]
    public void WithNoMarginAndNoShapeTheCanvasIsTheRecordingItself() =>
        Assert.Equal(new SizeD(960, 640), RecorderSupport.CanvasSize(new SizeD(960, 640), 0, RecorderAspect.Original));

    [Fact]
    public void AMarginGrowsTheCanvasInsteadOfShrinkingTheRecording()
    {
        var padded = RecorderSupport.CanvasSize(new SizeD(960, 640), 0.1, RecorderAspect.Original);
        Assert.Equal(new SizeD(1200, 800), padded);
    }

    [Fact]
    public void AShapePresetGivesTheCanvasThatShapeInsideTheSource()
    {
        var wide = RecorderSupport.CanvasSize(new SizeD(640, 640), 0, RecorderAspect.Wide, cropsToAspect: true);
        Assert.Equal(new SizeD(640, 360), wide);
        Assert.True(Math.Abs(wide.Width / wide.Height - 16.0 / 9.0) < 0.02);
    }

    [Fact]
    public void AShapeWithABackgroundGrowsAroundTheSourceInsteadOfCropping()
    {
        var framed = RecorderSupport.CanvasSize(new SizeD(640, 640), 0, RecorderAspect.Wide);
        Assert.Equal(new SizeD(1136, 640), framed);
    }

    [Fact]
    public void ASquareShapeGrowsTheShortSide() =>
        Assert.Equal(new SizeD(960, 960), RecorderSupport.CanvasSize(new SizeD(960, 640), 0, RecorderAspect.Square));

    [Fact]
    public void AVerticalCropKeepsTheFullHeight() =>
        Assert.Equal(new SizeD(606, 1080), RecorderSupport.CanvasSize(new SizeD(1920, 1080), 0, RecorderAspect.Vertical, cropsToAspect: true));

    [Fact]
    public void NoBackgroundCanAskForAPictureBiggerThanTheCeiling()
    {
        var huge = RecorderSupport.CanvasSize(new SizeD(6000, 4000), 0.3, RecorderAspect.Original);
        Assert.Equal(new SizeD(3840, 2560), huge);
        Assert.True(Math.Max(huge.Width, huge.Height) <= RecorderSupport.MaximumCanvasEdge);
    }

    [Fact]
    public void AnAbsurdMarginIsCappedAtThirtyFivePercent() =>
        // 1 - 2 * 0.35 is 0.30000000000000004 in binary, so 960 / 0.3 lands just under 3200 and even-rounds to 3198 (upstream's arithmetic too).
        Assert.Equal(new SizeD(3198, 2132), RecorderSupport.CanvasSize(new SizeD(960, 640), 0.9, RecorderAspect.Original));

    [Fact]
    public void ANegativeMarginIsNoMargin() =>
        Assert.Equal(new SizeD(960, 640), RecorderSupport.CanvasSize(new SizeD(960, 640), -1, RecorderAspect.Original));

    [Fact]
    public void ASourceWithNoSizeGivesTheMinimumEvenCanvas() =>
        Assert.Equal(new SizeD(32, 32), RecorderSupport.CanvasSize(SizeD.Zero, 0.2, RecorderAspect.Wide));

    [Fact]
    public void TheRecordingKeepsItsOwnProportionsInsideTheCanvas()
    {
        var card = RecorderSupport.CardRect(new SizeD(1200, 800), new SizeD(960, 640), 0.1);
        Assert.True(Math.Abs(card.Width / card.Height - 960.0 / 640.0) < 0.01);
        Assert.Equal(new RectD(120, 80, 960, 640), card);
    }

    [Fact]
    public void TheRecordingIsCentredAndNeverHangsOffTheCanvas()
    {
        var card = RecorderSupport.CardRect(new SizeD(1200, 800), new SizeD(960, 640), 0.1);
        Assert.True(Math.Abs(card.MidX - 600) < 1 && Math.Abs(card.Y + card.Height / 2 - 400) < 1);
        Assert.True(card.X >= 0 && card.Right <= 1200 && card.Y >= 0 && card.Bottom <= 800);
    }

    [Fact]
    public void ACentredCropCoversTheShapeAndClipsEqualExcessFromBothSides()
    {
        var crop = RecorderSupport.CardRect(new SizeD(640, 640), new SizeD(960, 640), 0, fillsCanvas: true);
        Assert.Equal(new RectD(-160, 0, 960, 640), crop);
    }

    [Fact]
    public void ACardWithNoSourceFillsTheCanvas() =>
        Assert.Equal(new RectD(0, 0, 500, 300), RecorderSupport.CardRect(new SizeD(500, 300), SizeD.Zero, 0.1));

    [Theory]
    [InlineData(1, 400, 200, 18)]
    [InlineData(0.5, 400, 200, 9)]
    [InlineData(0, 400, 200, 0)]
    [InlineData(2, 400, 200, 18)]
    [InlineData(-1, 400, 200, 0)]
    [InlineData(1, 100, 400, 9)]
    public void TheCornerIsAShareOfTheCardsShortSide(double factor, double w, double h, double expected) =>
        Assert.Equal(expected, RecorderSupport.CardCorner(factor, new SizeD(w, h)));

    [Theory]
    [InlineData(99, 3.0)]
    [InlineData(0, 1.2)]
    [InlineData(2.2, 2.2)]
    [InlineData(double.NaN, 1.8)]
    [InlineData(double.PositiveInfinity, 1.8)]
    public void ABrokenZoomAmountFallsBackInsteadOfMagnifyingToNothing(double raw, double expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedZoomAmount(raw));

    [Theory]
    [InlineData(9, 2)]
    [InlineData(0.1, 0.5)]
    [InlineData(1.3, 1.3)]
    [InlineData(double.NaN, 1)]
    public void ThePointerSizeStaysInsideItsRange(double raw, double expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedPointerSize(raw));

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(3, 1)]
    [InlineData(0.6, 0.6)]
    [InlineData(double.NaN, 1)]
    public void AudioGainStaysInsideTheEditorsSafeRange(double raw, double expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedAudioGain(raw));

    [Theory]
    [InlineData(1080, 1, 1, 30)]
    [InlineData(1080, 2, 1.5, 91)]
    [InlineData(500, 0.5, 1, 12)]
    [InlineData(500, 1, 0.5, 24)]
    [InlineData(500, 9, 1, 48)]
    [InlineData(2160, 1, 2, 121)]
    public void ThePointerIsDrawnAtASizeTiedToThePicturesHeight(double height, double user, double system, double expected) =>
        Assert.Equal(expected, RecorderSupport.PointerPixelSize(new SizeD(1920, height), user, system));

    [Fact]
    public void AStagePointMapsThroughTheLetterboxIntoThePicturesSpace()
    {
        var point = RecorderSupport.UnitPoint(new PointD(300, 250), new SizeD(500, 500), new SizeD(1000, 500));
        Assert.NotNull(point);
        Assert.Equal(0.6, point!.Value.X, 9);
        Assert.Equal(0.5, point.Value.Y, 9);
    }

    [Fact]
    public void APointInTheLetterboxBandComesBackOutsideThePicture()
    {
        var point = RecorderSupport.UnitPoint(new PointD(10, 10), new SizeD(500, 500), new SizeD(1000, 500));
        Assert.True(point!.Value.Y < 0);
    }

    [Fact]
    public void AStageWithNoSizeMapsNothing()
    {
        Assert.Null(RecorderSupport.UnitPoint(new PointD(0, 0), SizeD.Zero, SizeD.Zero));
        Assert.Null(RecorderSupport.UnitPoint(new PointD(0, 0), new SizeD(100, 100), SizeD.Zero));
    }

    [Theory]
    [InlineData(300, 24, 3, 8)]
    [InlineData(600, 90, 3, 30)]
    [InlineData(900, 900, 3, 48)]
    [InlineData(600, 90, 1, 12)]
    [InlineData(600, 90, 4, 45)]
    [InlineData(600, 90, 5, 66)]
    [InlineData(300, 24, 1, 3)]
    public void TheMosaicIsCoarserThanOneLineOfTextAndScalesWithStrength(double w, double h, int strength, double expected) =>
        Assert.Equal(expected, RecorderSupport.BlurBlockSize(new SizeD(w, h), strength));

    [Fact]
    public void TheDefaultBlurStrengthMatchesLevelThree()
    {
        Assert.Equal(8, RecorderSupport.BlurBlockSize(new SizeD(300, 24)));
        Assert.Equal(30, RecorderSupport.BlurBlockSize(new SizeD(600, 90)));
        Assert.Equal(48, RecorderSupport.BlurBlockSize(new SizeD(900, 900)));
    }

    [Fact]
    public void ABlurBlockIsNeverSmallerThanTwoPixels() =>
        Assert.True(RecorderSupport.BlurBlockSize(new SizeD(300, 24), 1) >= 2);

    [Fact]
    public void AnAreaWithNoSizeGetsTheMinimumBlock() =>
        Assert.Equal(8, RecorderSupport.BlurBlockSize(SizeD.Zero));

    // ---- Video orientation ---------------------------------------------------------------------------

    [Theory]
    [InlineData(90, 1080, 1920, 90)]
    [InlineData(270, 1080, 1920, 270)]
    [InlineData(-90, 1080, 1920, 270)]
    [InlineData(180, 1920, 1080, 180)]
    [InlineData(0, 1920, 1080, 0)]
    [InlineData(360, 1920, 1080, 0)]
    [InlineData(450, 1080, 1920, 90)]
    public void AnImportedRotatedVideoUsesItsDisplayedDimensions(double degrees, double w, double h, int rotation)
    {
        var geometry = RecorderSupport.VideoGeometry(new SizeD(1920, 1080), degrees);
        Assert.Equal(new SizeD(w, h), geometry.Size);
        Assert.Equal(rotation, geometry.RotationDegrees);
    }

    [Fact]
    public void AnOddVideoIsEvenedAfterRotating() =>
        Assert.Equal(new SizeD(1080, 1920), RecorderSupport.VideoGeometry(new SizeD(1921, 1081), 90).Size);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, 100)]
    [InlineData(double.NaN, 100)]
    public void MissingVideoDimensionsStayInvalidInsteadOfBecomingAnArtificialFrame(double w, double h) =>
        Assert.Equal(SizeD.Zero, RecorderSupport.VideoGeometry(new SizeD(w, h), 0).Size);

    // ---- Trim and filmstrip ----------------------------------------------------------------------------

    [Fact]
    public void AnEndOfZeroMeansTheWholeRecording()
    {
        var whole = RecorderSupport.SanitizedTrim(0, 0, 12);
        Assert.Equal(0, whole.Start);
        Assert.Equal(12, whole.End);
    }

    [Fact]
    public void ATrimInsideTheRecordingIsKept()
    {
        var inside = RecorderSupport.SanitizedTrim(2, 9, 12);
        Assert.Equal(2, inside.Start);
        Assert.Equal(9, inside.End);
        Assert.Equal(7, inside.Duration);
    }

    [Fact]
    public void DraggingBothHandlesTogetherStillLeavesAPlayableClip() =>
        Assert.True(RecorderSupport.SanitizedTrim(8, 8, 12).Duration >= RecorderSupport.MinimumTrimSeconds - 1e-9);

    [Fact]
    public void ATrimPastTheEndIsBroughtBackInside()
    {
        var past = RecorderSupport.SanitizedTrim(20, 30, 12);
        Assert.True(past.End <= 12 && past.Start >= 0 && past.Duration > 0);
    }

    [Fact]
    public void ARecordingWithNoDurationProducesNoClip()
    {
        Assert.Equal(0, RecorderSupport.SanitizedTrim(0, 5, 0).Duration);
        Assert.Equal(0, RecorderSupport.SanitizedTrim(0, 5, double.NaN).Duration);
    }

    [Fact]
    public void ANonFiniteHandleFallsBackToTheEdge()
    {
        var trim = RecorderSupport.SanitizedTrim(double.NaN, double.PositiveInfinity, 10);
        Assert.Equal(new RecorderTrim(0, 10), trim);
    }

    [Fact]
    public void ARecordingShorterThanTheMinimumClipIsKeptWhole()
    {
        var trim = RecorderSupport.SanitizedTrim(0, 0, 0.1);
        Assert.Equal(0, trim.Start);
        Assert.Equal(0.1, trim.End);
    }

    [Fact]
    public void FilmstripFramesAreSampledAtTheMiddleOfEachSlot() =>
        Assert.Equal([1.25, 3.75, 6.25, 8.75], RecorderSupport.FilmstripTimes(10, 4));

    [Theory]
    [InlineData(0, 4)]
    [InlineData(10, 0)]
    [InlineData(-1, 4)]
    public void AnEmptyRecordingAsksForNoThumbnails(double duration, int count) =>
        Assert.Empty(RecorderSupport.FilmstripTimes(duration, count));

    // ---- GIF ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(10, 12, 120)]
    [InlineData(120, 12, 1440)]
    [InlineData(0.01, 12, 1)]
    [InlineData(60, 8, 480)]
    public void AGifHoldsOneFramePerTickOfItsOwnRate(double duration, int fps, int expected) =>
        Assert.Equal(expected, RecorderSupport.GifFrameCount(duration, fps));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(double.MaxValue)]
    public void InvalidAndUnrepresentableGifDurationsCannotOverflowTheFrameCount(double duration) =>
        Assert.Equal(0, RecorderSupport.GifFrameCount(duration, 12));

    [Fact]
    public void AGifWithNoFrameRateHasNoFrames() =>
        Assert.Equal(0, RecorderSupport.GifFrameCount(10, 0));

    [Fact]
    public void AGifIsScaledDownToItsLongEdgeAndStaysOnEvenPixels()
    {
        var size = RecorderSupport.GifOutputSize(new SizeD(2940, 1912), RecorderGifSize.Medium);
        Assert.Equal(new SizeD(600, 390), size);
        Assert.Equal(0, size.Width % 2);
    }

    [Theory]
    [InlineData(RecorderGifSize.Small, 420)]
    [InlineData(RecorderGifSize.Medium, 600)]
    [InlineData(RecorderGifSize.Large, 800)]
    public void TheLegacyGifSizesAreByLongEdge(RecorderGifSize size, double edge) =>
        Assert.Equal(edge, size.LongEdge());

    [Fact]
    public void ARecordingSmallerThanTheGifSizeIsNeverBlownUp() =>
        Assert.Equal(new SizeD(200, 120), RecorderSupport.GifOutputSize(new SizeD(200, 120), RecorderGifSize.Large));

    [Fact]
    public void ASourceWithNoSizeGetsASquareOfTheLongEdge() =>
        Assert.Equal(new SizeD(420, 420), RecorderSupport.GifOutputSize(SizeD.Zero, RecorderGifSize.Small));

    [Theory]
    [InlineData(99, 12)]
    [InlineData(0, 12)]
    [InlineData(-3, 12)]
    [InlineData(1, 1)]
    [InlineData(50, 50)]
    [InlineData(51, 12)]
    [InlineData(24, 24)]
    public void GifFrameRatesEnforceBothRangeBoundaries(int raw, int expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedGifFrameRate(raw));

    [Theory]
    [InlineData("small", RecorderGifSize.Small)]
    [InlineData("medium", RecorderGifSize.Medium)]
    [InlineData("large", RecorderGifSize.Large)]
    [InlineData("nonsense", RecorderGifSize.Medium)]
    [InlineData(null, RecorderGifSize.Medium)]
    public void AnUnknownGifSizeFallsBackToTheMiddleChoice(string? raw, RecorderGifSize expected) =>
        Assert.Equal(expected, RecorderSupport.SanitizedGifSize(raw));

    [Fact]
    public void TheGifFrameRatePresetsAreEightTwelveAndFifteen() =>
        Assert.Equal([8, 12, 15], RecorderSupport.GifFrameRates);

    [Theory]
    [InlineData(1920, 1080, 50, 960, 540)]
    [InlineData(1920, 1080, 100, 1920, 1080)]
    [InlineData(1920, 1080, 1, 56, 32)]
    [InlineData(1920, 1080, 500, 1920, 1080)]
    [InlineData(1920, 1080, 0, 56, 32)]
    public void AGifScaleRaisesBothAxesWhenTooSmallForTheEncoder(double w, double h, int percent, double ew, double eh) =>
        Assert.Equal(new SizeD(ew, eh), RecorderSupport.GifOutputSize(new SizeD(w, h), percent));

    // ---- Disk -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(10_000_000_000, true)]
    [InlineData(2_000_000_000, true)]
    [InlineData(1_999_999_999, false)]
    [InlineData(100_000_000, false)]
    [InlineData(0, false)]
    public void ARecordingRefusesToStartWhenTheDiskIsNearlyFull(long free, bool canStart) =>
        Assert.Equal(canStart, RecorderSupport.CanStart(free));

    [Theory]
    [InlineData(100_000_000, true)]
    [InlineData(499_999_999, true)]
    [InlineData(500_000_000, false)]
    [InlineData(10_000_000_000, false)]
    public void ARunningRecordingStopsBeforeItFillsTheDisk(long free, bool stops) =>
        Assert.Equal(stops, RecorderSupport.ShouldStopForDisk(free));

    [Fact]
    public void StoppingIsAllowedToGetCloserToFullThanStarting() =>
        Assert.True(RecorderSupport.MinimumFreeBytesToContinue < RecorderSupport.MinimumFreeBytesToStart);

    [Theory]
    [InlineData(1920, 1080, 60, 1_399_680)]
    [InlineData(1920, 1080, 30, 699_840)]
    [InlineData(64, 64, 30, 100_000)]
    public void ASecondOfMasterIsEstimatedFromTheTopPresetsBitRate(double w, double h, int fps, long expected) =>
        Assert.Equal(expected, RecorderSupport.EstimatedBytesPerSecond(new SizeD(w, h), fps));

    // ---- Names and folders ---------------------------------------------------------------------------------

    private static readonly DateTime Moment = new(2026, 7, 24, 15, 4, 9);

    [Fact]
    public void ARecordingIsNamedByItsLocalDateAndColonFreeTime() =>
        Assert.Equal("Recording 2026-07-24 at 15.04.09.mp4", RecorderNaming.FileName("Recording", Moment, "mp4"));

    [Fact]
    public void ABlankPrefixFallsBackToTheDefault() =>
        Assert.Equal("Recording 2026-07-24 at 15.04.09.gif", RecorderNaming.FileName("  ", Moment, "gif"));

    [Fact]
    public void ALocalisedPrefixIsUsedAsGiven() =>
        Assert.Equal("Gravação 2026-07-24 at 15.04.09.mp4", RecorderNaming.FileName("Gravação", Moment, "mp4"));

    [Theory]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    public void NamingIgnoresTheCurrentCulture(string culture)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            Assert.Equal("Recording 2026-07-24 at 15.04.09.mp4", RecorderNaming.FileName(null, Moment, "mp4"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void ACollidingNameGetsTheFirstFreeNumber()
    {
        var taken = new HashSet<string> { "a.mp4", "a 2.mp4", "a 3.mp4" };
        Assert.Equal("a 4.mp4", RecorderNaming.UniqueFileName("a.mp4", taken.Contains));
        Assert.Equal("b.mp4", RecorderNaming.UniqueFileName("b.mp4", taken.Contains));
    }

    [Fact]
    public void TheNumberWalkGivesUpAfterNineThousandNineHundredNinetyNine()
    {
        Assert.Equal("a.mp4", RecorderNaming.UniqueFileName("a.mp4", _ => true));
        var all = Enumerable.Range(2, 9997).Select(i => $"a {i}.mp4").Append("a.mp4").ToHashSet();
        Assert.Equal("a 9999.mp4", RecorderNaming.UniqueFileName("a.mp4", all.Contains));
    }

    [Fact]
    public void TheConfiguredFolderIsUsedWhileItStillExists() =>
        Assert.Equal(@"D:\Clips", RecorderNaming.ResolveFolder(@"D:\Clips", path => path == @"D:\Clips", @"C:\Desktop", @"C:\Home"));

    [Fact]
    public void AMissingConfiguredFolderFallsBackToTheDesktop() =>
        Assert.Equal(@"C:\Desktop", RecorderNaming.ResolveFolder(@"D:\Gone", _ => false, @"C:\Desktop", @"C:\Home"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptySettingMeansTheDesktop(string? stored) =>
        Assert.Equal(@"C:\Desktop", RecorderNaming.ResolveFolder(stored, _ => true, @"C:\Desktop", @"C:\Home"));

    [Fact]
    public void WithNoDesktopEitherTheHomeFolderIsUsed() =>
        Assert.Equal(@"C:\Home", RecorderNaming.ResolveFolder(null, _ => true, "", @"C:\Home"));

    [Fact]
    public void ATildeFolderExpandsAgainstTheHomeFolder() =>
        Assert.Equal(Path.Combine(@"C:\Home", "Clips"), RecorderNaming.ResolveFolder(@"~\Clips", _ => true, @"C:\Desktop", @"C:\Home"));

    [Fact]
    public void TheWholeDestinationIsAFolderPlusAUniqueDatedName()
    {
        var taken = new HashSet<string> { Path.Combine(@"D:\Clips", "Recording 2026-07-24 at 15.04.09.mp4") };
        var (folder, name) = RecorderNaming.ResolveDestination(
            @"D:\Clips", null, Moment, "mp4", @"C:\Desktop", @"C:\Home", _ => true, taken.Contains);
        Assert.Equal(@"D:\Clips", folder);
        Assert.Equal("Recording 2026-07-24 at 15.04.09 2.mp4", name);
    }

    [Fact]
    public void ADestinationInTheFallbackFolderChecksCollisionsThereToo()
    {
        var taken = new HashSet<string> { Path.Combine(@"C:\Desktop", "Recording 2026-07-24 at 15.04.09.mp4") };
        var (folder, name) = RecorderNaming.ResolveDestination(
            @"D:\Gone", "Recording", Moment, "mp4", @"C:\Desktop", @"C:\Home", _ => false, taken.Contains);
        Assert.Equal(@"C:\Desktop", folder);
        Assert.EndsWith(" 2.mp4", name);
    }

    [Fact]
    public void AnExportIsStagedBesideItsDestinationUnderItsOwnExtension()
    {
        var one = RecorderNaming.StagingPath(@"C:\Out\clip.mp4", Guid.NewGuid());
        var two = RecorderNaming.StagingPath(@"C:\Out\clip.mp4", Guid.NewGuid());
        Assert.Equal(@"C:\Out", Path.GetDirectoryName(one));
        Assert.StartsWith(".", Path.GetFileName(one));
        Assert.Equal(".mp4", Path.GetExtension(one));
        Assert.NotEqual(one, two);
    }

    [Fact]
    public void AStagedFileWithoutAnExtensionHasNone()
    {
        var id = Guid.Parse("3348DB22-C2FB-43BC-8BB7-000000000001");
        Assert.Equal(@"C:\Out\.notchly-partial-3348DB22-C2FB-43BC-8BB7-000000000001", RecorderNaming.StagingPath(@"C:\Out\clip", id));
    }

    // ---- Sample timing ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(44_100, 1)]
    [InlineData(44_100, 480)]
    [InlineData(44_100, 1024)]
    [InlineData(48_000, 1)]
    [InlineData(48_000, 480)]
    [InlineData(48_000, 1024)]
    public void RetimingKeepsAudioDurationsAndTheLastSamplesCadence(int rate, int count)
    {
        var original = new[] { new RecorderSampleTime(100, null, 1.0 / rate) };
        var target = 1.5;
        var system = RecorderSampleTiming.Retimed(original, target)!;
        var viaOtherEpoch = RecorderSampleTiming.Retimed(RecorderSampleTiming.Retimed(original, 200)!, target)!;
        foreach (var shifted in new[] { system, viaOtherEpoch })
        {
            Assert.Equal(original[0].Duration, shifted[0].Duration);
            Assert.Equal(target, shifted[0].Presentation!.Value, 9);
            Assert.Equal(target + (count - 1) / (double)rate, RecorderSampleTiming.AudioFrameTime(shifted[0].Presentation!.Value, count - 1, rate), 9);
        }
        Assert.Equal(100, original[0].Presentation);
    }

    [Fact]
    public void RetimingPreservesEachEntryIncludingAnUnknownVideoDuration()
    {
        var entries = new[]
        {
            new RecorderSampleTime(10, 9, 1.0 / 30),
            new RecorderSampleTime(10.5, null, null),
        };
        var shifted = RecorderSampleTiming.Retimed(entries, 0)!;
        Assert.Equal(1.0 / 30, shifted[0].Duration);
        Assert.Null(shifted[1].Duration);
        Assert.Equal(0, shifted[0].Presentation);
        Assert.Equal(0.5, shifted[1].Presentation);
        Assert.Equal(-1, shifted[0].Decode);
        Assert.Null(shifted[1].Decode);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnInvalidDestinationTimestampIsRejected(double time) =>
        Assert.Null(RecorderSampleTiming.Retimed([new RecorderSampleTime(1)], time));

    [Fact]
    public void ABufferWithNoValidFirstTimestampCannotBeRetimed()
    {
        Assert.Null(RecorderSampleTiming.Retimed([], 0));
        Assert.Null(RecorderSampleTiming.Retimed([new RecorderSampleTime(null)], 0));
        Assert.Null(RecorderSampleTiming.Retimed([new RecorderSampleTime(double.NaN)], 0));
    }

    [Fact]
    public void AnInvalidLaterTimestampIsCarriedThroughUnchanged()
    {
        var shifted = RecorderSampleTiming.Retimed([new RecorderSampleTime(5), new RecorderSampleTime(null, 7)], 0)!;
        Assert.Null(shifted[1].Presentation);
        Assert.Equal(2, shifted[1].Decode);
    }

    [Fact]
    public void ClockConversionChangesTheEpochWithoutStretchingAudio()
    {
        // Upstream's fixture: a clock whose 500 s is the host clock's 100 s.
        var mapping = new RecorderClockMapping(500, 100);
        var microphone = new[] { new RecorderSampleTime(500, null, 0.01) };
        var converted = RecorderSampleTiming.Converted(microphone, mapping)!;
        Assert.Equal(100, converted[0].Presentation);
        Assert.Equal(0.01, converted[0].Duration);
    }

    [Fact]
    public void AClockMappingIsLinearInBothDirections()
    {
        var mapping = new RecorderClockMapping(500, 100);
        Assert.Equal(100, mapping.Convert(500));
        Assert.Equal(101.5, mapping.Convert(501.5));
        Assert.Equal(98, mapping.Convert(498));
    }

    [Fact]
    public void AMappingWithARateScalesTheOffset() =>
        Assert.Equal(12, new RecorderClockMapping(0, 10, 2).Convert(1));

    [Fact]
    public void ConvertingABufferWithoutAValidTimestampFails() =>
        Assert.Null(RecorderSampleTiming.Converted([new RecorderSampleTime(null)], new RecorderClockMapping(0, 0)));

    // ---- Regions ----------------------------------------------------------------------------------------

    [Fact]
    public void ARegionKnowsItsPixelSize()
    {
        var region = new RecorderRegion(1, null, new RectD(0, 0, 640, 480), default, 1.5);
        Assert.Equal(new SizeD(640, 480), region.PixelSize);
        Assert.Null(region.WindowId);
    }
}
