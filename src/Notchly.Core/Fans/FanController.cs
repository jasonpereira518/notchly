// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the controller in upstream Sources/FanControlHelper/main.swift: who holds the fans, applying a setting, the one-second watchdog
// that follows the curve and gives the fans back when anything is wrong, and recovery after a crash. It runs in the elevated helper; the
// hardware, the temperatures, the crash marker and the clock are supplied, so every path is tested with a fake fan.
namespace Notchly.Core.Fans;

/// <summary>What the watchdog sees: the numbers the curves follow, and the two the temperature guard watches.</summary>
public sealed record FanTemperatures(IReadOnlyList<FanControlTemperatureReading> Sources, double? Processor, double? Graphics);

public interface IFanTemperatures
{
    /// <summary>One read; <paramref name="graphics"/> says whether the separate graphics processor may be read (that keeps it awake).</summary>
    FanTemperatures Read(bool graphics);

    /// <summary>Nothing needs temperatures any more.</summary>
    void Release();
}

/// <summary>The note on disk that the fans may be in our hands, so a restarted helper gives them back first.</summary>
public interface IFanMarker
{
    bool Exists { get; }
    bool Create();
    bool Remove();
}

public sealed class FanController(IFanHardware hardware, IFanTemperatures temperatures, IFanMarker marker, Func<TimeSpan> clock)
{
    private readonly object _gate = new();
    private string? _owner;
    private TimeSpan _heartbeat;
    private int _verificationFailures, _temperatureFailures, _thermalFailures;

    public bool IsCooling { get; private set; }

    /// <summary>A restore failed: it is retried every tick until it succeeds.</summary>
    public bool IsRecovering { get; private set; }

    public int? CoolingLevel { get; private set; }

    public FanControlConfiguration? Configuration { get; private set; }

    public FanControlStopReason? StopReason { get; private set; }

    /// <summary>Whether the watchdog has anything to do.</summary>
    public bool NeedsTicks { get { lock (_gate) return IsCooling || IsRecovering; } }

    public bool CanControl { get { lock (_gate) return hardware.CanControl; } }

    /// <summary>The fans' speeds for the monitor; null where they cannot be read.</summary>
    public IReadOnlyList<FanControlFanReading>? ReadFans()
    {
        lock (_gate) return hardware.CanControl ? hardware.Read() : null;
    }

    private FanControlSnapshot Snapshot(IReadOnlyList<FanControlTemperatureReading>? sources = null) =>
        new(hardware.Read() ?? [], IsCooling, StopReason, CoolingLevel, Configuration, sources);

    private FanControlResponse Fail(FanControlErrorCode error) => FanControlResponse.Failure(error, Snapshot());

    public FanControlResponse Status()
    {
        lock (_gate)
        {
            if (IsRecovering) return Fail(FanControlErrorCode.ControlFailed);
            if (!IsCooling && marker.Exists)
            {
                IsRecovering = true;
                Restore(FanControlStopReason.Recovery);
                if (IsRecovering) return Fail(FanControlErrorCode.ControlFailed);
            }
            if (!hardware.CanControl) return Fail(FanControlErrorCode.UnsupportedHardware);
            return FanControlResponse.Success(Snapshot());
        }
    }

    public FanControlResponse Apply(string session, FanControlConfiguration configuration)
    {
        lock (_gate)
        {
            if (!FanControlPolicy.ValidConfiguration(configuration)) return Fail(FanControlErrorCode.ControlFailed);
            if (configuration.Mode == FanControlMode.System)
            {
                if (IsCooling && _owner != session) return Fail(FanControlErrorCode.AlreadyControlled);
                return Restore(null) ? FanControlResponse.Success(Snapshot()) : Fail(FanControlErrorCode.ControlFailed);
            }
            if (IsRecovering) return Fail(FanControlErrorCode.ControlFailed);
            if (IsCooling) return _owner == session ? Update(configuration) : Fail(FanControlErrorCode.AlreadyControlled);
            if (marker.Exists)
            {
                // Someone's session ended without giving the fans back; that comes first.
                IsRecovering = true;
                Restore(FanControlStopReason.Recovery);
                return Fail(FanControlErrorCode.ControlFailed);
            }
            if (!hardware.CanControl) return Fail(FanControlErrorCode.UnsupportedHardware);

            var reading = ReadFor(configuration);
            if (Requested(configuration, reading, previous: null) is not { } target || Unguardable(configuration, reading))
            {
                temperatures.Release();
                return Fail(FanControlErrorCode.ControlFailed);
            }
            if (Guarded(configuration, reading))
            {
                temperatures.Release();
                StopReason = FanControlStopReason.ThermalPressure;
                return Fail(FanControlErrorCode.ControlFailed);
            }
            if (!marker.Create())
            {
                temperatures.Release();
                return Fail(FanControlErrorCode.ControlFailed);
            }
            if (!hardware.Apply(target))
            {
                // Something may have been written: give the fans back, and keep trying if that fails too.
                IsRecovering = true;
                Restore(null);
                return Fail(FanControlErrorCode.ControlFailed);
            }
            _owner = session;
            IsCooling = true;
            Take(configuration, target);
            StopReason = null;
            return FanControlResponse.Success(Snapshot(reading?.Sources));
        }
    }

