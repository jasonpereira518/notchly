// SPDX-License-Identifier: GPL-3.0-or-later
// Ports of the pointer track block of upstream RecorderFeatureTests (round trip, truncation, foreign files, pointer visibility) and
// the typing-track round trip, against the Windows binary layouts ("NRPT" version 1 and "NRTT" version 1).
using System.Buffers.Binary;
using Notchly.Core.Recorder;

namespace Notchly.Core.Tests;

public class RecorderTracksTests
{
    private static RecorderPointerTrack Track(int samples, int clicks = 0) => new()
    {
        Samples = Enumerable.Range(0, samples).Select(i => new PointerSample(i, 0.5, 0.5)).ToList(),
        Clicks = Enumerable.Range(0, clicks).Select(i => new PointerClick(i + 0.5, i % 2 == 0)).ToList(),
        SystemScale = 1.5,
        DisplayScale = 2,
    };

    // ---- Pointer track: round trip -----------------------------------------------------------------

    [Fact]
    public void APointerTrackSurvivesBeingWrittenAndReadBack()
    {
        var back = RecorderPointerTrack.Decoded(new RecorderPointerTrack
        {
            Samples = [new PointerSample(0.5, 0.25, 0.75)],
            Clicks = [new PointerClick(1.5, true)],
            SystemScale = 2,
        }.Encoded());
        Assert.Single(back.Samples);
        Assert.Single(back.Clicks);
        Assert.Equal(2, back.SystemScale);
    }

    [Fact]
    public void ThePositionsAndThePressesComeBackAsTheyWentIn()
    {
        var back = RecorderPointerTrack.Decoded(new RecorderPointerTrack
        {
            Samples = [new PointerSample(0.5, 0.25, 0.75)],
            Clicks = [new PointerClick(1.5, true)],
        }.Encoded());
        Assert.True(Math.Abs(back.Samples[0].X - 0.25) < 1e-6);
        Assert.Equal(0.75, back.Samples[0].Y, 6);
        Assert.Equal(0.5, back.Samples[0].Time, 6);
        Assert.True(back.Clicks[0].IsDown);
        Assert.Equal(1.5, back.Clicks[0].Time);
    }

    [Fact]
    public void AReleaseComesBackAsARelease() =>
        Assert.False(RecorderPointerTrack.Decoded(new RecorderPointerTrack { Clicks = [new PointerClick(2, false)] }.Encoded()).Clicks[0].IsDown);

    [Fact]
    public void WhetherTheSystemWasShowingAPointerSurvivesTheRoundTrip()
    {
        var back = RecorderPointerTrack.Decoded(new RecorderPointerTrack
        {
            Samples = [new PointerSample(0, 0, 0, 0, true), new PointerSample(1, 0, 0, 0, false)],
        }.Encoded());
        Assert.Equal(2, back.Samples.Count);
        Assert.True(back.Samples[0].IsVisible);
        Assert.False(back.Samples[1].IsVisible);
    }

    [Theory]
    [InlineData(PointerShape.Arrow)]
    [InlineData(PointerShape.IBeam)]
    [InlineData(PointerShape.Hand)]
    [InlineData(PointerShape.Cross)]
    public void EachPointerShapeRoundTrips(PointerShape shape)
    {
        var back = RecorderPointerTrack.Decoded(new RecorderPointerTrack { Samples = [new PointerSample(0, 0.1, 0.2, (int)shape)] }.Encoded());
        Assert.Equal(shape, RecorderPointerTrack.ShapeAt(back.Samples[0]));
    }

    [Fact]
    public void AShapeIndexOutsideTheEnumReadsAsTheArrow() =>
        Assert.Equal(PointerShape.Arrow, RecorderPointerTrack.ShapeAt(new PointerSample(0, 0, 0, 200)));

