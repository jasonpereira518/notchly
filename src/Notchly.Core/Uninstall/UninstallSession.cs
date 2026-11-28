// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the state half of upstream Sources/Vorssaint/Services/Uninstall/AppUninstaller.swift (Phase, Target, Category, Leftover,
// select / deliverWhenReady, setInclude / setAllIncluded / bulkSelection, selectedSize / totalSize, canRemoveSelected, isRemoving,
// the Homebrew confirmation, retry, reset, finishRemovalAfterHomebrew, canOfferTrashCleanup, dedupe and the category sort) and of
// UninstallerSupport.BulkSelection, ScanCancellation and doneSymbol. Everything is a decision over facts the caller reads (the
// current program list through a lookup delegate, the scan result, the package manager's answer); there is no file IO, no dispatch
// queue and no dialog. Windows changes: Homebrew becomes the winget package manager (a program whose WingetId is known); the Trash
// cleanup offer becomes a cleanup offer for a program that was removed outside Notchly (a Recycle Bin move or a vanished program
// entry); the file identity (device, inode) becomes a FileStamp (volume serial, file index).
namespace Notchly.Core.Uninstall;

/// <summary>What a finished removal needs to compare a path with a later look at it: the volume serial number and file index.</summary>
public readonly record struct FileStamp(long Volume, long Index);

/// <summary>
/// Cancellation for one leftover scan. The UI thread cancels it; the scan's background work reads it between steps and stops early instead of
/// walking every folder for a result nobody is waiting for. (Upstream used a lock around a flag; a volatile flag does the same here.)
/// </summary>
public sealed class ScanCancellation
{
    private volatile bool _cancelled;

    public bool IsCancelled => _cancelled;

    public void Cancel() => _cancelled = true;
}

/// <summary>What a select-all control shows for the leftover rows: nothing chosen, everything chosen, or some of each.</summary>
public enum BulkSelection { None, Some, All }

public static class BulkSelectionRules
{
    /// <summary>The state for a count of included rows out of a total (an empty list or nothing chosen reads None).</summary>
    public static BulkSelection From(int included, int total)
    {
        if (total == 0 || included == 0) return BulkSelection.None;
        return included >= total ? BulkSelection.All : BulkSelection.Some;
    }

    /// <summary>The choice the next click applies: anything short of all fills in the rest, a full selection clears.</summary>
    public static bool NextInclude(this BulkSelection state) => state != BulkSelection.All;
}

/// <summary>One row of the checklist: something the uninstaller found, or the program itself.</summary>
/// <param name="Path">The item's path (a registry key path or a task name for a named entry).</param>
/// <param name="Category">The group it is shown under; the program itself is <see cref="LeftoverCategory.App"/>.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="OwnerId">The identifier the item is credited to, re-checked before removal.</param>
/// <param name="EvidenceId">The identifier its name or metadata carried.</param>
/// <param name="Confidence">How sure the match is.</param>
/// <param name="Stamp">Its file identity when it was found, compared again before removal.</param>
/// <param name="Include">Whether it is checked.</param>
public sealed record Leftover(
    string Path,
    LeftoverCategory Category = LeftoverCategory.App,
    long Size = 0,
    string? OwnerId = null,
    string? EvidenceId = null,
    LeftoverMatch Confidence = LeftoverMatch.Exact,
    FileStamp? Stamp = null,
    bool Include = true)
{
    /// <summary>A stable identity for the row; two rows with the same fields are still different rows.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The last component of the path.</summary>
    public string Name => RemovalPaths.LastComponent(Path);
}

/// <summary>The program the checklist is about.</summary>
/// <param name="Name">The name shown.</param>
/// <param name="Key">The identity key (registry key path or package full name).</param>
/// <param name="ProgramId">The entry's id in the program list.</param>
public sealed record UninstallTarget(string Name, string Key, string ProgramId);

public enum UninstallPhase { Empty, Scanning, Results, Removing, Done }

