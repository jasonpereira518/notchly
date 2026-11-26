// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for the recorder's WAV files, the 16 bit conversion and the waveform bins (Windows-specific design, no upstream counterpart):
// headers that round trip, files a crash left with zero or 0xFFFFFFFF sizes, PatchSizes, and peaks per bin.
using System.Buffers.Binary;
using Notchly.Core.Recorder;
using Xunit;

namespace Notchly.Core.Tests;

public class RecorderWavTests
{
    private static MemoryStream FloatFile(float[] samples, WavFormat? format = null, bool finished = true)
    {
        var f = format ?? WavFormat.Recorder;
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, f, finished ? samples.Length * 4L : 0);
        WavFile.WriteSamples(stream, samples);
        return stream;
    }

    private static uint U32(MemoryStream s, int at) => BinaryPrimitives.ReadUInt32LittleEndian(s.GetBuffer().AsSpan(at));

    // MARK: Header

    [Fact]
    public void TheRecordersFormatIs48kStereoFloat()
    {
        var f = WavFormat.Recorder;
        Assert.Equal((WavSampleFormat.Float32, 2, 48000), (f.SampleFormat, f.Channels, f.SampleRate));
        Assert.Equal(8, f.BlockAlign);
        Assert.Equal(384000, f.BytesPerSecond);
        Assert.Equal(32, f.BitsPerSample);
    }

    [Fact]
    public void APcmHeaderIs44Bytes()
    {
        var stream = new MemoryStream();
        var format = new WavFormat(WavSampleFormat.Pcm16, 2, 44100);
        WavFile.WriteHeader(stream, format, 400);
        Assert.Equal(44, stream.Length);
        Assert.Equal(44, WavFile.HeaderSize(format));
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(stream.GetBuffer(), 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(stream.GetBuffer(), 8, 4));
        Assert.Equal(36u + 400, U32(stream, 4));
        Assert.Equal(400u, U32(stream, 40));
    }

    [Fact]
    public void AFloatHeaderHasAnEighteenByteFmtAndAFactChunk()
    {
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, WavFormat.Recorder, 800);
        Assert.Equal(WavFile.HeaderSize(WavFormat.Recorder), stream.Length);
        Assert.Equal(58, stream.Length);
        Assert.Equal(18u, U32(stream, 16));
        Assert.Equal("fact", System.Text.Encoding.ASCII.GetString(stream.GetBuffer(), 38, 4));
        Assert.Equal(100u, U32(stream, 46));
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(stream.GetBuffer(), 50, 4));
        Assert.Equal(800u, U32(stream, 54));
        Assert.Equal(58u - 8 + 800, U32(stream, 4));
    }

    [Theory]
    [InlineData(WavSampleFormat.Float32, 2, 48000)]
    [InlineData(WavSampleFormat.Float32, 1, 16000)]
    [InlineData(WavSampleFormat.Pcm16, 2, 44100)]
    [InlineData(WavSampleFormat.Pcm16, 1, 8000)]
    [InlineData(WavSampleFormat.Pcm16, 6, 96000)]
    public void AHeaderRoundTripsItsFormat(WavSampleFormat sample, int channels, int rate)
    {
        var format = new WavFormat(sample, channels, rate);
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, format, format.BlockAlign * 10);
        stream.Write(new byte[format.BlockAlign * 10]);
        var info = WavFile.ReadHeader(stream);
        Assert.Equal(format, info.Format);
        Assert.Equal(10, info.FrameCount);
        Assert.Equal(WavFile.HeaderSize(format), info.DataOffset);
        Assert.False(info.WasUnfinished);
        Assert.Equal(10.0 / rate, info.DurationSeconds);
    }

    [Fact]
    public void FloatSamplesRoundTripBitForBit()
    {
        var samples = new[] { 0f, 1f, -1f, 0.5f, -0.25f, 1e-30f, 0.123456789f, -0f };
        var stream = FloatFile(samples);
        var read = WavFile.ReadAllSamples(stream, out var info);
        Assert.Equal(samples.Select(BitConverter.SingleToInt32Bits), read.Select(BitConverter.SingleToInt32Bits));
        Assert.Equal(4, info.FrameCount);
    }

    [Fact]
    public void PcmSamplesAreScaledToFloats()
    {
        var stream = new MemoryStream();
        var format = new WavFormat(WavSampleFormat.Pcm16, 1, 8000);
        var data = new short[] { 0, 16384, -16384, 32767, -32768 };
        WavFile.WriteHeader(stream, format, data.Length * 2);
        WavFile.WriteSamples(stream, data);
        var read = WavFile.ReadAllSamples(stream, out _);
        Assert.Equal(new[] { 0f, 0.5f, -0.5f, 32767 / 32768f, -1f }, read);
    }

    [Fact]
    public void ReadingFromAFrameOffsetStartsThere()
    {
        var stream = FloatFile(Enumerable.Range(0, 20).Select(i => (float)i).ToArray());
        var info = WavFile.ReadHeader(stream);
        var buffer = new float[6];
        Assert.Equal(6, WavFile.ReadSamples(stream, info, 3, buffer));
        Assert.Equal(new float[] { 6, 7, 8, 9, 10, 11 }, buffer);
    }

    [Fact]
    public void ReadingPastTheEndGivesWhatIsThere()
    {
        var stream = FloatFile(new float[] { 1, 2, 3, 4, 5, 6 });
        var info = WavFile.ReadHeader(stream);
        var buffer = new float[10];
        Assert.Equal(2, WavFile.ReadSamples(stream, info, 2, buffer));
        Assert.Equal(0, WavFile.ReadSamples(stream, info, 3, buffer));
        Assert.Equal(0, WavFile.ReadSamples(stream, info, 100, buffer));
        Assert.Throws<ArgumentOutOfRangeException>(() => WavFile.ReadSamples(stream, info, -1, buffer));
    }

    // MARK: Unfinished files

    [Fact]
    public void AFileWithZeroSizesIsReadAsTheWholeRestOfTheFile()
    {
        var samples = Enumerable.Range(0, 480).Select(i => i / 480f).ToArray();
        var stream = FloatFile(samples, finished: false);
        Assert.Equal(0u, U32(stream, 4));
        var info = WavFile.ReadHeader(stream);
        Assert.True(info.WasUnfinished);
        Assert.Equal(240, info.FrameCount);
        Assert.Equal(samples, WavFile.ReadAllSamples(stream, out _));
    }

    [Fact]
    public void AFileWithFfffffffSizesIsReadAsTheWholeRestOfTheFile()
    {
        var stream = FloatFile(new float[] { 0.1f, 0.2f, 0.3f, 0.4f });
        BinaryPrimitives.WriteUInt32LittleEndian(stream.GetBuffer().AsSpan(4), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(stream.GetBuffer().AsSpan(54), 0xFFFFFFFF);
        var info = WavFile.ReadHeader(stream);
        Assert.True(info.WasUnfinished);
        Assert.Equal(2, info.FrameCount);
    }

    [Fact]
    public void ADataSizeLargerThanTheFileIsClampedToTheFile()
    {
        var stream = FloatFile(new float[] { 0.1f, 0.2f, 0.3f, 0.4f });
        BinaryPrimitives.WriteUInt32LittleEndian(stream.GetBuffer().AsSpan(54), 5_000_000);
        var info = WavFile.ReadHeader(stream);
        Assert.True(info.WasUnfinished);
        Assert.Equal(2, info.FrameCount);
    }

    [Fact]
    public void AHalfWrittenLastFrameIsLeftOut()
    {
        var stream = FloatFile(new float[] { 1, 2, 3, 4 }, finished: false);
        stream.Write(new byte[] { 1, 2, 3 });
        var info = WavFile.ReadHeader(stream);
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(16, info.DataLength);
    }

    [Fact]
    public void AFreshHeaderWithNoSamplesIsAnEmptyUnfinishedFile()
    {
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, WavFormat.Recorder);
        var info = WavFile.ReadHeader(stream);
        Assert.Equal(0, info.FrameCount);
        Assert.True(info.WasUnfinished);
    }

    [Fact]
    public void AFinishedEmptyFileIsNotUnfinished()
    {
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, WavFormat.Recorder);
        WavFile.PatchSizes(stream);
        var info = WavFile.ReadHeader(stream);
        Assert.Equal(0, info.FrameCount);
        Assert.False(info.WasUnfinished);
    }

    [Fact]
    public void PatchSizesFillsInTheSizesFromTheStreamLength()
    {
        var stream = FloatFile(new float[] { 1, 2, 3, 4, 5, 6 }, finished: false);
        stream.Position = stream.Length;
        WavFile.PatchSizes(stream);
        Assert.Equal(stream.Length - 8, U32(stream, 4));
        Assert.Equal(24u, U32(stream, 54));
        Assert.Equal(3u, U32(stream, 46));
        var info = WavFile.ReadHeader(stream);
        Assert.False(info.WasUnfinished);
        Assert.Equal(3, info.FrameCount);
    }

    [Fact]
    public void PatchSizesLeavesTheStreamWhereItWas()
    {
        var stream = FloatFile(new float[] { 1, 2, 3, 4 }, finished: false);
        var end = stream.Position;
        WavFile.PatchSizes(stream);
        Assert.Equal(end, stream.Position);
        WavFile.WriteSamples(stream, new float[] { 5, 6 });
        WavFile.PatchSizes(stream);
        Assert.Equal(3, WavFile.ReadHeader(stream).FrameCount);
    }

    [Fact]
    public void PatchSizesDropsAHalfWrittenFrameFromTheSizes()
    {
        var stream = FloatFile(new float[] { 1, 2, 3, 4 }, finished: false);
        stream.Write(new byte[] { 9, 9, 9 });
        WavFile.PatchSizes(stream);
        Assert.Equal(16u, U32(stream, 54));
    }

    [Fact]
    public void PatchSizesWorksOnAPcmFile()
    {
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, new WavFormat(WavSampleFormat.Pcm16, 2, 48000));
        WavFile.WriteSamples(stream, new short[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        WavFile.PatchSizes(stream);
        Assert.Equal(16u, U32(stream, 40));
        Assert.Equal(36u + 16, U32(stream, 4));
        Assert.Equal(4, WavFile.ReadHeader(stream).FrameCount);
    }

    // MARK: Foreign files

    [Fact]
    public void ExtraChunksBetweenFmtAndDataAreSkipped()
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(0u); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16u); w.Write((ushort)1); w.Write((ushort)1); w.Write(8000u); w.Write(16000u); w.Write((ushort)2); w.Write((ushort)16);
        w.Write("LIST"u8); w.Write(5u); w.Write(new byte[] { 1, 2, 3, 4, 5 }); w.Write((byte)0); // odd size, padded
        w.Write("data"u8); w.Write(4u); w.Write((short)100); w.Write((short)-100);
        var info = WavFile.ReadHeader(stream);
        Assert.Equal(2, info.FrameCount);
        Assert.Equal(WavSampleFormat.Pcm16, info.Format.SampleFormat);
        Assert.Equal(new[] { 100 / 32768f, -100 / 32768f }, WavFile.ReadAllSamples(stream, out _));
    }

    [Fact]
    public void AnExtensibleFormatNamesItsRealEncodingInTheSubFormat()
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(0u); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(40u);
        w.Write((ushort)0xFFFE); w.Write((ushort)2); w.Write(48000u); w.Write(384000u); w.Write((ushort)8); w.Write((ushort)32);
        w.Write((ushort)22); w.Write((ushort)32); w.Write(3u);
        w.Write((ushort)3); w.Write(new byte[14]); // sub format GUID: IEEE float
        w.Write("data"u8); w.Write(8u); w.Write(0.5f); w.Write(-0.5f);
        var info = WavFile.ReadHeader(stream);
        Assert.Equal(WavFormat.Recorder, info.Format);
        Assert.Equal(1, info.FrameCount);
    }

    [Theory]
    [InlineData("NOT A WAV FILE AT ALL, JUST TEXT")]
    [InlineData("")]
    [InlineData("RIFF")]
    public void BytesThatAreNotAWavAreRefused(string text)
    {
        var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(text));
        Assert.Throws<InvalidDataException>(() => WavFile.ReadHeader(stream));
    }

    [Fact]
    public void ARiffWaveWithoutADataChunkIsRefused()
    {
        var stream = new MemoryStream();
        WavFile.WriteHeader(stream, WavFormat.Recorder);
        stream.SetLength(38);
        Assert.Throws<InvalidDataException>(() => WavFile.ReadHeader(stream));
    }

    [Fact]
    public void AnEncodingTheRecorderDoesNotUseIsRefused()
    {
        foreach (var (tag, bits) in new[] { (1, 24), (1, 8), (3, 64), (2, 4), (85, 0) })
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write("RIFF"u8); w.Write(0u); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16u); w.Write((ushort)tag); w.Write((ushort)2); w.Write(48000u); w.Write(0u); w.Write((ushort)4); w.Write((ushort)bits);
            w.Write("data"u8); w.Write(0u);
            Assert.Throws<InvalidDataException>(() => WavFile.ReadHeader(stream));
        }
    }

    [Fact]
    public void AHeaderForAnUnsupportedFormatCannotBeWritten()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WavFile.WriteHeader(new MemoryStream(), new WavFormat(WavSampleFormat.Float32, 0, 48000)));
        Assert.Throws<ArgumentOutOfRangeException>(() => WavFile.WriteHeader(new MemoryStream(), new WavFormat(WavSampleFormat.Float32, 2, 100)));
        Assert.Throws<ArgumentException>(() => WavFile.WriteHeader(new MemoryStream(), new WavFormat((WavSampleFormat)7, 2, 48000)));
    }

    [Fact]
    public void ANullStreamIsRefusedEverywhere()
    {
        Assert.Throws<ArgumentNullException>(() => WavFile.ReadHeader(null!));
        Assert.Throws<ArgumentNullException>(() => WavFile.PatchSizes(null!));
        Assert.Throws<ArgumentNullException>(() => WavFile.WriteHeader(null!, WavFormat.Recorder));
    }

    // MARK: Sources

    [Fact]
    public void AWavSourceReadsFramesAndPadsWithSilence()
    {
        var stream = FloatFile(new float[] { 1, 2, 3, 4, 5, 6 });
        using var source = new AudioWavSource(stream);
        Assert.Equal(3, source.FrameCount);
        var buffer = new float[8];
        Assert.Equal(2, source.ReadFrames(1, buffer));
        Assert.Equal(new float[] { 3, 4, 5, 6, 0, 0, 0, 0 }, buffer);
        Assert.Equal(0, source.ReadFrames(10, buffer));
        Assert.All(buffer, v => Assert.Equal(0f, v));
    }

    [Fact]
    public void AMonoWavIsPlayedToBothSides()
    {
        var stream = new MemoryStream();
        var format = new WavFormat(WavSampleFormat.Float32, 1, 48000);
        WavFile.WriteHeader(stream, format, 12);
        WavFile.WriteSamples(stream, new float[] { 0.25f, 0.5f, 0.75f });
        using var source = new AudioWavSource(stream);
        var buffer = new float[6];
        Assert.Equal(3, source.ReadFrames(0, buffer));
        Assert.Equal(new[] { 0.25f, 0.25f, 0.5f, 0.5f, 0.75f, 0.75f }, buffer);
    }

    [Fact]
    public void AMultichannelWavKeepsTheFirstTwoChannels()
    {
        var stream = new MemoryStream();
        var format = new WavFormat(WavSampleFormat.Float32, 4, 48000);
        WavFile.WriteHeader(stream, format, 32);
        WavFile.WriteSamples(stream, new float[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        using var source = new AudioWavSource(stream);
        var buffer = new float[4];
        source.ReadFrames(0, buffer);
        Assert.Equal(new float[] { 1, 2, 5, 6 }, buffer);
    }

    [Fact]
    public void AWavSourceHonoursTheStreamOwnership()
    {
        var kept = FloatFile(new float[] { 1, 2 });
        new AudioWavSource(kept, leaveOpen: true).Dispose();
        kept.WriteByte(0);
        var owned = FloatFile(new float[] { 1, 2 });
        new AudioWavSource(owned).Dispose();
        Assert.Throws<ObjectDisposedException>(() => owned.WriteByte(0));
    }

    [Fact]
    public void AMemorySourceNeedsWholeFrames()
    {
        Assert.Throws<ArgumentException>(() => new AudioMemorySource(new float[3]));
        var source = new AudioMemorySource(new float[] { 1, 2, 3, 4 });
        Assert.Equal(2, source.FrameCount);
        var buffer = new float[6];
        Assert.Equal(1, source.ReadFrames(1, buffer));
        Assert.Equal(new float[] { 3, 4, 0, 0, 0, 0 }, buffer);
    }

    // MARK: PCM16 conversion

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(1f, 32767)]
    [InlineData(-1f, -32768)]
    [InlineData(0.5f, 16384)]
    [InlineData(-0.5f, -16384)]
    [InlineData(2f, 32767)]
    [InlineData(-2f, -32768)]
    [InlineData(float.NaN, 0)]
    [InlineData(float.PositiveInfinity, 32767)]
    [InlineData(float.NegativeInfinity, -32768)]
    [InlineData(1f / 65536, 1)]
    [InlineData(-1f / 65536, -1)]
    [InlineData(1f / 131072, 0)]
    public void AFloatBecomesTheNearestSixteenBitValue(float sample, int expected)
    {
        Assert.Equal((short)expected, AudioPcm16.FromFloat(sample));
    }

    [Fact]
    public void EverySixteenBitValueSurvivesAFloatRoundTrip()
    {
        for (var v = short.MinValue; ; v++)
        {
            Assert.Equal(v, AudioPcm16.FromFloat(AudioPcm16.ToFloat(v)));
            if (v == short.MaxValue) break;
        }
    }

    [Fact]
    public void SpansConvertElementByElement()
    {
        var floats = new[] { 0f, 0.5f, -0.5f, 1f };
        var shorts = new short[4];
        AudioPcm16.FromFloat(floats, shorts);
        Assert.Equal(new short[] { 0, 16384, -16384, 32767 }, shorts);
        var back = new float[4];
        AudioPcm16.ToFloat(shorts, back);
        Assert.Equal(new[] { 0f, 0.5f, -0.5f, 32767 / 32768f }, back);
        Assert.Throws<ArgumentException>(() => AudioPcm16.FromFloat(floats, new short[3]));
        Assert.Throws<ArgumentException>(() => AudioPcm16.ToFloat(shorts, new float[3]));
    }

    [Fact]
    public void ALongRunConvertsInBlocks()
    {
        var floats = Enumerable.Range(0, 20000).Select(i => MathF.Sin(i * 0.01f) * 0.9f).ToArray();
        var collected = new List<short>();
        AudioPcm16.Convert(floats, block => collected.AddRange(block.ToArray()), 4096);
        Assert.Equal(floats.Length, collected.Count);
        Assert.Equal(floats.Select(AudioPcm16.FromFloat), collected);
    }

    // MARK: Waveform peaks

    [Fact]
    public void EachBinHoldsTheMinimumAndMaximumOfItsFrames()
    {
        var samples = new float[] { 0.1f, -0.2f, 0.5f, -0.9f, 0.3f, 0.0f, 0.7f, -0.4f };
        var bins = WaveformPeaks.Compute(samples, 4);
        Assert.Equal(new[] { new WaveformBin(-0.2f, 0.1f), new WaveformBin(-0.9f, 0.5f), new WaveformBin(0f, 0.3f), new WaveformBin(-0.4f, 0.7f) }, bins);
    }

    [Fact]
    public void BothChannelsOfAFrameCountTowardItsBin()
    {
        // Stereo: frame 0 is (0.1, -0.8), frame 1 is (0.2, 0.9).
        var bins = WaveformPeaks.Compute(new[] { 0.1f, -0.8f, 0.2f, 0.9f }, 1, channels: 2);
        Assert.Equal(new WaveformBin(-0.8f, 0.9f), bins[0]);
        Assert.Equal(0.9f, bins[0].Peak);
    }

    [Fact]
    public void BinsPartitionTheFramesWithoutGapsOrOverlap()
    {
        foreach (var (frames, bins) in new[] { (1000L, 7), (10L, 3), (1L, 5), (48000L * 3600, 1000), (999L, 1000) })
        {
            long expectedStart = 0;
            for (var b = 0; b < bins; b++)
            {
                var (start, end) = WaveformPeaks.BinFrames(b, bins, frames);
                if (frames >= bins) Assert.Equal(expectedStart, start);
                Assert.True(end >= start);
                expectedStart = end;
            }
            if (frames >= bins) Assert.Equal(frames, expectedStart);
        }
    }

    [Fact]
    public void AShortFileIsStretchedSoEveryBinHasAFrame()
    {
        var bins = WaveformPeaks.Compute(new[] { 0.5f, -0.5f }, 5);
        Assert.Equal(5, bins.Length);
        Assert.Equal(new[] { 0.5f, 0.5f, 0.5f, -0.5f, -0.5f }, bins.Select(b => b.Max));
        Assert.All(bins, b => Assert.Equal(b.Min, b.Max));
    }

    [Fact]
    public void NoSamplesGiveSilentBins()
    {
        Assert.All(WaveformPeaks.Compute(ReadOnlySpan<float>.Empty, 8), b => Assert.Equal(default, b));
        Assert.Empty(WaveformPeaks.Compute(new float[10], 0));
    }

    [Fact]
    public void PeaksAreHeldWithinOneAndNanIsSilence()
    {
        var bins = WaveformPeaks.Compute(new[] { 3f, -4f, float.NaN, 0.1f }, 2);
        Assert.Equal(new WaveformBin(-1f, 1f), bins[0]);
        Assert.Equal(new WaveformBin(0f, 0.1f), bins[1]);
    }

    [Fact]
    public void ASourceGivesTheSameBinsAsTheWholeArray()
    {
        var random = new Random(5);
        var stereo = Enumerable.Range(0, 2 * 5000).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray();
        var fromArray = WaveformPeaks.Compute(stereo, 37, channels: 2);
        var fromSource = WaveformPeaks.Compute(new AudioMemorySource(stereo), 37, blockFrames: 64);
        Assert.Equal(fromArray, fromSource);
    }

    [Fact]
    public void AnHourlongSilentSourceReducesWithoutLoadingItAll()
    {
        var bins = WaveformPeaks.Compute(new SilentSource(48000L * 3600), 4, blockFrames: 1 << 20);
        Assert.All(bins, b => Assert.Equal(default, b));
    }

    private sealed class SilentSource : IAudioFrameSource
    {
        public SilentSource(long frames) => FrameCount = frames;
        public long FrameCount { get; }
        public int ReadFrames(long startFrame, Span<float> stereo)
        {
            stereo.Clear();
            return (int)Math.Clamp(FrameCount - startFrame, 0, stereo.Length / 2);
        }
    }

    [Fact]
    public void ANegativeBinCountOrChannelCountIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveformPeaks.Compute(new float[4], -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => WaveformPeaks.Compute(new float[4], 2, 0));
    }
}
