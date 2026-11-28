// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the intent of HomebrewOwnershipSupport.packageManagingApplication and HomebrewCaskRecord from upstream
// Sources/Vorssaint/Services/Homebrew/HomebrewSupport.swift (tests: Tests/HomebrewOwnershipTests.swift): decide whether the package
// manager owns an installed program before the uninstaller reaches for a package command, with the same caution: "a same-named copy
// elsewhere must never make an unrelated package eligible for a destructive command" and "a missing target or multiple owners cannot
// authorize either a package command or ordinary removal".
// Windows changes: upstream compared the exact .app path a cask declares; here the program's facts (display name, publisher,
// version, install location, product code, package family name) are matched against winget's installed list. The exact evidence is
// a product code or a package family name (MSIX); without either, the normalised name AND publisher must both match. Upstream's
// three answers (a package, no package, unavailable) are Managed, Unmanaged and Unverifiable. Same-named records that contradict
// the program on a hard identity (another product code, another family, another install folder) are different programs and stay out;
// a same-named record that cannot be told apart from the program (no publisher to compare, or two equal candidates) is Unverifiable,
// never a guess. The version is not compared: an outdated install is still the same install.
using System.Text;
using System.Text.RegularExpressions;

namespace Notchly.Core.Packages;

/// <summary>What the Windows uninstall registry (or the package store) says about one installed program.</summary>
public sealed record InstalledProgramFacts(
    string DisplayName,
    string? Publisher = null,
    string? Version = null,
    string? InstallLocation = null,
    string? ProductCode = null,
    string? PackageFamilyName = null);

/// <summary>
/// One row of winget's installed list that winget manages (it has a source), with the identities it knows for it. The product code
/// and family name come from winget's correlation with the installer; either may be missing.
/// </summary>
public sealed record WingetInstalledRecord(
    string Id,
    string Name,
    string? Publisher = null,
    string? Version = null,
    PackageSource Source = PackageSource.Winget,
    string? ProductCode = null,
    string? PackageFamilyName = null,
    string? InstallLocation = null)
{
    /// <summary>The record for an installed entry of the list, carrying the identities winget printed for it.</summary>
    public static WingetInstalledRecord From(PackageEntry entry, string? productCode = null, string? packageFamilyName = null,
        string? installLocation = null) =>
        new(entry.Id, entry.Name, entry.Publisher, entry.InstalledVersion, entry.Source, productCode, packageFamilyName, installLocation);
}

/// <summary>The three answers of an ownership check.</summary>
public enum OwnershipVerdict
{
    /// <summary>Winget manages this program: the package can be uninstalled with its id.</summary>
    Managed,

    /// <summary>Nothing in winget's list is this program: ordinary removal applies.</summary>
    Unmanaged,

    /// <summary>It cannot be settled safely: neither a package command nor ordinary removal may be authorised.</summary>
    Unverifiable,
}

/// <summary>What the decision rested on.</summary>
public enum OwnershipEvidence { None, ProductCode, PackageFamilyName, NameAndPublisher, Ambiguous, WeakNameMatch }

/// <summary>The outcome of <see cref="PackageOwnership.Decide"/>.</summary>
/// <param name="Verdict">Managed, Unmanaged or Unverifiable.</param>
/// <param name="PackageId">The winget id; set only when Managed.</param>
/// <param name="Source">The source of that package; set only when Managed.</param>
/// <param name="Evidence">The match that settled it (Ambiguous or WeakNameMatch for an Unverifiable answer).</param>
public sealed record OwnershipDecision(OwnershipVerdict Verdict, string? PackageId, PackageSource? Source, OwnershipEvidence Evidence)
{
    /// <summary>Whether a package command may act on the program.</summary>
    public bool IsManaged => Verdict == OwnershipVerdict.Managed;

    /// <summary>Whether ordinary removal is allowed (the program is known to be independent of winget).</summary>
    public bool AllowsOrdinaryRemoval => Verdict == OwnershipVerdict.Unmanaged;

    internal static OwnershipDecision Managed(WingetInstalledRecord record, OwnershipEvidence evidence) =>
        new(OwnershipVerdict.Managed, record.Id, record.Source, evidence);

    internal static OwnershipDecision Unmanaged { get; } = new(OwnershipVerdict.Unmanaged, null, null, OwnershipEvidence.None);

    internal static OwnershipDecision Unverifiable(OwnershipEvidence evidence) => new(OwnershipVerdict.Unverifiable, null, null, evidence);
}

