// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the Recycle Bin for the cleaner, the uninstaller and the WhatsApp manager. Upstream moves reviewed items to the macOS Trash;
// here they go to the Recycle Bin, so a wrong click can be undone from Explorer. Sizes come from the shell's own bookkeeping.
using System.IO;
using System.Runtime.InteropServices;
using Serilog;

namespace Notchly.App.Platform.Maintenance;

internal static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ShQueryRbInfo
    {
        public uint Size;
        // The header pads the 64-bit structure after its size (the packing only holds the two counters together).
        public uint Padding;
        public long SizeOnDisk;
        public long ItemCount;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref ShQueryRbInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOpStruct operation);

    private const uint FoDelete = 0x3;
    private const ushort FofSilent = 0x4, FofNoConfirmation = 0x10, FofAllowUndo = 0x40, FofNoErrorUi = 0x400;

    /// <summary>What the Recycle Bin of all drives holds: bytes and items; null when the shell cannot say.</summary>
    public static (long Bytes, long Items)? Query()
    {
        var info = new ShQueryRbInfo { Size = (uint)Marshal.SizeOf<ShQueryRbInfo>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.SizeOnDisk, info.ItemCount) : null;
    }

    /// <summary>
    /// Sends files and folders to the Recycle Bin (never a permanent delete when the shell can keep them). Returns the paths that are gone
    /// afterwards. Every path must be absolute; anything else is skipped.
    /// </summary>
    public static IReadOnlyList<string> Delete(IEnumerable<string> paths)
    {
        var gone = new List<string>();
        foreach (var path in paths)
        {
            if (!Path.IsPathFullyQualified(path) || (!File.Exists(path) && !Directory.Exists(path))) continue;
            var operation = new ShFileOpStruct
            {
                Function = FoDelete,
                From = path + "\0",
                Flags = (ushort)(FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent),
            };
            var code = SHFileOperation(ref operation);
            if (code == 0 && !operation.AnyOperationsAborted && !File.Exists(path) && !Directory.Exists(path)) gone.Add(path);
            else Log.Debug("Recycle Bin: {Path} was not removed (code {Code})", path, code);
        }
        return gone;
    }
}
