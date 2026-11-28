// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Cleaner/CleanerPolicy.swift: every judgment call of the cleaner in one place, what
// starts checked in the review list and what never even appears. The rule of thumb is that a find is pre-checked only when the
// evidence is strong and rebuilding the data is cheap; anything based on guessing starts unchecked and waits for the user's eye.
// Windows changes: the pre-check switches, the screenshot ages and their clamp keep upstream's values (precheckLoginItems is
// PrecheckStartupItems); the hidden, sensitive and safe-plain-name cache lists carry Windows names (Notchly's own folder,
// credential and vault names, cloud sync state, Windows shell components, audio plugin licensing, and the Spotify cache instead of
// com.apple.*, com.vorssaint and CloudKit; "google" is NOT a safe plain name here because %LOCALAPPDATA%\Google holds the Chrome
// profile, and ".localized" has no twin); the developer paths live in CleanerDeveloperJunk; the roots below are the Windows
// counterparts of the Library folders the scanners walk, relative to the user profile.
namespace Notchly.Core.Cleaner;

/// <summary>The cleaner's pre-check policy, screenshot ages, cache-folder rules and the fixed scan roots.</summary>
public static class CleanerPolicy
{
    /// <summary>Leftovers are an educated guess against the installed packages, so they start unchecked.</summary>
    public const bool PrecheckLeftovers = false;

    /// <summary>
    /// An orphaned startup item needs two independent signals (every executable gone AND no living owner), so these start checked;
    /// they are the ghosts in Settings > Startup (upstream precheckLoginItems).
    /// </summary>
    public const bool PrecheckStartupItems = true;

    /// <summary>Logs are diagnostic text apps rewrite freely.</summary>
    public const bool PrecheckLogs = true;

    /// <summary>Build products and package caches regenerate on the next build (except .nuget\packages, see CleanerDeveloperJunk).</summary>
    public const bool PrecheckDeveloper = true;

    /// <summary>Device backups are the user's safety net: every find waits unchecked for the user's eye.</summary>
    public const bool PrecheckDeviceBackups = false;

    /// <summary>Forgotten screenshots sit in the user's own folders, so they are only ever offered, never pre-checked.</summary>
    public const bool PrecheckScreenshots = false;

    /// <summary>How long a screenshot must go untouched to count as forgotten, in days. Zero turns the search off.</summary>
    public static readonly IReadOnlyList<int> ScreenshotAgeChoices = [7, 14, 30, 60, 90];

    /// <summary>The default screenshot age (matches DefaultsKey.CleanerScreenshotAgeDays).</summary>
    public const int DefaultScreenshotAgeDays = 30;

    /// <summary>The longest screenshot age kept (ten years).</summary>
    public const int MaxScreenshotAgeDays = 3650;

    /// <summary>Clamps a stored screenshot age: zero or less is "off", anything above 3650 days is 3650.</summary>
    public static int SanitizedScreenshotAgeDays(int raw) => raw <= 0 ? 0 : Math.Min(raw, MaxScreenshotAgeDays);

    // MARK: Fixed scan roots (relative to the user profile)

    /// <summary>
    /// Where uninstalled packaged apps leave data behind. Only direct children are eligible; a selected app's uninstaller can prove
    /// deeper ownership, the general cleaner cannot safely infer it. (Upstream scanned a long list of Library folders; Windows keeps
    /// per-package data in one place.)
    /// </summary>
    public static readonly IReadOnlyList<string> LeftoverRoots = [@"AppData\Local\Packages"];

    /// <summary>
    /// Folders offered as one row each, never entered entry by entry (upstream DiagnosticReports): crash dumps and the per-user
    /// Windows Error Reporting folders.
    /// </summary>
    public static readonly IReadOnlyList<string> DiagnosticReportPaths =
    [
        @"AppData\Local\CrashDumps",
        @"AppData\Local\Microsoft\Windows\WER\ReportArchive",
        @"AppData\Local\Microsoft\Windows\WER\ReportQueue",
    ];