/// <summary>Decides whether winget manages an installed program.</summary>
public static partial class PackageOwnership
{
    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\b(?:x64|x86|amd64|arm64|win64|win32|64\s*-?\s*bit|32\s*-?\s*bit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Architecture();

    [GeneratedRegex(@"\bv?\d+(?:\.\d+)+\b|\bversion\s+\d+\S*", RegexOptions.IgnoreCase)]
    private static partial Regex VersionText();

    private static readonly string[] CompanyWords =
    [
        "inc", "incorporated", "llc", "ltd", "limited", "corp", "corporation", "co", "company", "gmbh", "ag", "sa", "sarl", "bv",
        "oy", "ab", "plc", "pty", "lp", "llp", "kg", "srl", "spa",
    ];

    /// <summary>
    /// Whether winget manages <paramref name="program"/>, from winget's managed <paramref name="installed"/> records.
    /// 1. Exact: a product code or a package family name equal to one of the records. One owner wins (Managed); several different
    ///    owners are Unverifiable.
    /// 2. Otherwise a record whose normalised name and publisher both equal the program's, once records that contradict it (another
    ///    product code, family or install folder) are set aside. One such record is Managed; several are Unverifiable.
    /// 3. A record with only the same name, which cannot be compared on publisher (either side unknown), is Unverifiable.
    /// 4. Anything else, including a same-named record with a different publisher, is Unmanaged.
    /// A record with an unusable id (the ARP\ and MSIX\ ids winget prints for programs it does not manage) never counts as an owner.
    /// </summary>
    public static OwnershipDecision Decide(InstalledProgramFacts program, IEnumerable<WingetInstalledRecord> installed)
    {
        var records = installed.Where(record => PackageIds.IsValid(record.Id)).ToList();

        var programCode = NormalizeProductCode(program.ProductCode);
        var programFamily = NormalizeFamily(program.PackageFamilyName);

        if (programCode.Length > 0)
        {
            var owners = Distinct(records.Where(record => NormalizeProductCode(record.ProductCode) == programCode));
            if (owners.Count == 1) return OwnershipDecision.Managed(owners[0], OwnershipEvidence.ProductCode);
            if (owners.Count > 1) return OwnershipDecision.Unverifiable(OwnershipEvidence.Ambiguous);
        }
        if (programFamily.Length > 0)
        {
            var owners = Distinct(records.Where(record => NormalizeFamily(record.PackageFamilyName) == programFamily));
            if (owners.Count == 1) return OwnershipDecision.Managed(owners[0], OwnershipEvidence.PackageFamilyName);
            if (owners.Count > 1) return OwnershipDecision.Unverifiable(OwnershipEvidence.Ambiguous);
        }

        var name = NormalizeName(program.DisplayName);
        if (name.Length == 0) return OwnershipDecision.Unmanaged;
        var publisher = NormalizePublisher(program.Publisher);
        var location = NormalizeLocation(program.InstallLocation);

        var named = records
            .Where(record => NormalizeName(record.Name) == name)
            .Where(record => !Contradicts(record, programCode, programFamily, location))
            .ToList();
        if (named.Count == 0) return OwnershipDecision.Unmanaged;

        var comparable = named.Where(record => publisher.Length > 0 && NormalizePublisher(record.Publisher).Length > 0).ToList();
        var matches = Distinct(comparable.Where(record => NormalizePublisher(record.Publisher) == publisher));
        if (matches.Count == 1) return OwnershipDecision.Managed(matches[0], OwnershipEvidence.NameAndPublisher);
        if (matches.Count > 1) return OwnershipDecision.Unverifiable(OwnershipEvidence.Ambiguous);

        // The same name with a different publisher is a different program; the same name where the publisher cannot be compared
        // is not something to guess about.
        var uncomparable = named.Count(record => publisher.Length == 0 || NormalizePublisher(record.Publisher).Length == 0);
        return uncomparable > 0
            ? OwnershipDecision.Unverifiable(OwnershipEvidence.WeakNameMatch)
            : OwnershipDecision.Unmanaged;
    }

    private static List<WingetInstalledRecord> Distinct(IEnumerable<WingetInstalledRecord> records) =>
        records
            .GroupBy(record => (record.Source, Id: record.Id.ToLowerInvariant()))
            .Select(group => group.First())
            .ToList();

    // Another hard identity or another folder means a different program that merely shares a name.
    private static bool Contradicts(WingetInstalledRecord record, string programCode, string programFamily, string programLocation)
    {
        var code = NormalizeProductCode(record.ProductCode);
        if (programCode.Length > 0 && code.Length > 0 && code != programCode) return true;
        var family = NormalizeFamily(record.PackageFamilyName);
        if (programFamily.Length > 0 && family.Length > 0 && family != programFamily) return true;
        var location = NormalizeLocation(record.InstallLocation);
        return programLocation.Length > 0 && location.Length > 0 && location != programLocation;
    }

    /// <summary>
    /// A product code in comparable form: trimmed, upper case, a GUID without its braces ("{ABC...}" and "abc..." are equal); other
    /// codes (an installer's key such as "Git_is1") keep their text.
    /// </summary>
    public static string NormalizeProductCode(string? code)
    {
        var value = (code ?? "").Trim();
        if (value.Length >= 2 && value[0] == '{' && value[^1] == '}') value = value[1..^1];
        return value.ToUpperInvariant();
    }

    /// <summary>A package family name in comparable form (they are case-insensitive).</summary>
    public static string NormalizeFamily(string? family) => (family ?? "").Trim().ToLowerInvariant();

    /// <summary>
    /// A display name reduced to what identifies it: lower case, without bracketed notes ("(x64 en-US)"), architecture words, version
    /// numbers, the marks (TM) (R) and punctuation, with "+" and "#" kept as letters ("Notepad++" is not "Notepad"). "7-Zip 23.01
    /// (x64)" and "7-Zip" normalise alike.
    /// </summary>
    public static string NormalizeName(string? name)
    {
        var text = Marks(name).Normalize(NormalizationForm.FormKC);
        text = Bracketed().Replace(text, " ");
        text = Architecture().Replace(text, " ");
        text = VersionText().Replace(text, " ");
        return Squash(text);
    }

    /// <summary>A publisher reduced the same way, also without company suffixes ("Mozilla Corporation" is "Mozilla") and a leading "The".</summary>
    public static string NormalizePublisher(string? publisher)
    {
        var text = Bracketed().Replace(Marks(publisher).Normalize(NormalizationForm.FormKC), " ");
        var words = Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{N}+#]+").Where(word => word.Length > 0).ToList();
        if (words.Count > 1 && words[0] == "the") words.RemoveAt(0);
        while (words.Count > 1 && CompanyWords.Contains(words[^1])) words.RemoveAt(words.Count - 1);
        return string.Concat(words);
    }

    /// <summary>An install folder in comparable form: slashes unified, no trailing separator, lower case.</summary>
    public static string NormalizeLocation(string? location)
    {
        var value = (location ?? "").Trim().Replace('/', '\\').TrimEnd('\\');
        return value.ToLowerInvariant();
    }

    // The trademark signs go first: compatibility normalisation would turn the trademark sign into the letters "TM".
    private static string Marks(string? text) =>
        (text ?? "").Replace("™", "").Replace("®", "").Replace("©", "");

    private static string Squash(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.ToLowerInvariant())
        {
            switch (character)
            {
                case '+': builder.Append("plus"); break;
                case '#': builder.Append("sharp"); break;
                default:
                    if (char.IsLetterOrDigit(character)) builder.Append(character);
                    break;
            }
        }
        return builder.ToString();
    }

    /// <summary>
    /// The product code and package family name that a winget id already spells out for a program winget does not manage:
    /// "ARP\Machine\X64\{GUID}" and "ARP\User\X64\Git_is1" carry the registry key, "MSIX\Name_1.0.0.0_x64__8wekyb3d8bbwe" carries
    /// the family. Null for an id that is neither.
    /// </summary>
    public static (string? ProductCode, string? PackageFamilyName)? IdentitiesInUnmanagedId(string? id)
    {
        var value = (id ?? "").Trim();
        if (value.StartsWith("ARP\\", StringComparison.OrdinalIgnoreCase))
        {
            var key = value[(value.LastIndexOf('\\') + 1)..];
            return key.Length == 0 ? null : (key, null);
        }
        if (value.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase))
        {
            var package = value[5..];
            var marker = package.IndexOf("__", StringComparison.Ordinal);
            if (marker < 0) return null;
            var publisherId = package[(marker + 2)..];
            var head = package[..marker];
            var parts = head.Split('_');
            if (parts.Length < 3 || publisherId.Length == 0) return null;
            return (null, $"{string.Join('_', parts[..^2])}_{publisherId}");
        }
        return null;
    }
}
