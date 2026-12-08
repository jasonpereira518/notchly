// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's fan control policy checks (Tests/FeatureCatalogTests.swift, with its numbers), plus the Windows additions: Max, the
// temperature guard, the curve sources built from the helper's sensors, and the settings keys.
using Notchly.Core.Fans;
using Notchly.Core.Helper;
using Notchly.Core.Settings;
using Xunit;
using Source = Notchly.Core.Fans.FanControlTemperatureSource;

namespace Notchly.Core.Tests;

public class FanControlPolicyTests
{
    private static readonly FanControlCurve Default = FanControlConfiguration.DefaultCurve;
    private static FanControlCurvePoint P(int temperature, int level) => new(temperature, level);
    private static FanControlTemperatureReading T(Source source, double celsius) => new(source, celsius);
    private static readonly FanControlCurve CpuCurve = new(Source.AverageCPU, [P(40, 0), P(80, 80)]);
    private static readonly FanControlCurve Descending = new(Source.AverageCPU, [P(50, 80), P(70, 40)]);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 8)]
    [InlineData(0, null)]
    [InlineData(9, null)]
    [InlineData(1.5, null)]
    [InlineData(double.NaN, null)]
    public void OnlyASmallWholeNumberOfFansIsAccepted(double value, int? expected) => Assert.Equal(expected, FanControlPolicy.FanCount(value));

    [Theory]
    [InlineData(1200, 5800, true)]
    [InlineData(-1, 5800, false)]
    [InlineData(5800, 5800, false)]
    [InlineData(1200, 25000, false)]
    [InlineData(double.NaN, 5800, false)]
    [InlineData(1200, double.PositiveInfinity, false)]
    public void FanBoundsMustBeOrderedAndSane(double minimum, double maximum, bool valid) => Assert.Equal(valid, FanControlPolicy.ValidBounds(minimum, maximum));

    [Theory]
    [InlineData(0, true)]
    [InlineData(8000, true)]
    [InlineData(-1, false)]
    [InlineData(double.PositiveInfinity, false)]
    public void ReadingsStayInRange(double value, bool valid) => Assert.Equal(valid, FanControlPolicy.ValidReading(value));

    [Theory]
    [InlineData(0, true)]
    [InlineData(55, true)]
    [InlineData(100, true)]
    [InlineData(-5, false)]
    [InlineData(26, false)]
    [InlineData(105, false)]
    public void CoolingLevelsAreStepsOfFive(int level, bool valid) => Assert.Equal(valid, FanControlPolicy.ValidCoolingLevel(level));

    [Fact]
    public void TargetsMapTheScaleIntoTheFansOwnBounds()
    {
        Assert.Equal(1200, FanControlPolicy.CoolingTargetRpm(1200, 5800, 0));
        Assert.Equal(2350, FanControlPolicy.CoolingTargetRpm(1200, 5800, 25));
        Assert.Equal(5800, FanControlPolicy.CoolingTargetRpm(1200, 5800, 100));
        Assert.Null(FanControlPolicy.CoolingTargetRpm(5800, 5800, 100));
        Assert.Null(FanControlPolicy.CoolingTargetRpm(1200, 5800, 37));
        Assert.Equal(100, FanControlPolicy.DefaultCoolingLevel);
    }

    [Theory]
    [InlineData(40, 0)]
    [InlineData(60, 50)]
    [InlineData(61, 55)]
    [InlineData(80, 100)]
    public void TheDefaultCurveStartsAt50ReachesMaximumAt70AndRoundsUp(double temperature, int level) =>
        Assert.Equal(level, FanControlPolicy.InterpolatedCoolingLevel(Default.Points, temperature));

    [Fact]
    public void ConfigurationsAreValidated()
    {
        Assert.True(FanControlPolicy.ValidConfiguration(FanControlConfiguration.Manual(0)));
        Assert.True(FanControlPolicy.ValidConfiguration(FanControlConfiguration.Manual(100)));
        Assert.True(FanControlPolicy.ValidConfiguration(FanControlConfiguration.Curve(Default)));
        Assert.True(FanControlPolicy.ValidConfiguration(FanControlConfiguration.Automatic));
        Assert.True(FanControlPolicy.ValidConfiguration(FanControlConfiguration.Maximum));
        Assert.False(FanControlPolicy.ValidConfiguration(FanControlConfiguration.Manual(37)));
        Assert.False(FanControlPolicy.ValidConfiguration(FanControlConfiguration.Curve()));
        Assert.False(FanControlPolicy.ValidConfiguration(new FanControlConfiguration((FanControlMode)9, 50, [])));
    }

    [Fact]
    public void FallingTemperaturesNeedTwoDegreesBeforeTheFansSlow()
    {
        Assert.Equal(50, FanControlPolicy.CurveCoolingLevel([Default], [T(Source.HottestSoC, 59)], previousLevel: 50));
        Assert.Equal(45, FanControlPolicy.CurveCoolingLevel([Default], [T(Source.HottestSoC, 57)], previousLevel: 50));
        Assert.Equal(75, FanControlPolicy.CurveCoolingLevel([Default], [T(Source.HottestSoC, 65)], previousLevel: 50));
    }

    [Fact]
    public void SeveralCurvesUseTheHighestDemandAndNeedEverySensor()
    {
        var temperatures = new[] { T(Source.HottestSoC, 54), T(Source.AverageCPU, 70) };
        Assert.Equal(60, FanControlPolicy.CurveCoolingLevel([Default, CpuCurve], temperatures));
        Assert.Null(FanControlPolicy.CurveCoolingLevel([Default, CpuCurve], [temperatures[0]]));
        Assert.Null(FanControlPolicy.CurveCoolingLevel([Default], [T(Source.HottestSoC, 200)]));
    }

    [Fact]
    public void StoredCurvesRejectDuplicatesUnsafeSlopesAndDamage()
    {
        Assert.False(FanControlPolicy.ValidCurves([Default, new FanControlCurve(Source.HottestSoC, CpuCurve.Points)]));
        Assert.False(FanControlPolicy.ValidCurves([Descending]));
        Assert.Equal([Default], FanControlConfiguration.DecodeCurves(FanControlConfiguration.EncodeCurves([Default])));
        Assert.Null(FanControlConfiguration.DecodeCurves("not json"));
        Assert.Null(FanControlConfiguration.DecodeCurves("[]"));
        Assert.Null(FanControlConfiguration.DecodeCurves("""[{"sensor":"hottestSoC","points":null}]"""));
        Assert.Null(FanControlConfiguration.DecodeCurves("""[{"sensor":"roomTemperature","points":[{"temperature":50,"coolingLevel":0},{"temperature":70,"coolingLevel":100}]}]"""));
        Assert.Contains("\"hottestSoC\"", FanControlConfiguration.DefaultCurvesStorage);
        Assert.Contains("\"coolingLevel\":100", FanControlConfiguration.DefaultCurvesStorage);
    }

    [Fact]
    public void UpstreamsStoredWordsAreRead()
    {
        var curves = FanControlConfiguration.DecodeCurves("""[{"points":[{"coolingLevel":0,"temperature":40},{"coolingLevel":80,"temperature":80}],"sensor":"averageCPU"}]""");
        Assert.Equal([CpuCurve], curves);
        var manual = FanControlConfiguration.DecodeResume("""{"curves":[],"manualLevel":60,"mode":"manual"}""");
        Assert.Equal(FanControlConfiguration.Manual(60), manual);
    }

    [Fact]
    public void AResumedSettingComesBackExactly()
    {
        foreach (var configuration in new[] { FanControlConfiguration.Manual(100), FanControlConfiguration.Curve(Default, CpuCurve) })
            Assert.Equal(configuration, FanControlConfiguration.DecodeResume(FanControlConfiguration.EncodeResume(configuration)));
    }

    [Fact]
    public void OnlyAValidManualSpeedOrCurveIsEverKept()
    {
        Assert.Null(FanControlConfiguration.EncodeResume(FanControlConfiguration.Automatic));
        Assert.Null(FanControlConfiguration.EncodeResume(FanControlConfiguration.Maximum));
        Assert.Null(FanControlConfiguration.EncodeResume(FanControlConfiguration.Manual(37)));
        Assert.Null(FanControlConfiguration.EncodeResume(FanControlConfiguration.Curve(Descending)));
        Assert.Null(FanControlConfiguration.DecodeResume("""{"curves":[],"manualLevel":100,"mode":"system"}"""));
        Assert.Null(FanControlConfiguration.DecodeResume("""{"curves":[],"manualLevel":100,"mode":"max"}"""));
        Assert.Null(FanControlConfiguration.DecodeResume("""{"curves":[],"manualLevel":37,"mode":"manual"}"""));
        Assert.Null(FanControlConfiguration.DecodeResume("""{"mode":"manual","manualLevel":50}"""));
        Assert.Null(FanControlConfiguration.DecodeResume(""));
        Assert.Null(FanControlConfiguration.DecodeResume("not json"));
        Assert.Equal("system", FanControlConfiguration.StoredMode(FanControlMode.Max));
        Assert.Equal(FanControlMode.Curve, FanControlConfiguration.ParseStoredMode("curve"));
        Assert.Equal(FanControlMode.System, FanControlConfiguration.ParseStoredMode("max"));
    }

    [Fact]
    public void AddingAPointFillsTheWidestGap()
    {
        Assert.Equal(P(60, 50), FanControlPolicy.NextCurvePoint(Default.Points));
        Assert.Equal([P(50, 0), P(60, 50), P(70, 100)], FanControlPolicy.AddingCurvePoint(Default.Points));
    }

    [Fact]
    public void PointsFillUpToTheLimitAndStayValid()
    {
        var points = Default.Points;
        while (FanControlPolicy.AddingCurvePoint(points) is { } next) points = next;
        Assert.Equal(FanControlPolicy.MaximumCurvePointCount, points.Count);
        Assert.True(FanControlPolicy.ValidCurve(new FanControlCurve(Source.HottestSoC, points)));
        Assert.Null(FanControlPolicy.NextCurvePoint(points));
        Assert.Null(FanControlPolicy.AddingCurvePoint(points));
    }

    [Fact]
    public void ATightCurveExtendsPastAnEnd()
    {
        Assert.Equal(P(61, 100), FanControlPolicy.NextCurvePoint([P(50, 0), P(51, 100)]));
        Assert.Equal(P(99, 0), FanControlPolicy.NextCurvePoint([P(109, 0), P(110, 100)]));
    }

    [Fact]
    public void EditedPointsStayBetweenTheirNeighbours()
    {
        FanControlCurvePoint[] points = [P(40, 20), P(60, 50), P(80, 90)];
        Assert.Equal((41, 79), FanControlPolicy.TemperatureRange(points, 1));
        Assert.Equal((20, 59), FanControlPolicy.TemperatureRange(points, 0));
        Assert.Equal((61, 110), FanControlPolicy.TemperatureRange(points, 2));
        Assert.Equal((20, 90), FanControlPolicy.LevelRange(points, 1));
        Assert.Equal(P(79, 90), FanControlPolicy.MovingPoint(points, 1, 200, 500)[1]);
        Assert.Equal(P(41, 20), FanControlPolicy.MovingPoint(points, 1, -5, -50)[1]);
        Assert.Equal(P(55, 65), FanControlPolicy.MovingPoint(points, 1, 55.2, 63)[1]);
        Assert.Same(points, FanControlPolicy.MovingPoint(points, 5, 50, 50));
        Assert.Same(points, FanControlPolicy.MovingPoint(points, 1, double.NaN, 50));
        Assert.True(FanControlPolicy.ValidCurve(new FanControlCurve(Source.HottestSoC, FanControlPolicy.MovingPoint(points, 2, 0, 0))));
    }

    [Fact]
    public void EachSensorHasOneCurve()
    {
        FanControlCurve[] curves = [Default, CpuCurve];
        Source[] detected = [Source.HottestSoC, Source.AverageCPU, Source.HottestGPU];
        Assert.Equal([Source.HottestSoC, Source.HottestGPU], FanControlPolicy.SourceOptions(curves, 0, detected));
        Assert.Equal(Source.HottestGPU, FanControlPolicy.NextSource(curves, detected));
        Assert.Equal(Source.AverageSoC, FanControlPolicy.NextSource(curves, []));
        Assert.Null(FanControlPolicy.NextSource(curves, [Source.HottestSoC, Source.AverageCPU]));
    }

    [Fact]
    public void SourcesCombineCoresAndTheGraphicsCore()
    {
        var readings = FanControlPolicy.AggregatedTemperatures([60, 70, 0, 200], [50]).ToDictionary(r => r.Source, r => r.Celsius);
        Assert.Equal(60, readings[Source.AverageSoC]);
        Assert.Equal(70, readings[Source.HottestSoC]);
        Assert.Equal(65, readings[Source.AverageCPU]);
        Assert.Equal(70, readings[Source.HottestCPU]);
        Assert.Equal(50, readings[Source.HottestGPU]);
        Assert.Empty(FanControlPolicy.AggregatedTemperatures([], [5]));
        Assert.DoesNotContain(FanControlPolicy.AggregatedTemperatures([60], []), r => r.Source == Source.HottestGPU);
    }

    [Fact]
    public void TheHelpersSensorsFeedTheSources()
    {
        // The readings of this laptop: the memory junction runs hotter than the core and must not drive the fans.
        var sensors = new[]
        {
            new SensorReading("CPU Package", "cpuPackage", 80), new SensorReading("P-Core #1", "cpuCore", 60), new SensorReading("E-Core #1", "cpuCore", 64),
            new SensorReading("GPU Core", "gpu", 52), new SensorReading("GPU Memory Junction", "gpu", 90), new SensorReading("SSD", "drive", 45),
        };
        var readings = FanControlPolicy.FromSensors(sensors).ToDictionary(r => r.Source, r => r.Celsius);
        Assert.Equal(64, readings[Source.HottestCPU]);
        Assert.Equal(52, readings[Source.HottestGPU]);
        Assert.Equal(64, readings[Source.HottestSoC]);
        var packageOnly = FanControlPolicy.FromSensors([new SensorReading("CPU Package", "cpuPackage", 80)]);
        Assert.Contains(new FanControlTemperatureReading(Source.HottestCPU, 80), packageOnly);
    }

    [Fact]
    public void OnlyCurvesThatFollowGraphicsNeedItRead()
    {
        Assert.True(FanControlPolicy.NeedsGraphics(FanControlConfiguration.Curve(Default)));
        Assert.True(FanControlPolicy.NeedsGraphics(FanControlConfiguration.Curve(new FanControlCurve(Source.HottestGPU, Default.Points))));
        Assert.False(FanControlPolicy.NeedsGraphics(FanControlConfiguration.Curve(CpuCurve)));
        Assert.False(FanControlPolicy.NeedsGraphics(FanControlConfiguration.Manual(50)));
        Assert.False(FanControlPolicy.NeedsGraphics(FanControlConfiguration.Maximum));
    }

    [Fact]
    public void TelemetryNeedsEveryFan()
    {
        Assert.Equal([2000, 2100], FanControlPolicy.TelemetryReadings(2, [2000, 2100]));
        Assert.Null(FanControlPolicy.TelemetryReadings(2, [2000, null]));
        Assert.Null(FanControlPolicy.TelemetryReadings(2, [2000]));
        Assert.Null(FanControlPolicy.TelemetryReadings(0, []));
        Assert.Null(FanControlPolicy.TelemetryReadings(1, [90_000]));
    }

    [Fact]
    public void RestoreReasonsComeInOrder()
    {
        var late = TimeSpan.FromSeconds(7.1);
        var fresh = TimeSpan.FromSeconds(7);
        Assert.Equal(FanControlStopReason.HeartbeatLost, FanControlPolicy.RestoreReason(late, 3, 3, true));
        Assert.Equal(FanControlStopReason.HardwareChanged, FanControlPolicy.RestoreReason(fresh, 3, 3, true));
        Assert.Equal(FanControlStopReason.TemperatureUnavailable, FanControlPolicy.RestoreReason(fresh, 2, 3, true));
        Assert.Equal(FanControlStopReason.ThermalPressure, FanControlPolicy.RestoreReason(fresh, 2, 2, true));
        Assert.Null(FanControlPolicy.RestoreReason(fresh, 2, 2, false));
    }

    [Theory]
    [InlineData(94.9, 86.9, false)]
    [InlineData(95.0, 50.0, true)]
    [InlineData(50.0, 87.0, true)]
    [InlineData(null, null, false)]
    [InlineData(null, 90.0, true)]
    public void TheTemperatureGuardStandsInForThermalPressure(double? processor, double? graphics, bool hot) =>
        Assert.Equal(hot, FanControlPolicy.Overheated(processor, graphics));

    [Fact]
    public void ResumeRetriesFollowUpstreamsSchedule()
    {
        Assert.Equal(new double[] { 2, 3, 5, 8, 13, 20, 30, 30 }, FanControlResumePolicy.RetryDelays.Select(d => d.TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(2), FanControlResumePolicy.RetryDelay(0));
        Assert.Null(FanControlResumePolicy.RetryDelay(8));
        Assert.Null(FanControlResumePolicy.RetryDelay(-1));
    }

    [Fact]
    public void KeysKeepUpstreamsNamesAndSessionStateStaysOnThisPc()
    {
        Assert.Equal("panelShowFanControl", DefaultsKey.PanelShowFanControl);
        Assert.Equal("fanControlResumeConfiguration", DefaultsKey.FanControlResumeConfiguration);
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        Assert.Equal("system", store.GetString(DefaultsKey.FanControlMode));
        Assert.Equal(100, store.GetInt(DefaultsKey.FanControlCoolingLevel));
        Assert.False(store.GetBool(DefaultsKey.FanControlResume));
        Assert.True(store.GetBool(DefaultsKey.PanelShowFanControl));
        Assert.Equal([Default], FanControlConfiguration.DecodeCurves(store.GetString(DefaultsKey.FanControlCurves)));
        store.Set(DefaultsKey.FanControlRecoveryNeeded, true);
        store.Set(DefaultsKey.FanControlResumeConfiguration, FanControlConfiguration.EncodeResume(FanControlConfiguration.Manual(60))!);
        store.Set(DefaultsKey.FanControlMode, "manual");
        var json = SettingsBackup.Export(store);
        Assert.DoesNotContain(DefaultsKey.FanControlRecoveryNeeded, json);
        Assert.DoesNotContain(DefaultsKey.FanControlResumeConfiguration, json);
        Assert.Contains(DefaultsKey.FanControlMode, json);
    }
}
