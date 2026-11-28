// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the schedule checks of upstream Tests/UpdateFeatureTests.swift (nextCheckDate, shouldRecheck, CheckFrequency.sanitized),
// of Tests/AppUpdateHandoffTests.swift (the pending hand-off set, driven here without a workspace) and of the notification and
// pruning rules AppUpdateRulesTests.swift drives through the service (fresh findings only, announced ids that are gone drop out).
using Notchly.Core.AppUpdates;
using Xunit;

namespace Notchly.Core.Tests;

public class AppUpdateScheduleTests
{
    private static readonly DateTimeOffset Noon = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    // MARK: Frequency

    [Theory]
    [InlineData("off", CheckFrequency.Off)]
    [InlineData("daily", CheckFrequency.Daily)]
    [InlineData("weekly", CheckFrequency.Weekly)]
    [InlineData("nonsense", CheckFrequency.Off)]
    [InlineData("Daily", CheckFrequency.Off)]
    [InlineData("", CheckFrequency.Off)]
    [InlineData(null, CheckFrequency.Off)]
    public void ADamagedFrequencyFallsBackToOff(string? raw, CheckFrequency expected) =>
        Assert.Equal(expected, CheckFrequencies.Sanitized(raw));

    [Theory]
    [InlineData(CheckFrequency.Off, "off", 0)]
    [InlineData(CheckFrequency.Daily, "daily", 3600 * 24)]
    [InlineData(CheckFrequency.Weekly, "weekly", 7 * 24 * 3600)]
    public void RawStringsAndIntervalsAreUpstreams(CheckFrequency frequency, string raw, double seconds)
    {
        Assert.Equal(raw, frequency.Raw());
        Assert.Equal(seconds, frequency.IntervalSeconds());
        Assert.Equal(TimeSpan.FromSeconds(seconds), frequency.Interval());
        Assert.Equal(frequency, CheckFrequencies.Sanitized(raw));
    }

    [Fact]
    public void TheDelaysAreUpstreams()
    {
        Assert.Equal(TimeSpan.FromSeconds(180), UpdateSchedule.CatchUpDelay);
        Assert.Equal(TimeSpan.FromSeconds(600), UpdateSchedule.StaleAfter);
    }

    // MARK: Next check

    [Fact]
    public void WithTheScheduleOffNothingIsArmed()
    {
        Assert.Null(UpdateSchedule.NextCheckDate(Noon, CheckFrequency.Off, Noon));
        Assert.Null(UpdateSchedule.NextCheckDate(null, CheckFrequency.Off, Noon));
    }

    [Fact]
    public void AScheduleThatNeverRanStartsShortlyAfterLaunch()
    {
        Assert.Equal(Noon.AddSeconds(180), UpdateSchedule.NextCheckDate(null, CheckFrequency.Daily, Noon));
        Assert.Equal(Noon.AddSeconds(180), UpdateSchedule.NextCheckDate(null, CheckFrequency.Weekly, Noon));
    }

    [Fact]
    public void TheNextCheckFollowsTheLastOne()
    {
        Assert.Equal(Noon.AddSeconds(86_400), UpdateSchedule.NextCheckDate(Noon, CheckFrequency.Daily, Noon));
        Assert.Equal(Noon.AddSeconds(7 * 86_400), UpdateSchedule.NextCheckDate(Noon, CheckFrequency.Weekly, Noon));
        Assert.Equal(Noon.AddSeconds(43_200), UpdateSchedule.NextCheckDate(Noon.AddSeconds(-43_200), CheckFrequency.Daily, Noon));
    }

    [Fact]
    public void ACheckMissedWhileThePcWasOffRunsSoonNotInstantly()
    {
        Assert.Equal(Noon.AddSeconds(180), UpdateSchedule.NextCheckDate(Noon.AddSeconds(-200_000), CheckFrequency.Daily, Noon));
        Assert.Equal(Noon.AddSeconds(180), UpdateSchedule.NextCheckDate(Noon.AddSeconds(-86_400), CheckFrequency.Daily, Noon));
    }

