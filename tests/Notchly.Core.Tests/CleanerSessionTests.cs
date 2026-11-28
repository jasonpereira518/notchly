// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Tests/CleanerScanFlowTests.swift (a scan visits every category, canceling before or in the middle of a scan, a scan
// started right after a cancel runs alone, an unattended scan never reads the screenshot folders) over a manual queue standing in for
// the worker and main dispatch queues, plus the item, selection and clean-plan arithmetic of JunkCleaner.
using Notchly.Core.Cleaner;
using Xunit;

namespace Notchly.Core.Tests;

public class CleanerSessionTests
{
    /// <summary>A recorded scanner and a manual queue: the background block and the UI hops run only when drained, in order.</summary>
    private sealed class Harness
    {
        public readonly CleanerSession Session = new();
        public readonly Queue<Action> Pending = new();
        public readonly List<CleanerCategory> Scanned = [];
        public Action<CleanerCategory>? OnScan;

        private CleanerItem Record(CleanerCategory category)
        {
            Scanned.Add(category);
            OnScan?.Invoke(category);
            return CleanerItem.Create(@"C:\fixture\" + (int)category, category, 10, "", false);
        }

        public void Scan(bool attended, int screenshotDays = 30)
        {
            var ticket = Session.BeginScan(attended, screenshotDays);
            if (ticket is null) return;
            Pending.Enqueue(() =>
            {
                if (ticket.Cancellation.IsCancelled) return;
                foreach (var category in ticket.Categories)
                {
                    if (ticket.Cancellation.IsCancelled) return;
                    Pending.Enqueue(() => Session.NoteScanning(ticket, category));
                    var found = Record(category);
                    Pending.Enqueue(() => Session.Deliver(ticket, [found]));
                }
                Pending.Enqueue(() => Session.CompleteScan(ticket));
            });
        }

        public void Drain()
        {
            while (Pending.Count > 0) Pending.Dequeue()();
        }
    }

    private static readonly IReadOnlyList<CleanerCategory> All = CleanerCategories.All;

    [Fact]
    public void AnUninterruptedScanVisitsEveryCategoryAndDeliversItsResults()
    {
        var h = new Harness();
        h.Scan(attended: true);
        h.Drain();
        Assert.Equal(All, h.Scanned);
        Assert.Equal(CleanerPhase.Results, h.Session.Phase);
        Assert.Equal(All.Count, h.Session.Items.Count);
        Assert.Null(h.Session.ScanningCategory);
    }

    [Fact]
    public void CancelingBeforeTheScanStartsSkipsEveryCategory()
    {
        var h = new Harness();
        h.Scan(true);
        h.Session.Reset();
        h.Drain();
        Assert.Empty(h.Scanned);
        Assert.Equal(CleanerPhase.Idle, h.Session.Phase);
    }

    [Fact]
    public void CancelingMidScanStopsAtTheNextCategoryAndDeliversNothing()
    {
        var h = new Harness();
        h.OnScan = c => { if (c == CleanerCategory.Caches) h.Session.Reset(); };
        h.Scan(true);
        h.Drain();
        Assert.Equal([CleanerCategory.Leftovers, CleanerCategory.StartupItems, CleanerCategory.Caches], h.Scanned);
        Assert.Equal(CleanerPhase.Idle, h.Session.Phase);
        Assert.Empty(h.Session.Items);
    }

    [Fact]
    public void AScanStartedRightAfterACancelRunsAloneWithoutTheCanceledOne()
    {
        var h = new Harness();
        h.Scan(true);
        h.Session.Reset();
        h.Scan(true);
        h.Drain();
        Assert.Equal(All, h.Scanned);
        Assert.Equal(CleanerPhase.Results, h.Session.Phase);
        Assert.Equal(All.Count, h.Session.Items.Count);
    }

    [Fact]
    public void AnUnattendedScanNeverReadsTheScreenshotFolders()
    {
        var h = new Harness();
        h.Scan(attended: false);
        h.Drain();
        Assert.Equal(All.Where(c => c != CleanerCategory.Screenshots), h.Scanned);
        Assert.Equal(CleanerPhase.Results, h.Session.Phase);
    }

