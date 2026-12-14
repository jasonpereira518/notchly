// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Tests/FanControlRecoveryTests.swift (the helper's watchdog and recovery against doubles), with the session rules and the
// Windows temperature guard. Nothing here can reach a fan.
using Notchly.Core.Fans;
using Xunit;
using Source = Notchly.Core.Fans.FanControlTemperatureSource;

namespace Notchly.Core.Tests;

public class FanControllerTests
{
    private sealed class FakeHardware : IFanHardware
    {
        public bool CanControl { get; set; } = true;
        public bool FailApply, Intact = true, MaintainFails;
        public Queue<bool> RestoreResults = new();
        public readonly List<FanTarget> Applied = [];
        public int Restores, Checks;
        public bool Manual;
        public IReadOnlyList<FanControlFanReading>? Read() => [new FanControlFanReading(0, 3000, 2000, 5500, Manual ? 3800 : 0, Manual)];
        public bool Apply(FanTarget target) { Applied.Add(target); if (FailApply) return false; Manual = true; return true; }
        public bool Maintain() => !MaintainFails;
        public bool IsIntact() { Checks++; return Intact; }
        public bool RestoreAutomatic()
        {
            Restores++;
            var ok = RestoreResults.Count == 0 || RestoreResults.Dequeue();
            if (ok) Manual = false;
            return ok;
        }
    }

    private sealed class FakeTemperatures : IFanTemperatures
    {
        public double? Soc = 60, Processor = 60, Graphics = 50;
        public bool? AskedGraphics;
        public int Released;
        public FanTemperatures Read(bool graphics)
        {
            AskedGraphics = graphics;
            var sources = Soc is { } value ? new[] { new FanControlTemperatureReading(Source.HottestSoC, value) } : [];
            return new FanTemperatures(sources, Processor, graphics ? Graphics : null);
        }
        public void Release() => Released++;
    }

    private sealed class FakeMarker : IFanMarker
    {
        public bool Exists { get; set; }
        public bool CanCreate = true, CanRemove = true;
        public bool Create() { if (CanCreate) Exists = true; return CanCreate; }
        public bool Remove() { if (CanRemove) Exists = false; return CanRemove; }
    }

    private readonly FakeHardware _hardware = new();
    private readonly FakeTemperatures _temperatures = new();
    private readonly FakeMarker _marker = new();
    private TimeSpan _now = TimeSpan.FromSeconds(100);
    private readonly FanController _controller;

    private static readonly FanControlConfiguration Curve = FanControlConfiguration.Curve(new FanControlCurve(Source.HottestSoC,
        [new FanControlCurvePoint(40, 0), new FanControlCurvePoint(80, 100)]));

    public FanControllerTests() => _controller = new FanController(_hardware, _temperatures, _marker, () => _now);

    private void Tick(int seconds = 1, string? heartbeat = "a")
    {
        for (var i = 0; i < seconds; i++)
        {
            _now += TimeSpan.FromSeconds(1);
            if (heartbeat is not null) _controller.Heartbeat(heartbeat);
            _controller.Tick();
        }
    }

    [Fact]
    public void ACurveAppliesItsLevelAndUnchangedLevelsAreOnlyVerified()
    {
        var reply = _controller.Apply("a", Curve);
        Assert.True(reply.Succeeded);
        Assert.Equal(50, reply.Snapshot.CoolingLevel);
        Assert.Equal([new FanTarget(50, false)], _hardware.Applied);
        Assert.True(_marker.Exists);
        Tick(2);
        Assert.Single(_hardware.Applied);
        Assert.Equal(2, _hardware.Checks);
        Assert.True(_controller.IsCooling);
        Assert.Equal(0, _hardware.Restores);
    }

    [Fact]
    public void TheCurveFollowsTheTemperature()
    {
        _controller.Apply("a", Curve);
        _temperatures.Soc = 70;
        Tick();
        Assert.Equal(75, _controller.CoolingLevel);
        _temperatures.Soc = 69;
        Tick();
        Assert.Equal(75, _controller.CoolingLevel);
        _temperatures.Soc = 50;
        Tick();
        Assert.Equal(30, _controller.CoolingLevel);
    }

    [Fact]
    public void AFailedCurveWriteRestoresAtOnceAndNeverRestarts()
    {
        _controller.Apply("a", Curve);
        _temperatures.Soc = 80;
        _hardware.FailApply = true;
        Tick();
        Assert.False(_controller.IsCooling);
        Assert.False(_controller.IsRecovering);
        Assert.Null(_controller.Configuration);
        Assert.Null(_controller.CoolingLevel);
        Assert.False(_marker.Exists);
        Assert.Equal(FanControlStopReason.HardwareChanged, _controller.StopReason);
        _hardware.FailApply = false;
        Tick();
        Assert.Equal(2, _hardware.Applied.Count);
        Assert.Equal(1, _hardware.Restores);
    }