    [Fact]
    public void AWeeklyCheckThatIsNotYetDueWaits() =>
        Assert.Equal(Noon.AddSeconds(86_400), UpdateSchedule.NextCheckDate(Noon.AddSeconds(-6 * 86_400), CheckFrequency.Weekly, Noon));

    // MARK: Due

    [Theory]
    [InlineData(CheckFrequency.Off, 1_000_000, false)]
    [InlineData(CheckFrequency.Daily, 86_399, false)]
    [InlineData(CheckFrequency.Daily, 86_400, true)]
    [InlineData(CheckFrequency.Daily, 200_000, true)]
    [InlineData(CheckFrequency.Weekly, 7 * 86_400 - 1, false)]
    [InlineData(CheckFrequency.Weekly, 7 * 86_400, true)]
    [InlineData(CheckFrequency.Daily, 0, false)]
    public void AFullIntervalMakesACheckDue(CheckFrequency frequency, int secondsSinceLast, bool expected) =>
        Assert.Equal(expected, UpdateSchedule.IsDue(Noon.AddSeconds(-secondsSinceLast), frequency, Noon));

    [Fact]
    public void NeverCheckedIsDueUnlessTheScheduleIsOff()
    {
        Assert.True(UpdateSchedule.IsDue(null, CheckFrequency.Daily, Noon));
        Assert.True(UpdateSchedule.IsDue(null, CheckFrequency.Weekly, Noon));
        Assert.False(UpdateSchedule.IsDue(null, CheckFrequency.Off, Noon));
    }

    [Fact]
    public void ALastCheckInTheFutureIsDueNotBlocking() =>
        Assert.True(UpdateSchedule.IsDue(Noon.AddDays(30), CheckFrequency.Daily, Noon));

    // MARK: Stamps

    [Fact]
    public void TheStoredStampIsUnixSeconds()
    {
        Assert.Equal(Noon, UpdateSchedule.FromStamp(1_800_000_000));
        Assert.Equal(1_800_000_000d, UpdateSchedule.ToStamp(Noon));
        Assert.Null(UpdateSchedule.FromStamp(0));
        Assert.Null(UpdateSchedule.FromStamp(-5));
        Assert.Null(UpdateSchedule.FromStamp(double.NaN));
        Assert.Null(UpdateSchedule.FromStamp(1e15));
    }

    // MARK: Opening a surface

    [Fact]
    public void ASessionThatNeverScannedAlwaysScansOnOpening()
    {
        Assert.True(UpdateSchedule.ShouldRecheck(false, false, Noon, Noon));
        Assert.True(UpdateSchedule.ShouldRecheck(false, false, null, Noon));
    }

    [Fact]
    public void ComingBackFromAnInstallerAlwaysReReadsTheList() =>
        Assert.True(UpdateSchedule.ShouldRecheck(true, true, Noon, Noon));

    [Fact]
    public void ReopeningThePanelRightAwayCostsNothing()
    {
        Assert.False(UpdateSchedule.ShouldRecheck(true, false, Noon, Noon.AddSeconds(60)));
        Assert.False(UpdateSchedule.ShouldRecheck(true, false, Noon, Noon.AddSeconds(599)));
    }

    [Fact]
    public void AnOldAnswerIsReadAgain()
    {
        Assert.True(UpdateSchedule.ShouldRecheck(true, false, Noon, Noon.Add(UpdateSchedule.StaleAfter)));
        Assert.True(UpdateSchedule.ShouldRecheck(true, false, Noon, Noon.AddHours(5)));
    }

    [Fact]
    public void NoLastCheckMeansScan() =>
        Assert.True(UpdateSchedule.ShouldRecheck(true, false, null, Noon));

    // MARK: Hand-offs

