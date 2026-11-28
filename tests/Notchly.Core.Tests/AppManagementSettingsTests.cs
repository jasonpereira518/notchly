// SPDX-License-Identifier: GPL-3.0-or-later
// How the app management settings travel: the keys keep upstream's names and defaults, and what only means something on this PC
// (when things ran, what was announced, the organizer's folder and records) never goes into a backup.
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class AppManagementSettingsTests
{
    private static SettingsStore Store()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        return store;
    }

    [Fact]
    public void TheKeysHaveUpstreamsNames()
    {
        Assert.Equal("cleanerScheduleFrequency", DefaultsKey.CleanerScheduleFrequency);
        Assert.Equal("cleanerLastAutoRun", DefaultsKey.CleanerLastAutoRun);
        Assert.Equal("whatsAppDownloadsRetentionDays", DefaultsKey.WhatsAppDownloadsRetentionDays);
        Assert.Equal("whatsAppOrganizerDuplicateAction", DefaultsKey.WhatsAppOrganizerDuplicateAction);
        Assert.Equal("uninstallerWatchesTrash", DefaultsKey.UninstallerWatchesTrash);
        Assert.Equal("appUpdatesIncludeHomebrewApps", DefaultsKey.AppUpdatesIncludeHomebrewApps);
        Assert.Equal("appUpdatesNotifiedIDs", DefaultsKey.AppUpdatesNotifiedIds);
        Assert.Equal("panelUtilityHomebrew", DefaultsKey.PanelUtilityHomebrew);
    }

    [Fact]
    public void TheCleanerDefaultsMatchUpstream()
    {
        var store = Store();
        Assert.Equal("off", store.GetString(DefaultsKey.CleanerScheduleFrequency));
        Assert.Equal(9, store.GetInt(DefaultsKey.CleanerScheduleHour));
        Assert.Equal(0, store.GetInt(DefaultsKey.CleanerScheduleMinute));
        Assert.Equal(2, store.GetInt(DefaultsKey.CleanerScheduleWeekday));
        Assert.True(store.GetBool(DefaultsKey.CleanerScheduleNotify));
        Assert.Equal(0.0, store.GetDouble(DefaultsKey.CleanerLastAutoRun));
        Assert.Equal(30, store.GetInt(DefaultsKey.CleanerScreenshotAgeDays));
        Assert.True(store.GetBool(DefaultsKey.PanelUtilityCleaner));
    }

    [Fact]
    public void TheWhatsAppDefaultsMatchUpstream()
    {
        var store = Store();
        Assert.False(store.GetBool(DefaultsKey.WhatsAppDownloadsEnabled));
        Assert.False(store.GetBool(DefaultsKey.WhatsAppDownloadsAutomaticEnabled));
        Assert.Equal("image,video,audio", store.GetString(DefaultsKey.WhatsAppDownloadsCategories));
        Assert.Equal(7, store.GetInt(DefaultsKey.WhatsAppDownloadsRetentionDays));
        Assert.True(store.GetBool(DefaultsKey.WhatsAppDownloadsNotify));
        Assert.False(store.GetBool(DefaultsKey.WhatsAppOrganizerEnabled));
        Assert.Equal(5, store.GetInt(DefaultsKey.WhatsAppOrganizerDelayMinutes));
        Assert.Equal("image,video,audio,document,archive,other", store.GetString(DefaultsKey.WhatsAppOrganizerCategories));
        Assert.Equal("flat", store.GetString(DefaultsKey.WhatsAppOrganizerLayout));
        Assert.Equal("trashNew", store.GetString(DefaultsKey.WhatsAppOrganizerDuplicateAction));
        Assert.Empty(store.GetList(DefaultsKey.WhatsAppDownloadsExclusions));
    }

    [Fact]
    public void TheUninstallerAndUpdatesDefaultsMatchUpstream()
    {
        var store = Store();
        Assert.True(store.GetBool(DefaultsKey.PanelUtilityUninstaller));
        Assert.False(store.GetBool(DefaultsKey.UninstallerCommandBarEnabled));
        Assert.False(store.GetBool(DefaultsKey.UninstallerWatchesTrash));
        Assert.True(store.GetBool(DefaultsKey.PanelUtilityHomebrew));
        Assert.True(store.GetBool(DefaultsKey.HomebrewGroupDependencies));
        Assert.True(store.GetBool(DefaultsKey.PanelUtilityAppUpdates));
        Assert.Equal("off", store.GetString(DefaultsKey.AppUpdatesCheckFrequency));
        Assert.True(store.GetBool(DefaultsKey.AppUpdatesIncludeHomebrewApps));
        Assert.True(store.GetBool(DefaultsKey.AppUpdatesIncludeAppStore));
        Assert.True(store.GetBool(DefaultsKey.AppUpdatesNotify));
        Assert.Equal("[]", store.GetString(DefaultsKey.AppUpdatesRules));
        Assert.Empty(store.GetList(DefaultsKey.AppUpdatesNotifiedIds));
    }

    [Fact]
    public void WhatOnlyMeansSomethingOnThisPcNeverTravels()
    {
        var store = Store();
        store.Set(DefaultsKey.CleanerLastAutoRun, 1234567.0);
        store.Set(DefaultsKey.WhatsAppOrganizerDestinationPath, @"D:\Organized");
        store.Set(DefaultsKey.WhatsAppOrganizerRecords, "[{\"digest\":\"abc\"}]");
        store.Set(DefaultsKey.AppUpdatesLastCount, 7);
        store.Set(DefaultsKey.CleanerScheduleFrequency, "weekly");
        store.Set(DefaultsKey.AppUpdatesRules, "[{\"id\":\"Contoso.App\",\"name\":\"Contoso\",\"version\":null}]");
        var json = SettingsBackup.Export(store);
        Assert.DoesNotContain(DefaultsKey.CleanerLastAutoRun, json);
        Assert.DoesNotContain("Organized", json);
        Assert.DoesNotContain(DefaultsKey.WhatsAppOrganizerRecords, json);
        Assert.DoesNotContain(DefaultsKey.AppUpdatesLastCount, json);
        Assert.Contains(DefaultsKey.CleanerScheduleFrequency, json);
        Assert.Contains("Contoso.App", json);
    }
}
