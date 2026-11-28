// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/ManagedDownloads/WhatsAppDownloadSupport.swift (the pure classification and retention
// rules) and of the layout/destination decisions of WhatsAppDownloadOrganizer.swift (destinationURL, uniqueDestination).
// Windows changes:
//  - No Calendar.current: every rule that counts calendar days or reads a local time takes a TimeZoneInfo (default: the machine's).
//  - The macOS download-origin metadata (LSQuarantineAgentName) is replaced by WhatsAppAttribution over the NTFS Zone.Identifier stream.
//  - UTType conformance (contentTypeIdentifier) is replaced by extension lists: upstream's lists plus the Windows equivalents
//    (exe/msi stay "other"; cab, office templates and plain-text formats UTType used to cover are listed; images, video and audio
//    are listed by extension because there is no type database here).
//  - Incomplete downloads: upstream's download/part/partial/crdownload/tmp, plus opdownload (Opera) and the name prefix
//    "Unconfirmed " Chromium gives a download it is still verifying.
//  - The month layout is ONE folder, "2026-11" (the task's Windows layout), where upstream nests ["2026", "07"] two deep.
//  - The folder for a category and the "WhatsApp" destination are English only (no localisation here); the separator is a backslash.
//  - isSameVolume compares volume serial strings (NSObject.isEqual on the volume identifier on macOS).
using System.Globalization;
using Notchly.Core.Media;

namespace Notchly.Core.ManagedDownloads;

/// <summary>Pure classification, retention and layout rules of the WhatsApp downloads manager.</summary>
public static class WhatsAppDownloadSupport
{
    /// <summary>Retention windows the settings offer, in days.</summary>
    public static readonly IReadOnlyList<int> AllowedRetentionDays = [1, 2, 7, 14, 30];

    /// <summary>Organizer settle delays the settings offer, in minutes.</summary>
    public static readonly IReadOnlyList<int> AllowedOrganizerDelayMinutes = [1, 5, 15, 60];

    /// <summary>The retention a value outside <see cref="AllowedRetentionDays"/> falls back to.</summary>
    public const int DefaultRetentionDays = 7;

    /// <summary>The delay a value outside <see cref="AllowedOrganizerDelayMinutes"/> falls back to.</summary>
    public const int DefaultOrganizerDelayMinutes = 5;

    /// <summary>How long an organizer undo stays possible: seven days.</summary>
    public static readonly TimeSpan OrganizerUndoLifetime = TimeSpan.FromDays(7);

    /// <summary>The folder the organizer files into inside Downloads when none is chosen.</summary>
    public const string DefaultDestinationFolderName = "WhatsApp";

    /// <summary>Every category in upstream's CaseIterable order.</summary>
    public static readonly IReadOnlyList<WhatsAppDownloadCategory> AllCategories =
    [
        WhatsAppDownloadCategory.Image, WhatsAppDownloadCategory.Video, WhatsAppDownloadCategory.Audio,
        WhatsAppDownloadCategory.Document, WhatsAppDownloadCategory.Archive, WhatsAppDownloadCategory.Other,
    ];

    /// <summary>The cleaner's default categories: image, video and audio.</summary>
    public static readonly IReadOnlySet<WhatsAppDownloadCategory> DefaultCategories =
        new HashSet<WhatsAppDownloadCategory> { WhatsAppDownloadCategory.Image, WhatsAppDownloadCategory.Video, WhatsAppDownloadCategory.Audio };

    /// <summary>The organizer's default categories: all six.</summary>
    public static readonly IReadOnlySet<WhatsAppDownloadCategory> DefaultOrganizerCategories =
        new HashSet<WhatsAppDownloadCategory>(AllCategories);