/// <summary>What a finished removal reports: the bytes freed and the rows that could not be removed.</summary>
public sealed record UninstallDone(long Freed, IReadOnlyList<Leftover> Failed)
{
    /// <summary>Whether anything was left behind. A done state must not report success over its own survivors.</summary>
    public bool HasLeftovers => Failed.Count > 0;

    /// <summary>The glyph the done state shows.</summary>
    public string Symbol => LeftoverPolicy.DoneSymbol(HasLeftovers);

    /// <summary>Whether the failures could have worked with administrator rights.</summary>
    public bool NeedsAdministrator => LeftoverPolicy.FailureNeedsAdministrator(Failed.Select(f => f.Path));
}

/// <summary>A program removed outside Notchly, offered for a cleanup of what it left behind.</summary>
/// <param name="Selection">The verified entry that was removed.</param>
/// <param name="OriginalPath">Where its files were installed (an Applications-style folder), for the absence check.</param>
public sealed record CleanupOffer(Selection Selection, string OriginalPath);

/// <summary>The winget package manager's work on a package, as the App observes it.</summary>
public sealed record PackageManagerOperation(string PackageId, bool IsUninstall, bool IsActive);

/// <summary>The package manager's answer to "does a package own this program".</summary>
public readonly record struct PackageAnswer(bool Succeeded, string? PackageId)
{
    /// <summary>No package owns it.</summary>
    public static PackageAnswer Unmanaged => new(true, null);

    /// <summary>A package owns it.</summary>
    public static PackageAnswer Managed(string packageId) => new(true, packageId);

    /// <summary>The check could not be completed; it authorises no removal route.</summary>
    public static PackageAnswer Failed => new(false, null);
}

/// <summary>What the package confirmation showed, since the panel, Settings and the command bar share this session and can change it while it is open.</summary>
public sealed record PackageRemovalConfirmation(string PackageId, string TargetKey, IReadOnlySet<Guid> SelectedIds);

/// <summary>What starting a removal hands the App.</summary>
/// <param name="Chosen">The checked rows, in checklist order (the program first).</param>
/// <param name="NeedsPackageRecheck">A cleanup offer must ask the package manager again before anything is removed.</param>
public sealed record RemovalStart(IReadOnlyList<Leftover> Chosen, bool NeedsPackageRecheck);

public enum PackageFinish
{
    /// <summary>The completion did not belong to this checklist; nothing changed.</summary>
    Ignored,
    /// <summary>Only the program was selected and it is gone: done.</summary>
    Done,
    /// <summary>The rest of the checked rows still need removing (call <see cref="UninstallSession.BeginRemoval"/>).</summary>
    RemoveRest,
    /// <summary>The package manager reported success but the program's absence could not be confirmed: the failure stays visible.</summary>
    Failed,
}

/// <summary>The uninstaller's state machine. One instance is shared by the settings page, the island panel and the command bar.</summary>
public sealed class UninstallSession
{
    private readonly Func<string, InstalledProgram?> _lookup;
    private readonly UninstallContext? _context;
    private List<Leftover> _items = [];
    private HashSet<string> _allowedRemovalPaths = new(StringComparer.OrdinalIgnoreCase);
    private Func<bool>? _offerIsCurrent;
    private int _scanCounter;
    private int _activeScan;
    private IReadOnlyList<Leftover>? _scanned;
    private PackageAnswer? _answer;
    private UninstallDone? _done;

    /// <param name="lookup">Finds the current program entry by identity key (registry key path or package full name), or null.</param>
    /// <param name="context">The refusal rules' settings; null for the defaults.</param>
    public UninstallSession(Func<string, InstalledProgram?> lookup, UninstallContext? context = null)
    {
        _lookup = lookup;
        _context = context;
    }

    public UninstallPhase Phase { get; private set; } = UninstallPhase.Empty;

    public UninstallTarget? Target { get; private set; }

    public Selection? TargetSelection { get; private set; }

    public CleanupOffer? Offer { get; private set; }

    /// <summary>The package that manages the selected program (winget id), or null.</summary>
    public string? PackageId { get; private set; }

    /// <summary>The package check failed: the review stays but neither removal route is authorised.</summary>
    public bool PackageCheckFailed { get; private set; }

