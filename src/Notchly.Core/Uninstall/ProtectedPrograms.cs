// SPDX-License-Identifier: GPL-3.0-or-later
// Windows counterpart of upstream CleanerSupport.isProtectedBundleID and the sharedInfrastructurePrefixes list that
// UninstallerSupport.verifiedBundleID relies on (Sources/Vorssaint/Services/Cleaner/CleanerSupport.swift): Apple's apps and the
// components other apps embed are never removed because their identifiers also name data the system still uses. On Windows the
// same idea is a configurable pattern list: Visual C++ redistributables, .NET runtimes, the WebView2 runtime, GPU and chipset
// driver packages and the framework packages other packaged apps depend on. Matching is case-insensitive and anchored per pattern.
using System.Text.RegularExpressions;

namespace Notchly.Core.Uninstall;

/// <summary>The programs that are shared runtimes or drivers: other programs rely on them, so they are never offered for removal.</summary>
public sealed class ProtectedProgramPatterns
{
    private readonly Regex[] _namePatterns;
    private readonly string[] _familyPrefixes;
    private readonly string[] _driverPublishers;

    /// <param name="namePatterns">Regular expressions matched against the display name, case-insensitively.</param>
    /// <param name="familyPrefixes">Package family name prefixes, case-insensitive.</param>
    /// <param name="driverPublishers">Publishers whose entries that say "driver" are protected.</param>
    public ProtectedProgramPatterns(IEnumerable<string> namePatterns, IEnumerable<string> familyPrefixes, IEnumerable<string>? driverPublishers = null)
    {
        _namePatterns = namePatterns.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();
        _familyPrefixes = familyPrefixes.ToArray();
        _driverPublishers = (driverPublishers ?? []).ToArray();
    }

    /// <summary>Display name patterns: the redistributables and runtimes programs share, and the hardware vendors' driver stacks.</summary>
    public static readonly IReadOnlyList<string> DefaultNamePatterns =
    [
        @"^Microsoft Visual C\+\+ .*(Redistributable|Runtime|Minimum|Additional)",
        @"^Microsoft \.NET",
        @"^Microsoft ASP\.NET Core",
        @"^Microsoft Windows Desktop Runtime",
        @"^Microsoft Edge WebView2 Runtime",
        @"^Microsoft Edge( Update)?$",
        @"^Microsoft DirectX",
        @"^Microsoft Update Health Tools",
        @"^Microsoft Visual Studio (Installer|Setup)",
        @"^Windows Driver Package",
        @"^NVIDIA .*(Driver|PhysX|HD Audio|Container|Control Panel|Install Application)",
        @"^AMD (Software|Chipset|Radeon|Ryzen|Settings)",
        @"^Intel\(R\) .*(Driver|Graphics|Chipset|Management Engine|Serial IO|Wireless|Bluetooth|Rapid Storage)",
        @"^Realtek .*(Driver|Audio|Ethernet|Card Reader)",
    ];

    /// <summary>Package family name prefixes of the framework and driver packages.</summary>
    public static readonly IReadOnlyList<string> DefaultFamilyPrefixes =
    [
        "Microsoft.VCLibs", "Microsoft.NET.", "Microsoft.UI.Xaml", "Microsoft.WindowsAppRuntime", "Microsoft.WindowsAppSDK",
        "MicrosoftCorporationII.WinAppRuntime", "Microsoft.DirectXRuntime", "Microsoft.Services.Store", "Microsoft.WebView2",
        "Microsoft.MicrosoftEdge", "NVIDIACorp.", "AdvancedMicroDevicesInc", "RealtekSemiconductorCorp", "IntelCorporation.",
    ];

    /// <summary>Publishers whose "... Driver" entries are protected even when the name is not on the list.</summary>
    public static readonly IReadOnlyList<string> DefaultDriverPublishers = ["NVIDIA", "Advanced Micro Devices", "AMD", "Intel", "Realtek", "Qualcomm"];

    /// <summary>The built-in list.</summary>
    public static ProtectedProgramPatterns Default { get; } = new(DefaultNamePatterns, DefaultFamilyPrefixes, DefaultDriverPublishers);

    /// <summary>Whether the program is a shared runtime, a framework package or a driver.</summary>
    public bool Matches(InstalledProgram program)
    {
        var name = program.DisplayName?.Trim() ?? "";
        if (name.Length > 0 && _namePatterns.Any(p => p.IsMatch(name))) return true;
        var family = program.PackageFamilyName?.Trim() ?? "";
        if (family.Length > 0 && _familyPrefixes.Any(p => family.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        return name.Contains("driver", StringComparison.OrdinalIgnoreCase)
            && program.Publisher is { Length: > 0 } publisher
            && _driverPublishers.Any(d => publisher.StartsWith(d, StringComparison.OrdinalIgnoreCase));
    }
}
