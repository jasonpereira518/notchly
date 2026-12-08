// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the helper's real source of readings (hardware sensors plus the network trace) and a fake one for harnesses.
using Notchly.Core.Helper;

namespace Notchly.Helper;

internal sealed class HardwareReadingsSource : IReadingsSource, IDisposable
{
    private readonly LibreSensorSource _sensors = new();
    private readonly ProcessNetworkTrace _network = new();

    public HelperChannel Available => HelperChannel.Temperatures | HelperChannel.Fans | HelperChannel.Power | HelperChannel.Graphics
                                      | (_network.Available ? HelperChannel.ProcessNetwork : HelperChannel.None);

    public bool HasFanControl => false;

    public IDisposable Subscribe(HelperChannel channels)
    {
        var leases = new List<IDisposable>();
        if ((channels & (HelperChannel.Temperatures | HelperChannel.Fans | HelperChannel.Power)) != 0) leases.Add(_sensors.Acquire(graphics: channels.HasFlag(HelperChannel.Graphics)));
        if (channels.HasFlag(HelperChannel.ProcessNetwork)) leases.Add(_network.Acquire());
        return new Leases(leases);
    }

    public ReadingsPush? ReadReadings(long sequence) => _sensors.Read(sequence);

    public ProcessNetworkPush? ReadProcessNetwork(long sequence) => _network.Read(sequence);

    public void Dispose()
    {
        _sensors.Dispose();
        _network.Dispose();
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
    public bool HasFanControl => false;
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