    /// <summary>The program the last selection turned down, so the empty state can say why. An accepted selection or a reset clears it.</summary>
    public RefusedProgram? Refusal { get; private set; }

    /// <summary>What the package manager is doing now; set by the App from the operation's status.</summary>
    public PackageManagerOperation? PackageOperation { get; set; }

    /// <summary>Bytes the package manager's removal of the program freed, credited only after the program's absence was confirmed.</summary>
    public long PackageRemovalSize { get; private set; }

    /// <summary>The package manager already removed the program itself.</summary>
    public bool PackageRemovedApplication { get; private set; }

    /// <summary>The result once the phase is Done.</summary>
    public UninstallDone? Done => Phase == UninstallPhase.Done ? _done : null;

    /// <summary>The scan whose result is awaited; late answers for any other scan are dropped.</summary>
    public int ActiveScan => _activeScan;

    public IReadOnlyList<Leftover> Items => _items;

    /// <summary>The paths a removal may take (what the scan found).</summary>
    public IReadOnlySet<string> AllowedRemovalPaths => _allowedRemovalPaths;

    public long SelectedSize => _items.Where(i => i.Include).Sum(i => i.Size);

    public long TotalSize => _items.Sum(i => i.Size);

    /// <summary>What the select-all checkbox above the results shows for the rows.</summary>
    public BulkSelection Bulk => BulkSelectionRules.From(_items.Count(i => i.Include), _items.Count);

    /// <summary>The package, when the program row is checked (the package manager removes the program).</summary>
    public string? SelectedPackage => _items.Any(i => i.Category == LeftoverCategory.App && i.Include) ? PackageId : null;

    public bool IsRemovingWithPackageManager =>
        SelectedPackage is { } package && PackageOperation is { IsUninstall: true, IsActive: true } operation && operation.PackageId == package;

    public bool IsRemoving => Phase == UninstallPhase.Removing || IsRemovingWithPackageManager;

    public bool CanRemoveSelected => Phase == UninstallPhase.Results && !IsRemoving && !PackageCheckFailed && _items.Any(i => i.Include);

    /// <summary>What the package confirmation shows, or null when removal is not possible or no package manages the program.</summary>
    public PackageRemovalConfirmation? RemovalConfirmation =>
        CanRemoveSelected && SelectedPackage is { } package && Target is { } target
            ? new PackageRemovalConfirmation(package, target.Key, _items.Where(i => i.Include).Select(i => i.Id).ToHashSet())
            : null;

    /// <summary>
    /// Whether a confirmation still describes this checklist: the same program, package and checked rows, with the program still current. A
    /// confirmation for other rows, another package or another program runs nothing.
    /// </summary>
    /// <param name="packageManagerBusy">Another package operation is running.</param>
    public bool ConfirmationIsValid(PackageRemovalConfirmation confirmation, bool packageManagerBusy = false) =>
        CanRemoveSelected && !packageManagerBusy
        && Target?.Key == confirmation.TargetKey
        && TargetSelection?.IsCurrent(_lookup) == true
        && SelectedPackage == confirmation.PackageId
        && _items.Where(i => i.Include).Select(i => i.Id).ToHashSet().SetEquals(confirmation.SelectedIds);

    /// <summary>An unsolicited offer must not replace a checklist the person is using.</summary>
    public bool CanOfferCleanup(CleanupOffer offer, bool offerIsCurrent) => Phase switch
    {
        UninstallPhase.Empty or UninstallPhase.Done => TargetSelection?.Identity != offer.Selection.Identity && offerIsCurrent,
        _ => false,
    };

    // MARK: Selection and scan

