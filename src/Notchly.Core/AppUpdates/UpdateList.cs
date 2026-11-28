// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the list half of upstream Sources/Vorssaint/Services/AppUpdates/AppUpdatesSupport.swift: packageUpdates, appStoreUpdates,
// uncheckedAppNames, merged, tokens, hasStoreSelection, singleStorePage and reconciledSelection.
// Windows changes: the package manager source reads winget's upgrade list (PackageEntry rows with a pending update) instead of brew's
// outdated casks plus a scan of app bundles, so there is no bundle matching; the same rules survive: a rolling "latest"/"Unknown"
// version is never an update, the version the program reports beats the one in the list, a program that already updated itself is
// not offered again, a Store-installed program is not claimed by the package manager, and the id of the app itself can be ignored.
// A winget row whose installed version is "Unknown" cannot be judged and is named instead of listed (upstream named such apps for the
// online catalog only). The store source needs no OS-version gate and no store lookup: msstore rows come from the same upgrade list
// and become Store rows that open the store page. Not ported: store and catalog lookups, the publisher feeds, coverage bookkeeping.
using System.Globalization;
using Notchly.Core.Packages;

namespace Notchly.Core.AppUpdates;

/// <summary>What reading winget's upgrade list found.</summary>
/// <param name="Items">The rows worth showing.</param>
/// <param name="UncomparableNames">Programs winget offers an update for but whose installed version cannot be judged, named so they are neither listed nor called current.</param>
public sealed record PackageUpdateScan(IReadOnlyList<UpdateItem> Items, IReadOnlyList<string> UncomparableNames);

/// <summary>Building, merging and selecting the update rows.</summary>
public static class UpdateList
{
    /// <summary>The store page of a package id, which the Store row's button opens.</summary>
    public static string StorePageFor(string packageId) => $"https://apps.microsoft.com/detail/{packageId.ToLowerInvariant()}";