    [Fact]
    public void AFailedRestoreKeepsTheMarkerAndRetriesWithoutReapplying()
    {
        _controller.Apply("a", Curve);
        _temperatures.Soc = 80;
        _hardware.FailApply = true;
        _hardware.RestoreResults = new Queue<bool>([false, false, true]);
        Tick();
        Assert.True(_controller.IsRecovering);
        Assert.False(_controller.IsCooling);
        Assert.True(_marker.Exists);
        Assert.True(_controller.NeedsTicks);
        _hardware.FailApply = false;
        Tick();
        Assert.True(_controller.IsRecovering);
        Tick();
        Assert.False(_controller.IsRecovering);
        Assert.False(_marker.Exists);
        Assert.False(_controller.NeedsTicks);
        Assert.Equal(2, _hardware.Applied.Count);
        Assert.Equal(3, _hardware.Restores);
    }

    [Fact]
    public void AMarkerThatCannotBeRemovedStaysInRecovery()
    {
        _controller.Apply("a", Curve);
        _temperatures.Soc = 80;
        _hardware.FailApply = true;
        _marker.CanRemove = false;
        Tick();
        Assert.False(_hardware.Manual);
        Assert.True(_controller.IsRecovering);
        _marker.CanRemove = true;
        Tick();
        Assert.False(_controller.IsRecovering);
        Assert.False(_marker.Exists);
        Assert.Equal(2, _hardware.Applied.Count);
    }

