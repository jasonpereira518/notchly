// SPDX-License-Identifier: GPL-3.0-or-later
// Port of UninstallerSupport.searchFolders / SearchFolder / Kind and the scanRoots list of AppUninstaller from upstream
// Sources/Vorssaint/Services/Uninstall/. Upstream searched the Library folders (Application Support, Caches, Preferences, Containers,
// Group Containers, LaunchAgents ...), the user's dot folders, the Darwin cache and temp folders and the install receipts; the
// uninstaller never touched the Desktop or Documents. Windows searches %APPDATA%, %LOCALAPPDATA%, %PROGRAMDATA%, the package data
// under %LOCALAPPDATA%\Packages, the Start menu and Startup folders, MSI/Burn package caches, crash dumps, and three named sources
// that are not folders (HKCU/HKLM Software vendor keys, Run key value names and scheduled task names), which the App lists as names
// and Core matches. Kind replaces upstream's support / caches / preferences / containers / logs / state / other.
namespace Notchly.Core.Uninstall;

/// <summary>What a search location holds. Shown as the group a leftover is listed under.</summary>
public enum SearchFolderKind
{
    /// <summary>%APPDATA% (roaming settings and data).</summary>
    Roaming,
    /// <summary>%LOCALAPPDATA% (caches, local data, per-user installs).</summary>
    Local,
    /// <summary>%PROGRAMDATA% (machine-wide data and package caches).</summary>
    ProgramData,
    /// <summary>%LOCALAPPDATA%\Packages (packaged app data, named by package family).</summary>
    PackageData,
    /// <summary>Start menu program folders, user and common.</summary>
    StartMenu,
    /// <summary>Startup folders, user and common.</summary>
    Startup,
    /// <summary>Registry keys and values: Software vendor keys and Run values.</summary>
    Registry,
    /// <summary>Scheduled task names.</summary>
    Task,
    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>
/// One location the leftover scan lists. A location that is not a folder (Registry, Task) is listed by the App as names and matched by the same
/// rules; its <see cref="Path"/> is then a registry key path or "\" for the task root.
/// </summary>
/// <param name="Path">The folder, registry key or task root that is listed.</param>
/// <param name="Kind">What it holds.</param>
/// <param name="ExtraChildDepth">Unmatched entries are opened this many levels to catch vendor\app nesting such as AppData\Vendor\App.</param>
/// <param name="CrashReporter">A dump folder: names may start with the program's name followed by "_", "-" or ".".</param>
/// <param name="ReadsOwnerMetadata">The App also reads each entry's own identifier (a package data folder's owner).</param>
/// <param name="AllowsNameMatches">Display names are useful but ambiguous. Sensitive roots accept exact identifiers only.</param>
/// <param name="RequiresExactOwner">The root names data by package family or product code; a name alone is never proof.</param>
/// <param name="NeedsAdministrator">Removing from this location needs elevation (ProgramData, HKLM, common Start menu).</param>
/// <param name="IsFileSystem">A real folder (true) or a named-entry source such as the registry or the task list (false).</param>
public sealed record SearchFolder(
    string Path,
    SearchFolderKind Kind,
    int ExtraChildDepth = 0,
    bool CrashReporter = false,
    bool ReadsOwnerMetadata = false,
    bool AllowsNameMatches = true,
    bool RequiresExactOwner = false,
    bool NeedsAdministrator = false,
    bool IsFileSystem = true);

/// <summary>The special folders the search starts from, as the App resolved them.</summary>
/// <param name="AppData">%APPDATA%.</param>
/// <param name="LocalAppData">%LOCALAPPDATA%.</param>
/// <param name="ProgramData">%PROGRAMDATA%.</param>
/// <param name="UserProfile">%USERPROFILE%.</param>
/// <param name="StartMenuPrograms">The user's Start menu Programs folder; null derives it from AppData.</param>
/// <param name="CommonStartMenuPrograms">The common Start menu Programs folder; null derives it from ProgramData.</param>
/// <param name="Startup">The user's Startup folder; null derives it from the Start menu.</param>
/// <param name="CommonStartup">The common Startup folder; null derives it from the common Start menu.</param>
public sealed record SearchEnvironment(
    string AppData,
    string LocalAppData,
    string ProgramData,
    string UserProfile,
    string? StartMenuPrograms = null,
    string? CommonStartMenuPrograms = null,
    string? Startup = null,
    string? CommonStartup = null)
{
    /// <summary>The user's Start menu programs folder.</summary>
    public string UserStartMenu => StartMenuPrograms ?? AppData.TrimEnd('\\') + @"\Microsoft\Windows\Start Menu\Programs";

    /// <summary>The common Start menu programs folder.</summary>
    public string CommonStartMenu => CommonStartMenuPrograms ?? ProgramData.TrimEnd('\\') + @"\Microsoft\Windows\Start Menu\Programs";

    /// <summary>The user's Startup folder.</summary>
    public string UserStartup => Startup ?? UserStartMenu + @"\Startup";

    /// <summary>The common Startup folder.</summary>
    public string AllUsersStartup => CommonStartup ?? CommonStartMenu + @"\Startup";
}

/// <summary>How the scan groups its rows. The program itself comes first, then the folders in this order, larger first within a group.</summary>
public enum LeftoverCategory
{
    App, Roaming, Local, ProgramData, PackageData, StartMenu, Startup, Registry, Task, Other,
}

public static class LeftoverCategories
{
    /// <summary>The group a search location's findings are listed under.</summary>
    public static LeftoverCategory For(SearchFolderKind kind) => kind switch
    {
        SearchFolderKind.Roaming => LeftoverCategory.Roaming,
        SearchFolderKind.Local => LeftoverCategory.Local,
        SearchFolderKind.ProgramData => LeftoverCategory.ProgramData,
        SearchFolderKind.PackageData => LeftoverCategory.PackageData,
        SearchFolderKind.StartMenu => LeftoverCategory.StartMenu,
        SearchFolderKind.Startup => LeftoverCategory.Startup,
        SearchFolderKind.Registry => LeftoverCategory.Registry,
        SearchFolderKind.Task => LeftoverCategory.Task,
        _ => LeftoverCategory.Other,
    };

