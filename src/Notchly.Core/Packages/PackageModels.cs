// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the model half of upstream Sources/Vorssaint/Services/Homebrew/HomebrewSupport.swift: HomebrewPackageKind, HomebrewPackage,
// HomebrewSearchResults.reconciled, HomebrewPackageOrdering.updatesFirst and HomebrewCommandBuilder.isValidToken.
// Windows changes: the package manager is winget, so cask/formula becomes PackageSource (Winget, MsStore) and a package is
// identified by its winget package identifier ("Git.Git", "9NBLGGH4NNS1") instead of a cask token. HomebrewPackageUpdate folds into
// PackageEntry.AvailableVersion/IsUpdateAvailable; popularity analytics, the dependency graph (winget reports no runtime
// dependencies) and the popularity merge in reconciled are dropped, and reconciled instead lets a search result fill the description,
// publisher and homepage an installed entry lacks. Winget identifiers compare case-insensitively, upstream tokens compared exactly.
// Everything here is plain records and strings: the App runs winget and hands the parsed rows in.
using System.Text.RegularExpressions;

namespace Notchly.Core.Packages;

/// <summary>Where a package comes from. Raw values are winget's own source names.</summary>
public enum PackageSource { Winget, MsStore }

/// <summary>Raw values and parsing for <see cref="PackageSource"/>.</summary>
public static class PackageSources
{
    /// <summary>"winget" or "msstore", the names the winget command line takes for --source.</summary>
    public static string Raw(this PackageSource source) => source == PackageSource.MsStore ? "msstore" : "winget";

    /// <summary>A source name as winget prints it; null for anything else (a blank source means winget does not manage the program).</summary>
    public static PackageSource? Parse(string? raw)
    {
        var value = (raw ?? "").Trim();
        if (value.Equals("winget", StringComparison.OrdinalIgnoreCase)) return PackageSource.Winget;
        if (value.Equals("msstore", StringComparison.OrdinalIgnoreCase)) return PackageSource.MsStore;
        return null;
    }
}

/// <summary>
/// One package as the package manager list or a search shows it. <see cref="InstalledVersion"/> is null for a package that is not
/// installed; <see cref="IsUpdateAvailable"/> says winget offers <see cref="AvailableVersion"/> as an upgrade.
/// </summary>
public sealed record PackageEntry(
    string Id,
    string Name,
    string? Publisher = null,
    string? InstalledVersion = null,
    string? AvailableVersion = null,
    PackageSource Source = PackageSource.Winget,
    string? Description = null,
    string? Homepage = null,
    bool IsUpdateAvailable = false)
{
    /// <summary>Identity across lists, source first so one id in two sources stays two packages (upstream id "kind:name").</summary>
    public string Key => $"{Source.Raw()}:{Id.ToLowerInvariant()}";

    /// <summary>Whether the package is installed.</summary>
    public bool IsInstalled => !string.IsNullOrEmpty(InstalledVersion);

    /// <summary>The version a row shows: what is installed, else what could be.</summary>
    public string? VersionText => IsInstalled ? InstalledVersion : AvailableVersion;

    /// <summary>"installed -> available" for a row with an update, the installed version alone otherwise.</summary>
    public string VersionSummary =>
        IsUpdateAvailable && !string.IsNullOrEmpty(AvailableVersion) && IsInstalled ? $"{InstalledVersion} -> {AvailableVersion}"
        : VersionText ?? "";
}

/// <summary>Search results kept honest against what is installed.</summary>
public static class SearchResults
{
    /// <summary>
    /// A result that is installed becomes the installed entry (so its version and pending update show) and keeps what the search knew
    /// and the installed entry did not; a result that is not installed loses any installed version and update it carried, which is
    /// how a row returns to "installable" after an uninstall. Order and length follow <paramref name="results"/>.
    /// </summary>
    public static IReadOnlyList<PackageEntry> Reconciled(IEnumerable<PackageEntry> results, IEnumerable<PackageEntry> installed)
    {
        var installedByKey = new Dictionary<string, PackageEntry>();
        foreach (var entry in installed) installedByKey.TryAdd(entry.Key, entry);
        var reconciled = new List<PackageEntry>();
        foreach (var result in results)
        {
            if (installedByKey.TryGetValue(result.Key, out var current))
            {
                reconciled.Add(current with
                {
                    Description = current.Description ?? result.Description,
                    Publisher = current.Publisher ?? result.Publisher,
                    Homepage = current.Homepage ?? result.Homepage,
                });
            }
            else
            {
                reconciled.Add(result with { InstalledVersion = null, IsUpdateAvailable = false });
            }
        }
        return reconciled;
    }
}

/// <summary>How the installed list is ordered.</summary>
public static class PackageOrdering
{
    /// <summary>Packages with a pending update first, each group keeping its incoming order.</summary>
    public static IReadOnlyList<PackageEntry> UpdatesFirst(IEnumerable<PackageEntry> packages)
    {
        var list = packages.ToList();
        return [.. list.Where(package => package.IsUpdateAvailable), .. list.Where(package => !package.IsUpdateAvailable)];
    }
}

/// <summary>Which strings may be handed to the winget command line as a package identifier.</summary>
public static partial class PackageIds
{
    /// <summary>Longest identifier accepted; winget's own are far shorter.</summary>
    public const int MaxLength = 128;

    // \A and \z, not ^ and $: a trailing newline must not slip through.
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._+\-]*\z")]
    private static partial Regex ValidPattern();

    /// <summary>
    /// A winget identifier ("Git.Git", "Microsoft.VCRedist.2015+.x64", "9NBLGGH4NNS1"): starts with a letter or digit, then letters,
    /// digits and . _ + -, no "..", never an option (a leading dash) and never the ARP\ or MSIX\ ids winget prints for programs it
    /// does not manage. Mirrors upstream isValidToken, which keeps option and path tricks out of a command.
    /// </summary>
    public static bool IsValid(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxLength) return false;
        if (id.Contains("..", StringComparison.Ordinal)) return false;
        return ValidPattern().IsMatch(id);
    }
}
