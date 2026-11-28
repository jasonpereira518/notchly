// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the decision parts of upstream Sources/Vorssaint/Services/ManagedDownloads/WhatsAppDownloadManager.swift: the Candidate
// model and its flags (eligibleForRules, eligibleForAutomaticCleanup, excluded, include), Manager.candidate(at:...) (which files
// qualify), the selection and exclusion edits, the selected/eligible counts and bytes, the sort order and the per file re-check
// cleanSelected runs before it trashes anything.
// Windows changes: the App reads Downloads (folder listing, file times, NTFS attributes and the Zone.Identifier stream) and hands
// this code plain DownloadFileFacts; macOS's quarantine record becomes the Attributed flag (see WhatsAppAttribution), isPackage /
// isAliasFile / isSymbolicLink become IsReparsePoint (symbolic links, junctions, OneDrive placeholders are never touched), hidden
// gains "system", and the file id is "volumeSerial:fileIndex" built by the App (upstream: "device:inode"). A file's age comes from
// the Zone.Identifier file time when there is one, otherwise the creation time (upstream: quarantine time, then added-to-folder
// date, then creation date).
using Notchly.Core.Media;

namespace Notchly.Core.ManagedDownloads;

/// <summary>What the App learned about one file; the only input of the candidate rules. Times are absolute.</summary>
/// <param name="Path">The full path.</param>
/// <param name="Id">"volumeSerial:fileIndex", stable across renames; exclusions are kept by it. Blank means the id could not be read.</param>
/// <param name="Size">Length in bytes.</param>
/// <param name="CreatedAt">The creation time.</param>
/// <param name="ModifiedAt">The last write time.</param>
/// <param name="DownloadedAt">The time of the Zone.Identifier stream, or null when there is none.</param>
/// <param name="IsDirectory">Whether it is a folder.</param>
/// <param name="IsReparsePoint">Whether it is a link, junction or placeholder.</param>
/// <param name="IsHidden">The hidden attribute.</param>
/// <param name="IsSystem">The system attribute.</param>
/// <param name="Attributed">Whether <see cref="WhatsAppAttribution.IsFromWhatsApp"/> said yes for its Zone.Identifier stream.</param>
public sealed record DownloadFileFacts(
    string Path,
    string Id,
    long Size,
    DateTimeOffset CreatedAt,
    DateTimeOffset ModifiedAt,
    DateTimeOffset? DownloadedAt,
    bool IsDirectory,
    bool IsReparsePoint,
    bool IsHidden,
    bool IsSystem,
    bool Attributed)
{
    /// <summary>The file name.</summary>
    public string Name => WhatsAppDownloadSupport.FileNameOf(Path);

    /// <summary>When the file arrived: the Zone.Identifier time, else the creation time.</summary>
    public DateTimeOffset EffectiveDownloadedAt => DownloadedAt ?? CreatedAt;
}

/// <summary>Where a file was found and what the automation may do with it (upstream's managedRoot / allowsDescendants / organized).</summary>
/// <param name="ManagedRoot">The folder the file must be in.</param>
/// <param name="AllowsDescendants">Whether anywhere below the root counts (otherwise only a direct child does).</param>
/// <param name="Organized">Filed by the organizer: manual review lists it, the automation never touches it.</param>
public sealed record WhatsAppCandidateLocation(string ManagedRoot, bool AllowsDescendants = false, bool Organized = false)
{
    /// <summary>A file at the top level of Downloads.</summary>
    public static WhatsAppCandidateLocation TopLevel(string downloadsFolder) => new(downloadsFolder);

    /// <summary>A file the organizer put at a recorded path outside the top level of Downloads: its own folder is its root.</summary>
    public static WhatsAppCandidateLocation OrganizedAt(string filePath)
    {
        var normalized = MediaNaming.NormalizedPath(filePath);
        var cut = normalized.LastIndexOf('\\');
        return new WhatsAppCandidateLocation(cut <= 0 ? normalized : normalized[..cut], false, true);
    }
}

