// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the pure rules around the uninstaller in upstream Sources/Vorssaint/Services/CommandBar/CommandBarCatalog.swift (the
// "uninstall.browse" / "uninstall.finder" navigation rows, uninstallEntries, uninstallSelectionEntries), the uninstall keys and flow of
// CommandBarService.swift (handleUninstallKey, beginUninstallReview's warning, finishUninstallReview), and AppUninstaller's
// removeCommandBarState / CommandBarService.removeApplicationState (which shortcuts, aliases, pins, hidden rows and usage a removed
// program takes with it). Everything is plain data: the tests of upstream's UninstallerCommandBarCleanupTests drive scheduling and
// preferences, which here are the App's job. Windows changes: no Finder selection (the second navigation row keeps its id "uninstall.finder"
// but acts on the program selected in the Start menu or Programs list), no Option and Command, programs instead of bundles.
namespace Notchly.Core.Uninstall;

/// <summary>A row the uninstaller adds to the command bar, as plain data.</summary>
/// <param name="Id">The row id.</param>
/// <param name="StableKey">The key that survives restarts, for pins, aliases, hidden rows, shortcuts and usage.</param>
/// <param name="Title">The row title.</param>
/// <param name="Subtitle">The row subtitle.</param>
/// <param name="CountsUsage">Whether picking the row counts toward learned ranking. A navigation row never does.</param>
/// <param name="KeepsBarOpen">Whether the bar stays open after the row runs.</param>
/// <param name="Keywords">Extra words that find the row.</param>
/// <param name="ProgramId">The program a row opens the review for, or null.</param>
/// <param name="RevealPath">The folder the "show in Explorer" action opens, or null.</param>
public sealed record UninstallRow(
    string Id,
    string StableKey,
    string Title,
    string Subtitle,
    bool CountsUsage,
    bool KeepsBarOpen,
    string Keywords = "",
    string? ProgramId = null,
    string? RevealPath = null);

/// <summary>A key that reaches the uninstall review while the bar shows it.</summary>
public enum UninstallKey { Escape, Return, Tab, Space, Up, Down, Other }

/// <summary>What the bar does with it.</summary>
public enum UninstallKeyAction
{
    /// <summary>The key belongs to the native control that has focus.</summary>
    PassThrough,
    /// <summary>Leave the review (or just the package confirmation).</summary>
    StepBack,
    /// <summary>Run the review's main action, from the search field.</summary>
    RunSelected,
}

/// <summary>The steps of the command bar's uninstall flow.</summary>
public enum UninstallFlowMode { Search, Review, PackageConfirm }

/// <summary>The stable keys a removed program takes with it.</summary>
/// <param name="TargetKeys">The row keys (shortcuts, aliases, pins, hidden rows) to drop.</param>
/// <param name="UsageKeys">The usage keys to drop: the target keys plus "app.&lt;path&gt;" for each removed path.</param>
public sealed record UninstallCleanupKeys(IReadOnlySet<string> TargetKeys, IReadOnlySet<string> UsageKeys);

public static class UninstallCommandBar
{
    public const string ActionRowId = "action.uninstaller";
    public const string BrowseRowId = "uninstall.browse";
    public const string SelectedRowId = "uninstall.finder";
    public const string SelectionRowId = "selection.uninstall";

    public const string FeatureTitle = "Uninstaller";
    public const string BrowseTitle = "Uninstall Application";
    public const string SelectedTitle = "Uninstall the selected program";
    public const string ProgramSubtitle = "Program";
    public const string RemovingWarning = "Removing…";
    public const string SelectionUnavailableWarning = "Select a program that can be removed, or choose another from the list.";
    public const string ConfirmationExpiredText = "This confirmation is no longer valid. Review the current items and confirm again.";
    public const string CleanupConfirmText = "If you removed this program to uninstall it, confirm to remove its selected data too. If the program is updating, cancel to keep its data.";

    /// <summary>"Uninstall {0}…" for a program's own row and its action.</summary>
    public const string UninstallProgramFormat = "Uninstall {0}…";

