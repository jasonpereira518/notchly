// SPDX-License-Identifier: GPL-3.0-or-later
// Shared builders for the uninstaller tests: plain InstalledProgram facts, no registry and no disk.
using Notchly.Core.Uninstall;

namespace Notchly.Core.Tests;

internal static class UninstallFixtures
{
    public const string EditorCode = "{11111111-2222-3333-4444-555555555555}";
    public const string EditorFamily = "Contoso.Editor_8wekyb3d8bbwe";

    /// <summary>A classic program that Programs and Features lists and the uninstaller accepts.</summary>
    public static InstalledProgram Desktop(
        string name = "Editor",
        string? key = null,
        string? publisher = "Contoso Software, Inc.",
        string? code = null,
        string? location = null,
        string? command = null,
        long ticks = 100,
        ProgramRegistryHive hive = ProgramRegistryHive.LocalMachine) =>
        new(
            Id: key ?? name,
            DisplayName: name,
            Publisher: publisher,
            Version: "1.0",
            Kind: ProgramKind.Desktop,
            UninstallCommand: command ?? $"\"C:\\Program Files\\{name}\\unins000.exe\"",
            InstallLocation: location ?? $"C:\\Program Files\\{name}",
            RegistryHive: hive,
            SubKeyName: key ?? code ?? name,
            ProductCode: code,
            IsWindowsInstaller: code is not null,
            RegistryLastWriteTicks: ticks);

    /// <summary>A packaged app.</summary>
    public static InstalledProgram Packaged(string name = "Editor", string family = EditorFamily, string? fullName = null) =>
        new(
            Id: fullName ?? $"{family.Split('_')[0]}_1.0.0.0_x64__{family.Split('_')[1]}",
            DisplayName: name,
            Publisher: "Contoso",
            Kind: ProgramKind.Packaged,
            InstallLocation: $"C:\\Program Files\\WindowsApps\\{family}",
            PackageFamilyName: family,
            PackageFullName: fullName ?? $"{family.Split('_')[0]}_1.0.0.0_x64__{family.Split('_')[1]}");

    public static LeftoverIdentity EditorIdentity() =>
        LeftoverIdentity.Create(EditorCode, [EditorCode, EditorFamily], ["Editor", "Editor.exe"], ["contoso"], EditorFamily);

    public static SearchEnvironment Env() => new(
        AppData: @"C:\Users\tester\AppData\Roaming",
        LocalAppData: @"C:\Users\tester\AppData\Local",
        ProgramData: @"C:\ProgramData",
        UserProfile: @"C:\Users\tester");

    public static Func<string, InstalledProgram?> Lookup(params InstalledProgram[] programs)
    {
        var map = programs.Where(p => p.IdentityKey is not null).ToDictionary(p => p.IdentityKey!, StringComparer.OrdinalIgnoreCase);
        return key => map.GetValueOrDefault(key);
    }
}
