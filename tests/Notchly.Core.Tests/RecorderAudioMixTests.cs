// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for the recorder's export audio mix (Windows-specific design, no upstream counterpart; upstream mixes through AVFoundation and
// RecorderExportSpeedTests.swift's gain, mute, cut and speed cases are what these mirror): kept ranges with 5 ms crossfades at each cut,
// speed by linear interpolation, per-source gain and mute, and a soft limiter at 0 dBFS.
using Notchly.Core.Recorder;
using Xunit;

namespace Notchly.Core.Tests;

public class RecorderAudioMixTests
{
    private const int Rate = 48000;
    private const float Step = 4e-6f;

    /// <summary>A stereo ramp: frame i is (i+1)*Step on the left and its negative on the right, so a sample names its frame.</summary>
    private static float[] Ramp(int frames, float scale = Step)
    {
        var data = new float[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            data[i * 2] = (i + 1) * scale;
            data[i * 2 + 1] = -(i + 1) * scale;
        }
        return data;
    }

    private static double RampAt(long frame) => (frame + 1) * (double)Step;

    private static float[] Render(float[] source, (double, double)[] ranges, double speed = 1, double gain = 1)
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(source, gain) }, ranges, speed);
        return AudioMixer.RenderAll(plan);
    }

    private static void AssertEqualWithin(IReadOnlyList<float> expected, IReadOnlyList<float> actual, double tolerance)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++) Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance, $"sample {i}: {expected[i]} vs {actual[i]}");
    }

    // MARK: Plan

    [Fact]
    public void ThePlanCountsEditedAndOutputFrames()
    {
        var plan = new AudioMixPlan(Array.Empty<AudioMixInput>(), new[] { (1.0, 2.0), (4.0, 7.0) }, 2);
        Assert.Equal(4 * Rate, plan.EditedFrames);
        Assert.Equal(2 * Rate, plan.OutputFrames);
        Assert.Equal(2.0, plan.OutputDuration);
        Assert.Equal(1, plan.SeamCount);
        Assert.Equal(Rate, plan.SampleRate);
    }

    [Fact]
    public void RangesAreSortedAndOverlappingOnesMerged()
    {
        var plan = new AudioMixPlan(Array.Empty<AudioMixInput>(), new[] { (3.0, 4.0), (0.0, 1.0), (0.5, 1.5), (1.5, 2.0) }, 1);
        Assert.Equal(1, plan.SeamCount);
        Assert.Equal(3 * Rate, plan.EditedFrames);
    }

    [Fact]
    public void BackwardsEmptyAndNonFiniteRangesAreDropped()
    {
        var plan = new AudioMixPlan(Array.Empty<AudioMixInput>(),
            new[] { (2.0, 1.0), (3.0, 3.0), (double.NaN, 4.0), (0.0, double.PositiveInfinity), (-5.0, -4.0), (0.0, 0.5) }, 1);
        Assert.Equal(Rate / 2, plan.EditedFrames);
        Assert.Equal(0, plan.SeamCount);
    }

    [Theory]
    [InlineData(0.01, 0.25)]
    [InlineData(100.0, 4.0)]
    [InlineData(1.37, 1.37)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(0.0, 1.0)]
    [InlineData(-2.0, 1.0)]
    public void TheSpeedIsKeptWithinQuarterToFour(double speed, double expected)
    {
        Assert.Equal(expected, new AudioMixPlan(Array.Empty<AudioMixInput>(), new[] { (0.0, 1.0) }, speed).Speed);
    }

    [Theory]
    [InlineData(1.0, 48000)]
    [InlineData(2.0, 24000)]
    [InlineData(0.5, 96000)]
    [InlineData(4.0, 12000)]
    [InlineData(0.25, 192000)]
    [InlineData(1.25, 38400)]
    [InlineData(1.37, 35036)]
    public void TheOutputIsTheEditedLengthOverTheSpeed(double speed, long frames)
    {
        Assert.Equal(frames, new AudioMixPlan(Array.Empty<AudioMixInput>(), new[] { (0.0, 1.0) }, speed).OutputFrames);
    }

    [Fact]
    public void ARateBelowEightKilohertzIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioMixPlan(Array.Empty<AudioMixInput>(), new[] { (0.0, 1.0) }, 1, 100));
        Assert.Throws<ArgumentNullException>(() => new AudioMixPlan(null!, new[] { (0.0, 1.0) }));
        Assert.Throws<ArgumentNullException>(() => new AudioMixPlan(Array.Empty<AudioMixInput>(), null!));
    }

    [Fact]
    public void ARateOtherThanFortyEightKilohertzScalesTheRanges()
    {
        var plan = new AudioMixPlan(Array.Empty<AudioMixInput>(), new[] { (0.0, 1.0) }, 1, 44100);
        Assert.Equal(44100, plan.EditedFrames);
    }

    // MARK: Plain copying

    [Fact]
    public void WithNoRangesTheMixIsEmpty()
    {
        Assert.Empty(Render(Ramp(100), Array.Empty<(double, double)>()));
    }

    [Fact]
    public void AWholeRangeAtNormalSpeedIsACopy()
    {
        var source = Ramp(Rate);
        Assert.Equal(source, Render(source, new[] { (0.0, 1.0) }));
    }

    [Fact]
    public void ATrimTakesJustThatSlice()
    {
        var source = Ramp(Rate);
        var mix = Render(source, new[] { (0.25, 0.75) });
        Assert.Equal(source.Skip(12000 * 2).Take(24000 * 2), mix);
    }

    [Fact]
    public void AnInputShorterThanTheTimelineFallsSilent()
    {
        var mix = Render(Ramp(1000), new[] { (0.0, 0.1) });
        Assert.Equal(4800 * 2, mix.Length);
        Assert.Equal(Ramp(1000), mix.Take(2000));
        Assert.All(mix.Skip(2000), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void NoInputsGiveSilenceOfTheRightLength()
    {
        var plan = new AudioMixPlan(Array.Empty<AudioMixInput>(), new[] { (0.0, 0.5) });
        var mix = AudioMixer.RenderAll(plan);
        Assert.Equal(Rate, mix.Length);
        Assert.All(mix, v => Assert.Equal(0f, v));
    }

    // MARK: Cuts and crossfades

    [Fact]
    public void ACutRemovesItsAudioAndKeepsTheTotalLength()
    {
        var source = Ramp(Rate * 2);
        var mix = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) });
        Assert.Equal(Rate * 2, mix.Length);
    }

    [Fact]
    public void BeforeTheSeamTheMixIsTheSourceExactly()
    {
        var source = Ramp(Rate * 2);
        var mix = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) });
        Assert.Equal(source.Take(24000 * 2), mix.Take(24000 * 2));
    }

    [Fact]
    public void FiveMillisecondsAfterTheSeamTheMixIsTheSecondRangeExactly()
    {
        var source = Ramp(Rate * 2);
        var mix = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) });
        // 240 frames of crossfade, then the second range as it is.
        Assert.Equal(source.Skip((48000 + 240) * 2).Take((24000 - 240) * 2), mix.Skip((24000 + 240) * 2));
    }

    [Fact]
    public void TheSeamBlendsTheEndOfTheFirstRangeIntoTheStartOfTheSecondLinearly()
    {
        var source = Ramp(Rate * 2);
        var mix = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) });
        for (var t = 0; t < 240; t++)
        {
            // The first range carries on past its end (frames 24000+t of the source) while the second fades in (frames 48000+t).
            var w = t / 240.0;
            var expected = RampAt(24000 + t) * (1 - w) + RampAt(48000 + t) * w;
            Assert.Equal(expected, mix[(24000 + t) * 2], 5);
            Assert.Equal(-expected, mix[(24000 + t) * 2 + 1], 5);
        }
    }

    [Fact]
    public void TheCrossfadeIsFiveMilliseconds()
    {
        Assert.Equal(0.005, AudioMixPlan.CrossfadeSeconds);
        var source = Ramp(Rate * 2);
        var mix = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) });
        // Frame 24000 is all of the first range's carry-on, frame 24000 + 240 is all of the second range.
        Assert.Equal(RampAt(24000), mix[24000 * 2], 6);
        Assert.Equal(RampAt(48000 + 240), mix[(24000 + 240) * 2], 6);
    }

    [Fact]
    public void TheSeamIsContinuousForASteadyTone()
    {
        // A sine whose phase is continuous in the source: the cut makes a jump, the crossfade must keep every step small.
        var tone = new float[Rate * 2 * 2];
        for (var i = 0; i < Rate * 2; i++) tone[i * 2] = tone[i * 2 + 1] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * i / Rate);
        var mix = Render(tone, new[] { (0.0, 0.5), (1.0, 1.5) });
        var biggestStep = 0.0;
        for (var i = 1; i < mix.Length / 2; i++) biggestStep = Math.Max(biggestStep, Math.Abs(mix[i * 2] - mix[(i - 1) * 2]));
        // A 440 Hz sine of amplitude 0.5 changes by at most 0.5 * 2π * 440 / 48000 per frame.
        Assert.True(biggestStep < 0.5 * 2 * Math.PI * 440 / Rate * 1.5 + 0.01, $"{biggestStep}");
    }

    [Fact]
    public void AHardCutWithoutACrossfadeWouldClickWhichIsWhatTheCrossfadeIsFor()
    {
        // Cut between a loud and a silent part: the mix ramps over 240 frames instead of dropping at once.
        var source = new float[Rate * 2];
        for (var i = 0; i < Rate; i++) source[i * 2] = source[i * 2 + 1] = 0.8f;
        var mix = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) });
        Assert.Equal(0.8f, mix[24000 * 2]);
        Assert.InRange(mix[(24000 + 120) * 2], 0.39f, 0.41f);
        Assert.Equal(0f, mix[(24000 + 240) * 2]);
    }

    [Fact]
    public void AdjacentRangesHaveNoSeamAndNoCrossfade()
    {
        var source = Ramp(Rate);
        Assert.Equal(source, Render(source, new[] { (0.0, 0.5), (0.5, 1.0) }));
    }

    [Fact]
    public void RangesInAnyOrderPlayInTimeOrder()
    {
        var source = Ramp(Rate * 2);
        var a = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) });
        var b = Render(source, new[] { (1.0, 1.5), (0.0, 0.5) });
        Assert.Equal(a, b);
    }

    [Fact]
    public void ARangeShorterThanTheCrossfadeIsFadedAcrossItsWholeLength()
    {
        var source = Ramp(Rate);
        var mix = Render(source, new[] { (0.0, 0.1), (0.5, 0.5 + 100.0 / Rate) });
        Assert.Equal(4800 * 2 + 100 * 2, mix.Length);
        Assert.All(mix, v => Assert.False(float.IsNaN(v)));
    }

    [Fact]
    public void ACutShorterThanTheCrossfadeStillBlendsAndStaysFinite()
    {
        var source = Ramp(Rate);
        var mix = Render(source, new[] { (0.0, 0.1), (0.1 + 50.0 / Rate, 0.2) });
        Assert.Equal((4800 + 4750) * 2, mix.Length);
        Assert.All(mix, v => Assert.InRange(v, -1f, 1f));
    }

    [Fact]
    public void SeveralSeamsEachGetTheirOwnCrossfade()
    {
        var source = Ramp(Rate * 3);
        var mix = Render(source, new[] { (0.0, 0.25), (0.75, 1.0), (1.5, 1.75), (2.5, 2.75) });
        Assert.Equal(Rate * 1, mix.Length / 2);
        // Each range after the first starts on its own carry-on from the range before.
        for (var seam = 1; seam <= 3; seam++)
        {
            var starts = new[] { 0.0, 0.75, 1.5, 2.5 };
            var ends = new[] { 0.25, 1.0, 1.75, 2.75 };
            var at = seam * 12000;
            var t = 100;
            var w = t / 240.0;
            var expected = RampAt((long)(ends[seam - 1] * Rate) + t) * (1 - w) + RampAt((long)(starts[seam] * Rate) + t) * w;
            Assert.Equal(expected, mix[(at + t) * 2], 5);
        }
    }

    [Fact]
    public void ARangeBeforeZeroStartsAtTheBeginning()
    {
        var source = Ramp(1000);
        Assert.Equal(source.Take(1000), Render(source, new[] { (-1.0, 500.0 / Rate) }));
    }

    // MARK: Speed

    [Fact]
    public void DoubleSpeedTakesEverySecondFrame()
    {
        var source = Ramp(Rate);
        var mix = Render(source, new[] { (0.0, 1.0) }, 2);
        Assert.Equal(Rate / 2, mix.Length / 2);
        for (var i = 0; i < mix.Length / 2; i += 997) Assert.Equal(source[i * 4], mix[i * 2], 7);
    }

    [Fact]
    public void HalfSpeedInterpolatesBetweenFrames()
    {
        var source = Ramp(10000);
        var mix = Render(source, new[] { (0.0, 10000.0 / Rate) }, 0.5);
        Assert.Equal(20000, mix.Length / 2);
        // The ramp is a line, so linear interpolation lands exactly on it: output frame i is source position i / 2.
        for (var i = 0; i < 19990; i += 111) Assert.Equal((i / 2.0 + 1) * Step, mix[i * 2], 6);
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(0.75)]
    [InlineData(1.25)]
    [InlineData(1.37)]
    [InlineData(1.5)]
    [InlineData(3.0)]
    [InlineData(4.0)]
    public void AnySpeedFollowsALinearRampExactly(double speed)
    {
        var source = Ramp(Rate / 2);
        var mix = Render(source, new[] { (0.0, 0.5) }, speed);
        for (var i = 0; i < mix.Length / 2; i += 331)
        {
            var position = i * speed;
            Assert.Equal((position + 1) * Step, mix[i * 2], 6);
            Assert.Equal(-(position + 1) * Step, mix[i * 2 + 1], 6);
        }
    }

    [Fact]
    public void SpeedIsAppliedAfterTheCutsNotBefore()
    {
        var source = Ramp(Rate * 2);
        var mix = Render(source, new[] { (0.0, 0.5), (1.0, 1.5) }, 2);
        Assert.Equal(Rate / 2, mix.Length / 2);
        // Output frame 12000 is edited frame 24000: the seam's first frame.
        Assert.Equal(RampAt(24000), mix[12000 * 2], 6);
        // Past the crossfade (output 12120) the second range plays at double speed.
        Assert.Equal(RampAt(48000 + 240), mix[(12000 + 120) * 2], 6);
    }

    [Fact]
    public void ANormalSpeedMixDoesNotInterpolateAtAll()
    {
        var odd = new float[] { 0.1234567f, -0.7654321f, 0.5f, 0.25f };
        Assert.Equal(odd, Render(odd, new[] { (0.0, 2.0 / Rate) }));
    }

    // MARK: Gain and mute

    [Fact]
    public void GainScalesASource()
    {
        var source = Ramp(1000);
        var mix = Render(source, new[] { (0.0, 1000.0 / Rate) }, gain: 0.5);
        AssertEqualWithin(source.Select(v => v * 0.5f).ToArray(), mix, 1e-9);
    }

    [Fact]
    public void SourcesAreSummed()
    {
        var a = Ramp(1000);
        var b = Ramp(1000, 2 * Step);
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(a), AudioMixInput.FromSamples(b, 0.5) }, new[] { (0.0, 1000.0 / Rate) });
        AssertEqualWithin(a.Zip(b, (x, y) => x + y * 0.5f).ToArray(), AudioMixer.RenderAll(plan), 1e-9);
    }

    [Fact]
    public void AMutedSourceIsLeftOut()
    {
        var a = Ramp(1000);
        var b = Ramp(1000, 2 * Step);
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(a), AudioMixInput.FromSamples(b, 1, isMuted: true) }, new[] { (0.0, 1000.0 / Rate) });
        Assert.Equal(a, AudioMixer.RenderAll(plan));
    }

    [Fact]
    public void MutingEverythingGivesSilenceOfTheSameLength()
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(Ramp(1000), 1, true) }, new[] { (0.0, 1000.0 / Rate) });
        var mix = AudioMixer.RenderAll(plan);
        Assert.Equal(2000, mix.Length);
        Assert.All(mix, v => Assert.Equal(0f, v));
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.5, 0.5)]
    [InlineData(1.0, 1.0)]
    [InlineData(1.5, 1.0)]
    [InlineData(-0.5, 0.0)]
    [InlineData(double.NaN, 0.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    public void TheEffectiveGainIsKeptWithinZeroAndOne(double gain, double expected)
    {
        Assert.Equal(expected, new AudioMixInput(new AudioMemorySource(new float[2]), gain).EffectiveGain);
    }

    [Fact]
    public void AMutedInputHasNoGainWhateverItsSetting()
    {
        Assert.Equal(0, new AudioMixInput(new AudioMemorySource(new float[2]), 1, true).EffectiveGain);
    }

    // MARK: Limiter

    [Theory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    [InlineData(-0.5f)]
    [InlineData(0.95f)]
    [InlineData(-0.95f)]
    [InlineData(1e-8f)]
    public void QuietSamplesPassThroughUntouched(float x)
    {
        Assert.Equal(x, AudioMixer.SoftLimit(x));
    }

    [Theory]
    [InlineData(0.96f)]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    [InlineData(10f)]
    [InlineData(1e9f)]
    [InlineData(float.PositiveInfinity)]
    public void LoudSamplesStayWithinFullScale(float x)
    {
        Assert.InRange(AudioMixer.SoftLimit(x), 0.95f, 1f);
        Assert.InRange(AudioMixer.SoftLimit(-x), -1f, -0.95f);
        Assert.Equal(-AudioMixer.SoftLimit(x), AudioMixer.SoftLimit(-x));
    }

    [Fact]
    public void TheLimiterIsMonotoneAndContinuousAtTheKnee()
    {
        var last = float.MinValue;
        for (var x = -3f; x <= 3f; x += 0.001f)
        {
            var y = AudioMixer.SoftLimit(x);
            Assert.True(y >= last, $"{x}");
            last = y;
        }
        Assert.True(Math.Abs(AudioMixer.SoftLimit(0.9501f) - 0.9501f) < 1e-4);
    }

    [Fact]
    public void TheLimiterTurnsNotANumberIntoSilence()
    {
        Assert.Equal(0f, AudioMixer.SoftLimit(float.NaN));
    }

    [Fact]
    public void FourFullScaleSourcesSumWithoutExceedingFullScale()
    {
        var loud = Enumerable.Repeat(1f, 4000).ToArray();
        var inputs = Enumerable.Range(0, 4).Select(_ => AudioMixInput.FromSamples(loud)).ToArray();
        var mix = AudioMixer.RenderAll(new AudioMixPlan(inputs, new[] { (0.0, 2000.0 / Rate) }));
        Assert.All(mix, v => Assert.InRange(v, 0.99f, 1f));
    }

    [Fact]
    public void ALoudMixIsLimitedAfterSummingNotBeforeSoNoSourceClipsEarly()
    {
        var half = Enumerable.Repeat(0.6f, 200).ToArray();
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(half), AudioMixInput.FromSamples(half) }, new[] { (0.0, 100.0 / Rate) });
        var mix = AudioMixer.RenderAll(plan);
        // 0.6 + 0.6 = 1.2, bent to just under full scale rather than clipped flat.
        Assert.All(mix, v => Assert.InRange(v, 0.95f, 1f));
        Assert.True(mix[0] > 0.95f && mix[0] < 1f);
    }

    // MARK: Streaming

    [Fact]
    public void ReadingInOddBlocksGivesTheSameSamplesAsReadingAllAtOnce()
    {
        var source = Ramp(Rate);
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(source, 0.8) }, new[] { (0.0, 0.3), (0.5, 0.9) }, 1.37);
        var all = AudioMixer.RenderAll(plan);
        var mixer = new AudioMixer(plan);
        var collected = new List<float>();
        var buffer = new float[2 * 777];
        int frames;
        while ((frames = mixer.Read(buffer)) > 0) collected.AddRange(buffer.Take(frames * 2));
        Assert.Equal(all.Length, collected.Count);
        Assert.Equal(all, collected);
    }

    [Fact]
    public void RenderHandsEverythingToTheSinkInBlocks()
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(Ramp(10000)) }, new[] { (0.0, 10000.0 / Rate) });
        var blocks = new List<int>();
        var all = new List<float>();
        new AudioMixer(plan).Render(block => { blocks.Add(block.Length / 2); all.AddRange(block.ToArray()); }, 3000);
        Assert.Equal(new[] { 3000, 3000, 3000, 1000 }, blocks);
        Assert.Equal(AudioMixer.RenderAll(plan), all);
    }

    [Fact]
    public void ReadReturnsLessAtTheEndAndZeroAfter()
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(Ramp(100)) }, new[] { (0.0, 100.0 / Rate) });
        var mixer = new AudioMixer(plan);
        var buffer = new float[300];
        Assert.Equal(100, mixer.Read(buffer));
        Assert.Equal(100, mixer.Position);
        Assert.Equal(0, mixer.Read(buffer));
    }

    [Fact]
    public void ResetStartsAgain()
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(Ramp(100)) }, new[] { (0.0, 100.0 / Rate) });
        var mixer = new AudioMixer(plan);
        var first = new float[200];
        mixer.Read(first);
        mixer.Reset();
        var again = new float[200];
        Assert.Equal(100, mixer.Read(again));
        Assert.Equal(first, again);
    }

    [Fact]
    public void ASeekedMixerContinuesFromThatFrame()
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(Ramp(10000)) }, new[] { (0.0, 10000.0 / Rate) });
        var all = AudioMixer.RenderAll(plan);
        var mixer = new AudioMixer(plan);
        mixer.Seek(4000);
        var piece = new float[200];
        mixer.Read(piece);
        Assert.Equal(all.Skip(8000).Take(200), piece);
        mixer.Seek(-5);
        Assert.Equal(0, mixer.Position);
        mixer.Seek(1_000_000);
        Assert.Equal(plan.OutputFrames, mixer.Position);
    }

    [Fact]
    public void RenderingDoesNotAllocateOnceTheMixerIsBuilt()
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(Ramp(Rate * 2)), AudioMixInput.FromSamples(Ramp(Rate * 2), 0.5) },
            new[] { (0.0, 0.5), (1.0, 1.9) }, 1.37);
        var mixer = new AudioMixer(plan);
        var buffer = new float[2 * 1000];
        mixer.Read(buffer);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++) mixer.Read(buffer);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 512);
    }

    [Fact]
    public void AnHourOfAudioMixesFromAProceduralSourceWithoutLoadingIt()
    {
        var source = new RampSource(48000L * 3600);
        var plan = new AudioMixPlan(new[] { new AudioMixInput(source, 1) }, new[] { (0.0, 3600.0) });
        Assert.Equal(48000L * 3600, plan.OutputFrames);
        var mixer = new AudioMixer(plan);
        mixer.Seek(48000L * 3600 - 10);
        var tail = new float[40];
        Assert.Equal(10, mixer.Read(tail));
        Assert.Equal(source.ValueAt(48000L * 3600 - 10), tail[0]);
    }

    private sealed class RampSource : IAudioFrameSource
    {
        public RampSource(long frames) => FrameCount = frames;
        public long FrameCount { get; }
        public float ValueAt(long frame) => (frame % 1000) * 1e-4f;
        public int ReadFrames(long startFrame, Span<float> stereo)
        {
            var n = (int)Math.Clamp(FrameCount - startFrame, 0, stereo.Length / 2);
            for (var i = 0; i < n; i++) stereo[i * 2] = stereo[i * 2 + 1] = ValueAt(startFrame + i);
            stereo[(n * 2)..].Clear();
            return n;
        }
    }

    [Fact]
    public void AWavFileMixesTheSameAsTheSamplesItHolds()
    {
        var samples = Ramp(5000);
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, WavFormat.Recorder, samples.Length * 4L);
        WavFile.WriteSamples(stream, samples);
        using var wav = new AudioWavSource(stream);
        var ranges = new[] { (0.0, 0.03), (0.05, 0.1) };
        var fromWav = AudioMixer.RenderAll(new AudioMixPlan(new[] { new AudioMixInput(wav, 0.7) }, ranges, 1.5));
        var fromMemory = AudioMixer.RenderAll(new AudioMixPlan(new[] { AudioMixInput.FromSamples(samples, 0.7) }, ranges, 1.5));
        Assert.Equal(fromMemory, fromWav);
    }

    [Fact]
    public void ASixteenBitWavMixesToWithinOneStepOfTheOriginal()
    {
        var samples = Ramp(5000);
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, new WavFormat(WavSampleFormat.Pcm16, 2, Rate), samples.Length * 2L);
        var shorts = new short[samples.Length];
        AudioPcm16.FromFloat(samples, shorts);
        WavFile.WriteSamples(stream, shorts);
        using var wav = new AudioWavSource(stream);
        var mix = AudioMixer.RenderAll(new AudioMixPlan(new[] { new AudioMixInput(wav) }, new[] { (0.0, 5000.0 / Rate) }));
        AssertEqualWithin(samples, mix, 1.0 / 32768);
    }

    [Fact]
    public void ARateOfFortyFourOneMixesOnItsOwnFrames()
    {
        var plan = new AudioMixPlan(new[] { AudioMixInput.FromSamples(Ramp(44100)) }, new[] { (0.5, 1.0) }, 1, 44100);
        var mix = AudioMixer.RenderAll(plan);
        Assert.Equal(22050 * 2, mix.Length);
        Assert.Equal(RampAt(22050), mix[0], 6);
    }
}
