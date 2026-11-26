// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: reads the pictures of a video file one at a time (upstream uses AVAssetReader / AVAssetImageGenerator). The editor needs
// the frame at the playhead and the exporter every frame in order, so this is Media Foundation's source reader, asked for RGB32 and
// left to convert from H.264. Only the few interface slots used are called, through their vtables, so no interop package is needed.
using System.IO;
using System.Runtime.InteropServices;

namespace Notchly.App.Platform.Recording;

/// <summary>One decoded picture: top-down BGRA (alpha 255) and the time it shows at.</summary>
internal sealed record VideoFrame(byte[] Bgra, int Width, int Height, TimeSpan Time);

internal sealed unsafe class VideoFrameReader : IDisposable
{
    private const uint FirstVideoStream = 0xFFFFFFFC, AllStreams = 0xFFFFFFFE, MediaSource = 0xFFFFFFFF;
    private const uint EndOfStream = 0x2, CurrentMediaTypeChanged = 0x20;
    private static readonly Guid EnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid VideoMajor = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00AA00389B71");
    private static readonly Guid FrameSizeKey = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid DefaultStrideKey = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid DurationKey = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
    private static bool _started;
    private static readonly object StartGate = new();

    private static readonly Guid DisplayApertureKey = new("d7388766-18fe-48c6-a177-ee894867c8c4");
    private IntPtr _reader;
    private int _stride, _codedWidth, _codedHeight, _cropX, _cropY, _visibleWidth, _visibleHeight;

    private VideoFrameReader(IntPtr reader, int codedWidth, int codedHeight, int stride, TimeSpan duration, (int X, int Y, int Width, int Height) visible, int rotation)
    {
        _reader = reader;
        Rotation = rotation;
        _codedWidth = codedWidth;
        _codedHeight = codedHeight;
        _stride = stride;
        Duration = duration;
        Apply(visible);
    }

    /// <summary>Encoders pad to whole macroblocks (a 360 high picture is coded 368 high) and say which part is real: only that part is shown.</summary>
    private void Apply((int X, int Y, int Width, int Height) visible)
    {
        _cropX = visible.X;
        _cropY = visible.Y;
        _visibleWidth = visible.Width;
        _visibleHeight = visible.Height;
    }

