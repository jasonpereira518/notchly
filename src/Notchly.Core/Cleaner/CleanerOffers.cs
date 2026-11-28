// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the per-category "what is offered, and what starts checked" decisions of the scanners in upstream Sources/Vorssaint/Services/
// Cleaner/JunkCleaner.swift (appendLeftovers, scanOrphanedLaunchPlists, scanCaches, scanLogs, scanDeveloperJunk, scanDeviceBackups,
// scanScreenshots, scanTrash): given what the app measured for one entry, each function returns the item to list, or null when the entry
// is never offered. Nothing here walks a folder. A path claimed by the leftover scan must not reappear under caches or logs: one path,
// one row, one decision. Windows changes: upstream's DiagnosticReports row becomes one row per crash report folder; the Recycle Bin
// ignores hidden bookkeeping entries (desktop.ini, as .DS_Store) so an "empty" bin is never offered; the backup detail is the device
// name and the backup date.
namespace Notchly.Core.Cleaner;

/// <summary>Turns measured entries into review items.</summary>
public static class CleanerOffers
{
    /// <summary>The normalized paths of the items found so far (the leftover scan's claims).</summary>
    public static IReadOnlySet<string> ClaimedPaths(IEnumerable<CleanerItem> items) =>
        items.Select(i => CleanerPaths.Normalize(i.Path).ToLowerInvariant()).ToHashSet();

    /// <summary>Whether a path is already claimed by an earlier category.</summary>
    public static bool IsClaimed(string path, IReadOnlySet<string> claimed) =>
        claimed.Contains(CleanerPaths.Normalize(path).ToLowerInvariant());

    /// <summary>A folder with nothing in it is never offered.</summary>
    public static bool HasContent(long size) => size > 0;

    /// <summary>A leftover: an unowned package family folder, unchecked.</summary>
    public static CleanerItem? Leftover(string path, string entryName, long size, IReadOnlySet<string> installed,
                                        string? fileIdentity = null)
    {
        var decision = CleanerSupport.EvaluateLeftover(entryName, installed);
        if (!decision.IsOffered) return null;
        return CleanerItem.Create(path, CleanerCategory.Leftovers, size, decision.Owner!, CleanerPolicy.PrecheckLeftovers, fileIdentity);
    }

    /// <summary>An orphaned startup item, pre-checked; null when it is not a removable orphan. The detail is the entry's name.</summary>
    public static CleanerItem? StartupItem(string path, StartupItemFacts facts, long size, IReadOnlySet<string> installed,
                                           string? fileIdentity = null)
    {
        if (!StartupItemRules.IsRemovableOrphan(facts, installed)) return null;
        var detail = string.IsNullOrEmpty(facts.Name) ? CleanerPaths.LastSegment(path) : facts.Name;
        return CleanerItem.Create(path, CleanerCategory.StartupItems, size, detail, CleanerPolicy.PrecheckStartupItems, fileIdentity);
    }

    /// <summary>A cache folder: hidden, empty or claimed entries are skipped; the rest start checked per <see cref="CleanerPolicy.PrecheckCacheEntry"/>.</summary>
    public static CleanerItem? Cache(string path, string entry, long size, IReadOnlySet<string> claimed, string? fileIdentity = null)
    {
        if (entry.StartsWith('.') || CleanerPolicy.IsExcludedCacheEntry(entry) || IsClaimed(path, claimed) || !HasContent(size)) return null;
        return CleanerItem.Create(path, CleanerCategory.Caches, size, entry, CleanerPolicy.PrecheckCacheEntry(entry), fileIdentity);
    }

    /// <summary>A log folder or file: hidden, empty or claimed entries are skipped; the rest start checked.</summary>
    public static CleanerItem? Log(string path, string entry, long size, IReadOnlySet<string> claimed, string? fileIdentity = null)
    {
        if (entry.StartsWith('.') || CleanerPolicy.IsExcludedCacheEntry(entry) || IsClaimed(path, claimed) || !HasContent(size)) return null;
        return CleanerItem.Create(path, CleanerCategory.Logs, size, entry, CleanerPolicy.PrecheckLogs, fileIdentity);
    }

    /// <summary>A crash report folder offered as one row (upstream DiagnosticReports).</summary>
    public static CleanerItem? DiagnosticReports(string path, long size, string? fileIdentity = null) =>
        HasContent(size)
            ? CleanerItem.Create(path, CleanerCategory.Logs, size, CleanerPaths.LastSegment(path), CleanerPolicy.PrecheckLogs, fileIdentity)
            : null;

    /// <summary>A developer cache: only paths in the developer table, only when they hold something; checked per the table.</summary>
    public static CleanerItem? Developer(string path, string userProfile, long size, string? fileIdentity = null)
    {
        var decision = CleanerDeveloperJunk.Evaluate(path, userProfile);
        if (!decision.Offered || !HasContent(size)) return null;
        return CleanerItem.Create(path, CleanerCategory.Developer, size, CleanerPaths.LastSegment(path), decision.Precheck, fileIdentity);
    }

    /// <summary>Whether a Recycle Bin entry counts as something the user can see (hidden bookkeeping does not).</summary>
    public static bool IsVisibleRecycleBinEntry(string name) =>
        !name.StartsWith('.') && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);

    /// <summary>The one Recycle Bin row, never pre-checked; null when nothing the user can see is in it.</summary>
    public static CleanerItem? RecycleBin(long visibleSize) =>
        HasContent(visibleSize)
            ? CleanerItem.Create(CleanerPolicy.RecycleBinPath, CleanerCategory.RecycleBin, visibleSize, "", false)
            : null;

    /// <summary>
    /// An old device backup, never pre-checked. The detail names the device and the backup date when known (joined by a comma), and
    /// falls back to the folder name.
    /// </summary>
    public static CleanerItem? DeviceBackup(string path, string entry, long size, string? deviceName, string? backupDate,
                                            string? fileIdentity = null)
    {
        if (entry.StartsWith('.') || !HasContent(size)) return null;
        var detail = string.Join(", ", new[] { deviceName, backupDate }.Where(s => !string.IsNullOrEmpty(s)));
        return CleanerItem.Create(path, CleanerCategory.DeviceBackups, size, detail.Length == 0 ? entry : detail,
                                  CleanerPolicy.PrecheckDeviceBackups, fileIdentity);
    }

    /// <summary>
    /// A forgotten screenshot, never pre-checked: only under the default name Windows gave it and only when nothing touched it for
    /// <paramref name="days"/>. <paramref name="detail"/> is the capture date, already formatted.
    /// </summary>
    public static CleanerItem? Screenshot(string path, long size, DateTime created, DateTime? modified, DateTime? lastUsed,
                                          DateTime now, int days, string detail, TimeZoneInfo? zone = null, string? fileIdentity = null)
    {
        if (!CleanerSupport.ScreenshotKeepsDefaultName(CleanerPaths.LastSegment(path), created, zone)) return null;
        if (!CleanerSupport.IsForgottenScreenshot(created, modified, lastUsed, now, days) || !HasContent(size)) return null;
        return CleanerItem.Create(path, CleanerCategory.Screenshots, size, detail, CleanerPolicy.PrecheckScreenshots, fileIdentity);
    }
}
