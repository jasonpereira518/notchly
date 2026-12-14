// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Core/SettingsBackupSupport.swift: which keys travel in a
// backup and which imported values are accepted. The file is JSON instead of a plist.
using System.Text.Json;
using Notchly.Core.Capture;
using Notchly.Core.Media;
using Notchly.Core.Recorder;
using System.Text.Json.Nodes;

namespace Notchly.Core.Settings;

public static class SettingsBackup
{
    public const int BackupVersion = 1;
    public const string VersionKey = "notchlyBackupVersion";
    public const string AppVersionKey = "notchlyBackupAppVersion";
    /// <summary>The version key in backups exported before the rename from Islet.</summary>
    public const string LegacyVersionKey = "isletBackupVersion";
    public const string SettingsKey = "settings";

    /// <summary>State about this machine that must not travel to another one.</summary>
    public static readonly IReadOnlySet<string> MachineStateKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        DefaultsKey.OnboardingStep, DefaultsKey.LaunchAtLogin, DefaultsKey.PortedFeaturesSeen,
        DefaultsKey.NotchDownloadsFolderPath, DefaultsKey.NotchCameraDevice,
        // What a mic mute took from this machine's devices has no meaning on another.
        DefaultsKey.MicMuteActive, DefaultsKey.MicMuteSavedVolumes, DefaultsKey.MicMuteMutedDevices, DefaultsKey.MicMuteSavedVolume,
        // Saved sessions, lid and dimming crash guards, displays and the radio debt belong to this machine too.
        DefaultsKey.KeepAwakeSessionEnd, DefaultsKey.LidActionBackup, DefaultsKey.LidDimSavedBrightness,
        DefaultsKey.BrightnessForcedSoftwarePaths, DefaultsKey.BrightnessExtendedDimmingPaths, DefaultsKey.BluetoothSleepRestorePending,
        // The system settings a toggle changed are this machine's too.
        DefaultsKey.FocusFollowsMouseOriginal, DefaultsKey.MouseAccelerationOriginal,
        // Audio device ids and names exist only on the machine that made them.
        DefaultsKey.AppOutputDevices, DefaultsKey.SoundOutputSwitcherDeviceUIDs, DefaultsKey.AudioPriorityDeviceNames,
        // The task lives on this machine.
        DefaultsKey.RunElevatedAtLogin,
        // Which helper protocol this PC last spoke to means nothing on another.
        DefaultsKey.FanControlHelperVersion,
        // Fans left in this app's control, and the setting to bring back, belong to this PC's fans.
        DefaultsKey.FanControlRecoveryNeeded, DefaultsKey.FanControlResumeConfiguration,
        // A camera id, a window position and folders of pictures name things on this machine.
        DefaultsKey.CameraPreviewDeviceId, DefaultsKey.ScratchpadWindowOrigin, DefaultsKey.WallpaperOwnPaths, DefaultsKey.WallpaperExcludedOwnPaths,
        // What the command bar learned, and the folders it searches, belong to this machine (the habit digests mean nothing without their key).
        DefaultsKey.CommandBarFileScopes, DefaultsKey.CommandBarPositionOffset, DefaultsKey.CommandBarUsage, DefaultsKey.CommandBarQueryHabits, DefaultsKey.CommandBarQueryHabitKey,
        // Where the last screenshot area was, and the running file number, belong to this machine's displays and folders.
        DefaultsKey.ScreenshotLastRegion, DefaultsKey.ScreenshotFileNumberNext, DefaultsKey.ScreenshotSaveFolder,
        // The recorder's folder and microphone name things on this machine.
        DefaultsKey.RecorderSaveFolder, DefaultsKey.RecorderMicrophoneDevice,
        // A watermark logo is a file on this machine.
        DefaultsKey.MediaImageWatermarkLogoPath,
        // App management: when things last ran, what was announced, and the organizer's folder and records belong to this PC.
        DefaultsKey.CleanerLastAutoRun, DefaultsKey.CleanerLastAutoFreed, DefaultsKey.CleanerLastAutoFailed,
        DefaultsKey.WhatsAppDownloadsAutomaticStartDate, DefaultsKey.WhatsAppDownloadsLastAutoRun, DefaultsKey.WhatsAppDownloadsLastCleanup,
        DefaultsKey.WhatsAppDownloadsLastCleanupCount, DefaultsKey.WhatsAppDownloadsLastCleanupBytes, DefaultsKey.WhatsAppDownloadsLastCleanupFailed,
        DefaultsKey.WhatsAppDownloadsLastCleanupAutomatic, DefaultsKey.WhatsAppDownloadsExclusions, DefaultsKey.WhatsAppDownloadsAccessConfirmed,
        DefaultsKey.WhatsAppOrganizerDestinationPath, DefaultsKey.WhatsAppOrganizerRecords, DefaultsKey.WhatsAppOrganizerUndoTransaction,
        DefaultsKey.WhatsAppOrganizerLastRun, DefaultsKey.WhatsAppOrganizerLastMoved, DefaultsKey.WhatsAppOrganizerLastDuplicates,
        DefaultsKey.WhatsAppOrganizerLastFailed, DefaultsKey.AppUpdatesLastCheck, DefaultsKey.AppUpdatesLastCount,
        DefaultsKey.AppUpdatesNotifiedIds,
    };

    public static string Export(SettingsStore store)
    {
        var saved = store.SavedValues();
        var settings = new JsonObject();
        foreach (var key in store.RegisteredKeys.Order(StringComparer.Ordinal))
        {
            if (MachineStateKeys.Contains(key)) continue;
            // Saved choices, or the default so the other machine gets exactly this setup.
            var node = saved.TryGetValue(key, out var value) ? value?.DeepClone() : store.DefaultNode(key);
            settings[key] = Portable(key, node);
        }
        var root = new JsonObject
        {
            [VersionKey] = BackupVersion,
            [AppVersionKey] = AppIdentity.Version,
            [SettingsKey] = settings,
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>A watermark or backdrop picture is a private file on one PC: a backup keeps the look and never a path.</summary>
    private static JsonNode? Portable(string key, JsonNode? node)
    {
        if (node is not JsonValue value || !value.TryGetValue<string>(out var raw)) return node;
        return key switch
        {
            DefaultsKey.ScreenshotWatermarkStyle => WatermarkPortability.PortableStyle(raw),
            DefaultsKey.ScreenshotWatermarkPresets => WatermarkPortability.PortablePresets(raw),
            DefaultsKey.ScreenshotBackdropStyle => BackdropPortability.PortableStyle(raw),
            DefaultsKey.ScreenshotBackdropPresets => BackdropPortability.PortablePresets(raw),
            // A saved look's pictures are private files on this PC: the backup keeps the looks only.
            DefaultsKey.RecorderEditorPresets => RecorderPresetPortability.PortablePresets(raw),
            // A saved image profile's logo is a file on this PC: the backup keeps the profile without it.
            DefaultsKey.MediaImageProfiles => MediaProfilePortability.PortableProfiles(raw),
            _ => node,
        };
    }

    private static JsonNode? Restored(SettingsStore store, string key, JsonNode? node)
    {
        if (node is not JsonValue value || !value.TryGetValue<string>(out var raw)) return node;
        var local = store.GetString(key);
        return key switch
        {
            DefaultsKey.ScreenshotWatermarkStyle => WatermarkPortability.RestoredStyle(raw, local),
            DefaultsKey.ScreenshotWatermarkPresets => WatermarkPortability.RestoredPresets(raw, local),
            DefaultsKey.ScreenshotBackdropStyle => BackdropPortability.RestoredStyle(raw, local),
            DefaultsKey.ScreenshotBackdropPresets => BackdropPortability.RestoredPresets(raw, local),
            DefaultsKey.RecorderEditorPresets => RecorderPresetPortability.RestoredPresets(raw, local),
            DefaultsKey.MediaImageProfiles => MediaProfilePortability.RestoredProfiles(raw, local),
            _ => node,
        };
    }

    public sealed record ImportResult(int Applied, IReadOnlyList<string> Rejected);

    /// <summary>Parses a backup and returns only known keys whose value looks right.</summary>
    public static IReadOnlyDictionary<string, JsonNode?> Validate(SettingsStore store, string json, out IReadOnlyList<string> rejected)
    {
        var accepted = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var refused = new List<string>();
        rejected = refused;
        if (JsonNode.Parse(json) is not JsonObject root || root[SettingsKey] is not JsonObject settings)
            throw new FormatException("This file is not a Notchly settings backup.");
        var versionNode = root[VersionKey] ?? root[LegacyVersionKey];
        if (versionNode is not JsonValue versionValue || !versionValue.TryGetValue<int>(out var version))
            throw new FormatException("This file is not a Notchly settings backup.");
        if (version > BackupVersion) throw new FormatException("This backup was made by a newer version of Notchly.");

        foreach (var (key, value) in settings)
        {
            if (MachineStateKeys.Contains(key) || !store.IsRegistered(key) || !ValueLooksRight(store.DefaultNode(key), value))
            {
                refused.Add(key);
                continue;
            }
            accepted[key] = Restored(store, key, value?.DeepClone());
        }
        return accepted;
    }

    public static ImportResult Import(SettingsStore store, string json)
    {
        var accepted = Validate(store, json, out var rejected);
        store.SetMany(accepted);
        return new ImportResult(accepted.Count, rejected);
    }

    /// <summary>Same JSON kind as the registered default (a number for a number, and so on).</summary>
    public static bool ValueLooksRight(JsonNode? registered, JsonNode? candidate)
    {
        if (registered is null) return candidate is null;
        if (candidate is null) return false;
        return Kind(registered) == Kind(candidate);
    }

    private static JsonValueKind Kind(JsonNode node) => node.GetValueKind() switch
    {
        JsonValueKind.True or JsonValueKind.False => JsonValueKind.True,
        var kind => kind,
    };
}