    [Fact]
    public void AHandOffIsPendingUntilItIsConsumed()
    {
        var handoffs = new UpdateHandoffs();
        Assert.False(handoffs.Pending);
        Assert.False(handoffs.ShouldCheckWhenActivated);
        handoffs.Begin();
        Assert.True(handoffs.Pending);
        Assert.True(handoffs.ShouldCheckWhenActivated);
        Assert.True(handoffs.ConsumeReturn());
        Assert.False(handoffs.ConsumeReturn());
        Assert.False(handoffs.Pending);
    }

    [Fact]
    public void AFailedRequestLeavesNothingPending()
    {
        var handoffs = new UpdateHandoffs();
        var request = handoffs.Begin();
        handoffs.Failed(request);
        Assert.False(handoffs.Pending);
        Assert.False(handoffs.ShouldCheckWhenActivated);
        Assert.False(handoffs.ConsumeReturn());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FailureOfOneRequestCannotEraseTheOtherSuccessfulHandOff(int failedIndex)
    {
        var handoffs = new UpdateHandoffs();
        var requests = new[] { handoffs.Begin(), handoffs.Begin() };
        handoffs.Failed(requests[failedIndex]);
        Assert.True(handoffs.Pending);
        Assert.True(handoffs.ConsumeReturn());
    }

    [Fact]
    public void TwoFailedRequestsLeaveNoPendingHandOff()
    {
        var handoffs = new UpdateHandoffs();
        var first = handoffs.Begin();
        var second = handoffs.Begin();
        handoffs.Failed(second);
        handoffs.Failed(first);
        Assert.False(handoffs.Pending);
        Assert.False(handoffs.ConsumeReturn());
    }

    [Fact]
    public void AReturnMayBeConsumedBeforeTheSystemReplyArrives()
    {
        var handoffs = new UpdateHandoffs();
        var earlier = handoffs.Begin();
        Assert.True(handoffs.ConsumeReturn());
        handoffs.Begin();
        handoffs.Failed(earlier); // a failure from before the return cannot clear the new hand-off
        Assert.True(handoffs.Pending);
        Assert.True(handoffs.ConsumeReturn());
        Assert.False(handoffs.Pending);
    }

    [Fact]
    public void AFailureIsIdempotent()
    {
        var handoffs = new UpdateHandoffs();
        var failing = handoffs.Begin();
        handoffs.Begin();
        handoffs.Failed(failing);
        handoffs.Failed(failing);
        handoffs.Failed(Guid.NewGuid());
        Assert.True(handoffs.Pending);
    }

    [Fact]
    public void EveryRequestGetsItsOwnId()
    {
        var handoffs = new UpdateHandoffs();
        Assert.NotEqual(handoffs.Begin(), handoffs.Begin());
    }

    [Fact]
    public void APendingHandOffForcesARecheckOnActivation()
    {
        var handoffs = new UpdateHandoffs();
        handoffs.Begin();
        Assert.True(UpdateSchedule.ShouldRecheck(true, handoffs.Pending, Noon, Noon.AddSeconds(5)));
        handoffs.ConsumeReturn();
        Assert.False(UpdateSchedule.ShouldRecheck(true, handoffs.Pending, Noon, Noon.AddSeconds(5)));
    }
}

public class AppUpdateNotificationTests
{
    private static UpdateItem Row(string id) =>
        new(UpdateItem.RowId(UpdateSource.PackageManager, id), UpdateSource.PackageManager, id, "1", "2", id);

    private static string Id(string id) => UpdateItem.RowId(UpdateSource.PackageManager, id);

    [Fact]
    public void TheFirstBackgroundCheckAnnouncesEverything()
    {
        var plan = UpdateNotifications.Plan([Row("A.One"), Row("B.Two")], [], automatic: true, notifyEnabled: true);
        Assert.True(plan.Notify);
        Assert.Equal(2, plan.FreshCount);
        Assert.Equal(2, plan.Total);
        Assert.False(plan.IsSingular);
        Assert.Equal([Id("A.One"), Id("B.Two")], plan.NotifiedIds);
    }

