// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the helper's own small log in %ProgramData%\Notchly\helper.log (the service has no console and no user profile). It keeps to
// about a megabyte: past that the file starts over, keeping one older copy.
using System.IO;

namespace Notchly.Helper;

internal static class HelperLog
{
    private static readonly object Gate = new();
    private const long MaximumBytes = 1_000_000;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Notchly");

    public static string FilePath(string name) => Path.Combine(Folder, name);

    public static bool Echo { get; set; }

    public static void Write(string message, Exception? error = null) => Write("helper.log", message, error);

    public static void Write(string file, string message, Exception? error = null)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{(error is null ? "" : " — " + error.GetType().Name + ": " + error.Message)}";
        if (Echo) Console.WriteLine(line);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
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
