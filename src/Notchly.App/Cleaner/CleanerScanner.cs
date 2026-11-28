// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the scan half of upstream's JunkCleaner. Core decides what is offered and what starts checked (CleanerOffers, CleanerPolicy,
// StartupItemRules); this file walks the places Windows keeps such things and hands Core plain facts. It only reads: nothing is changed
// until the person has reviewed the list and chosen Clean. Every location comes from the environment record, so the harness can point it
// at a sandbox instead of this PC.
using System.IO;
using Notchly.App.Platform.Maintenance;
using Notchly.Core.Cleaner;
using Serilog;

namespace Notchly.App.Cleaner;

/// <summary>Where a scan looks and what it asks the machine; the real one reads this PC, a test one is made of temporary folders.</summary>
internal sealed record CleanerEnvironment(
    string UserProfile,
    string LocalAppData,
    string RoamingAppData,
    string Temp,
    IReadOnlyList<string> ScreenshotFolders,
    Func<IReadOnlySet<string>> InstalledOwners,
    Func<IReadOnlyList<StartupEntry>> StartupEntries,
    Func<(long Bytes, long Items)?> RecycleBinSize,
    Func<string, bool> StartupOwnerKnown,
    DateTime Now)
{
    /// <summary>This PC. <paramref name="screenshotFolder"/> is Notchly's own screenshot folder setting (empty for the default).</summary>
    public static CleanerEnvironment Real(string screenshotFolder) => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Path.GetTempPath().TrimEnd('\\'),
        new[] { CleanerSupport.ScreenshotFolder(null, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) }
            .Concat(string.IsNullOrWhiteSpace(screenshotFolder) ? [] : [screenshotFolder]).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        InstalledPrograms.PackageFamilies,
        SystemFacts.StartupEntries,
        Notchly.App.Platform.Maintenance.RecycleBin.Query,
        InstalledPrograms.OwnsStartupEntry,
        DateTime.Now);
}

internal static class CleanerScanner
{
    private static readonly string[] AppCacheFolders = ["Cache", "Code Cache", "GPUCache", "DawnCache", "GrShaderCache", "ShaderCache"];
    private static readonly string[] AppLogFolders = ["logs", "log"]; // the file system is case-insensitive: one spelling each
    private static readonly TimeSpan TempQuiet = TimeSpan.FromHours(2);
    private const long TempMinimumBytes = 5 * 1024 * 1024;

