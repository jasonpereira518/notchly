// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the matching half of upstream Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift: LeftoverMatch, DirListing, Hit,
// leftoverMatch, matchingGroupID (dropped), leftoverEntryMatches, containerMetadataMatches, ownerBundleID and leftoverHitRecords, plus
// the pure half of AppUninstaller.appendMatches / appendHit (which hits become candidates). Identifiers are never concatenated into
// a path: names are only compared against listings that already exist, and a hit's path is the listed name.
// Windows changes: upstream's "exact" (bundle identifier, signed group or team-prefixed identifier) is an exact product code or
// package family name; upstream's "related" splits into VendorApp (a "Vendor\App" nesting under the publisher's folder, or a vendor
// folder no other program shares) and NameToken (a normalised name token); suffixes are Windows ones (.lnk, .json, .ini ...); the
// team, group and ByHost rules have no Windows counterpart; Spotlight is not used (the App lists real folders and registry names).
// A listed name that is not a folder (a Run key value, a scheduled task, a registry subkey) is matched by the same code.
using System.Text.RegularExpressions;

namespace Notchly.Core.Uninstall;

/// <summary>How sure a listed name is to belong to the selected program.</summary>
public enum LeftoverMatch
{
    /// <summary>Not related.</summary>
    None,
    /// <summary>The name is the program's own product code or package family name. The only evidence that starts checked.</summary>
    Exact,
    /// <summary>A "Vendor\App" nesting under the publisher's folder, or a vendor folder no other installed program shares. Starts unchecked.</summary>
    VendorApp,
    /// <summary>Related by a normalised name token (or an identifier prefix). Starts unchecked.</summary>
    NameToken,
}

/// <summary>One entry of a listing: a name, what lies below it, and optionally the identifier its own metadata names.</summary>
/// <param name="Name">The entry's name as listed (a folder, a file, a registry subkey, a Run value or a task name).</param>
/// <param name="Children">Entries below it, listed only as deep as the search folder asks.</param>
/// <param name="OwnerId">An identifier the entry's own metadata names (upstream's bundle identifier of a plugin), when the App read one.</param>
public sealed record DirEntry(string Name, IReadOnlyList<DirEntry>? Children = null, string? OwnerId = null)
{
    /// <summary>The children, never null.</summary>
    public IReadOnlyList<DirEntry> Below => Children ?? [];
}

/// <summary>What the App listed at one search folder root.</summary>
/// <param name="Root">The root that was listed (a folder path or a registry key path).</param>
/// <param name="Entries">Its entries, hidden names and links already left out by the App.</param>
public sealed record DirListing(string Root, IReadOnlyList<DirEntry> Entries);

/// <summary>A match inside one listing: the relative path with "/" separators, how sure it is, and the identifier evidence that was read.</summary>
public sealed record Hit(string Path, LeftoverMatch Confidence, string? OwnerId);

public static class LeftoverMatching
{
    private static readonly string[] LeftoverSuffixes =
    [
        ".lnk", ".json", ".xml", ".ini", ".cfg", ".config", ".settings", ".log", ".dat", ".db", ".sqlite", ".bak", ".tmp",
        ".url", ".reg", ".exe", ".dmp", ".yml", ".yaml", ".toml", ".txt", ".etl", ".ico",
    ];