    /// <summary>Extensions of a download a browser has not finished (compared without case).</summary>
    private static readonly HashSet<string> IncompleteExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "download", "part", "partial", "crdownload", "tmp", "opdownload",
    };

    /// <summary>Chromium's name prefix for a download it is still verifying ("Unconfirmed 123456.crdownload").</summary>
    public const string IncompleteNamePrefix = "Unconfirmed ";

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "7z", "bz", "bz2", "cab", "dmg", "gz", "iso", "rar", "tar", "tgz", "xz", "zip", "zst", "lz", "lzma",
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Upstream's list.
        "csv", "doc", "docm", "docx", "epub", "key", "md", "numbers", "odp", "ods", "odt",
        "pages", "pdf", "ppt", "pptm", "pptx", "rtf", "tex", "txt", "xls", "xlsm", "xlsx",
        // Office files Windows names (templates, slide shows, binary workbooks), and the text formats UTType's .text covered.
        "dot", "dotm", "dotx", "pot", "potx", "pps", "ppsx", "xlsb", "xlt", "xltx", "vsd", "vsdx",
        "json", "xml", "html", "htm", "log", "yml", "yaml", "ini",
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "jpe", "jfif", "png", "gif", "webp", "heic", "heif", "avif", "bmp", "tif", "tiff", "svg", "ico", "jxl",
        "dng", "cr2", "cr3", "nef", "arw", "raw", "psd",
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4", "m4v", "mov", "avi", "mkv", "webm", "wmv", "flv", "mpg", "mpeg", "mpe", "3gp", "3g2", "mts", "m2ts", "ogv", "vob",
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3", "m4a", "m4b", "aac", "wav", "flac", "ogg", "oga", "opus", "wma", "aiff", "aif", "amr", "caf", "mid", "midi", "mka",
    };

    // MARK: Settings values

    /// <summary>The retention days when allowed, otherwise 7.</summary>
    public static int SanitizedRetentionDays(int value) => AllowedRetentionDays.Contains(value) ? value : DefaultRetentionDays;

    /// <summary>The organizer delay when allowed, otherwise 5.</summary>
    public static int SanitizedOrganizerDelayMinutes(int value) =>
        AllowedOrganizerDelayMinutes.Contains(value) ? value : DefaultOrganizerDelayMinutes;

    /// <summary>Raw values of the chosen categories in category order, comma joined ("image,video"); "" for none.</summary>
    public static string EncodedCategories(IEnumerable<WhatsAppDownloadCategory> categories)
    {
        var chosen = new HashSet<WhatsAppDownloadCategory>(categories);
        return string.Join(",", AllCategories.Where(chosen.Contains).Select(category => category.ToRaw()));
    }

    /// <summary>
    /// The categories of a stored comma joined string, unknown ids dropped (a name is compared as is: no trimming, case sensitive,
    /// like upstream). A missing value (null) means <paramref name="fallback"/> (the cleaner's defaults when not given); an empty
    /// string is a real choice of no category.
    /// </summary>
    public static IReadOnlySet<WhatsAppDownloadCategory> DecodedCategories(string? raw, IReadOnlySet<WhatsAppDownloadCategory>? fallback = null)
    {
        if (raw is null) return fallback ?? DefaultCategories;
        var decoded = new HashSet<WhatsAppDownloadCategory>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (WhatsAppRawValues.TryParseCategory(part) is { } category) decoded.Add(category);
        return decoded;
    }

    // MARK: File names

    /// <summary>The last path component, with either separator.</summary>
    public static string FileNameOf(string path)
    {
        var cut = path.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? path : path[(cut + 1)..];
    }

    /// <summary>The extension of a name without its dot and in lower case; a leading dot alone does not make an extension of ".gitignore".</summary>
    public static string ExtensionOf(string name)
    {
        var file = FileNameOf(name);
        var dot = file.LastIndexOf('.');
        return dot > 0 && dot < file.Length - 1 ? file[(dot + 1)..].ToLowerInvariant() : "";
    }

    /// <summary>Whether an extension (with or without case, without a dot) is a browser's temporary download extension.</summary>
    public static bool IsIncompleteExtension(string? extension) =>
        !string.IsNullOrEmpty(extension) && IncompleteExtensions.Contains(extension.TrimStart('.'));

    /// <summary>
    /// Whether a file name is a download that has not finished: a temporary extension (upstream's isIncompleteFile) or Chromium's
    /// "Unconfirmed " prefix. Such a file is never a candidate. A bare ".crdownload" counts as incomplete too.
    /// </summary>
    public static bool IsIncompleteFile(string fileName)
    {
        var name = FileNameOf(fileName);
        if (name.StartsWith(IncompleteNamePrefix, StringComparison.OrdinalIgnoreCase)) return true;
        var dot = name.LastIndexOf('.');
        return dot >= 0 && dot < name.Length - 1 && IncompleteExtensions.Contains(name[(dot + 1)..]);
    }

    /// <summary>
    /// The bucket for a file name. Archives win over documents, then documents, then the media lists; anything else is "other"
    /// (exe, msi, apk and unknown types). Upstream asked the type database for media types; here the media lists are the database.
    /// </summary>
    public static WhatsAppDownloadCategory CategoryOf(string fileName)
    {
        var extension = ExtensionOf(fileName);
        if (ArchiveExtensions.Contains(extension)) return WhatsAppDownloadCategory.Archive;
        if (DocumentExtensions.Contains(extension)) return WhatsAppDownloadCategory.Document;
        if (ImageExtensions.Contains(extension)) return WhatsAppDownloadCategory.Image;
        if (VideoExtensions.Contains(extension)) return WhatsAppDownloadCategory.Video;
        if (AudioExtensions.Contains(extension)) return WhatsAppDownloadCategory.Audio;
        return WhatsAppDownloadCategory.Other;
    }

    // MARK: Paths

    /// <summary>The path's non-empty segments after <see cref="MediaNaming.NormalizedPath"/>, for comparing locations.</summary>
    private static string[] Segments(string path) => MediaNaming.NormalizedPath(path).Split('\\', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether the candidate sits directly inside the root: same folder, case and separators ignored, "." and ".." resolved.</summary>
    public static bool IsDirectChild(string candidate, string root)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(root)) return false;
        var candidateParts = Segments(candidate);
        var rootParts = Segments(root);
        return rootParts.Length > 0 && candidateParts.Length == rootParts.Length + 1 && StartsWithSegments(candidateParts, rootParts);
    }

    /// <summary>
    /// Whether the candidate is somewhere below the root (never the root itself). Compared by whole segments, so "Download\a" is not
    /// below "Downloads".
    /// </summary>
    public static bool IsDescendant(string candidate, string root)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(root)) return false;
        var candidateParts = Segments(candidate);
        var rootParts = Segments(root);
        return rootParts.Length > 0 && candidateParts.Length > rootParts.Length && StartsWithSegments(candidateParts, rootParts);
    }

    private static bool StartsWithSegments(string[] candidate, string[] root)
    {
        for (var i = 0; i < root.Length; i++)
            if (!string.Equals(candidate[i], root[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    // MARK: Time rules

    /// <summary>
    /// The moment <paramref name="days"/> calendar days before <paramref name="now"/> on the wall clock of the zone (upstream's
    /// Calendar.date(byAdding: .day)), so a day across a clock change is still the same time of day.
    /// </summary>
    public static DateTimeOffset CalendarDaysBefore(DateTimeOffset now, int days, TimeZoneInfo? zone = null)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(now, tz).DateTime;
        var target = DateTime.SpecifyKind(local.AddDays(-days), DateTimeKind.Unspecified);
        return new DateTimeOffset(target, tz.GetUtcOffset(target));
    }

    /// <summary>
    /// Whether the organizer may touch a file: the later of its download and last change is at least the delay (1, 5, 15 or 60
    /// minutes; anything else counts as 5) in the past. Exactly the delay is enough.
    /// </summary>
    public static bool IsStableForOrganization(DateTimeOffset downloadedAt, DateTimeOffset modifiedAt, DateTimeOffset now, int delayMinutes)
    {
        var delay = TimeSpan.FromMinutes(SanitizedOrganizerDelayMinutes(delayMinutes));
        return now - Later(downloadedAt, modifiedAt) >= delay;
    }

    /// <summary>
    /// A file is settled when it has not been written or arrived for the quiet period: used before any file is looked at, so a
    /// download that is still being renamed into place is left alone.
    /// </summary>
    public static bool IsSettled(DateTimeOffset downloadedAt, DateTimeOffset modifiedAt, DateTimeOffset now, TimeSpan quietPeriod) =>
        now - Later(downloadedAt, modifiedAt) >= quietPeriod;

    /// <summary>When a not yet stable file becomes stable: the later time plus the delay plus one second (upstream's "+ 1").</summary>
    public static DateTimeOffset NextEligibleTime(DateTimeOffset downloadedAt, DateTimeOffset modifiedAt, int delayMinutes) =>
        Later(downloadedAt, modifiedAt).AddSeconds(SanitizedOrganizerDelayMinutes(delayMinutes) * 60 + 1);

    /// <summary>Whether an undo made at <paramref name="createdAt"/> can still run: from the moment it was made until just before seven days.</summary>
    public static bool OrganizerUndoIsValid(DateTimeOffset createdAt, DateTimeOffset now)
    {
        var age = now - createdAt;
        return age >= TimeSpan.Zero && age < OrganizerUndoLifetime;
    }

    /// <summary>
    /// A file is old enough only when both its download date and its latest edit are at or beyond the retention window (7 days when
    /// the setting is not one of 1, 2, 7, 14, 30). Editing a document in place postpones cleanup instead of losing recent work.
    /// </summary>
    public static bool IsOldEnough(DateTimeOffset downloadedAt, DateTimeOffset modifiedAt, DateTimeOffset now, int retentionDays, TimeZoneInfo? zone = null)
    {
        var cutoff = CalendarDaysBefore(now, SanitizedRetentionDays(retentionDays), zone);
        return downloadedAt <= cutoff && modifiedAt <= cutoff;
    }

    /// <summary>Whether the category is enabled and the file is old enough (the "review" selection rule).</summary>
    public static bool IsEligibleForRules(
        WhatsAppDownloadCategory category, DateTimeOffset downloadedAt, DateTimeOffset modifiedAt, DateTimeOffset now,
        int retentionDays, IReadOnlySet<WhatsAppDownloadCategory> enabledCategories, TimeZoneInfo? zone = null) =>
        enabledCategories.Contains(category) && IsOldEnough(downloadedAt, modifiedAt, now, retentionDays, zone);

    /// <summary>
    /// The unattended rule: the review rule, and then either "include existing" is on or the file was downloaded at or after the date
    /// the automation was switched on (no start date means no).
    /// </summary>
    public static bool IsEligibleForAutomaticCleanup(
        WhatsAppDownloadCategory category, DateTimeOffset downloadedAt, DateTimeOffset modifiedAt, DateTimeOffset now,
        int retentionDays, IReadOnlySet<WhatsAppDownloadCategory> enabledCategories, bool includeExisting,
        DateTimeOffset? automaticStartDate, TimeZoneInfo? zone = null)
    {
        if (!IsEligibleForRules(category, downloadedAt, modifiedAt, now, retentionDays, enabledCategories, zone)) return false;
        if (includeExisting) return true;
        return automaticStartDate is { } start && downloadedAt >= start;
    }

    private static DateTimeOffset Later(DateTimeOffset left, DateTimeOffset right) => left >= right ? left : right;

    // MARK: Volumes

    /// <summary>
    /// Whether a move stays on one volume (then it is a rename and needs no re-hash). Identifiers are volume serial strings. An
    /// unknown identity (null or empty) answers "not the same volume": guessing wrong that way only costs a verified copy.
    /// </summary>
    public static bool IsSameVolume(string? source, string? destination) =>
        !string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(destination)
        && string.Equals(source, destination, StringComparison.OrdinalIgnoreCase);

    // MARK: Layout

    /// <summary>The folder name of a category inside the destination: Images, Videos, Audio, Documents, Archives, Other.</summary>
    public static string OrganizerCategoryFolder(WhatsAppDownloadCategory category) => category switch
    {
        WhatsAppDownloadCategory.Image => "Images",
        WhatsAppDownloadCategory.Video => "Videos",
        WhatsAppDownloadCategory.Audio => "Audio",
        WhatsAppDownloadCategory.Document => "Documents",
        WhatsAppDownloadCategory.Archive => "Archives",
        _ => "Other",
    };

    /// <summary>
    /// The folders below the destination for a layout: none for flat, the category folder, or "yyyy-MM" of the download date on the
    /// wall clock of the zone. (Upstream's month layout is two folders, year then month; the Windows layout is one.)
    /// </summary>
    public static IReadOnlyList<string> OrganizerRelativeComponents(
        WhatsAppOrganizerLayout layout, WhatsAppDownloadCategory category, DateTimeOffset date, TimeZoneInfo? zone = null) => layout switch
    {
        WhatsAppOrganizerLayout.Category => [OrganizerCategoryFolder(category)],
        WhatsAppOrganizerLayout.Month =>
            [TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM", CultureInfo.InvariantCulture)],
        _ => [],
    };

    /// <summary>The path of a file below the destination for a layout: "name", "Images\name" or "2026-11\name".</summary>
    public static string OrganizerRelativePath(
        WhatsAppOrganizerLayout layout, WhatsAppDownloadCategory category, DateTimeOffset date, string fileName, TimeZoneInfo? zone = null) =>
        string.Join('\\', OrganizerRelativeComponents(layout, category, date, zone).Append(fileName));

    // MARK: Destination folder

    /// <summary>
    /// The folder the organizer files into: the configured one, or "WhatsApp" inside Downloads when none is set; and "WhatsApp" inside
    /// Downloads again when the configured folder is Downloads itself (filing into the folder being watched would loop).
    /// </summary>
    /// <param name="configuredPath">The stored path; empty or blank means not set.</param>
    public static string DestinationFolder(string downloadsFolder, string? configuredPath)
    {
        var fallback = MediaNaming.NormalizedPath(Path.Combine(downloadsFolder, DefaultDestinationFolderName));
        if (string.IsNullOrWhiteSpace(configuredPath)) return fallback;
        var configured = MediaNaming.NormalizedPath(configuredPath);
        return MediaNaming.PathsReferToSameItem(configured, downloadsFolder) ? fallback : configured;
    }

    /// <summary>
    /// Whether a person's chosen destination is acceptable: an existing folder that is not Downloads itself (upstream's setDestination).
    /// </summary>
    public static bool IsAcceptableDestination(string chosen, string downloadsFolder, bool isExistingDirectory) =>
        isExistingDirectory && !string.IsNullOrWhiteSpace(chosen) && !MediaNaming.PathsReferToSameItem(chosen, downloadsFolder);

    // MARK: Destination names

    /// <summary>
    /// The file name a download takes in a folder: its own name when that is free and valid on Windows, otherwise "stem 2.ext",
    /// "stem 3.ext" ... (upstream's uniqueDestination). Names that Windows would refuse, or that are too long, go through
    /// <see cref="MediaNaming"/>'s sanitising and uniqueness rules.
    /// </summary>
    /// <param name="folder">The destination folder.</param>
    /// <param name="preferredName">The file's current name.</param>
    /// <param name="exists">Whether a full path is taken on disk.</param>
    /// <param name="reservedPaths">Paths already handed out in this run.</param>
    public static string UniqueDestinationName(string folder, string preferredName, Func<string, bool> exists, IEnumerable<string>? reservedPaths = null)
    {
        var name = FileNameOf(preferredName);
        var reserved = new HashSet<string>((reservedPaths ?? []).Select(MediaNaming.NormalizedPath), StringComparer.OrdinalIgnoreCase);
        bool Taken(string path) => reserved.Contains(MediaNaming.NormalizedPath(path)) || exists(path);

        var usable = NameIsUsableOnWindows(name);
        if (usable && !Taken(Path.Combine(folder, name))) return name;
        var extension = ExtensionPreservingCase(name);
        var stem = extension.Length == 0 ? name : name[..(name.Length - extension.Length - 1)];
        if (!usable) return FileNameOf(MediaNaming.UniqueOutputPathIn(folder, stem, extension, exists, reserved));
        for (var index = 2; ; index++)
        {
            var suffix = " " + index.ToString(CultureInfo.InvariantCulture);
            var candidate = MediaNaming.SanitizedFileBaseName(stem, extension, suffix.Length) + suffix + (extension.Length == 0 ? "" : "." + extension);
            if (!Taken(Path.Combine(folder, candidate))) return candidate;
        }
    }

    /// <summary>The extension with its original case and no dot, "" when there is none.</summary>
    private static string ExtensionPreservingCase(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[(dot + 1)..] : "";
    }

    /// <summary>Whether a name can be used as it is: valid characters, no trailing dot or space, within 255 characters, not a device name.</summary>
    public static bool NameIsUsableOnWindows(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MediaNaming.MaxFileNameLength) return false;
        if (name.EndsWith('.') || name.EndsWith(' ')) return false;
        if (name.Any(MediaNaming.IsInvalidFileNameCharacter)) return false;
        var stem = name.Split('.')[0].TrimEnd(' ');
        return !DeviceNames.Contains(stem);
    }

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };
}