    /// <summary>Walks one category and returns what it offers, biggest first is the caller's job. Cancellation stops between entries.</summary>
    public static IReadOnlyList<CleanerItem> Scan(CleanerCategory category, CleanerEnvironment env, IReadOnlyCollection<CleanerItem> foundSoFar, int screenshotAgeDays, CancellationToken cancel)
    {
        var claimed = CleanerOffers.ClaimedPaths(foundSoFar);
        var items = new List<CleanerItem>();
        try
        {
            switch (category)
            {
                case CleanerCategory.Leftovers: Leftovers(env, items, cancel); break;
                case CleanerCategory.StartupItems: Startup(env, items); break;
                case CleanerCategory.Caches: Caches(env, claimed, items, cancel); break;
                case CleanerCategory.Logs: Logs(env, claimed, items, cancel); break;
                case CleanerCategory.Developer: Developer(env, items, cancel); break;
                case CleanerCategory.RecycleBin: if (env.RecycleBinSize() is { } bin && CleanerOffers.RecycleBin(bin.Bytes) is { } row) items.Add(row); break;
                case CleanerCategory.DeviceBackups: DeviceBackups(env, items, cancel); break;
                case CleanerCategory.Screenshots: Screenshots(env, screenshotAgeDays, items, cancel); break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Debug(e, "Cleaner: {Category} could not be scanned fully", category);
        }
        return items;
    }

    private static string Combine(string root, string relative) => Path.Combine(root, relative.Replace('/', '\\'));

    private static IEnumerable<string> Children(string folder, bool directories)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return directories ? Directory.EnumerateDirectories(folder, "*", options).ToList() : Directory.EnumerateFileSystemEntries(folder, "*", options).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static CleanerItem? OfferPath(string path, Func<long, string?, CleanerItem?> offer, CancellationToken cancel)
    {
        var size = FolderMeasure.Size(path, cancel);
        return size <= 0 ? null : offer(size, FileIdentity.Read(path));
    }

    // MARK: Categories

    private static void Leftovers(CleanerEnvironment env, List<CleanerItem> items, CancellationToken cancel)
    {
        var installed = env.InstalledOwners();
        foreach (var root in CleanerPolicy.LeftoverRoots)
            foreach (var folder in Children(Combine(env.UserProfile, root), directories: true))
            {
                cancel.ThrowIfCancellationRequested();
                var name = Path.GetFileName(folder);
                if (!CleanerSupport.EvaluateLeftover(name, installed).IsOffered) continue;
                var size = FolderMeasure.Size(folder, cancel);
                if (size <= 0) continue;
                if (CleanerOffers.Leftover(folder, name, size, installed, FileIdentity.Read(folder)) is { } item) items.Add(item);
            }
    }

    private static void Startup(CleanerEnvironment env, List<CleanerItem> items)
    {
        var installed = env.InstalledOwners();
        foreach (var entry in env.StartupEntries())
        {
            // Only what the guard can remove again without administrator rights: the current user's Run values and Startup-folder files.
            var isRegistry = entry.Source == "Registry" && entry.Location.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase)
                             && (entry.Location.EndsWith("\\Run", StringComparison.OrdinalIgnoreCase) || entry.Location.EndsWith("\\RunOnce", StringComparison.OrdinalIgnoreCase));
            var isFile = entry.Source == "Folder" && entry.Location.StartsWith(env.UserProfile, StringComparison.OrdinalIgnoreCase);
            if (!isRegistry && !isFile) continue;
            var executables = CleanerSupport.ExecutablePathsInCommands([entry.Command])
                .Select(p => Environment.ExpandEnvironmentVariables(p))
                .Select(p => new StartupExecutableFact(p, File.Exists(p), Path.IsPathRooted(p) && Directory.Exists(Path.GetPathRoot(p))))
                .ToList();
            var facts = new StartupItemFacts(entry.Name, [entry.Command], executables, env.StartupOwnerKnown(entry.Name));
            var path = isRegistry ? entry.Location + "\\" + entry.Name : entry.Command;
            var identity = isRegistry ? entry.Command : FileIdentity.Read(path);
            if (CleanerOffers.StartupItem(path, facts, isFile ? Math.Max(1, new FileInfo(path).Length) : 0, installed, identity) is { } item) items.Add(item);
        }
    }

