// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Cleaner/CleanerSchedule.swift: when the automatic cleanup runs, as pure calendar
// math kept away from the timer. Windows changes: DateTime and TimeZoneInfo replace Date and Calendar. A DateTime of kind Utc is
// an instant; any other kind is the wall clock of the zone (default: the machine's). The weekday keeps the calendar convention
// 1 = Sunday ... 7 = Saturday. Calendar.nextDate(matchingPolicy: .nextTime) becomes this: a local time that does not exist (the
// spring-forward gap) moves forward to the first valid time (02:30 becomes 03:00); a local time that happens twice (the fall-back
// hour) fires at its first occurrence, and the repeat is not a second fire. NextFireDate is strictly after the given moment in real
// time, not only on the clock face.
namespace Notchly.Core.Cleaner;

/// <summary>How often the automatic cleanup runs.</summary>
public enum CleanerFrequency
{
    /// <summary>Never.</summary>
    Off,
    /// <summary>Every day at the chosen time.</summary>
    Daily,
    /// <summary>Every week on the chosen day and time.</summary>
    Weekly,
}

/// <summary>Raw-string handling of <see cref="CleanerFrequency"/> (the stored settings value).</summary>
public static class CleanerFrequencies
{
    /// <summary>The stored string: "off", "daily" or "weekly".</summary>
    public static string ToRaw(this CleanerFrequency frequency) => frequency switch
    {
        CleanerFrequency.Daily => "daily",
        CleanerFrequency.Weekly => "weekly",
        _ => "off",
    };

    /// <summary>The frequency for a stored string; anything unknown is off (upstream Frequency.sanitized).</summary>
    public static CleanerFrequency Sanitized(string? raw) => raw switch
    {
        "daily" => CleanerFrequency.Daily,
        "weekly" => CleanerFrequency.Weekly,
        _ => CleanerFrequency.Off,
    };

    /// <summary>Every choice, in picker order.</summary>
    public static readonly IReadOnlyList<CleanerFrequency> All = [CleanerFrequency.Off, CleanerFrequency.Daily, CleanerFrequency.Weekly];
}

/// <summary>When the automatic cleanup fires.</summary>
public static class CleanerSchedule
{
    /// <summary>1 for Sunday, the weekday number the settings store.</summary>
    public const int Sunday = 1;

    /// <summary>7 for Saturday.</summary>
    public const int Saturday = 7;

    /// <summary>The weekday number (1 = Sunday ... 7 = Saturday) of a date.</summary>
    public static int WeekdayNumber(DateTime date) => (int)date.DayOfWeek + 1;

    /// <summary>
    /// The next moment the cleanup should fire strictly after <paramref name="after"/>, as wall clock time in the zone. Weekly runs use
    /// <paramref name="weekday"/>; daily runs ignore it. Off never fires. Hour and minute are clamped to 0..23 and 0..59, the weekday to 1..7.
    /// </summary>
    public static DateTime? NextFireDate(DateTime after, CleanerFrequency frequency, int hour, int minute, int weekday, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        return NextFireInstant(ToInstant(after, zone, firstOccurrence: false), frequency, hour, minute, weekday, zone)?.DateTime;
    }

    /// <summary>The same moment as <see cref="NextFireDate"/> with its UTC offset, which is what a timer needs.</summary>
    public static DateTimeOffset? NextFireInstant(DateTimeOffset after, CleanerFrequency frequency, int hour, int minute, int weekday, TimeZoneInfo? zone = null)
    {
        if (frequency == CleanerFrequency.Off) return null;
        zone ??= TimeZoneInfo.Local;
        var h = Math.Min(Math.Max(hour, 0), 23);
        var m = Math.Min(Math.Max(minute, 0), 59);
        var day = Math.Min(Math.Max(weekday, 1), 7);
        var startDay = TimeZoneInfo.ConvertTime(after, zone).Date;
        // Two weeks of days always contains the answer, even across a gap or a repeated hour.
        for (var i = 0; i < 15; i++)
        {
            var date = startDay.AddDays(i);
            if (frequency == CleanerFrequency.Weekly && WeekdayNumber(date) != day) continue;
            var instant = ToInstant(date.AddHours(h).AddMinutes(m), zone, firstOccurrence: true);
            if (instant > after) return instant;
        }
        return null;
    }

    /// <summary>
    /// A wall clock time or UTC time as an instant. A time inside the spring-forward gap moves forward to the first valid time; an
    /// ambiguous time is its first occurrence when <paramref name="firstOccurrence"/>, otherwise the standard-time one.
    /// </summary>
    public static DateTimeOffset ToInstant(DateTime value, TimeZoneInfo zone, bool firstOccurrence)
    {
        if (value.Kind == DateTimeKind.Utc) return new DateTimeOffset(value, TimeSpan.Zero);
        if (value.Kind == DateTimeKind.Local && zone.Equals(TimeZoneInfo.Local) && !zone.IsInvalidTime(DateTime.SpecifyKind(value, DateTimeKind.Unspecified)))
            return new DateTimeOffset(value);
        var wall = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(wall)) wall = wall.AddMinutes(1);
        TimeSpan offset;
        if (firstOccurrence && zone.IsAmbiguousTime(wall)) offset = zone.GetAmbiguousTimeOffsets(wall).Max();
        else offset = zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }

    // MARK: Twelve hour clock

    /// <summary>Twelve hour clock to 24 hour: 12 AM is 0 and 12 PM is 12, because midnight and noon trip everyone up.</summary>
    public static int Hour24(int hour12, bool isPM)
    {
        var clamped = Math.Min(Math.Max(hour12, 1), 12);
        return (clamped % 12) + (isPM ? 12 : 0);
    }

    /// <summary>A 24 hour clock hour split into the twelve hour pickers: 0 is 12 AM, 12 is 12 PM.</summary>
    public static (int Hour12, bool IsPM) Hour12Components(int hour24)
    {
        var clamped = Math.Min(Math.Max(hour24, 0), 23);
        var hour12 = clamped % 12 == 0 ? 12 : clamped % 12;
        return (hour12, clamped >= 12);
    }

    // MARK: Missed runs

    /// <summary>
    /// Whether a scheduled run was missed while the PC was off or asleep: the fire that followed the last run is already in the past.
    /// Never ran before means no catch-up (the schedule starts counting from now, with no surprise clean on the very first enable).
    /// </summary>
    public static bool MissedRun(DateTime now, DateTime? lastRun, CleanerFrequency frequency, int hour, int minute, int weekday, TimeZoneInfo? zone = null)
    {
        if (frequency == CleanerFrequency.Off) return false;
        if (lastRun is null) return false;
        zone ??= TimeZoneInfo.Local;
        var due = NextFireInstant(ToInstant(lastRun.Value, zone, firstOccurrence: false), frequency, hour, minute, weekday, zone);
        return due is { } d && d <= ToInstant(now, zone, firstOccurrence: false);
    }
}
