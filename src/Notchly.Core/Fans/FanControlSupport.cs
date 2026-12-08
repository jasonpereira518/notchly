// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Services/FanControl/FanControlSupport.swift: what a fan setting is, which settings are safe, how a temperature curve
// becomes a cooling level, and when control must go back to the system. The SMC value codec and the Mac's fan-mode keys are not ported (the
// PC's BIOS interface has its own codec). "Max" is Windows-only: the BIOS's maximum-fan switch, held for a session and never saved.
using System.Text.Json;
using System.Text.Json.Serialization;
using Notchly.Core.Helper;

namespace Notchly.Core.Fans;

public enum FanControlMode { System, Manual, Curve, Max }

public enum FanControlTemperatureSource { AverageSoC, HottestSoC, AverageCPU, HottestCPU, HottestGPU }

public enum FanControlStopReason { TimeLimit, AppDisconnected, HeartbeatLost, HardwareChanged, ThermalPressure, TemperatureUnavailable, Recovery }

public enum FanControlErrorCode { NoFans, UnsupportedHardware, AlreadyControlled, AuthorizationRequired, HelperUnavailable, ControlFailed }

/// <summary>One fan: its speed now, the speeds it can be asked for, and what it was asked for (0 while the system drives it).</summary>
public sealed record FanControlFanReading(int Index, double ActualRpm, double MinimumRpm, double MaximumRpm, double TargetRpm, bool IsManuallyControlled);

public sealed record FanControlTemperatureReading(FanControlTemperatureSource Source, double Celsius);

public sealed record FanControlCurvePoint(int Temperature, int CoolingLevel);

public sealed record FanControlCurve(FanControlTemperatureSource Sensor, IReadOnlyList<FanControlCurvePoint> Points)
{
    public bool Equals(FanControlCurve? other) => other is not null && Sensor == other.Sensor && Points.SequenceEqual(other.Points);

    public override int GetHashCode() => HashCode.Combine(Sensor, Points.Count, Points.Count > 0 ? Points[0] : null);
}

public sealed record FanControlConfiguration(FanControlMode Mode, int ManualLevel, IReadOnlyList<FanControlCurve> Curves)
{
    public bool Equals(FanControlConfiguration? other) =>
        other is not null && Mode == other.Mode && ManualLevel == other.ManualLevel && Curves.SequenceEqual(other.Curves);

    public override int GetHashCode() => HashCode.Combine(Mode, ManualLevel, Curves.Count);

    public static FanControlCurve DefaultCurve { get; } =
        new(FanControlTemperatureSource.HottestSoC, [new FanControlCurvePoint(50, 0), new FanControlCurvePoint(70, 100)]);

    public static FanControlConfiguration Automatic { get; } = new(FanControlMode.System, FanControlPolicy.DefaultCoolingLevel, []);

    public static FanControlConfiguration Maximum { get; } = new(FanControlMode.Max, FanControlPolicy.MaximumCoolingLevel, []);

    public static FanControlConfiguration Manual(int level) => new(FanControlMode.Manual, level, []);

    public static FanControlConfiguration Curve(params FanControlCurve[] curves) => new(FanControlMode.Curve, FanControlPolicy.DefaultCoolingLevel, curves);

    public static string EncodeCurves(IReadOnlyList<FanControlCurve> curves) => JsonSerializer.Serialize(curves, FanControlJson.Options);

    public static IReadOnlyList<FanControlCurve>? DecodeCurves(string? value)
    {
        var curves = FanControlJson.Read<List<FanControlCurve>>(value);
        return curves is not null && FanControlPolicy.ValidCurves(curves) ? curves : null;
    }

    public static string DefaultCurvesStorage => EncodeCurves([DefaultCurve]);

    /// <summary>The control kept for a restart or wake. Only a valid manual speed or curve qualifies: System has nothing to bring back, and
    /// Max is a momentary choice.</summary>
    public static string? EncodeResume(FanControlConfiguration configuration) =>
        configuration.Mode is FanControlMode.Manual or FanControlMode.Curve && FanControlPolicy.ValidConfiguration(configuration)
            ? JsonSerializer.Serialize(configuration, FanControlJson.Options)
            : null;

    public static FanControlConfiguration? DecodeResume(string? value)
    {
        var configuration = FanControlJson.Read<FanControlConfiguration>(value);
        return configuration is { Mode: FanControlMode.Manual or FanControlMode.Curve } && FanControlPolicy.ValidConfiguration(configuration)
            ? configuration
            : null;
    }

