// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the decisions in upstream Services/FanControl/FanControlService.swift: what the app does around a fan session: keeping the control
// to bring back after a restart or wake (only when asked to), retrying a refused resume, returning to the system, and remembering that the
// fans may still be in its hands. It talks to no helper itself: the app supplies the actions, so every path here is tested without fans.
using Notchly.Core.Settings;

namespace Notchly.Core.Fans;

/// <summary>What the coordinator needs done; the app sends these to the helper and answers with the On… methods.</summary>
public interface IFanSessionActions
{
    /// <summary>Whether the Fan control feature is installed.</summary>
    bool FeatureAvailable { get; }

    /// <summary>Whether a helper that speaks this app's protocol is connected or can be reached without asking the user anything.</summary>
    bool HelperReady { get; }

    /// <summary>Whether the chips are past the temperature guard right now.</summary>
    bool ThermalPressure { get; }

    void SendApply(FanControlConfiguration configuration, bool resuming);

    void SendRestore();

    void Schedule(TimeSpan delay);

    void CancelScheduled();
}

public sealed class FanSessionCoordinator(SettingsStore settings, IFanSessionActions actions)
{
    public FanControlSnapshot Snapshot { get; private set; } = FanControlSnapshot.Empty;

    public FanControlErrorCode? Error { get; private set; }

    /// <summary>An apply or restore is on its way to the helper.</summary>
    public bool IsWorking { get; private set; }

    public int ResumeFailures { get; private set; }

    /// <summary>The kept control could not be brought back; the fans stay with the system until the user acts.</summary>
    public bool ResumeFailed { get; private set; }

    public event Action? Changed;

    /// <summary>The manual speed or curve to bring back, while resume is on and the user has not returned to System.</summary>
    public FanControlConfiguration? Resumable =>
        actions.FeatureAvailable && settings.GetBool(DefaultsKey.FanControlResume)
        && FanControlConfiguration.ParseStoredMode(settings.GetString(DefaultsKey.FanControlMode)) != FanControlMode.System
            ? FanControlConfiguration.DecodeResume(settings.GetString(DefaultsKey.FanControlResumeConfiguration))
            : null;

    private bool RecoveryNeeded => settings.GetBool(DefaultsKey.FanControlRecoveryNeeded);

    /// <summary>At launch: bring the kept control back, or return fans an earlier run may have left in manual control.</summary>
    public void RecoverIfNeeded()
    {
        // Re-applying supersedes the recovery: a start that fails restores too.
        if (Resumable is { } configuration && BeginResume(configuration)) return;
        if (RecoveryNeeded) Restore();
    }

    /// <summary>After a settings change: a removed feature gives the fans back and forgets what to resume.</summary>
    public void SyncWithPreferences()
    {
        if (actions.FeatureAvailable)
        {
            if (RecoveryNeeded && !Snapshot.IsCooling && !IsWorking) Restore();
            return;
        }
        var held = Snapshot.IsCooling || RecoveryNeeded;
        ForgetResume();
        if (held) Restore(superseding: true);
    }

    /// <summary>The user's own choice; it replaces any resume still waiting to retry.</summary>
    public void Apply(FanControlConfiguration configuration)
    {
        CancelResumeRetry();
        Send(configuration, resuming: false);
    }

    private void Send(FanControlConfiguration configuration, bool resuming)
    {
        if (!FanControlPolicy.ValidConfiguration(configuration))
        {
            Error = FanControlErrorCode.ControlFailed;
            Notify();
            return;
        }
        if (configuration.Mode == FanControlMode.System)
        {
            ReturnToSystem();
            return;
        }
        Error = null;
        settings.Set(DefaultsKey.FanControlRecoveryNeeded, true);
        IsWorking = true;
        actions.SendApply(configuration, resuming);
        Notify();
    }

    /// <summary>The helper's answer to an apply; null when it did not answer.</summary>
    public void OnApplyReply(FanControlConfiguration configuration, bool resuming, FanControlResponse? response)
    {
        IsWorking = false;
        if (response is null)
        {
            Error = FanControlErrorCode.HelperUnavailable;
            Restore();
            if (resuming) ResumeDidFail(FanControlErrorCode.HelperUnavailable);
            return;
        }
        Take(response);
        if (response is { Succeeded: true, Snapshot.IsCooling: true })
        {
            ResumeFailures = 0;
            ResumeFailed = false;
            RememberForResume(configuration);
        }
        else
        {
            var failure = response.Error ?? FanControlErrorCode.ControlFailed;
            // Another client holds the fans: restoring would take them away from it.
            if (failure != FanControlErrorCode.AlreadyControlled) Restore(failure: failure);
            else settings.Set(DefaultsKey.FanControlRecoveryNeeded, false);
            if (resuming) ResumeDidFail(failure, response.Snapshot.StopReason);
        }
        Notify();
    }

    public void ReturnToSystem()
    {
        ForgetResume();
        Restore();
    }

    public void ForgetResume()
    {
        settings.Set(DefaultsKey.FanControlResumeConfiguration, "");
        CancelResumeRetry();
    }

    private FanControlErrorCode? _failureToKeep;

