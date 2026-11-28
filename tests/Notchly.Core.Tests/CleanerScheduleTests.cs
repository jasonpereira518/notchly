// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the cleaner-schedule checks of upstream Tests/AppManagementFeatureTests.swift (nextFireDate, missedRun, hour24 and hour12
// conversions, with upstream's July 2026 dates in UTC) plus the Windows cases: midnight and noon, the strictly-after rule, a weekly time
// earlier today, week and year wrap, the clamps, the spring-forward gap (a local time that does not exist moves forward), the repeated
// fall-back hour, a missed run after a long sleep, and the scheduler's WHEN decisions (catch-up delay, busy retry, phase reactions).
using Notchly.Core.Cleaner;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class CleanerScheduleTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");

    // Upstream's scheduleDate: 2026-07-<day> at hour:minute. 2026-07-09 is a Thursday.
    private static DateTime July(int day, int hour, int minute, int second = 0) => new(2026, 7, day, hour, minute, second);

    private static DateTime? Next(DateTime after, CleanerFrequency f, int hour, int minute, int weekday, TimeZoneInfo? zone = null) =>
        CleanerSchedule.NextFireDate(after, f, hour, minute, weekday, zone ?? Utc);

    // MARK: Frequency

    [Theory]
    [InlineData("off", CleanerFrequency.Off)]
    [InlineData("daily", CleanerFrequency.Daily)]
    [InlineData("weekly", CleanerFrequency.Weekly)]
    [InlineData("DAILY", CleanerFrequency.Off)]
    [InlineData("hourly", CleanerFrequency.Off)]
    [InlineData("", CleanerFrequency.Off)]
    [InlineData(null, CleanerFrequency.Off)]
    public void AStoredFrequencyIsSanitizedAndUnknownMeansOff(string? raw, CleanerFrequency expected) =>
        Assert.Equal(expected, CleanerFrequencies.Sanitized(raw));

    [Fact]
    public void TheRawStringsRoundTrip()
    {
        Assert.Equal(["off", "daily", "weekly"], CleanerFrequencies.All.Select(f => f.ToRaw()));
        Assert.All(CleanerFrequencies.All, f => Assert.Equal(f, CleanerFrequencies.Sanitized(f.ToRaw())));
    }

    [Fact]
    public void TheScheduleDefaultsAreOffAndNineOnMondays()
    {
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        var settings = CleanerScheduleSettings.FromRaw(store.GetString(DefaultsKey.CleanerScheduleFrequency),
            store.GetInt(DefaultsKey.CleanerScheduleHour), store.GetInt(DefaultsKey.CleanerScheduleMinute),
            store.GetInt(DefaultsKey.CleanerScheduleWeekday));
        Assert.Equal(new CleanerScheduleSettings(CleanerFrequency.Off, 9, 0, 2), settings);
    }

    // MARK: nextFireDate (upstream numbers)

    [Fact]
    public void ADailyScheduleStillDueTodayFiresToday() =>
        Assert.Equal(July(9, 9, 0), Next(July(9, 8, 0), CleanerFrequency.Daily, 9, 0, 2));

    [Fact]
    public void ADailyScheduleAlreadyPastFiresTomorrow() =>
        Assert.Equal(July(10, 9, 0), Next(July(9, 10, 0), CleanerFrequency.Daily, 9, 0, 2));

    [Fact]
    public void AWeeklyMondayScheduleQueriedOnThursdayFiresNextMonday() =>
        Assert.Equal(July(13, 9, 0), Next(July(9, 10, 0), CleanerFrequency.Weekly, 9, 0, 2));

    [Fact]
    public void AnOffScheduleNeverFires()
    {
        Assert.Null(Next(July(9, 10, 0), CleanerFrequency.Off, 9, 0, 2));
        Assert.Null(CleanerSchedule.NextFireInstant(DateTimeOffset.UtcNow, CleanerFrequency.Off, 9, 0, 2, Utc));
    }

    // MARK: nextFireDate (Windows cases)

    [Fact]
    public void TheNextFireIsStrictlyAfterTheGivenMoment()
    {
        Assert.Equal(July(10, 9, 0), Next(July(9, 9, 0), CleanerFrequency.Daily, 9, 0, 2));
        Assert.Equal(July(9, 9, 0), Next(July(9, 8, 59, 59), CleanerFrequency.Daily, 9, 0, 2));
        Assert.Equal(July(9, 9, 0), Next(July(9, 8, 59, 59).AddTicks(9_999_999), CleanerFrequency.Daily, 9, 0, 2));
        Assert.Equal(July(10, 9, 0), Next(July(9, 9, 0).AddTicks(1), CleanerFrequency.Daily, 9, 0, 2));
    }

    [Fact]
    public void MidnightAndNoonFireOnTheRightDay()
    {
        Assert.Equal(July(10, 0, 0), Next(July(9, 0, 0), CleanerFrequency.Daily, 0, 0, 2));
        Assert.Equal(July(9, 0, 0), Next(July(8, 23, 59, 59), CleanerFrequency.Daily, 0, 0, 2));
        Assert.Equal(July(9, 12, 0), Next(July(9, 11, 59), CleanerFrequency.Daily, 12, 0, 2));
        Assert.Equal(July(10, 12, 0), Next(July(9, 12, 0), CleanerFrequency.Daily, 12, 0, 2));
        Assert.Equal(July(9, 23, 59), Next(July(9, 0, 0), CleanerFrequency.Daily, 23, 59, 2));
    }

    [Fact]
    public void AWeeklyTimeEarlierTodayWaitsAWeekAndALaterOneFiresToday()
    {
        // Thursday is 5.
        Assert.Equal(July(16, 9, 0), Next(July(9, 10, 0), CleanerFrequency.Weekly, 9, 0, 5));
        Assert.Equal(July(9, 9, 0), Next(July(9, 8, 0), CleanerFrequency.Weekly, 9, 0, 5));
        Assert.Equal(July(16, 9, 0), Next(July(9, 9, 0), CleanerFrequency.Weekly, 9, 0, 5));
    }

    [Theory]
    [InlineData(1, 12)] // Sunday after Saturday noon
    [InlineData(2, 13)]
    [InlineData(3, 14)]
    [InlineData(4, 15)]
    [InlineData(5, 16)]
    [InlineData(6, 17)]
    [InlineData(7, 18)] // Saturday: not today, a week from now
    public void EveryWeekdayIsNumberedFromSundayAndWrapsAWeek(int weekday, int day) =>
        Assert.Equal(July(day, 23, 30), Next(July(11, 23, 45), CleanerFrequency.Weekly, 23, 30, weekday));

    [Fact]
    public void TheWeekdayNumberingIsSundayFirst()
    {
        Assert.Equal(1, CleanerSchedule.WeekdayNumber(July(12, 0, 0)));
        Assert.Equal(2, CleanerSchedule.WeekdayNumber(July(13, 0, 0)));
        Assert.Equal(7, CleanerSchedule.WeekdayNumber(July(11, 0, 0)));
        Assert.Equal(CleanerSchedule.Sunday, 1);
        Assert.Equal(CleanerSchedule.Saturday, 7);
    }

    [Fact]
    public void AWeeklyScheduleWrapsTheMonthAndTheYear()
    {
        Assert.Equal(new DateTime(2027, 1, 3, 9, 0, 0), Next(new DateTime(2026, 12, 30, 12, 0, 0), CleanerFrequency.Weekly, 9, 0, 1));
        Assert.Equal(new DateTime(2026, 8, 3, 9, 0, 0), Next(new DateTime(2026, 7, 30, 12, 0, 0), CleanerFrequency.Weekly, 9, 0, 2));
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0), Next(new DateTime(2026, 12, 31, 12, 0, 0), CleanerFrequency.Daily, 0, 0, 2));
    }

    [Fact]
    public void ALeapDayIsAnOrdinaryDay() =>
        Assert.Equal(new DateTime(2028, 2, 29, 9, 0, 0), Next(new DateTime(2028, 2, 28, 10, 0, 0), CleanerFrequency.Daily, 9, 0, 2));

    [Theory]
    [InlineData(99, -5, 0, 23, 0, 1)]
    [InlineData(-4, 75, 9, 0, 59, 7)]
    [InlineData(9, 0, 0, 9, 0, 1)]
    public void HourMinuteAndWeekdayAreClamped(int hour, int minute, int weekday, int clampedHour, int clampedMinute, int clampedWeekday)
    {
        var raw = Next(July(9, 0, 0), CleanerFrequency.Weekly, hour, minute, weekday);
        var clamped = Next(July(9, 0, 0), CleanerFrequency.Weekly, clampedHour, clampedMinute, clampedWeekday);
        Assert.Equal(clamped, raw);
        var settings = CleanerScheduleSettings.FromRaw("weekly", hour, minute, weekday);
        Assert.Equal((clampedHour, clampedMinute, clampedWeekday), (settings.Hour, settings.Minute, settings.Weekday));
    }

    [Fact]
    public void ADailyScheduleIgnoresTheWeekday()
    {
        Assert.Equal(Next(July(9, 10, 0), CleanerFrequency.Daily, 9, 0, 1), Next(July(9, 10, 0), CleanerFrequency.Daily, 9, 0, 7));
    }

    [Fact]
    public void AUtcMomentIsConvertedToTheZonesWallClock()
    {
        // 2026-07-09 12:00 UTC is 08:00 in New York (daylight time): today's 09:00 is still ahead.
        var after = new DateTime(2026, 7, 9, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(July(9, 9, 0), Next(after, CleanerFrequency.Daily, 9, 0, 2, Eastern));
        Assert.Equal(July(10, 9, 0), Next(after, CleanerFrequency.Daily, 9, 0, 2, Utc));
    }

    // MARK: DST

    [Fact]
    public void ALocalTimeInTheSpringForwardGapMovesForwardToTheFirstValidTime()
    {
        // New York, 2026-03-08: 02:00 jumps to 03:00, so 02:30 does not exist.
        var after = new DateTime(2026, 3, 8, 0, 30, 0);
        var fire = CleanerSchedule.NextFireInstant(new DateTimeOffset(after, TimeSpan.FromHours(-5)), CleanerFrequency.Daily, 2, 30, 2, Eastern);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 3, 0, 0, TimeSpan.FromHours(-4)), fire);
        Assert.Equal(new DateTime(2026, 3, 8, 3, 0, 0), Next(after, CleanerFrequency.Daily, 2, 30, 2, Eastern));
    }

    [Fact]
    public void TheDayAfterTheGapFiresAtTheNormalTime()
    {
        var fire = CleanerSchedule.NextFireInstant(new DateTimeOffset(2026, 3, 8, 3, 0, 0, TimeSpan.FromHours(-4)),
            CleanerFrequency.Daily, 2, 30, 2, Eastern);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 2, 30, 0, TimeSpan.FromHours(-4)), fire);
    }

    [Fact]
    public void TheGapAppliesToAWeeklySchedulesToo()
    {
        // Sunday (1) at 02:30; the Sunday of the change is 2026-03-08.
        Assert.Equal(new DateTime(2026, 3, 8, 3, 0, 0), Next(new DateTime(2026, 3, 1, 12, 0, 0), CleanerFrequency.Weekly, 2, 30, 1, Eastern));
        Assert.Equal(new DateTime(2026, 3, 8, 3, 0, 0), Next(new DateTime(2026, 3, 7, 12, 0, 0), CleanerFrequency.Weekly, 2, 30, 1, Eastern));
    }

    [Fact]
    public void ATimeJustAfterTheGapIsNotMoved() =>
        Assert.Equal(new DateTime(2026, 3, 8, 3, 15, 0), Next(new DateTime(2026, 3, 8, 0, 0, 0), CleanerFrequency.Daily, 3, 15, 2, Eastern));

    [Fact]
    public void TheGapRuleHoldsInAnotherZone()
    {
        // Berlin, 2026-03-29: 02:00 jumps to 03:00.
        Assert.Equal(new DateTime(2026, 3, 29, 3, 0, 0), Next(new DateTime(2026, 3, 29, 0, 0, 0), CleanerFrequency.Daily, 2, 30, 2, Berlin));
        // 02:00 itself does not exist either, and the day after fires at its own 02:30.
        Assert.Equal(new DateTime(2026, 3, 29, 3, 0, 0), Next(new DateTime(2026, 3, 28, 12, 0, 0), CleanerFrequency.Daily, 2, 0, 2, Berlin));
        Assert.Equal(new DateTime(2026, 3, 30, 2, 30, 0), Next(new DateTime(2026, 3, 29, 3, 0, 0), CleanerFrequency.Daily, 2, 30, 2, Berlin));
    }

    [Fact]
    public void AUtcMomentBeforeTheGapIsHandledAsAnInstant()
    {
        // 05:30 UTC is 00:30 New York standard time on the morning of the change.
        var after = new DateTime(2026, 3, 8, 5, 30, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 3, 8, 3, 0, 0), Next(after, CleanerFrequency.Daily, 2, 30, 2, Eastern));
    }

    [Fact]
    public void ARepeatedFallBackHourFiresAtItsFirstOccurrenceOnly()
    {
        // New York, 2026-11-01: 01:00-02:00 happens twice. 01:30 daylight is 05:30 UTC, 01:30 standard is 06:30 UTC.
        var first = CleanerSchedule.NextFireInstant(new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.FromHours(-4)),
            CleanerFrequency.Daily, 1, 30, 2, Eastern);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 1, 30, 0, TimeSpan.FromHours(-4)), first);
        var second = CleanerSchedule.NextFireInstant(first!.Value, CleanerFrequency.Daily, 1, 30, 2, Eastern);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 1, 30, 0, TimeSpan.FromHours(-5)), second);
    }

    [Fact]
    public void TheNextFireIsAlwaysLaterThanTheMomentItWasAskedFromEvenAcrossTheChange()
    {
        var moment = new DateTimeOffset(2026, 3, 7, 0, 0, 0, TimeSpan.FromHours(-5));
        for (var i = 0; i < 6; i++)
        {
            var next = CleanerSchedule.NextFireInstant(moment, CleanerFrequency.Daily, 2, 30, 2, Eastern)!.Value;
            Assert.True(next > moment);
            Assert.True(next - moment <= TimeSpan.FromHours(25));
            moment = next;
        }
    }

    [Fact]
    public void ALocalKindMomentOnTheMachineZoneUsesTheRealOffset()
    {
        var now = DateTime.Now;
        var fire = CleanerSchedule.NextFireInstant(new DateTimeOffset(now), CleanerFrequency.Daily, 9, 0, 2);
        Assert.NotNull(fire);
        Assert.True(fire > new DateTimeOffset(now));
        Assert.True(fire - new DateTimeOffset(now) <= TimeSpan.FromHours(25));
    }

    // MARK: Twelve hour clock

    [Fact]
    public void TwelveHourPicksMapToTheRightClockHoursMidnightAndNoonIncluded()
    {
        Assert.Equal(0, CleanerSchedule.Hour24(12, false));
        Assert.Equal(12, CleanerSchedule.Hour24(12, true));
        Assert.Equal(13, CleanerSchedule.Hour24(1, true));
        Assert.Equal(11, CleanerSchedule.Hour24(11, false));
        Assert.Equal(23, CleanerSchedule.Hour24(11, true));
        Assert.Equal(1, CleanerSchedule.Hour24(1, false));
    }

    [Fact]
    public void TwelveHourPicksAreClamped()
    {
        Assert.Equal(1, CleanerSchedule.Hour24(0, false));
        Assert.Equal(1, CleanerSchedule.Hour24(-9, false));
        Assert.Equal(0, CleanerSchedule.Hour24(99, false));
        Assert.Equal(12, CleanerSchedule.Hour24(99, true));
    }

    [Fact]
    public void ClockHoursSplitBackIntoTheTwelveHourPickers()
    {
        Assert.Equal((12, false), CleanerSchedule.Hour12Components(0));
        Assert.Equal((12, true), CleanerSchedule.Hour12Components(12));
        Assert.Equal((6, true), CleanerSchedule.Hour12Components(18));
        Assert.Equal((9, false), CleanerSchedule.Hour12Components(9));
        Assert.Equal((11, true), CleanerSchedule.Hour12Components(23));
        Assert.Equal((12, false), CleanerSchedule.Hour12Components(-3));
        Assert.Equal((11, true), CleanerSchedule.Hour12Components(40));
    }

    [Fact]
    public void EveryHourOfTheDayRoundTripsThroughTheTwelveHourPickers()
    {
        for (var hour = 0; hour <= 23; hour++)
        {
            var (hour12, isPM) = CleanerSchedule.Hour12Components(hour);
            Assert.Equal(hour, CleanerSchedule.Hour24(hour12, isPM));
        }
    }

    // MARK: missedRun (upstream numbers)

    private static bool Missed(DateTime now, DateTime? lastRun, CleanerFrequency f, int hour = 9, int minute = 0, int weekday = 2, TimeZoneInfo? zone = null) =>
        CleanerSchedule.MissedRun(now, lastRun, f, hour, minute, weekday, zone ?? Utc);

    [Fact]
    public void AFireThatPassedWhileThePcWasOffCountsAsMissed() =>
        Assert.True(Missed(July(9, 10, 0), July(8, 9, 30), CleanerFrequency.Daily));

    [Fact]
    public void ARunThatAlreadyHappenedTodayIsNotMissed() =>
        Assert.False(Missed(July(9, 10, 0), July(9, 9, 30), CleanerFrequency.Daily));

    [Fact]
    public void EnablingTheScheduleNeverTriggersASurpriseFirstRun() =>
        Assert.False(Missed(July(9, 10, 0), null, CleanerFrequency.Daily));

    // MARK: missedRun (Windows cases)

    [Fact]
    public void AnOffScheduleNeverMissesARun() =>
        Assert.False(Missed(July(9, 10, 0), July(1, 9, 0), CleanerFrequency.Off));

    [Fact]
    public void AMissedRunAfterALongSleepIsCaught()
    {
        Assert.True(Missed(July(9, 10, 0), July(6, 9, 0, 30), CleanerFrequency.Daily));
        Assert.True(Missed(July(31, 8, 0), July(1, 9, 5), CleanerFrequency.Weekly));
        Assert.True(Missed(new DateTime(2027, 1, 5, 8, 0, 0), July(1, 9, 5), CleanerFrequency.Daily));
    }

    [Fact]
    public void ARunJustAfterTheFireIsMissedOnlyWhenTheNextFirePassed()
    {
        Assert.False(Missed(July(9, 9, 5), July(9, 9, 0, 30), CleanerFrequency.Daily));
        Assert.False(Missed(July(10, 8, 59), July(9, 9, 0, 30), CleanerFrequency.Daily));
        Assert.True(Missed(July(10, 9, 0), July(9, 9, 0, 30), CleanerFrequency.Daily));
        Assert.True(Missed(July(10, 9, 1), July(9, 9, 0, 30), CleanerFrequency.Daily));
    }

    [Fact]
    public void AWeeklyRunIsMissedOnlyOnceTheNextWeekdayFirePassed()
    {
        // Last ran Monday 2026-07-06 09:05; the next Monday fire is 07-13 09:00.
        Assert.False(Missed(July(12, 23, 0), July(6, 9, 5), CleanerFrequency.Weekly));
        Assert.True(Missed(July(13, 9, 0), July(6, 9, 5), CleanerFrequency.Weekly));
        Assert.True(Missed(July(13, 9, 1), July(6, 9, 5), CleanerFrequency.Weekly));
    }

    [Fact]
    public void AMissedRunIsFoundAcrossTheSpringForwardGap()
    {
        var eastern = Eastern;
        var lastRun = new DateTime(2026, 3, 7, 2, 30, 0, DateTimeKind.Utc).AddHours(5); // 02:30 EST on the 7th
        Assert.False(Missed(new DateTime(2026, 3, 8, 6, 59, 59, DateTimeKind.Utc), lastRun, CleanerFrequency.Daily, 2, 30, 2, eastern));
        Assert.True(Missed(new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc), lastRun, CleanerFrequency.Daily, 2, 30, 2, eastern));
    }

    // MARK: Scheduler decisions (scheduleNext)

    private static DateTimeOffset At(int day, int hour, int minute, int second = 0) => new(2026, 7, day, hour, minute, second, TimeSpan.Zero);

    private static readonly CleanerScheduleSettings DailyNine = new(CleanerFrequency.Daily, 9, 0, 2);

    [Fact]
    public void AMissedRunIsCaughtUpTwoMinutesFromNowNotInstantly()
    {
        var plan = CleanerScheduler.PlanNext(At(9, 10, 0), CleanerScheduler.StampFor(At(8, 9, 30)), DailyNine, Utc);
        Assert.Equal(new CleanerFirePlan(At(9, 10, 2), true), plan);
        Assert.Equal(TimeSpan.FromSeconds(120), CleanerScheduler.MissedRunDelay);
    }

    [Fact]
    public void WithoutAMissedRunTheNextScheduledMomentIsUsed()
    {
        var plan = CleanerScheduler.PlanNext(At(9, 10, 0), CleanerScheduler.StampFor(At(9, 9, 30)), DailyNine, Utc);
        Assert.Equal(new CleanerFirePlan(At(10, 9, 0), false), plan);
    }

    [Fact]
    public void ANeverRunScheduleStartsCountingFromNow()
    {
        var plan = CleanerScheduler.PlanNext(At(9, 10, 0), 0, DailyNine, Utc);
        Assert.Equal(new CleanerFirePlan(At(10, 9, 0), false), plan);
    }

    [Fact]
    public void AnOffScheduleHasNoPlan() =>
        Assert.Null(CleanerScheduler.PlanNext(At(9, 10, 0), 0, new CleanerScheduleSettings(CleanerFrequency.Off, 9, 0, 2), Utc));

    [Fact]
    public void AWeeklyPlanUsesTheWeekday()
    {
        var plan = CleanerScheduler.PlanNext(At(9, 10, 0), 0, new CleanerScheduleSettings(CleanerFrequency.Weekly, 9, 0, 2), Utc);
        Assert.Equal(new CleanerFirePlan(At(13, 9, 0), false), plan);
    }

    [Fact]
    public void AMissedRunAfterALongSleepIsPlannedAsACatchUp()
    {
        var plan = CleanerScheduler.PlanNext(At(20, 7, 0), CleanerScheduler.StampFor(At(1, 9, 5)), DailyNine, Utc);
        Assert.True(plan!.IsCatchUp);
        Assert.Equal(At(20, 7, 2), plan.FireAt);
    }

    [Theory]
    [InlineData(0.0, false)]
    [InlineData(-5.0, false)]
    [InlineData(double.NaN, false)]
    [InlineData(1e15, false)]
    [InlineData(1_783_000_000.0, true)]
    public void TheStoredStampIsAMomentOnlyWhenPositive(double stamp, bool isMoment) =>
        Assert.Equal(isMoment, CleanerScheduler.LastRunFromStamp(stamp) is not null);

    [Fact]
    public void TheStampRoundTripsAMoment()
    {
        var moment = At(9, 10, 0, 30);
        Assert.Equal(moment, CleanerScheduler.LastRunFromStamp(CleanerScheduler.StampFor(moment)));
        Assert.Equal(1_783_591_230.0, CleanerScheduler.StampFor(At(9, 10, 0, 30)));
    }

    [Theory]
    [InlineData(CleanerFrequency.Daily, true, true)]
    [InlineData(CleanerFrequency.Weekly, true, true)]
    [InlineData(CleanerFrequency.Off, true, false)]
    [InlineData(CleanerFrequency.Daily, false, false)]
    public void TheScheduleIsArmedOnlyForAnAvailableFeatureAndAFrequency(CleanerFrequency f, bool available, bool armed) =>
        Assert.Equal(armed, CleanerScheduler.ShouldArm(f, available));

    [Fact]
    public void ABusyCleanerOrAWatchedPassRetriesInTenMinutes()
    {
        Assert.Equal(CleanerRunStart.Start, CleanerScheduler.DecideRunStart(CleanerPhase.Idle, false));
        Assert.Equal(CleanerRunStart.RetryLater, CleanerScheduler.DecideRunStart(CleanerPhase.Results, false));
        Assert.Equal(CleanerRunStart.RetryLater, CleanerScheduler.DecideRunStart(CleanerPhase.Scanning, false));
        Assert.Equal(CleanerRunStart.RetryLater, CleanerScheduler.DecideRunStart(CleanerPhase.Idle, true));
        Assert.Equal(TimeSpan.FromSeconds(600), CleanerScheduler.BusyRetryDelay);
        Assert.Equal(5, CleanerScheduler.TimerToleranceSeconds);
    }

    [Theory]
    [InlineData(CleanerPhase.Results, 3, CleanerPassStep.Clean)]
    [InlineData(CleanerPhase.Results, 0, CleanerPassStep.FinishNothing)]
    [InlineData(CleanerPhase.Done, 0, CleanerPassStep.FinishWithResult)]
    [InlineData(CleanerPhase.Idle, 0, CleanerPassStep.Interrupted)]
    [InlineData(CleanerPhase.Scanning, 0, CleanerPassStep.Wait)]
    [InlineData(CleanerPhase.Cleaning, 5, CleanerPassStep.Wait)]
    public void APassReactsToEachPhaseTheCleanerReports(CleanerPhase phase, int selected, CleanerPassStep expected) =>
        Assert.Equal(expected, CleanerScheduler.NextStep(phase, selected));
}
