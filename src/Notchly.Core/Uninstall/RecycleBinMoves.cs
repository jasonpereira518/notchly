// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the Trash half of upstream Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift (trashURL, isInTrash, TrashMove,
// TrashRenames, applicationIsInTrustedInstallRoot) and of the decision part of TrashAppWatcher.swift. The upstream flow: an app
// moved from an Applications folder to the Trash is a witnessed rename (FSEvents reports both sides with the same file ID), and
// only that, never a bare Trash path, offers to clean up its data. Windows changes: the Trash is the Recycle Bin
// (<drive>\$Recycle.Bin\<SID>, direct children only), the trusted install roots are Program Files, Program Files (x86) and
// %LOCALAPPDATA%\Programs, the rename is the old-name/new-name pair a directory change watcher reports (consecutive record numbers
// and the same file ID), a program folder replaces the .app bundle, the inode becomes a FileStamp, and the bundle's selection is
// supplied by the caller as a Selection of the program installed at the original path. This assembly does no file IO; every
// look at the disk is a delegate in MoveFacts.
namespace Notchly.Core.Uninstall;

/// <summary>What the move rules read about the disk and the program list.</summary>
/// <param name="TrustedRoots">The install roots whose programs may claim shared data (Program Files, Program Files (x86), %LOCALAPPDATA%\Programs).</param>
/// <param name="RecycleBinRoots">The user's Recycle Bin folders (<c>C:\$Recycle.Bin\S-1-5-...</c>), one per volume.</param>
/// <param name="Probe">The look at a path now.</param>
/// <param name="SelectionForInstallPath">The accepted selection of the program installed at the original path, or null.</param>
/// <param name="VolumeOf">The volume serial number of the folder that held the original, or null when unreadable.</param>
public sealed record MoveFacts(
    IReadOnlyList<string> TrustedRoots,
    IReadOnlyList<string> RecycleBinRoots,
    Func<string, ProbeStatus> Probe,
    Func<string, Selection?> SelectionForInstallPath,
    Func<string, long?> VolumeOf);

public static class RecycleBin
{
    /// <summary>Only direct children of the local Recycle Bin participate in a cleanup offer. The bin folder itself is not in the bin.</summary>
    public static bool IsInRecycleBin(string? path, IEnumerable<string> recycleBinRoots)
    {
        var parent = RemovalPaths.Parent(path);
        return parent is not null && recycleBinRoots.Any(root => RemovalPaths.AreSame(parent, root));
    }

    /// <summary>
    /// Whether a program lives under a root that may claim shared data. A Recycle Bin path alone never grants it, and neither does a copy in
    /// Downloads.
    /// </summary>
    public static bool IsInTrustedInstallRoot(string? path, IEnumerable<string> trustedRoots) =>
        trustedRoots.Any(root => RemovalPaths.IsInside(path, root));

    /// <summary>The trusted install roots for this machine.</summary>
    public static List<string> TrustedRoots(string programFiles, string? programFilesX86, string localAppData)
    {
        var roots = new List<string> { programFiles };
        if (!string.IsNullOrWhiteSpace(programFilesX86)) roots.Add(programFilesX86);
        roots.Add(localAppData.TrimEnd('\\') + @"\Programs");
        return roots;
    }
}