    private static (int X, int Y, int Width, int Height) Aperture(IntPtr type, int codedWidth, int codedHeight)
    {
        var key = DisplayApertureKey;
        uint size;
        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(type, 14))(type, &key, &size) >= 0 && size >= 16)
        {
            var area = stackalloc byte[(int)size];
            uint written;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, uint, uint*, int>)Slot(type, 15))(type, &key, area, size, &written) >= 0)
            {
                int x = *(short*)(area + 2), y = *(short*)(area + 6), width = *(int*)(area + 8), height = *(int*)(area + 12);
                if (width > 0 && height > 0 && x >= 0 && y >= 0 && x + width <= codedWidth && y + height <= codedHeight) return (x, y, width, height);
            }
        }
        return (0, 0, codedWidth, codedHeight);
    }

    /// <summary>The width of the pictures handed out (after any rotation).</summary>
    public int Width => Rotation is 90 or 270 ? _visibleHeight : _visibleWidth;

    /// <summary>The height of the pictures handed out (after any rotation).</summary>
    public int Height => Rotation is 90 or 270 ? _visibleWidth : _visibleHeight;

    public TimeSpan Duration { get; }

    /// <summary>Degrees clockwise (0, 90, 180, 270) the decoded pictures are turned before they are handed out; phones record sideways and say so in the file.</summary>
    public int Rotation { get; }

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attributes, uint size);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public long Signed;
        [FieldOffset(8)] public ulong Unsigned;
    }

    private static IntPtr Slot(IntPtr instance, int index) => (*(IntPtr**)instance)[index];

    private static bool Startup()
    {
        lock (StartGate)
        {
            if (_started) return true;
            // MF_VERSION: SDK 2, API 0x70.
            if (MFStartup(0x00020070, 0) < 0) return false;
            _started = true;
            return true;
        }
    }

    /// <summary>Opens the first video stream of <paramref name="path"/>; null when Windows cannot decode it. <paramref name="rotationDegrees"/> turns every picture clockwise (the file's own orientation).</summary>
    public static VideoFrameReader? Open(string path, int rotationDegrees = 0)
    {
        if (!Startup() || !File.Exists(path)) return null;
        IntPtr attributes = IntPtr.Zero, reader = IntPtr.Zero, wanted = IntPtr.Zero, current = IntPtr.Zero;
        try
        {
            if (MFCreateAttributes(out attributes, 1) < 0) return null;
            var processing = EnableVideoProcessing;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(attributes, 21))(attributes, &processing, 1) < 0) return null;
            if (MFCreateSourceReaderFromURL(path, attributes, out reader) < 0) return null;
            // Only the picture is wanted.
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, AllStreams, 0);
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, FirstVideoStream, 1) < 0) return null;

            if (MFCreateMediaType(out wanted) < 0) return null;
            var major = MajorType; var video = VideoMajor; var subtype = Subtype; var rgb = Rgb32;
            var setGuid = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(wanted, 24);
            if (setGuid(wanted, &major, &video) < 0 || setGuid(wanted, &subtype, &rgb) < 0) return null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(reader, 7))(reader, FirstVideoStream, IntPtr.Zero, wanted) < 0) return null;

            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(reader, 6))(reader, FirstVideoStream, &current) < 0) return null;
            ulong packed;
            var size = FrameSizeKey;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Slot(current, 8))(current, &size, &packed) < 0) return null;
            uint stride = 0;
            var strideKey = DefaultStrideKey;
            var hasStride = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(current, 7))(current, &strideKey, &stride) >= 0;
            var width = (int)(packed >> 32);
            var height = (int)(packed & 0xFFFFFFFF);
            // RGB32 from the converter is bottom-up unless the type says otherwise.
            var signedStride = hasStride ? (int)stride : -width * 4;

            var duration = TimeSpan.Zero;
            var variant = new PropVariant();
            var durationKey = DurationKey;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, PropVariant*, int>)Slot(reader, 12))(reader, MediaSource, &durationKey, &variant) >= 0 && variant.Type == 21)
                duration = TimeSpan.FromTicks((long)variant.Unsigned);

            var result = new VideoFrameReader(reader, width, height, signedStride, duration, Aperture(current, width, height), ((rotationDegrees % 360) + 360) % 360 is var turn && turn % 90 == 0 ? turn : 0);
            reader = IntPtr.Zero;
            return result;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (current != IntPtr.Zero) Marshal.Release(current);
            if (wanted != IntPtr.Zero) Marshal.Release(wanted);
            if (attributes != IntPtr.Zero) Marshal.Release(attributes);
            if (reader != IntPtr.Zero) Marshal.Release(reader);
        }
    }

    /// <summary>Moves so the next read starts at (or just before) <paramref name="position"/>.</summary>
    public bool Seek(TimeSpan position)
    {
        if (_reader == IntPtr.Zero) return false;
        var variant = new PropVariant { Type = 20, Signed = Math.Max(0, position.Ticks) };
        var none = Guid.Empty;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PropVariant*, int>)Slot(_reader, 8))(_reader, &none, &variant) >= 0;
    }

    /// <summary>The next picture, or null at the end. <paramref name="reuse"/> may hold a buffer of the right size to fill.</summary>
    public VideoFrame? Next(byte[]? reuse = null)
    {
        if (_reader == IntPtr.Zero) return null;
        while (true)
        {
            uint streamFlags;
            long stamp;
            IntPtr sample = IntPtr.Zero;
            var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Slot(_reader, 9))(
                _reader, FirstVideoStream, 0, null, &streamFlags, &stamp, &sample);
            if (hr < 0) return null;
            try
            {
                if ((streamFlags & EndOfStream) != 0) return null;
                if ((streamFlags & CurrentMediaTypeChanged) != 0) RefreshType();
                if (sample == IntPtr.Zero) continue; // a gap in the stream
                return Copy(sample, stamp, reuse);
            }
            finally
            {
                if (sample != IntPtr.Zero) Marshal.Release(sample);
            }
        }
    }

    private void RefreshType()
    {
        IntPtr current = IntPtr.Zero;
        if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(_reader, 6))(_reader, FirstVideoStream, &current) < 0) return;
        try
        {
            ulong packed;
            var size = FrameSizeKey;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Slot(current, 8))(current, &size, &packed) >= 0)
            {
                _codedWidth = (int)(packed >> 32);
                _codedHeight = (int)(packed & 0xFFFFFFFF);
                Apply(Aperture(current, _codedWidth, _codedHeight));
            }
            uint stride;
            var strideKey = DefaultStrideKey;
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(current, 7))(current, &strideKey, &stride) >= 0) _stride = (int)stride;
        }
        finally { Marshal.Release(current); }
    }

    private VideoFrame? Copy(IntPtr sample, long stamp, byte[]? reuse)
    {
        IntPtr buffer;
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(sample, 41))(sample, &buffer) < 0) return null;
        try
        {
            byte* data;
            uint maximum, length;
            if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &maximum, &length) < 0) return null;
            try
            {
                var codedRow = _codedWidth * 4;
                var rowStep = Math.Abs(_stride) < codedRow ? codedRow : Math.Abs(_stride);
                if (length < (uint)(rowStep * (_codedHeight - 1) + codedRow)) return null;
                var rowBytes = _visibleWidth * 4;
                var visibleHeight = _visibleHeight;
                var pixels = Rotation == 0 && reuse is not null && reuse.Length == rowBytes * visibleHeight ? reuse : new byte[rowBytes * visibleHeight];
                // The converter's RGB32 is a bottom-up DIB whatever sign the stride attribute carries (measured on this PC: it reads positive).
                const bool bottomUp = true;
                fixed (byte* destination = pixels)
                {
                    for (var row = 0; row < visibleHeight; row++)
                    {
                        var codedRowIndex = _cropY + row;
                        // The picture fills the first rows of the buffer, bottom row first; macroblock padding (368 rows for 360) follows it.
                        var sourceRow = bottomUp ? _cropY + visibleHeight - 1 - row : codedRowIndex;
                        var source = data + (long)sourceRow * rowStep + _cropX * 4;
                        var target = destination + (long)row * rowBytes;
                        Buffer.MemoryCopy(source, target, rowBytes, rowBytes);
                        // The converter leaves the fourth byte unset.
                        for (var x = 3; x < rowBytes; x += 4) target[x] = 255;
                    }
                }
                return Rotation == 0
                    ? new VideoFrame(pixels, _visibleWidth, visibleHeight, TimeSpan.FromTicks(stamp))
                    : new VideoFrame(Turned(pixels, _visibleWidth, visibleHeight, Rotation, reuse), Width, Height, TimeSpan.FromTicks(stamp));
            }
            finally { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer); }
        }
        finally { Marshal.Release(buffer); }
    }

    /// <summary>The pixels turned clockwise by 90, 180 or 270 degrees (<paramref name="reuse"/> is filled when it is the right size).</summary>
    internal static byte[] Turned(byte[] source, int width, int height, int degrees, byte[]? reuse = null)
    {
        var target = reuse is not null && reuse.Length == source.Length ? reuse : new byte[source.Length];
        var src = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(source.AsSpan());
        var dst = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(target.AsSpan());
        switch (degrees)
        {
            case 90:
                // (x, y) goes to (height - 1 - y, x) in a picture height wide and width high.
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                        dst[x * height + (height - 1 - y)] = src[y * width + x];
                break;
            case 180:
                for (var i = 0; i < src.Length; i++) dst[src.Length - 1 - i] = src[i];
                break;
            case 270:
                for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                        dst[(width - 1 - x) * height + y] = src[y * width + x];
                break;
            default:
                source.CopyTo(target, 0);
                break;
        }
        return target;
    }

    public void Dispose()
    {
        if (_reader == IntPtr.Zero) return;
        Marshal.Release(_reader);
        _reader = IntPtr.Zero;
    }
}
