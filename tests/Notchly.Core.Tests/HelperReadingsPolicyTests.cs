// SPDX-License-Identifier: GPL-3.0-or-later
// What the elevated helper adds to the monitor's plan: which kinds are sampled and how fast, how temperatures are shown and summed, the new keys.
using Notchly.Core.Features;
using Notchly.Core.Monitor;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class HelperReadingsPolicyTests
{
    private static readonly IReadOnlySet<AppFeature> All = new HashSet<AppFeature>
    {
        AppFeature.MonitorCPU, AppFeature.MonitorGPU, AppFeature.MonitorMemory, AppFeature.MonitorNetwork, AppFeature.MonitorDisk, AppFeature.MonitorPower,
    };

    private static SamplingPlan Plan(MonitorDemand d) => SamplingPlan.Compute(d);

    [Fact]
    public void NothingIsAskedOfAMissingHelper()
    {
        var plan = Plan(new MonitorDemand(All, PanelOpen: true, IslandPageOpen: true, TrayMetrics: new HashSet<string> { "cpuTemperature", "power", "fanSpeed" },
            Alerts: new HashSet<MonitorAlertKind> { MonitorAlertKind.CpuTemperature }, HelperAvailable: false));
        Assert.DoesNotContain(MonitorSamplingKind.Temperature, plan.Kinds);
        Assert.DoesNotContain(MonitorSamplingKind.TemperatureTray, plan.Kinds);
        Assert.DoesNotContain(MonitorSamplingKind.PowerDraw, plan.Kinds);
        Assert.DoesNotContain(MonitorSamplingKind.FanSpeed, plan.Kinds);
        Assert.DoesNotContain(MonitorSamplingKind.NetworkProcess, plan.Kinds);
    }

    [Fact]
    public void AnOpenPanelAsksForTemperaturesFansPowerAndAppTraffic()
    {
        var plan = Plan(new MonitorDemand(All, PanelOpen: true, HelperAvailable: true));
        Assert.Contains(MonitorSamplingKind.Temperature, plan.Kinds);
        Assert.Contains(MonitorSamplingKind.FanSpeed, plan.Kinds);
        Assert.Contains(MonitorSamplingKind.PowerDraw, plan.Kinds);
        Assert.Contains(MonitorSamplingKind.NetworkProcess, plan.Kinds);
    }

    [Fact]
    public void HidingARowStopsItsReading()
    {
        var plan = Plan(new MonitorDemand(All, PanelOpen: true, HelperAvailable: true, PanelTemperatures: false, PanelFans: false, PanelNetworkApps: false, PanelPowerDraw: false));
        Assert.DoesNotContain(MonitorSamplingKind.Temperature, plan.Kinds);
        Assert.DoesNotContain(MonitorSamplingKind.FanSpeed, plan.Kinds);
        Assert.DoesNotContain(MonitorSamplingKind.NetworkProcess, plan.Kinds);
        Assert.DoesNotContain(MonitorSamplingKind.PowerDraw, plan.Kinds);
    }

    [Fact]
    public void AClosedPanelWithOnlyATrayReadoutKeepsOnlyThatReading()
    {
        var plan = Plan(new MonitorDemand(All, TrayMetrics: new HashSet<string> { "gpuTemperature" }, HelperAvailable: true));
        Assert.Equal([MonitorSamplingKind.TemperatureTray], plan.Kinds.ToArray());
        Assert.False(plan.Foreground);
    }

    [Fact]
    public void TheTemperatureAlertAloneKeepsTheSlowTemperatureReading()
    {
        var plan = Plan(new MonitorDemand(All, Alerts: new HashSet<MonitorAlertKind> { MonitorAlertKind.CpuTemperature }, HelperAvailable: true));
        Assert.Equal([MonitorSamplingKind.Temperature], plan.Kinds.ToArray());
    }

    [Theory]
    [InlineData(MonitorSamplingKind.TemperatureTray, 1)]
    [InlineData(MonitorSamplingKind.Temperature, 15)]
    [InlineData(MonitorSamplingKind.FanSpeed, 5)]
    [InlineData(MonitorSamplingKind.FanSpeedTray, 1)]
    [InlineData(MonitorSamplingKind.PowerDraw, 1)]
    [InlineData(MonitorSamplingKind.NetworkProcess, 2)]
    public void BackgroundStridesFollowUpstream(MonitorSamplingKind kind, int seconds) =>
        Assert.Equal(seconds, MonitorSamplingPolicy.SampleStride(kind, 1, foreground: false));

    [Fact]
    public void ForegroundEveryReadingIsEveryTick()
    {
        foreach (var kind in new[] { MonitorSamplingKind.Temperature, MonitorSamplingKind.FanSpeed, MonitorSamplingKind.PowerDraw, MonitorSamplingKind.NetworkProcess })
            Assert.Equal(1, MonitorSamplingPolicy.SampleStride(kind, 1, foreground: true));
    }

    [Fact]
    public void SlowReadingsWakeTheTimerRarely()
    {
        Assert.Equal(15, MonitorSamplingPolicy.WakeTicks([MonitorSamplingKind.Temperature], 1, foreground: false));
        Assert.Equal(5, MonitorSamplingPolicy.WakeTicks([MonitorSamplingKind.Temperature, MonitorSamplingKind.FanSpeed], 1, foreground: false));
        Assert.Equal(1, MonitorSamplingPolicy.WakeTicks([MonitorSamplingKind.Temperature, MonitorSamplingKind.TemperatureTray], 1, foreground: false));
    }

    [Theory]
    [InlineData(0, 0, 32)]
    [InlineData(100, 100, 212)]
    [InlineData(37, 37, 98.6)]
    public void UnitsConvert(double celsius, double expectedC, double expectedF)
    {
        Assert.Equal(expectedC, TemperatureSupport.Convert(celsius, TemperatureUnit.Celsius), 1);
        Assert.Equal(expectedF, TemperatureSupport.Convert(celsius, TemperatureUnit.Fahrenheit), 1);
    }

    [Fact]
    public void TemperaturesAreRoundedAndLabelled()
    {
        Assert.Equal("67°C", TemperatureSupport.Format(66.6, TemperatureUnit.Celsius));
        Assert.Equal("153°F", TemperatureSupport.Format(67, TemperatureUnit.Fahrenheit));
        Assert.Equal(TemperatureUnit.Fahrenheit, TemperatureSupport.ParseUnit("fahrenheit"));
        Assert.Equal(TemperatureUnit.Celsius, TemperatureSupport.ParseUnit("kelvin"));
        Assert.Equal("fahrenheit", TemperatureSupport.StoredUnit(TemperatureUnit.Fahrenheit));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0.5, false)]
    [InlineData(1, true)]
    [InlineData(125, true)]
    [InlineData(126, false)]
    [InlineData(255, false)]
    [InlineData(double.NaN, false)]
    public void BrokenReadingsAreNotTemperatures(double celsius, bool believable) => Assert.Equal(believable, TemperatureSupport.IsBelievable(celsius));

    [Fact]
    public void SummariesIgnoreBrokenSensors()
    {
        var summary = TemperatureSupport.Summarize(
        [
            new TemperatureSensor("Core 1", TemperatureSupport.CpuCore, 60), new TemperatureSensor("Core 2", TemperatureSupport.CpuCore, 70),
            new TemperatureSensor("Dead", TemperatureSupport.Board, 0), new TemperatureSensor("Stuck", TemperatureSupport.Board, 255),
        ])!;
        Assert.Equal(70, summary.Hottest);
        Assert.Equal(65, summary.Average);
        Assert.Equal("Core 2", summary.HottestName);
        Assert.Equal(2, summary.Count);
        Assert.Null(TemperatureSupport.Summarize([new TemperatureSensor("Dead", TemperatureSupport.Board, 0)]));
    }

    [Fact]
    public void TheProcessorPrefersItsPackageSensor()
    {
        var sensors = new[]
        {
            new TemperatureSensor("Core 1", TemperatureSupport.CpuCore, 80), new TemperatureSensor("Package", TemperatureSupport.CpuPackage, 72),
            new TemperatureSensor("GPU", TemperatureSupport.Gpu, 55),
        };
        Assert.Equal(72, TemperatureSupport.Cpu(sensors));
        Assert.Equal(80, TemperatureSupport.Cpu(sensors.Where(s => s.Kind != TemperatureSupport.CpuPackage)));
        Assert.Null(TemperatureSupport.Cpu(sensors.Where(s => s.Kind == TemperatureSupport.Gpu)));
        Assert.Equal(55, TemperatureSupport.GpuTemperature(sensors));
        Assert.Null(TemperatureSupport.GpuTemperature(sensors.Where(s => s.Kind != TemperatureSupport.Gpu)));
    }

    [Fact]
    public void TheGraphicsNumberIsTheCoreSensor()
    {
        // The readings of an RTX 4060 laptop: the hot spot and memory junction run well above the core.
        var sensors = new[]
        {
            new TemperatureSensor("GPU Core", TemperatureSupport.Gpu, 52), new TemperatureSensor("GPU Hot Spot", TemperatureSupport.Gpu, 60.4),
            new TemperatureSensor("GPU Memory Junction", TemperatureSupport.Gpu, 66),
        };
        Assert.Equal(52, TemperatureSupport.GpuTemperature(sensors));
        Assert.Equal(66, TemperatureSupport.GpuTemperature(sensors.Skip(1)));
    }

    [Theory]
    [InlineData(59, 90)]
    [InlineData(60, 60)]
    [InlineData(105, 105)]
    [InlineData(106, 90)]
    public void TheTemperatureLimitStaysInRange(int stored, int expected) => Assert.Equal(expected, AlertRules.CpuTemperatureThreshold(stored));

    [Theory]
    [InlineData(40, UsageLevel.Normal)]
    [InlineData(74.9, UsageLevel.Normal)]
    [InlineData(75, UsageLevel.Elevated)]
    [InlineData(89.9, UsageLevel.Elevated)]
    [InlineData(90, UsageLevel.Critical)]
    [InlineData(101, UsageLevel.Critical)]
    public void TemperaturesReadAsWarmAndHot(double celsius, UsageLevel level) => Assert.Equal(level, TemperatureSupport.Level(celsius));

    [Theory]
    [InlineData(0, "0")]
    [InlineData(850, "850")]
    [InlineData(999, "999")]
    [InlineData(1000, "1k")]
    [InlineData(3200, "3.2k")]
    [InlineData(5750, "5.8k")]
    public void FanSpeedsAreCompact(int rpm, string text) => Assert.Equal(text, TemperatureSupport.FanText(rpm));

    [Fact]
    public void TheAlertTriggersAtTheLimit()
    {
        Assert.True(TemperatureSupport.OverLimit(90, 90));
        Assert.False(TemperatureSupport.OverLimit(89.9, 90));
        Assert.False(TemperatureSupport.OverLimit(null, 90));
    }

    [Fact]
    public void TheKeysHaveUpstreamsNamesAndDefaults()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        Assert.Equal("temperatureUnit", DefaultsKey.TemperatureUnit);
        Assert.Equal("menuBarCPUTemperature", DefaultsKey.MenuBarCPUTemperature);
        Assert.Equal("monitorPwrAdapter", DefaultsKey.MonitorPwrAdapter);
        Assert.Equal("celsius", store.GetString(DefaultsKey.TemperatureUnit));
        Assert.False(store.GetBool(DefaultsKey.MenuBarCPUTemperature));
        Assert.True(store.GetBool(DefaultsKey.MenuBarCombineTemperatures));
        Assert.True(store.GetBool(DefaultsKey.MonitorSysTemps));
        Assert.True(store.GetBool(DefaultsKey.MonitorNetApps));
        Assert.False(store.GetBool(DefaultsKey.MonitorAlertCPUTemperature));
        Assert.Equal(90, store.GetInt(DefaultsKey.MonitorAlertCPUTemperatureThreshold));
        Assert.Equal(40, store.GetInt(DefaultsKey.MonitorAlertBatteryTemperatureThreshold));
    }

    [Fact]
    public void TheHelperVersionIsMachineState()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        store.Set(DefaultsKey.FanControlHelperVersion, 3);
        store.Set(DefaultsKey.TemperatureUnit, "fahrenheit");
        var json = SettingsBackup.Export(store);
        Assert.DoesNotContain(DefaultsKey.FanControlHelperVersion, json);
        Assert.Contains("fahrenheit", json);
    }

    [Fact]
    public void TheTrayOrderHoldsTheNewMetricsOnceWithShortLabels()
    {
        Assert.Equal(TrayReadout.DefaultOrder.Count, TrayReadout.DefaultOrder.Distinct().Count());
        foreach (var metric in new[] { "cpuTemperature", "gpuTemperature", "power", "fanSpeed" })
        {
            Assert.Contains(metric, TrayReadout.DefaultOrder);
            Assert.True(TrayReadout.Label(metric).Length <= 4);
        }
        Assert.Equal(string.Join(",", TrayReadout.DefaultOrder), Defaults.Registered.First(p => p.Key == DefaultsKey.MenuBarMetricOrder).Value);
    }
}