/// <summary>The settings a scan reads (upstream's SettingsSnapshot).</summary>
/// <param name="RetentionDays">One of 1, 2, 7, 14, 30 (anything else counts as 7).</param>
/// <param name="Categories">The categories the rules cover.</param>
/// <param name="IncludeExisting">Whether the automation may clean files older than the day it was switched on.</param>
/// <param name="AutomaticStartDate">When the automation was switched on, if it was.</param>
public sealed record WhatsAppCleanupSettings(
    int RetentionDays,
    IReadOnlySet<WhatsAppDownloadCategory> Categories,
    bool IncludeExisting,
    DateTimeOffset? AutomaticStartDate)
{
    /// <summary>
    /// The settings from their stored values: retention sanitised, categories decoded (a missing value means image, video and
    /// audio), the start date from seconds since 1970 (zero or less means none).
    /// </summary>
    public static WhatsAppCleanupSettings FromStored(int retentionDays, string? categories, bool includeExisting, double automaticStartStamp) =>
        new(WhatsAppDownloadSupport.SanitizedRetentionDays(retentionDays),
            WhatsAppDownloadSupport.DecodedCategories(categories),
            includeExisting,
            automaticStartStamp > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(automaticStartStamp * 1000)) : null);
}

/// <summary>One file listed for review (upstream's Manager.Candidate).</summary>
public sealed record WhatsAppCandidate(
    string Id,
    string Path,
    long Size,
    DateTimeOffset DownloadedAt,
    DateTimeOffset ModifiedAt,
    WhatsAppDownloadCategory Category,
    string ManagedRoot,
    bool AllowsDescendants,
    bool Organized,
    bool EligibleForRules,
    bool EligibleForAutomaticCleanup,
    bool Excluded,
    bool Include)
{
    /// <summary>The file name.</summary>
    public string Name => WhatsAppDownloadSupport.FileNameOf(Path);
}

/// <summary>What a cleanup does with one chosen candidate after looking at the file again.</summary>
public enum WhatsAppCleanupStep
{
    /// <summary>Move it to the Recycle Bin.</summary>
    Trash,
    /// <summary>Leave it alone and do not count it (an unattended pass met a file the automation no longer covers).</summary>
    Skip,
    /// <summary>It is gone or is a different file now: count a failure.</summary>
    Fail,
}

