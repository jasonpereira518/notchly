// SPDX-License-Identifier: GPL-3.0-or-later
// How the media tools' settings travel: the keys keep upstream's names and defaults, and a watermark logo (a file on this machine)
// never goes into a backup.
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class MediaSettingsTests
{
    private static SettingsStore Store()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        return store;
    }

    [Fact]
    public void TheMediaKeysHaveUpstreamsNames()
    {
        Assert.Equal("mediaLastTool", DefaultsKey.MediaLastTool);
        Assert.Equal("mediaVideoFPS", DefaultsKey.MediaVideoFps);
        Assert.Equal("mediaGIFWidth", DefaultsKey.MediaGifWidth);
        Assert.Equal("mediaGIFTargetMegabytes", DefaultsKey.MediaGifTargetMegabytes);
        Assert.Equal("mediaImageSelectedProfileID", DefaultsKey.MediaImageSelectedProfileId);
        Assert.Equal("mediaImageWatermarkLogoPath", DefaultsKey.MediaImageWatermarkLogoPath);
        Assert.Equal("panelUtilityMedia", DefaultsKey.PanelUtilityMedia);
    }

    [Fact]
    public void TheVideoDefaultsMatchUpstream()
    {
        var store = Store();
        Assert.Equal("videoCompressor", store.GetString(DefaultsKey.MediaLastTool));
        Assert.Equal(0.68, store.GetDouble(DefaultsKey.MediaVideoQuality));
        Assert.Equal(1280, store.GetInt(DefaultsKey.MediaVideoMaxDimension));
        Assert.Equal(30.0, store.GetDouble(DefaultsKey.MediaVideoFps));
        Assert.True(store.GetBool(DefaultsKey.MediaVideoKeepAudio));
        Assert.Equal("h264", store.GetString(DefaultsKey.MediaVideoCodec));
        Assert.Equal("resolution", store.GetString(DefaultsKey.MediaVideoSizing));
        Assert.Equal(20, store.GetInt(DefaultsKey.MediaVideoTargetMegabytes));
        Assert.Equal(0.0, store.GetDouble(DefaultsKey.MediaVideoStart));
        Assert.Equal(0.0, store.GetDouble(DefaultsKey.MediaVideoEnd));
    }

    [Fact]
    public void TheGifDefaultsMatchUpstream()
    {
        var store = Store();
        Assert.Equal(0.74, store.GetDouble(DefaultsKey.MediaGifQuality));
        Assert.Equal(720, store.GetInt(DefaultsKey.MediaGifWidth));
        Assert.Equal(12.0, store.GetDouble(DefaultsKey.MediaGifFps));
        Assert.True(store.GetBool(DefaultsKey.MediaGifLoops));
        Assert.Equal("resolution", store.GetString(DefaultsKey.MediaGifSizing));
        Assert.Equal(10, store.GetInt(DefaultsKey.MediaGifTargetMegabytes));
    }

    [Fact]
    public void TheImageDefaultsMatchUpstream()
    {
        var store = Store();
        Assert.Equal(0.72, store.GetDouble(DefaultsKey.MediaImageQuality));
        Assert.Equal(1600, store.GetInt(DefaultsKey.MediaImageMaxDimension));
        Assert.Equal("jpeg", store.GetString(DefaultsKey.MediaImageFormat));
        Assert.True(store.GetBool(DefaultsKey.MediaImageStripMetadata));
        Assert.Equal("maxDimension", store.GetString(DefaultsKey.MediaImageResizeKind));
        Assert.Equal(1600, store.GetInt(DefaultsKey.MediaImageResizeWidth));
        Assert.Equal(1200, store.GetInt(DefaultsKey.MediaImageResizeHeight));
        Assert.Equal("stretch", store.GetString(DefaultsKey.MediaImageExactResizeMode));
        Assert.Equal("off", store.GetString(DefaultsKey.MediaImageWatermarkKind));
        Assert.Equal("bottomRight", store.GetString(DefaultsKey.MediaImageWatermarkPosition));
        Assert.Equal(0.45, store.GetDouble(DefaultsKey.MediaImageWatermarkOpacity));
        Assert.Equal(32, store.GetInt(DefaultsKey.MediaImageWatermarkMargin));
        Assert.Equal(0.18, store.GetDouble(DefaultsKey.MediaImageWatermarkScale));
        Assert.Equal("transparent", store.GetString(DefaultsKey.MediaImageBackground));
        Assert.False(store.GetBool(DefaultsKey.MediaImagePreserveModificationDate));
        Assert.False(store.GetBool(DefaultsKey.MediaImageSaveInSubfolder));
        Assert.Equal("[]", store.GetString(DefaultsKey.MediaImageProfiles));
        Assert.True(store.GetBool(DefaultsKey.PanelUtilityMedia));
    }

    [Fact]
    public void AWatermarkLogoPathNeverTravels()
    {
        var store = Store();
        store.Set(DefaultsKey.MediaImageWatermarkLogoPath, @"D:\Brand\logo.png");
        store.Set(DefaultsKey.MediaImageQuality, 0.9);
        var json = SettingsBackup.Export(store);
        Assert.DoesNotContain("logo.png", json);
        Assert.DoesNotContain(DefaultsKey.MediaImageWatermarkLogoPath, json);
        Assert.Contains(DefaultsKey.MediaImageQuality, json);
    }

    [Fact]
    public void ASavedProfilesLogoStaysOnThisPc()
    {
        var store = Store();
        var logo = new Notchly.Core.Media.MediaImageWatermark(Notchly.Core.Media.MediaImageWatermarkKind.TextAndLogo, "mine", @"D:\Brand\logo.png");
        var options = Notchly.Core.Media.MediaImageOptions.Load(store) with { Watermark = logo };
        Notchly.Core.Media.MediaImageProfile.SaveAll(store, [new Notchly.Core.Media.MediaImageProfile("p1", "Brand", options)]);
        var json = SettingsBackup.Export(store);
        Assert.DoesNotContain("logo.png", json);
        Assert.Contains("Brand", json);
    }
}
