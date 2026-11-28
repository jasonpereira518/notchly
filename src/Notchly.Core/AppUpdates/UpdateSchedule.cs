// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the schedule half of upstream Sources/Vorssaint/Services/AppUpdates/AppUpdatesSupport.swift (CheckFrequency, catchUpDelay,
// staleAfter, shouldRecheck, nextCheckDate) and of the notification and hand-off bookkeeping in AppUpdatesService.swift
// (announcedIDs/saveAnnouncedIDs and the fresh-findings rule of finishCheck, applyRules' pruning, handOff,
// consumeUpdateHandoffReturn, applicationBecameActive), which Tests/AppUpdateHandoffTests.swift and AppUpdateRulesTests.swift drive.
// Windows changes: dates are DateTimeOffset (the stored last check stays Unix seconds, as upstream's double), and IsDue is new: the
// background timer asks "is a check due now" instead of arming a one-shot, so a check missed while the PC was off or asleep is due
// the moment it is asked; an unreadable last-check stamp in the future counts as due rather than blocking checks until then.
// The handoff set holds a Guid per request exactly as upstream, so a failed request cannot erase another one that succeeded.
using Notchly.Core.Capture;

namespace Notchly.Core.AppUpdates;

/// <summary>How often the background check runs. Raw values are what appUpdatesCheckFrequency stores.</summary>
public enum CheckFrequency { Off, Daily, Weekly }

/// <summary>Raw values and intervals for <see cref="CheckFrequency"/>.</summary>
public static class CheckFrequencies
{
    /// <summary>"off", "daily" or "weekly".</summary>
    public static string Raw(this CheckFrequency frequency) => EnumRaw.Of(frequency);

    /// <summary>A stored frequency; anything unknown or missing (a damaged preference) is off.</summary>
    public static CheckFrequency Sanitized(string? raw) => EnumRaw.Parse<CheckFrequency>(raw) ?? CheckFrequency.Off;

    /// <summary>Seconds between checks: 0 for off, 3600*24 for daily, 7*24*3600 for weekly.</summary>
    public static double IntervalSeconds(this CheckFrequency frequency) => frequency switch
    {
        CheckFrequency.Daily => 24d * 60 * 60,
        CheckFrequency.Weekly => 7d * 24 * 60 * 60,
        _ => 0,
    };

    /// <summary>The same interval as a span.</summary>
    public static TimeSpan Interval(this CheckFrequency frequency) => TimeSpan.FromSeconds(frequency.IntervalSeconds());
}

/// <summary>When checks run: the background schedule and when opening a surface scans again.</summary>
public static class UpdateSchedule
{
    /// <summary>
    /// A check that came due while the PC was asleep or off runs this long after launch instead of the instant the app comes up, so
    /// starting the app never waits on the package manager (upstream catchUpDelay, 180 seconds).
    /// </summary>
    public static readonly TimeSpan CatchUpDelay = TimeSpan.FromSeconds(180);