/// <summary>The candidate list's rules: which files qualify, selection, exclusion, counts and the re-check before a cleanup.</summary>
public static class WhatsAppCandidates
{
    /// <summary>
    /// Whether a file qualifies and, if so, its candidate. Only a regular file qualifies: in the managed location (a direct child of the
    /// root, or below it when the location allows), not a download in progress, not a folder, link, hidden or system file, attributed to
    /// WhatsApp, and with a readable id. Flags follow the settings; an excluded id is never included.
    /// </summary>
    public static WhatsAppCandidate? Evaluate(
        DownloadFileFacts facts, WhatsAppCandidateLocation location, WhatsAppCleanupSettings settings,
        IReadOnlySet<string> excludedIds, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (!Qualifies(facts, location)) return null;
        var downloadedAt = facts.EffectiveDownloadedAt;
        var modifiedAt = facts.ModifiedAt;
        var category = WhatsAppDownloadSupport.CategoryOf(facts.Name);
        var rules = WhatsAppDownloadSupport.IsEligibleForRules(
            category, downloadedAt, modifiedAt, now, settings.RetentionDays, settings.Categories, zone);
        var automatic = !location.Organized && WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            category, downloadedAt, modifiedAt, now, settings.RetentionDays, settings.Categories,
            settings.IncludeExisting, settings.AutomaticStartDate, zone);
        var excluded = excludedIds.Contains(facts.Id);
        return new WhatsAppCandidate(
            facts.Id, MediaNaming.NormalizedPath(facts.Path), Math.Max(0, facts.Size), downloadedAt, modifiedAt, category,
            MediaNaming.NormalizedPath(location.ManagedRoot), location.AllowsDescendants, location.Organized,
            rules, automatic, excluded, rules && !excluded);
    }

    /// <summary>The structural rules every file passes before any date or category matters (also used by the organizer).</summary>
    public static bool Qualifies(DownloadFileFacts facts, WhatsAppCandidateLocation location)
    {
        var inLocation = location.AllowsDescendants
            ? WhatsAppDownloadSupport.IsDescendant(facts.Path, location.ManagedRoot)
            : WhatsAppDownloadSupport.IsDirectChild(facts.Path, location.ManagedRoot);
        return inLocation
            && !WhatsAppDownloadSupport.IsIncompleteFile(facts.Name)
            && !facts.IsDirectory
            && !facts.IsReparsePoint
            && !facts.IsHidden
            && !facts.IsSystem
            && facts.Attributed
            && !string.IsNullOrWhiteSpace(facts.Id);
    }

    /// <summary>Newest download first, then by name ignoring case (upstream compares names with the current locale).</summary>
    public static IReadOnlyList<WhatsAppCandidate> Sorted(IEnumerable<WhatsAppCandidate> candidates) =>
        candidates
            .OrderByDescending(candidate => candidate.DownloadedAt)
            .ThenBy(candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>The whole scan: every file that qualifies (with its location), sorted.</summary>
    public static IReadOnlyList<WhatsAppCandidate> Scan(
        IEnumerable<(DownloadFileFacts Facts, WhatsAppCandidateLocation Location)> files, WhatsAppCleanupSettings settings,
        IReadOnlySet<string> excludedIds, DateTimeOffset now, TimeZoneInfo? zone = null) =>
        Sorted(files.Select(file => Evaluate(file.Facts, file.Location, settings, excludedIds, now, zone)).OfType<WhatsAppCandidate>());

    // MARK: Counts

    /// <summary>How many are selected.</summary>
    public static int SelectedCount(IEnumerable<WhatsAppCandidate> candidates) => candidates.Count(candidate => candidate.Include);

    /// <summary>The bytes of the selected ones.</summary>
    public static long SelectedBytes(IEnumerable<WhatsAppCandidate> candidates) =>
        candidates.Where(candidate => candidate.Include).Sum(candidate => candidate.Size);

    /// <summary>How many the review rules cover and the person has not excluded.</summary>
    public static int EligibleCount(IEnumerable<WhatsAppCandidate> candidates) =>
        candidates.Count(candidate => candidate.EligibleForRules && !candidate.Excluded);

    /// <summary>How many the unattended rules cover and the person has not excluded.</summary>
    public static int AutomaticEligibleCount(IEnumerable<WhatsAppCandidate> candidates) =>
        candidates.Count(candidate => candidate.EligibleForAutomaticCleanup && !candidate.Excluded);

    /// <summary>The bytes of every candidate.</summary>
    public static long TotalBytes(IEnumerable<WhatsAppCandidate> candidates) => candidates.Sum(candidate => candidate.Size);

    // MARK: Selection and exclusion

    /// <summary>One candidate's checkbox; an excluded candidate cannot be checked, and an unknown id changes nothing.</summary>
    public static IReadOnlyList<WhatsAppCandidate> SetInclude(IReadOnlyList<WhatsAppCandidate> candidates, string id, bool include) =>
        candidates.Select(candidate => candidate.Id == id && !candidate.Excluded ? candidate with { Include = include } : candidate).ToList();

    /// <summary>"Select what the rules say": every eligible, not excluded candidate; everything else unchecked.</summary>
    public static IReadOnlyList<WhatsAppCandidate> SelectRules(IReadOnlyList<WhatsAppCandidate> candidates) =>
        candidates.Select(candidate => candidate with { Include = candidate.EligibleForRules && !candidate.Excluded }).ToList();

    /// <summary>The unattended selection: every candidate the automation covers and the person has not excluded.</summary>
    public static IReadOnlyList<WhatsAppCandidate> SelectAutomaticRules(IReadOnlyList<WhatsAppCandidate> candidates) =>
        candidates.Select(candidate => candidate with { Include = candidate.EligibleForAutomaticCleanup && !candidate.Excluded }).ToList();

    /// <summary>Excludes one candidate: it is marked and unchecked. An unknown id changes nothing.</summary>
    public static IReadOnlyList<WhatsAppCandidate> Exclude(IReadOnlyList<WhatsAppCandidate> candidates, string id) =>
        candidates.Select(candidate => candidate.Id == id ? candidate with { Excluded = true, Include = false } : candidate).ToList();

    /// <summary>Takes an exclusion back: the candidate is listed again and checked when the rules cover it.</summary>
    public static IReadOnlyList<WhatsAppCandidate> RemoveExclusion(IReadOnlyList<WhatsAppCandidate> candidates, string id) =>
        candidates.Select(candidate => candidate.Id == id ? candidate with { Excluded = false, Include = candidate.EligibleForRules } : candidate).ToList();

    /// <summary>The stored exclusion list after adding an id: a set, sorted (ordinal), one entry per id.</summary>
    public static IReadOnlyList<string> ExclusionsAfterAdding(IEnumerable<string> stored, string id) =>
        new SortedSet<string>(stored.Append(id), StringComparer.Ordinal).ToList();

    /// <summary>The stored exclusion list after removing an id.</summary>
    public static IReadOnlyList<string> ExclusionsAfterRemoving(IEnumerable<string> stored, string id) =>
        new SortedSet<string>(stored.Where(existing => existing != id), StringComparer.Ordinal).ToList();

    // MARK: Cleanup

    /// <summary>What a cleanup still needs to do for the chosen candidates: only the ones with Include set.</summary>
    public static IReadOnlyList<WhatsAppCandidate> Chosen(IEnumerable<WhatsAppCandidate> candidates) =>
        candidates.Where(candidate => candidate.Include).ToList();

    /// <summary>
    /// What to do with a chosen candidate once the file has been looked at again (with no exclusions, as upstream does): when it is
    /// gone, no longer qualifies or has a different id it counts as a failure; an unattended pass skips a file the automation no
    /// longer covers (a recent edit moves it out of the window) without counting it; anything else is trashed.
    /// </summary>
    /// <param name="current">The candidate as it is now, or null when it no longer qualifies.</param>
    public static WhatsAppCleanupStep CleanupStep(WhatsAppCandidate original, WhatsAppCandidate? current, bool automatic)
    {
        if (current is null || current.Id != original.Id) return WhatsAppCleanupStep.Fail;
        if (automatic && !current.EligibleForAutomaticCleanup) return WhatsAppCleanupStep.Skip;
        return WhatsAppCleanupStep.Trash;
    }

    /// <summary>Whether a cleanup may start: not while one is already running, and only with something chosen.</summary>
    public static bool CanClean(WhatsAppManagerPhase phase, IEnumerable<WhatsAppCandidate> candidates) =>
        phase.Kind != WhatsAppManagerPhaseKind.Cleaning && candidates.Any(candidate => candidate.Include);

    /// <summary>Whether a scan may start: not while scanning or cleaning.</summary>
    public static bool CanScan(WhatsAppManagerPhase phase) => !phase.IsBusy;

    /// <summary>The list after a cleanup: the trashed ids are gone.</summary>
    public static IReadOnlyList<WhatsAppCandidate> AfterCleanup(IEnumerable<WhatsAppCandidate> candidates, IReadOnlySet<string> trashedIds) =>
        candidates.Where(candidate => !trashedIds.Contains(candidate.Id)).ToList();
}
