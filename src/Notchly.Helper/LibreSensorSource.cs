// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: temperatures, fan speeds and power, read through the LibreHardwareMonitor library (MPL-2.0), which talks to the CPU's
// registers through the PawnIO driver. The hardware is opened when the first subscriber arrives and closed when the last one leaves, so
// nothing is polled while the app is not looking. Upstream reads the SMC (SMCKit); this is the Windows counterpart.
using LibreHardwareMonitor.Hardware;
using Notchly.Core.Helper;
using Notchly.Core.Monitor;

namespace Notchly.Helper;

internal sealed class LibreSensorSource : IDisposable
{
    private readonly object _gate = new();
    private Computer? _computer;
    private int _users;

    /// <summary>One reference on the hardware; disposing it releases it (and closes the hardware with the last one).</summary>
    public IDisposable Acquire()
    {
        lock (_gate) { _users++; }
        return new Lease(this);
    }

    private void Release()
    {
        lock (_gate)
        {
            if (--_users > 0) return;
            _users = 0;
            try { _computer?.Close(); }
            catch (Exception e) { HelperLog.Write("Closing the hardware failed", e); }
            _computer = null;
            HelperLog.Write("Hardware reading stopped");
        }
    }

    private sealed class Lease(LibreSensorSource owner) : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(); }
    }

    private Computer? Open()
    {
        if (_computer is not null) return _computer;
        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsControllerEnabled = true, IsStorageEnabled = true,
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

    /// <summary>One read of everything; null when the hardware cannot be opened.</summary>
    public ReadingsPush? Read(long sequence)
    {
        lock (_gate)
        {
            var computer = Open();
            if (computer is null) return null;
            var temperatures = new List<SensorReading>();
            var fans = new List<FanReading>();
            int? package = null, cores = null, graphics = null;
            try
            {
                foreach (var hardware in computer.Hardware) Visit(hardware, temperatures, fans, ref package, ref cores, ref graphics);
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
                    else if (hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel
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
            try { _computer?.Close(); } catch (Exception e) { HelperLog.Write("Closing the hardware failed", e); }
            _computer = null;
        }
    }
}
