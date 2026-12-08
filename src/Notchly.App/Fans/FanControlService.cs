// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Services/FanControl/FanControlService.swift: the app's side of fan control. The decisions (what to keep, resume, retry or
// restore) are Core's FanSessionCoordinator; this sends them to the elevated helper, beats the heartbeat that keeps a session alive, follows
// sleep and wake, and tells the panel when something changed.
using System.Windows.Threading;
using Microsoft.Win32;
using Notchly.App.Platform.Helper;
using Notchly.Core.Fans;
using Notchly.Core.Features;
using Notchly.Core.Helper;
using Notchly.Core.Monitor;
using Notchly.Core.Settings;
using Serilog;

namespace Notchly.App.Fans;

public sealed class FanControlService : Shell.IFeatureService, IFanSessionActions
{
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(2);

    private readonly SettingsStore _settings;
    private readonly HelperClient _helper;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _beat;
    private readonly DispatcherTimer _retry;
    private bool _panelVisible, _recovered, _beating, _disposed;

    public FanSessionCoordinator Session { get; }

    /// <summary>Raised on the UI thread when the fans, the session or an error changed.</summary>
    public event Action? Changed;

    public FanControlService(SettingsStore settings, HelperClient helper, Dispatcher dispatcher)
    {
        _settings = settings;
        _helper = helper;
        _dispatcher = dispatcher;
        Session = new FanSessionCoordinator(settings, this);
        Session.Changed += OnSessionChanged;
        _beat = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = Beat };
        _beat.Tick += (_, _) => _ = BeatAsync();
        _retry = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _retry.Tick += (_, _) => { _retry.Stop(); Session.RetryResume(); };
        SystemEvents.PowerModeChanged += OnPowerMode;
    }

    // MARK: What the coordinator needs

    public bool FeatureAvailable => !_disposed;

    public bool HelperReady => HelperClient.IsInstalled() && _helper.State is not (HelperState.VersionMismatch or HelperState.Refused);

    public bool ThermalPressure => _helper.Readings is { } readings
        && readings.Temperatures.Select(t => new TemperatureSensor(t.Name, t.Kind, t.Value)).ToList() is var sensors
        && FanControlPolicy.Overheated(TemperatureSupport.Cpu(sensors), TemperatureSupport.GpuTemperature(sensors));

    public void SendApply(FanControlConfiguration configuration, bool resuming)
    {
        _helper.SetFanDemand(true);
        _ = Answer(HelperMessageType.FanApply, configuration, response => Session.OnApplyReply(configuration, resuming, response));
    }

    public void SendRestore()
    {
        _helper.SetFanDemand(true);
        _ = Answer(HelperMessageType.FanRestore, null, response => Session.OnRestoreReply(response));
    }

    public void Schedule(TimeSpan delay)
    {
        _retry.Stop();
        _retry.Interval = delay;
        _retry.Start();
    }

    public void CancelScheduled() => _retry.Stop();

    private async Task Answer(string type, FanControlConfiguration? configuration, Action<FanControlResponse?> then)
    {
        var response = await _helper.FanAsync(type, configuration);
        _ = _dispatcher.BeginInvoke(() => { if (!_disposed) then(response); });
    }

    // MARK: Lifecycle

    public void Sync()
    {
        if (!_recovered)
        {
            _recovered = true;
            Session.RecoverIfNeeded();
        }
        else Session.SyncWithPreferences();
        UpdateTimers();
    }

    /// <summary>The panel section is showing (or not): fan speeds are read only while it is, or while control is held.</summary>
    public void SetPanelVisible(bool visible)
    {
        _panelVisible = visible;
        UpdateTimers();
        if (visible) _ = BeatAsync();
    }

    private void UpdateTimers()
    {
        if (_disposed) return;
        var needed = HelperClient.IsInstalled() && (_panelVisible || Session.Snapshot.IsCooling || Session.IsWorking);
        _helper.SetFanDemand(needed);
        if (needed && !_beat.IsEnabled) _beat.Start();
        else if (!needed) _beat.Stop();
    }

    /// <summary>While control is held this is the heartbeat; otherwise it only refreshes what the panel shows.</summary>
    private async Task BeatAsync()
    {
        if (_beating || _disposed || !HelperClient.IsInstalled()) return;
        _beating = true;
        try
        {
            var cooling = Session.Snapshot.IsCooling;
            var response = await _helper.FanAsync(cooling ? HelperMessageType.FanHeartbeat : HelperMessageType.FanStatus, timeout: TimeSpan.FromSeconds(5));
            if (_disposed || Session.IsWorking) return;
            if (response is not null) Session.ApplyStatus(response);
            // A session whose heartbeat no longer gets through is one the helper is ending for that very reason.
            else if (cooling) Session.ApplyStatus(FanControlResponse.Success(new FanControlSnapshot(Session.Snapshot.Fans, false, FanControlStopReason.HeartbeatLost)));
            else Changed?.Invoke();
        }
        finally { _beating = false; }
    }

    private void OnSessionChanged()
    {
        UpdateTimers();
        Changed?.Invoke();
    }

    private void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        // The helper gives the fans back by itself before sleep; the app forgets pending retries and resumes after the wake.
        if (e.Mode == PowerModes.Suspend) _dispatcher.BeginInvoke(() => Session.WillSleep());
        if (e.Mode == PowerModes.Resume) _dispatcher.BeginInvoke(() => Session.DidWake());
    }

    /// <summary>The feature was removed, or the app is closing.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        var held = Session.Snapshot.IsCooling || _settings.GetBool(DefaultsKey.FanControlRecoveryNeeded);
        // A removed feature forgets what to bring back; closing the app keeps it.
        if (!_settings.IsAvailable(Notchly.Core.Features.AppFeature.FanControl)) _settings.Set(DefaultsKey.FanControlResumeConfiguration, "");
        _disposed = true;
        _beat.Stop();
        _retry.Stop();
        SystemEvents.PowerModeChanged -= OnPowerMode;
        if (held && HelperClient.IsInstalled())
        {
            // Closing the connection restores too; asking first lets the helper confirm before the app is gone.
            try
            {
                var restore = Task.Run(() => _helper.FanAsync(HelperMessageType.FanRestore, timeout: TimeSpan.FromSeconds(2)));
                if (restore.Wait(TimeSpan.FromSeconds(2.5)) && restore.Result is { Succeeded: true }) _settings.Set(DefaultsKey.FanControlRecoveryNeeded, false);
            }
            catch (AggregateException e) { Log.Warning(e, "The fans could not be returned before closing"); }
        }
        _helper.SetFanDemand(false);
    }
}
