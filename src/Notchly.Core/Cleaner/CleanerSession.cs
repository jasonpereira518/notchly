// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the state machine of upstream JunkCleaner (Phase, scanToken, scanCancellation, scan(attended:), reset(), the cleaning gate)
// and of CleanerSupport.ScanCancellation, exercised by upstream Tests/CleanerScanFlowTests.swift. The scan itself (walking folders on a
// worker, hopping to the UI thread) is the app's; this class only decides which categories a scan visits, whether a late result still
// belongs to the current scan, and what a reset or a second scan does to a running one. The session is owned by one (UI) thread; only
// the cancellation flag is read from the worker, and it is thread-safe. Windows change: the screenshot search also needs its age
// (zero turns it off), which upstream read from the defaults inside scan.
namespace Notchly.Core.Cleaner;

/// <summary>Where the cleaner is (upstream JunkCleaner.Phase).</summary>
public enum CleanerPhase
{
    /// <summary>Nothing running.</summary>
    Idle,
    /// <summary>A scan is walking the categories.</summary>
    Scanning,
    /// <summary>The review list is ready.</summary>
    Results,
    /// <summary>A clean is moving the selection away.</summary>
    Cleaning,
    /// <summary>A clean finished; <see cref="CleanerSession.Result"/> holds its tallies.</summary>
    Done,
}

/// <summary>
/// Cancellation for one scan. The UI thread cancels it; the scan's background loop reads it between categories and stops early instead
/// of walking every location for a result nobody is waiting for.
/// </summary>
public sealed class CleanerScanCancellation
{
    private volatile bool _cancelled;

    /// <summary>Whether the scan was told to stop.</summary>
    public bool IsCancelled => _cancelled;

    /// <summary>Tells the scan to stop at the next category.</summary>
    public void Cancel() => _cancelled = true;
}

/// <summary>What a started scan carries: its identity, its cancellation flag and the categories it visits, in order.</summary>
/// <param name="Token">Guards what reaches the UI: a result from an older scan is dropped.</param>
/// <param name="Cancellation">Read by the worker between categories.</param>
/// <param name="Categories">The categories to visit.</param>
/// <param name="ScreenshotDays">The screenshot age to search for, 0 when that search is not part of this scan.</param>
public sealed record CleanerScanTicket(
    Guid Token, CleanerScanCancellation Cancellation, IReadOnlyList<CleanerCategory> Categories, int ScreenshotDays);

/// <summary>The cleaner's phase, items and scan identity.</summary>
public sealed class CleanerSession
{
    private Guid _scanToken = Guid.NewGuid();
    private CleanerScanCancellation? _cancellation;

    /// <summary>The current phase.</summary>
    public CleanerPhase Phase { get; private set; } = CleanerPhase.Idle;

    /// <summary>What was found so far, in the order delivered.</summary>
    public IReadOnlyList<CleanerItem> Items { get; private set; } = [];

    /// <summary>The category being scanned, for the progress line.</summary>
    public CleanerCategory? ScanningCategory { get; private set; }

    /// <summary>The result of the last clean, while the phase is Done.</summary>
    public CleanerRunResult? Result { get; private set; }

    /// <summary>The size of everything selected.</summary>
    public long SelectedSize => CleanerSelection.SelectedSize(Items);

    /// <summary>The size of everything found.</summary>
    public long TotalSize => CleanerSelection.TotalSize(Items);

    /// <summary>How many items are selected.</summary>
    public int SelectedCount => CleanerSelection.SelectedCount(Items);

    /// <summary>The items of one category.</summary>
    public IReadOnlyList<CleanerItem> ItemsIn(CleanerCategory category) => CleanerSelection.In(Items, category);

    /// <summary>Selects or clears one item.</summary>
    public void SetInclude(bool include, Guid id) => Items = CleanerSelection.WithInclude(Items, id, include);

    /// <summary>Selects or clears a whole category.</summary>
    public void SetInclude(bool include, CleanerCategory category) => Items = CleanerSelection.WithInclude(Items, category, include);

    /// <summary>Back to idle: a scan in flight is cancelled and everything found is dropped.</summary>
    public void Reset()
    {
        _scanToken = Guid.NewGuid();
        _cancellation?.Cancel();
        _cancellation = null;
        Items = [];
        ScanningCategory = null;
        Result = null;
        Phase = CleanerPhase.Idle;
    }

    /// <summary>
    /// The categories a scan visits. An unattended scan skips the screenshot search, which reads the user's own folders; so does an
    /// attended one when the age is zero (the search is off).
    /// </summary>
    public static IReadOnlyList<CleanerCategory> CategoriesFor(bool attended, int screenshotAgeDays)
    {
        var searchScreenshots = attended && CleanerPolicy.SanitizedScreenshotAgeDays(screenshotAgeDays) > 0;
        return CleanerCategories.All.Where(c => c != CleanerCategory.Screenshots || searchScreenshots).ToList();
    }

    /// <summary>
    /// Starts a scan; null when one is already running (a second one is ignored). The previous cancellation is cancelled and the items
    /// cleared, so a scan started right after a cancel runs alone.
    /// </summary>
    public CleanerScanTicket? BeginScan(bool attended, int screenshotAgeDays = CleanerPolicy.DefaultScreenshotAgeDays)
    {
        if (Phase == CleanerPhase.Scanning) return null;
        var token = Guid.NewGuid();
        _scanToken = token;
        _cancellation?.Cancel();
        var cancellation = new CleanerScanCancellation();
        _cancellation = cancellation;
        Items = [];
        Result = null;
        Phase = CleanerPhase.Scanning;
        var days = attended ? CleanerPolicy.SanitizedScreenshotAgeDays(screenshotAgeDays) : 0;
        return new CleanerScanTicket(token, cancellation, CategoriesFor(attended, screenshotAgeDays), days);
    }

    /// <summary>The scan moved on to a category. False when the scan is stale (reset or replaced) and the update was dropped.</summary>
    public bool NoteScanning(CleanerScanTicket ticket, CleanerCategory category)
    {
        if (ticket.Token != _scanToken) return false;
        ScanningCategory = category;
        return true;
    }

    /// <summary>A category's finds arrived. False when the scan is stale and they were dropped.</summary>
    public bool Deliver(CleanerScanTicket ticket, IEnumerable<CleanerItem> found)
    {
        if (ticket.Token != _scanToken) return false;
        Items = Items.Concat(found).ToList();
        return true;
    }

    /// <summary>The scan visited every category: the review list is ready. False when the scan is stale.</summary>
    public bool CompleteScan(CleanerScanTicket ticket)
    {
        if (ticket.Token != _scanToken) return false;
        _cancellation = null;
        ScanningCategory = null;
        Phase = CleanerPhase.Results;
        return true;
    }

    /// <summary>
    /// Starts a clean: the selected items in cleaning order (Recycle Bin first), or null when nothing is selected (the phase stays).
    /// </summary>
    public IReadOnlyList<CleanerItem>? BeginClean()
    {
        var chosen = Items.Where(i => i.Include).ToList();
        if (chosen.Count == 0) return null;
        Phase = CleanerPhase.Cleaning;
        return CleanerCleanPlan.OrderForCleaning(chosen);
    }

    /// <summary>The clean finished. False when the session was reset meanwhile (the phase is no longer Cleaning) and the result was dropped.</summary>
    public bool FinishClean(CleanerRunResult result)
    {
        if (Phase != CleanerPhase.Cleaning) return false;
        Items = [];
        Result = result;
        Phase = CleanerPhase.Done;
        return true;
    }
}
