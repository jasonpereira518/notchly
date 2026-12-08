// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the helper's own small log in %ProgramData%\Notchly\helper.log (the service has no console and no user profile). It keeps to
// about a megabyte: past that the file starts over, keeping one older copy. Any user may create folders under %ProgramData%, so an
// administrator process writes there only after making the folder its own (otherwise a planted link could aim SYSTEM's writes elsewhere).
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Notchly.Helper;

internal static class HelperLog
{
    private static readonly object Gate = new();
    private const long MaximumBytes = 1_000_000;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Notchly");

    public static string FilePath(string name) => Path.Combine(Folder, name);

    public static bool Echo { get; set; }

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    /// <summary>Whether the folder may be written to: any folder for an ordinary process (it writes with its own rights), and for an
    /// administrator only a real directory owned by Administrators or SYSTEM.</summary>
    private static bool Trusted()
    {
        if (!Environment.IsPrivilegedProcess) return true;
        var info = new DirectoryInfo(Folder);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        var owner = info.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        return owner is not null && (owner == Administrators || owner == LocalSystem);
    }

    /// <summary>For an administrator process: replaces a folder that is not trusted with one only administrators can write (users may read).</summary>
    public static void EnsureSecure()
    {
        if (!Environment.IsPrivilegedProcess) return;
        try
        {
            if (Trusted()) return;
            var info = new DirectoryInfo(Folder);
            // A link is removed as a link; its target is left alone. A real folder holds only these logs.
            if (info.Exists) info.Delete(recursive: !info.Attributes.HasFlag(FileAttributes.ReparsePoint));
            var security = new DirectorySecurity();
            security.SetOwner(Administrators);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            foreach (var (who, rights) in new[]
                     {
                         (LocalSystem, FileSystemRights.FullControl), (Administrators, FileSystemRights.FullControl),
                         (new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute),
                     })
                security.AddAccessRule(new FileSystemAccessRule(who, rights, inherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(Folder).Create(security);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (Echo) Console.WriteLine("The log folder could not be secured: " + e.Message);
        }
    }

    public static void Write(string message, Exception? error = null) => Write("helper.log", message, error);

    public static void Write(string file, string message, Exception? error = null)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{(error is null ? "" : " — " + error.GetType().Name + ": " + error.Message)}";
        if (Echo) Console.WriteLine(line);
        lock (Gate)
        {
            try
            {
                if (!Environment.IsPrivilegedProcess) Directory.CreateDirectory(Folder);
                if (!Trusted()) return;
                var path = FilePath(file);
                if (File.Exists(path) && new FileInfo(path).Length > MaximumBytes)
                {
                    File.Copy(path, path + ".old", overwrite: true);
                    File.Delete(path);
                }
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
