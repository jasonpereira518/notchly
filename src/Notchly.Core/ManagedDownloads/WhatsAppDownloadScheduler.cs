// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the decisions of upstream Sources/Vorssaint/Services/ManagedDownloads/WhatsAppDownloadScheduler.swift (when the daily pass is
// due, what happens when a scan ends, when to step aside) and of WhatsAppDownloadSupport.nextAutomaticCheck / missedAutomaticCheck.
// Windows changes: the timer, the wake and clock-change observers (NSWorkspace.didWakeNotification, system clock and time zone
// change) and the notification stay in the App, which calls this class when one of them fires. "Nine in the morning" is read on
// the wall clock of a TimeZoneInfo (the machine's by default) instead of Calendar.current.
namespace Notchly.Core.ManagedDownloads;

/// <summary>What the automatic pass does when its scan ends.</summary>
public enum WhatsAppAutomaticResultsAction
{
    /// <summary>The person opened the review while the scan ran: leave their checkboxes alone and try again later.</summary>
    StepAside,
    /// <summary>Select by the unattended rules and move the selection to the Recycle Bin.</summary>
    Clean,
    /// <summary>Nothing is eligible: record the pass as done without cleaning.</summary>
    CompleteWithoutCleaning,
}

/// <summary>The daily WhatsApp cleanup's schedule.</summary>
public static class WhatsAppDownloadScheduler
{
    /// <summary>The hour of the daily pass (local time).</summary>
    public const int AutomaticHour = 9;

    /// <summary>How long after a missed pass is noticed the catch-up pass runs, in seconds.</summary>
    public const double MissedPassDelaySeconds = 120;

    /// <summary>How long the pass steps aside when the person or the organizer is busy, in seconds.</summary>
    public const double BusyRetrySeconds = 600;

    /// <summary>The timer tolerance in seconds.</summary>
    public const double TimerToleranceSeconds = 10;

    /// <summary>
    /// Whether the scheduler should run at all: the feature must be available and on, the automation on and Downloads access
    /// confirmed. When any is off nothing stays alive.
    /// </summary>
    public static bool ShouldRun(bool featureAvailable, bool downloadsEnabled, bool automaticEnabled, bool accessConfirmed) =>
        featureAvailable && downloadsEnabled && automaticEnabled && accessConfirmed;

    /// <summary>
    /// Whether the automation's start date must be written now: it has never been set (zero or less) and "include existing" is off.
    /// From then on only files downloaded after it are cleaned.
    /// </summary>
    public static bool NeedsAutomaticStartDate(double storedStartStamp, bool includeExisting) => storedStartStamp <= 0 && !includeExisting;

    /// <summary>The next 09:00 strictly after the given moment, on the wall clock of the zone. A 09:00 that does not exist that day moves to the next valid time.</summary>
    public static DateTimeOffset NextAutomaticCheck(DateTimeOffset after, TimeZoneInfo? zone = null)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(after, tz);
        for (var dayOffset = 0; dayOffset < 3; dayOffset++)
        {
            var candidate = AtNine(local.Date.AddDays(dayOffset), tz);
            if (candidate > after) return candidate;
        }
        return AtNine(local.Date.AddDays(3), tz);
    }

    /// <summary>
    /// Whether today's 09:00 pass was missed: it is 09:00 or later now, and the last pass was before today's 09:00. No last pass
    /// means no (turning the automation on never causes an immediate surprise run).
    /// </summary>
    public static bool MissedAutomaticCheck(DateTimeOffset now, DateTimeOffset? lastRun, TimeZoneInfo? zone = null)
    {
        if (lastRun is null) return false;
        var tz = zone ?? TimeZoneInfo.Local;
        var today = AtNine(TimeZoneInfo.ConvertTime(now, tz).Date, tz);
        return now >= today && lastRun.Value < today;
    }

    /// <summary>The last pass's time from its stored seconds since 1970 (zero or less means never ran).</summary>
    public static DateTimeOffset? LastRunFromStamp(double stamp) =>
        stamp > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(stamp * 1000)) : null;

    /// <summary>When the next pass fires: two minutes from now when today's was missed, otherwise the next 09:00.</summary>
    public static DateTimeOffset NextFire(DateTimeOffset now, DateTimeOffset? lastRun, TimeZoneInfo? zone = null) =>
        MissedAutomaticCheck(now, lastRun, zone) ? now.AddSeconds(MissedPassDelaySeconds) : NextAutomaticCheck(now, zone);

    /// <summary>
    /// Whether a pass may start now: none already in flight, the organizer idle, the cleaner neither scanning nor cleaning, and the
    /// person not looking at its results. Otherwise it tries again in ten minutes.
    /// </summary>
    public static bool CanStartAutomaticRun(bool runInFlight, bool organizerBusy, WhatsAppManagerPhase managerPhase, bool reviewVisible) =>
        !runInFlight && !organizerBusy && !managerPhase.IsBusy && !(managerPhase.Kind == WhatsAppManagerPhaseKind.Results && reviewVisible);

    /// <summary>The moment to try again after stepping aside.</summary>
    public static DateTimeOffset RetryTime(DateTimeOffset now) => now.AddSeconds(BusyRetrySeconds);

    /// <summary>
    /// What to do when the pass's scan reaches the results: step aside if the review is open; otherwise clean when the unattended rules
    /// cover something, else complete without cleaning.
    /// </summary>
    public static WhatsAppAutomaticResultsAction ActionAfterScan(IEnumerable<WhatsAppCandidate> candidates, bool reviewVisible)
    {
        if (reviewVisible) return WhatsAppAutomaticResultsAction.StepAside;
        return WhatsAppCandidates.AutomaticEligibleCount(candidates) > 0
            ? WhatsAppAutomaticResultsAction.Clean
            : WhatsAppAutomaticResultsAction.CompleteWithoutCleaning;
    }

    /// <summary>
    /// How the pass ends for a phase it observes: the totals of a finished cleanup (with a notification), or a failed scan (one
    /// failure, no notification), or null for a phase that is not an end.
    /// </summary>
    public static (int Moved, long Bytes, int Failed, bool Notify)? FinishOf(WhatsAppManagerPhase phase) => phase.Kind switch
    {
        WhatsAppManagerPhaseKind.Done => (phase.Moved, phase.Bytes, phase.Failed, true),
        WhatsAppManagerPhaseKind.Failed => (0, 0L, 1, false),
        _ => null,
    };

    /// <summary>Whether a finished pass posts its notification: only when it is a normal end and notifications are on.</summary>
    public static bool ShouldNotify(bool notifyOfEnd, bool notifySetting) => notifyOfEnd && notifySetting;

    private static DateTimeOffset AtNine(DateTime day, TimeZoneInfo zone)
    {
        var wall = DateTime.SpecifyKind(day.Date.AddHours(AutomaticHour), DateTimeKind.Unspecified);
        // A wall time that falls in a clock change gap does not exist: take the first valid time after it (matchingPolicy nextTime).
        if (zone.IsInvalidTime(wall))
        {
            var step = wall;
            while (zone.IsInvalidTime(step)) step = step.AddMinutes(1);
            wall = step;
        }
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }
}
