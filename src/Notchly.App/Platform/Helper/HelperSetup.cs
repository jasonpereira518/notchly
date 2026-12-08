// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: installs and removes the elevated helper from the app. The helper's own program does the work; the app starts it with the
// "runas" verb, which is what shows the one UAC prompt, and reads how it ended from its exit code. Nothing the app does needs administrator
// rights otherwise.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using Notchly.Core.Helper;
using Serilog;

namespace Notchly.App.Platform.Helper;

public enum HelperSetupResult { Done, Declined, NeedsAdministrator, Failed, MissingFiles }

public static class HelperSetup
{
    private static string Payload => Path.Combine(AppContext.BaseDirectory, "Helper", "Notchly.Helper.exe");

    /// <summary>Whether the helper's files are beside the app (a build without them cannot install it).</summary>
    public static bool PayloadAvailable => File.Exists(Payload);

    public static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Notchly", "helper-install.log");

    public static Task<HelperSetupResult> InstallAsync(CancellationToken cancel = default)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        var app = Environment.ProcessPath;
        if (!HelperAccess.IsUserSid(sid) || !HelperAccess.IsApplicationPath(app)) return Task.FromResult(HelperSetupResult.Failed);
        return RunAsync(HelperCommand.InstallArguments(sid!, app!), cancel);
    }

    public static Task<HelperSetupResult> UninstallAsync(CancellationToken cancel = default) => RunAsync("--uninstall", cancel);

    private static async Task<HelperSetupResult> RunAsync(string arguments, CancellationToken cancel)
    {
        if (!PayloadAvailable) return HelperSetupResult.MissingFiles;
        try
        {
            var start = new ProcessStartInfo(Payload, arguments) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetDirectoryName(Payload)! };
            using var process = Process.Start(start);
            if (process is null) return HelperSetupResult.Failed;
            await process.WaitForExitAsync(cancel).ConfigureAwait(false);
            Log.Information("The helper's {Arguments} ended with {Code}", arguments.Split(' ')[0], process.ExitCode);
            return process.ExitCode switch { 0 => HelperSetupResult.Done, 5 => HelperSetupResult.NeedsAdministrator, _ => HelperSetupResult.Failed };
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return HelperSetupResult.Declined; }
        catch (Win32Exception e)
        {
            Log.Warning(e, "The helper could not be started");
            return HelperSetupResult.Failed;
        }
    }

    public static string Describe(HelperSetupResult result) => result switch
    {
        HelperSetupResult.Done => "Done.",
        HelperSetupResult.Declined => "Windows did not get permission, so nothing changed.",
        HelperSetupResult.NeedsAdministrator => "Administrator rights are needed.",
        HelperSetupResult.MissingFiles => "The helper's files are not beside this copy of Notchly. Build the whole solution and try again.",
        _ => $"It did not finish. The details are in {LogPath}.",
    };
}
