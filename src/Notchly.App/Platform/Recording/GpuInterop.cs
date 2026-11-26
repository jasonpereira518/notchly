// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the little Direct3D 11 the recorder needs to keep captured frames on the graphics card. Windows.Graphics.Capture hands
// out frames from a pool it recycles, and a video encoder may still be reading one when the pool wants it back, so each frame is
// copied (and cropped to the recorded area) into a texture of the recorder's own. The calls go through the COM vtables by slot
// number, like WindowCapture's item interop, so no graphics package is needed.
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;
using static Notchly.App.Platform.Native;

namespace Notchly.App.Platform.Recording;

/// <summary>A texture the recorder owns, with the WinRT surface the encoder reads. Returned to its pool when nobody uses it.</summary>
internal sealed unsafe class GpuTexture
{
    private readonly GpuDevice _owner;
    private int _users;

    internal GpuTexture(GpuDevice owner, IntPtr texture, IDirect3DSurface surface, int width, int height)
    {
        _owner = owner;
        Texture = texture;
        Surface = surface;
        Width = width;
        Height = height;
    }

    internal IntPtr Texture { get; }
    public IDirect3DSurface Surface { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>One more reader holds the texture (a queued frame, a sample the encoder has).</summary>
    public void Hold() => Interlocked.Increment(ref _users);

    /// <summary>A reader is done; the last one hands the texture back for the next frame.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _users) <= 0) _owner.Return(this);
    }
}

/// <summary>One hardware Direct3D 11 device with its immediate context, shared by the capture pool and the textures copied from it.</summary>
internal sealed unsafe class GpuDevice : IDisposable
{
    private static readonly Guid DxgiDeviceIid = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid DxgiSurfaceIid = new("CAFCB56C-6AC3-4889-BF47-9E23BBD260EC");
    private static readonly Guid MultithreadIid = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");
    private static readonly Guid DxgiAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private const uint FormatB8G8R8A8 = 87, BindShaderResource = 0x8, BindRenderTarget = 0x20;
    private const int SlotCreateTexture2D = 5, SlotCopySubresourceRegion = 46, SlotFlush = 111;

    private readonly IntPtr _device, _context;
    private readonly object _gate = new();
    private readonly Stack<GpuTexture> _free = new();
    private readonly List<GpuTexture> _all = [];
    private int _width, _height;
    private bool _disposed;

    private GpuDevice(IntPtr device, IntPtr context, IDirect3DDevice winrt)
    {
        _device = device;
        _context = context;
        Direct3D = winrt;
    }

