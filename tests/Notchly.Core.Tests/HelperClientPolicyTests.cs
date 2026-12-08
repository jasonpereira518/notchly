// SPDX-License-Identifier: GPL-3.0-or-later
// The app's side of the helper relationship: retry timing, freshness, channels from a plan, and the words for each state.
using Notchly.Core.Helper;
using Notchly.Core.Monitor;
using Xunit;

namespace Notchly.Core.Tests;

public class HelperClientPolicyTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 5)]
    [InlineData(3, 10)]
    [InlineData(4, 30)]
    [InlineData(5, 30)]
    [InlineData(500, 30)]
    [InlineData(-3, 1)]
    public void RetriesBackOffThenSettleAtThirtySeconds(int failures, int seconds) => Assert.Equal(TimeSpan.FromSeconds(seconds), HelperClientPolicy.RetryDelay(failures));

    [Fact]
    public void PingsComeWellInsideTheIdleLimit() => Assert.True(HelperClientPolicy.PingEvery.TotalSeconds * 2 < HelperProtocol.IdleSeconds);

    [Theory]
    [InlineData(0, 2, true)]
    [InlineData(5, 1, true)]
    [InlineData(5.1, 1, false)]
    [InlineData(6, 2, true)]
    [InlineData(6.1, 2, false)]
    [InlineData(30, 10, true)]
    [InlineData(-1, 2, false)]
    public void ReadingsGoStaleAfterThreeIntervals(double age, int interval, bool fresh) => Assert.Equal(fresh, HelperClientPolicy.IsFresh(age, interval));

    [Fact]
    public void KindsMapToChannels()
    {
        Assert.Equal(HelperChannel.None, HelperClientPolicy.Channels([MonitorSamplingKind.Cpu, MonitorSamplingKind.Disk]));
        Assert.Equal(HelperChannel.Temperatures, HelperClientPolicy.Channels([MonitorSamplingKind.Temperature, MonitorSamplingKind.TemperatureTray]));
        Assert.Equal(HelperChannel.All, HelperClientPolicy.Channels(
            [MonitorSamplingKind.Temperature, MonitorSamplingKind.FanSpeedTray, MonitorSamplingKind.PowerDraw, MonitorSamplingKind.NetworkProcess, MonitorSamplingKind.Cpu], graphics: true));
    }

    [Fact]
    public void TheGraphicsProcessorIsReadOnlyWhenAskedFor()
    {
        Assert.False(HelperClientPolicy.Channels([MonitorSamplingKind.Temperature]).HasFlag(HelperChannel.Graphics));
        Assert.True(HelperClientPolicy.Channels([MonitorSamplingKind.Temperature], graphics: true).HasFlag(HelperChannel.Graphics));
        Assert.True(HelperClientPolicy.Channels([MonitorSamplingKind.PowerDraw], graphics: true).HasFlag(HelperChannel.Graphics));
        // Network traffic alone has nothing to ask the graphics card.
        Assert.Equal(HelperChannel.ProcessNetwork, HelperClientPolicy.Channels([MonitorSamplingKind.NetworkProcess], graphics: true));
    }

    [Fact]
    public void TheIntervalFollowsTheFastestKindAndTheMonitorSetting()
    {
        Assert.Equal(15, HelperClientPolicy.IntervalSeconds([MonitorSamplingKind.Temperature], 2, foreground: false));
        Assert.Equal(2, HelperClientPolicy.IntervalSeconds([MonitorSamplingKind.Temperature], 2, foreground: true));
        Assert.Equal(1, HelperClientPolicy.IntervalSeconds([MonitorSamplingKind.TemperatureTray], 1, foreground: false));
        Assert.Equal(5, HelperClientPolicy.IntervalSeconds([MonitorSamplingKind.TemperatureTray], 5, foreground: false));
        Assert.Equal(5, HelperClientPolicy.IntervalSeconds([MonitorSamplingKind.FanSpeed, MonitorSamplingKind.Temperature], 1, foreground: false));
        Assert.Equal(1, HelperClientPolicy.IntervalSeconds([MonitorSamplingKind.FanSpeed, MonitorSamplingKind.PowerDraw], 1, foreground: false));
        Assert.InRange(HelperClientPolicy.IntervalSeconds([], 2, foreground: true), 1, 30);
    }

    [Fact]
    public void EveryStateHasATitleAndAHint()
    {
        foreach (var state in Enum.GetValues<HelperState>())
        {
            Assert.False(string.IsNullOrWhiteSpace(HelperClientPolicy.Title(state)), state.ToString());
            Assert.False(string.IsNullOrWhiteSpace(HelperClientPolicy.Hint(state)), state.ToString());
            Assert.False(string.IsNullOrWhiteSpace(HelperClientPolicy.MissingHint(state)), state.ToString());
        }
    }

    [Theory]
    [InlineData(HelperState.NotInstalled, false)]
    [InlineData(HelperState.Unreachable, true)]
    [InlineData(HelperState.Connecting, false)]
    [InlineData(HelperState.Connected, false)]
    [InlineData(HelperState.VersionMismatch, true)]
    [InlineData(HelperState.Refused, true)]
    public void ReinstallIsOfferedWhereItHelps(HelperState state, bool offered) => Assert.Equal(offered, HelperClientPolicy.OffersReinstall(state));

    [Fact]
    public void AConnectedHelperWithNothingYetSaysItIsReading()
    {
        Assert.Equal("Reading…", HelperClientPolicy.MissingHint(HelperState.Connected, received: false));
        Assert.Equal("No sensor reported", HelperClientPolicy.MissingHint(HelperState.Connected, received: true));
        Assert.Equal("Needs the helper", HelperClientPolicy.MissingHint(HelperState.NotInstalled, received: false));
    }

    [Fact]
    public void TrafficIsAddedUpPerProgram()
    {
        var rows = HelperClientPolicy.ByProgram(
        [
            new ProcessTraffic(1, "claude.exe", 100, 10), new ProcessTraffic(2, "chrome.exe", 500, 0), new ProcessTraffic(3, "Claude.exe", 300, 200),
            new ProcessTraffic(4, "svchost.exe", 5, 5),
        ]);
        Assert.Equal(["claude.exe", "chrome.exe", "svchost.exe"], rows.Select(r => r.Name));
        Assert.Equal((400, 210), (rows[0].DownBytesPerSecond, rows[0].UpBytesPerSecond));
        Assert.Empty(HelperClientPolicy.ByProgram([]));
    }

    [Fact]
    public void MissingReadingsSayWhy()
    {
        Assert.Equal("Needs the helper", HelperClientPolicy.MissingHint(HelperState.NotInstalled));
        Assert.Equal("No sensor reported", HelperClientPolicy.MissingHint(HelperState.Connected));
        Assert.Equal("Helper not running", HelperClientPolicy.MissingHint(HelperState.Unreachable));
        Assert.Equal("Update the helper", HelperClientPolicy.MissingHint(HelperState.VersionMismatch));
    }
}
