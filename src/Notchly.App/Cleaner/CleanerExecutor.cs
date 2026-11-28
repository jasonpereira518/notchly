// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the clean half of upstream's JunkCleaner. Every item passes Core's removal guard right before anything is touched: the path
// must still be what the scan saw (same file identity, no link in the way), still be inside its category's rules, and nowhere near a
// critical folder. Reviewed user content (leftovers, backups, screenshots) goes to the Recycle Bin; caches, logs and developer caches are
// deleted, since they rebuild themselves and would only fill the bin. Anything that needs administrator rights stays in place and is counted
// as left behind: there is no elevated helper yet. A removed start-up value is exported to a .reg file first.
using System.IO;
using Microsoft.Win32;
using Notchly.App.Platform.Maintenance;
using Notchly.Core.Cleaner;
using Serilog;

namespace Notchly.App.Cleaner;

internal static class CleanerExecutor
{
    /// <summary>The folder the .reg backups of removed start-up values are kept in.</summary>
    public static string BackupFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notchly", "Cleaner", "Backups");

    /// <summary>Cleans the chosen items (Recycle Bin first) and tells what happened. Cancelling stops between items and keeps what was done.</summary>
    public static async Task<CleanerRunResult> CleanAsync(IEnumerable<CleanerItem> chosen, CleanerEnvironment env, IProgress<double>? progress, CancellationToken cancel,
        Func<bool>? emptyRecycleBin = null, Func<IEnumerable<string>, IReadOnlyList<string>>? recycle = null)
    {
        var plan = CleanerCleanPlan.OrderForCleaning(chosen);
        var tally = new CleanerRunTally();
        var installed = CleanerCleanPlan.NeedsInstalledOwners(plan) ? env.InstalledOwners() : new HashSet<string>();
        var stubborn = new List<CleanerItem>();
        for (var i = 0; i < plan.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var item = plan[i];
            progress?.Report((double)i / plan.Count);
            bool ok;
            try { ok = await Task.Run(() => CleanOne(item, env, installed, emptyRecycleBin, recycle ?? RecycleBin.Delete), cancel); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Log.Debug(e, "Cleaner: {Path} could not be cleaned", item.Path);
                ok = false;
            }
            if (ok) tally.RecordFreed(item.Category, item.Size);
            else stubborn.Add(item);
        }
        tally.SettleUnattended(stubborn);
        progress?.Report(1);
        return tally.Build();
    }

    private static bool CleanOne(CleanerItem item, CleanerEnvironment env, IReadOnlySet<string> installed, Func<bool>? emptyRecycleBin, Func<IEnumerable<string>, IReadOnlyList<string>> recycle)
    {
        if (item.Category == CleanerCategory.RecycleBin) return (emptyRecycleBin ?? Platform.Tools.QuickToggleActions.EmptyRecycleBin)();
        var registry = item.Category == CleanerCategory.StartupItems && item.Path.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase);
        if (registry) return RemoveStartupValue(item, env, installed);

        DateTime? created = null;
        try { if (item.Category == CleanerCategory.Screenshots && File.Exists(item.Path)) created = File.GetCreationTime(item.Path); }
        catch (IOException) { }
        var facts = new CleanerRemovalFacts(env.UserProfile, PathIdentity.Read(item.Path), FolderMeasure.IsLink(item.Path) || PathIdentity.InsideLink(item.Path),
            ResolvedPathMatches(item.Path), installed, env.ScreenshotFolders, created);
        if (!CleanerRemovalGuard.MayRemove(item, facts)) return false;

        switch (item.Category)
        {
            case CleanerCategory.Caches:
            case CleanerCategory.Logs:
            case CleanerCategory.Developer:
                // Rebuildable: deleted for good. A partial delete (a file in use) counts as left behind.
                return FolderMeasure.DeletePermanently(item.Path) && !Directory.Exists(item.Path) && !File.Exists(item.Path);
            default:
                return recycle([item.Path]).Count == 1;
        }
    }

    private static bool ResolvedPathMatches(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            var target = Directory.Exists(path) ? new DirectoryInfo(full).ResolveLinkTarget(true) : File.Exists(path) ? new FileInfo(full).ResolveLinkTarget(true) : null;
            return target is null && string.Equals(full, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static bool RemoveStartupValue(CleanerItem item, CleanerEnvironment env, IReadOnlySet<string> installed)
    {
        var separator = item.Path.LastIndexOf('\\');
        if (separator < 0) return false;
        var keyPath = item.Path[..separator];
        var name = item.Path[(separator + 1)..];
        var subKey = keyPath["HKCU\\".Length..];
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
            var current = key?.GetValue(name) as string;
            var facts = new CleanerRemovalFacts(env.UserProfile, current, false, true, installed, env.ScreenshotFolders);
            if (key is null || current is null || !CleanerRemovalGuard.MayRemove(item, facts)) return false;
            var backup = Path.Combine(BackupFolder, $"startup-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.reg");
            if (!SystemFacts.ExportRegistryAsync(keyPath, backup).GetAwaiter().GetResult()) return false;
            key.DeleteValue(name, throwOnMissingValue: false);
            return key.GetValue(name) is null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return false; }
    }
}
