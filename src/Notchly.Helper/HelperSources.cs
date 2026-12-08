// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the helper's real source of readings (hardware sensors plus the network trace) and a fake one for harnesses.
using Notchly.Core.Helper;

namespace Notchly.Helper;

internal sealed class HardwareReadingsSource : IReadingsSource, IDisposable
{
    private readonly LibreSensorSource _sensors = new();
    private readonly ProcessNetworkTrace _network = new();
    private int _fanUsers;

    public LibreSensorSource Sensors => _sensors;

    /// <summary>The BIOS's fan speeds; LibreHardwareMonitor reports none on these laptops.</summary>
    public Notchly.Core.Fans.FanController? Fans { get; set; }

    public HelperChannel Available => HelperChannel.Temperatures | HelperChannel.Fans | HelperChannel.Power | HelperChannel.Graphics
                                      | (_network.Available ? HelperChannel.ProcessNetwork : HelperChannel.None);

    public IDisposable Subscribe(HelperChannel channels)
    {
        var leases = new List<IDisposable>();
        if ((channels & (HelperChannel.Temperatures | HelperChannel.Fans | HelperChannel.Power)) != 0) leases.Add(_sensors.Acquire(graphics: channels.HasFlag(HelperChannel.Graphics)));
        if (channels.HasFlag(HelperChannel.ProcessNetwork)) leases.Add(_network.Acquire());
        if (channels.HasFlag(HelperChannel.Fans))
        {
            Interlocked.Increment(ref _fanUsers);
            leases.Add(new Release(() => Interlocked.Decrement(ref _fanUsers)));
        }
        return new Leases(leases);
    }

    public ReadingsPush? ReadReadings(long sequence)
    {
        var push = _sensors.Read(sequence);
        if (push is null || Volatile.Read(ref _fanUsers) == 0 || Fans?.ReadFans() is not { } fans) return push;
        return push with { Fans = [.. fans.Select(f => new FanReading(f.Index, f.Index == 0 ? "Processor fan" : "Graphics fan", (int)f.ActualRpm))] };
    }

    public ProcessNetworkPush? ReadProcessNetwork(long sequence) => _network.Read(sequence);

    public void Dispose()
    {
        _sensors.Dispose();
        _network.Dispose();
    }

    private sealed class Release(Action action) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) action(); }
    }

    private sealed class Leases(List<IDisposable> leases) : IDisposable
    {
        public void Dispose() { foreach (var lease in leases) lease.Dispose(); }
    }
}

/// <summary>Plausible, slowly moving numbers, for checking the pipe and the app without touching the hardware (<c>--console</c> with NOTCHLY_HELPER_FAKE=1).</summary>
internal sealed class FakeReadingsSource : IReadingsSource
{
    public HelperChannel Available => HelperChannel.All;
    public IDisposable Subscribe(HelperChannel channels) => new Nothing();

    public ReadingsPush? ReadReadings(long sequence)
    {
        var wave = Math.Sin(sequence / 6.0);
        return new ReadingsPush(sequence, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
            [new SensorReading("CPU Package", "cpuPackage", 62 + 8 * wave), new SensorReading("P-Core #1", "cpuCore", 60 + 9 * wave), new SensorReading("P-Core #2", "cpuCore", 63 + 7 * wave),
             new SensorReading("GPU Core", "gpu", 51 + 4 * wave), new SensorReading("Samsung SSD", "drive", 41)],
            [new FanReading(0, "CPU Fan", (int)(3200 + 400 * wave)), new FanReading(1, "GPU Fan", (int)(3000 + 300 * wave))],
            new PowerDraw((int)(38_000 + 9_000 * wave), 30_000, (int)(14_000 + 3_000 * wave), null, null));
    }

    public ProcessNetworkPush? ReadProcessNetwork(long sequence) => new(sequence, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
        [new ProcessTraffic(4242, "chrome.exe", 1_200_000, 90_000), new ProcessTraffic(777, "OneDrive.exe", 50_000, 400_000)]);

    private sealed class Nothing : IDisposable { public void Dispose() { } }
}

/// <summary>Two pretend fans that follow what they are told, for checking the app against the console helper without touching real ones.</summary>
internal sealed class FakeFanHardware : Notchly.Core.Fans.IFanHardware
{
    private Notchly.Core.Fans.FanTarget? _target;
    public bool CanControl => true;
    public IReadOnlyList<Notchly.Core.Fans.FanControlFanReading>? Read()
    {
        double Rpm(double minimum, double maximum, double idle) => _target is null ? idle : _target.Maximum ? maximum : minimum + (maximum - minimum) * _target.Level / 100;
        Notchly.Core.Fans.FanControlFanReading Fan(int index, double idle) =>
            new(index, Rpm(2000, 5500, idle), 2000, 5500, _target is null ? 0 : Rpm(2000, 5500, idle), _target is not null);
        return [Fan(0, 2400), Fan(1, 2300)];
    }
    public bool Apply(Notchly.Core.Fans.FanTarget target) { _target = target; return true; }
    public bool Maintain() => true;
    public bool IsIntact() => _target is not null;
    public bool RestoreAutomatic() { _target = null; return true; }
}

internal sealed class FakeFanTemperatures : Notchly.Core.Fans.IFanTemperatures
{
    private int _reads;
    public Notchly.Core.Fans.FanTemperatures Read(bool graphics)
    {
        var celsius = 62 + 8 * Math.Sin(_reads++ / 6.0);
        return new Notchly.Core.Fans.FanTemperatures(Notchly.Core.Fans.FanControlPolicy.AggregatedTemperatures([celsius], graphics ? [celsius - 10] : []), celsius, graphics ? celsius - 10 : null);
    }
    public void Release() { }
}

internal sealed class MemoryFanMarker : Notchly.Core.Fans.IFanMarker
{
    public bool Exists { get; private set; }
    public bool Create() => Exists = true;
    public bool Remove() { Exists = false; return true; }
}