    [Fact]
    public void ATransientVerificationFailureIsToleratedThreeAreNot()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        _hardware.Intact = false;
        Tick();
        Assert.True(_controller.IsCooling);
        _hardware.Intact = true;
        Tick();
        _hardware.Intact = false;
        Tick(2);
        Assert.True(_controller.IsCooling);
        Tick();
        Assert.False(_controller.IsCooling);
        Assert.Equal(FanControlStopReason.HardwareChanged, _controller.StopReason);
    }

    [Fact]
    public void AFailingKeepAliveCountsAsAFailedVerification()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        _hardware.MaintainFails = true;
        Tick(3);
        Assert.Equal(FanControlStopReason.HardwareChanged, _controller.StopReason);
    }

    [Fact]
    public void SevenSecondsWithoutAHeartbeatGivesTheFansBack()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        Tick(7, heartbeat: null);
        Assert.True(_controller.IsCooling);
        Tick(1, heartbeat: null);
        Assert.False(_controller.IsCooling);
        Assert.Equal(FanControlStopReason.HeartbeatLost, _controller.StopReason);
    }

    [Fact]
    public void ManualControlHasNoTimeLimit()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        Tick(3600);
        Assert.True(_controller.IsCooling);
    }

    [Fact]
    public void ThreeMissingTemperaturesGiveTheFansBack()
    {
        _controller.Apply("a", Curve);
        _temperatures.Soc = null;
        Tick(2);
        Assert.True(_controller.IsCooling);
        Tick();
        Assert.Equal(FanControlStopReason.TemperatureUnavailable, _controller.StopReason);
    }

    [Fact]
    public void ManualControlAlsoNeedsTheProcessorTemperatureForItsGuard()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        _temperatures.Processor = null;
        Tick(3);
        Assert.Equal(FanControlStopReason.TemperatureUnavailable, _controller.StopReason);
    }

    [Theory]
    [InlineData(96.0, 50.0)]
    [InlineData(60.0, 88.0)]
    public void ThreeSecondsOfHeatGiveTheFansBack(double processor, double graphics)
    {
        _controller.Apply("a", FanControlConfiguration.Manual(20));
        _temperatures.Processor = processor;
        _temperatures.Graphics = graphics;
        Tick(2);
        Assert.True(_controller.IsCooling);
        Tick();
        Assert.False(_controller.IsCooling);
        Assert.Equal(FanControlStopReason.ThermalPressure, _controller.StopReason);
    }

    [Fact]
    public void HeatRefusesAStart()
    {
        _temperatures.Processor = 99;
        var reply = _controller.Apply("a", FanControlConfiguration.Manual(20));
        Assert.False(reply.Succeeded);
        Assert.Equal(FanControlStopReason.ThermalPressure, reply.Snapshot.StopReason);
        Assert.Empty(_hardware.Applied);
        Assert.False(_marker.Exists);
    }

    [Fact]
    public void MaximumNeedsNoTemperaturesAndIsNeverStoppedByHeat()
    {
        _temperatures.Processor = 99;
        Assert.True(_controller.Apply("a", FanControlConfiguration.Maximum).Succeeded);
        Assert.Equal([new FanTarget(100, true)], _hardware.Applied);
        Tick(10);
        Assert.True(_controller.IsCooling);
        Assert.Null(_temperatures.AskedGraphics);
    }

    [Fact]
    public void TheGraphicsProcessorIsReadForManualAndGraphicsCurvesOnly()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        Assert.True(_temperatures.AskedGraphics);
        var cpuOnly = FanControlConfiguration.Curve(new FanControlCurve(Source.HottestCPU, [new(40, 0), new(80, 100)]));
        _controller.Apply("a", cpuOnly);
        // The fake only offers the chip-wide source, so this update is refused; what matters is that the GPU was not asked for.
        Assert.False(_temperatures.AskedGraphics);
    }

    [Fact]
    public void OnlyOneSessionHoldsTheFans()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        Assert.Equal(FanControlErrorCode.AlreadyControlled, _controller.Apply("b", FanControlConfiguration.Manual(80)).Error);
        Assert.Equal(FanControlErrorCode.AlreadyControlled, _controller.Apply("b", FanControlConfiguration.Automatic).Error);
        Assert.Equal(FanControlErrorCode.AlreadyControlled, _controller.Heartbeat("b").Error);
        Assert.True(_controller.IsCooling);
        Assert.Single(_hardware.Applied);
    }

    [Fact]
    public void TheOwnerChangesTheSettingInPlace()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        var reply = _controller.Apply("a", FanControlConfiguration.Manual(80));
        Assert.True(reply.Succeeded);
        Assert.Equal(80, _controller.CoolingLevel);
        Assert.Equal(FanControlConfiguration.Manual(80), _controller.Configuration);
        Assert.Equal(0, _hardware.Restores);
    }

    [Fact]
    public void ChoosingSystemRestores()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        Assert.True(_controller.Apply("a", FanControlConfiguration.Automatic).Succeeded);
        Assert.False(_controller.IsCooling);
        Assert.False(_marker.Exists);
        Assert.Null(_controller.StopReason);
        Assert.True(_temperatures.Released > 0);
    }

    [Fact]
    public void ADisconnectRestoresOnlyTheOwnersSession()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        _controller.Disconnected("b");
        Assert.True(_controller.IsCooling);
        _controller.Disconnected("a");
        Assert.False(_controller.IsCooling);
        Assert.Equal(FanControlStopReason.AppDisconnected, _controller.StopReason);
    }

    [Fact]
    public void SleepAndStopRestore()
    {
        _controller.Apply("a", FanControlConfiguration.Manual(50));
        Assert.True(_controller.Shutdown());
        Assert.False(_controller.IsCooling);
        Assert.False(_hardware.Manual);
        Assert.Equal(1, _hardware.Restores);
        Assert.True(_controller.Shutdown());
        Assert.Equal(1, _hardware.Restores);
    }

    [Fact]
    public void ALeftoverMarkerIsRecoveredBeforeAnythingElse()
    {
        _marker.Exists = true;
        _controller.Recover();
        Assert.False(_marker.Exists);
        Assert.Equal(1, _hardware.Restores);
        Assert.Empty(_hardware.Applied);

        _marker.Exists = true;
        var reply = _controller.Apply("a", FanControlConfiguration.Manual(50));
        Assert.False(reply.Succeeded);
        Assert.Empty(_hardware.Applied);
        Assert.False(_marker.Exists);
    }

    [Fact]
    public void WithoutAMarkerNothingStartsAndWithoutControlNothingIsWritten()
    {
        _marker.CanCreate = false;
        Assert.Equal(FanControlErrorCode.ControlFailed, _controller.Apply("a", FanControlConfiguration.Manual(50)).Error);
        Assert.Empty(_hardware.Applied);
        _marker.CanCreate = true;
        _hardware.CanControl = false;
        Assert.Equal(FanControlErrorCode.UnsupportedHardware, _controller.Apply("a", FanControlConfiguration.Manual(50)).Error);
        Assert.Equal(FanControlErrorCode.UnsupportedHardware, _controller.Status().Error);
        Assert.Empty(_hardware.Applied);
    }

    [Fact]
    public void AFailedStartRestores()
    {
        _hardware.FailApply = true;
        var reply = _controller.Apply("a", FanControlConfiguration.Manual(50));
        Assert.False(reply.Succeeded);
        Assert.Equal(1, _hardware.Restores);
        Assert.False(_marker.Exists);
        Assert.False(_controller.IsCooling);
    }

    [Fact]
    public void AnInvalidSettingIsRefused()
    {
        Assert.False(_controller.Apply("a", FanControlConfiguration.Manual(37)).Succeeded);
        Assert.Empty(_hardware.Applied);
    }

    [Fact]
    public void StatusReportsTheFansAndTheSession()
    {
        var idle = _controller.Status();
        Assert.True(idle.Succeeded);
        Assert.False(idle.Snapshot.IsCooling);
        Assert.Single(idle.Snapshot.Fans);
        _controller.Apply("a", Curve);
        var busy = _controller.Status();
        Assert.True(busy.Snapshot.IsCooling);
        Assert.Equal(Curve, busy.Snapshot.Configuration);
    }
}