    private void Restore(bool superseding = false, FanControlErrorCode? failure = null)
    {
        if (!superseding && IsWorking) return;
        if (!actions.HelperReady) return;
        _failureToKeep = failure;
        IsWorking = true;
        actions.SendRestore();
        Notify();
    }

    /// <summary>The helper's answer to a restore; null when it did not answer.</summary>
    public void OnRestoreReply(FanControlResponse? response)
    {
        IsWorking = false;
        if (response is null)
        {
            Error = FanControlErrorCode.HelperUnavailable;
            Notify();
            return;
        }
        Take(response);
        if (response is { Succeeded: true, Snapshot.IsCooling: false })
        {
            if (_failureToKeep is { } kept) Error = kept;
            settings.Set(DefaultsKey.FanControlRecoveryNeeded, false);
        }
        _failureToKeep = null;
        Notify();
    }

    /// <summary>A status or heartbeat answer; either can be the first to show that the helper stopped the session.</summary>
    public void ApplyStatus(FanControlResponse response)
    {
        var wasCooling = Snapshot.IsCooling;
        Take(response);
        if (response.Succeeded && !response.Snapshot.IsCooling)
        {
            settings.Set(DefaultsKey.FanControlRecoveryNeeded, false);
            if (wasCooling && Resumable is not null)
            {
                if (response.Snapshot.StopReason == FanControlStopReason.HeartbeatLost) ScheduleResumeRetry();
                else
                {
                    // A protection stop or an unknown reason leaves control with the system.
                    actions.CancelScheduled();
                    ResumeFailed = true;
                }
            }
        }
        Notify();
    }

    private void Take(FanControlResponse response)
    {
        // A reply with no fans (a failure before the hardware was read) keeps the ones already shown.
        Snapshot = response.Snapshot.Fans.Count == 0 && Snapshot.Fans.Count > 0 ? response.Snapshot with { Fans = Snapshot.Fans } : response.Snapshot;
        if (response.Error is { } error) Error = error;
        else if (response.Succeeded) Error = null;
    }

    private void RememberForResume(FanControlConfiguration configuration)
    {
        if (!settings.GetBool(DefaultsKey.FanControlResume)) return;
        if (FanControlConfiguration.EncodeResume(configuration) is { } encoded) settings.Set(DefaultsKey.FanControlResumeConfiguration, encoded);
        // Max is momentary: what was kept before it stays kept.
    }

    /// <summary>Turning resume on keeps the control already running; turning it off forgets it, so no later restart brings back an old choice.</summary>
    public void ResumePreferenceDidChange()
    {
        if (!settings.GetBool(DefaultsKey.FanControlResume))
        {
            ForgetResume();
            return;
        }
        // Only the control running now is kept, never an older one left behind, for example by a restored backup.
        if (Snapshot is { IsCooling: true, Configuration: { } running }) RememberForResume(running);
        else settings.Set(DefaultsKey.FanControlResumeConfiguration, "");
    }

    public void DidWake()
    {
        if (Resumable is { } configuration && BeginResume(configuration)) return;
        if (RecoveryNeeded) Restore(superseding: true);
    }

    /// <summary>Sleep cancels a pending retry; the wake resumes anew.</summary>
    public void WillSleep() => CancelResumeRetry();

    /// <summary>A launch or wake starts over with the full retry budget.</summary>
    private bool BeginResume(FanControlConfiguration configuration)
    {
        CancelResumeRetry();
        if (IsWorking || actions.ThermalPressure)
        {
            actions.Schedule(FanControlResumePolicy.RetryDelays[0]);
            return true;
        }
        return Resume(configuration);
    }

    /// <summary>A resume never asks the user anything: without a ready helper the fans stay with the system.</summary>
    private bool Resume(FanControlConfiguration configuration)
    {
        if (!actions.HelperReady) return false;
        Send(configuration, resuming: true);
        return true;
    }

    private void CancelResumeRetry()
    {
        actions.CancelScheduled();
        ResumeFailures = 0;
        ResumeFailed = false;
    }

    public void ResumeDidFail(FanControlErrorCode failure, FanControlStopReason? stopReason = null)
    {
        if (Resumable is null) return;
        if (failure is not (FanControlErrorCode.ControlFailed or FanControlErrorCode.HelperUnavailable)
            || stopReason is FanControlStopReason.HardwareChanged or FanControlStopReason.TemperatureUnavailable or FanControlStopReason.ThermalPressure)
        {
            ResumeFailed = true;
            Notify();
            return;
        }
        ScheduleResumeRetry();
    }

    private void ScheduleResumeRetry()
    {
        if (FanControlResumePolicy.RetryDelay(ResumeFailures) is not { } delay)
        {
            ResumeFailed = true;
            Notify();
            return;
        }
        ResumeFailures++;
        actions.Schedule(delay);
    }

    /// <summary>The scheduled retry fired.</summary>
    public void RetryResume()
    {
        if (Resumable is not { } configuration) return;
        if (IsWorking || actions.ThermalPressure)
        {
            actions.Schedule(FanControlResumePolicy.RetryDelays[0]);
            return;
        }
        if (Snapshot.IsCooling) return;
        if (!Resume(configuration)) ResumeFailed = true;
        Notify();
    }

    private void Notify() => Changed?.Invoke();
}
