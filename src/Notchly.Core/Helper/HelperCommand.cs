// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the rules around installing and talking to the helper that need no Windows API: its command line, where it lives, which
// accounts and which program may use it. The helper checks these against the registry and the process list; the decisions are here so they
// can be tested.
using System.Text.RegularExpressions;

namespace Notchly.Core.Helper;

public enum HelperAction { RunService, RunConsole, Install, Uninstall, Status, ProbeFans, Invalid }

public sealed record HelperCommand(HelperAction Action, string? UserSid = null, string? AppPath = null, string? Error = null)
{
    /// <summary>
    /// <c>--install --user S-1-5-21-… --app C:\…\Notchly.exe</c>, <c>--uninstall</c>, <c>--status</c>, <c>--console</c>, or nothing (the service
    /// manager starts the service with no arguments). Anything else is invalid, so a typo never installs half of something.
    /// </summary>
    public static HelperCommand Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new HelperCommand(HelperAction.RunService);
        switch (args[0].ToLowerInvariant())
        {
            case "--console" when args.Count == 1: return new HelperCommand(HelperAction.RunConsole);
            case "--status" when args.Count == 1: return new HelperCommand(HelperAction.Status);
            case "--probe-fans" when args.Count == 1: return new HelperCommand(HelperAction.ProbeFans);
            case "--uninstall" when args.Count == 1: return new HelperCommand(HelperAction.Uninstall);
            case "--install":
                string? sid = null, app = null;
                for (var i = 1; i < args.Count; i += 2)
                {
                    if (i + 1 >= args.Count) return Invalid($"{args[i]} needs a value.");
                    switch (args[i].ToLowerInvariant())
                    {
                        case "--user": sid = args[i + 1]; break;
                        case "--app": app = args[i + 1]; break;
                        default: return Invalid($"Unknown option {args[i]}.");
                    }
                }
                if (sid is null || !HelperAccess.IsUserSid(sid)) return Invalid("--user needs the account's security identifier (S-1-5-21-…).");
                if (app is null || !HelperAccess.IsApplicationPath(app)) return Invalid("--app needs the full path of Notchly.exe.");
                return new HelperCommand(HelperAction.Install, sid, app);
            default: return Invalid($"Unknown option {args[0]}.");
        }
    }

    private static HelperCommand Invalid(string message) => new(HelperAction.Invalid, Error: message);

    /// <summary>The arguments the app passes to the helper to install it (the user's account and the app it should trust).</summary>
    public static string InstallArguments(string userSid, string appPath) => $"--install --user {userSid} --app \"{appPath}\"";
}

public static class HelperAccess
{
    private static readonly Regex Sid = new(@"^S-1-5-21(-\d{1,10}){3,4}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>A domain or local account's identifier; well-known groups (Everyone, Users) are never accepted as "the user".</summary>
    public static bool IsUserSid(string? text) => text is { Length: <= 128 } && Sid.IsMatch(text);

    /// <summary>A full local path to an .exe: no relative parts, no network share, no device path.</summary>
    public static bool IsApplicationPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 260) return false;
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal)) return false;
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && path.IndexOfAny(['<', '>', '|', '*', '?', '"']) < 0;
    }

    /// <summary>Whether the process on the other end of the pipe is the application the helper was installed for.</summary>
    public static bool IsTrustedClient(string? clientImagePath, string? installedAppPath) =>
        IsApplicationPath(clientImagePath) && IsApplicationPath(installedAppPath)
        && string.Equals(Path.GetFullPath(clientImagePath!), Path.GetFullPath(installedAppPath!), StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder the helper's files are copied to (under Program Files, which only an administrator can write).</summary>
    public static string InstallFolder(string programFiles) => Path.Combine(programFiles, "Notchly", "Helper");

    public const string RegistryKey = @"SOFTWARE\Notchly\Helper";
    public const string RegistryUserSid = "UserSid", RegistryAppPath = "AppPath", RegistryVersion = "ProtocolVersion";

    /// <summary>The service's SDDL-free description: who may start, stop or change it. Only administrators; nothing here widens that.</summary>
    public static string ServiceDescription => "Reads temperatures, fan speeds, power and per-app network use for Notchly, and keeps fan control safe. Runs only for the account that installed it.";

    /// <summary>The restart policy: restart after a crash at 5 s, 15 s and 60 s; the failure count resets after a day (<c>sc failure</c> values).</summary>
    public const string FailureActions = "restart/5000/restart/15000/restart/60000";
    public const int FailureResetSeconds = 86_400;
}