    /// <summary>The sort rank of a group (the program is rank 0).</summary>
    public static int SortRank(LeftoverCategory category) => (int)category;
}

/// <summary>Which leftovers start checked, and why.</summary>
public static class LeftoverPolicy
{
    /// <summary>
    /// Everything is unchecked unless the evidence is exact: a folder or key named by the program's own package family name or MSI product
    /// code. A vendor+app nesting, a name token or an identifier prefix is shown but starts unchecked, and so does everything when the
    /// program was already removed before the review opened (a cleanup offer after the fact). The program row itself always starts checked.
    /// </summary>
    public const string Rule = "Only an exact package family name or product code starts checked; every name-based match starts unchecked.";

    /// <summary>Whether a match starts checked.</summary>
    public static bool StartsChecked(LeftoverMatch match) => match == LeftoverMatch.Exact;

    /// <summary>Whether a match starts checked; after the fact (the program is already gone) nothing does.</summary>
    public static bool StartsChecked(LeftoverMatch match, bool programAlreadyRemoved) => !programAlreadyRemoved && StartsChecked(match);

    /// <summary>The substrings that mark a path only an administrator may remove: Program Files, ProgramData, Windows and the machine registry.</summary>
    public static readonly IReadOnlyList<string> AdministratorPathMarkers =
    [
        @"\Program Files\", @"\Program Files (x86)\", @"\ProgramData\", @"\Windows\", @"HKLM\", @"HKEY_LOCAL_MACHINE\",
    ];