/// <summary>
/// A witnessed move of an installed program's folder from a trusted install root to the Recycle Bin. A Recycle Bin path alone also describes
/// discarded downloads and old versions left by an updater, so only a witnessed rename that checks out is a move.
/// </summary>
public sealed record RecycleBinMove(string OriginalPath, Selection Selection)
{
    /// <summary>
    /// The move, or null when anything is off: the folder is not a plain (non-hidden) folder below a trusted install root, it did not land
    /// directly in the Recycle Bin, the original is not confirmed absent, no accepted program is installed at the original path, the file ID
    /// does not match the one the rename carried, or the move crossed volumes.
    /// </summary>
    /// <param name="original">Where the program folder was.</param>
    /// <param name="recycled">Where it is now.</param>
    /// <param name="fileId">The file ID the rename carried (zero means none).</param>
    /// <param name="recycledStamp">The file identity of the recycled folder, read now.</param>
    public static RecycleBinMove? TryCreate(string original, string recycled, long fileId, FileStamp recycledStamp, MoveFacts facts)
    {
        var path = RemovalPaths.Normalize(original);
        if (path is null || fileId == 0 || RemovalPaths.HasParentSegment(original)) return null;
        // No hidden component, and the folder lies strictly below a trusted root.
        if (path.Split('\\').Any(c => c.StartsWith('.'))) return null;
        if (!RecycleBin.IsInTrustedInstallRoot(path, facts.TrustedRoots)) return null;
        if (!RecycleBin.IsInRecycleBin(recycled, facts.RecycleBinRoots)) return null;
        if (!RemovalPaths.IsConfirmedAbsent(facts.Probe(path))) return null;
        if (facts.SelectionForInstallPath(path) is not { } selection) return null;
        if (recycledStamp.Index != fileId) return null;
        var parent = RemovalPaths.Parent(path);
        if (parent is null || facts.VolumeOf(parent) != recycledStamp.Volume) return null;
        return new RecycleBinMove(path, selection);
    }

    /// <summary>The original is still confirmed absent and the program entry is still the one that was verified.</summary>
    public bool IsCurrent(Func<string, ProbeStatus> probe, Func<string, InstalledProgram?> lookup) =>
        RemovalPaths.IsConfirmedAbsent(probe(OriginalPath)) && Selection.IsCurrent(lookup);

    /// <summary>The cleanup offer this move describes.</summary>
    public CleanupOffer ToOffer() => new(Selection, OriginalPath);

    /// <summary>
    /// Whether this was the program's last copy: it is not running, the move is still current, and every other registered install path is in the
    /// Recycle Bin, confirmed absent, or now holds something that is not this program.
    /// </summary>
    /// <param name="registeredPaths">The install paths other entries of the same program are registered at.</param>
    /// <param name="running">The program is running.</param>
    /// <param name="identityAt">The program identifier (product code or package family) found at a path now, or null.</param>
    public bool IsLastCopy(
        IEnumerable<string> registeredPaths,
        bool running,
        MoveFacts facts,
        Func<string, InstalledProgram?> lookup,
        Func<string, string?> identityAt)
    {
        if (running || !IsCurrent(facts.Probe, lookup)) return false;
        var own = Selection.Program.ProductCode ?? Selection.Program.PackageFamilyName;
        return registeredPaths.All(path =>
        {
            if (RecycleBin.IsInRecycleBin(path, facts.RecycleBinRoots) || RemovalPaths.IsConfirmedAbsent(facts.Probe(path))) return true;
            // The registration can still associate a reused path with its old identity. A program with no identifier of its own cannot be told
            // apart from a copy, so a live path counts against it.
            if (own is null || identityAt(path) is not { } actual) return false;
            return UninstallNames.IdKey(actual) != UninstallNames.IdKey(own);
        });
    }
}

/// <summary>
/// Pairs the two records of a rename. The directory watcher reports both sides with the same file ID; only consecutive records pair. Two separate
/// moves via Downloads, a lost event or an update replacing the original path grant no ownership.
/// </summary>
public sealed class RecycleRenames
{
    private (ulong Event, long FileId, string Path)? _source;

    /// <summary>
    /// Feeds one rename record. A path under a trusted install root is remembered as the source; the next record, if it is the very next event and
    /// carries the same file ID, completes the pair and yields the move (when it checks out).
    /// </summary>
    public RecycleBinMove? Accept(string path, long fileId, ulong eventId, FileStamp stampNow, MoveFacts facts)
    {
        var previous = _source;
        _source = null;
        if (fileId == 0) return null;
        if (RecycleBin.IsInTrustedInstallRoot(path, facts.TrustedRoots))
        {
            _source = (eventId, fileId, path);
            return null;
        }
        if (previous is not { } source || unchecked(source.Event + 1) != eventId || source.FileId != fileId) return null;
        return RecycleBinMove.TryCreate(source.Path, path, fileId, stampNow, facts);
    }

    /// <summary>Forgets a half-seen pair, after the watcher lost events or was stopped.</summary>
    public void Reset() => _source = null;
}
