// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the identity of a file or folder as the file system knows it (volume serial and file index). The cleaner and the uninstaller
// record it when something is found and compare it again right before removing, so a path that was swapped for something else in between
// is never deleted (upstream compares device and inode). Reading it never changes anything.
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Notchly.App.Platform.Maintenance;

internal static class FileIdentity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);

    private const uint ShareAll = 0x7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

    /// <summary>
    /// The identity of the item at <paramref name="path"/> itself (a link is identified, not followed), or null when it is missing or
    /// unreadable. Folders and files are both supported.
    /// </summary>
    public static string? Read(string path)
    {
        try
        {
            using var handle = CreateFileW(@"\\?\" + Path.GetFullPath(path).TrimEnd('\\'), 0, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
            return $"{info.VolumeSerialNumber:X8}:{info.FileIndexHigh:X8}{info.FileIndexLow:X8}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>Whether the path or any folder above it is a link, which would make a removal land somewhere else.</summary>
    public static bool InsideLink(string path)
    {
        try
        {
            var current = new DirectoryInfo(Path.GetFullPath(path));
            while (current is not null)
            {
                if (current.Exists || File.Exists(current.FullName))
                {
                    if (current.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
                }
                current = current.Parent;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }
}