    private FanControlResponse Update(FanControlConfiguration configuration)
    {
        var reading = ReadFor(configuration);
        if (Requested(configuration, reading, previous: null) is not { } target || Unguardable(configuration, reading))
            return Fail(FanControlErrorCode.ControlFailed);
        if (!hardware.Apply(target))
        {
            Restore(FanControlStopReason.HardwareChanged);
            return Fail(FanControlErrorCode.ControlFailed);
        }
        Take(configuration, target);
        StopReason = null;
        return FanControlResponse.Success(Snapshot(reading?.Sources));
    }

    private void Take(FanControlConfiguration configuration, FanTarget target)
    {
        Configuration = configuration;
        CoolingLevel = target.Level;
        _heartbeat = clock();
        _verificationFailures = _temperatureFailures = _thermalFailures = 0;
    }

    private FanTemperatures? ReadFor(FanControlConfiguration configuration)
    {
        // The BIOS's maximum needs no temperatures at all: the fans cannot go faster.
        if (configuration.Mode == FanControlMode.Max)
        {
            temperatures.Release();
            return null;
        }
        return temperatures.Read(configuration.Mode == FanControlMode.Manual || FanControlPolicy.NeedsGraphics(configuration));
    }

    private static FanTarget? Requested(FanControlConfiguration configuration, FanTemperatures? reading, int? previous) => configuration.Mode switch
    {
        FanControlMode.Manual => new FanTarget(configuration.ManualLevel, false),
        FanControlMode.Max => new FanTarget(FanControlPolicy.MaximumCoolingLevel, true),
        FanControlMode.Curve when reading is not null && FanControlPolicy.CurveCoolingLevel(configuration.Curves, reading.Sources, previous) is { } level => new FanTarget(level, false),
        _ => null,
    };

    /// <summary>Without the processor's temperature there is no guard, so no manual or curve control.</summary>
    private static bool Unguardable(FanControlConfiguration configuration, FanTemperatures? reading) =>
        configuration.Mode != FanControlMode.Max && reading?.Processor is null;

    private static bool Guarded(FanControlConfiguration configuration, FanTemperatures? reading) =>
        configuration.Mode != FanControlMode.Max && FanControlPolicy.Overheated(reading?.Processor, reading?.Graphics);

    public FanControlResponse Heartbeat(string session)
    {
        lock (_gate)
        {
            if (!IsCooling) return IsRecovering ? Fail(FanControlErrorCode.ControlFailed) : FanControlResponse.Success(Snapshot());
            if (_owner != session) return Fail(FanControlErrorCode.AlreadyControlled);
            _heartbeat = clock();
            return FanControlResponse.Success(Snapshot());
        }
    }

    /// <summary>Anyone allowed on the pipe may hand the fans back to the system.</summary>
    public FanControlResponse RestoreAutomatic()
    {
        lock (_gate) return Restore(null) ? FanControlResponse.Success(Snapshot()) : Fail(FanControlErrorCode.ControlFailed);
    }

    public void Disconnected(string session)
    {
        lock (_gate)
        {
            if (_owner == session && IsCooling) Restore(FanControlStopReason.AppDisconnected);
        }
    }

    /// <summary>The service is stopping, the PC is going to sleep, or the helper is being removed.</summary>
    public bool Shutdown(FanControlStopReason reason = FanControlStopReason.AppDisconnected)
    {
        lock (_gate) return !(IsCooling || IsRecovering || marker.Exists) || Restore(reason);
    }

    /// <summary>At start-up: give back fans a previous run left in manual control.</summary>
    public void Recover()
    {
        lock (_gate)
        {
            if (!marker.Exists) return;
            IsRecovering = true;
            Restore(FanControlStopReason.Recovery);
        }
    }

    /// <summary>The watchdog, once a second while control is held or being recovered.</summary>
    public void Tick()
    {
        lock (_gate)
        {
            if (IsRecovering)
            {
                Restore(FanControlStopReason.Recovery);
                return;
            }
            if (!IsCooling || Configuration is not { } configuration) return;

            var reading = ReadFor(configuration);
            if (Unguardable(configuration, reading)) _temperatureFailures++;
            else if (configuration.Mode == FanControlMode.Curve)
            {
                if (Requested(configuration, reading, CoolingLevel) is { } target)
                {
                    _temperatureFailures = 0;
                    if (target.Level != CoolingLevel)
                    {
                        if (!hardware.Apply(target))
                        {
                            Restore(FanControlStopReason.HardwareChanged);
                            return;
                        }
                        CoolingLevel = target.Level;
                    }
                }
                else _temperatureFailures++;
            }
            else _temperatureFailures = 0;

            _thermalFailures = Guarded(configuration, reading) ? _thermalFailures + 1 : 0;
            if (hardware.Maintain() && hardware.IsIntact()) _verificationFailures = 0;
            else _verificationFailures++;

            var reason = FanControlPolicy.RestoreReason(clock() - _heartbeat, _verificationFailures, _temperatureFailures,
                _thermalFailures >= FanControlPolicy.ThermalFailureLimit);
            if (reason is { } why) Restore(why);
        }
    }

    private bool Restore(FanControlStopReason? reason)
    {
        var restored = hardware.RestoreAutomatic() && (!marker.Exists || marker.Remove());
        var wasHeld = IsCooling || IsRecovering;
        IsCooling = false;
        _owner = null;
        Configuration = null;
        CoolingLevel = null;
        temperatures.Release();
        IsRecovering = !restored;
        if (wasHeld || reason is not null) StopReason = reason;
        return restored;
    }
}