    /// <summary>
    /// The uninstaller's own rows: the settings row whenever the feature is installed, and the two navigation rows only when the person turned the
    /// command bar integration on. Nothing while the feature is uninstalled.
    /// </summary>
    public static List<UninstallRow> NavigationRows(bool featureAvailable, bool commandBarEnabled)
    {
        var rows = new List<UninstallRow>();
        if (!featureAvailable) return rows;
        rows.Add(new UninstallRow(ActionRowId, ActionRowId, FeatureTitle, FeatureTitle, CountsUsage: true, KeepsBarOpen: false));
        if (!commandBarEnabled) return rows;
        // A habit boost on these rows could outweigh the selection row's fixed rank bias after enough clicks, putting the wrong "Uninstall"
        // row first; a plain navigation entry has no business competing on habit.
        rows.Add(new UninstallRow(BrowseRowId, BrowseRowId, BrowseTitle, FeatureTitle, CountsUsage: false, KeepsBarOpen: true));
        rows.Add(new UninstallRow(SelectedRowId, SelectedRowId, SelectedTitle, FeatureTitle, CountsUsage: false, KeepsBarOpen: true));
        return rows;
    }

    /// <summary>
    /// One row per installed program the uninstaller will take, offered only inside the "Uninstall Application" browse, never in the flat search
    /// pool. <paramref name="acceptedIds"/> holds the ids the uninstaller's own check accepted during the background scan.
    /// </summary>
    public static List<UninstallRow> ProgramRows(
        IEnumerable<InstalledProgram> programs,
        IReadOnlySet<string> acceptedIds,
        bool featureAvailable,
        bool commandBarEnabled,
        ThisAppIdentity? thisApp = null)
    {
        if (!featureAvailable || !commandBarEnabled) return [];
        var own = thisApp ?? ThisAppIdentity.Default;
        return programs
            .Where(p => !p.IsSystemComponent && !own.Matches(p) && acceptedIds.Contains(p.Id))
            .Select(p => new UninstallRow(
                "uninstall." + p.Id,
                StableKey(p),
                p.ShownName,
                ProgramSubtitle,
                CountsUsage: true,
                KeepsBarOpen: false,
                Keywords: string.Join(' ', UninstallNames.DisplayNames(p.DisplayName, p.InstallLocation is { Length: 0 } or null ? null : RemovalPaths.LastComponent(p.InstallLocation), p.SubKeyName, null)),
                ProgramId: p.Id,
                RevealPath: p.InstallLocation))
            .ToList();
    }

    /// <summary>
    /// The single row for whatever program is selected outside the bar, so uninstalling it never needs the picker first. A program the uninstaller
    /// would refuse gets no row.
    /// </summary>
    public static UninstallRow? SelectionRow(InstalledProgram? selected, bool featureAvailable, bool commandBarEnabled, UninstallContext? context = null)
    {
        if (!featureAvailable || !commandBarEnabled || selected is null || UninstallPolicy.SelectionFor(selected, context) is null) return null;
        var name = selected.ShownName;
        return new UninstallRow(SelectionRowId, SelectionRowId, string.Format(UninstallProgramFormat, name), FeatureTitle,
            CountsUsage: true, KeepsBarOpen: false, Keywords: string.Format(UninstallProgramFormat, name), ProgramId: selected.Id, RevealPath: selected.InstallLocation);
    }

    /// <summary>
    /// The stable key of a program's row: its product code or package family when it has one, so every copy and version shares a shortcut, alias or
    /// pin; otherwise its list id.
    /// </summary>
    public static string StableKey(InstalledProgram program)
    {
        var id = StableId(program);
        return id is null ? "uninstall." + program.Id : "uninstall.bundle." + id;
    }

    /// <summary>The program identifier shared by every copy of the program: product code, else package family name; null when there is none.</summary>
    public static string? StableId(InstalledProgram program) =>
        !string.IsNullOrWhiteSpace(program.ProductCode) ? program.ProductCode!.Trim()
        : !string.IsNullOrWhiteSpace(program.PackageFamilyName) ? program.PackageFamilyName!.Trim() : null;

