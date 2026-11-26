// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for placing captured audio chunks on the recording timeline (Windows-specific design, no upstream counterpart; upstream shifts
// AVAssetWriter presentation timestamps over pauses instead): gaps become silence, jitter under 5 ms is absorbed, pauses drop audio, and an
// hour of a drifting device clock stays within the tolerance.
using Notchly.Core.Recorder;
using Xunit;

namespace Notchly.Core.Tests;

public class RecorderAudioAlignTests
{
    private const int Rate = 48000;

    /// <summary>Collects what the aligner writes, and lets a test place chunks by recording time.</summary>
    private sealed class Rig
    {
        public readonly List<float> Samples = new();
        public readonly List<int> BlockFrames = new();
        public readonly AudioChunkAligner Aligner;
        public double HostOffset;

        public Rig(Func<double, double?>? map = null, double hostOffset = 0, int channels = 2, double tolerance = AudioChunkAligner.DefaultToleranceSeconds)
        {
            HostOffset = hostOffset;
            Aligner = new AudioChunkAligner(map ?? (host => host - hostOffset), block =>
            {
                Samples.AddRange(block.ToArray());
                BlockFrames.Add(block.Length / channels);
            }, Rate, channels, tolerance);
        }

        /// <summary>A chunk of <paramref name="frames"/> frames captured at recording time <paramref name="seconds"/>; every sample is <paramref name="value"/>.</summary>
        public void Chunk(double seconds, int frames, float value = 0.5f, int channels = 2)
        {
            Aligner.Add(seconds + HostOffset, Enumerable.Repeat(value, frames * channels).ToArray());
        }

        public int Frames => Samples.Count / 2;
    }

    // MARK: Contiguous audio

    [Fact]
    public void ChunksThatFollowEachOtherAreWrittenBackToBack()
    {
        var rig = new Rig();
        for (var i = 0; i < 10; i++) rig.Chunk(i * 480.0 / Rate, 480);
        Assert.Equal(4800, rig.Frames);
        Assert.Equal(4800, rig.Aligner.FramesWritten);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
        Assert.Equal(0, rig.Aligner.DroppedFrames);
        Assert.All(rig.Samples, v => Assert.Equal(0.5f, v));
    }

    [Fact]
    public void TheSamplesComeOutInTheOrderTheyWentIn()
    {
        var rig = new Rig();
        for (var i = 0; i < 5; i++) rig.Chunk(i * 100.0 / Rate, 100, i + 1);
        Assert.Equal(Enumerable.Range(1, 5).SelectMany(v => Enumerable.Repeat((float)v, 200)), rig.Samples);
    }

    [Fact]
    public void AHostClockWithAnArbitraryBaseIsMappedByTheDelegate()
    {
        var rig = new Rig(hostOffset: 123456.789);
        for (var i = 0; i < 4; i++) rig.Chunk(i * 480.0 / Rate, 480);
        Assert.Equal(1920, rig.Frames);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
    }

    [Fact]
    public void AMonoStreamCountsFramesNotSamples()
    {
        var rig = new Rig(channels: 1);
        rig.Chunk(0, 480, channels: 1);
        rig.Chunk(480.0 / Rate, 480, channels: 1);
        Assert.Equal(960, rig.Samples.Count);
        Assert.Equal(960, rig.Aligner.FramesWritten);
    }

    [Fact]
    public void AnEmptyChunkIsIgnored()
    {
        var rig = new Rig();
        rig.Aligner.Add(1.0, ReadOnlySpan<float>.Empty);
        Assert.Equal(0, rig.Aligner.FramesWritten);
        Assert.Empty(rig.BlockFrames);
    }

    [Fact]
    public void ASampleThatDoesNotCompleteAFrameIsLeftOut()
    {
        var rig = new Rig();
        rig.Aligner.Add(0, new float[] { 1, 1, 1, 1, 1 });
        Assert.Equal(2, rig.Aligner.FramesWritten);
        Assert.Equal(4, rig.Samples.Count);
    }

    // MARK: Gaps