    /// <summary>The stored word for the picked mode; Max is never stored.</summary>
    public static string StoredMode(FanControlMode mode) => mode switch { FanControlMode.Manual => "manual", FanControlMode.Curve => "curve", _ => "system" };

    public static FanControlMode ParseStoredMode(string? stored) => stored switch { "manual" => FanControlMode.Manual, "curve" => FanControlMode.Curve, _ => FanControlMode.System };
}

public sealed record FanControlSnapshot(
    IReadOnlyList<FanControlFanReading> Fans, bool IsCooling, FanControlStopReason? StopReason = null, int? CoolingLevel = null,
    FanControlConfiguration? Configuration = null, IReadOnlyList<FanControlTemperatureReading>? Temperatures = null)
{
    public static FanControlSnapshot Empty { get; } = new([], false);
}

public sealed record FanControlResponse(bool Succeeded, FanControlSnapshot Snapshot, FanControlErrorCode? Error = null)
{
    public static FanControlResponse Success(FanControlSnapshot snapshot) => new(true, snapshot);

    public static FanControlResponse Failure(FanControlErrorCode error, FanControlSnapshot? snapshot = null) => new(false, snapshot ?? FanControlSnapshot.Empty, error);
}

internal static class FanControlJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <summary>Null for anything that is not complete, well-formed JSON of this shape.</summary>
    public static T? Read<T>(string? value) where T : class
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 8_000) return null;
        try
        {
            var result = JsonSerializer.Deserialize<T>(value, Options);
            return result switch
            {
                List<FanControlCurve> curves when curves.Any(c => c?.Points is null || c.Points.Any(p => p is null)) => null,
                FanControlConfiguration c when c.Curves is null || c.Curves.Any(x => x?.Points is null || x.Points.Any(p => p is null)) => null,
                _ => result,
            };
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return null; }
    }
}

public static class FanControlPolicy
{
    public static readonly TimeSpan HeartbeatLimit = TimeSpan.FromSeconds(7);
    public const int VerificationFailureLimit = 3, TemperatureFailureLimit = 3, ThermalFailureLimit = 3;
    public const int MaximumFanCount = 8;
    public const double MaximumSaneRpm = 20_000;
    public const int MinimumCoolingLevel = 0, MaximumCoolingLevel = 100, CoolingLevelStep = 5, DefaultCoolingLevel = MaximumCoolingLevel;
    public const int MinimumCurveTemperature = 20, MaximumCurveTemperature = 110, MinimumCurvePointCount = 2, MaximumCurvePointCount = 8;
    public const int MaximumCurveCount = 5;
    public const double CurveHysteresis = 2.0;

    /// <summary>A chip sensor reading under this is not the chip's temperature (a core that reports 0 while parked, a dead sensor).</summary>
    public const double MinimumChipTemperature = 10;

    /// <summary>Windows has no thermal-pressure signal like macOS, so these stand in for it: past them the system takes the fans back.</summary>
    public const double ProcessorGuardCelsius = 95, GraphicsGuardCelsius = 87;

    public static bool Overheated(double? processorCelsius, double? graphicsCelsius) =>
        processorCelsius >= ProcessorGuardCelsius || graphicsCelsius >= GraphicsGuardCelsius;

    public static int? FanCount(double value)
    {
        if (!double.IsFinite(value)) return null;
        var rounded = Math.Round(value);
        if (Math.Abs(value - rounded) >= 0.001) return null;
        return rounded is >= 1 and <= MaximumFanCount ? (int)rounded : null;
    }

    public static bool ValidBounds(double minimum, double maximum) =>
        double.IsFinite(minimum) && double.IsFinite(maximum) && minimum >= 0 && maximum > minimum && maximum <= MaximumSaneRpm;

    public static bool ValidReading(double value) => double.IsFinite(value) && value >= 0 && value <= MaximumSaneRpm;

    public static bool ValidCoolingLevel(int level) => level is >= MinimumCoolingLevel and <= MaximumCoolingLevel && level % CoolingLevelStep == 0;

    public static double? CoolingTargetRpm(double minimum, double maximum, int level) =>
        ValidBounds(minimum, maximum) && ValidCoolingLevel(level) ? minimum + (maximum - minimum) * level / 100 : null;