    /// <summary>
    /// Whether a failed removal could have worked with administrator rights. Only machine-wide locations are gated by that permission; an item
    /// kept back for ownership or identity reasons would fail exactly the same with it granted, so offering elevation there misleads.
    /// (Upstream: <c>failureNeedsFullDiskAccess</c>.)
    /// </summary>
    public static bool FailureNeedsAdministrator(IEnumerable<string> paths) =>
        paths.Any(path => AdministratorPathMarkers.Any(marker => path.Contains(marker, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The symbol a finished removal shows: a check for a removal that took everything, a warning when anything was left behind.</summary>
    public static string DoneSymbol(bool hasLeftovers) => hasLeftovers ? WarningGlyph : CheckGlyph;

    /// <summary>Segoe Fluent Icons "Warning".</summary>
    public const string WarningGlyph = "";

    /// <summary>Segoe Fluent Icons "CompletedSolid".</summary>
    public const string CheckGlyph = "";
}

public static class LeftoverSearch
{
    private static readonly string[] PersonalFolders =
    [
        @"\Desktop", @"\Documents", @"\Downloads", @"\Music", @"\Pictures", @"\Videos", @"\Favorites", @"\Contacts", @"\Saved Games",
    ];

    /// <summary>
    /// The locations the leftover scan lists. File system locations first, then the registry and task names the App lists as named entries.
    /// Personal folders (Desktop, Documents, Downloads, Pictures ...) are never among them.
    /// </summary>
    public static List<SearchFolder> SearchFolders(SearchEnvironment env)
    {
        var result = new List<SearchFolder>
        {
            new(env.AppData, SearchFolderKind.Roaming, ExtraChildDepth: 2),
            new(env.LocalAppData, SearchFolderKind.Local, ExtraChildDepth: 2),
            new(Join(env.LocalAppData, "Programs"), SearchFolderKind.Local, ExtraChildDepth: 1),
            new(Join(env.LocalAppData, "CrashDumps"), SearchFolderKind.Local, CrashReporter: true),
            new(env.ProgramData, SearchFolderKind.ProgramData, ExtraChildDepth: 2, NeedsAdministrator: true),
            new(Join(env.ProgramData, "Package Cache"), SearchFolderKind.ProgramData, AllowsNameMatches: false, RequiresExactOwner: true, NeedsAdministrator: true),
            new(Join(env.LocalAppData, "Packages"), SearchFolderKind.PackageData, ReadsOwnerMetadata: true, AllowsNameMatches: false, RequiresExactOwner: true),
            new(env.UserStartMenu, SearchFolderKind.StartMenu, ExtraChildDepth: 1),
            new(env.CommonStartMenu, SearchFolderKind.StartMenu, ExtraChildDepth: 1, NeedsAdministrator: true),
            new(env.UserStartup, SearchFolderKind.Startup),
            new(env.AllUsersStartup, SearchFolderKind.Startup, NeedsAdministrator: true),
            new(Join(env.UserProfile, ".config"), SearchFolderKind.Other, AllowsNameMatches: false),
            new(@"HKCU\Software", SearchFolderKind.Registry, ExtraChildDepth: 1, IsFileSystem: false),
            new(@"HKLM\SOFTWARE", SearchFolderKind.Registry, ExtraChildDepth: 1, NeedsAdministrator: true, IsFileSystem: false),
            new(@"HKLM\SOFTWARE\WOW6432Node", SearchFolderKind.Registry, ExtraChildDepth: 1, NeedsAdministrator: true, IsFileSystem: false),
            new(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", SearchFolderKind.Registry, IsFileSystem: false),
            new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", SearchFolderKind.Registry, NeedsAdministrator: true, IsFileSystem: false),
            new(@"\", SearchFolderKind.Task, ExtraChildDepth: 1, IsFileSystem: false),
        };
        return result;
    }

    /// <summary>
    /// The folders a removal path must lie under (upstream's <c>scanRoots</c>): the file system search locations, the Start menu and Startup
    /// folders among them. A registry key or a task is removed through its own API and is not a path.
    /// </summary>
    public static List<string> AllowedRoots(SearchEnvironment env) =>
        SearchFolders(env).Where(f => f.IsFileSystem).Select(f => f.Path).ToList();

    /// <summary>Whether a path lies in a personal folder, which the scan never reads and the removal never touches.</summary>
    public static bool IsPersonalFolderPath(string path)
    {
        var normalized = (RemovalPaths.Normalize(path) ?? "") + @"\";
        return PersonalFolders.Any(p => normalized.Contains(p + @"\", StringComparison.OrdinalIgnoreCase));
    }

    private static string Join(string root, string child) => root.TrimEnd('\\') + "\\" + child;
}