    /// <summary>Where phone and tablet backups live: the Apple Devices app and the classic iTunes folder.</summary>
    public static readonly IReadOnlyList<string> DeviceBackupRoots =
    [
        @"Apple\MobileSync\Backup",
        @"AppData\Roaming\Apple Computer\MobileSync\Backup",
    ];

    /// <summary>The synthetic path of the one Recycle Bin row (it is emptied through the shell, never removed as a folder).</summary>
    public const string RecycleBinPath = "Recycle Bin";

    // MARK: Cache entries

    /// <summary>
    /// Cache folders that never appear in the list at all: this app's own data and entries known to break things when removed
    /// (credentials, sign-in state, cloud sync state, shell components, plugin licensing), each learned the hard way by the cleaners
    /// that came before. Matched as a case-insensitive prefix.
    /// </summary>
    private static readonly string[] HiddenCachePrefixes =
    [
        "notchly", "islet",
        "onedrive", "dropbox", "googledrivefs", "google drive", "icloud", "nextcloud", "pcloud", "syncthing", "megasync", "box sync",
        "fontcache", "connecteddevicesplatform",
        "microsoft.windows.", "microsoft.accountscontrol", "microsoft.aad.", "microsoft.xboxidentityprovider", "windows.",
        "pace anti-piracy", "ilok", "native instruments", "fabfilter",
        // This cache also holds installed customizations that cannot be rebuilt.
        "spotify",
    ];

    /// <summary>Names that suggest stored secrets or sign-in state; any entry containing one is hidden.</summary>
    private static readonly string[] HiddenCacheWords =
        ["credential", "vault", "keystore", "keychain", "password", "secret", "tokenbroker"];

    /// <summary>
    /// Third party caches whose content the user paid bandwidth or setup for (browser and automation downloads): shown, never
    /// pre-checked.
    /// </summary>
    private static readonly string[] SensitiveCachePrefixes = ["ms-playwright", "selenium", "webdriver"];

    /// <summary>
    /// Plain named cache folders known to be pure downloads or build junk; anything plain named outside this list stays unchecked
    /// because bare names cannot be attributed.
    /// </summary>
    private static readonly HashSet<string> SafePlainNameCaches = new(StringComparer.OrdinalIgnoreCase)
    {
        "npm-cache", "npm", "pip", "node-gyp", "yarn", "pnpm", "pnpm-cache", "electron", "cypress", "typescript", "puppeteer",
        "http-cache", "v3-cache", "gradle", "go-build",
    };

    /// <summary>The plain names whose cache is known to be pure download or build junk (for tests and the settings page).</summary>
    public static IReadOnlyCollection<string> SafePlainNames => SafePlainNameCaches;

    /// <summary>Whether a cache or log entry never appears in any list (upstream isExcludedCacheEntry).</summary>
    public static bool IsExcludedCacheEntry(string? name)
    {
        var lowered = (name ?? "").Trim().ToLowerInvariant();
        if (lowered.Length == 0) return true;
        return HiddenCachePrefixes.Any(prefix => lowered.StartsWith(prefix, StringComparison.Ordinal))
               || HiddenCacheWords.Any(word => lowered.Contains(word, StringComparison.Ordinal));
    }

    /// <summary>
    /// Microsoft's own caches are safe to remove but the system rebuilds them eagerly, so they are listed for the willing and
    /// pre-checked for nobody. Third party package caches start checked unless they hold content worth keeping, and plain named
    /// folders only when they are known download or build caches (upstream precheckCacheEntry).
    /// </summary>
    public static bool PrecheckCacheEntry(string? name)
    {
        if (IsExcludedCacheEntry(name)) return false;
        var lowered = name!.Trim().ToLowerInvariant();
        if (SensitiveCachePrefixes.Any(prefix => lowered.StartsWith(prefix, StringComparison.Ordinal))) return false;
        if (CleanerSupport.LooksLikePackageFamilyName(name.Trim())) return !CleanerSupport.IsProtectedOwner(name);
        return SafePlainNameCaches.Contains(lowered);
    }
}
