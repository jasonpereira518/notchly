// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: temperatures, fan speeds and power, read through the LibreHardwareMonitor library (MPL-2.0), which talks to the CPU's
// registers through the PawnIO driver. The hardware is opened when the first subscriber arrives and read only while someone is subscribed.
// Opening it takes several seconds, so it stays open (unread) for a minute after the last one leaves. Upstream reads the SMC (SMCKit).
using LibreHardwareMonitor.Hardware;
using Notchly.Core.Helper;
using Notchly.Core.Monitor;

namespace Notchly.Helper;

internal sealed class LibreSensorSource : IDisposable
{
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private Computer? _computer;
    private int _users;
    private int _graphicsUsers;
    private Timer? _close;

    /// <summary>One reference on the hardware; disposing it releases it (and closes the hardware with the last one).</summary>
    public IDisposable Acquire(bool graphics)
    {
        lock (_gate)
        {
            _users++;
            if (graphics) _graphicsUsers++;
            _close?.Dispose();
            _close = null;
        }
        return new Lease(this, graphics);
    }

    private void Release(bool graphics)
    {
        lock (_gate)
        {
            if (graphics && _graphicsUsers > 0) _graphicsUsers--;
            if (--_users > 0) return;
            _users = 0;
            HelperLog.Write("Hardware reading stopped");
            _close?.Dispose();
            _close = new Timer(_ => CloseIfUnused(), null, Linger, Timeout.InfiniteTimeSpan);
        }
    }

    private void CloseIfUnused()
    {
        lock (_gate)
        {
            if (_users > 0 || _computer is null) return;
            try { _computer.Close(); }
            catch (Exception e) { HelperLog.Write("Closing the hardware failed", e); }
            _computer = null;
            HelperLog.Write("Hardware closed");
        }
    }

    private sealed class Lease(LibreSensorSource owner, bool graphics) : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(graphics); }
    }

    private Computer? Open()
    {
        if (_computer is not null) return _computer;
        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true, IsGpuEnabled = _graphicsUsers > 0, IsMotherboardEnabled = true, IsControllerEnabled = true, IsStorageEnabled = true,
                IsMemoryEnabled = false, IsNetworkEnabled = false, IsBatteryEnabled = false, IsPsuEnabled = false,
            };
            computer.Open();
            _computer = computer;
            HelperLog.Write($"Hardware opened: {string.Join(", ", computer.Hardware.Select(h => h.HardwareType.ToString()))}");
        }
        catch (Exception e)
        {
            HelperLog.Write("Opening the hardware failed", e);
            _computer = null;
        }
        return _computer;
    }

    /// <summary>One read of everything (or only the processor and graphics, for the fan watchdog); null when the hardware cannot be opened.</summary>
    public ReadingsPush? Read(long sequence, bool chipsOnly = false)
    {
        lock (_gate)
        {
            var computer = Open();
            if (computer is null) return null;
            // Graphics hardware is added the first time someone asks for it, and skipped while nobody does.
            if (_graphicsUsers > 0 && !computer.IsGpuEnabled) computer.IsGpuEnabled = true;
            var temperatures = new List<SensorReading>();
            var fans = new List<FanReading>();
            int? package = null, cores = null, graphics = null;
            try
            {
                foreach (var hardware in computer.Hardware)
                {
                    if (_graphicsUsers == 0 && hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel) continue;
                    if (chipsOnly && hardware.HardwareType is not (HardwareType.Cpu or HardwareType.GpuNvidia or HardwareType.GpuAmd)) continue;
                    Visit(hardware, temperatures, fans, ref package, ref cores, ref graphics);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                HelperLog.Write("A reading failed", e);
                return null;
            }
            var power = package is null && cores is null && graphics is null ? null : new PowerDraw(package, cores, graphics, null, null);
            return new ReadingsPush(sequence, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, temperatures, fans, power);
        }
    }

    private static void Visit(IHardware hardware, List<SensorReading> temperatures, List<FanReading> fans, ref int? package, ref int? cores, ref int? graphics)
    {
        hardware.Update();
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.Value is not { } value || !float.IsFinite(value)) continue;
            switch (sensor.SensorType)
            {
                case SensorType.Temperature:
                    if (Kind(hardware.HardwareType, sensor.Name) is { } kind) temperatures.Add(new SensorReading(sensor.Name, kind, value));
                    break;
                case SensorType.Fan when value >= 0:
                    fans.Add(new FanReading(fans.Count, sensor.Name, (int)Math.Round(value)));
                    break;
                case SensorType.Power:
                    var milliwatts = (int)Math.Round(value * 1000);
                    if (hardware.HardwareType == HardwareType.Cpu)
                    {
                        if (sensor.Name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)) package = milliwatts;
                        else if (sensor.Name.Equals("CPU Cores", StringComparison.OrdinalIgnoreCase)) cores = milliwatts;
                    }
                    // Only a separate graphics processor: the built-in one's power is already inside the processor's package.
                    else if (hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd
                             && (sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || sensor.Name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase)))
                        graphics = milliwatts;
                    break;
            }
        }
        foreach (var sub in hardware.SubHardware) Visit(sub, temperatures, fans, ref package, ref cores, ref graphics);
    }

    /// <summary>The kind a temperature sensor is reported as; null for sensors that are not temperatures of a part (distance to the limit, averages).</summary>
    internal static string? Kind(HardwareType hardware, string name)
    {
        // Drives also report their warning and critical limits as "temperatures"; those are thresholds, not readings.
        if (name.Contains("Warning", StringComparison.OrdinalIgnoreCase) || name.Contains("Critical", StringComparison.OrdinalIgnoreCase)) return null;
        if (name.Contains("Distance", StringComparison.OrdinalIgnoreCase) || name.Contains("Average", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Max", StringComparison.OrdinalIgnoreCase) && hardware == HardwareType.Cpu) return null;
        return hardware switch
        {
            HardwareType.Cpu when name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) => TemperatureSupport.CpuPackage,
            HardwareType.Cpu => TemperatureSupport.CpuCore,
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => TemperatureSupport.Gpu,
            HardwareType.Storage => TemperatureSupport.Drive,
            _ => TemperatureSupport.Board,
        };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _close?.Dispose();
            _close = null;
            try { _computer?.Close(); } catch (Exception e) { HelperLog.Write("Closing the hardware failed", e); }
            _computer = null;
        }
    }
}
