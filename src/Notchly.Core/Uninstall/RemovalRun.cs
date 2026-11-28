// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the decision half of AppUninstaller.remove / removeSelected from upstream
// Sources/Vorssaint/Services/Uninstall/AppUninstaller.swift: in what order the checked rows are taken, which ones are refused before
// anything is touched (the program changed, the owner is shared, the item changed since the scan), when a missing item still counts as
// freed, and how the done result is folded together. The loop's I/O (moving to the Trash, asking Finder for administrator rights) is
// replaced by the caller reporting what happened per row: the App runs the program's uninstall command first, then deletes or
// recycles the rest, and an item that fails for lack of rights is retried once in one elevated batch. This assembly does no IO.
namespace Notchly.Core.Uninstall;

/// <summary>What the App saw when it tried to take one row.</summary>
public enum RemovalOutcome
{
    /// <summary>The row was removed.</summary>
    Removed,
    /// <summary>The removal reported an error, but the row is confirmed gone.</summary>
    AlreadyAbsent,
    /// <summary>The removal failed and the item is still there: it may need administrator rights.</summary>
    NeedsElevation,
    /// <summary>The removal failed.</summary>
    Failed,
}

/// <summary>What to do with the next row before touching it.</summary>
public enum RemovalDecision
{
    /// <summary>Take it.</summary>
    Remove,
    /// <summary>Already gone; counted as freed.</summary>
    CountFreed,
    /// <summary>Kept back and reported as failed.</summary>
    Fail,
}

/// <summary>Which owner and evidence identifiers a removal may still claim: the ones no other installed program owns.</summary>
public sealed record RemovalClaims(IReadOnlySet<string> ExclusiveOwnerIds, IReadOnlySet<string> ExclusiveEvidenceIds, bool MayClaimSharedData)
{
    /// <summary>Claims nothing: every non-program row is kept back.</summary>
    public static RemovalClaims None { get; } = new(
        new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase), false);

    /// <summary>
    /// The identifiers the checked rows may claim. Shared-data claims need the program (or its package manager removal) to be the
    /// original, some owner to claim, and no other installed program to carry the primary identifier. Only then are the rows' owner and
    /// evidence ids filtered by exclusivity.
    /// </summary>
    /// <param name="targetIsOriginal">The selection is still the program that was verified.</param>
    /// <param name="removedByPackageManager">The package manager already removed the program and its absence was confirmed.</param>
    /// <param name="chosen">The checked rows.</param>
    /// <param name="primaryOwner">The program's primary identifier.</param>
    /// <param name="selectedPath">The program's install location (or identity key).</param>
    /// <param name="known">Every installed program's ids (read only when a claim can be made).</param>
    public static RemovalClaims Compute(
        bool targetIsOriginal,
        bool removedByPackageManager,
        IEnumerable<Leftover> chosen,
        string primaryOwner,
        string selectedPath,
        IReadOnlyList<KnownProgram> known)
    {
        var rows = chosen.ToList();
        var owners = rows.Select(r => r.OwnerId).Where(o => o is not null).Select(o => o!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var evidence = rows.Select(r => r.EvidenceId).Where(o => o is not null).Select(o => o!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var may = (targetIsOriginal || removedByPackageManager) && owners.Count > 0;
        if (!may) return None;
        if (!SharedData.IsExclusive(selectedPath, primaryOwner, known)) return new RemovalClaims(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase), true);
        return new RemovalClaims(
            SharedData.ExclusiveIds(owners, selectedPath, known),
            SharedData.ExclusiveIds(evidence, selectedPath, known),
            true);
    }
}

/// <summary>The facts a removal reads while it runs. Each delegate is answered by the App at the moment it is asked.</summary>
public sealed class RemovalFacts
{
    /// <summary>The selection is still the program that was verified (<see cref="Selection.IsCurrent"/>).</summary>
    public required Func<bool> TargetIsCurrent { get; init; }

    /// <summary>The program's entry is confirmed absent (the program is gone).</summary>
    public required Func<bool> TargetConfirmedAbsent { get; init; }

    /// <summary>The look at a row's path now.</summary>
    public required Func<Leftover, ProbeStatus> Probe { get; init; }

    /// <summary>The row still passes the safety check: allowed path, unchanged stamp, no reparse point on the way.</summary>
    public required Func<Leftover, bool> StillSafe { get; init; }

    /// <summary>Set in cleanup mode (a program removed outside Notchly): whether the offer is still current. Null for an ordinary removal.</summary>
    public Func<bool>? OfferIsCurrent { get; init; }

    /// <summary>The package manager already removed the program.</summary>
    public bool TargetRemovedByPackageManager { get; init; }

    /// <summary>Bytes freed before this run (the package manager's removal of the program).</summary>
    public long AlreadyFreed { get; init; }

    /// <summary>Which owners and evidence this run may claim.</summary>
    public required RemovalClaims Claims { get; init; }
}

/// <summary>
/// One removal pass. The checked rows are taken in checklist order (the program first, then the groups), each guarded by the facts; the
/// result is the bytes freed and the rows that could not be removed.
/// </summary>
public sealed class RemovalRun
{
    private readonly RemovalFacts _facts;
    private readonly List<Leftover> _failed = [];
    private readonly List<Leftover> _stubborn = [];
    private bool _removedTarget;