    private static void Caches(CleanerEnvironment env, IReadOnlySet<string> claimed, List<CleanerItem> items, CancellationToken cancel)
    {
        var now = env.Now;
        void Add(string path, string entry, long minimum = 0)
        {
            cancel.ThrowIfCancellationRequested();
            if (CleanerDeveloperJunk.Evaluate(path, env.UserProfile).Offered) return; // the developer category owns these
            var offer = OfferPath(path, (size, identity) => size < minimum ? null : CleanerOffers.Cache(path, entry, size, claimed, identity), cancel);
            if (offer is not null) items.Add(offer);
        }
        // The user's temporary folder: what nothing touched for a while.
        foreach (var entry in Children(env.Temp, directories: false))
        {
            cancel.ThrowIfCancellationRequested();
            var newest = FolderMeasure.NewestWrite(entry, cancel);
            if (newest is null || now - newest < TempQuiet) continue;
            // A temporary folder holds hundreds of crumbs; only the ones worth a line on the list are offered.
            Add(entry, Path.GetFileName(entry), TempMinimumBytes);
        }
        foreach (var relative in new[] { @"Microsoft\Windows\INetCache", "D3DSCache", @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache", @"AMD\GLCache" })
        {
            var path = Combine(env.LocalAppData, relative);
            if (Directory.Exists(path)) Add(path, relative.Contains('\\') ? relative.Replace('\\', ' ') : relative);
        }
        // Browser and Electron caches under each app's folder (never the profile, passwords or sign-ins beside them).
        foreach (var root in new[] { env.RoamingAppData, env.LocalAppData })
            foreach (var appFolder in Children(root, directories: true))
            {
                var app = Path.GetFileName(appFolder);
                if (CleanerPolicy.IsExcludedCacheEntry(app)) continue;
                foreach (var name in AppCacheFolders)
                {
                    var cache = Path.Combine(appFolder, name);
                    if (Directory.Exists(cache) && !FolderMeasure.IsLink(cache)) Add(cache, $"{app} {name.ToLowerInvariant()}");
                }
            }
        foreach (var (relative, label) in new[] { (@"Google\Chrome\User Data\Default", "Chrome"), (@"Microsoft\Edge\User Data\Default", "Edge"), (@"BraveSoftware\Brave-Browser\User Data\Default", "Brave") })
            foreach (var name in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                var cache = Path.Combine(Combine(env.LocalAppData, relative), name);
                if (Directory.Exists(cache) && !FolderMeasure.IsLink(cache)) Add(cache, $"{label} {name.ToLowerInvariant()}");
            }
    }

    private static void Logs(CleanerEnvironment env, IReadOnlySet<string> claimed, List<CleanerItem> items, CancellationToken cancel)
    {
        foreach (var relative in CleanerPolicy.DiagnosticReportPaths)
        {
            cancel.ThrowIfCancellationRequested();
            var path = Combine(env.UserProfile, relative);
            if (Directory.Exists(path) && OfferPath(path, (size, identity) => CleanerOffers.DiagnosticReports(path, size, identity), cancel) is { } report) items.Add(report);
        }
        foreach (var root in new[] { env.RoamingAppData, env.LocalAppData })
            foreach (var appFolder in Children(root, directories: true))
            {
                var app = Path.GetFileName(appFolder);
                if (CleanerPolicy.IsExcludedCacheEntry(app)) continue;
                foreach (var name in AppLogFolders)
                {
                    var logs = Path.Combine(appFolder, name);
                    if (!Directory.Exists(logs) || FolderMeasure.IsLink(logs)) continue;
                    cancel.ThrowIfCancellationRequested();
                    var newest = FolderMeasure.NewestWrite(logs, cancel);
                    if (newest is null || env.Now - newest < TimeSpan.FromDays(1)) continue;
                    if (OfferPath(logs, (size, identity) => CleanerOffers.Log(logs, $"{app} {name.ToLowerInvariant()}", size, claimed, identity), cancel) is { } log) items.Add(log);
                }
            }
    }

    private static void Developer(CleanerEnvironment env, List<CleanerItem> items, CancellationToken cancel)
    {
        foreach (var location in CleanerDeveloperJunk.Locations)
        {
            var paths = new List<string>();
            if (CleanerDeveloperJunk.HasWildcard(location))
            {
                var parts = location.RelativePath.Split('*');
                var parent = Combine(env.UserProfile, parts[0].TrimEnd('\\'));
                foreach (var version in Children(parent, directories: true)) paths.Add(Path.Combine(version, parts[1].TrimStart('\\')));
            }
            else paths.Add(Combine(env.UserProfile, location.RelativePath));
            foreach (var path in paths.Where(Directory.Exists))
            {
                cancel.ThrowIfCancellationRequested();
                if (FolderMeasure.IsLink(path)) continue;
                if (OfferPath(path, (size, identity) => CleanerOffers.Developer(path, env.UserProfile, size, identity), cancel) is { } item) items.Add(item);
            }
        }
    }

    private static void DeviceBackups(CleanerEnvironment env, List<CleanerItem> items, CancellationToken cancel)
    {
        foreach (var root in CleanerPolicy.DeviceBackupRoots)
            foreach (var backup in Children(Combine(env.UserProfile, root), directories: true))
            {
                cancel.ThrowIfCancellationRequested();
                var entry = Path.GetFileName(backup);
                var date = FolderMeasure.NewestWrite(backup, cancel)?.ToString("d");
                if (OfferPath(backup, (size, identity) => CleanerOffers.DeviceBackup(backup, entry, size, null, date, identity), cancel) is { } item) items.Add(item);
            }
    }

    private static void Screenshots(CleanerEnvironment env, int days, List<CleanerItem> items, CancellationToken cancel)
    {
        if (days <= 0) return;
        foreach (var folder in env.ScreenshotFolders)
            foreach (var path in Children(folder, directories: false).Where(File.Exists))
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(path);
                    var item = CleanerOffers.Screenshot(path, info.Length, info.CreationTime, info.LastWriteTime, info.LastAccessTime, env.Now, days,
                        info.CreationTime.ToString("d"), null, FileIdentity.Read(path));
                    if (item is not null) items.Add(item);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
    }
}