    public static bool ValidConfiguration(FanControlConfiguration configuration) => configuration.Mode switch
    {
        FanControlMode.System or FanControlMode.Max => true,
        FanControlMode.Manual => ValidCoolingLevel(configuration.ManualLevel),
        FanControlMode.Curve => configuration.Curves is not null && ValidCurves(configuration.Curves),
        _ => false,
    };

    public static bool ValidCurves(IReadOnlyList<FanControlCurve> curves) =>
        curves.Count is >= 1 and <= MaximumCurveCount
        && curves.Select(c => c.Sensor).Distinct().Count() == curves.Count
        && curves.All(ValidCurve);

    public static bool ValidCurve(FanControlCurve curve)
    {
        if (!Enum.IsDefined(curve.Sensor) || curve.Points is null || curve.Points.Count is < MinimumCurvePointCount or > MaximumCurvePointCount) return false;
        for (var index = 0; index < curve.Points.Count; index++)
        {
            var point = curve.Points[index];
            if (point.Temperature is < MinimumCurveTemperature or > MaximumCurveTemperature || !ValidCoolingLevel(point.CoolingLevel)) return false;
            if (index == 0) continue;
            var previous = curve.Points[index - 1];
            if (point.Temperature <= previous.Temperature || point.CoolingLevel < previous.CoolingLevel) return false;
        }
        return true;
    }

    /// <summary>The point the editor's "add" button would insert: the middle of the widest gap, else past an end.</summary>
    public static FanControlCurvePoint? NextCurvePoint(IReadOnlyList<FanControlCurvePoint> points)
    {
        if (points.Count >= MaximumCurvePointCount || points.Count == 0) return null;
        (int Index, int Gap)? best = null;
        for (var index = 1; index < points.Count; index++)
        {
            var gap = points[index].Temperature - points[index - 1].Temperature;
            if (gap > 1 && gap > (best?.Gap ?? 0)) best = (index, gap);
        }
        if (best is { } found)
        {
            var lower = points[found.Index - 1];
            var upper = points[found.Index];
            var raw = (lower.CoolingLevel + upper.CoolingLevel) / 2.0;
            var level = (int)Math.Round(raw / CoolingLevelStep, MidpointRounding.AwayFromZero) * CoolingLevelStep;
            return new FanControlCurvePoint(lower.Temperature + found.Gap / 2, level);
        }
        var first = points[0];
        var last = points[^1];
        if (last.Temperature < MaximumCurveTemperature)
            return new FanControlCurvePoint(Math.Min(MaximumCurveTemperature, last.Temperature + 10), last.CoolingLevel);
        if (first.Temperature > MinimumCurveTemperature)
            return new FanControlCurvePoint(Math.Max(MinimumCurveTemperature, first.Temperature - 10), first.CoolingLevel);
        return null;
    }

    public static IReadOnlyList<FanControlCurvePoint>? AddingCurvePoint(IReadOnlyList<FanControlCurvePoint> points)
    {
        if (NextCurvePoint(points) is not { } point) return null;
        var updated = points.Append(point).OrderBy(p => p.Temperature).ToList();
        return ValidCurve(new FanControlCurve(FanControlTemperatureSource.HottestSoC, updated)) ? updated : null;
    }

    // MARK: Editing (upstream FanControlCurveEditor's rules)

    /// <summary>The temperatures a point may take: strictly between its neighbours'.</summary>
    public static (int Lowest, int Highest) TemperatureRange(IReadOnlyList<FanControlCurvePoint> points, int index)
    {
        var lowest = index == 0 ? MinimumCurveTemperature : points[index - 1].Temperature + 1;
        var highest = index == points.Count - 1 ? MaximumCurveTemperature : points[index + 1].Temperature - 1;
        return (lowest, Math.Max(lowest, highest));
    }

    /// <summary>The levels a point may take: not under the one before, not over the one after.</summary>
    public static (int Lowest, int Highest) LevelRange(IReadOnlyList<FanControlCurvePoint> points, int index)
    {
        var lowest = index == 0 ? MinimumCoolingLevel : points[index - 1].CoolingLevel;
        var highest = index == points.Count - 1 ? MaximumCoolingLevel : points[index + 1].CoolingLevel;
        return (lowest, Math.Max(lowest, highest));
    }