    public RemovalRun(IReadOnlyList<Leftover> chosen, RemovalFacts facts)
    {
        Chosen = chosen;
        _facts = facts;
        Freed = facts.AlreadyFreed;
        _removedTarget = facts.TargetRemovedByPackageManager && facts.TargetConfirmedAbsent();
    }

    /// <summary>The rows to take, in order.</summary>
    public IReadOnlyList<Leftover> Chosen { get; }

    /// <summary>Bytes freed so far.</summary>
    public long Freed { get; private set; }

    /// <summary>The rows that could not be removed so far.</summary>
    public IReadOnlyList<Leftover> Failed => _failed;

    /// <summary>
    /// Whether the program row allows this item to go. In cleanup mode the program is already gone, so only data rows are taken and only while
    /// the offer holds. After this run removed the program, a data row needs the program confirmed absent (a replacement can arrive between
    /// rows, and only this uninstall's own removal can explain an absence). Otherwise the program must still be the one that was verified.
    /// </summary>
    public bool TargetAllows(Leftover item)
    {
        if (_facts.OfferIsCurrent is { } offerIsCurrent) return item.Category != LeftoverCategory.App && offerIsCurrent();
        if (_removedTarget && item.Category != LeftoverCategory.App) return _facts.TargetConfirmedAbsent();
        return _facts.TargetIsCurrent();
    }

    /// <summary>The decision for the next row, made before it is touched. A kept-back row is recorded as failed; a missing one is counted freed.</summary>
    public RemovalDecision Next(Leftover item)
    {
        if (!TargetAllows(item))
        {
            _failed.Add(item);
            return RemovalDecision.Fail;
        }
        if (item.Category != LeftoverCategory.App && !KeepsOwnership(item))
        {
            _failed.Add(item);
            return RemovalDecision.Fail;
        }
        if (!_facts.StillSafe(item))
        {
            // The package manager or another pass may have taken the path. Only a confirmed absence counts as success; a still-present
            // path, or one we can no longer read, stays a failure.
            if (RemovalPaths.IsConfirmedAbsent(_facts.Probe(item)))
            {
                Freed += item.Size;
                return RemovalDecision.CountFreed;
            }
            _failed.Add(item);
            return RemovalDecision.Fail;
        }
        return RemovalDecision.Remove;
    }

    private bool KeepsOwnership(Leftover item)
    {
        if (item.OwnerId is not { } owner) return false;
        var evidenceIsExclusive = item.EvidenceId is null || _facts.Claims.ExclusiveEvidenceIds.Contains(item.EvidenceId);
        return _facts.Claims.ExclusiveOwnerIds.Contains(owner) && evidenceIsExclusive;
    }

    /// <summary>Records what happened to a row that <see cref="Next"/> said to remove.</summary>
    public void Report(Leftover item, RemovalOutcome outcome)
    {
        switch (outcome)
        {
            case RemovalOutcome.Removed:
                if (item.Category == LeftoverCategory.App) _removedTarget = true;
                Freed += item.Size;
                break;
            case RemovalOutcome.AlreadyAbsent:
                Freed += item.Size;
                break;
            case RemovalOutcome.NeedsElevation when _facts.OfferIsCurrent is null:
                // Only an ordinary removal is retried with administrator rights; in cleanup mode a replacement may appear while the prompt waits.
                _stubborn.Add(item);
                break;
            default:
                _failed.Add(item);
                break;
        }
    }

    /// <summary>
    /// The rows to retry in one elevated batch (one prompt). A row that no longer passes the guards is kept back as failed first.
    /// </summary>
    public IReadOnlyList<Leftover> ElevationBatch()
    {
        var stillSafe = _stubborn.Where(i => TargetAllows(i) && _facts.StillSafe(i)).ToList();
        _failed.AddRange(_stubborn.Where(i => !stillSafe.Contains(i)));
        _stubborn.Clear();
        return stillSafe;
    }

    /// <summary>After the elevated batch: whatever is confirmed gone counts as freed, whatever still exists is a failure.</summary>
    public void ReportElevated(Leftover item)
    {
        if (RemovalPaths.IsConfirmedAbsent(_facts.Probe(item))) Freed += item.Size;
        else _failed.Add(item);
    }

    /// <summary>The finished result.</summary>
    public UninstallDone Finish() => new(Freed, _failed.ToList());

    /// <summary>
    /// A row must still exist where the scan found it and be what it was: its path was allowed by the scan, its identity is unchanged, and (other
    /// than the program's own folder) it lies below a scanned root with no reparse point on the way.
    /// </summary>
    public static bool RemovalIsStillSafe(
        Leftover item,
        FileStamp? currentStamp,
        IReadOnlySet<string> allowedPaths,
        string? targetPath,
        IEnumerable<string> roots,
        Func<string, bool>? isReparsePoint = null,
        Func<string, bool>? exists = null)
    {
        var path = RemovalPaths.Normalize(item.Path);
        if (path is null || targetPath is null || !allowedPaths.Contains(path)) return false;
        if (item.Stamp != currentStamp) return false;
        if (RemovalPaths.AreSame(path, targetPath)) return isReparsePoint?.Invoke(path) != true;
        return RemovalPaths.RemovalPathIsSafe(path, roots, isReparsePoint, exists);
    }
}