    /// <summary>
    /// Accepts a program and starts a scan for its leftovers. Returns false when a removal is running or a rule refused the program; the
    /// reason is in <see cref="Refusal"/>. A program that is already gone must come with a cleanup offer that is still current, and no
    /// package operation may be running.
    /// </summary>
    public bool Select(InstalledProgram program, CleanupOffer? offer = null, Func<bool>? offerIsCurrent = null, bool programAlreadyRemoved = false)
    {
        if (IsRemoving) return false;
        var result = UninstallPolicy.Evaluate(program, _context);
        if (!result.IsSuccess)
        {
            Refusal = new RefusedProgram(program.ShownName, result.Error);
            return false;
        }
        var selection = result.Value;
        Refusal = null;
        if (programAlreadyRemoved || offer is not null)
        {
            if (offer is null || offer.Selection != selection || PackageOperation is { IsActive: true } || offerIsCurrent?.Invoke() != true)
            {
                Refusal = new RefusedProgram(program.ShownName, Uninstall.Refusal.UnverifiedRecycleBinMove);
                return false;
            }
        }
        Target = new UninstallTarget(program.ShownName, selection.Identity.Key, program.Id);
        TargetSelection = selection;
        Offer = offer;
        _offerIsCurrent = offerIsCurrent;
        ClearPackageState();
        _items = [];
        _allowedRemovalPaths = new(StringComparer.OrdinalIgnoreCase);
        // A new selection supersedes any scan still running, even for the same program, so only this scan can deliver results.
        _activeScan = ++_scanCounter;
        _scanned = null;
        _answer = null;
        Phase = UninstallPhase.Scanning;
        return true;
    }

    /// <summary>The scan finished. Dropped when the scan was cancelled or superseded.</summary>
    public void ScanFinished(int scan, IReadOnlyList<Leftover> found)
    {
        if (scan != _activeScan || Phase != UninstallPhase.Scanning) return;
        _scanned = found;
        DeliverWhenReady();
    }

    /// <summary>The package manager answered. The answer alone does not end the scan; the results show once both are in, in either order.</summary>
    public void PackageAnswered(int scan, PackageAnswer answer)
    {
        if (scan != _activeScan || Phase != UninstallPhase.Scanning) return;
        _answer = answer;
        DeliverWhenReady();
    }

    private void DeliverWhenReady()
    {
        // Drop the result if the user picked a different program (or reset) while this scan was running: never show A's files under B.
        if (_scanned is null || _answer is not { } answer || Phase != UninstallPhase.Scanning || TargetSelection is not { } selection) return;
        if (!selection.IsCurrent(_lookup))
        {
            Reset();
            return;
        }
        if (Offer is not null)
        {
            if (_offerIsCurrent?.Invoke() != true || PackageOperation is { IsActive: true })
            {
                var name = Target?.Name ?? selection.Program.ShownName;
                Reset();
                Refusal = new RefusedProgram(name, Uninstall.Refusal.UnverifiedRecycleBinMove);
                return;
            }
            // A package still owning the original install may be updating or waiting to reinstall: keep its data.
            if (answer is { Succeeded: true, PackageId: not null })
            {
                var name = Target?.Name ?? selection.Program.ShownName;
                Reset();
                Refusal = new RefusedProgram(name, Uninstall.Refusal.UnverifiedRecycleBinMove);
                return;
            }
        }
        _items = _scanned.ToList();
        if (answer.Succeeded)
        {
            PackageId = answer.PackageId;
            PackageCheckFailed = false;
        }
        else
        {
            PackageId = null;
            PackageCheckFailed = true;
        }
        _allowedRemovalPaths = new HashSet<string>(_items.Select(i => RemovalPaths.Normalize(i.Path) ?? i.Path), StringComparer.OrdinalIgnoreCase);
        _activeScan = 0;
        _scanned = null;
        Phase = UninstallPhase.Results;
    }

    /// <summary>Checks or clears one row; refused while a removal runs.</summary>
    public void SetInclude(bool include, Guid id)
    {
        if (IsRemoving) return;
        var index = _items.FindIndex(i => i.Id == id);
        if (index < 0) return;
        _items[index] = _items[index] with { Include = include };
    }

    /// <summary>Checks or clears every detected row at once. Like a single row, it refuses to change a removal that already started.</summary>
    public void SetAllIncluded(bool include)
    {
        if (IsRemoving) return;
        _items = _items.Select(i => i with { Include = include }).ToList();
    }

