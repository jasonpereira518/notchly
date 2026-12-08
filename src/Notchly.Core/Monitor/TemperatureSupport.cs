// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's TemperatureUnit and the sensor aggregation of Services/Metrics (SystemMetrics temperatures): the unit a temperature is
// shown in, which readings are believable, and how a list of sensors becomes the one number a card shows. The readings come from the
// elevated helper (M12); nothing here reads hardware.
namespace Notchly.Core.Monitor;

public enum TemperatureUnit { Celsius, Fahrenheit }

/// <summary>One temperature sensor as the helper reports it.</summary>
public sealed record TemperatureSensor(string Name, string Kind, double Celsius);

/// <summary>What a card shows: the hottest and the average, with the hottest sensor's name.</summary>
public sealed record TemperatureSummary(double Hottest, double Average, string HottestName, int Count);

public static class TemperatureSupport
{
    /// <summary>A sensor outside this range is a broken reading (a disconnected probe reads 0 or 255), never a temperature.</summary>
    public const double MinimumCelsius = 1, MaximumCelsius = 125;

    public static TemperatureUnit ParseUnit(string? stored) => string.Equals(stored, "fahrenheit", StringComparison.OrdinalIgnoreCase) ? TemperatureUnit.Fahrenheit : TemperatureUnit.Celsius;

    public static string StoredUnit(TemperatureUnit unit) => unit == TemperatureUnit.Fahrenheit ? "fahrenheit" : "celsius";

    public static bool IsBelievable(double celsius) => double.IsFinite(celsius) && celsius >= MinimumCelsius && celsius <= MaximumCelsius;

    public static double Convert(double celsius, TemperatureUnit unit) => unit == TemperatureUnit.Fahrenheit ? celsius * 9 / 5 + 32 : celsius;

    /// <summary>"67°C" or "153°F", rounded to a whole degree.</summary>
    public static string Format(double celsius, TemperatureUnit unit) =>
        $"{Math.Round(Convert(celsius, unit)):0}°{(unit == TemperatureUnit.Fahrenheit ? "F" : "C")}";

    /// <summary>The summary of the believable sensors; null when there are none.</summary>
    public static TemperatureSummary? Summarize(IEnumerable<TemperatureSensor> sensors)
    {
        var good = sensors.Where(s => IsBelievable(s.Celsius)).ToList();
        if (good.Count == 0) return null;
        var hottest = good.MaxBy(s => s.Celsius)!;
        return new TemperatureSummary(hottest.Celsius, good.Average(s => s.Celsius), hottest.Name, good.Count);
    }

    /// <summary>The kinds the helper tags sensors with.</summary>
    public const string CpuPackage = "cpuPackage", CpuCore = "cpuCore", Gpu = "gpu", Drive = "drive", Board = "board";

    /// <summary>The processor's number: the package sensor when it reports, else the hottest core.</summary>
    public static double? Cpu(IEnumerable<TemperatureSensor> sensors)
    {
        var list = sensors.Where(s => IsBelievable(s.Celsius)).ToList();
        var package = list.Where(s => s.Kind == CpuPackage).Select(s => (double?)s.Celsius).FirstOrDefault();
        if (package is not null) return package;
        var cores = list.Where(s => s.Kind == CpuCore).ToList();
        return cores.Count == 0 ? null : cores.Max(s => s.Celsius);
    }

    /// <summary>The graphics processor's number: its core sensor, as Task Manager and the vendor's tools show it (the hot spot and memory
    /// junction run several degrees hotter), else the hottest GPU sensor.</summary>
    public static double? GpuTemperature(IEnumerable<TemperatureSensor> sensors)
    {
        var list = sensors.Where(s => s.Kind == Gpu && IsBelievable(s.Celsius)).ToList();
        if (list.Count == 0) return null;
        var core = list.Where(s => s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)).ToList();
        return (core.Count > 0 ? core : list).Max(s => s.Celsius);
    }

    /// <summary>How a chip temperature reads at a glance: from 75 °C it is warm, from 90 °C hot.</summary>
    public static UsageLevel Level(double celsius) => celsius >= 90 ? UsageLevel.Critical : celsius >= 75 ? UsageLevel.Elevated : UsageLevel.Normal;

    /// <summary>A fan speed in compact form: "3200" as "3.2k", under a thousand as is, zero as "0".</summary>
    public static string FanText(int rpm) => rpm >= 1000 ? $"{rpm / 1000.0:0.#}k" : rpm.ToString();

    /// <summary>The temperature alert: sustained above the limit, like the CPU load one.</summary>
    public static bool OverLimit(double? cpuCelsius, int thresholdCelsius) => cpuCelsius is { } value && value >= thresholdCelsius;
}
