// SPDX-License-Identifier: GPL-3.0-or-later
// Port of JunkCleaner.mayRemove from upstream Sources/Vorssaint/Services/Cleaner/JunkCleaner.swift (and the final say on a leftover
// owner, hasLivingLeftoverOwner / hasLivingOwner): the exact-match guard against ever removing a critical root, even if a scanner bug
// produced one. Items are already scoped by construction; this is the last line of defense, run again right before each removal.
// Everything it needs from the disk arrives as facts the app read a moment ago. Windows changes: the critical roots are the Windows
// ones (drive roots, the Windows, Program Files and ProgramData folders, the profile and its AppData and well known folders); a
// symbolic link becomes any reparse point (junction, symlink, OneDrive placeholder is the app's call); the screenshot proof is the
// default name instead of the macOS capture flag; developer items must still be in the developer table (stricter than upstream); the
// Recycle Bin row is never removed as a folder (it is emptied through the shell); and a startup item that lives in the registry
// (a path starting with HKCU\) is accepted only as a value of the per-user Run or RunOnce key.
namespace Notchly.Core.Cleaner;

/// <summary>What the app read about an item right before removing it.</summary>
/// <param name="UserProfile">The user's profile folder (C:\Users\name).</param>
/// <param name="CurrentFileIdentity">The identity read now; it must equal the item's recorded one.</param>
/// <param name="IsReparsePoint">The path is a link of any kind.</param>
/// <param name="ResolvedPathMatches">Resolving links in the path gives the same path.</param>
/// <param name="InstalledOwners">Every installed package family or owner name (read only for leftovers).</param>
/// <param name="ScreenshotFolders">The folders screenshots are saved to.</param>
/// <param name="ScreenshotCreated">The file's creation time, for the default-name check of a screenshot.</param>
/// <param name="Zone">The zone the creation time is read in; the machine's by default.</param>
public sealed record CleanerRemovalFacts(
    string UserProfile,
    string? CurrentFileIdentity,
    bool IsReparsePoint,
    bool ResolvedPathMatches,
    IReadOnlySet<string> InstalledOwners,
    IReadOnlyList<string> ScreenshotFolders,
    DateTime? ScreenshotCreated = null,
    TimeZoneInfo? Zone = null);

/// <summary>The removal gate.</summary>
public static class CleanerRemovalGuard
{
    private static readonly string[] RunKeys =
    [
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce",
    ];

    /// <summary>The smallest depth below the drive a removable path may have; anything shallower is a root of some kind, never junk.</summary>
    public const int MinimumDepth = 3;

    /// <summary>Paths that are never removed, whatever scanned them: the system roots of the profile's drive and the profile's own folders.</summary>
    public static IReadOnlyList<string> CriticalPaths(string userProfile)
    {
        var profile = CleanerPaths.Normalize(userProfile);
        var segments = CleanerPaths.Segments(profile);
        var drive = segments.Length > 0 && segments[0].Length == 2 && segments[0][1] == ':' ? segments[0] + "\\" : "C:\\";
        var paths = new List<string>
        {
            drive, drive + "Windows", drive + "Program Files", drive + "Program Files (x86)", drive + "ProgramData",
            drive + "Users", drive + "Recovery", drive + "System Volume Information", drive + "$Recycle.Bin",
        };
        if (profile.Length > 0)
        {
            paths.Add(profile);
            foreach (var relative in new[]
            {
                "AppData", @"AppData\Local", @"AppData\Roaming", @"AppData\LocalLow", @"AppData\Local\Packages", @"AppData\Local\Temp",
                "Documents", "Desktop", "Downloads", "Pictures", "Music", "Videos", "OneDrive",
            })
                paths.Add(CleanerPaths.Combine(profile, relative));
        }
        return paths;
    }

    /// <summary>Whether a path is one of the critical roots.</summary>
    public static bool IsCriticalPath(string path, string userProfile) =>
        CriticalPaths(userProfile).Any(c => CleanerPaths.PathEquals(c, path));

    /// <summary>Whether a path is a direct child of one of the leftover roots (upstream isDirectLeftoverRootChild).</summary>
    public static bool IsDirectLeftoverRootChild(string path, string userProfile) =>
        CleanerPolicy.LeftoverRoots.Any(root => CleanerPaths.IsDirectChild(path, CleanerPaths.Combine(userProfile, root)));

    /// <summary>
    /// Whether an item may still be removed. Fails closed: a missing identity, a link, a path that resolves elsewhere, a critical
    /// root, a leftover that gained a living owner, a screenshot that was renamed or moved, or anything too shallow is refused.
    /// </summary>
    public static bool MayRemove(CleanerItem item, CleanerRemovalFacts facts)
    {
        if (item.Category == CleanerCategory.RecycleBin) return false;
        var path = CleanerPaths.Normalize(item.Path);
        if (path.Length == 0 || CleanerPaths.HasParentStep(path)) return false;

        var registryItem = item.Category == CleanerCategory.StartupItems
                           && path.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase);
        if (registryItem) return MayRemoveRegistryValue(item, path, facts);

        if (!CleanerPaths.IsAbsolute(path) || IsCriticalPath(path, facts.UserProfile)) return false;
        if (item.FileIdentity is null || item.FileIdentity != facts.CurrentFileIdentity) return false;
        if (facts.IsReparsePoint || !facts.ResolvedPathMatches) return false;

        switch (item.Category)
        {
            case CleanerCategory.Leftovers:
                if (!IsDirectLeftoverRootChild(path, facts.UserProfile)
                    || !CleanerSupport.IsAttributableOwner(item.Detail)
                    || CleanerSupport.IsProtectedOwner(item.Detail)
                    || CleanerSupport.HasLivingOwner(item.Detail, facts.InstalledOwners)) return false;
                break;
            case CleanerCategory.Screenshots:
                if (!facts.ScreenshotFolders.Any(f => CleanerPaths.IsDirectChild(path, f))
                    || facts.ScreenshotCreated is not { } created
                    || !CleanerSupport.ScreenshotKeepsDefaultName(item.Name, created, facts.Zone)) return false;
                break;
            case CleanerCategory.Developer:
                if (!CleanerDeveloperJunk.Evaluate(path, facts.UserProfile).Offered) return false;
                break;
            case CleanerCategory.Caches:
            case CleanerCategory.Logs:
                // The same hidden list that keeps these rows off the review list: a stale selection cannot bring one back.
                if (CleanerPolicy.IsExcludedCacheEntry(item.Name)) return false;
                break;
        }
        return CleanerPaths.Depth(path) >= MinimumDepth;
    }

    private static bool MayRemoveRegistryValue(CleanerItem item, string path, CleanerRemovalFacts facts)
    {
        if (item.FileIdentity is null || item.FileIdentity != facts.CurrentFileIdentity) return false;
        if (CleanerSupport.IsProtectedOwner(item.Detail)) return false;
        var parent = path[..Math.Max(0, path.LastIndexOf('\\'))];
        return RunKeys.Any(key => string.Equals(key, parent, StringComparison.OrdinalIgnoreCase))
               && CleanerPaths.LastSegment(path).Length > 0;
    }
}
