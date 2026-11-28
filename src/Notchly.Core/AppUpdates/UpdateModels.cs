// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the model half of upstream Sources/Vorssaint/Services/AppUpdates/AppUpdatesSupport.swift: Source, Item, InstalledApp,
// UpdateRule (and its Codable shape), decodedRules/encodedRules, checkedApps and visibleItems.
// Windows changes: the stable identity of an app is its winget package id (upstream the bundle ID), so Item.bundleID and
// Item.token become one UpdateItem.PackageId and Item.bundlePath becomes InstallPath. The sources are PackageManager (winget),
// Store (msstore, a row the person can only open, as upstream's App Store) and OnlineCatalog, which Windows never produces and which
// is kept so a persisted value and the ranking stay meaningful. Winget ids compare case-insensitively. The StoreEntry, CatalogEntry
// and publisher-feed (Sparkle) parts of upstream are not ported.
// UpdateRule JSON keeps upstream's shape with "id" in place of "bundleID": {"id": ..., "name": ..., "version": ...} (version left
// out when the rule excludes the whole app). Reading also accepts "bundleID" so a settings backup from the macOS app loads, dropping
// the reverse-DNS identifiers (com.apple.Safari) that no winget package can have. Deliberate change: reading is tolerant, a bad
// entry is skipped where upstream's synthesised decoder threw and dropped the whole list; text that is not a JSON array is still empty.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Notchly.Core.Capture;

namespace Notchly.Core.AppUpdates;

/// <summary>
/// Where a pending update comes from, which is also what the app can do about it: the package manager can install it right here,
/// the store can only be opened, and an online finding opens the installed program.
/// </summary>
public enum UpdateSource { PackageManager, Store, OnlineCatalog }

/// <summary>Raw values and ranking for <see cref="UpdateSource"/>.</summary>
public static class UpdateSources
{
    /// <summary>The stored text: "packageManager", "store" or "onlineCatalog". It prefixes the row id.</summary>
    public static string Raw(this UpdateSource source) => EnumRaw.Of(source);

    /// <summary>List order: what can be updated on the spot first (0), then the store (1), then online findings (2).</summary>
    public static int SortOrder(this UpdateSource source) => source switch
    {
        UpdateSource.PackageManager => 0,
        UpdateSource.Store => 1,
        _ => 2,
    };
}

/// <summary>One pending update, as a row.</summary>
/// <param name="Id">The row identity, "source:packageId" (see <see cref="RowId"/>).</param>
/// <param name="Source">Where it comes from.</param>
/// <param name="Name">The name as the person knows it.</param>
/// <param name="InstalledVersion">The version installed now.</param>
/// <param name="LatestVersion">The version on offer, as <see cref="AppVersions.Core"/> reads it.</param>
/// <param name="PackageId">The winget package id, stable across sources, renames and settings restores on another PC; null if unknown.</param>
/// <param name="InstallPath">Where the program is installed, when it was matched.</param>
/// <param name="StorePage">The store page, for store rows.</param>
public sealed record UpdateItem(
    string Id,
    UpdateSource Source,
    string Name,
    string InstalledVersion,
    string LatestVersion,
    string? PackageId = null,
    string? InstallPath = null,
    string? StorePage = null)
{
    /// <summary>The row id for a source and package id, as the notification dedupe and the selection use it.</summary>
    public static string RowId(UpdateSource source, string packageId) => $"{source.Raw()}:{packageId}";

    /// <summary>The package manager can install it here: a winget row with an id to name in the command.</summary>
    public bool CanInstallInPlace => Source == UpdateSource.PackageManager && !string.IsNullOrEmpty(PackageId);

    /// <summary>Whether it can be ticked for "update selected"; an online finding only opens the program.</summary>
    public bool IsSelectable => Source != UpdateSource.OnlineCatalog;

    /// <summary>"installed → latest".</summary>
    public string VersionSummary => $"{InstalledVersion} → {LatestVersion}";
}

/// <summary>An installed program as the scanner sees it.</summary>
/// <param name="Name">Display name.</param>
/// <param name="PackageId">The winget id it was matched to; empty when winget does not know it.</param>
/// <param name="Path">Install folder or executable, used to tell two copies apart.</param>
/// <param name="Version">The version it reports.</param>
/// <param name="IsFromStore">Installed from the Microsoft Store, so the store updates it.</param>
/// <param name="BuildVersion">A build number beside the version, when there is one.</param>
public sealed record InstalledApp(
    string Name,
    string PackageId,
    string Path,
    string Version,
    bool IsFromStore = false,
    string BuildVersion = "");

