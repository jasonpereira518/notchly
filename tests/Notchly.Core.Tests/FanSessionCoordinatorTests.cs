// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Tests/FanControlResumeTests.swift: resuming after a restart or wake, against recorded actions. Nothing here can reach
// a helper or a fan.
using Notchly.Core.Fans;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class FanSessionCoordinatorTests
{
    private sealed class Actions : IFanSessionActions
    {
        public bool FeatureAvailable { get; set; } = true;
        public bool HelperReady { get; set; } = true;
        public bool ThermalPressure { get; set; }
        public readonly List<(FanControlConfiguration Configuration, bool Resuming)> Applied = [];
        public int Restores;
        public readonly List<TimeSpan> Scheduled = [];
        public void SendApply(FanControlConfiguration configuration, bool resuming) => Applied.Add((configuration, resuming));
        public void SendRestore() => Restores++;
        public void Schedule(TimeSpan delay) => Scheduled.Add(delay);
        public void CancelScheduled() => Scheduled.Clear();
    }

    private static readonly FanControlConfiguration Manual = FanControlConfiguration.Manual(100);
    private static readonly FanControlFanReading Fan = new(0, 3000, 2000, 5500, 5500, true);
    private static FanControlSnapshot Cooling(FanControlConfiguration configuration) => new([Fan], true, null, 100, configuration);

    private static (FanSessionCoordinator Service, Actions Actions, SettingsStore Settings) Make(bool resume = true, FanControlConfiguration? stored = null, bool recovery = false, bool keep = true)
    {
        var settings = SettingsStore.InMemory();
        settings.RegisterDefaults(Defaults.Registered);
        settings.Set(DefaultsKey.FanControlResume, resume);
        settings.Set(DefaultsKey.FanControlRecoveryNeeded, recovery);
        settings.Set(DefaultsKey.FanControlMode, "manual");
        if (keep) settings.Set(DefaultsKey.FanControlResumeConfiguration, FanControlConfiguration.EncodeResume(stored ?? Manual)!);
        var actions = new Actions();
        return (new FanSessionCoordinator(settings, actions), actions, settings);
    }

    private static string Stored(SettingsStore s) => s.GetString(DefaultsKey.FanControlResumeConfiguration);

    [Fact]
    public void WithoutResumeALaunchOnlyReturnsInterruptedFans()
    {
        var (service, actions, _) = Make(resume: false, recovery: true);
        service.RecoverIfNeeded();
        Assert.Empty(actions.Applied);
        Assert.Equal(1, actions.Restores);
    }

    [Fact]
    public void WithResumeALaunchReappliesInsteadOfRestoringFirst()
    {
        var (service, actions, _) = Make(recovery: true);
        service.RecoverIfNeeded();
        Assert.Equal([(Manual, true)], actions.Applied);
        Assert.Equal(0, actions.Restores);
    }

    [Fact]
    public void AResumeNeverActsWithoutAReadyHelper()
    {
        var (service, actions, _) = Make();
        actions.HelperReady = false;
        service.RecoverIfNeeded();
        Assert.Empty(actions.Applied);
        Assert.Equal(0, actions.Restores);
    }

    [Fact]
    public void ARemovedFeatureResumesNothing()
    {
        var (service, actions, _) = Make();
        actions.FeatureAvailable = false;
        service.RecoverIfNeeded();
        Assert.Empty(actions.Applied);
    }

    [Fact]
    public void ADamagedOrSystemValueIsNeverReapplied()
    {
        var (service, actions, settings) = Make();
        settings.Set(DefaultsKey.FanControlResumeConfiguration, """{"curves":[],"manualLevel":100,"mode":"system"}""");
        service.RecoverIfNeeded();
        Assert.Empty(actions.Applied);
    }

    [Fact]
    public void PickingSystemIsNeverUndoneByAResume()
    {
        var (service, actions, settings) = Make();
        settings.Set(DefaultsKey.FanControlMode, "system");
        service.RecoverIfNeeded();
        service.DidWake();
        Assert.Empty(actions.Applied);
    }

    [Fact]
    public void AppliedControlIsKeptOnlyWhileResumeIsOn()
    {
        var (off, _, offSettings) = Make(resume: false, keep: false);
        off.Apply(FanControlConfiguration.Manual(60));
        off.OnApplyReply(FanControlConfiguration.Manual(60), false, FanControlResponse.Success(Cooling(FanControlConfiguration.Manual(60))));
        Assert.Equal("", Stored(offSettings));
        var (on, _, onSettings) = Make(keep: false);
        on.Apply(FanControlConfiguration.Manual(60));
        on.OnApplyReply(FanControlConfiguration.Manual(60), false, FanControlResponse.Success(Cooling(FanControlConfiguration.Manual(60))));
        Assert.Equal(FanControlConfiguration.Manual(60), FanControlConfiguration.DecodeResume(Stored(onSettings)));
    }

    [Fact]
    public void MaxKeepsWhatWasKeptBefore()
    {
        var (service, _, settings) = Make();
        service.Apply(FanControlConfiguration.Maximum);
        service.OnApplyReply(FanControlConfiguration.Maximum, false, FanControlResponse.Success(Cooling(FanControlConfiguration.Maximum)));
        Assert.Equal(Manual, FanControlConfiguration.DecodeResume(Stored(settings)));
    }

    [Fact]
    public void TurningResumeOnKeepsTheRunningControlAndOffForgetsIt()
    {
        var (service, _, settings) = Make(keep: false);
        service.ApplyStatus(FanControlResponse.Success(Cooling(Manual)));
        service.ResumePreferenceDidChange();
        Assert.Equal(Manual, FanControlConfiguration.DecodeResume(Stored(settings)));
        settings.Set(DefaultsKey.FanControlResume, false);
        service.ResumePreferenceDidChange();
        Assert.Equal("", Stored(settings));
    }

    [Fact]
    public void TurningResumeOnWithSystemFansKeepsNothingAndDropsAnOldValue()
    {
        var (service, _, settings) = Make();
        service.ResumePreferenceDidChange();
        Assert.Equal("", Stored(settings));
    }

    [Fact]
    public void ReturningToSystemForgetsAndRestores()
    {
        var (service, actions, settings) = Make();
        service.ReturnToSystem();
        Assert.Equal("", Stored(settings));
        Assert.Equal(1, actions.Restores);
    }

    [Fact]
    public void ApplyingMarksRecoveryAndARestoreClearsIt()
    {
        var (service, _, settings) = Make(keep: false);
        service.Apply(Manual);
        Assert.True(settings.GetBool(DefaultsKey.FanControlRecoveryNeeded));
        Assert.True(service.IsWorking);
        service.OnApplyReply(Manual, false, FanControlResponse.Success(Cooling(Manual)));
        Assert.True(service.Snapshot.IsCooling);
        service.ReturnToSystem();
        service.OnRestoreReply(FanControlResponse.Success(FanControlSnapshot.Empty));
        Assert.False(settings.GetBool(DefaultsKey.FanControlRecoveryNeeded));
        Assert.False(service.Snapshot.IsCooling);
        Assert.Single(service.Snapshot.Fans);
    }

    [Fact]
    public void AFailedApplyRestoresAndKeepsItsReason()
    {
        var (service, actions, _) = Make(resume: false);
        service.Apply(Manual);
        service.OnApplyReply(Manual, false, FanControlResponse.Failure(FanControlErrorCode.UnsupportedHardware));
        Assert.Equal(1, actions.Restores);
        service.OnRestoreReply(FanControlResponse.Success(FanControlSnapshot.Empty));
        Assert.Equal(FanControlErrorCode.UnsupportedHardware, service.Error);
    }

    [Fact]
    public void AnotherOwnersFansAreNotRestored()
    {
        var (service, actions, _) = Make(resume: false);
        service.Apply(Manual);
        service.OnApplyReply(Manual, false, FanControlResponse.Failure(FanControlErrorCode.AlreadyControlled));
        Assert.Equal(0, actions.Restores);
        Assert.Equal(FanControlErrorCode.AlreadyControlled, service.Error);
    }

    [Fact]
    public void AnUnansweredApplyRestores()
    {
        var (service, actions, _) = Make(resume: false);
        service.Apply(Manual);
        service.OnApplyReply(Manual, false, null);
        Assert.Equal(1, actions.Restores);
        Assert.Equal(FanControlErrorCode.HelperUnavailable, service.Error);
    }

    [Fact]
    public void WakingReappliesTheKeptControl()
    {
        var (service, actions, _) = Make();
        service.DidWake();
        Assert.Equal([(Manual, true)], actions.Applied);
        Assert.Equal(0, actions.Restores);
    }

    [Fact]
    public void WithoutResumeWakingStillReturnsAnInterruptedSession()
    {
        var (service, actions, _) = Make(resume: false, recovery: true);
        service.DidWake();
        Assert.Empty(actions.Applied);
        Assert.Equal(1, actions.Restores);
    }

    [Fact]
    public void ARefusedResumeRetriesOnTheScheduleThenGivesUp()
    {
        var (service, actions, _) = Make();
        service.DidWake();
        service.OnApplyReply(Manual, true, null);
        Assert.Equal([FanControlResumePolicy.RetryDelays[0]], actions.Scheduled);
        service.OnRestoreReply(FanControlResponse.Success(FanControlSnapshot.Empty));
        service.RetryResume();
        Assert.Equal([(Manual, true), (Manual, true)], actions.Applied);

        var (all, allActions, _) = Make();
        foreach (var _ in FanControlResumePolicy.RetryDelays) all.ResumeDidFail(FanControlErrorCode.ControlFailed);
        Assert.Equal(FanControlResumePolicy.RetryDelays, allActions.Scheduled);
        Assert.False(all.ResumeFailed);
        all.ResumeDidFail(FanControlErrorCode.ControlFailed);
        Assert.True(all.ResumeFailed);
        all.DidWake();
        Assert.Equal(0, all.ResumeFailures);
        Assert.False(all.ResumeFailed);
        Assert.Equal([(Manual, true)], allActions.Applied);
    }

    [Fact]
    public void WithoutResumeAFailureIsNeverRetried()
    {
        var (service, actions, _) = Make(resume: false, keep: false);
        service.ResumeDidFail(FanControlErrorCode.ControlFailed);
        Assert.Empty(actions.Scheduled);
        Assert.False(service.ResumeFailed);
    }

    [Fact]
    public void ReturningToSystemTurningResumeOffAndSleepingCancelARetry()
    {
        var (a, aActions, _) = Make();
        a.ResumeDidFail(FanControlErrorCode.ControlFailed);
        a.ReturnToSystem();
        a.RetryResume();
        Assert.Empty(aActions.Scheduled);
        Assert.Empty(aActions.Applied);

        var (b, bActions, bSettings) = Make();
        b.ResumeDidFail(FanControlErrorCode.ControlFailed);
        bSettings.Set(DefaultsKey.FanControlResume, false);
        b.ResumePreferenceDidChange();
        Assert.Empty(bActions.Scheduled);

        var (c, cActions, _) = Make();
        c.ResumeDidFail(FanControlErrorCode.ControlFailed);
        c.WillSleep();
        Assert.Empty(cActions.Scheduled);
    }

    [Fact]
    public void ARetryDoesNothingOnceControlIsRunning()
    {
        var (service, actions, _) = Make();
        service.ApplyStatus(FanControlResponse.Success(Cooling(Manual)));
        service.RetryResume();
        Assert.Empty(actions.Applied);
    }

    [Fact]
    public void HeatAndWorkInFlightDeferWithoutSpendingTheBudget()
    {
        var (service, actions, _) = Make();
        actions.ThermalPressure = true;
        for (var i = 0; i < 20; i++) service.RetryResume();
        Assert.Empty(actions.Applied);
        Assert.All(actions.Scheduled, d => Assert.Equal(FanControlResumePolicy.RetryDelays[0], d));
        actions.ThermalPressure = false;
        service.RetryResume();
        Assert.Equal([(Manual, true)], actions.Applied);
        Assert.Equal(0, service.ResumeFailures);
    }

    [Fact]
    public void AWakeUnderHeatDefersEvenTheFirstApply()
    {
        var (service, actions, _) = Make();
        actions.ThermalPressure = true;
        service.DidWake();
        Assert.Empty(actions.Applied);
        Assert.Single(actions.Scheduled);
    }

    [Fact]
    public void SystemThenManualCannotBringBackAnOldCurve()
    {
        var (service, actions, settings) = Make();
        service.ResumeDidFail(FanControlErrorCode.ControlFailed);
        service.ForgetResume();
        settings.Set(DefaultsKey.FanControlMode, "manual");
        service.RetryResume();
        Assert.Equal("", Stored(settings));
        Assert.Empty(actions.Applied);
    }

    [Theory]
    [InlineData(FanControlStopReason.HardwareChanged)]
    [InlineData(FanControlStopReason.TemperatureUnavailable)]
    [InlineData(FanControlStopReason.ThermalPressure)]
    [InlineData(FanControlStopReason.Recovery)]
    [InlineData(FanControlStopReason.AppDisconnected)]
    [InlineData(FanControlStopReason.TimeLimit)]
    [InlineData(null)]
    [InlineData(FanControlStopReason.HeartbeatLost)]
    public void AStoppedSessionResumesOnlyAfterALostHeartbeat(FanControlStopReason? reason)
    {
        var (service, actions, _) = Make();
        service.ApplyStatus(FanControlResponse.Success(Cooling(Manual)));
        var stopped = FanControlResponse.Success(new FanControlSnapshot([Fan], false, reason));
        service.ApplyStatus(stopped);
        service.ApplyStatus(stopped);
        var lost = reason == FanControlStopReason.HeartbeatLost;
        Assert.Equal(lost ? 1 : 0, actions.Scheduled.Count);
        Assert.Equal(!lost, service.ResumeFailed);
    }

    [Fact]
    public void ARefusalThatLostTheHardwareStaysWithTheSystem()
    {
        var (service, actions, _) = Make();
        service.ResumeDidFail(FanControlErrorCode.ControlFailed, FanControlStopReason.HardwareChanged);
        Assert.True(service.ResumeFailed);
        Assert.Empty(actions.Scheduled);
    }

    [Fact]
    public void RemovingTheFeatureForgetsAndGivesTheFansBack()
    {
        var (service, actions, settings) = Make(recovery: true);
        actions.FeatureAvailable = false;
        service.SyncWithPreferences();
        Assert.Equal("", Stored(settings));
        Assert.Equal(1, actions.Restores);
    }
}