    /// <summary>
    /// Turns what winget reports into rows a person can act on. A row survives only when winget offers a real version (not "latest"
    /// or "Unknown"), the package id is safe to put in a command and is not ignored, the program is not a Store install claimed
    /// through winget, and the newer version really is newer than the version the program reports (<paramref name="apps"/>, matched
    /// by package id) or else the one in the list, so a program that updated itself is not offered the update again.
    /// </summary>
    public static PackageUpdateScan FromPackages(IEnumerable<PackageEntry> outdated, IEnumerable<InstalledApp> apps,
        IEnumerable<string>? ignoredIds = null)
    {
        var ignored = new HashSet<string>(ignoredIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var appsById = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            if (app.PackageId.Length > 0) appsById.TryAdd(app.PackageId, app);
        }

        List<UpdateItem> items = [];
        List<string> uncomparable = [];
        foreach (var entry in outdated)
        {
            if (!entry.IsUpdateAvailable || !PackageIds.IsValid(entry.Id) || ignored.Contains(entry.Id)) continue;
            if (AppVersions.IsUncomparable(entry.AvailableVersion)) continue;
            appsById.TryGetValue(entry.Id, out var app);
            if (app is { IsFromStore: true } && entry.Source == PackageSource.Winget) continue;

            var installed = !string.IsNullOrWhiteSpace(app?.Version) ? app!.Version : entry.InstalledVersion ?? "";
            if (AppVersions.IsUncomparable(installed))
            {
                uncomparable.Add(app?.Name ?? entry.Name);
                continue;
            }
            if (!AppVersions.IsNewer(entry.AvailableVersion, installed)) continue;

            var source = entry.Source == PackageSource.MsStore ? UpdateSource.Store : UpdateSource.PackageManager;
            items.Add(new UpdateItem(
                UpdateItem.RowId(source, entry.Id),
                source,
                string.IsNullOrWhiteSpace(app?.Name) ? entry.Name : app!.Name,
                installed,
                AppVersions.Core(entry.AvailableVersion),
                entry.Id,
                string.IsNullOrEmpty(app?.Path) ? null : app!.Path,
                source == UpdateSource.Store ? StorePageFor(entry.Id) : null));
        }
        return new PackageUpdateScan(items, uncomparable.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>The names of programs a check could not settle (their path is not among the answered ones), each once, in natural order.</summary>
    public static IReadOnlyList<string> UncheckedAppNames(IEnumerable<InstalledApp> apps, IReadOnlySet<string> checkedPaths)
    {
        var names = apps.Where(app => !checkedPaths.Contains(app.Path)).Select(app => app.Name).Distinct().ToList();
        names.Sort(NaturalCompare);
        return names;
    }

    /// <summary>"App 2" before "App 10", without case, as the system's natural file sort puts them.</summary>
    public static int NaturalCompare(string? left, string? right)
    {
        var a = left ?? "";
        var b = right ?? "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var startA = i;
                var startB = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var numberA = a[startA..i].TrimStart('0');
                var numberB = b[startB..j].TrimStart('0');
                if (numberA.Length != numberB.Length) return numberA.Length < numberB.Length ? -1 : 1;
                var compared = string.CompareOrdinal(numberA, numberB);
                if (compared != 0) return Math.Sign(compared);
            }
            else
            {
                var compared = string.Compare(a[i].ToString(), b[j].ToString(), CultureInfo.InvariantCulture, CompareOptions.IgnoreCase);
                if (compared != 0) return Math.Sign(compared);
                i++;
                j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    /// <summary>
    /// One list for the panel: the first row for each id, what can be updated on the spot first, then store findings, then online
    /// ones, each group alphabetical without case.
    /// </summary>
    public static IReadOnlyList<UpdateItem> Merged(params IEnumerable<UpdateItem>[] groups)
    {
        var seen = new HashSet<string>();
        return groups
            .SelectMany(group => group)
            .Where(item => seen.Add(item.Id))
            .OrderBy(item => item.Source.SortOrder())
            .ThenBy(item => item.Name, StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true))
            .ToList();
    }

    /// <summary>The package ids of the rows the person ticked that winget can update, in list order.</summary>
    public static IReadOnlyList<string> PackageIdsIn(IEnumerable<UpdateItem> items, IReadOnlySet<string> selection) =>
        items.Where(item => selection.Contains(item.Id) && item.CanInstallInPlace).Select(item => item.PackageId!).ToList();

    /// <summary>Whether any ticked row is a store row.</summary>
    public static bool HasStoreSelection(IEnumerable<UpdateItem> items, IReadOnlySet<string> selection) =>
        items.Any(item => selection.Contains(item.Id) && item.Source == UpdateSource.Store);

    /// <summary>
    /// The page a store hand-off can land on: with exactly one store row ticked, its own page (where the row's button goes); with
    /// several or none there is no such page and the hand-off falls back to the updates page.
    /// </summary>
    public static string? SingleStorePage(IEnumerable<UpdateItem> items, IReadOnlySet<string> selection)
    {
        var store = items.Where(item => selection.Contains(item.Id) && item.Source == UpdateSource.Store).ToList();
        return store.Count == 1 ? store[0].StorePage : null;
    }

    /// <summary>
    /// The selection kept honest against a list that just changed: rows that are gone drop out, rows that appeared (not in
    /// <paramref name="knownIds"/>) arrive ticked, which is what "update everything" expects, and rows that cannot be selected never are.
    /// </summary>
    public static IReadOnlySet<string> ReconciledSelection(IEnumerable<string> previous, IEnumerable<string> knownIds, IEnumerable<UpdateItem> items)
    {
        var selectable = items.Where(item => item.IsSelectable).ToList();
        var selectableIds = selectable.Select(item => item.Id).ToHashSet();
        var next = previous.Where(selectableIds.Contains).ToHashSet();
        var known = knownIds.ToHashSet();
        foreach (var item in selectable)
        {
            if (!known.Contains(item.Id)) next.Add(item.Id);
        }
        return next;
    }
}
