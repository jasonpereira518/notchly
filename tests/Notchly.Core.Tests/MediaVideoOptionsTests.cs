// SPDX-License-Identifier: GPL-3.0-or-later
// The video, GIF and text options load from and save to the DefaultsKey.Media* keys (upstream reads them through @AppStorage in
// MediaWorkspaceView.swift); the size target is stored in megabytes and becomes bytes, 1000 based.
using Notchly.Core.Media;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaVideoOptionsTests
{
    private static SettingsStore Store()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        return store;
    }

    // MARK: - Video

    [Fact]
    public void TheVideoDefaultsMatchUpstreams()
    {
        var options = MediaVideoOptions.Load(Store());
        Assert.Equal(0, options.Start);
        Assert.Equal(0, options.End);
        Assert.Equal(0.68, options.Quality, 6);
        Assert.Equal(1280, options.MaxDimension);
        Assert.Equal(30, options.Fps);
        Assert.True(options.KeepAudio);
        Assert.Equal(MediaVideoCodec.H264, options.Codec);
        Assert.Equal(MediaSizingMode.Resolution, options.Sizing);
        Assert.Equal(20_000_000, options.TargetBytes);
    }

    [Fact]
    public void VideoOptionsRoundTripThroughTheStore()
    {
        var store = Store();
        var saved = new MediaVideoOptions(1.5, 42.25, 0.9, 1920, 24, false, MediaVideoCodec.Hevc, MediaSizingMode.TargetSize, 35_000_000);
        saved.Save(store);
        Assert.Equal(saved, MediaVideoOptions.Load(store));
    }

    [Fact]
    public void VideoOptionsWriteTheUpstreamKeysAndRawStrings()
    {
        var store = Store();
        new MediaVideoOptions(2, 9, 0.5, 960, 30, true, MediaVideoCodec.Hevc, MediaSizingMode.TargetSize, 12_000_000).Save(store);
        Assert.Equal(2, store.GetDouble(DefaultsKey.MediaVideoStart));
        Assert.Equal(9, store.GetDouble(DefaultsKey.MediaVideoEnd));
        Assert.Equal(0.5, store.GetDouble(DefaultsKey.MediaVideoQuality), 6);
        Assert.Equal(960, store.GetInt(DefaultsKey.MediaVideoMaxDimension));
        Assert.Equal(30, store.GetDouble(DefaultsKey.MediaVideoFps));
        Assert.True(store.GetBool(DefaultsKey.MediaVideoKeepAudio));
        Assert.Equal("hevc", store.GetString(DefaultsKey.MediaVideoCodec));
        Assert.Equal("targetSize", store.GetString(DefaultsKey.MediaVideoSizing));
        Assert.Equal(12, store.GetInt(DefaultsKey.MediaVideoTargetMegabytes));
    }

    [Fact]
    public void TheTargetComesFromMegabytesAndIsThousandBased()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaVideoTargetMegabytes, 8);
        Assert.Equal(8_000_000, MediaVideoOptions.Load(store).TargetBytes);
        store.Set(DefaultsKey.MediaVideoTargetMegabytes, 0);
        Assert.Equal(1_000_000, MediaVideoOptions.Load(store).TargetBytes);
        store.Set(DefaultsKey.MediaVideoTargetMegabytes, 99_999);
        Assert.Equal(512_000_000, MediaVideoOptions.Load(store).TargetBytes);
    }

    [Fact]
    public void ResolutionModeNeverOverwritesTheSavedMegabytes()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaVideoTargetMegabytes, 45);
        new MediaVideoOptions(0, 0, 0.68, 1280, 30, true, MediaVideoCodec.H264).Save(store);
        Assert.Equal(45, store.GetInt(DefaultsKey.MediaVideoTargetMegabytes));
    }

    [Fact]
    public void LoadingSanitisesWhatTheStoreHolds()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaVideoQuality, 7.0);
        store.Set(DefaultsKey.MediaVideoMaxDimension, 641);
        store.Set(DefaultsKey.MediaVideoFps, 500.0);
        store.Set(DefaultsKey.MediaVideoCodec, "av1");
        store.Set(DefaultsKey.MediaVideoSizing, "bogus");
        store.Set(DefaultsKey.MediaVideoStart, -3.0);
        var options = MediaVideoOptions.Load(store);
        Assert.Equal(1, options.Quality);
        Assert.Equal(640, options.MaxDimension);
        Assert.Equal(60, options.Fps);
        Assert.Equal(MediaVideoCodec.H264, options.Codec);
        Assert.Equal(MediaSizingMode.Resolution, options.Sizing);
        Assert.Equal(0, options.Start);
    }

    [Fact]
    public void SavingSanitisesToo()
    {
        var store = Store();
        new MediaVideoOptions(double.NaN, -1, double.PositiveInfinity, 99_999, -2, true, MediaVideoCodec.H264).Save(store);
        Assert.Equal(0, store.GetDouble(DefaultsKey.MediaVideoStart));
        Assert.Equal(0, store.GetDouble(DefaultsKey.MediaVideoEnd));
        Assert.Equal(0.7, store.GetDouble(DefaultsKey.MediaVideoQuality), 6);
        Assert.Equal(7680, store.GetInt(DefaultsKey.MediaVideoMaxDimension));
        Assert.Equal(30, store.GetDouble(DefaultsKey.MediaVideoFps));
    }

    [Fact]
    public void VideoOptionsKeepUpstreamsOptionalDefaults()
    {
        var options = new MediaVideoOptions(0, 0, 0.7, 1280, 30, true, MediaVideoCodec.H264);
        Assert.Equal(MediaSizingMode.Resolution, options.Sizing);
        Assert.Equal(0, options.TargetBytes);
    }

    // MARK: - GIF

    [Fact]
    public void TheGifDefaultsMatchUpstreams()
    {
        var options = MediaGifOptions.Load(Store());
        Assert.Equal(0.74, options.Quality, 6);
        Assert.Equal(720, options.Width);
        Assert.Equal(12, options.Fps);
        Assert.True(options.Loops);
        Assert.Equal(MediaSizingMode.Resolution, options.Sizing);
        Assert.Equal(10_000_000, options.TargetBytes);
        Assert.Equal(0, options.Start);
        Assert.Equal(0, options.End);
    }

    [Fact]
    public void GifOptionsRoundTripThroughTheStore()
    {
        var store = Store();
        var saved = new MediaGifOptions(3, 15.5, 0.6, 480, 18, false, MediaSizingMode.TargetSize, 6_000_000);
        saved.Save(store);
        Assert.Equal(saved, MediaGifOptions.Load(store));
    }

    [Fact]
    public void GifOptionsWriteTheUpstreamKeys()
    {
        var store = Store();
        new MediaGifOptions(1, 5, 0.8, 640, 15, false, MediaSizingMode.TargetSize, 4_000_000).Save(store);
        Assert.Equal(1, store.GetDouble(DefaultsKey.MediaGifStart));
        Assert.Equal(5, store.GetDouble(DefaultsKey.MediaGifEnd));
        Assert.Equal(0.8, store.GetDouble(DefaultsKey.MediaGifQuality), 6);
        Assert.Equal(640, store.GetInt(DefaultsKey.MediaGifWidth));
        Assert.Equal(15, store.GetDouble(DefaultsKey.MediaGifFps));
        Assert.False(store.GetBool(DefaultsKey.MediaGifLoops));
        Assert.Equal("targetSize", store.GetString(DefaultsKey.MediaGifSizing));
        Assert.Equal(4, store.GetInt(DefaultsKey.MediaGifTargetMegabytes));
    }

    [Fact]
    public void GifWidthAndRateAreKeptWithinTheToolsRange()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaGifWidth, 20);
        store.Set(DefaultsKey.MediaGifFps, 90.0);
        var options = MediaGifOptions.Load(store);
        Assert.Equal(160, options.Width);
        Assert.Equal(30, options.Fps);
        store.Set(DefaultsKey.MediaGifWidth, 4000);
        Assert.Equal(1600, MediaGifOptions.Load(store).Width);
    }

    [Fact]
    public void GifOptionsDoNotShareKeysWithVideoOptions()
    {
        var store = Store();
        new MediaGifOptions(0, 0, 0.74, 720, 12, true, MediaSizingMode.TargetSize, 3_000_000).Save(store);
        var video = MediaVideoOptions.Load(store);
        Assert.Equal(MediaSizingMode.Resolution, video.Sizing);
        Assert.Equal(20_000_000, video.TargetBytes);
    }

    [Fact]
    public void AGifWithNoSavedTargetLeavesTheMegabytesAlone()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaGifTargetMegabytes, 25);
        new MediaGifOptions(0, 0, 0.74, 720, 12, true).Save(store);
        Assert.Equal(25, store.GetInt(DefaultsKey.MediaGifTargetMegabytes));
    }

    // MARK: - Text and last tool

    [Fact]
    public void TextOptionsLoadTheSwitchesAndTakeTheLanguagesFromTheCaller()
    {
        var store = Store();
        var options = MediaTextOptions.Load(store, ["pt-BR", "en-US"]);
        Assert.True(options.Accurate);
        Assert.True(options.LanguageCorrection);
        Assert.Equal(new[] { "pt-BR", "en-US" }, options.RecognitionLanguages.ToArray());
        new MediaTextOptions(false, false, ["en-US"]).Save(store);
        var reloaded = MediaTextOptions.Load(store, ["en-US"]);
        Assert.False(reloaded.Accurate);
        Assert.False(reloaded.LanguageCorrection);
    }

    [Fact]
    public void TextOptionsCompareTheirLanguagesByValue()
    {
        Assert.Equal(new MediaTextOptions(true, true, ["en-US"]), new MediaTextOptions(true, true, ["en-US"]));
        Assert.Equal(new MediaTextOptions(true, true, ["en-US"]).GetHashCode(), new MediaTextOptions(true, true, ["en-US"]).GetHashCode());
        Assert.NotEqual(new MediaTextOptions(true, true, ["en-US"]), new MediaTextOptions(true, true, ["de-DE", "en-US"]));
        Assert.NotEqual(new MediaTextOptions(true, true, ["en-US"]), new MediaTextOptions(false, true, ["en-US"]));
    }

    [Fact]
    public void TheLastToolRoundTripsThroughItsRawString()
    {
        var store = Store();
        Assert.Equal(MediaTool.VideoCompressor, MediaTools.Sanitized(store.GetString(DefaultsKey.MediaLastTool)));
        foreach (var tool in Enum.GetValues<MediaTool>())
        {
            store.Set(DefaultsKey.MediaLastTool, tool.Raw());
            Assert.Equal(tool, MediaTools.Sanitized(store.GetString(DefaultsKey.MediaLastTool)));
        }
    }

    // MARK: - Duration loading (upstream MediaDurationLoading)

    [Fact]
    public void ACancelledDurationLookupCannotApplyItsReplyAndCanBeResumed()
    {
        var loading = new MediaDurationLoading();
        var cancelled = loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor)!;
        loading.Cancel();
        Assert.Null(loading.Finish(cancelled, 10));
        var resumed = loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor)!;
        Assert.NotEqual(cancelled, resumed);
        Assert.Equal(120.3, loading.Finish(resumed, 120.25));
    }

    [Fact]
    public void ASuccessfulLookupPreservesTheUsersTrimOnReopening()
    {
        var loading = new MediaDurationLoading();
        var request = loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor)!;
        Assert.Equal(120.3, loading.Finish(request, 120.25));
        loading.Cancel();
        Assert.Null(loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor));
        loading.Reset();
        Assert.NotNull(loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor));
    }

    [Fact]
    public void AnOlderInputCannotReplaceTheDurationOfTheNewlySelectedVideo()
    {
        var loading = new MediaDurationLoading();
        var replaced = loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor)!;
        var replacement = loading.Start(@"C:\a\second.mov", MediaTool.VideoCompressor)!;
        Assert.Null(loading.Finish(replaced, 15));
        Assert.Equal(300, loading.Finish(replacement, 300));
    }

    [Fact]
    public void AnUnavailableOrNonFiniteDurationStaysRetryable()
    {
        var loading = new MediaDurationLoading();
        var gif = loading.Start(@"C:\a\second.mov", MediaTool.GifMaker)!;
        Assert.Null(loading.Finish(gif, null));
        var retry = loading.Start(@"C:\a\second.mov", MediaTool.GifMaker)!;
        Assert.Null(loading.Finish(retry, double.PositiveInfinity));
        var again = loading.Start(@"C:\a\second.mov", MediaTool.GifMaker)!;
        Assert.Null(loading.Finish(again, 0));
        var last = loading.Start(@"C:\a\second.mov", MediaTool.GifMaker)!;
        Assert.Null(loading.Finish(last, double.NaN));
        Assert.NotNull(loading.Start(@"C:\a\second.mov", MediaTool.GifMaker));
    }

    [Fact]
    public void SwitchingToANonVideoToolInvalidatesAPendingLookup()
    {
        var loading = new MediaDurationLoading();
        loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor);
        Assert.Null(loading.Start(@"C:\a\first.mov", MediaTool.TextExtractor));
        Assert.Null(loading.Pending);
        Assert.Null(loading.Start(null, MediaTool.VideoCompressor));
    }

    [Fact]
    public void TheSameInputOnAnotherVideoToolIsALookupOfItsOwn()
    {
        var loading = new MediaDurationLoading();
        var video = loading.Start(@"C:\a\first.mov", MediaTool.VideoCompressor)!;
        Assert.Equal(10, loading.Finish(video, 10));
        Assert.NotNull(loading.Start(@"C:\a\first.mov", MediaTool.GifMaker));
    }
}
