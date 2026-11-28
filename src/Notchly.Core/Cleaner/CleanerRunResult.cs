// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the result bookkeeping of upstream JunkCleaner.cleanSelected (the freed and failed tallies of Phase.done(freed:failed:)),
// of CleanerScheduler.finishRun and notifyIfWanted, and of the Cleaner card's lastRunLine in UI/Cleaner/CleanerView.swift, as pure
// functions. The sentences are upstream's English strings with the Windows nouns: sent to the Recycle Bin (upstream: Trash),
// "your PC" (upstream: "your Mac"); sizes are written with DownloadSupport.FormatBytes ("5 bytes", "48.2 MB"), which replaces
// ByteCountFormatter. Per-category tallies are new: upstream only kept the two totals.
using Notchly.Core.Downloads;

namespace Notchly.Core.Cleaner;

/// <summary>What one category contributed to a run.</summary>
/// <param name="Category">The category.</param>
/// <param name="Cleaned">Items moved away.</param>
/// <param name="Failed">Items that could not be moved and stayed in place.</param>
/// <param name="FreedBytes">Bytes the cleaned items took.</param>
public sealed record CleanerCategoryTally(CleanerCategory Category, int Cleaned, int Failed, long FreedBytes);

/// <summary>The outcome of a clean (upstream Phase.done(freed:failed:)).</summary>
/// <param name="FreedBytes">Bytes freed.</param>
/// <param name="Failed">Items left in place.</param>
/// <param name="Categories">Per-category tallies, in category order, only for categories that saw an item.</param>
public sealed record CleanerRunResult(long FreedBytes, int Failed, IReadOnlyList<CleanerCategoryTally> Categories)
{
    /// <summary>A run that did nothing.</summary>
    public static readonly CleanerRunResult Empty = new(0, 0, []);

    /// <summary>A run with only the two totals (a scheduled pass that found nothing, or a stored last run).</summary>
    public static CleanerRunResult Of(long freedBytes, int failed) => new(Math.Max(0, freedBytes), Math.Max(0, failed), []);

    /// <summary>How many items were moved away.</summary>
    public int Cleaned => Categories.Sum(c => c.Cleaned);

    /// <summary>Whether nothing was freed and nothing failed.</summary>
    public bool IsEmpty => FreedBytes == 0 && Failed == 0;

    /// <summary>The tally of one category, or null when it saw no item.</summary>
    public CleanerCategoryTally? Tally(CleanerCategory category) => Categories.FirstOrDefault(c => c.Category == category);
}

/// <summary>Builds a <see cref="CleanerRunResult"/> while a clean runs.</summary>
public sealed class CleanerRunTally
{
    private readonly Dictionary<CleanerCategory, (int Cleaned, int Failed, long Freed)> _byCategory = new();
    private long _freed;
    private int _failed;

    /// <summary>An item was moved away and its size freed.</summary>
    public void RecordFreed(CleanerCategory category, long size)
    {
        var bytes = Math.Max(0, size);
        _freed += bytes;
        var t = Get(category);
        _byCategory[category] = (t.Cleaned + 1, t.Failed, t.Freed + bytes);
    }

    /// <summary>Items stayed in place.</summary>
    public void RecordFailed(CleanerCategory category, int count = 1)
    {
        if (count <= 0) return;
        _failed += count;
        var t = Get(category);
        _byCategory[category] = (t.Cleaned, t.Failed + count, t.Freed);
    }

    /// <summary>
    /// What an unattended pass does with the items the plain move refused (usually a protected or locked location): nobody can answer an
    /// elevation prompt, so they stay put and count as failed (upstream: Finder's administrator prompt).
    /// </summary>
    public void SettleUnattended(IEnumerable<CleanerItem> stubborn)
    {
        foreach (var item in stubborn) RecordFailed(item.Category);
    }

    /// <summary>
    /// What an attended pass does with the refused items: those the removal guard no longer accepts count as failed, the rest are
    /// retried through the elevated route, and each of those still on disk afterwards counts as failed while the others freed their size.
    /// </summary>
    public void SettleEscalated(IEnumerable<CleanerItem> stubborn, Func<CleanerItem, bool> stillSafe, Func<CleanerItem, bool> stillExists)
    {
        foreach (var item in stubborn)
        {
            if (!stillSafe(item)) RecordFailed(item.Category);
            else if (stillExists(item)) RecordFailed(item.Category);
            else RecordFreed(item.Category, item.Size);
        }
    }

