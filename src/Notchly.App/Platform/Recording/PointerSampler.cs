// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: port of upstream's RecorderPointerSampler. While a recording runs, the pointer is read 125 times a second (where it is,
// which of four shapes it shows, whether it is showing at all), button presses become click events, and the moments keys went down are
// kept for the typing zoom. Everything is polled (GetCursorPos, GetCursorInfo, GetAsyncKeyState): no hook is installed, and no key is
// ever recorded, only when one went down.
using System.Diagnostics;
using System.Runtime.InteropServices;
using Notchly.Core.Recorder;

namespace Notchly.App.Platform.Recording;

internal sealed class PointerSampler : IDisposable
{
    private const double Interval = 1.0 / 125;
    private readonly Func<Native.RECT> _area;
    private readonly Func<double?> _recordingTime;
    private readonly List<PointerSample> _samples = [];
    private readonly List<PointerClick> _clicks = [];
    private readonly List<double> _keys = [];
    private readonly object _gate = new();
    private readonly bool[] _keyWasDown = new bool[256];
    private Thread? _thread;
    private volatile bool _stop;
    private bool _buttonWasDown;

    /// <param name="area">The recorded area in screen pixels, read each tick (a recorded window can move).</param>
    /// <param name="recordingTime">Seconds into the recording, or null while it is paused (nothing is kept then).</param>
    public PointerSampler(Func<Native.RECT> area, Func<double?> recordingTime)
    {
        _area = area;
        _recordingTime = recordingTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size, Flags;
        public IntPtr Cursor;
        public Native.POINT Position;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint milliseconds);

    private static readonly IntPtr Arrow = LoadCursor(IntPtr.Zero, 32512), IBeam = LoadCursor(IntPtr.Zero, 32513),
        Cross = LoadCursor(IntPtr.Zero, 32515), Hand = LoadCursor(IntPtr.Zero, 32649);

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Recorder pointer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        timeBeginPeriod(1);
        try
        {
            var clock = Stopwatch.StartNew();
            var next = 0.0;
            while (!_stop)
            {
                Sample();
                next += Interval;
                var wait = next - clock.Elapsed.TotalSeconds;
                if (wait > 0.002) Thread.Sleep(Math.Max(1, (int)(wait * 1000) - 1));
                else if (wait < -0.25) next = clock.Elapsed.TotalSeconds; // the machine stalled: do not burst to catch up
            }
        }
        finally { timeEndPeriod(1); }
    }

    private void Sample()
    {
        var time = _recordingTime();
        // The button and key edges are tracked even while paused so a press that spans a pause is not read as new afterwards.
        var down = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x04) & 0x8000) != 0;
        var buttonChanged = down != _buttonWasDown;
        _buttonWasDown = down;
        var keyPressed = false;
        for (var key = 0x08; key < 0xFF; key++)
        {
            if (key <= 0x06 || key is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C || key is >= 0xA0 and <= 0xA5) continue;
            var isDown = (Native.GetAsyncKeyState(key) & 0x8000) != 0;
            if (isDown && !_keyWasDown[key]) keyPressed = true;
            _keyWasDown[key] = isDown;
        }
        if (time is null) return;

        var area = _area();
        if (area.Width <= 0 || area.Height <= 0) return;
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info)) return;
        var visible = (info.Flags & 1) != 0;
        var shape = info.Cursor == IBeam ? PointerShape.IBeam : info.Cursor == Hand ? PointerShape.Hand : info.Cursor == Cross ? PointerShape.Cross : PointerShape.Arrow;
        var x = (info.Position.X - area.Left) / (double)area.Width;
        var y = (info.Position.Y - area.Top) / (double)area.Height;
        lock (_gate)
        {
            _samples.Add(new PointerSample(time.Value, x, y, (int)shape, visible));
            if (buttonChanged) _clicks.Add(new PointerClick(time.Value, down));
            if (keyPressed) _keys.Add(time.Value);
        }
    }

    /// <summary>Stops reading and returns what was kept.</summary>
    public (IReadOnlyList<PointerSample> Samples, IReadOnlyList<PointerClick> Clicks, IReadOnlyList<double> KeyTimes) Finish()
    {
        _stop = true;
        _thread?.Join(500);
        lock (_gate) return (_samples.ToArray(), _clicks.ToArray(), _keys.ToArray());
    }

    public void Dispose() => _stop = true;
}
