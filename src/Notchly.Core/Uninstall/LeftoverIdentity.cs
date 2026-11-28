// SPDX-License-Identifier: GPL-3.0-or-later
// Port of UninstallerSupport.Identity, identity(...), technicalIdentity, sharedDataIsExclusive and exclusiveBundleIDs from upstream
// Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift. Windows changes: bundle identifiers, team IDs and app groups become
// the exact identifiers a Windows program carries (MSI product code, package family name, a GUID registry key name), plus the
// publisher as a vendor token. Display names stay name tokens (display name variants, install folder name, a non-GUID registry key
// name, the last component of a package family's name). A vendor folder alone is never claimed because other programs of that vendor
// share it, unless no other installed program shares the vendor (ExclusiveVendorTokens); a "Vendor\App" nesting is a vendor+app match.
using System.Text.RegularExpressions;

namespace Notchly.Core.Uninstall;

/// <summary>
/// Tokens that identify one selected program. Exact identifiers stay exact; display names are compared after stripping punctuation so
/// "App Name" and "AppName.json" can meet without turning the name into a path.
/// </summary>
/// <param name="ExactIds">Product codes, package family names and GUID key names: evidence that a folder belongs to this program.</param>
/// <param name="NameTokens">Normalised name tokens (at least three characters, never a role word).</param>
/// <param name="VendorTokens">Normalised publisher tokens, used to confirm a "Vendor\App" nesting.</param>
/// <param name="PrimaryOwner">The id a hit is credited to when only a name matched (the product code, family name, key name or display name); null when the program may not claim shared data.</param>
/// <param name="ExclusiveVendorTokens">The vendor tokens no other installed program shares; only these may match a vendor folder on its own.</param>
public sealed record LeftoverIdentity(
    IReadOnlySet<string> ExactIds,
    IReadOnlySet<string> NameTokens,
    IReadOnlySet<string> VendorTokens,
    string? PrimaryOwner = null,
    IReadOnlySet<string>? ExclusiveVendorTokens = null)
{
    private static readonly Regex CorporateWords = new(
        @"\b(inc|incorporated|llc|ltd|limited|corp|corporation|co|company|gmbh|ag|sa|bv|plc|software|technologies|technology|foundation|project|team|group|the)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>An identity that claims nothing.</summary>
    public static LeftoverIdentity Empty { get; } = new(Set(), Set(), Set());

    /// <summary>The exclusive vendor tokens, never null.</summary>
    public IReadOnlySet<string> ExclusiveVendors => ExclusiveVendorTokens ?? Set();

    /// <summary>This identity's exact identifiers only: sensitive roots accept technical ownership and never a display name.</summary>
    public LeftoverIdentity Technical() => new(ExactIds, Set(), Set(), PrimaryOwner);


    /// <summary>
    /// The tokens of a program. Names come from the display name, the install folder name, a non-GUID key name and the package's name;
    /// the last component of a package family's name joins them when it is long enough.
    /// </summary>
    public static LeftoverIdentity Build(InstalledProgram program, IEnumerable<string>? extraNames = null)
    {
        var exact = Set();
        AddExact(exact, program.ProductCode);
        AddExact(exact, program.PackageFamilyName);
        if (UninstallNames.LooksLikeGuid(program.SubKeyName)) AddExact(exact, program.SubKeyName);

        var keyName = UninstallNames.LooksLikeGuid(program.SubKeyName) ? null : program.SubKeyName;
        var installFolder = string.IsNullOrWhiteSpace(program.InstallLocation) ? null : RemovalPaths.LastComponent(program.InstallLocation);
        var names = UninstallNames.DisplayNames(program.DisplayName, installFolder, keyName, null);
        if (extraNames is not null) names.AddRange(extraNames.Where(n => !string.IsNullOrWhiteSpace(n)));

        var primary = FirstNonEmpty(program.ProductCode, program.PackageFamilyName, program.SubKeyName, program.DisplayName);
        return Create(primary, exact, names, VendorTokensOf(program.Publisher), program.PackageFamilyName);
    }

    /// <summary>
    /// Builds an identity from its parts (upstream's <c>identity(primaryBundleID:bundleIDs:displayNames:teamIDs:groupIDs:)</c>).
    /// </summary>
    /// <param name="primaryOwner">The id a name-only hit is credited to.</param>
    /// <param name="exactIds">Exact identifiers.</param>
    /// <param name="displayNames">Names to tokenise.</param>
    /// <param name="vendorTokens">Normalised vendor tokens.</param>
    /// <param name="packageFamilyName">When set, the last component of its name part (before the underscore) joins the tokens.</param>
    public static LeftoverIdentity Create(
        string? primaryOwner,
        IEnumerable<string> exactIds,
        IEnumerable<string> displayNames,
        IEnumerable<string>? vendorTokens = null,
        string? packageFamilyName = null)
    {
        var names = Set();
        foreach (var name in displayNames)
        {
            var token = UninstallNames.NormalizedToken(name);
            if (UninstallNames.IsUsableToken(token)) names.Add(token);
            var withoutVersion = UninstallNames.NormalizedToken(UninstallNames.NameWithoutTrailingVersion(name));
            if (UninstallNames.IsUsableToken(withoutVersion)) names.Add(withoutVersion);
        }
        if (!string.IsNullOrWhiteSpace(packageFamilyName))
        {
            var namePart = packageFamilyName.Split('_')[0];
            var last = namePart.Split('.').LastOrDefault() ?? "";
            var token = UninstallNames.NormalizedToken(last);
            if (UninstallNames.IsUsableToken(token, 4)) names.Add(token);
        }
        var vendors = Set();
        foreach (var vendor in vendorTokens ?? []) if (UninstallNames.IsUsableToken(vendor)) vendors.Add(vendor);
        var exact = Set();
        foreach (var id in exactIds) AddExact(exact, id);
        return new LeftoverIdentity(exact, names, vendors, string.IsNullOrWhiteSpace(primaryOwner) ? null : primaryOwner);
    }

    /// <summary>Normalised vendor tokens of a publisher: "Contoso Software, Inc." reads "contoso".</summary>
    public static List<string> VendorTokensOf(string? publisher)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(publisher)) return result;
        var cleaned = CorporateWords.Replace(publisher, " ");
        var whole = UninstallNames.NormalizedToken(cleaned);
        if (UninstallNames.IsUsableToken(whole)) result.Add(whole);
        return result;
    }

    /// <summary>
    /// Narrows the identity to what this program alone may claim. When another installed program shares the primary owner, nothing is claimed
    /// (upstream: <c>mayClaimSharedData</c> false leaves no exclusive identifiers, so a display-name match has no owner and is dropped).
    /// Otherwise the exact ids another program also carries are dropped, and the vendor tokens nobody else shares become exclusive.
    /// </summary>
    /// <param name="selectedPath">The selected program's install location, or its identity key when it has none.</param>
    /// <param name="known">Every installed program's ids, from <see cref="KnownProgram.Expand"/>.</param>
    public LeftoverIdentity RestrictToExclusive(string selectedPath, IReadOnlyList<KnownProgram> known)
    {
        if (PrimaryOwner is not null && !SharedData.IsExclusive(selectedPath, PrimaryOwner, known))
        {
            return new LeftoverIdentity(Set(), NameTokens, VendorTokens, null);
        }
        var exact = SharedData.ExclusiveIds(ExactIds, selectedPath, known);
        var exclusiveVendors = Set();
        foreach (var vendor in VendorTokens)
        {
            if (SharedData.IsExclusive(selectedPath, KnownProgram.VendorPrefix + vendor, known)) exclusiveVendors.Add(vendor);
        }
        return new LeftoverIdentity(exact, NameTokens, VendorTokens, PrimaryOwner, exclusiveVendors);
    }

    private static void AddExact(HashSet<string> set, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id)) set.Add(id.Trim());
    }

    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    internal static HashSet<string> Set() => new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One identifier an installed program carries, with the place the program lives (upstream's (url, bundleID) pairs).</summary>
public readonly record struct KnownProgram(string Path, string Id)
{
    /// <summary>Vendor ids are kept apart from exact ids by this prefix.</summary>
    public const string VendorPrefix = "vendor:";

    /// <summary>Every id of a program, one pair each: its exact identifiers, its owner id and its vendor tokens.</summary>
    public static IEnumerable<KnownProgram> Expand(InstalledProgram program)
    {
        var path = !string.IsNullOrWhiteSpace(program.InstallLocation) ? program.InstallLocation! : program.IdentityKey ?? program.Id;
        var identity = LeftoverIdentity.Build(program);
        var ids = new HashSet<string>(identity.ExactIds, StringComparer.OrdinalIgnoreCase);
        if (identity.PrimaryOwner is not null) ids.Add(identity.PrimaryOwner);
        foreach (var id in ids) yield return new KnownProgram(path, id);
        foreach (var vendor in identity.VendorTokens) yield return new KnownProgram(path, VendorPrefix + vendor);
    }

    /// <summary>The pairs of every program in a list.</summary>
    public static List<KnownProgram> ExpandAll(IEnumerable<InstalledProgram> programs) => programs.SelectMany(Expand).ToList();
}

/// <summary>Whether data named by an identifier belongs to the selected program alone.</summary>
public static class SharedData
{
    /// <summary>
    /// Shared data is eligible only when no other installed program, one that does not live inside the selected program's folder, owns the
    /// same identifier. Ids compare case-insensitively and a GUID compares with or without its braces.
    /// </summary>
    public static bool IsExclusive(string selectedPath, string id, IReadOnlyList<KnownProgram> known)
    {
        var key = UninstallNames.IdKey(id);
        return !known.Any(other =>
            UninstallNames.IdKey(other.Id) == key
            && !RemovalPaths.AreSame(other.Path, selectedPath)
            && !RemovalPaths.IsInside(other.Path, selectedPath));
    }

    /// <summary>The candidates no other installed program owns.</summary>
    public static HashSet<string> ExclusiveIds(IEnumerable<string> candidates, string selectedPath, IReadOnlyList<KnownProgram> known)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in candidates)
        {
            if (IsExclusive(selectedPath, id, known)) result.Add(id);
        }
        return result;
    }

    /// <summary>Whether a program lives in a folder removal may trust to claim shared data (not a download copy): inside one of the trusted install roots.</summary>
    public static bool IsInTrustedInstallRoot(string? path, IEnumerable<string> trustedRoots) =>
        trustedRoots.Any(root => RemovalPaths.IsInside(path, root));
}