    [Fact]
    public void BothScalesRoundTripAsDoubles()
    {
        var back = RecorderPointerTrack.Decoded(new RecorderPointerTrack { SystemScale = 1.2345678901234, DisplayScale = 1.75 }.Encoded());
        Assert.Equal(1.2345678901234, back.SystemScale);
        Assert.Equal(1.75, back.DisplayScale);
    }

    [Fact]
    public void ATrackWithNoSamplesIsEmptyAndStillCarriesItsScales()
    {
        var back = RecorderPointerTrack.Decoded(new RecorderPointerTrack { SystemScale = 3 }.Encoded());
        Assert.True(back.IsEmpty);
        Assert.Equal(3, back.SystemScale);
    }

    [Fact]
    public void ATrackEqualsItsDecodedCopy()
    {
        var track = new RecorderPointerTrack
        {
            Samples = [new PointerSample(0.5, 0.25, 0.75, 1, false), new PointerSample(1, 0.5, 0.5)],
            Clicks = [new PointerClick(1.5, true), new PointerClick(2, false)],
            SystemScale = 2,
            DisplayScale = 1.25,
        };
        Assert.Equal(track, RecorderPointerTrack.Decoded(track.Encoded()));
    }

    [Fact]
    public void ATrackDiffersWhenASampleDoes()
    {
        var a = Track(3);
        var b = a with { Samples = [.. a.Samples.Take(2), new PointerSample(9, 0.5, 0.5)] };
        Assert.NotEqual(a, b);
    }

    // ---- Pointer track: layout ------------------------------------------------------------------

