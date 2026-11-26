// SPDX-License-Identifier: GPL-3.0-or-later
// How the recorder's settings travel: the keys keep upstream's names and defaults, the shortcut ships off, and this machine's folder and
// microphone never go into a backup.
using Notchly.Core.Capture;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class RecorderSettingsTests
{
    private static SettingsStore Store()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        return store;
    }

    [Fact]
    public void TheRecorderKeysHaveUpstreamsNamesAndDefaults()
    {
        var store = Store();
        Assert.Equal("recorderCountdown", DefaultsKey.RecorderCountdown);
        Assert.Equal("recorderGIFFrameRate", DefaultsKey.RecorderGifFrameRate);
        Assert.Equal("recorderShowCaptureMenuOnShortcut", DefaultsKey.RecorderShowCaptureMenuOnShortcut);
        Assert.Equal(3, store.GetInt(DefaultsKey.RecorderCountdown));
        Assert.Equal("balanced", store.GetString(DefaultsKey.RecorderQuality));
        Assert.Equal(60, store.GetInt(DefaultsKey.RecorderFrameRate));
        Assert.Equal(12, store.GetInt(DefaultsKey.RecorderGifFrameRate));
        Assert.Equal("medium", store.GetString(DefaultsKey.RecorderGifSize));
        Assert.True(store.GetBool(DefaultsKey.RecorderSystemAudio));
        Assert.False(store.GetBool(DefaultsKey.RecorderMicrophone));
        Assert.True(store.GetBool(DefaultsKey.RecorderOpenEditor));
        Assert.True(store.GetBool(DefaultsKey.RecorderAutomaticZoom));
        Assert.True(store.GetBool(DefaultsKey.RecorderShowCaptureMenuOnShortcut));
    }

    [Fact]
    public void TheRecordingShortcutIsOffUntilTurnedOn()
    {
        var store = Store();
        Assert.False(store.GetBool(DefaultsKey.RecorderShortcutEnabled));
        Assert.Equal("control+alt+win:53", store.GetString(DefaultsKey.RecorderShortcut));
    }

    [Fact]
    public void TheChooserReadsTheRecorderKeysFromDefaultsKey()
    {
        Assert.Equal(DefaultsKey.RecorderShortcutEnabled, ScreenCaptureTool.Recording.ShortcutEnabledKey());
        Assert.Equal(DefaultsKey.RecorderShowCaptureMenuOnShortcut, ScreenCaptureTool.Recording.ShowCaptureMenuOnShortcutKey());
    }

    [Fact]
    public void ThisMachinesFolderAndMicrophoneNeverTravel()
    {
        var store = Store();
        store.Set(DefaultsKey.RecorderSaveFolder, @"D:\Clips");
        store.Set(DefaultsKey.RecorderMicrophoneDevice, "{0.0.1.00000000}.{abc}");
        var json = SettingsBackup.Export(store);
        Assert.DoesNotContain("D:\\\\Clips", json);
        Assert.DoesNotContain(DefaultsKey.RecorderMicrophoneDevice, json);
        Assert.Contains(DefaultsKey.RecorderCountdown, json);
    }
}
