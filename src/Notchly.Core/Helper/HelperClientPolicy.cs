// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the app's side of the helper relationship that needs no pipe: when to try again, how long a reading stays believable, which
// channels a monitor plan needs, and what to tell the user about each state.
using Notchly.Core.Monitor;

namespace Notchly.Core.Helper;

public enum HelperState
{
    /// <summary>The service is not installed (its registry entry is missing).</summary>
    NotInstalled,
    /// <summary>Installed, but nothing answers on the pipe: stopped, starting, or refused by SAC.</summary>
    Unreachable,
    Connecting,
    Connected,
    /// <summary>The helper answered with a protocol version this Notchly cannot talk to.</summary>
    VersionMismatch,
    /// <summary>The helper refused this program (it was installed for another build of the app).</summary>
    Refused,
}

public static class HelperClientPolicy
{
    private static readonly int[] RetrySeconds = [1, 2, 5, 10, 30];

    /// <summary>How long to wait before connecting again after this many failures in a row: 1, 2, 5, 10 s, then every 30.</summary>
    public static TimeSpan RetryDelay(int failures) => TimeSpan.FromSeconds(RetrySeconds[Math.Clamp(failures, 0, RetrySeconds.Length - 1)]);

    /// <summary>How often the app pings so the helper does not think it is gone (it drops a client after 20 s of silence).</summary>
    public static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(8);

    /// <summary>A reading older than three intervals (at least five seconds) is not shown as current: the helper may have stopped.</summary>
    public static bool IsFresh(double ageSeconds, int intervalSeconds) => ageSeconds >= 0 && ageSeconds <= Math.Max(5, intervalSeconds * 3.0);

    /// <summary>The channels a plan needs from the helper; <paramref name="graphics"/> says whether anything shows the graphics processor.</summary>
    public static HelperChannel Channels(IEnumerable<MonitorSamplingKind> kinds, bool graphics = false)
    {
        var channels = HelperChannel.None;
        foreach (var kind in kinds)
            channels |= kind switch
            {
                MonitorSamplingKind.Temperature or MonitorSamplingKind.TemperatureTray => HelperChannel.Temperatures,
                MonitorSamplingKind.FanSpeed or MonitorSamplingKind.FanSpeedTray => HelperChannel.Fans,
                MonitorSamplingKind.PowerDraw => HelperChannel.Power,
                MonitorSamplingKind.NetworkProcess => HelperChannel.ProcessNetwork,
                _ => HelperChannel.None,
            };
        if (graphics && (channels & (HelperChannel.Temperatures | HelperChannel.Power)) != 0) channels |= HelperChannel.Graphics;
        return channels;
    }

    /// <summary>How often the helper should push: the fastest kind in the plan, at the monitor's own interval or slower.</summary>
    public static int IntervalSeconds(IEnumerable<MonitorSamplingKind> kinds, int monitorInterval, bool foreground)
    {
        var fastest = kinds.Where(k => Channels([k]) != HelperChannel.None)
            .Select(k => MonitorSamplingPolicy.SampleStride(k, 1, foreground)).DefaultIfEmpty(5).Min();
        return Math.Clamp(Math.Max(fastest, Math.Max(1, monitorInterval)), HelperProtocol.MinimumIntervalSeconds, HelperProtocol.MaximumIntervalSeconds);
    }

    public static string Title(HelperState state) => state switch
    {
        HelperState.NotInstalled => "Not installed",
        HelperState.Unreachable => "Not running",
        HelperState.Connecting => "Connecting…",
        HelperState.Connected => "Running",
        HelperState.VersionMismatch => "Needs an update",
        HelperState.Refused => "Installed for another copy of Notchly",
        _ => "",
    };

    /// <summary>What the Settings page says about the state, and what to do next.</summary>
    public static string Hint(HelperState state) => state switch
    {
        HelperState.NotInstalled => "Windows does not let apps read temperatures, fan speeds, power use or each app's network traffic. A small service with administrator rights can; installing it asks for permission once.",
        HelperState.Unreachable => "The helper is installed but does not answer. It may be starting, stopped, or blocked by Smart App Control; reinstalling it starts it again.",
        HelperState.Connecting => "Looking for the helper.",
        HelperState.Connected => "Temperatures, fan speeds, power and per-app network use are available.",
        HelperState.VersionMismatch => "The helper and this version of Notchly speak different versions. Reinstall the helper to update it.",
        HelperState.Refused => "The helper only talks to the Notchly it was installed for. Reinstall it from this copy.",
        _ => "",
    };

    /// <summary>The words for a sensor row that has no data.</summary>
    public static string MissingHint(HelperState state) => state switch
    {
        HelperState.Connected => "No sensor reported",
        HelperState.NotInstalled => "Needs the helper",
        HelperState.VersionMismatch => "Update the helper",
        _ => "Helper not running",
    };

    /// <summary>The words for a row that is empty because the first reading has not arrived yet, or because there is none.</summary>
    public static string MissingHint(HelperState state, bool received) => state == HelperState.Connected && !received ? "Reading…" : MissingHint(state);

    /// <summary>Traffic by program: processes with the same name (a browser has many) become one row, busiest first.</summary>
    public static IReadOnlyList<ProcessTraffic> ByProgram(IEnumerable<ProcessTraffic> processes) =>
        processes.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessTraffic(g.First().ProcessId, g.First().Name, g.Sum(p => p.DownBytesPerSecond), g.Sum(p => p.UpBytesPerSecond)))
            .OrderByDescending(p => p.DownBytesPerSecond + p.UpBytesPerSecond).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Whether the install button should say "Reinstall".</summary>
    public static bool OffersReinstall(HelperState state) => state is HelperState.Unreachable or HelperState.VersionMismatch or HelperState.Refused;
}
