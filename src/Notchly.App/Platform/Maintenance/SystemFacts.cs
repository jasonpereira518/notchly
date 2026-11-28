// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: small readers of what Windows knows about files and start-up, so the cleaner, the uninstaller and the WhatsApp manager can
// hand plain facts to Core. Nothing here changes anything except RegistryBackup, which only writes a .reg file of its own.
using System.IO;
using Microsoft.Win32;
using Serilog;

namespace Notchly.App.Platform.Maintenance;

/// <summary>A program that starts with Windows: where the entry lives, its name, and the command it runs.</summary>
internal sealed record StartupEntry(string Source, string Name, string Command, string Location);

internal static class SystemFacts
{
    /// <summary>The text of a file's <c>Zone.Identifier</c> stream (where it was downloaded from), or null when it has none.</summary>
    public static string? ZoneIdentifier(string path)
    {
        try
        {
            using var stream = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            return text.Length > 8192 ? text[..8192] : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return null; }
    }

    /// <summary>The start-up entries a person (not an administrator) could have added: Run keys and the Startup folders, both users'.</summary>
    public static IReadOnlyList<StartupEntry> StartupEntries()
    {
        var entries = new List<StartupEntry>();
        foreach (var (hive, hiveName) in new[] { (Registry.CurrentUser, "HKCU"), (Registry.LocalMachine, "HKLM") })
        foreach (var subKey in new[] { @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\RunOnce", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
        {
            try
            {
                using var key = hive.OpenSubKey(subKey);
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                    if (key.GetValue(name) is string command && command.Length > 0) entries.Add(new StartupEntry("Registry", name, command, $@"{hiveName}\{subKey}"));
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.EnumerateFiles(folder))
                    if (!string.Equals(Path.GetFileName(file), "desktop.ini", StringComparison.OrdinalIgnoreCase))
                        entries.Add(new StartupEntry("Folder", Path.GetFileNameWithoutExtension(file), file, folder));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return entries;
    }

    /// <summary>Scheduled tasks of the current user's folders (name, the programs their actions start); needs no administrator.</summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<string> Programs)> ScheduledTasks()
    {
        var found = new List<(string, IReadOnlyList<string>)>();
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return found;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            void Visit(dynamic folder, int depth)
            {
                if (depth > 6) return;
                foreach (dynamic task in folder.GetTasks(1))
                {
                    try
                    {
                        var programs = new List<string>();
                        foreach (dynamic action in task.Definition.Actions)
                            {
                            string actionPath = action.Path ?? "";
                            if (action.Type == 0 && actionPath.Length > 0) programs.Add(Environment.ExpandEnvironmentVariables(actionPath));
                        }
                        found.Add(((string)task.Name, programs));
                    }
                    catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException) { }
                }
                foreach (dynamic child in folder.GetFolders(0)) Visit(child, depth + 1);
            }
            Visit(service.GetFolder("\\"), 0);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or UnauthorizedAccessException)
        {
            Log.Debug(e, "Maintenance: scheduled tasks could not be listed");
        }
        return found;
    }

    /// <summary>The subkey names directly under a registry path of the current user (empty when it does not exist).</summary>
    public static IReadOnlyList<string> UserSoftwareKeys(string subKey = "Software")
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey);
            return key?.GetSubKeyNames() ?? [];
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }

    /// <summary>Exports a registry branch to a .reg file with reg.exe (so a deletion can be undone by double-clicking it). Returns whether the file exists.</summary>
    public static async Task<bool> ExportRegistryAsync(string key, string file, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var result = await BoundedProcess.RunAsync("reg.exe", $"export \"{key}\" \"{file}\" /y", TimeSpan.FromSeconds(30), cancel);
        return result.Succeeded && File.Exists(file);
    }
}
