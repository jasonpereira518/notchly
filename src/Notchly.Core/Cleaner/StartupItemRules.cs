// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the orphaned startup item rule of upstream Sources/Vorssaint/Services/Cleaner/CleanerSupport.swift
// (launchPlistIsRemovableOrphan, executablePaths) and of scanOrphanedLaunchPlists in JunkCleaner.swift. A launchd plist becomes a
// neutral StartupItemFacts record the caller fills from the Run keys, the Startup folder shortcuts and the scheduled logon tasks:
// "an orphaned startup item needs two independent signals, every executable gone AND no living owner". Windows changes: only
// absolute programs count (see CleanerSupport.ExecutablePathInCommand); a program on a drive that is not currently available
// (removable, network) is inconclusive and counts as present, as /Volumes/ did; a program under the Windows folder is system state
// and is never a removable orphan, as Apple's own agents were; the label is the item's name.
using System.Text.RegularExpressions;

namespace Notchly.Core.Cleaner;

/// <summary>One program a startup item runs, as the caller observed it.</summary>
/// <param name="Path">The resolved absolute path (environment variables already expanded).</param>
/// <param name="Exists">The file exists now.</param>
/// <param name="VolumeAvailable">The drive or share holding the path is mounted; false makes the answer inconclusive.</param>
public readonly record struct StartupExecutableFact(string Path, bool Exists, bool VolumeAvailable = true);

/// <summary>What the caller read about a startup entry.</summary>
/// <param name="Name">The entry's name (a Run value name, a shortcut name or a task name).</param>
/// <param name="Commands">The raw command lines, for display and for <see cref="CleanerSupport.ExecutablePathsInCommands"/>.</param>
/// <param name="Executables">The resolved programs and whether each exists.</param>
/// <param name="OwnerKnown">An installed package or registered product claims this entry (the second, independent signal).</param>
public sealed record StartupItemFacts(
    string Name, IReadOnlyList<string> Commands, IReadOnlyList<StartupExecutableFact> Executables, bool OwnerKnown);

/// <summary>Why a startup entry is or is not a removable orphan.</summary>
public enum StartupItemVerdict
{
    /// <summary>Every program is gone and nothing living owns the entry: offered, pre-checked.</summary>
    RemovableOrphan,
    /// <summary>A Microsoft, Notchly or shared infrastructure entry, or one running a Windows system program.</summary>
    Protected,
    /// <summary>The entry names no program the cleaner can check, so it is undecidable.</summary>
    NoExecutable,
    /// <summary>At least one program still exists, or its drive is unavailable.</summary>
    ExecutablePresent,
    /// <summary>The programs are gone but an installed owner still claims the entry (a moved binary is not an uninstalled app).</summary>
    LivingOwner,
}

/// <summary>The orphaned startup item decision.</summary>
public static class StartupItemRules
{
    private static readonly Regex SystemFolder = new(@"^[A-Za-z]:\\Windows(\\|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The verdict for one entry. <paramref name="installedOwners"/> optionally lets the cleaner's own ownership rules add to OwnerKnown.</summary>
    public static StartupItemVerdict Decide(StartupItemFacts facts, IReadOnlySet<string>? installedOwners = null)
    {
        var name = facts.Name?.Trim() ?? "";
        if (CleanerSupport.IsProtectedOwner(name)) return StartupItemVerdict.Protected;
        if (facts.Executables.Count == 0) return StartupItemVerdict.NoExecutable;
        if (facts.Executables.Any(e => SystemFolder.IsMatch(CleanerPaths.Normalize(e.Path)))) return StartupItemVerdict.Protected;
        // A missing binary on an unavailable drive is inconclusive (the drive may just be unplugged), so it counts as present.
        if (facts.Executables.Any(e => e.Exists || !e.VolumeAvailable)) return StartupItemVerdict.ExecutablePresent;
        // Second signal: the entry's name must not belong to anything installed either.
        if (facts.OwnerKnown || (name.Length > 0 && installedOwners is not null && CleanerSupport.HasLivingOwner(name, installedOwners)))
            return StartupItemVerdict.LivingOwner;
        return StartupItemVerdict.RemovableOrphan;
    }

    /// <summary>Whether the entry may be offered for cleaning at all.</summary>
    public static bool IsRemovableOrphan(StartupItemFacts facts, IReadOnlySet<string>? installedOwners = null) =>
        Decide(facts, installedOwners) == StartupItemVerdict.RemovableOrphan;
}
