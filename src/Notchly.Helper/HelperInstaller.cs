// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: installs and removes the helper service. Run with administrator rights (the app asks for them with one UAC prompt). The
// helper's files are copied under Program Files, where only an administrator can write, so a SYSTEM service never runs code a normal
// program could have replaced; the account allowed to use it and the app it trusts go into a key only an administrator can write.
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using Microsoft.Win32;
using Notchly.Core.Helper;

namespace Notchly.Helper;

internal static class HelperInstaller
{
    private const string LogName = "helper-install.log";

    private static void Say(string message) => HelperLog.Write(LogName, message);

    public static string Folder => HelperAccess.InstallFolder(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

    public static string ExecutablePath => Path.Combine(Folder, "Notchly.Helper.exe");

    /// <summary>Exit code for "run me as an administrator".</summary>
    public const int NeedsAdministrator = 5;

    public static int Install(string userSid, string appPath)
    {
        if (!Environment.IsPrivilegedProcess) return NeedsAdministrator;
        try
        {
            HelperLog.EnsureSecure();
            Say($"Installing for {userSid}, app {appPath}");
            StopAndDeleteService();
            CopyFiles(AppContext.BaseDirectory, Folder);
            WriteRegistry(userSid, appPath);
            // The registered path keeps its own quotes: an unquoted "C:\Program Files\..." would let Windows try "C:\Program.exe" first.
            Sc($"create {HelperProtocol.ServiceName} binPath= \"\\\"{ExecutablePath}\\\"\" start= auto obj= LocalSystem DisplayName= \"{HelperProtocol.ServiceDisplayName}\"");
            Sc($"description {HelperProtocol.ServiceName} \"{HelperAccess.ServiceDescription}\"");
            Sc($"failure {HelperProtocol.ServiceName} reset= {HelperAccess.FailureResetSeconds} actions= {HelperAccess.FailureActions}");
            Sc($"sidtype {HelperProtocol.ServiceName} unrestricted");
            using var service = new ServiceController(HelperProtocol.ServiceName);
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            Say("Installed and running");
            return 0;
        }
        catch (Exception e)
        {
            HelperLog.Write(LogName, "Install failed", e);
            return 1;
        }
    }

    public static int Uninstall()
    {
        if (!Environment.IsPrivilegedProcess) return NeedsAdministrator;
        try
        {
            HelperLog.EnsureSecure();
            Say("Uninstalling");
            StopAndDeleteService();
            RestoreFansLeftBehind();
            Registry.LocalMachine.DeleteSubKeyTree(HelperAccess.RegistryKey, throwOnMissingSubKey: false);
            DeleteFolder(Folder);
            Say("Uninstalled");
            return 0;
        }
        catch (Exception e)
        {
            HelperLog.Write(LogName, "Uninstall failed", e);
            return 1;
        }
    }

    public static Notchly.Core.Fans.IFanHardware FanHardware()
    {
        var clock = Stopwatch.StartNew();
        return new Notchly.Core.Fans.OmenFanHardware(new OmenBios(), OmenBios.BoardProduct(), () => clock.Elapsed);
    }

    /// <summary>The service gives the fans back as it stops; if it could not (it crashed, say), this does before the helper is gone.</summary>
    private static void RestoreFansLeftBehind()
    {
        var marker = new FanMarker();
        if (!marker.Exists) return;
        if (FanHardware().RestoreAutomatic() && marker.Remove()) Say("Fans returned to the system");
        else Say("The fans could not be returned; the firmware drops the setting within two minutes");
    }

    /// <summary>0 when installed and running, 2 when installed but stopped, 3 when not installed.</summary>
    public static int Status()
    {
        try
        {
            using var service = new ServiceController(HelperProtocol.ServiceName);
            var status = service.Status;
            Console.WriteLine(status);
            return status == ServiceControllerStatus.Running ? 0 : 2;
        }
        catch (InvalidOperationException)
        {
            Console.WriteLine("NotInstalled");
            return 3;
        }
    }

    public static (string? UserSid, string? AppPath) ReadRegistry()
    {
        using var key = Registry.LocalMachine.OpenSubKey(HelperAccess.RegistryKey);
        return (key?.GetValue(HelperAccess.RegistryUserSid) as string, key?.GetValue(HelperAccess.RegistryAppPath) as string);
    }

    private static void WriteRegistry(string userSid, string appPath)
    {
        using var key = Registry.LocalMachine.CreateSubKey(HelperAccess.RegistryKey);
        key.SetValue(HelperAccess.RegistryUserSid, userSid);
        key.SetValue(HelperAccess.RegistryAppPath, appPath);
        key.SetValue(HelperAccess.RegistryVersion, HelperProtocol.Version, RegistryValueKind.DWord);
    }

    private static void StopAndDeleteService()
    {
        try
        {
            using var service = new ServiceController(HelperProtocol.ServiceName);
            if (service.Status != ServiceControllerStatus.Stopped)
            {
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
            Sc($"delete {HelperProtocol.ServiceName}");
            Thread.Sleep(500);
        }
        catch (InvalidOperationException) { }
    }

    private static void CopyFiles(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (relative.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void DeleteFolder(string folder)
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
        }
        var parent = Path.GetDirectoryName(folder);
        if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
    }

    private static void Sc(string arguments)
    {
        var start = new ProcessStartInfo("sc.exe", arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("sc.exe did not start.");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(20_000);
        Say($"sc {arguments.Split(' ')[0]} -> {process.ExitCode}");
        if (process.ExitCode != 0 && !arguments.StartsWith("delete", StringComparison.Ordinal)) throw new InvalidOperationException($"sc {arguments.Split(' ')[0]} failed: {output.Trim()}");
    }
}