    [Fact]
    public void TheFileStartsWithItsMagicVersionAndCounts()
    {
        var bytes = Track(3, 2).Encoded();
        Assert.Equal("NRPT"u8.ToArray(), bytes[..4]);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)));
        Assert.Equal(1.5, BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(16)));
        Assert.Equal(2.0, BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(24)));
    }

    [Theory]
    [InlineData(0, 0, 32)]
    [InlineData(1, 0, 48)]
    [InlineData(0, 1, 40)]
    [InlineData(50, 10, 32 + 800 + 80)]
    public void ASampleTakesSixteenBytesAndAClickEight(int samples, int clicks, int size) =>
        Assert.Equal(size, Track(samples, clicks).Encoded().Length);

    [Fact]
    public void ASampleIsLittleEndianFloatsThenShapeAndVisibility()
    {
        var bytes = new RecorderPointerTrack { Samples = [new PointerSample(2, 0.5, 0.25, 2, true)] }.Encoded();
        Assert.Equal(2f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(32)));
        Assert.Equal(0.5f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(36)));
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(40)));
        Assert.Equal(2, bytes[44]);
        Assert.Equal(1, bytes[45]);
    }

    // ---- Pointer track: truncation and foreign files ------------------------------------------------

    [Fact]
    public void ATrackCutShortByACrashStillGivesBackEverythingItDidWrite()
    {
        var truncated = Track(50).Encoded().AsSpan(0, 120).ToArray();
        var back = RecorderPointerTrack.Decoded(truncated);
        Assert.False(back.IsEmpty);
        Assert.Equal(5, back.Samples.Count);
        Assert.Equal(4, back.Samples[4].Time);
    }

    [Fact]
    public void APartialRecordAtTheTailIsDropped()
    {
        var bytes = Track(3).Encoded();
        Assert.Equal(2, RecorderPointerTrack.Decoded(bytes.AsSpan(0, bytes.Length - 1).ToArray()).Samples.Count);
    }

    [Fact]
    public void ATruncatedClickSectionKeepsEarlierSamplesAndWholeClicks()
    {
        var track = Track(3, 4);
        var bytes = track.Encoded();
        var back = RecorderPointerTrack.Decoded(bytes.AsSpan(0, bytes.Length - 12).ToArray());
        Assert.Equal(3, back.Samples.Count);
        Assert.Equal(2, back.Clicks.Count);
        Assert.Equal(track.Clicks.Take(2), back.Clicks);
    }

    [Fact]
    public void AHeaderOverstatingTheCountsKeepsOnlyWholeRecords()
    {
        var bytes = Track(3, 2).Encoded();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 1_000_000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 1_000_000);
        var back = RecorderPointerTrack.Decoded(bytes);
        // The overstated sample count swallows the clicks' bytes as a fourth sample; nothing beyond the file is invented.
        Assert.Equal((bytes.Length - 32) / 16, back.Samples.Count);
        Assert.Empty(back.Clicks);
    }

    [Fact]
    public void AHeaderUnderstatingTheSamplesReadsOnlyWhatItDeclares()
    {
        var bytes = Track(5).Encoded();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 2);
        Assert.Equal(2, RecorderPointerTrack.Decoded(bytes).Samples.Count);
    }

    [Fact]
    public void AnUnrelatedFileIsNotMistakenForAPointerTrack()
    {
        Assert.True(RecorderPointerTrack.Decoded("nonsense"u8.ToArray()).IsEmpty);
        Assert.True(RecorderPointerTrack.Decoded(new byte[200]).IsEmpty);
    }

    [Fact]
    public void ARecordingWithNoTrackAtAllReadsAsNoTrack() =>
        Assert.True(RecorderPointerTrack.Decoded((byte[]?)null).IsEmpty);

    [Fact]
    public void AnEmptyFileIsNoTrack() =>
        Assert.True(RecorderPointerTrack.Decoded([]).IsEmpty);

    [Fact]
    public void AHeaderShorterThanItsFixedSizeIsNoTrack() =>
        Assert.True(RecorderPointerTrack.Decoded(Track(2).Encoded().AsSpan(0, 31).ToArray()).IsEmpty);

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(65535)]
    public void AnotherVersionIsRejected(ushort version)
    {
        var bytes = Track(2).Encoded();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), version);
        Assert.True(RecorderPointerTrack.Decoded(bytes).IsEmpty);
    }

    [Theory]
    [InlineData("VRPT")]
    [InlineData("nrpt")]
    [InlineData("NRPX")]
    [InlineData("NRTT")]
    public void AnotherMagicIsRejected(string magic)
    {
        var bytes = Track(2).Encoded();
        System.Text.Encoding.ASCII.GetBytes(magic).CopyTo(bytes, 0);
        Assert.True(RecorderPointerTrack.Decoded(bytes).IsEmpty);
    }

    [Fact]
    public void ASampleWithANonFiniteNumberIsSkippedAndTheRestKept()
    {
        var bytes = Track(3).Encoded();
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(32 + 16 + 4), float.NaN);
        var back = RecorderPointerTrack.Decoded(bytes);
        Assert.Equal([0.0, 2.0], back.Samples.Select(s => s.Time));
    }

    [Fact]
    public void AClickWithANonFiniteTimeIsSkipped()
    {
        var bytes = Track(0, 3).Encoded();
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(32 + 8), float.PositiveInfinity);
        Assert.Equal([0.5, 2.5], RecorderPointerTrack.Decoded(bytes).Clicks.Select(c => c.Time));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-2.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnUnusableScaleInTheHeaderFallsBackToOne(double scale)
    {
        var bytes = Track(1).Encoded();
        BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(16), scale);
        BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(24), scale);
        var back = RecorderPointerTrack.Decoded(bytes);
        Assert.Equal(1, back.SystemScale);
        Assert.Equal(1, back.DisplayScale);
    }

    [Fact]
    public void ADefaultTrackIsEmptyAtNormalScales()
    {
        var track = new RecorderPointerTrack();
        Assert.True(track.IsEmpty);
        Assert.Equal(1, track.SystemScale);
        Assert.Equal(1, track.DisplayScale);
    }

    [Fact]
    public void ALongRecordingStaysCompact()
    {
        // Ten minutes at 125 Hz.
        var size = Track(75_000).Encoded().Length;
        Assert.True(size < 1_300_000);
    }

    [Fact]
    public void ATimeBeyondFloatPrecisionStillLandsWithinAMillisecond()
    {
        var back = RecorderPointerTrack.Decoded(new RecorderPointerTrack { Samples = [new PointerSample(3600.123, 0.1, 0.1)] }.Encoded());
        Assert.True(Math.Abs(back.Samples[0].Time - 3600.123) < 0.001);
    }

    // ---- Typing track -------------------------------------------------------------------------------

    [Fact]
    public void TypingTimingRoundTripsWithoutStoringWhichKeysWerePressed()
    {
        var track = new RecorderTypingTrack { Times = [1, 1.2] };
        Assert.Equal(track, RecorderTypingTrack.Decoded(track.Encoded()));
    }

    [Fact]
    public void TypingTimesKeepFullDoublePrecision()
    {
        var track = new RecorderTypingTrack { Times = [1.0 / 3, 3600.123456789] };
        Assert.Equal(track.Times, RecorderTypingTrack.Decoded(track.Encoded()).Times);
    }

    [Fact]
    public void ATypingTrackHasAHeaderAndEightBytesPerKey()
    {
        var bytes = new RecorderTypingTrack { Times = [1, 2, 3] }.Encoded();
        Assert.Equal(12 + 24, bytes.Length);
        Assert.Equal("NRTT"u8.ToArray(), bytes[..4]);
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
    }

    [Fact]
    public void AnEmptyTypingTrackRoundTripsAsEmpty()
    {
        var back = RecorderTypingTrack.Decoded(new RecorderTypingTrack().Encoded());
        Assert.True(back.IsEmpty);
        Assert.Equal(12, new RecorderTypingTrack().Encoded().Length);
    }

    [Fact]
    public void ATypingTrackCutShortKeepsEveryWholeTime()
    {
        var bytes = new RecorderTypingTrack { Times = [1, 2, 3, 4] }.Encoded();
        Assert.Equal([1.0, 2.0, 3.0], RecorderTypingTrack.Decoded(bytes.AsSpan(0, bytes.Length - 5).ToArray()).Times);
    }

    [Fact]
    public void ATypingHeaderOverstatingItsCountKeepsOnlyWholeTimes()
    {
        var bytes = new RecorderTypingTrack { Times = [1, 2] }.Encoded();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), uint.MaxValue);
        Assert.Equal([1.0, 2.0], RecorderTypingTrack.Decoded(bytes).Times);
    }

    [Theory]
    [InlineData("NRPT")]
    [InlineData("junk")]
    public void ATypingTrackWithAnotherMagicIsEmpty(string magic)
    {
        var bytes = new RecorderTypingTrack { Times = [1] }.Encoded();
        System.Text.Encoding.ASCII.GetBytes(magic).CopyTo(bytes, 0);
        Assert.True(RecorderTypingTrack.Decoded(bytes).IsEmpty);
    }

    [Fact]
    public void ATypingTrackOfAnotherVersionIsEmpty()
    {
        var bytes = new RecorderTypingTrack { Times = [1] }.Encoded();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 2);
        Assert.True(RecorderTypingTrack.Decoded(bytes).IsEmpty);
    }

    [Fact]
    public void NoTypingFileOrAShortOneIsAnEmptyTrack()
    {
        Assert.True(RecorderTypingTrack.Decoded((byte[]?)null).IsEmpty);
        Assert.True(RecorderTypingTrack.Decoded([]).IsEmpty);
        Assert.True(RecorderTypingTrack.Decoded(new byte[11]).IsEmpty);
    }

    [Fact]
    public void ANonFiniteTypingTimeIsSkipped()
    {
        var bytes = new RecorderTypingTrack { Times = [1, 2, 3] }.Encoded();
        BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(12 + 8), double.NaN);
        Assert.Equal([1.0, 3.0], RecorderTypingTrack.Decoded(bytes).Times);
    }

    [Fact]
    public void ATypingTrackFromAPointerFileIsNotMistaken() =>
        Assert.True(RecorderTypingTrack.Decoded(Track(3).Encoded()).IsEmpty);
}