/// <summary>
/// One choice per app: skip exactly this release, or stop checking until removed. Names are display metadata; neither a path nor a
/// source-specific row id is portable, so the package id is the identity.
/// </summary>
/// <param name="Id">The winget package id.</param>
/// <param name="Name">The name to show in the rules list.</param>
/// <param name="Version">The release to skip; null excludes the app altogether.</param>
public sealed record UpdateRule(string Id, string Name, string? Version = null)
{
    /// <summary>
    /// Whether the rule hides this row: same package (ids compare without case) and either an exclusion or the very release that was
    /// skipped (the same version once a v prefix, a revision after a comma, case and trailing zeros are set aside).
    /// </summary>
    public bool Hides(UpdateItem item)
    {
        if (item.PackageId is null || !string.Equals(item.PackageId, Id, StringComparison.OrdinalIgnoreCase)) return false;
        if (Version is null) return true;
        return string.Equals(AppVersions.Core(Version), AppVersions.Core(item.LatestVersion), StringComparison.OrdinalIgnoreCase)
            || AppVersions.AreSame(Version, item.LatestVersion);
    }
}

/// <summary>Reading, writing and applying the update rules.</summary>
public static class UpdateRules
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // The first segment of a reverse-DNS bundle identifier. A winget id starts with a publisher name in a capital letter.
    private static readonly HashSet<string> ReverseDnsRoots = new(StringComparer.Ordinal)
    {
        "com", "org", "net", "io", "app", "dev", "me", "co", "edu", "gov", "info", "biz", "xyz", "ai", "tv", "so", "ly", "im", "to",
        "us", "uk", "eu", "de", "fr", "es", "it", "nl", "be", "ch", "at", "se", "no", "dk", "fi", "pl", "cz", "ru", "ua", "jp", "cn",
        "kr", "tw", "hk", "sg", "in", "au", "nz", "ca", "br", "mx", "ar", "za", "il", "tr",
    };

    /// <summary>
    /// The stored rules, validated: an entry needs a non-empty id without whitespace, controls or "/", a name that is not blank, and
    /// either no version or one that can be compared ("latest", "Unknown" and empty are not releases); the first rule per id (without
    /// case) wins. Corrupt text, text that is not an array and entries of the wrong shape never hide an update.
    /// </summary>
    public static IReadOnlyList<UpdateRule> Decode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        List<UpdateRule> rules = [];
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (ReadRule(element) is { } rule) rules.Add(rule);
            }
        }
        catch (JsonException)
        {
            return [];
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return rules.Where(rule => IsValid(rule) && seen.Add(rule.Id)).ToList();
    }

    private static UpdateRule? ReadRule(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var fromMac = false;
        if (!element.TryGetProperty("id", out var id))
        {
            if (!element.TryGetProperty("bundleID", out id)) return null;
            fromMac = true;
        }
        if (id.ValueKind != JsonValueKind.String || !element.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        string? version = null;
        if (element.TryGetProperty("version", out var versionElement))
        {
            if (versionElement.ValueKind == JsonValueKind.String) version = versionElement.GetString();
            else if (versionElement.ValueKind != JsonValueKind.Null) return null;
        }
        var value = id.GetString() ?? "";
        if (fromMac && LooksLikeBundleIdentifier(value)) return null;
        return new UpdateRule(value, name.GetString() ?? "", version);
    }

    /// <summary>
    /// A macOS bundle identifier ("com.apple.Safari", "org.mozilla.firefox"): two or more dot-separated parts led by a lower-case
    /// top-level or country name. No winget package id looks like this, so a rule carrying one from a macOS backup can never match.
    /// </summary>
    public static bool LooksLikeBundleIdentifier(string? id)
    {
        var parts = (id ?? "").Split('.');
        return parts.Length >= 2 && parts.All(part => part.Length > 0) && ReverseDnsRoots.Contains(parts[0]);
    }

    private static bool IsValid(UpdateRule rule) =>
        rule.Id.Length > 0
        && rule.Name.Trim().Length > 0
        && !rule.Id.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
        && !rule.Id.Contains('/')
        && (rule.Version is null || !AppVersions.IsUncomparable(rule.Version));

    /// <summary>The rules as the JSON array that is stored (and travels in a settings backup).</summary>
    public static string Encode(IEnumerable<UpdateRule> rules)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartArray();
            foreach (var rule in rules)
            {
                writer.WriteStartObject();
                writer.WriteString("id", rule.Id);
                writer.WriteString("name", rule.Name);
                if (rule.Version is not null) writer.WriteString("version", rule.Version);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// The programs a check should look at: an app with a permanent exclusion (a rule with no version) leaves before any lookup. An app
    /// with only a skipped release is still checked, since a newer one may exist.
    /// </summary>
    public static IReadOnlyList<InstalledApp> CheckedApps(IEnumerable<InstalledApp> apps, IEnumerable<UpdateRule> rules)
    {
        var excluded = new HashSet<string>(rules.Where(rule => rule.Version is null).Select(rule => rule.Id), StringComparer.OrdinalIgnoreCase);
        return apps.Where(app => !excluded.Contains(app.PackageId)).ToList();
    }

    /// <summary>The rows no rule hides.</summary>
    public static IReadOnlyList<UpdateItem> VisibleItems(IEnumerable<UpdateItem> items, IEnumerable<UpdateRule> rules)
    {
        var all = rules.ToList();
        return items.Where(item => !all.Any(rule => rule.Hides(item))).ToList();
    }
}
