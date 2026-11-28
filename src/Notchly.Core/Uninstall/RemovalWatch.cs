// SPDX-License-Identifier: GPL-3.0-or-later
// New for Windows, from the intent of upstream Sources/Vorssaint/Services/Uninstall/TrashAppWatcher.swift: offer to review the leftovers
// of a program that was removed outside the app. macOS saw an app dragged to the Trash; Windows sees a program disappear from Programs and
// Features (an uninstall run from Settings, winget or the program's own uninstaller). The App polls or listens to the uninstall keys and
// package list and hands the before and after snapshots to Core, which decides which programs really vanished and whether to offer.
// Only the decision lives here; the offer reuses the cleanup-offer flow of UninstallSession.
namespace Notchly.Core.Uninstall;

public static class RemovalWatch
{
    /// <summary>
    /// The programs that were in <paramref name="before"/> and are gone from <paramref name="after"/>. Matched by identity key (registry key path
    /// or package full name). Not a removal: an entry that reappears under the same key, a program whose product code or package family reappears
    /// (a version bump or reinstall, which may use a new key), a program whose name and publisher reappear (an upgrade that re-keyed the entry; a
    /// deliberately conservative extension, since an offer for an upgraded program would be wrong), and updates or add-ons (entries with a parent
    /// key or a KB number), which come and go with their program.
    /// </summary>
    public static List<InstalledProgram> Vanished(IReadOnlyList<InstalledProgram> before, IReadOnlyList<InstalledProgram> after)
    {
        var keys = new HashSet<string>(after.Select(p => p.IdentityKey ?? p.Id), StringComparer.OrdinalIgnoreCase);
        var codes = new HashSet<string>(after.Where(p => !string.IsNullOrWhiteSpace(p.ProductCode)).Select(p => UninstallNames.IdKey(p.ProductCode!)));
        var families = new HashSet<string>(after.Where(p => !string.IsNullOrWhiteSpace(p.PackageFamilyName)).Select(p => p.PackageFamilyName!), StringComparer.OrdinalIgnoreCase);
        var namesAndVendors = new HashSet<string>(after.Select(NameAndVendor));

        var result = new List<InstalledProgram>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var program in before)
        {
            if (UninstallPolicy.IsUpdateEntry(program)) continue;
            var key = program.IdentityKey ?? program.Id;
            if (keys.Contains(key)) continue;
            if (!string.IsNullOrWhiteSpace(program.ProductCode) && codes.Contains(UninstallNames.IdKey(program.ProductCode))) continue;
            if (!string.IsNullOrWhiteSpace(program.PackageFamilyName) && families.Contains(program.PackageFamilyName)) continue;
            if (NameAndVendor(program) is { Length: > 0 } nameAndVendor && namesAndVendors.Contains(nameAndVendor)) continue;
            if (seen.Add(key)) result.Add(program);
        }
        return result;
    }

    /// <summary>Whether a vanished program deserves a cleanup offer: not a system component, a protected runtime or driver, an update, or this app.</summary>
    public static bool ShouldOffer(InstalledProgram program, UninstallContext? context = null) =>
        UninstallPolicy.Evaluate(program, context).IsSuccess;

    /// <summary>
    /// Whether to offer now: the checklist must be idle (empty or finished and not about the same program), the program must not be running,
    /// and no other copy of it may remain (<paramref name="remaining"/> holds the entries still installed).
    /// </summary>
    public static bool CanOfferNow(UninstallSession session, InstalledProgram vanished, IReadOnlyList<InstalledProgram> remaining, bool running, UninstallContext? context = null)
    {
        if (running || !ShouldOffer(vanished, context)) return false;
        if (UninstallPolicy.SelectionFor(vanished, context) is not { } selection) return false;
        if (Vanished([vanished], remaining).Count == 0) return false;
        return session.Phase is UninstallPhase.Empty or UninstallPhase.Done && session.TargetSelection?.Identity != selection.Identity;
    }

    private static string NameAndVendor(InstalledProgram program)
    {
        var name = UninstallNames.NormalizedToken(program.DisplayName ?? "");
        if (name.Length == 0) return "";
        return name + "|" + UninstallNames.NormalizedToken(program.Publisher ?? "");
    }
}
