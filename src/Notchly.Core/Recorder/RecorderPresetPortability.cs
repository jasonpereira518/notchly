// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the recorder-preset parts of upstream Sources/Vorssaint/Core/SettingsBackupSupport.swift (the export strips preset pictures,
// preservingLocalPresetImages restores them) and of the SettingsFileTests rows for recorderEditorPresets. Modelled on BackdropPortability:
// a preset picture is a private file on one PC, so a backup keeps the look and never a path, and a restore never grants a path either.
namespace Notchly.Core.Recorder;

public static class RecorderPresetPortability
{
    /// <summary>The presets safe to export: the same looks with every picture list removed. Text that is not a list of presets exports as an empty list.</summary>
    public static string PortablePresets(string? raw)
    {
        if (RecorderEditPreset.DecodeList(raw) is not { } presets) return "[]";
        return RecorderEditPreset.EncodeList(presets.Select(preset => preset with { Images = null }));
    }

    /// <summary>
    /// The presets after a restore: the backup's looks, each keeping the pictures this PC already holds for the preset with the
    /// same id (a backup never carries a path, and a hand-edited path in it is ignored). A damaged backup value keeps this PC's
    /// collection as it is.
    /// </summary>
    public static string RestoredPresets(string? restored, string? local)
    {
        var own = RecorderEditPreset.DecodeList(local);
        if (RecorderEditPreset.DecodeList(restored) is not { } incoming)
            return own is null ? "[]" : RecorderEditPreset.EncodeList(own);
        var pictures = (own ?? []).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().Images);
        return RecorderEditPreset.EncodeList(incoming.Select(preset => preset with
        {
            Images = pictures.TryGetValue(preset.Id, out var images) ? images : null,
        }));
    }
}