    /// <summary>
    /// How old a finished check can be before a surface opening again is worth a fresh scan: short enough that coming back from an
    /// installer shows the truth, long enough that flipping between panel and settings does not run winget over and over (10 minutes).
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether opening a surface should scan again: after a hand-off, after nothing was scanned in this process (or there is no last
    /// check), and once the last answer is at least <see cref="StaleAfter"/> old.
    /// </summary>
    public static bool ShouldRecheck(bool hasCheckedThisSession, bool handoffPending, DateTimeOffset? lastCheck, DateTimeOffset now)
    {
        if (handoffPending) return true;
        if (!hasCheckedThisSession || lastCheck is not { } last) return true;
        return now - last >= StaleAfter;
    }

    /// <summary>
    /// When the next background check should run; null when the schedule is off. Never run: shortly after launch. Last run long ago
    /// (due already): shortly after now, not instantly. Otherwise the last check plus the interval.
    /// </summary>
    public static DateTimeOffset? NextCheckDate(DateTimeOffset? lastCheck, CheckFrequency frequency, DateTimeOffset now)
    {
        if (frequency == CheckFrequency.Off) return null;
        if (lastCheck is not { } last) return now + CatchUpDelay;
        var due = last + frequency.Interval();
        return due <= now ? now + CatchUpDelay : due;
    }

    /// <summary>
    /// Whether a background check is due at <paramref name="now"/>: never when off, always when none ever ran, else when a full
    /// interval has passed. A last check in the future cannot be a real one and is due.
    /// </summary>
    public static bool IsDue(DateTimeOffset? lastCheck, CheckFrequency frequency, DateTimeOffset now)
    {
        if (frequency == CheckFrequency.Off) return false;
        if (lastCheck is not { } last) return true;
        if (last > now) return true;
        return now - last >= frequency.Interval();
    }

    /// <summary>The stored last-check stamp (Unix seconds, 0 for never) as a date; null for never or a stamp that is not positive.</summary>
    public static DateTimeOffset? FromStamp(double stamp) =>
        stamp > 0 && stamp < 253_402_300_799d ? DateTimeOffset.FromUnixTimeSeconds((long)stamp) : null;

    /// <summary>A date as the stamp stored in appUpdatesLastCheck, in Unix seconds.</summary>
    public static double ToStamp(DateTimeOffset date) => date.ToUnixTimeSeconds();
}

/// <summary>What a finished check should tell the person.</summary>
/// <param name="Notify">Post a notification now.</param>
/// <param name="FreshCount">Rows that were not announced before.</param>
/// <param name="Total">All visible rows (a single one is worded differently).</param>
/// <param name="NotifiedIds">The ids to store as announced, sorted.</param>
public sealed record NotificationPlan(bool Notify, int FreshCount, int Total, IReadOnlyList<string> NotifiedIds)
{
    /// <summary>Whether the notification text is the one-update wording.</summary>
    public bool IsSingular => Total == 1;
}

/// <summary>
/// Which findings a background check speaks up about. Only the background pass notifies, and only about rows the person has not been
/// told about yet, so a PC with one stubborn pending update stays quiet after the first notice; an id that is gone drops out, so an
/// app that updates and then falls behind again is announced again.
/// </summary>
public static class UpdateNotifications
{
    /// <summary>The stored ids that are still pending, sorted ordinally (what is saved after the rules or the list change).</summary>
    public static IReadOnlyList<string> Prune(IEnumerable<string>? notified, IEnumerable<string> currentIds)
    {
        var current = currentIds.ToHashSet();
        return (notified ?? Array.Empty<string>()).Where(current.Contains).Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The decision after a scan. Fresh rows are the visible ones not in the stored ids (which are first pruned to what is still
    /// pending). It notifies when the check was a background one, notifications are on and there is a fresh row; then every visible
    /// id counts as announced. In every other case only the pruned ids are kept, so a manual scan or a muted check announces nothing.
    /// </summary>
    public static NotificationPlan Plan(IEnumerable<UpdateItem> visibleItems, IEnumerable<string>? notified, bool automatic, bool notifyEnabled)
    {
        var items = visibleItems.ToList();
        var ids = items.Select(item => item.Id).ToList();
        var announced = Prune(notified, ids);
        var announcedSet = announced.ToHashSet();
        var fresh = items.Count(item => !announcedSet.Contains(item.Id));
        var notify = automatic && notifyEnabled && fresh > 0;
        IReadOnlyList<string> keep = notify ? ids.Distinct().Order(StringComparer.Ordinal).ToList() : announced;
        return new NotificationPlan(notify, fresh, items.Count, keep);
    }
}

/// <summary>
/// The requests that sent the person elsewhere (the store, an installer) to finish an update, so the list is about to be wrong until
/// it is read again. Each request has its own id: a failed one is forgotten without erasing another that succeeded.
/// </summary>
public sealed class UpdateHandoffs
{
    private readonly object _gate = new();
    private readonly HashSet<Guid> _pending = [];

    /// <summary>Whether the person is away finishing an update.</summary>
    public bool Pending
    {
        get { lock (_gate) return _pending.Count > 0; }
    }

    /// <summary>Records that a hand-off was started (before the system confirms it opened) and returns its id.</summary>
    public Guid Begin()
    {
        var request = Guid.NewGuid();
        lock (_gate) _pending.Add(request);
        return request;
    }

    /// <summary>The system could not open that request: forget it. Others stay; an id already forgotten is ignored.</summary>
    public void Failed(Guid request)
    {
        lock (_gate) _pending.Remove(request);
    }

    /// <summary>
    /// True once while the app should reopen the window the hand-off left behind; reading it clears every pending request, so the
    /// window is restored once. May be read before the system's reply arrives.
    /// </summary>
    public bool ConsumeReturn()
    {
        lock (_gate)
        {
            if (_pending.Count == 0) return false;
            _pending.Clear();
            return true;
        }
    }

    /// <summary>The app came back to the front: only a pending hand-off makes that worth a re-read of the list.</summary>
    public bool ShouldCheckWhenActivated => Pending;
}
