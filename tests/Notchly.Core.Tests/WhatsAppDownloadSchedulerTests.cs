// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the nextAutomaticCheck and missedAutomaticCheck checks of upstream Tests/AppManagementFeatureTests.swift ("the hidden daily
// WhatsApp check targets nine in the morning", "missed WhatsApp checks recover after nine without a first-enable surprise") over
// WhatsAppDownloadScheduler, plus the decisions of WhatsAppDownloadScheduler.swift: when the pass runs, steps aside or ends.
using Notchly.Core.ManagedDownloads;
using Xunit;

namespace Notchly.Core.Tests;

public class WhatsAppDownloadSchedulerTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    // The upstream tests' scheduleDate(day, hour, minute): July 2026.
    private static DateTimeOffset Date(int day, int hour, int minute, int second = 0, int month = 7) =>
        new(2026, month, day, hour, minute, second, TimeSpan.Zero);

    // MARK: Next check

    [Fact]
    public void TheDailyCheckTargetsNineInTheMorning()
    {
        Assert.Equal(Date(20, 9, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 8, 0), Utc));
        Assert.Equal(Date(21, 9, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 10, 0), Utc));
    }

    [Fact]
    public void TheNextCheckIsStrictlyAfterTheGivenMoment()
    {
        Assert.Equal(Date(20, 9, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 8, 59, 59), Utc));
        Assert.Equal(Date(21, 9, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 9, 0), Utc));
        Assert.Equal(Date(21, 9, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 9, 0, 1), Utc));
        Assert.Equal(Date(20, 9, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 0, 0), Utc));
        Assert.Equal(Date(21, 9, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 23, 59, 59), Utc));
    }

    [Fact]
    public void TheNextCheckRollsOverMonthAndYearEnds()
    {
        Assert.Equal(new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(31, 10, 0), Utc));
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.Zero),
            WhatsAppDownloadScheduler.NextAutomaticCheck(new DateTimeOffset(2026, 12, 31, 9, 30, 0, TimeSpan.Zero), Utc));
        Assert.Equal(new DateTimeOffset(2028, 2, 29, 9, 0, 0, TimeSpan.Zero),
            WhatsAppDownloadScheduler.NextAutomaticCheck(new DateTimeOffset(2028, 2, 28, 12, 0, 0, TimeSpan.Zero), Utc));
    }

    [Fact]
    public void NineIsReadOnTheWallClockOfTheZone()
    {
        var indiaStyle = TimeZoneInfo.CreateCustomTimeZone("plus530", new TimeSpan(5, 30, 0), "plus530", "plus530");
        // 9:00 at +05:30 is 03:30 UTC.
        Assert.Equal(Date(20, 3, 30), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 3, 0), indiaStyle));
        Assert.Equal(Date(21, 3, 30), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 4, 0), indiaStyle));
        var minusFive = TimeZoneInfo.CreateCustomTimeZone("minus5", TimeSpan.FromHours(-5), "minus5", "minus5");
        Assert.Equal(Date(20, 14, 0), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(20, 13, 0), minusFive));
    }

    [Fact]
    public void NineStaysNineAcrossAClockChange()
    {
        var eastern = EasternZone();
        if (eastern is null) return;
        // The clocks go forward on 2026-03-08: 9:00 is 14:00 UTC on the 7th and 13:00 UTC on the 8th.
        var saturday = new DateTimeOffset(2026, 3, 7, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 13, 0, 0, TimeSpan.Zero), WhatsAppDownloadScheduler.NextAutomaticCheck(saturday, eastern));
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 14, 0, 0, TimeSpan.Zero),
            WhatsAppDownloadScheduler.NextAutomaticCheck(new DateTimeOffset(2026, 3, 7, 13, 0, 0, TimeSpan.Zero), eastern));
    }

    [Fact]
    public void ANineThatDoesNotExistMovesToTheNextValidTime()
    {
        // A zone whose clocks jump from 09:00 to 10:00 on 20 July: 09:00 that day does not exist.
        var start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 9, 0, 0), 7, 20);
        var end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 12, 0, 0), 7, 21);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1), start, end);
        var zone = TimeZoneInfo.CreateCustomTimeZone("gap", TimeSpan.Zero, "gap", "gap", "gapdst", [rule]);
        Assert.True(zone.IsInvalidTime(new DateTime(2026, 7, 20, 9, 30, 0)));
        // 10:00 local is 09:00 UTC (UTC+1 after the jump).
        Assert.Equal(new DateTimeOffset(2026, 7, 20, 9, 0, 0, TimeSpan.Zero), WhatsAppDownloadScheduler.NextAutomaticCheck(Date(19, 12, 0), zone));
    }

    private static TimeZoneInfo? EasternZone()
    {
        foreach (var id in new[] { "Eastern Standard Time", "America/New_York" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
        }
        return null;
    }

    // MARK: Missed check

    [Fact]
    public void AMissedCheckIsRecoveredAfterNine() =>
        Assert.True(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), Date(19, 9, 0), Utc));

    [Fact]
    public void NothingIsMissedBeforeNine() =>
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 8, 0), Date(19, 9, 0), Utc));

    [Fact]
    public void TurningTheAutomationOnNeverCausesAnImmediateRun() =>
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), null, Utc));

    [Fact]
    public void ADayAlreadyCoveredByTodaysPassIsNotMissed()
    {
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), Date(20, 9, 0), Utc));
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), Date(20, 9, 30), Utc));
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), Date(20, 11, 59), Utc));
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), Date(21, 0, 0), Utc));
    }

    [Fact]
    public void ThePassOfOneSecondBeforeNineWasNotTodays() =>
        Assert.True(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), Date(20, 8, 59, 59), Utc));

    [Fact]
    public void ExactlyNineCountsAsPastNine()
    {
        Assert.True(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 9, 0), Date(19, 12, 0), Utc));
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 8, 59, 59), Date(19, 12, 0), Utc));
    }

    [Fact]
    public void ALongGapIsStillOneMissedCheck() =>
        Assert.True(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(20, 12, 0), Date(1, 9, 0), Utc));

    [Fact]
    public void TheMissedCheckUsesTheZonesToday()
    {
        var plusTen = TimeZoneInfo.CreateCustomTimeZone("plus10", TimeSpan.FromHours(10), "plus10", "plus10");
        // 22:30 UTC on the 19th is 08:30 on the 20th at +10: before nine there.
        Assert.False(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(19, 22, 30), Date(18, 23, 0), plusTen));
        // 23:30 UTC is 09:30 there, and the last pass (09:00 UTC on the 19th = 19:00 there) was before 09:00 on the 20th.
        Assert.True(WhatsAppDownloadScheduler.MissedAutomaticCheck(Date(19, 23, 30), Date(19, 9, 0), plusTen));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(-1e9)]
    public void ANonPositiveStoredStampMeansItNeverRan(double stamp) => Assert.Null(WhatsAppDownloadScheduler.LastRunFromStamp(stamp));

    [Fact]
    public void AStoredStampIsSecondsSince1970() =>
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), WhatsAppDownloadScheduler.LastRunFromStamp(1_700_000_000));

    // MARK: Next fire

    [Fact]
    public void AMissedPassFiresTwoMinutesFromNow()
    {
        var now = Date(20, 12, 0);
        Assert.Equal(now.AddSeconds(120), WhatsAppDownloadScheduler.NextFire(now, Date(19, 9, 0), Utc));
    }

    [Fact]
    public void WithNothingMissedThePassWaitsForTheNextNine()
    {
        Assert.Equal(Date(21, 9, 0), WhatsAppDownloadScheduler.NextFire(Date(20, 12, 0), Date(20, 9, 1), Utc));
        Assert.Equal(Date(20, 9, 0), WhatsAppDownloadScheduler.NextFire(Date(20, 8, 0), Date(19, 9, 0), Utc));
        Assert.Equal(Date(21, 9, 0), WhatsAppDownloadScheduler.NextFire(Date(20, 12, 0), null, Utc));
    }

    // MARK: Whether to run

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, false)]
    public void NothingStaysAliveUnlessEverySwitchIsOn(bool available, bool enabled, bool automatic, bool access, bool expected) =>
        Assert.Equal(expected, WhatsAppDownloadScheduler.ShouldRun(available, enabled, automatic, access));

    [Theory]
    [InlineData(0.0, false, true)]
    [InlineData(-3.0, false, true)]
    [InlineData(0.0, true, false)]
    [InlineData(1_700_000_000.0, false, false)]
    [InlineData(1_700_000_000.0, true, false)]
    public void TheStartDateIsWrittenOnlyOnceAndNotWhenExistingFilesAreIncluded(double stored, bool includeExisting, bool expected) =>
        Assert.Equal(expected, WhatsAppDownloadScheduler.NeedsAutomaticStartDate(stored, includeExisting));

    // MARK: Stepping aside

    [Fact]
    public void AnIdleSetupMayRun() =>
        Assert.True(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.Idle, false));

    [Fact]
    public void APassAlreadyInFlightBlocksANewOne() =>
        Assert.False(WhatsAppDownloadScheduler.CanStartAutomaticRun(true, false, WhatsAppManagerPhase.Idle, false));

    [Fact]
    public void ABusyOrganizerBlocksTheRun() =>
        Assert.False(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, true, WhatsAppManagerPhase.Idle, false));

    [Fact]
    public void AScanningOrCleaningCleanerBlocksTheRun()
    {
        Assert.False(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.Scanning, false));
        Assert.False(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.Cleaning, false));
    }

    [Fact]
    public void OnlyAnOpenReviewOfResultsBlocksTheRun()
    {
        Assert.False(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.Results, true));
        Assert.True(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.Results, false));
        Assert.True(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.Done(1, 2, 0), true));
        Assert.True(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.Idle, true));
        Assert.True(WhatsAppDownloadScheduler.CanStartAutomaticRun(false, false, WhatsAppManagerPhase.FailedScan, true));
    }

    [Fact]
    public void ASteppedAsidePassTriesAgainInTenMinutes()
    {
        var now = Date(20, 12, 0);
        Assert.Equal(now.AddMinutes(10), WhatsAppDownloadScheduler.RetryTime(now));
        Assert.Equal(600, WhatsAppDownloadScheduler.BusyRetrySeconds);
    }

    // MARK: When the scan ends

    private static WhatsAppCandidate Candidate(bool automatic, bool excluded = false, string id = "1:1") =>
        new(id, @"C:\D\a.jpg", 10, Date(1, 0, 0), Date(1, 0, 0), WhatsAppDownloadCategory.Image, @"C:\D", false, false, true, automatic, excluded, false);

    [Fact]
    public void AnOpenReviewMakesTheAutomaticPassStepAsideEvenWhenFilesAreEligible() =>
        Assert.Equal(WhatsAppAutomaticResultsAction.StepAside, WhatsAppDownloadScheduler.ActionAfterScan([Candidate(true)], true));

    [Fact]
    public void EligibleFilesAreCleanedWhenNobodyIsReviewing() =>
        Assert.Equal(WhatsAppAutomaticResultsAction.Clean, WhatsAppDownloadScheduler.ActionAfterScan([Candidate(false), Candidate(true, id: "1:2")], false));

    [Fact]
    public void NothingEligibleCompletesTheRunWithoutCleaning()
    {
        Assert.Equal(WhatsAppAutomaticResultsAction.CompleteWithoutCleaning, WhatsAppDownloadScheduler.ActionAfterScan([], false));
        Assert.Equal(WhatsAppAutomaticResultsAction.CompleteWithoutCleaning, WhatsAppDownloadScheduler.ActionAfterScan([Candidate(false)], false));
    }

    [Fact]
    public void AnExcludedFileIsNeverWhatMakesAPassClean() =>
        Assert.Equal(WhatsAppAutomaticResultsAction.CompleteWithoutCleaning, WhatsAppDownloadScheduler.ActionAfterScan([Candidate(true, excluded: true)], false));

    [Fact]
    public void AFinishedCleanupEndsThePassWithItsCountsAndANotification()
    {
        var finish = WhatsAppDownloadScheduler.FinishOf(WhatsAppManagerPhase.Done(3, 4_000_000_000L, 1));
        Assert.Equal((3, 4_000_000_000L, 1, true), finish);
    }

    [Fact]
    public void AFailedScanEndsThePassAsOneFailureWithoutANotification() =>
        Assert.Equal((0, 0L, 1, false), WhatsAppDownloadScheduler.FinishOf(WhatsAppManagerPhase.FailedScan));

    [Fact]
    public void OtherPhasesAreNotTheEndOfAPass()
    {
        Assert.Null(WhatsAppDownloadScheduler.FinishOf(WhatsAppManagerPhase.Idle));
        Assert.Null(WhatsAppDownloadScheduler.FinishOf(WhatsAppManagerPhase.Scanning));
        Assert.Null(WhatsAppDownloadScheduler.FinishOf(WhatsAppManagerPhase.Results));
        Assert.Null(WhatsAppDownloadScheduler.FinishOf(WhatsAppManagerPhase.Cleaning));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ANotificationNeedsANormalEndAndTheSettingOn(bool normalEnd, bool setting, bool expected) =>
        Assert.Equal(expected, WhatsAppDownloadScheduler.ShouldNotify(normalEnd, setting));

    [Fact]
    public void TheScheduleConstantsAreUpstreams()
    {
        Assert.Equal(9, WhatsAppDownloadScheduler.AutomaticHour);
        Assert.Equal(120, WhatsAppDownloadScheduler.MissedPassDelaySeconds);
        Assert.Equal(10, WhatsAppDownloadScheduler.TimerToleranceSeconds);
        Assert.Equal(2, WhatsAppOrganizerPlanner.DebounceSeconds);
        Assert.Equal(60, WhatsAppOrganizerPlanner.BusyRetrySeconds);
        Assert.Equal(300, WhatsAppOrganizerPlanner.ManagerBusyRetrySeconds);
        Assert.Equal(5_000, WhatsAppOrganizerRecords.MaximumRecords);
        Assert.Equal(20, WhatsAppOrganizerRecords.MaximumUndoTransactions);
    }
}
