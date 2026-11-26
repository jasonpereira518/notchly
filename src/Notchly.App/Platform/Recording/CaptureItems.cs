// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the capture items Windows.Graphics.Capture records from. A window item exists in WindowCapture already (screenshots
// read single frames); recording also needs a whole display, which has its own slot on the same interop interface.
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using static Notchly.App.Platform.Native;

namespace Notchly.App.Platform.Recording;

internal static unsafe class CaptureItems
{
    private static readonly Guid InteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid ItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    /// <summary>IGraphicsCaptureItemInterop::CreateForWindow (slot 3).</summary>
    public static GraphicsCaptureItem? ForWindow(IntPtr window) => Create(3, window);

    /// <summary>IGraphicsCaptureItemInterop::CreateForMonitor (slot 4); the handle is an HMONITOR.</summary>
    public static GraphicsCaptureItem? ForMonitor(IntPtr monitor) => Create(4, monitor);

    private static GraphicsCaptureItem? Create(int slot, IntPtr handle)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        if (WindowsCreateString(name, name.Length, out var className) < 0) return null;
        IntPtr factory;
        try
        {
            if (RoGetActivationFactory(className, InteropIid, out factory) < 0) return null;
        }
        finally { WindowsDeleteString(className); }
        try
        {
            var vtable = *(IntPtr**)factory;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[slot];
            var iid = ItemIid;
            IntPtr item;
            if (create(factory, handle, &iid, &item) < 0 || item == IntPtr.Zero) return null;
            try { return GraphicsCaptureItem.FromAbi(item); }
            finally { Marshal.Release(item); }
        }
        finally { Marshal.Release(factory); }
    }
}