    /// <summary>One point moved as far toward the request as the curve's shape allows.</summary>
    public static IReadOnlyList<FanControlCurvePoint> MovingPoint(IReadOnlyList<FanControlCurvePoint> points, int index, double temperature, double level)
    {
        if (index < 0 || index >= points.Count || !double.IsFinite(temperature) || !double.IsFinite(level)) return points;
        var (coldest, hottest) = TemperatureRange(points, index);
        var (slowest, fastest) = LevelRange(points, index);
        var stepped = (int)Math.Round(level / CoolingLevelStep, MidpointRounding.AwayFromZero) * CoolingLevelStep;
        var moved = points.ToList();
        moved[index] = new FanControlCurvePoint(Math.Clamp((int)Math.Round(temperature), coldest, hottest), Math.Clamp(stepped, slowest, fastest));
        return moved;
    }

    /// <summary>The sensors a curve may switch to: its own, and detected ones no other curve uses.</summary>
    public static IReadOnlyList<FanControlTemperatureSource> SourceOptions(IReadOnlyList<FanControlCurve> curves, int index, IReadOnlyCollection<FanControlTemperatureSource> detected)
    {
        var all = Enum.GetValues<FanControlTemperatureSource>();
        var available = detected.Count == 0 ? all : detected;
        var used = curves.Where((_, i) => i != index).Select(c => c.Sensor).ToHashSet();
        return [.. all.Where(s => s == curves[index].Sensor || available.Contains(s) && !used.Contains(s))];
    }

    /// <summary>The sensor a new curve would follow; null when every available one already has a curve.</summary>
    public static FanControlTemperatureSource? NextSource(IReadOnlyList<FanControlCurve> curves, IReadOnlyCollection<FanControlTemperatureSource> detected)
    {
        var used = curves.Select(c => c.Sensor).ToHashSet();
        foreach (var source in Enum.GetValues<FanControlTemperatureSource>())
            if (!used.Contains(source) && (detected.Count == 0 || detected.Contains(source))) return source;
        return null;
    }

    /// <summary>The level the curves ask for; falling temperatures must drop two degrees past a step before the fans slow down.</summary>
    public static int? CurveCoolingLevel(IReadOnlyList<FanControlCurve> curves, IReadOnlyList<FanControlTemperatureReading> temperatures, int? previousLevel = null)
    {
        if (Evaluate(curves, temperatures) is not { } requested) return null;
        if (previousLevel is not { } previous || requested >= previous) return requested;
        var warmer = temperatures.Select(t => t with { Celsius = t.Celsius + CurveHysteresis }).ToList();
        if (Evaluate(curves, warmer) is not { } held) return null;
        return Math.Min(previous, Math.Max(requested, held));
    }

    /// <summary>The highest demand of the curves; null unless every curve's sensor has a believable reading.</summary>
    private static int? Evaluate(IReadOnlyList<FanControlCurve> curves, IReadOnlyList<FanControlTemperatureReading> temperatures)
    {
        if (!ValidCurves(curves)) return null;
        var values = new Dictionary<FanControlTemperatureSource, double>();
        foreach (var reading in temperatures) values[reading.Source] = reading.Celsius;
        var level = MinimumCoolingLevel;
        foreach (var curve in curves)
        {
            if (!values.TryGetValue(curve.Sensor, out var temperature) || !ValidTemperature(temperature)) return null;
            level = Math.Max(level, InterpolatedCoolingLevel(curve.Points, temperature));
        }
        return level;
    }

    /// <summary>Linear between the points, rounded up to the next step so the fans never run under what the curve says.</summary>
    public static int InterpolatedCoolingLevel(IReadOnlyList<FanControlCurvePoint> points, double temperature)
    {
        if (points.Count == 0) return MinimumCoolingLevel;
        if (temperature <= points[0].Temperature) return points[0].CoolingLevel;
        if (temperature >= points[^1].Temperature) return points[^1].CoolingLevel;
        for (var index = 1; index < points.Count; index++)
        {
            var upper = points[index];
            if (temperature > upper.Temperature) continue;
            var lower = points[index - 1];
            var progress = (temperature - lower.Temperature) / (upper.Temperature - lower.Temperature);
            var raw = lower.CoolingLevel + (upper.CoolingLevel - lower.CoolingLevel) * progress;
            var stepped = (int)Math.Ceiling(raw / CoolingLevelStep - 1e-9) * CoolingLevelStep;
            return Math.Clamp(stepped, MinimumCoolingLevel, MaximumCoolingLevel);
        }
        return points[^1].CoolingLevel;
    }

