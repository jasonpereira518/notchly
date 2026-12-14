// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: runs the fan controller inside the helper: the one-second watchdog, the temperatures it follows (through the same
// LibreHardwareMonitor source as the readings), the crash marker on disk, and giving the fans back before sleep and when the service stops.
// The firmware cannot be trusted to take the fans back by itself, so a watchdog that stops running ends the process: the service manager
// starts it again and the marker makes it restore first.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Notchly.Core.Fans;
using Notchly.Core.Helper;
using Notchly.Core.Monitor;

namespace Notchly.Helper;

internal sealed class FanMarker : IFanMarker
{
    private static string Path => HelperLog.FilePath("fan-recovery.json");

    public bool Exists => File.Exists(Path);

    public bool Create()
    {
        try
        {
            HelperLog.EnsureSecure();
            File.WriteAllText(Path, $"{{\"since\":\"{DateTimeOffset.Now:O}\"}}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HelperLog.Write("The fan recovery marker could not be written", e);
            return false;
        }
    }

    public bool Remove()
    {
        try
        {
            File.Delete(Path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HelperLog.Write("The fan recovery marker could not be removed", e);
            return false;
        }
    }
}

internal sealed class LibreFanTemperatures(LibreSensorSource sensors) : IFanTemperatures
{
    private IDisposable? _lease;
    private bool _graphics;

    public FanTemperatures Read(bool graphics)
    {
        if (_lease is null || _graphics != graphics)
        {
            var next = sensors.Acquire(graphics);
            _lease?.Dispose();
            _lease = next;
            _graphics = graphics;
        }
        if (sensors.Read(0, chipsOnly: true) is not { } push) return new FanTemperatures([], null, null);
        var clean = HelperProtocol.Sanitize(push);
        var named = clean.Temperatures.Select(t => new TemperatureSensor(t.Name, t.Kind, t.Value)).ToList();
        return new FanTemperatures(FanControlPolicy.FromSensors(clean.Temperatures), TemperatureSupport.Cpu(named),
            graphics ? TemperatureSupport.GpuTemperature(named) : null);
    }

    public void Release()
    {
        _lease?.Dispose();
        _lease = null;
    }
}

internal sealed class FanHost : IDisposable
{
    private readonly Timer _watchdog;
    private readonly IFanMarker _marker;
    private IntPtr _power;
    private readonly NotifyCallback _onPower;
    private int _ticking;
    private readonly Thread _lifeguard;
    private readonly ManualResetEventSlim _closing = new();
    private long _lastTick = Awake();

    /// <summary>How long the watchdog may be silent before the process is ended to be started afresh.</summary>
    private static readonly TimeSpan Stuck = TimeSpan.FromSeconds(30);

    /// <summary>Time the PC has been awake, so a night asleep never looks like a hang.</summary>
    private static long Awake() => QueryUnbiasedInterruptTime(out var time) ? (long)time : Environment.TickCount64 * TimeSpan.TicksPerMillisecond;

    [DllImport("kernel32.dll")]
    private static extern bool QueryUnbiasedInterruptTime(out ulong time);

    public FanController Controller { get; }

    public FanHost(IFanHardware hardware, IFanTemperatures temperatures, IFanMarker marker)
    {
        _marker = marker;
        var clock = Stopwatch.StartNew();
        Controller = new FanController(hardware, temperatures, marker, () => clock.Elapsed);
        // Fans a previous run left in manual control come back first.
        Controller.Recover();
        _watchdog = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        _lifeguard = new Thread(Guard) { IsBackground = true, Name = "Notchly fan lifeguard" };
        _lifeguard.Start();
        _onPower = OnPower;
        var subscription = new SubscribeParameters { Callback = _onPower, Context = IntPtr.Zero };
        var result = PowerRegisterSuspendResumeNotification(2 /* DEVICE_NOTIFY_CALLBACK */, ref subscription, out _power);
        if (result != 0) HelperLog.Write($"Sleep notifications are not available ({result})");
    }

    private void Tick()
    {
        // A slow read must not stack ticks up behind it.
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            _lastTick = Awake();
            if (!Controller.NeedsTicks) return;
            var before = Controller.IsCooling;
            Controller.Tick();
            if (before && !Controller.IsCooling) HelperLog.Write($"Fan control ended: {Controller.StopReason}");
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            HelperLog.Write("The fan watchdog failed; giving the fans back", e);
            Controller.Shutdown(FanControlStopReason.HardwareChanged);
        }
        finally
        {
            _lastTick = Awake();
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    /// <summary>On its own thread, and taking no lock the watchdog could be holding.</summary>
    private void Guard()
    {
        while (!_closing.Wait(TimeSpan.FromSeconds(5)))
        {
            // Only matters while fans may be held, which is exactly while the marker is on disk.
            if (Awake() - Volatile.Read(ref _lastTick) < Stuck.Ticks || !_marker.Exists) continue;
            HelperLog.Write("The fan watchdog stopped answering; ending the helper so it restarts and gives the fans back");
            Environment.FailFast("Notchly helper: the fan watchdog stopped answering.");
        }
    }

    private uint OnPower(IntPtr context, uint type, IntPtr setting)
    {
        const uint suspend = 4, resume = 0x12;
        if (type == suspend && !Controller.Shutdown()) HelperLog.Write("The fans could not be given back before sleep");
        if (type == resume) Controller.Recover();
        return 0;
    }

    public void Dispose()
    {
        _closing.Set();
        _watchdog.Dispose();
        if (_power != IntPtr.Zero) PowerUnregisterSuspendResumeNotification(_power);
        _power = IntPtr.Zero;
        if (!Controller.Shutdown()) HelperLog.Write("The fans could not be given back while stopping; restarting the PC does");
    }

    private delegate uint NotifyCallback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct SubscribeParameters
    {
        public NotifyCallback Callback;
        public IntPtr Context;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref SubscribeParameters recipient, out IntPtr registration);

    [DllImport("powrprof.dll")]
    private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registration);
}
