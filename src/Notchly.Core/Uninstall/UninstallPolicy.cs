// SPDX-License-Identifier: GPL-3.0-or-later
// Port of UninstallerSupport.evaluate / selection / Selection / acceptedApplicationIDs from upstream
// Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift. The order of the checks is upstream's: nothing to run (notAnApp),
// shipped inside another entry (insideAnotherApp), unreadable (unidentified), part of the system (systemApp), shared identifier or this
// app (sharedIdentifier / thisApp), a link, this app by location, then the proof that the entry can be recognised again later.
// Windows changes: the facts come from an InstalledProgram instead of a bundle on disk; the identity proof is the registry key path
// plus its last write time (or the package full name) instead of two inodes; the Windows folder, SystemComponent, framework and
// non-removable flags replace the SIP check; the shared-runtime pattern list replaces Apple's identifier list; a reparse point
// install location replaces a symbolic link. A nameless entry is Unidentified and a named entry with nothing to run is
// NoUninstallCommand (upstream folded both into "not an app" or "unidentified" by file extension).
using System.Text.RegularExpressions;

namespace Notchly.Core.Uninstall;

/// <summary>Which entries are this very app, so the uninstaller never takes itself.</summary>
/// <param name="Names">Display names that mean this app (compared as normalised tokens).</param>
/// <param name="ProductCodes">This app's MSI product codes.</param>
/// <param name="FamilyNamePrefixes">Package family name prefixes of this app's package.</param>
/// <param name="KeyNames">Uninstall key names of this app's installer.</param>
/// <param name="InstallDirectory">The folder this app runs from, when known.</param>
public sealed record ThisAppIdentity(
    IReadOnlySet<string> Names,
    IReadOnlySet<string> ProductCodes,
    IReadOnlyList<string> FamilyNamePrefixes,
    IReadOnlySet<string> KeyNames,
    string? InstallDirectory = null)
{
    /// <summary>Notchly: the names, package prefix and key name it ships with. A build adds its own product code and folder.</summary>
    public static ThisAppIdentity Default { get; } = new(
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Notchly" },
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        ["Notchly"],
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Notchly" });

    /// <summary>Whether the entry is this app (by name, product code, package family or key name).</summary>
    public bool Matches(InstalledProgram program)
    {
        if (program.DisplayName is { Length: > 0 } name)
        {
            var token = UninstallNames.NormalizedToken(name);
            if (Names.Any(n => UninstallNames.NormalizedToken(n) == token)) return true;
        }
        if (program.ProductCode is { Length: > 0 } code
            && ProductCodes.Any(c => UninstallNames.IdKey(c) == UninstallNames.IdKey(code))) return true;
        if (program.PackageFamilyName is { Length: > 0 } family
            && FamilyNamePrefixes.Any(p => family.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        return program.SubKeyName is { Length: > 0 } key && KeyNames.Contains(key);
    }

    /// <summary>Whether the entry's install location is the folder this app runs from.</summary>
    public bool RunsFrom(InstalledProgram program) =>
        InstallDirectory is not null && program.InstallLocation is not null && RemovalPaths.AreSame(program.InstallLocation, InstallDirectory);
}

/// <summary>The settings and facts the rules read.</summary>
/// <param name="WindowsDirectory">The Windows folder (%WINDIR%); anything installed under it is a Windows component.</param>
/// <param name="ThisApp">Who counts as this app. Null means <see cref="ThisAppIdentity.Default"/>.</param>
/// <param name="Protected">The shared runtime and driver patterns. Null means <see cref="ProtectedProgramPatterns.Default"/>.</param>
/// <param name="IsReparsePoint">Whether a folder is a reparse point (junction or symbolic link), read by the caller. Null means none is.</param>
public sealed record UninstallContext(
    string WindowsDirectory = @"C:\Windows",
    ThisAppIdentity? ThisApp = null,
    ProtectedProgramPatterns? Protected = null,
    Func<string, bool>? IsReparsePoint = null)
{
    /// <summary>The defaults: C:\Windows, Notchly as this app, the built-in protected list and no reparse points.</summary>
    public static UninstallContext Default { get; } = new();
}

/// <summary>What proves a selection is still the entry that was verified: a key and a stamp.</summary>
/// <param name="Key">The registry key path, or the package full name.</param>
/// <param name="Stamp">The registry key's last write time in ticks (0 for a packaged app).</param>
public readonly record struct SelectionIdentity(string Key, long Stamp)
{
    /// <summary>The identity of an entry, or null when it has no key that can be looked up again.</summary>
    public static SelectionIdentity? Of(InstalledProgram program) =>
        program.IdentityKey is { } key ? new SelectionIdentity(key, program.Kind == ProgramKind.Packaged ? 0 : program.RegistryLastWriteTicks) : null;
}

/// <summary>
/// A program the uninstaller has agreed to take: the verified entry and the identity that later proves the entry is still the one that
/// was selected.
/// </summary>
public sealed record Selection(InstalledProgram Program, SelectionIdentity Identity)
{
    /// <summary>
    /// Whether the entry found now under the selection's key is still the one that was verified: the same key, the same last write
    /// time, the same name and the same product code or package family. A reinstall, a replaced key or a vanished entry reads false.
    /// </summary>
    /// <param name="lookup">Finds the current entry by its identity key (registry key path or package full name), or null.</param>
    public bool IsCurrent(Func<string, InstalledProgram?> lookup)
    {
        var current = lookup(Identity.Key);
        if (current is null || SelectionIdentity.Of(current) != Identity) return false;
        return string.Equals(current.DisplayName, Program.DisplayName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.ProductCode, Program.ProductCode, StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.PackageFamilyName, Program.PackageFamilyName, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The one answer for "will the uninstaller take this program".</summary>
public static class UninstallPolicy
{
    private static readonly Regex KbUpdate = new(@"\bKB\d{5,8}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The selection, or the rule that refused it.</summary>
    public static Result<Selection, Refusal> Evaluate(InstalledProgram program, UninstallContext? context = null)
    {
        var ctx = context ?? UninstallContext.Default;
        var thisApp = ctx.ThisApp ?? ThisAppIdentity.Default;
        var patterns = ctx.Protected ?? ProtectedProgramPatterns.Default;

        // Nothing to run: an entry with no uninstall command is no program the uninstaller can take. A packaged app is removed by its package.
        if (program.Kind == ProgramKind.Desktop && !program.HasUninstallCommand) return Fail(Refusal.NoUninstallCommand);
        // An update or an add-on belongs to the entry it hangs under: removing it alone would break that program.
        if (IsUpdateEntry(program)) return Fail(Refusal.UpdateEntry);
        // Something that does not say which program it is is never taken.
        var readable = program.Kind == ProgramKind.Packaged
            ? !string.IsNullOrWhiteSpace(program.PackageFullName) && !string.IsNullOrWhiteSpace(program.DisplayName ?? program.PackageFamilyName)
            : !string.IsNullOrWhiteSpace(program.DisplayName);
        if (!readable) return Fail(Refusal.Unidentified);
        // Windows components are protected by the system and their data is live system state.
        if (IsWindowsComponent(program, ctx.WindowsDirectory)) return Fail(Refusal.WindowsComponent);
        // Only a recognisable third party identity may claim user data. This app is named before the shared list, as upstream names its own identifier first.
        if (thisApp.Matches(program)) return Fail(Refusal.ThisApp);
        if (patterns.Matches(program)) return Fail(Refusal.SharedRuntime);
        if (program.InstallLocation is { Length: > 0 } location && ctx.IsReparsePoint?.Invoke(location) == true) return Fail(Refusal.Link);
        if (thisApp.RunsFrom(program)) return Fail(Refusal.ThisApp);
        if (SelectionIdentity.Of(program) is not { } identity) return Fail(Refusal.Unidentified);
        return Result<Selection, Refusal>.Success(new Selection(program, identity));
    }

    /// <summary>The selection, or null when any rule refused (upstream's <c>selection(for:)</c>).</summary>
    public static Selection? SelectionFor(InstalledProgram program, UninstallContext? context = null) =>
        Evaluate(program, context).ValueOrDefault;

    /// <summary>The refusal for a program, or null when it is accepted.</summary>
    public static Refusal? RefusalFor(InstalledProgram program, UninstallContext? context = null)
    {
        var result = Evaluate(program, context);
        return result.IsSuccess ? null : result.Error;
    }

    /// <summary>What the pickers list: a program the shared check would refuse is left out rather than offered and then silently turned down.</summary>
    public static List<InstalledProgram> Offered(IEnumerable<InstalledProgram> programs, UninstallContext? context = null) =>
        programs.Where(p => SelectionFor(p, context) is not null).ToList();

    /// <summary>The ids of the listed programs the same check accepts, for a list built on the main thread (a system component never counts).</summary>
    public static HashSet<string> AcceptedProgramIds(IEnumerable<InstalledProgram> programs, UninstallContext? context = null) =>
        new(programs.Where(p => !p.IsSystemComponent && SelectionFor(p, context) is not null).Select(p => p.Id), StringComparer.Ordinal);

    /// <summary>A refusal with the name the drop zone shows.</summary>
    public static RefusedProgram Refused(InstalledProgram program, Refusal refusal) => new(program.ShownName, refusal);

    /// <summary>An update or add-on: a ParentKeyName, or a name carrying a KB number.</summary>
    public static bool IsUpdateEntry(InstalledProgram program) =>
        !string.IsNullOrWhiteSpace(program.ParentKeyName)
        || (program.DisplayName is { Length: > 0 } name && KbUpdate.IsMatch(name));

    /// <summary>System component, framework or non-removable, or installed under the Windows folder.</summary>
    public static bool IsWindowsComponent(InstalledProgram program, string windowsDirectory) =>
        program.IsSystemComponent || program.IsFramework || program.IsNonRemovable
        || (program.InstallLocation is { Length: > 0 } location
            && (RemovalPaths.AreSame(location, windowsDirectory) || RemovalPaths.IsInside(location, windowsDirectory)));

    private static Result<Selection, Refusal> Fail(Refusal refusal) => Result<Selection, Refusal>.Failure(refusal);
}