    public static bool ValidTemperature(double value) => double.IsFinite(value) && value >= 1 && value < 125;

    /// <summary>The numbers the curves can follow, from the chips' own sensors: the processor's cores and the graphics core.</summary>
    public static IReadOnlyList<FanControlTemperatureReading> AggregatedTemperatures(IEnumerable<double> processor, IEnumerable<double> graphics)
    {
        var cpu = processor.Where(v => ValidTemperature(v) && v >= MinimumChipTemperature).ToList();
        var gpu = graphics.Where(v => ValidTemperature(v) && v >= MinimumChipTemperature).ToList();
        var chips = cpu.Concat(gpu).ToList();
        var readings = new List<FanControlTemperatureReading>();
        if (chips.Count > 0)
        {
            readings.Add(new(FanControlTemperatureSource.AverageSoC, chips.Average()));
            readings.Add(new(FanControlTemperatureSource.HottestSoC, chips.Max()));
        }
        if (cpu.Count > 0)
        {
            readings.Add(new(FanControlTemperatureSource.AverageCPU, cpu.Average()));
            readings.Add(new(FanControlTemperatureSource.HottestCPU, cpu.Max()));
        }
        if (gpu.Count > 0) readings.Add(new(FanControlTemperatureSource.HottestGPU, gpu.Max()));
        return readings;
    }

    /// <summary>The curve sources from the helper's sensor readings: the cores (the package where there are none) and the GPU's core sensor.</summary>
    public static IReadOnlyList<FanControlTemperatureReading> FromSensors(IReadOnlyList<SensorReading> sensors)
    {
        var cores = sensors.Where(s => s.Kind == Monitor.TemperatureSupport.CpuCore).Select(s => s.Value).ToList();
        if (cores.Count == 0) cores = sensors.Where(s => s.Kind == Monitor.TemperatureSupport.CpuPackage).Select(s => s.Value).ToList();
        var gpu = sensors.Where(s => s.Kind == Monitor.TemperatureSupport.Gpu).ToList();
        var core = gpu.Where(s => s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)).ToList();
        return AggregatedTemperatures(cores, (core.Count > 0 ? core : gpu).Select(s => s.Value));
    }

    /// <summary>Whether a setting needs the graphics processor read (a laptop's separate GPU stays awake while it is).</summary>
    public static bool NeedsGraphics(FanControlConfiguration configuration) =>
        configuration.Mode == FanControlMode.Curve && configuration.Curves.Any(c =>
            c.Sensor is FanControlTemperatureSource.AverageSoC or FanControlTemperatureSource.HottestSoC or FanControlTemperatureSource.HottestGPU);

    public static IReadOnlyList<double>? TelemetryReadings(int expectedCount, IReadOnlyList<double?> readings)
    {
        if (expectedCount is < 1 or > MaximumFanCount || readings.Count != expectedCount) return null;
        var values = readings.Where(v => v is not null).Select(v => v!.Value).ToList();
        return values.Count == expectedCount && values.All(ValidReading) ? values : null;
    }

    /// <summary>Why control must end now, in upstream's order of importance; null while it may continue.</summary>
    public static FanControlStopReason? RestoreReason(TimeSpan heartbeatAge, int verificationFailures, int temperatureFailures = 0, bool thermalPressure = false)
    {
        if (heartbeatAge > HeartbeatLimit) return FanControlStopReason.HeartbeatLost;
        if (verificationFailures >= VerificationFailureLimit) return FanControlStopReason.HardwareChanged;
        if (temperatureFailures >= TemperatureFailureLimit) return FanControlStopReason.TemperatureUnavailable;
        return thermalPressure ? FanControlStopReason.ThermalPressure : null;
    }
}

public static class FanControlResumePolicy
{
    /// <summary>Right after a wake the firmware can refuse for a moment; a refused resume is tried again on this schedule, about two minutes in all.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays = [.. new[] { 2, 3, 5, 8, 13, 20, 30, 30 }.Select(s => TimeSpan.FromSeconds(s))];

    public static TimeSpan? RetryDelay(int afterFailures) => afterFailures >= 0 && afterFailures < RetryDelays.Count ? RetryDelays[afterFailures] : null;
}