    /// <summary>The warning shown when a program cannot be reviewed: a running removal wins over "not removable".</summary>
    public static string Warning(bool isRemoving) => isRemoving ? RemovingWarning : SelectionUnavailableWarning;

    /// <summary>
    /// What a key does in the uninstall review. Escape steps back; Return acts only from the search field, so Return on a focused checkbox
    /// cannot submit a removal instead; Tab, Space and the arrows belong to the native control.
    /// </summary>
    public static UninstallKeyAction HandleKey(UninstallKey key, bool searchFieldFocused)
    {
        if (key == UninstallKey.Escape) return UninstallKeyAction.StepBack;
        if (key == UninstallKey.Return && searchFieldFocused) return UninstallKeyAction.RunSelected;
        return UninstallKeyAction.PassThrough;
    }

    /// <summary>Where Escape goes: the package confirmation returns to the review, the review to search, search closes the bar.</summary>
    public static UninstallFlowMode? StepBack(UninstallFlowMode mode) => mode switch
    {
        UninstallFlowMode.PackageConfirm => UninstallFlowMode.Review,
        UninstallFlowMode.Review => UninstallFlowMode.Search,
        _ => null,
    };

    /// <summary>
    /// Typing or pasting a new query leaves both uninstall steps (and drops any pending Explorer request) but keeps that query. A removal in progress is
    /// never discarded by this: the session refuses to reset while it runs.
    /// </summary>
    public static bool NewQueryLeavesFlow(UninstallFlowMode mode) => mode != UninstallFlowMode.Search;

    /// <summary>Whether the review's primary action is a removal that needs the package confirmation first (a package manages the program).</summary>
    public static UninstallFlowMode ConfirmDestination(bool packageManaged) => packageManaged ? UninstallFlowMode.PackageConfirm : UninstallFlowMode.Review;

    /// <summary>
    /// After a finished review: the program leaves the browse list and the selection row only when its entry is confirmed absent. A failed or cancelled
    /// removal keeps a program that is still installed in both lists.
    /// </summary>
    public static bool RemoveFromListsAfterReview(ProbeStatus programProbe) => RemovalPaths.IsConfirmedAbsent(programProbe);

    /// <summary>
    /// Whether a removal needs a scan of the remaining programs: only a program with bundle-wide (product code or package) state needs the check that
    /// another copy remains. Path-specific state goes without it.
    /// </summary>
    public static bool NeedsRemainingScan(string? stableId, bool hasStoredSharedState) => stableId is not null && hasStoredSharedState;

    /// <summary>
    /// The keys a removed program takes with it. A removed path loses its own state ("uninstall.&lt;path&gt;", "app.&lt;path&gt;"); the program-wide
    /// choices ("uninstall.bundle.&lt;id&gt;", "app.bundle.&lt;id&gt;") stay until the last copy the bar can list is gone.
    /// </summary>
    /// <param name="stableId">The program's shared identifier, or null.</param>
    /// <param name="removedPaths">The removed program's install paths.</param>
    /// <param name="hasStoredSharedState">Preferences stored under the shared identifier exist.</param>
    /// <param name="remainingIds">The shared identifiers of the programs still installed (read only when needed).</param>
    public static UninstallCleanupKeys CleanupKeys(string? stableId, IEnumerable<string> removedPaths, bool hasStoredSharedState, IReadOnlySet<string> remainingIds)
    {
        var shared = NeedsRemainingScan(stableId, hasStoredSharedState) ? [stableId!] : new List<string>();
        var ids = shared.Where(id => !remainingIds.Contains(id, StringComparer.OrdinalIgnoreCase));
        var paths = removedPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        var target = CommandBar.CommandBarRowShortcuts.ApplicationStableKeys(ids, paths);
        var usage = new HashSet<string>(target, StringComparer.Ordinal);
        foreach (var path in paths) usage.Add("app." + path);
        return new UninstallCleanupKeys(target, usage);
    }
}
