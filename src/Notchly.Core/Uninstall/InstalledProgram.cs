// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the app identity half of upstream Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift (Selection, Refusal,
// RefusedApp). Deliberate Windows changes: the macOS bundle (URL, bundle identifier, inode of the bundle and its Info.plist)
// becomes an InstalledProgram, a plain record of facts the App read from the uninstall registry keys, the package manager or
// the install folder; this assembly does no registry, package or file IO. Selection identity is the registry key path plus its
// last write time (or the package full name) instead of two inodes.
namespace Notchly.Core.Uninstall;

/// <summary>How a program is installed: a classic desktop program with an uninstall registry entry, or a packaged (MSIX/Store) app.</summary>
public enum ProgramKind { Desktop, Packaged }

/// <summary>Which uninstall registry view an entry was read from.</summary>
public enum ProgramRegistryHive
{
    /// <summary>Not a registry entry (a packaged app).</summary>
    None,
    /// <summary>HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall.</summary>
    CurrentUser,
    /// <summary>HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall.</summary>
    LocalMachine,
    /// <summary>HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall (32-bit programs).</summary>
    LocalMachine32,
}

/// <summary>A minimal success-or-reason result (upstream used Swift's Result).</summary>
public readonly record struct Result<TValue, TError>
{
    private readonly TValue? _value;
    private readonly TError? _error;

    private Result(bool isSuccess, TValue? value, TError? error) { IsSuccess = isSuccess; _value = value; _error = error; }

    /// <summary>The accepted value, or the reason it was refused.</summary>
    public bool IsSuccess { get; }

    /// <summary>The value; throws when the result is a failure.</summary>
    public TValue Value => IsSuccess ? _value! : throw new InvalidOperationException("The result is a failure.");

    /// <summary>The reason; throws when the result is a success.</summary>
    public TError Error => IsSuccess ? throw new InvalidOperationException("The result is a success.") : _error!;

    public static Result<TValue, TError> Success(TValue value) => new(true, value, default);

    public static Result<TValue, TError> Failure(TError error) => new(false, default, error);

    /// <summary>The value when accepted, otherwise null/default (upstream's <c>try? evaluate(...).get()</c>).</summary>
    public TValue? ValueOrDefault => IsSuccess ? _value : default;
}

/// <summary>
/// One entry of Programs and Features or one packaged app, as the App read it. Every field is a fact; the rules in
/// <see cref="UninstallPolicy"/> decide what may be removed. Text is compared case-insensitively where it names something.
/// </summary>
/// <param name="Id">Stable id of this entry in the program list (the registry key path or the package full name is typical).</param>
/// <param name="DisplayName">The DisplayName value or the package display name.</param>
/// <param name="Publisher">Publisher / vendor.</param>
/// <param name="Version">DisplayVersion.</param>
/// <param name="Kind">Desktop (registry) or Packaged.</param>
/// <param name="UninstallCommand">UninstallString.</param>
/// <param name="QuietUninstallCommand">QuietUninstallString.</param>
/// <param name="InstallLocation">InstallLocation (or the package install folder).</param>
/// <param name="RegistryHive">Where the entry lives.</param>
/// <param name="SubKeyName">The entry's key name under Uninstall (a product code for MSI programs).</param>
/// <param name="ProductCode">The MSI product code ({GUID}), or null.</param>
/// <param name="PackageFamilyName">Package family name of a packaged app.</param>
/// <param name="PackageFullName">Package full name of a packaged app.</param>
/// <param name="IsSystemComponent">SystemComponent = 1.</param>
/// <param name="IsFramework">A packaged framework (VCLibs, UI.Xaml, ...).</param>
/// <param name="IsNonRemovable">The package or entry cannot be removed (NoRemove, NonRemovable).</param>
/// <param name="IsWindowsInstaller">WindowsInstaller = 1 (an MSI program).</param>
/// <param name="ParentKeyName">ParentKeyName: set on an update or add-on that belongs to another entry.</param>
/// <param name="EstimatedSizeKb">EstimatedSize in kilobytes.</param>
/// <param name="DisplayIcon">DisplayIcon path.</param>
/// <param name="WingetId">The winget package id when the package manager knows this program, else null.</param>
/// <param name="RegistryLastWriteTicks">Last write time of the registry key, in ticks; part of the selection identity.</param>
public sealed record InstalledProgram(
    string Id,
    string? DisplayName = null,
    string? Publisher = null,
    string? Version = null,
    ProgramKind Kind = ProgramKind.Desktop,
    string? UninstallCommand = null,
    string? QuietUninstallCommand = null,
    string? InstallLocation = null,
    ProgramRegistryHive RegistryHive = ProgramRegistryHive.None,
    string? SubKeyName = null,
    string? ProductCode = null,
    string? PackageFamilyName = null,
    string? PackageFullName = null,
    bool IsSystemComponent = false,
    bool IsFramework = false,
    bool IsNonRemovable = false,
    bool IsWindowsInstaller = false,
    string? ParentKeyName = null,
    long EstimatedSizeKb = 0,
    string? DisplayIcon = null,
    string? WingetId = null,
    long RegistryLastWriteTicks = 0)
{
    /// <summary>The full registry key path (HKCU\... or HKLM\...), or null for a packaged app or an entry without a key name.</summary>
    public string? RegistryKeyPath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SubKeyName)) return null;
            return RegistryHive switch
            {
                ProgramRegistryHive.CurrentUser => @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + SubKeyName,
                ProgramRegistryHive.LocalMachine => @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + SubKeyName,
                ProgramRegistryHive.LocalMachine32 => @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\" + SubKeyName,
                _ => null,
            };
        }
    }

    /// <summary>The key that proves which entry this is: the registry key path for a desktop program, the package full name for a packaged app.</summary>
    public string? IdentityKey => Kind == ProgramKind.Packaged ? Clean(PackageFullName) : RegistryKeyPath;

    /// <summary>Whether any command can remove this desktop program.</summary>
    public bool HasUninstallCommand => !string.IsNullOrWhiteSpace(UninstallCommand) || !string.IsNullOrWhiteSpace(QuietUninstallCommand);

    /// <summary>The name to show: the display name, else the key name, else the id.</summary>
    public string ShownName =>
        !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName!.Trim()
        : !string.IsNullOrWhiteSpace(SubKeyName) ? SubKeyName!.Trim() : Id;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
