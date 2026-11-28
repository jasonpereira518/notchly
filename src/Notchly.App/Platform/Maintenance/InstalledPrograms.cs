// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: what is installed on this PC, read straight from where Windows keeps it. Desktop programs register an "Uninstall" key
// (machine-wide, 32-bit on a 64-bit system, and per user); packaged apps are listed by the package manager. Upstream asks the same
// question of /Applications and Spotlight (InstalledApps.swift). Reading changes nothing.
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Serilog;
using Windows.Management.Deployment;

namespace Notchly.App.Platform.Maintenance;

/// <summary>One registered desktop program, as its Uninstall key says.</summary>
internal sealed record RawProgram(
    string Hive, string SubKeyName, string DisplayName, string Publisher, string Version, string InstallLocation,
    string UninstallString, string QuietUninstallString, string DisplayIcon, long EstimatedSizeKb, bool SystemComponent,
    bool WindowsInstaller, string ParentKeyName, string ReleaseType, long LastWriteTicks)
{
    /// <summary>The key as a path ("HKLM\SOFTWARE\...\Uninstall\{GUID}").</summary>
    public string KeyPath => $@"{Hive}\{InstalledPrograms.UninstallPath(Hive, SubKeyName)}";
}

/// <summary>One packaged (Store or sideloaded) app.</summary>
internal sealed record RawPackage(
    string FullName, string FamilyName, string DisplayName, string Publisher, string Version, string InstallLocation,
    bool IsFramework, bool IsResource, bool IsSystem, bool IsDevelopmentMode);

internal static class InstalledPrograms
{
    private const string UninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallRoot32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKeyW(IntPtr key, IntPtr className, IntPtr classNameLength, IntPtr reserved, IntPtr subKeys, IntPtr maxSubKeyLength,
        IntPtr maxClassLength, IntPtr values, IntPtr maxValueNameLength, IntPtr maxValueLength, IntPtr securityDescriptor, out long lastWrite);

    /// <summary>The registry path (without the hive) the programs of a hive are read from; the 32-bit view is a different path under HKLM.</summary>
    public static string UninstallPath(string hive, string subKeyName) => hive.EndsWith("32", StringComparison.Ordinal)
        ? $@"{UninstallRoot32}\{subKeyName}"
        : $@"{UninstallRoot}\{subKeyName}";

    /// <summary>Every desktop program that registered an uninstall entry (system components and updates included; the callers filter).</summary>
    public static IReadOnlyList<RawProgram> Desktop()
    {
        var found = new List<RawProgram>();
        Read(Registry.LocalMachine, UninstallRoot, "HKLM", found);
        Read(Registry.LocalMachine, UninstallRoot32, "HKLM32", found);
        Read(Registry.CurrentUser, UninstallRoot, "HKCU", found);
        return found;
    }

    private static void Read(RegistryKey hive, string path, string hiveName, List<RawProgram> into)
    {
        try
        {
            using var root = hive.OpenSubKey(path);
            if (root is null) return;
            foreach (var name in root.GetSubKeyNames())
            {
                try
                {
                    using var key = root.OpenSubKey(name);
                    if (key is null) continue;
                    string Text(string value) => key.GetValue(value) as string ?? "";
                    long Number(string value) => key.GetValue(value) switch { int i => i, long l => l, string s when long.TryParse(s, out var n) => n, _ => 0 };
                    var display = Text("DisplayName").Trim();
                    if (display.Length == 0) continue;
                    long lastWrite = 0;
                    var handle = key.Handle.DangerousGetHandle();
                    if (RegQueryInfoKeyW(handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var stamp) != 0) stamp = 0;
                    lastWrite = stamp;
                    into.Add(new RawProgram(hiveName, name, display, Text("Publisher").Trim(), Text("DisplayVersion").Trim(), Text("InstallLocation").Trim().Trim('"'),
                        Text("UninstallString").Trim(), Text("QuietUninstallString").Trim(), Text("DisplayIcon").Trim(), Number("EstimatedSize"),
                        Number("SystemComponent") == 1, Number("WindowsInstaller") == 1, Text("ParentKeyName"), Text("ReleaseType"), lastWrite));
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Debug(e, "Installed programs: {Hive} could not be read", hiveName);
        }
    }

    /// <summary>Every packaged app of the current user.</summary>
    public static IReadOnlyList<RawPackage> Packaged()
    {
        var found = new List<RawPackage>();
        try
        {
            foreach (var package in new PackageManager().FindPackagesForUser(""))
            {
                try
                {
                    var id = package.Id;
                    string display;
                    try { display = package.DisplayName; } catch (Exception e) when (e is COMException or InvalidOperationException) { display = ""; }
                    string publisher;
                    try { publisher = package.PublisherDisplayName; } catch (Exception e) when (e is COMException or InvalidOperationException) { publisher = ""; }
                    string location;
                    try { location = package.InstalledLocation?.Path ?? ""; } catch (Exception e) when (e is COMException or InvalidOperationException or FileNotFoundException) { location = ""; }
                    var v = id.Version;
                    found.Add(new RawPackage(id.FullName, id.FamilyName, display, publisher, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", location,
                        package.IsFramework, package.IsResourcePackage, package.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System, package.IsDevelopmentMode));
                }
                catch (Exception e) when (e is COMException or InvalidOperationException) { }
            }
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Debug(e, "Installed programs: packaged apps could not be listed");
        }
        return found;
    }

    /// <summary>The family names of every packaged app (what a leftover folder of <c>%LOCALAPPDATA%\Packages</c> is owned by).</summary>
    public static IReadOnlySet<string> PackageFamilies() => Packaged().Select(p => p.FamilyName).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<RawProgram>? _snapshot;
    private static DateTime _snapshotAt;

    /// <summary>
    /// Whether an installed program claims a start-up entry: the entry's name matches a program's name or publisher, or its command
    /// runs from a program's install folder. The cleaner's second, independent signal (a moved binary is not an uninstalled app).
    /// </summary>
    public static bool OwnsStartupEntry(string entryName)
    {
        if (_snapshot is null || DateTime.Now - _snapshotAt > TimeSpan.FromMinutes(2)) { _snapshot = Desktop(); _snapshotAt = DateTime.Now; }
        var name = Normalized(entryName);
        if (name.Length == 0) return false;
        foreach (var program in _snapshot)
        {
            var display = Normalized(program.DisplayName);
            if (display.Length > 0 && (display.Contains(name, StringComparison.Ordinal) || name.Contains(display, StringComparison.Ordinal))) return true;
            var publisher = Normalized(program.Publisher);
            if (publisher.Length > 2 && (name.Contains(publisher, StringComparison.Ordinal) || publisher.Contains(name, StringComparison.Ordinal))) return true;
        }
        return false;
    }

    private static string Normalized(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
