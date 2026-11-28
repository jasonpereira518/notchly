// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the deciding half of upstream Sources/Vorssaint/Services/Cleaner/CleanerScheduler.swift: WHEN the automatic pass runs,
// whether a missed run is caught up soon, what happens when the user is mid-session, and how a pass reacts to the cleaner's phases.
// No timers, no wake or clock observers and no notifications live here; the app owns those and asks these functions what to do.
// Nothing exists while the schedule is off. Windows change: the wake and clock-change triggers are the app's (power resume,
// time zone and system time change events); each of them simply asks PlanNext again.
namespace Notchly.Core.Cleaner;

/// <summary>The stored schedule settings, read from the defaults.</summary>
public sealed record CleanerScheduleSettings(CleanerFrequency Frequency, int Hour, int Minute, int Weekday)
{
    /// <summary>Settings from the raw stored values (an unknown frequency is off; hour, minute and weekday are clamped).</summary>
    public static CleanerScheduleSettings FromRaw(string? frequency, int hour, int minute, int weekday) =>
        new(CleanerFrequencies.Sanitized(frequency), Math.Min(Math.Max(hour, 0), 23), Math.Min(Math.Max(minute, 0), 59),
            Math.Min(Math.Max(weekday, 1), 7));
}

/// <summary>When the next automatic pass fires and whether it is a catch-up of a missed one.</summary>
public sealed record CleanerFirePlan(DateTimeOffset FireAt, bool IsCatchUp);

/// <summary>What a pass does with the cleaner's current phase.</summary>
public enum CleanerPassStep
{
    /// <summary>Keep waiting (scanning or cleaning is still running).</summary>
    Wait,
    /// <summary>The scan pre-checked something: clean exactly that selection, without escalation.</summary>
    Clean,
    /// <summary>The scan found nothing checked: record a run that freed nothing.</summary>
    FinishNothing,
    /// <summary>The clean finished: record its result.</summary>
    FinishWithResult,
    /// <summary>The user or a reset interrupted the pass: stop watching and plan again.</summary>
    Interrupted,
}

/// <summary>What happens when the timer fires.</summary>
public enum CleanerRunStart
{
    /// <summary>The cleaner is idle and no pass is being watched: start the scan.</summary>
    Start,
    /// <summary>The user is in the middle of a manual session: their review wins, try again later.</summary>
    RetryLater,
}

/// <summary>The scheduler's pure decisions.</summary>
public static class CleanerScheduler
{
    /// <summary>A missed run starts this long from now, not the instant the app comes up, so launch stays snappy (120 seconds).</summary>
    public static readonly TimeSpan MissedRunDelay = TimeSpan.FromSeconds(120);

    /// <summary>When the user is mid-session the pass tries again after this long instead of losing the day (10 minutes).</summary>
    public static readonly TimeSpan BusyRetryDelay = TimeSpan.FromSeconds(600);

    /// <summary>Timer tolerance in seconds: one shot a day costs nothing, and a schedule that fires a minute late reads as broken.</summary>
    public const double TimerToleranceSeconds = 5;

    /// <summary>The last automatic run stored as seconds since 1970 (0 means never) as a moment, or null for never.</summary>
    public static DateTimeOffset? LastRunFromStamp(double stamp) =>
        stamp > 0 && stamp < 253_402_300_799 ? DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(stamp * 1000)) : null;

    /// <summary>The stamp to store for a run that ended at this moment.</summary>
    public static double StampFor(DateTimeOffset moment) => moment.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>Whether the schedule is armed at all: a feature that is available and a frequency that is not off.</summary>
    public static bool ShouldArm(CleanerFrequency frequency, bool featureAvailable) =>
        featureAvailable && frequency != CleanerFrequency.Off;

    /// <summary>
    /// The next fire: a catch-up two minutes from now when a run was missed, otherwise the next scheduled moment strictly after
    /// now. Null when the schedule is off.
    /// </summary>
    public static CleanerFirePlan? PlanNext(DateTimeOffset now, double lastRunStamp, CleanerScheduleSettings settings, TimeZoneInfo? zone = null)
    {
        if (settings.Frequency == CleanerFrequency.Off) return null;
        zone ??= TimeZoneInfo.Local;
        var lastRun = LastRunFromStamp(lastRunStamp);
        var lastRunUtc = lastRun?.UtcDateTime;
        if (CleanerSchedule.MissedRun(now.UtcDateTime, lastRunUtc, settings.Frequency, settings.Hour, settings.Minute, settings.Weekday, zone))
            return new CleanerFirePlan(now + MissedRunDelay, true);
        var next = CleanerSchedule.NextFireInstant(now, settings.Frequency, settings.Hour, settings.Minute, settings.Weekday, zone);
        return next is { } fire ? new CleanerFirePlan(fire, false) : null;
    }

    /// <summary>What the timer does: start when the cleaner is idle and no pass is being watched, otherwise retry later.</summary>
    public static CleanerRunStart DecideRunStart(CleanerPhase phase, bool passAlreadyWatched) =>
        phase == CleanerPhase.Idle && !passAlreadyWatched ? CleanerRunStart.Start : CleanerRunStart.RetryLater;

    /// <summary>
    /// How a running pass reacts to a phase change of the cleaner. Only phases after the starting one count: a replayed current
    /// value must not read as "the user interrupted the pass" before the pass even started (the caller skips the first value).
    /// </summary>
    public static CleanerPassStep NextStep(CleanerPhase phase, int selectedCount) => phase switch
    {
        CleanerPhase.Results => selectedCount > 0 ? CleanerPassStep.Clean : CleanerPassStep.FinishNothing,
        CleanerPhase.Done => CleanerPassStep.FinishWithResult,
        CleanerPhase.Idle => CleanerPassStep.Interrupted,
        _ => CleanerPassStep.Wait,
    };
}