    [Fact]
    public void AGapBecomesSilenceOfExactlyItsLength()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        rig.Chunk(0.2, 480); // the first ended at 10 ms, so 190 ms are missing
        Assert.Equal((int)(0.19 * Rate), rig.Aligner.SilenceFrames);
        Assert.Equal(0.2 * Rate + 480, rig.Aligner.FramesWritten);
        // The second chunk's samples sit at their own place in time.
        Assert.Equal(0.5f, rig.Samples[(int)(0.2 * Rate) * 2]);
        Assert.Equal(0f, rig.Samples[(int)(0.2 * Rate) * 2 - 1]);
    }

    [Fact]
    public void AFirstChunkAfterTheStartGetsLeadingSilence()
    {
        var rig = new Rig();
        rig.Chunk(0.5, 480);
        Assert.Equal(24000, rig.Aligner.SilenceFrames);
        Assert.Equal(24000 + 480, rig.Frames);
        Assert.All(rig.Samples.Take(48000), v => Assert.Equal(0f, v));
        Assert.Equal(0.5f, rig.Samples[48000]);
    }

    [Fact]
    public void ALongGapIsWrittenInBoundedBlocks()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        rig.Chunk(10, 480);
        Assert.All(rig.BlockFrames, n => Assert.InRange(n, 1, 4800));
        Assert.Equal(10 * Rate + 480, rig.Aligner.FramesWritten);
    }

    [Fact]
    public void AGapJustOverTheToleranceIsFilledInFull()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        // Start 241 frames late: more than 240 (5 ms), so the whole 241 frames are silence, not just the excess.
        rig.Chunk(480.0 / Rate + 241.0 / Rate, 480);
        Assert.Equal(241, rig.Aligner.SilenceFrames);
        Assert.Equal(480 + 241 + 480, rig.Aligner.FramesWritten);
    }

    [Fact]
    public void AGapOfExactlyTheToleranceIsAbsorbed()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        rig.Chunk(480.0 / Rate + 240.0 / Rate, 480);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
        Assert.Equal(960, rig.Aligner.FramesWritten);
    }

    [Theory]
    [InlineData(-0.004)]
    [InlineData(-0.002)]
    [InlineData(0.0)]
    [InlineData(0.002)]
    [InlineData(0.004)]
    public void JitterUnderFiveMillisecondsIsAbsorbed(double jitter)
    {
        var rig = new Rig();
        for (var i = 0; i < 20; i++) rig.Chunk(i * 480.0 / Rate + (i == 7 ? jitter : 0), 480);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
        Assert.Equal(0, rig.Aligner.DroppedFrames);
        Assert.Equal(20 * 480, rig.Aligner.FramesWritten);
    }

    [Fact]
    public void ASixMillisecondGapIsFilled()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        rig.Chunk(0.010 + 0.006, 480);
        Assert.Equal(288, rig.Aligner.SilenceFrames);
    }

    // MARK: Overlaps

    [Fact]
    public void AnOverlapUnderFiveMillisecondsIsAbsorbedWithoutDroppingAnything()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        rig.Chunk(0.010 - 0.003, 480);
        Assert.Equal(0, rig.Aligner.DroppedFrames);
        Assert.Equal(960, rig.Aligner.FramesWritten);
    }

    [Fact]
    public void AnOverlapOverFiveMillisecondsLosesTheRepeatedStart()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        rig.Chunk(0.010 - 0.010, 480, 0.25f); // restarts at 0: all 480 frames repeat what is there...
        Assert.Equal(480, rig.Aligner.FramesWritten);
        Assert.Equal(480, rig.Aligner.DroppedFrames);
    }

    [Fact]
    public void APartialOverlapKeepsOnlyTheNewTail()
    {
        var rig = new Rig();
        rig.Chunk(0, 480, 0.5f);
        rig.Aligner.Add(0.010 - 300.0 / Rate, Enumerable.Repeat(0.25f, 960 * 2).ToArray());
        // 300 frames of the new chunk repeat the old one; 660 are new.
        Assert.Equal(480 + 660, rig.Aligner.FramesWritten);
        Assert.Equal(300, rig.Aligner.DroppedFrames);
        Assert.Equal(0.5f, rig.Samples[479 * 2]);
        Assert.Equal(0.25f, rig.Samples[480 * 2]);
    }

    [Fact]
    public void ADuplicatedChunkIsDropped()
    {
        var rig = new Rig();
        rig.Chunk(0, 480);
        rig.Chunk(0, 480);
        Assert.Equal(480, rig.Aligner.FramesWritten);
        Assert.Equal(480, rig.Aligner.DroppedFrames);
    }

    // MARK: Pauses

    private static Func<double, double?> PauseBetween(double from, double to) =>
        host => host < from ? host : host >= to ? host - (to - from) : null;

    [Fact]
    public void AChunkInsideAPauseIsDropped()
    {
        var rig = new Rig(PauseBetween(1.0, 2.0));
        rig.Aligner.Add(1.2, new float[960]);
        Assert.Equal(0, rig.Aligner.FramesWritten);
        Assert.Equal(480, rig.Aligner.DroppedFrames);
    }

    [Fact]
    public void AudioAfterAPauseContinuesWithoutASilenceTheLengthOfThePause()
    {
        var rig = new Rig(PauseBetween(1.0, 3.0));
        for (var i = 0; i < 100; i++) rig.Aligner.Add(i * 0.01, Enumerable.Repeat(0.5f, 960).ToArray());   // 0...1 s
        for (var i = 0; i < 100; i++) rig.Aligner.Add(1.0 + i * 0.01, Enumerable.Repeat(0.25f, 960).ToArray()); // paused
        for (var i = 0; i < 100; i++) rig.Aligner.Add(3.0 + i * 0.01, Enumerable.Repeat(0.75f, 960).ToArray()); // 3...4 s = recording 1...2 s
        Assert.Equal(2 * Rate, rig.Aligner.FramesWritten);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
        Assert.Equal(100 * 480, rig.Aligner.DroppedFrames);
        Assert.DoesNotContain(0.25f, rig.Samples);
        Assert.Equal(0.75f, rig.Samples[Rate * 2]);
    }

    [Fact]
    public void AChunkThatRunsIntoAPauseKeepsOnlyWhatCameBefore()
    {
        var rig = new Rig(PauseBetween(1.0, 2.0));
        rig.Aligner.Add(1.0 - 100.0 / Rate, Enumerable.Repeat(0.5f, 480 * 2).ToArray());
        // The pause begins 100 frames in: 100 frames are kept at recording time 1 - 100/48000, so 100 frames of leading silence come first.
        Assert.Equal(100, rig.Aligner.FramesWritten - rig.Aligner.SilenceFrames);
        Assert.Equal(380, rig.Aligner.DroppedFrames);
    }

    [Fact]
    public void AChunkThatSpansTheEndOfAPauseKeepsTheTail()
    {
        var rig = new Rig(PauseBetween(1.0, 2.0));
        rig.Aligner.Add(1.0, new float[0]);
        rig.Chunk(0, 48000); // recording 0...1 s
        // A chunk that began 100 frames before the pause ended: the first 100 frames were paused.
        rig.Aligner.Add(2.0 - 100.0 / Rate, Enumerable.Repeat(0.75f, 480 * 2).ToArray());
        Assert.Equal(Rate + 380, rig.Aligner.FramesWritten);
        Assert.Equal(100, rig.Aligner.DroppedFrames);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
    }

    [Fact]
    public void AChunkEntirelyInsideAPauseThatHasEndedLaterStillDrops()
    {
        var rig = new Rig(PauseBetween(1.0, 2.0));
        rig.Chunk(0, 24000);
        rig.Aligner.Add(1.5, new float[96]);
        Assert.Equal(24000, rig.Aligner.FramesWritten);
        Assert.Equal(48, rig.Aligner.DroppedFrames);
    }

    [Fact]
    public void SeveralPausesInARowAllMapOut()
    {
        double? Map(double host) => host switch
        {
            < 1 => host,
            < 2 => null,
            < 3 => host - 1,
            < 4 => null,
            _ => host - 2,
        };
        var rig = new Rig(Map);
        foreach (var start in new[] { 0.0, 0.5, 1.5, 2.0, 2.5, 3.5, 4.0, 4.5 })
            rig.Aligner.Add(start, Enumerable.Repeat((float)start, 24000 * 2).ToArray());
        // Kept: 0, 0.5 | 2.0, 2.5 | 4.0, 4.5 are each half a second: 3 s of audio and no silence.
        Assert.Equal(3 * Rate, rig.Aligner.FramesWritten);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
    }

    // MARK: Padding

    [Fact]
    public void PaddingAppendsSilenceUpToTheRecordingsEnd()
    {
        var rig = new Rig();
        rig.Chunk(0, 24000);
        rig.Aligner.PadTo(1.0);
        Assert.Equal(Rate, rig.Aligner.FramesWritten);
        Assert.Equal(24000, rig.Aligner.SilenceFrames);
        Assert.All(rig.Samples.Skip(48000), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void PaddingNeverCutsAudioShort()
    {
        var rig = new Rig();
        rig.Chunk(0, 24000);
        rig.Aligner.PadTo(0.1);
        Assert.Equal(24000, rig.Aligner.FramesWritten);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-3.0)]
    public void PaddingToANonsenseTimeDoesNothing(double seconds)
    {
        var rig = new Rig();
        rig.Aligner.PadTo(seconds);
        Assert.Equal(0, rig.Aligner.FramesWritten);
    }

    [Fact]
    public void AnAudioSourceThatNeverDeliveredIsAllSilenceOnceMarked()
    {
        var rig = new Rig();
        rig.Aligner.PadTo(2.0);
        Assert.Equal(2 * Rate, rig.Frames);
        Assert.Equal(2.0, rig.Aligner.WrittenSeconds);
    }

    // MARK: Drift

    private static (long Written, long Silence, long Dropped) Hour(double deviceDrift, double jitterSeconds, int seed = 1)
    {
        // A device whose clock runs at (1 + drift) times the host's: its 480 frame chunks arrive every 10 ms / (1 + drift) of host time...
        // from the aligner's side what matters is that the timestamps are the real host times and the chunk length is fixed.
        var random = new Random(seed);
        var rig = new Rig();
        var chunk = 480;
        var frameTime = 1.0 / Rate;
        var elapsedFrames = 0.0;
        var hostTime = 0.0;
        while (hostTime < 3600)
        {
            var stamp = hostTime + (jitterSeconds == 0 ? 0 : (random.NextDouble() * 2 - 1) * jitterSeconds);
            rig.Aligner.Add(Math.Max(0, stamp), new float[chunk * 2]);
            elapsedFrames += chunk;
            // The device delivers `chunk` frames in chunk * frameTime / (1 + drift) of host time.
            hostTime = elapsedFrames * frameTime / (1 + deviceDrift);
        }
        return (rig.Aligner.FramesWritten, rig.Aligner.SilenceFrames, rig.Aligner.DroppedFrames);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.0001)]
    [InlineData(0.0001)]
    [InlineData(-0.001)]
    [InlineData(0.001)]
    public void AnHourWithADriftingDeviceClockStaysWithinTheToleranceOfRealTime(double drift)
    {
        var (written, _, _) = Hour(drift, 0);
        // The recording is 3600 s of host time; the file must be within 5 ms (240 frames) plus one chunk of that.
        Assert.InRange(written, 3600L * Rate - 240 - 480, 3600L * Rate + 240 + 480);
    }

    [Fact]
    public void AnHourWithJitterStaysWithinTheToleranceToo()
    {
        var (written, silence, dropped) = Hour(0, 0.002);
        Assert.InRange(written, 3600L * Rate - 240 - 480, 3600L * Rate + 240 + 480);
        // Jitter inside the tolerance is absorbed and nothing is inserted or lost.
        Assert.Equal(0, silence);
        Assert.Equal(0, dropped);
    }

    [Fact]
    public void ASlowDeviceClockIsCorrectedWithSmallGapsNotOneBigOne()
    {
        var rig = new Rig();
        var largestBlock = 0;
        var hostTime = 0.0;
        for (var i = 0; i < 60 * 100; i++)
        {
            rig.Aligner.Add(hostTime, new float[960]);
            hostTime += 0.010 * 1.0005;
        }
        largestBlock = rig.BlockFrames.Max();
        Assert.Equal(480, largestBlock);
        Assert.True(rig.Aligner.SilenceFrames > 0);
        Assert.InRange(rig.Aligner.FramesWritten, 60L * Rate * 1.0005 - 720, 60L * Rate * 1.0005 + 720);
    }

    [Fact]
    public void AFastDeviceClockSheddsFramesRatherThanFallingBehind()
    {
        var rig = new Rig();
        var hostTime = 0.0;
        for (var i = 0; i < 60 * 100; i++)
        {
            rig.Aligner.Add(hostTime, new float[960]);
            hostTime += 0.010 * 0.9995;
        }
        Assert.True(rig.Aligner.DroppedFrames > 0);
        Assert.InRange(rig.Aligner.FramesWritten, 60L * Rate * 0.9995 - 720, 60L * Rate * 0.9995 + 720);
    }

    // MARK: Tolerance and arguments

    [Fact]
    public void AToleranceOfZeroCorrectsEveryOffset()
    {
        var rig = new Rig(tolerance: 0);
        rig.Chunk(0, 480);
        rig.Chunk(0.010 + 1.0 / Rate, 480);
        Assert.Equal(1, rig.Aligner.SilenceFrames);
    }

    [Fact]
    public void AWiderToleranceAbsorbsMore()
    {
        var rig = new Rig(tolerance: 0.05);
        rig.Chunk(0, 480);
        rig.Chunk(0.010 + 0.04, 480);
        Assert.Equal(0, rig.Aligner.SilenceFrames);
    }

    [Fact]
    public void TheDefaultToleranceIsFiveMilliseconds()
    {
        Assert.Equal(0.005, AudioChunkAligner.DefaultToleranceSeconds);
    }

    [Fact]
    public void BadArgumentsAreRefused()
    {
        Assert.Throws<ArgumentNullException>(() => new AudioChunkAligner(null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() => new AudioChunkAligner(h => h, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioChunkAligner(h => h, _ => { }, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioChunkAligner(h => h, _ => { }, Rate, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioChunkAligner(h => h, _ => { }, Rate, 2, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioChunkAligner(h => h, _ => { }, Rate, 2, double.NaN));
    }

    [Fact]
    public void AnAlignedFileCanBeWrittenStraightToAWav()
    {
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, WavFormat.Recorder);
        var aligner = new AudioChunkAligner(h => h, block => WavFile.WriteSamples(stream, block));
        aligner.Add(0.1, Enumerable.Repeat(0.5f, 960).ToArray());
        aligner.PadTo(0.2);
        WavFile.PatchSizes(stream);
        var info = WavFile.ReadHeader(stream);
        Assert.Equal(9600, info.FrameCount);
        Assert.False(info.WasUnfinished);
    }
}