    public IDirect3DDevice Direct3D { get; }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);

    /// <summary>A hardware device with BGRA support; null when this PC has none Windows can capture with.</summary>
    public static GpuDevice? Create()
    {
        if (D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT, IntPtr.Zero, 0,
                              D3D11_SDK_VERSION, out var device, out _, out var context) < 0) return null;
        try
        {
            // Capture callbacks, the encoder and the copy all touch the device at once.
            var multithreadIid = MultithreadIid;
            if (Marshal.QueryInterface(device, in multithreadIid, out var multithread) >= 0)
            {
                var slots = *(IntPtr**)multithread;
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)slots[5])(multithread, 1);
                Marshal.Release(multithread);
            }
            var dxgiIid = DxgiDeviceIid;
            if (Marshal.QueryInterface(device, in dxgiIid, out var dxgi) < 0) throw new InvalidOperationException("no DXGI device");
            try
            {
                if (CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable) < 0) throw new InvalidOperationException("no WinRT device");
                try
                {
                    var winrt = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                    var result = new GpuDevice(device, context, winrt);
                    device = IntPtr.Zero;
                    context = IntPtr.Zero;
                    return result;
                }
                finally { Marshal.Release(inspectable); }
            }
            finally { Marshal.Release(dxgi); }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (device != IntPtr.Zero) Marshal.Release(device);
        }
    }

    /// <summary>Sets the size of the textures this device hands out; textures of another size are dropped.</summary>
    public void SetOutputSize(int width, int height)
    {
        lock (_gate)
        {
            if (_width == width && _height == height) return;
            _width = width;
            _height = height;
            foreach (var texture in _all) ReleaseCom(texture.Texture);
            _all.Clear();
            _free.Clear();
        }
    }

    /// <summary>A texture of the output size for the next frame; null when every one is still in use (the encoder is behind).</summary>
    public GpuTexture? Rent(int limit = 12)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (_free.Count > 0)
            {
                var reused = _free.Pop();
                reused.Hold();
                return reused;
            }
            if (_all.Count >= limit) return null;
            var made = CreateTexture(_width, _height);
            if (made is null) return null;
            _all.Add(made);
            made.Hold();
            return made;
        }
    }

    internal void Return(GpuTexture texture)
    {
        lock (_gate)
        {
            if (_disposed || texture.Width != _width || texture.Height != _height) return;
            _free.Push(texture);
        }
    }

    private GpuTexture? CreateTexture(int width, int height)
    {
        var description = new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = FormatB8G8R8A8,
            SampleCount = 1, SampleQuality = 0, Usage = 0, BindFlags = BindShaderResource | BindRenderTarget,
        };
        var slots = *(IntPtr**)_device;
        var create = (delegate* unmanaged[Stdcall]<IntPtr, Texture2DDescription*, IntPtr, IntPtr*, int>)slots[SlotCreateTexture2D];
        IntPtr texture;
        if (create(_device, &description, IntPtr.Zero, &texture) < 0 || texture == IntPtr.Zero) return null;
        try
        {
            var dxgiSurfaceIid = DxgiSurfaceIid;
            if (Marshal.QueryInterface(texture, in dxgiSurfaceIid, out var dxgiSurface) < 0) { Marshal.Release(texture); return null; }
            try
            {
                if (CreateDirect3D11SurfaceFromDXGISurface(dxgiSurface, out var inspectable) < 0) { Marshal.Release(texture); return null; }
                try
                {
                    var surface = WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(inspectable);
                    return new GpuTexture(this, texture, surface, width, height);
                }
                finally { Marshal.Release(inspectable); }
            }
            finally { Marshal.Release(dxgiSurface); }
        }
        catch (Exception)
        {
            Marshal.Release(texture);
            return null;
        }
    }

    /// <summary>Copies the part of a capture frame the box covers (pixels, inside the frame) into the top-left of <paramref name="target"/>.</summary>
    public bool Copy(IDirect3DSurface source, int left, int top, int width, int height, GpuTexture target)
    {
        var abi = WinRT.MarshalInterface<IDirect3DSurface>.FromManaged(source);
        if (abi == IntPtr.Zero) return false;
        try
        {
            var accessIid = DxgiAccessIid;
            if (Marshal.QueryInterface(abi, in accessIid, out var access) < 0) return false;
            try
            {
                var textureIid = Texture2DIid;
                var accessSlots = *(IntPtr**)access;
                IntPtr sourceTexture;
                if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)accessSlots[3])(access, &textureIid, &sourceTexture) < 0) return false;
                try
                {
                    var box = new Box { Left = (uint)left, Top = (uint)top, Front = 0, Right = (uint)(left + width), Bottom = (uint)(top + height), Back = 1 };
                    var slots = *(IntPtr**)_context;
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)slots[SlotCopySubresourceRegion])(
                        _context, target.Texture, 0, 0, 0, 0, sourceTexture, 0, &box);
                    // The encoder reads the texture on another queue: push the copy to the card now.
                    ((delegate* unmanaged[Stdcall]<IntPtr, void>)slots[SlotFlush])(_context);
                    return true;
                }
                finally { Marshal.Release(sourceTexture); }
            }
            finally { Marshal.Release(access); }
        }
        finally { Marshal.Release(abi); }
    }

    private static void ReleaseCom(IntPtr pointer)
    {
        if (pointer != IntPtr.Zero) Marshal.Release(pointer);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var texture in _all) ReleaseCom(texture.Texture);
            _all.Clear();
            _free.Clear();
        }
        ReleaseCom(_context);
        ReleaseCom(_device);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDescription
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }
}
