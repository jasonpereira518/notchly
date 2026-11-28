// SPDX-License-Identifier: GPL-3.0-or-later
// Port of CleanerSupport.Category from upstream Sources/Vorssaint/Services/Cleaner/CleanerSupport.swift. The integer values are a
// stable identity and keep upstream's order. Windows names: loginItems is StartupItems and trash is RecycleBin.
namespace Notchly.Core.Cleaner;

/// <summary>What the cleaner can find, in display order. New values append at the end: the number is a stable identity.</summary>
public enum CleanerCategory
{
    /// <summary>Data of uninstalled packaged apps (upstream leftovers).</summary>
    Leftovers = 0,
    /// <summary>Orphaned startup entries whose program is gone (upstream loginItems).</summary>
    StartupItems = 1,
    /// <summary>Cache folders the owning app rebuilds.</summary>
    Caches = 2,
    /// <summary>Logs and crash reports.</summary>
    Logs = 3,
    /// <summary>Build and package caches of developer tools.</summary>
    Developer = 4,
    /// <summary>The Recycle Bin (upstream trash); the one category emptied for good.</summary>
    RecycleBin = 5,
    /// <summary>Old phone and tablet backups.</summary>
    DeviceBackups = 6,
    /// <summary>Screenshots nobody touched for a while.</summary>
    Screenshots = 7,
}

/// <summary>The categories in display order.</summary>
public static class CleanerCategories
{
    /// <summary>Every category in display order (upstream CaseIterable).</summary>
    public static readonly IReadOnlyList<CleanerCategory> All =
        Enum.GetValues<CleanerCategory>().OrderBy(c => (int)c).ToArray();
}