    [Fact]
    public void TheScreenshotSearchIsOffWhenTheAgeIsZero()
    {
        var h = new Harness();
        h.Scan(attended: true, screenshotDays: 0);
        h.Drain();
        Assert.DoesNotContain(CleanerCategory.Screenshots, h.Scanned);
        Assert.Equal(7, h.Scanned.Count);
    }

    [Fact]
    public void ATicketCarriesTheSanitizedScreenshotAgeOnlyWhenAttended()
    {
        Assert.Equal(3650, new CleanerSession().BeginScan(true, 99999)!.ScreenshotDays);
        Assert.Equal(30, new CleanerSession().BeginScan(true)!.ScreenshotDays);
        Assert.Equal(0, new CleanerSession().BeginScan(false)!.ScreenshotDays);
        Assert.Equal(0, new CleanerSession().BeginScan(true, -4)!.ScreenshotDays);
    }

    [Fact]
    public void ASecondScanWhileOneRunsIsIgnored()
    {
        var session = new CleanerSession();
        var first = session.BeginScan(true);
        Assert.NotNull(first);
        Assert.Null(session.BeginScan(true));
        Assert.Equal(CleanerPhase.Scanning, session.Phase);
        Assert.False(first!.Cancellation.IsCancelled);
    }

    [Fact]
    public void AStaleScansUpdatesAreDropped()
    {
        var session = new CleanerSession();
        var stale = session.BeginScan(true)!;
        session.Reset();
        var fresh = session.BeginScan(true)!;
        Assert.True(stale.Cancellation.IsCancelled);
        Assert.False(fresh.Cancellation.IsCancelled);
        Assert.False(session.NoteScanning(stale, CleanerCategory.Caches));
        Assert.False(session.Deliver(stale, [CleanerItem.Create(@"C:\a\b\c", CleanerCategory.Caches, 1, "", true)]));
        Assert.False(session.CompleteScan(stale));
        Assert.Empty(session.Items);
        Assert.Equal(CleanerPhase.Scanning, session.Phase);
        Assert.True(session.NoteScanning(fresh, CleanerCategory.Logs));
        Assert.Equal(CleanerCategory.Logs, session.ScanningCategory);
    }

    [Fact]
    public void ResetClearsEverythingAndCancelsTheScan()
    {
        var h = new Harness();
        h.Scan(true);
        h.Drain();
        h.Session.Reset();
        Assert.Equal(CleanerPhase.Idle, h.Session.Phase);
        Assert.Empty(h.Session.Items);
        Assert.Null(h.Session.ScanningCategory);
        Assert.Null(h.Session.Result);
    }

    // MARK: Clean

