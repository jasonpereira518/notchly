// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the door to winget. Upstream drives the brew command line; Windows' package manager has an official COM API, which gives
// structured packages, versions, sources and progress instead of tables to parse. The server runs out of process (the App Installer
// package), is activated from a thread that is in the multithreaded apartment, and works without administrator rights. Collections are
// read by index: the projection's enumerators do not marshal from an unpackaged app.
using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using Serilog;

namespace Notchly.App.Platform.Packages;

internal static class WingetCom
{
    private static readonly Guid PackageManagerClass = new("C53A4F16-787E-42A4-B304-29EFFB4BF597");
    private static PackageManager? _manager;
    private static readonly object Gate = new();

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr instance);

    private const uint LocalServer = 0x4;

    /// <summary>
    /// The package manager, or null when winget is not installed or its server cannot be started. Call from a thread-pool thread
    /// (multithreaded apartment), never from the UI thread.
    /// </summary>
    public static PackageManager? Manager()
    {
        lock (Gate)
        {
            if (_manager is not null) return _manager;
            try
            {
                var iid = new Guid("B375E3B9-F2E0-5C93-87A7-B67497F7E593"); // IPackageManager in the projection
                var clsid = PackageManagerClass;
                var hr = CoCreateInstance(ref clsid, IntPtr.Zero, LocalServer, ref iid, out var pointer);
                if (hr < 0 || pointer == IntPtr.Zero)
                {
                    Log.Information("Packages: winget's COM server is not available (0x{Code:X})", hr);
                    return null;
                }
                _manager = PackageManager.FromAbi(pointer);
                return _manager;
            }
            catch (Exception e)
            {
                Log.Warning(e, "Packages: winget could not be started");
                return null;
            }
        }
    }

    /// <summary>Forgets the cached manager (the server restarted or an update replaced it).</summary>
    public static void Reset()
    {
        lock (Gate) _manager = null;
    }

    /// <summary>Whether winget answers at all (cached after the first success).</summary>
    public static Task<bool> IsAvailableAsync() => Task.Run(() => Manager() is not null);

    /// <summary>The named source (winget, msstore) connected, or null.</summary>
    public static async Task<PackageCatalog?> ConnectAsync(string name)
    {
        if (Manager() is not { } manager) return null;
        try
        {
            var reference = manager.GetPackageCatalogByName(name);
            if (reference is null) return null;
            var result = await reference.ConnectAsync();
            return result.Status == ConnectResultStatus.Ok ? result.PackageCatalog : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Log.Debug(e, "Packages: the {Source} source could not be opened", name);
            return null;
        }
    }

    /// <summary>The installed packages matched against winget and msstore, so each knows its source id and whether an update exists.</summary>
    public static async Task<PackageCatalog?> ConnectInstalledAsync(bool includeStore = true)
    {
        if (Manager() is not { } manager) return null;
        try
        {
            var options = new CreateCompositePackageCatalogOptions();
            var references = manager.GetPackageCatalogs();
            for (var i = 0; i < references.Count; i++)
            {
                var name = references[i].Info.Name;
                if (name == "winget" || (includeStore && name == "msstore")) options.Catalogs.Add(references[i]);
            }
            options.CompositeSearchBehavior = CompositeSearchBehavior.LocalCatalogs;
            var result = await manager.CreateCompositePackageCatalog(options).ConnectAsync();
            return result.Status == ConnectResultStatus.Ok ? result.PackageCatalog : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Log.Debug(e, "Packages: the installed packages could not be listed");
            return null;
        }
    }
}