    [Fact]
    public void AStubbornPendingUpdateStaysQuietAfterTheFirstNotice()
    {
        var plan = UpdateNotifications.Plan([Row("A.One")], [Id("A.One")], automatic: true, notifyEnabled: true);
        Assert.False(plan.Notify);
        Assert.Equal(0, plan.FreshCount);
        Assert.True(plan.IsSingular);
        Assert.Equal([Id("A.One")], plan.NotifiedIds);
    }

    [Fact]
    public void OnlyTheFreshRowsCountAsNewButAllBecomeAnnounced()
    {
        var plan = UpdateNotifications.Plan([Row("A.One"), Row("B.Two")], [Id("A.One")], automatic: true, notifyEnabled: true);
        Assert.True(plan.Notify);
        Assert.Equal(1, plan.FreshCount);
        Assert.Equal(2, plan.Total);
        Assert.Equal([Id("A.One"), Id("B.Two")], plan.NotifiedIds);
    }

    [Fact]
    public void AManualCheckNeverNotifiesAndAnnouncesNothingNew()
    {
        var plan = UpdateNotifications.Plan([Row("A.One"), Row("B.Two")], [Id("A.One")], automatic: false, notifyEnabled: true);
        Assert.False(plan.Notify);
        Assert.Equal(1, plan.FreshCount);
        Assert.Equal([Id("A.One")], plan.NotifiedIds);
    }

    [Fact]
    public void MutedNotificationsKeepTheRowsFresh()
    {
        var plan = UpdateNotifications.Plan([Row("A.One")], [], automatic: true, notifyEnabled: false);
        Assert.False(plan.Notify);
        Assert.Equal(1, plan.FreshCount);
        Assert.Empty(plan.NotifiedIds);
    }

    [Fact]
    public void AnIdThatIsGoneDropsOutSoALaterUpdateIsAnnouncedAgain()
    {
        var gone = UpdateNotifications.Plan([Row("B.Two")], [Id("A.One"), Id("B.Two")], automatic: false, notifyEnabled: true);
        Assert.Equal([Id("B.Two")], gone.NotifiedIds);
        var again = UpdateNotifications.Plan([Row("A.One")], gone.NotifiedIds, automatic: true, notifyEnabled: true);
        Assert.True(again.Notify);
        Assert.Equal(1, again.FreshCount);
    }

    [Fact]
    public void NothingPendingNotifiesNothingAndClearsTheIds()
    {
        var plan = UpdateNotifications.Plan([], [Id("A.One")], automatic: true, notifyEnabled: true);
        Assert.False(plan.Notify);
        Assert.Equal(0, plan.Total);
        Assert.Empty(plan.NotifiedIds);
    }

    [Fact]
    public void PruneKeepsOnlyPendingIdsSortedAndOnce()
    {
        var pruned = UpdateNotifications.Prune(
            [Id("Z.Zed"), Id("A.One"), Id("Gone.App"), Id("A.One")], [Id("A.One"), Id("Z.Zed"), Id("New.App")]);
        Assert.Equal([Id("A.One"), Id("Z.Zed")], pruned);
    }

    [Fact]
    public void PruneToleratesNothingStored()
    {
        Assert.Empty(UpdateNotifications.Prune(null, [Id("A.One")]));
        Assert.Empty(UpdateNotifications.Prune([], []));
    }

    [Fact]
    public void ASkippedRowNeverNotifies()
    {
        // The rules apply before the plan: a skipped release is not among the visible rows.
        var rows = new[] { Row("A.One"), Row("B.Two") };
        var rule = new UpdateRule("A.One", "One", "2");
        var plan = UpdateNotifications.Plan(UpdateRules.VisibleItems(rows, [rule]), [], automatic: true, notifyEnabled: true);
        Assert.Equal(1, plan.Total);
        Assert.Equal([Id("B.Two")], plan.NotifiedIds);
    }
}