    private static readonly Regex CrashDatePattern = new(@"(_|-)\d{4}-\d{2}-\d{2}", RegexOptions.CultureInvariant);
    private static readonly Regex DumpPattern = new(@"\.dmp$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PackageFamilyShape = new(@"^[A-Za-z0-9][A-Za-z0-9.\-]*_[a-z0-9]{13}$", RegexOptions.CultureInvariant);

    /// <summary>The name without one known payload extension (".lnk", ".json" ...), in any letter case.</summary>
    public static string StripKnownSuffix(string rawName)
    {
        foreach (var suffix in LeftoverSuffixes)
        {
            if (rawName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return rawName[..^suffix.Length];
        }
        return rawName;
    }

    /// <summary>
    /// How sure one listed name is to belong to the identity. A hidden name, a "..", or a separator never matches. Exact identifiers come
    /// first, then an identifier prefix, then name tokens, then (in a crash dump folder) the dump's name prefix, then a name that starts with
    /// a long token, and last a vendor folder nobody else shares.
    /// </summary>
    public static LeftoverMatch Match(string rawName, LeftoverIdentity identity, bool crashReporter = false)
    {
        if (rawName.StartsWith('.') || rawName.Contains("..") || rawName.Contains('/') || rawName.Contains('\\')) return LeftoverMatch.None;
        var stripped = StripKnownSuffix(rawName);
        var rawKey = UninstallNames.IdKey(rawName);
        var strippedKey = UninstallNames.IdKey(stripped);
        foreach (var id in identity.ExactIds)
        {
            var key = UninstallNames.IdKey(id);
            if (strippedKey == key || rawKey == key) return LeftoverMatch.Exact;
        }
        if (crashReporter && identity.ExactIds.Any(id => rawName.StartsWith(id, StringComparison.OrdinalIgnoreCase))) return LeftoverMatch.Exact;
        foreach (var id in identity.ExactIds)
        {
            var key = UninstallNames.IdKey(id);
            if (strippedKey.StartsWith(key + ".", StringComparison.Ordinal) || rawKey.StartsWith(key + ".", StringComparison.Ordinal)) return LeftoverMatch.NameToken;
        }
        var normalizedStripped = UninstallNames.NormalizedToken(stripped);
        if (normalizedStripped.Length >= 3 && identity.NameTokens.Contains(normalizedStripped)) return LeftoverMatch.NameToken;
        var normalizedRaw = UninstallNames.NormalizedToken(rawName);
        if (normalizedRaw.Length >= 3 && identity.NameTokens.Contains(normalizedRaw)) return LeftoverMatch.NameToken;
        if (crashReporter)
        {
            var prefix = rawName.Split(['_', '-', '.']).FirstOrDefault() ?? "";
            var prefixToken = UninstallNames.NormalizedToken(prefix);
            if (prefixToken.Length >= 3 && identity.NameTokens.Contains(prefixToken)) return LeftoverMatch.NameToken;
        }
        // A dotted identifier is never claimed by a display-name fragment: Contoso.Editor2_abc must not follow from uninstalling Editor.
        // Crash dumps are handled only in dump folders, by prefix.
        var looksLikeIdentifier = UninstallNames.LooksLikeIdentifier(stripped) || UninstallNames.LooksLikeIdentifier(rawName);
        var looksLikeCrashDump = CrashDatePattern.IsMatch(rawName) || DumpPattern.IsMatch(rawName);
        if (!looksLikeIdentifier && !looksLikeCrashDump)
        {
            foreach (var token in identity.NameTokens)
            {
                if (token.Length >= 5 && (normalizedStripped.StartsWith(token, StringComparison.Ordinal) || normalizedRaw.StartsWith(token, StringComparison.Ordinal)))
                {
                    return LeftoverMatch.NameToken;
                }
            }
        }
        if (normalizedStripped.Length >= 3 && identity.ExclusiveVendors.Contains(normalizedStripped)) return LeftoverMatch.VendorApp;
        return LeftoverMatch.None;
    }

    /// <summary>Whether a name matches at all.</summary>
    public static bool EntryMatches(string rawName, LeftoverIdentity identity, bool crashReporter = false) =>
        Match(rawName, identity, crashReporter) != LeftoverMatch.None;

    /// <summary>
    /// The identifier an entry's own metadata names (a package's family name in a package data folder, a product code): the exact match
    /// when the identifier itself matches, else the identifier read out of the entry name.
    /// </summary>
    public static LeftoverMatch ContainerMetadataMatches(string identifier, LeftoverIdentity identity)
    {
        var match = Match(identifier, identity);
        if (match != LeftoverMatch.None) return match;
        return OwnerIdCandidate(identifier) is { } owner ? Match(owner, identity) : LeftoverMatch.None;
    }

    /// <summary>
    /// The identifier an entry name carries: a product code (a GUID, braces optional) or a package family name, once a known extension is
    /// dropped. Null when the name does not clearly belong to one identifier.
    /// </summary>
    public static string? OwnerIdCandidate(string entryName)
    {
        var name = StripKnownSuffix(entryName.Trim());
        if (UninstallNames.LooksLikeGuid(name)) return name;
        return PackageFamilyShape.IsMatch(name) ? name : null;
    }

    /// <summary>
    /// The most specific owned identifier that claims this entry, or the primary owner when only a name matched. Null when the entry is not
    /// this program's, or when the program may not claim shared data (no exact ids, no owner).
    /// </summary>
    public static string? OwnerId(string entry, LeftoverIdentity identity, bool crashReporter = false)
    {
        foreach (var id in identity.ExactIds.OrderByDescending(i => i.Length).ThenBy(i => i, StringComparer.Ordinal))
        {
            var single = new LeftoverIdentity(Set(id), Set(), Set());
            if (EntryMatches(entry, single, crashReporter)) return id;
        }
        if (!EntryMatches(entry, identity, crashReporter)) return null;
        return identity.ExactIds.OrderBy(i => i.Length).ThenBy(i => i, StringComparer.Ordinal).FirstOrDefault() ?? identity.PrimaryOwner;
    }

    /// <summary>
    /// Relative leftover names from one folder listing. Extra depth records "Vendor/App" when the vendor folder itself is not a match.
    /// A nesting under one of the identity's vendor folders is a vendor+app match.
    /// </summary>
    public static List<Hit> HitRecords(
        IReadOnlyList<DirEntry> listings,
        LeftoverIdentity identity,
        int extraChildDepth,
        bool crashReporter = false,
        string prefix = "")
    {
        var hits = new List<Hit>();
        foreach (var listing in listings)
        {
            var path = prefix.Length == 0 ? listing.Name : prefix + "/" + listing.Name;
            var identifierMatch = listing.OwnerId is { } ownerId ? Match(ownerId, identity, crashReporter) : LeftoverMatch.None;
            var nameMatch = Match(listing.Name, identity, crashReporter);
            var match = Combine(identifierMatch, nameMatch);
            var isVendorFolder = identity.VendorTokens.Contains(UninstallNames.NormalizedToken(listing.Name));
            if (IsRelated(match) && extraChildDepth > 0 && listing.Below.Count > 0)
            {
                var nested = HitRecords(listing.Below, identity, extraChildDepth - 1, crashReporter, path);
                if (nested.Count > 0)
                {
                    hits.AddRange(isVendorFolder ? Promote(nested) : nested);
                    continue;
                }
            }
            if (match != LeftoverMatch.None)
            {
                hits.Add(new Hit(path, match, identifierMatch == LeftoverMatch.None ? null : listing.OwnerId));
                continue;
            }
            if (extraChildDepth > 0)
            {
                var nested = HitRecords(listing.Below, identity, extraChildDepth - 1, crashReporter, path);
                hits.AddRange(isVendorFolder ? Promote(nested) : nested);
            }
        }
        return hits;
    }

    /// <summary>Whether a match is one of the optional (unchecked) kinds.</summary>
    public static bool IsRelated(LeftoverMatch match) => match is LeftoverMatch.VendorApp or LeftoverMatch.NameToken;

    private static LeftoverMatch Combine(LeftoverMatch a, LeftoverMatch b)
    {
        if (a == LeftoverMatch.Exact || b == LeftoverMatch.Exact) return LeftoverMatch.Exact;
        if (a == LeftoverMatch.VendorApp || b == LeftoverMatch.VendorApp) return LeftoverMatch.VendorApp;
        if (a == LeftoverMatch.NameToken || b == LeftoverMatch.NameToken) return LeftoverMatch.NameToken;
        return LeftoverMatch.None;
    }

    // A name token under the publisher's own folder is the vendor+app nesting.
    private static IEnumerable<Hit> Promote(List<Hit> nested) =>
        nested.Select(h => h.Confidence == LeftoverMatch.NameToken ? h with { Confidence = LeftoverMatch.VendorApp } : h);

    /// <summary>
    /// A candidate row the scan found: where it is, how it is grouped, who owns it and whether it starts checked.
    /// </summary>
    /// <param name="Path">The full path (or registry key path) of the item.</param>
    /// <param name="Category">The group it is shown under.</param>
    /// <param name="OwnerId">The identifier the item is credited to; the removal re-checks that this program still owns it exclusively.</param>
    /// <param name="EvidenceId">The identifier a name or metadata carried, when the match did not rest on the owner alone.</param>
    /// <param name="Confidence">How sure the match is.</param>
    /// <param name="Include">Whether the row starts checked.</param>
    public sealed record Candidate(string Path, LeftoverCategory Category, string? OwnerId, string? EvidenceId, LeftoverMatch Confidence, bool Include);

    /// <summary>
    /// The pure half of upstream's <c>appendMatches</c>: what one search folder's listing yields for the identity. A folder that only accepts
    /// exact identifiers (package data) uses the technical identity; name matches are allowed only where the folder allows them. A hit
    /// without an owner is dropped, as upstream does.
    /// </summary>
    public static List<Candidate> CandidatesIn(SearchFolder folder, DirListing listing, LeftoverIdentity identity)
    {
        var result = new List<Candidate>();
        if (listing.Entries.Count == 0) return result;
        var category = LeftoverCategories.For(folder.Kind);
        var matching = folder.RequiresExactOwner || !folder.AllowsNameMatches ? identity.Technical() : identity;
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in HitRecords(listing.Entries, matching, folder.ExtraChildDepth, folder.CrashReporter))
        {
            claimed.Add(hit.Path);
            var name = hit.Path[(hit.Path.LastIndexOf('/') + 1)..];
            var evidence = hit.OwnerId ?? OwnerIdCandidate(name);
            var owner = (evidence is null ? null : OwnerId(evidence, matching)) ?? OwnerId(name, matching, folder.CrashReporter) ?? matching.PrimaryOwner;
            if (owner is null) continue;
            result.Add(new Candidate(JoinPath(listing.Root, hit.Path), category, owner, evidence, hit.Confidence, LeftoverPolicy.StartsChecked(hit.Confidence)));
        }
        if (!folder.ReadsOwnerMetadata) return result;
        foreach (var entry in listing.Entries)
        {
            if (claimed.Contains(entry.Name) || entry.OwnerId is not { } identifier) continue;
            var match = ContainerMetadataMatches(identifier, matching);
            if (match == LeftoverMatch.None) continue;
            claimed.Add(entry.Name);
            var owner = OwnerId(identifier, matching) ?? OwnerId(entry.Name, matching) ?? matching.PrimaryOwner;
            if (owner is null) continue;
            result.Add(new Candidate(JoinPath(listing.Root, entry.Name), category, owner, OwnerIdCandidate(identifier) ?? identifier, match, LeftoverPolicy.StartsChecked(match)));
        }
        return result;
    }

    /// <summary>Joins a listing root and a relative hit path ("A/B") with backslashes. The identity is never part of it; only listed names are.</summary>
    public static string JoinPath(string root, string relative) =>
        root.TrimEnd('\\') + "\\" + relative.Replace('/', '\\');

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.OrdinalIgnoreCase);
}