    private static CleanerItem Row(CleanerCategory category, long size, bool recommended, string name = "x") =>
        CleanerItem.Create(@"C:\Users\me\AppData\Local\" + name, category, size, name, recommended);

    private static CleanerSession Ready(params CleanerItem[] items)
    {
        var session = new CleanerSession();
        var ticket = session.BeginScan(true)!;
        session.Deliver(ticket, items);
        session.CompleteScan(ticket);
        return session;
    }

    [Fact]
    public void ACleanWithNothingSelectedDoesNotStart()
    {
        var session = Ready(Row(CleanerCategory.Leftovers, 5, false));
        Assert.Null(session.BeginClean());
        Assert.Equal(CleanerPhase.Results, session.Phase);
    }

    [Fact]
    public void ACleanTakesTheSelectionWithTheRecycleBinFirst()
    {
        var session = Ready(Row(CleanerCategory.Caches, 5, true, "a"), CleanerOffers.RecycleBin(9)!, Row(CleanerCategory.Logs, 7, true, "b"));
        session.SetInclude(true, CleanerCategory.RecycleBin);
        var chosen = session.BeginClean()!;
        Assert.Equal(CleanerPhase.Cleaning, session.Phase);
        Assert.Equal([CleanerCategory.RecycleBin, CleanerCategory.Caches, CleanerCategory.Logs], chosen.Select(i => i.Category));
    }

    [Fact]
    public void AFinishedCleanClearsTheListAndKeepsTheResult()
    {
        var session = Ready(Row(CleanerCategory.Caches, 5, true));
        session.BeginClean();
        var result = CleanerRunResult.Of(5, 0);
        Assert.True(session.FinishClean(result));
        Assert.Equal(CleanerPhase.Done, session.Phase);
        Assert.Empty(session.Items);
        Assert.Same(result, session.Result);
    }

    [Fact]
    public void AResetDuringACleanDropsItsLateResult()
    {
        var session = Ready(Row(CleanerCategory.Caches, 5, true));
        session.BeginClean();
        session.Reset();
        Assert.False(session.FinishClean(CleanerRunResult.Of(5, 0)));
        Assert.Equal(CleanerPhase.Idle, session.Phase);
        Assert.Null(session.Result);
    }

    // MARK: Items and selection

    [Fact]
    public void AFindStartsSelectedExactlyWhenItIsRecommended()
    {
        Assert.True(Row(CleanerCategory.Logs, 1, true).Include);
        Assert.False(Row(CleanerCategory.Leftovers, 1, false).Include);
        Assert.Equal("x", Row(CleanerCategory.Logs, 1, true).Name);
        Assert.NotEqual(Row(CleanerCategory.Logs, 1, true).Id, Row(CleanerCategory.Logs, 1, true).Id);
    }

    [Fact]
    public void SizesAndCountsFollowTheSelection()
    {
        var session = Ready(Row(CleanerCategory.Caches, 100, true, "a"), Row(CleanerCategory.Logs, 50, true, "b"), Row(CleanerCategory.Leftovers, 25, false, "c"));
        Assert.Equal(175, session.TotalSize);
        Assert.Equal(150, session.SelectedSize);
        Assert.Equal(2, session.SelectedCount);
        session.SetInclude(true, CleanerCategory.Leftovers);
        Assert.Equal(175, session.SelectedSize);
        Assert.Equal(3, session.SelectedCount);
        session.SetInclude(false, CleanerCategory.Caches);
        Assert.Equal(75, session.SelectedSize);
        Assert.Single(session.ItemsIn(CleanerCategory.Caches));
        Assert.Empty(session.ItemsIn(CleanerCategory.Developer));
    }

    [Fact]
    public void OneItemsSelectionChangesAloneAndAnUnknownIdChangesNothing()
    {
        var a = Row(CleanerCategory.Caches, 1, true, "a");
        var b = Row(CleanerCategory.Caches, 2, true, "b");
        var session = Ready(a, b);
        session.SetInclude(false, a.Id);
        Assert.Equal([false, true], session.Items.Select(i => i.Include));
        session.SetInclude(false, Guid.NewGuid());
        Assert.Equal([false, true], session.Items.Select(i => i.Include));
    }

    [Fact]
    public void SortingPutsTheBiggestFirstAndKeepsTheOrderOfTies()
    {
        var items = new[]
        {
            Row(CleanerCategory.Caches, 5, true, "a"), Row(CleanerCategory.Caches, 50, true, "b"),
            Row(CleanerCategory.Caches, 5, true, "c"), Row(CleanerCategory.Caches, 20, true, "d"),
        };
        Assert.Equal(["b", "d", "a", "c"], CleanerSelection.Sorted(items).Select(i => i.Name));
        Assert.Empty(CleanerSelection.Sorted([]));
    }

    [Fact]
    public void ACleanOnlyNeedsTheInstalledPackagesWhenALeftoverRowIsSelected()
    {
        Assert.True(CleanerCleanPlan.NeedsInstalledOwners([Row(CleanerCategory.Caches, 1, true), Row(CleanerCategory.Leftovers, 1, true)]));
        Assert.False(CleanerCleanPlan.NeedsInstalledOwners([Row(CleanerCategory.Caches, 1, true), Row(CleanerCategory.Developer, 1, true)]));
        Assert.False(CleanerCleanPlan.NeedsInstalledOwners([]));
    }

    [Fact]
    public void EmptyingTheRecycleBinComesFirstAndTheRestKeepsItsOrder()
    {
        var items = new[]
        {
            Row(CleanerCategory.Caches, 1, true, "a"), Row(CleanerCategory.Logs, 1, true, "b"),
            CleanerOffers.RecycleBin(1)!, Row(CleanerCategory.Developer, 1, true, "c"),
        };
        Assert.Equal([CleanerCategory.RecycleBin, CleanerCategory.Caches, CleanerCategory.Logs, CleanerCategory.Developer],
            CleanerCleanPlan.OrderForCleaning(items).Select(i => i.Category));
    }
}