    /// <summary>Checks the package check again for the same program.</summary>
    public void RetryPackageCheck()
    {
        if (Phase != UninstallPhase.Results || !PackageCheckFailed || TargetSelection is not { } selection) return;
        Select(selection.Program, Offer, _offerIsCurrent, programAlreadyRemoved: Offer is not null);
    }

    /// <summary>Drops the refusal note, for a view that opens or closes.</summary>
    public void ClearRefusal() => Refusal = null;

    /// <summary>Back to the empty state. A removal in progress is never discarded.</summary>
    public void Reset()
    {
        if (IsRemoving) return;
        Refusal = null;
        _activeScan = 0;
        _scanned = null;
        _answer = null;
        Target = null;
        TargetSelection = null;
        Offer = null;
        _offerIsCurrent = null;
        ClearPackageState();
        _items = [];
        _allowedRemovalPaths = new(StringComparer.OrdinalIgnoreCase);
        _done = null;
        Phase = UninstallPhase.Empty;
    }

    private void ClearPackageState()
    {
        PackageId = null;
        PackageCheckFailed = false;
        PackageRemovalSize = 0;
        PackageRemovedApplication = false;
    }

    // MARK: Removal

    /// <summary>
    /// Starts an ordinary removal of the checked rows. Refused when a package manages the program (its own confirmation is the way) or when
    /// nothing may be removed. A cleanup offer that is no longer current ends in a Done state that kept everything.
    /// </summary>
    public RemovalStart? BeginRemoval()
    {
        if (!CanRemoveSelected || SelectedPackage is not null) return null;
        var chosen = _items.Where(i => i.Include).ToList();
        if (chosen.Count == 0 || TargetSelection is null) return null;
        if (Offer is not null)
        {
            if (PackageOperation is { IsActive: true } || _offerIsCurrent?.Invoke() != true)
            {
                FinishWith(new UninstallDone(0, chosen));
                return null;
            }
            // The rename has no author: a cleanup removal is confirmed by the person, then the package manager is asked once more.
            Phase = UninstallPhase.Removing;
            return new RemovalStart(chosen, NeedsPackageRecheck: true);
        }
        Phase = UninstallPhase.Removing;
        return new RemovalStart(chosen, NeedsPackageRecheck: false);
    }

    /// <summary>
    /// A cleanup removal asked the package manager once more. Only a clear "no package owns it" while the offer is still current and no package
    /// operation runs lets it continue; anything else keeps the data and reports every checked row as failed.
    /// </summary>
    public IReadOnlyList<Leftover>? ContinueOfferRemoval(IReadOnlyList<Leftover> chosen, PackageAnswer answer)
    {
        if (Phase != UninstallPhase.Removing) return null;
        if (answer is not { Succeeded: true, PackageId: null } || PackageOperation is { IsActive: true } || _offerIsCurrent?.Invoke() != true)
        {
            FinishWith(new UninstallDone(0, chosen));
            return null;
        }
        return chosen;
    }

    /// <summary>The removal finished (or was dismissed meanwhile, in which case the result is dropped).</summary>
    public bool Complete(UninstallDone result)
    {
        if (Phase != UninstallPhase.Removing) return false;
        _items = [];
        FinishWith(result);
        return true;
    }

    /// <summary>
    /// After the package manager removed the program: credit its size only after its absence is confirmed, keep removing the other checked
    /// rows, and never remove the same program twice.
    /// </summary>
    /// <param name="programProbe">The look at the program's key after the package manager finished.</param>
    public PackageFinish FinishAfterPackageManager(string packageId, ProbeStatus programProbe)
    {
        if (Phase != UninstallPhase.Results || PackageId != packageId) return PackageFinish.Ignored;
        var index = _items.FindIndex(i => i.Category == LeftoverCategory.App && i.Include);
        if (index < 0) return PackageFinish.Ignored;
        var app = _items[index];
        // Clear the package before changing the guarded selection, and credit the program only after its absence is confirmed.
        PackageRemovedApplication = true;
        PackageId = null;
        SetInclude(false, app.Id);
        if (RemovalPaths.IsConfirmedAbsent(programProbe))
        {
            PackageRemovalSize = app.Size;
        }
        else if (programProbe == ProbeStatus.Exists)
        {
            // Package removal succeeded but left the program. Re-select only the program so the removal can finish it under the package flag.
            PackageRemovalSize = 0;
            SetInclude(true, app.Id);
        }
        else
        {
            // A failed lookup is not proof of removal. Keep the failure visible.
            PackageRemovalSize = 0;
            PackageRemovedApplication = false;
            SetInclude(true, app.Id);
            FinishWith(new UninstallDone(0, [_items[index]]));
            return PackageFinish.Failed;
        }
        if (_items.Any(i => i.Include)) return PackageFinish.RemoveRest;
        FinishWith(new UninstallDone(PackageRemovalSize, []));
        return PackageFinish.Done;
    }