    /// <summary>The result so far.</summary>
    public CleanerRunResult Build() => new(_freed, _failed,
        _byCategory.OrderBy(p => (int)p.Key)
            .Select(p => new CleanerCategoryTally(p.Key, p.Value.Cleaned, p.Value.Failed, p.Value.Freed)).ToList());

    private (int Cleaned, int Failed, long Freed) Get(CleanerCategory category) =>
        _byCategory.TryGetValue(category, out var t) ? t : (0, 0, 0L);
}

/// <summary>The order and gates of one clean.</summary>
public static class CleanerCleanPlan
{
    /// <summary>
    /// The items to clean, Recycle Bin first. Emptying the bin MUST come first: the row means the bin as it was scanned, and running it
    /// after the moves would silently wipe the very items this clean just made recoverable.
    /// </summary>
    public static IReadOnlyList<CleanerItem> OrderForCleaning(IEnumerable<CleanerItem> chosen)
    {
        var list = chosen.ToList();
        return list.Where(i => i.Category == CleanerCategory.RecycleBin)
            .Concat(list.Where(i => i.Category != CleanerCategory.RecycleBin)).ToList();
    }

    /// <summary>
    /// Whether the selection needs the installed-packages list: only the leftovers guard reads it, so a clean without leftover rows must
    /// not pay for building it.
    /// </summary>
    public static bool NeedsInstalledOwners(IEnumerable<CleanerItem> chosen) => chosen.Any(i => i.Category == CleanerCategory.Leftovers);
}

/// <summary>The last automatic run as the settings store it (CleanerLastAutoRun, CleanerLastAutoFreed, CleanerLastAutoFailed).</summary>
/// <param name="Stamp">Seconds since 1970 (0 means never).</param>
/// <param name="Freed">Bytes freed by that run.</param>
/// <param name="Failed">Items it left in place.</param>
public sealed record CleanerLastRun(double Stamp, long Freed, int Failed)
{
    /// <summary>Never ran.</summary>
    public static readonly CleanerLastRun Never = new(0, 0, 0);

    /// <summary>The record for a run that ended at <paramref name="finishedAt"/> (upstream finishRun).</summary>
    public static CleanerLastRun For(DateTimeOffset finishedAt, long freed, int failed) =>
        new(CleanerScheduler.StampFor(finishedAt), Math.Max(0, freed), Math.Max(0, failed));
}

/// <summary>The words of the automatic cleanup's notification and its last-run line.</summary>
public static class CleanerResultText
{
    /// <summary>The notification title (upstream cleanerScheduleTitle).</summary>
    public const string ScheduleTitle = "Automatic cleanup";

    /// <summary>The note when nothing was found (cleanerNothingFound).</summary>
    public const string NothingFound = "Nothing to clean. Your PC is tidy.";

    /// <summary>What an unattended pass left behind (uninstallerSomeFailed).</summary>
    public const string SomeFailed = "Some items couldn’t be moved to the Recycle Bin.";

    /// <summary>"5 MB freed and sent to the Recycle Bin." (cleanerAutoNotificationFormat).</summary>
    public static string FreedSentence(long freed, Func<long, string>? formatBytes = null) =>
        $"{(formatBytes ?? DownloadSupport.FormatBytes)(freed)} freed and sent to the Recycle Bin.";

    /// <summary>
    /// The notification body: the freed sentence when something was freed, then what stayed behind, and the nothing-found line when
    /// both are zero, so even a run that found nothing posts and a fresh schedule gives proof of life on its first pass.
    /// </summary>
    public static string NotificationBody(long freed, int failed, Func<long, string>? formatBytes = null)
    {
        var sentences = new List<string>();
        if (freed > 0) sentences.Add(FreedSentence(freed, formatBytes));
        // An unattended pass never escalates, so what it left behind has to be said or a deferred find reads like one that was never there.
        if (failed > 0) sentences.Add(SomeFailed);
        if (sentences.Count == 0) sentences.Add(NothingFound);
        return string.Join(" ", sentences);
    }

    /// <summary>
    /// The Cleaner card's last-run line: "The last automatic cleanup freed 5 MB." when something was freed, otherwise "Last automatic
    /// cleanup {ranAt}."; a pass that left items says so after it. <paramref name="ranAt"/> is the already formatted date and time.
    /// </summary>
    public static string LastRunLine(long freed, int failed, string ranAt, Func<long, string>? formatBytes = null)
    {
        var line = freed > 0
            ? $"The last automatic cleanup freed {(formatBytes ?? DownloadSupport.FormatBytes)(freed)}."
            : $"Last automatic cleanup {ranAt}.";
        return failed > 0 ? line + " " + SomeFailed : line;
    }
}
