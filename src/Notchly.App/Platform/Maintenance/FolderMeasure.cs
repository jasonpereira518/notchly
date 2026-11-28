// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: how big a folder is and which files it holds, for the cleaner's review list. Links are never followed (a junction into
// another drive must not count, or be deleted), unreadable folders are skipped, and a cancel stops the walk between entries.
using System.IO;

namespace Notchly.App.Platform.Maintenance;

internal static class FolderMeasure
{
    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    private static readonly EnumerationOptions Top = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    /// <summary>The bytes of every file under <paramref name="path"/> (or of the file itself); 0 when it is missing or a link.</summary>
    public static long Size(string path, CancellationToken cancel = default)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) return 0;
            if (!attributes.HasFlag(FileAttributes.Directory)) return new FileInfo(path).Length;
            long total = 0;
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", Walk))
            {
                cancel.ThrowIfCancellationRequested();
                try { total += file.Length; } catch (IOException) { }
            }
            return total;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The newest write time of anything under the path (the folder's own when it is empty); null when missing.</summary>
    public static DateTime? NewestWrite(string path, CancellationToken cancel = default)
    {
        try
        {
            if (File.Exists(path)) return File.GetLastWriteTime(path);
            if (!Directory.Exists(path)) return null;
            var newest = Directory.GetLastWriteTime(path);
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", Walk))
            {
                cancel.ThrowIfCancellationRequested();
                try { if (file.LastWriteTime > newest) newest = file.LastWriteTime; } catch (IOException) { }
            }
            return newest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The names directly inside a folder (files and folders, links skipped); empty when it is missing or unreadable.</summary>
    public static IReadOnlyList<string> Names(string folder)
    {
        try { return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Top).Select(i => i.Name).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Whether the path itself is a link (symbolic link or junction).</summary>
    public static bool IsLink(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes a folder or file for good, skipping links instead of following them. Returns whether it is gone.</summary>
    public static bool DeletePermanently(string path)
    {
        try
        {
            if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); return true; }
            if (!Directory.Exists(path)) return true;
            if (IsLink(path)) { Directory.Delete(path, false); return true; }
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { try { if (entry is DirectoryInfo) Directory.Delete(entry.FullName, false); else File.Delete(entry.FullName); } catch (IOException) { } continue; }
                DeletePermanently(entry.FullName);
            }
            Directory.Delete(path, false);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return !File.Exists(path) && !Directory.Exists(path); }
    }
}