    private void FinishWith(UninstallDone result)
    {
        _done = result;
        Phase = UninstallPhase.Done;
    }
}

/// <summary>The pure half of AppUninstaller.collect: what survives, and in what order.</summary>
public static class LeftoverResults
{
    /// <summary>
    /// Drops exact duplicates and any path nested inside another already found. An exact match upgrades a related one already recorded at the
    /// same path, and keeps its checked state if either was checked. A related row is dropped when an exact row lies below it.
    /// </summary>
    public static List<LeftoverMatching.Candidate> Dedupe(IEnumerable<LeftoverMatching.Candidate> candidates)
    {
        var all = candidates.ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();
        var output = new List<LeftoverMatching.Candidate>();
        var exactPaths = all.Where(c => c.Confidence == LeftoverMatch.Exact).Select(c => Key(c.Path)).ToList();
        foreach (var candidate in all.OrderBy(c => c.Path.Length))
        {
            var path = Key(candidate.Path);
            if (LeftoverMatching.IsRelated(candidate.Confidence)
                && exactPaths.Any(p => p.StartsWith(path + @"\", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            var index = output.FindIndex(o => string.Equals(Key(o.Path), path, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                var include = output[index].Include || candidate.Include;
                if (output[index].Confidence != LeftoverMatch.Exact && candidate.Confidence == LeftoverMatch.Exact) output[index] = candidate;
                output[index] = output[index] with { Include = include };
                continue;
            }
            if (seen.Contains(path)) continue;
            if (roots.Any(r => path.StartsWith(r + @"\", StringComparison.OrdinalIgnoreCase))) continue;
            seen.Add(path);
            roots.Add(path);
            output.Add(candidate);
        }
        return output;
    }

    /// <summary>
    /// The last line of defence: nothing outside the scanned roots (or the program's own folder) may ever reach the removal list. File system
    /// candidates must pass <see cref="RemovalPaths.RemovalPathIsSafe(string?, IEnumerable{string}, Func{string, bool}?, Func{string, bool}?)"/>;
    /// registry and task rows must lie below one of the named roots.
    /// </summary>
    public static List<LeftoverMatching.Candidate> Safe(
        IEnumerable<LeftoverMatching.Candidate> candidates,
        IEnumerable<string> fileRoots,
        IEnumerable<string> namedRoots,
        Func<string, bool>? isReparsePoint = null,
        Func<string, bool>? exists = null)
    {
        var roots = fileRoots.ToList();
        var named = namedRoots.ToList();
        return candidates.Where(c =>
            c.Category is LeftoverCategory.Registry or LeftoverCategory.Task
                ? !RemovalPaths.HasParentSegment(c.Path) && named.Any(r => c.Path.StartsWith(r.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase))
                : RemovalPaths.RemovalPathIsSafe(c.Path, roots, isReparsePoint, exists)).ToList();
    }

    /// <summary>The program first, then the groups in order, larger first within a group.</summary>
    public static List<Leftover> Sort(IEnumerable<Leftover> items) =>
        items.OrderBy(i => LeftoverCategories.SortRank(i.Category)).ThenByDescending(i => i.Size).ToList();

    private static string Key(string path) => (RemovalPaths.Normalize(path) ?? path).TrimEnd('\\');
}
