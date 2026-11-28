// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the removal guard and eligibility cases of upstream Tests/CleanerEligibilityTests.swift (critical roots, direct children, an
// installed owner protecting a stale selection, a renamed capture, localized-style hidden entries kept out of caches and logs, one path
// one row) and of Tests/CleanerLastRunContract.swift (what a finished scheduled run stores and the line the Cleaner card reads from it),
// over facts and strings instead of a scratch home folder.
using System.Globalization;
using Notchly.Core.Cleaner;
using Xunit;

namespace Notchly.Core.Tests;

public class CleanerRulesTests
{
    private const string Home = @"C:\Users\me";
    private const string Pub = "abc123def4567";
    private static readonly string Packages = Home + @"\AppData\Local\Packages";
    private static readonly string Shots = Home + @"\Pictures\Screenshots";
    private static readonly DateTime Taken = new(2026, 9, 21, 14, 33, 20);

    private static IReadOnlySet<string> Installed(params string[] ids) => new HashSet<string>(ids);

    private static CleanerRemovalFacts Facts(IReadOnlySet<string>? installed = null, string? identity = "id1", bool link = false,
                                             bool resolved = true, DateTime? created = null) =>
        new(Home, identity, link, resolved, installed ?? Installed(), [Shots], created, TimeZoneInfo.Utc);

    private static CleanerItem Item(CleanerCategory category, string path, string detail = "", string? identity = "id1") =>
        CleanerItem.Create(path, category, 100, detail, false, identity);

    private static CleanerItem Leftover(string family = "Contoso.Gone_" + Pub) =>
        Item(CleanerCategory.Leftovers, Packages + "\\" + family, family);

    // MARK: The removal guard (mayRemove)

    [Fact]
    public void AnUnownedLeftoverFolderMayBeRemoved() => Assert.True(CleanerRemovalGuard.MayRemove(Leftover(), Facts()));

    [Fact]
    public void AnItemWithoutARecordedIdentityOrWithAChangedOneIsRefused()
    {
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Leftovers, Packages + @"\Contoso.Gone_" + Pub, "Contoso.Gone_" + Pub, null), Facts(identity: null)));
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover(), Facts(identity: "id2")));
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover(), Facts(identity: null)));
    }

    [Fact]
    public void ALinkOrAPathThatResolvesElsewhereIsRefused()
    {
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover(), Facts(link: true)));
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover(), Facts(resolved: false)));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"c:\windows\")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\me")]
    [InlineData(@"C:\Users\me\AppData")]
    [InlineData(@"C:\Users\me\AppData\Local")]
    [InlineData(@"C:\Users\me\AppData\Roaming")]
    [InlineData(@"C:\Users\me\AppData\Local\Packages")]
    [InlineData(@"C:\Users\me\AppData\Local\Temp")]
    [InlineData(@"C:\Users\me\Documents")]
    [InlineData(@"C:\Users\me\Desktop")]
    [InlineData(@"C:\Users\me\Downloads")]
    [InlineData(@"C:\Users\me\Pictures")]
    [InlineData(@"C:\Users\me\Music")]
    [InlineData(@"C:\Users\me\Videos")]
    [InlineData(@"C:/Users/me/")]
    public void ACriticalRootIsNeverRemovedEvenIfAScannerOfferedIt(string path)
    {
        Assert.True(CleanerRemovalGuard.IsCriticalPath(path, Home));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Caches, path, "x"), Facts()));
    }

    [Fact]
    public void ThePathsAboveTheDepthFloorAreRefusedAndTheFloorItselfPasses()
    {
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Caches, @"C:\Foo\Bar", "Bar"), Facts()));
        Assert.True(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Caches, @"C:\Foo\Bar\Baz", "Baz"), Facts()));
        Assert.Equal(3, CleanerRemovalGuard.MinimumDepth);
    }

    [Fact]
    public void AnotherDrivesProfileGetsItsOwnCriticalRoots()
    {
        var paths = CleanerRemovalGuard.CriticalPaths(@"D:\Users\you");
        Assert.Contains(@"D:\Windows", paths);
        Assert.Contains(@"D:\Users\you\Documents", paths);
        Assert.DoesNotContain(@"C:\Windows", paths);
    }

    [Theory]
    [InlineData(@"..\Windows")]
    [InlineData(@"C:\Users\me\AppData\Local\Packages\..\..\..\..\Windows\x")]
    [InlineData(@"AppData\Local\Packages\Contoso.Gone_abc123def4567")]
    [InlineData("")]
    public void ARelativeOrParentSteppingPathIsRefused(string path) =>
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Caches, path, "x"), Facts()));

    [Fact]
    public void AnInstalledOwnerProtectsAStaleLeftoverSelection()
    {
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover(), Facts(Installed("Contoso.Gone_" + Pub))));
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover(), Facts(Installed("Contoso.Editor_" + Pub))));
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover(), Facts(Installed("contoso.gone"))));
        Assert.True(CleanerRemovalGuard.MayRemove(Leftover(), Facts(Installed("Fabrikam.Tool_zzzzzzzzzzzzz"))));
    }

    [Fact]
    public void ALeftoverMustStillBeAnAttributableUnprotectedDirectChild()
    {
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover("Microsoft.Foo_8wekyb3d8bbwe"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Leftover("Notchly.App_" + Pub), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Leftovers, Packages + @"\Contoso.Gone_" + Pub, "PlainFolder"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(
            Item(CleanerCategory.Leftovers, Packages + @"\Contoso.Gone_" + Pub + @"\LocalState", "Contoso.Gone_" + Pub), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(
            Item(CleanerCategory.Leftovers, Home + @"\AppData\Local\Contoso.Gone_" + Pub, "Contoso.Gone_" + Pub), Facts()));
        Assert.True(CleanerRemovalGuard.IsDirectLeftoverRootChild(Packages + @"\x", Home));
        Assert.False(CleanerRemovalGuard.IsDirectLeftoverRootChild(Packages, Home));
    }

    [Fact]
    public void ACapturedScreenshotMayBeRemovedOnlyUnderItsDefaultNameAtTheTopOfTheFolder()
    {
        var path = Shots + @"\Screenshot 2026-09-21 143320.png";
        Assert.True(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Screenshots, path), Facts(created: Taken)));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Screenshots, Shots + @"\button spacing.png"), Facts(created: Taken)));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Screenshots, Shots + @"\Kept\Screenshot 2026-09-21 143320.png"), Facts(created: Taken)));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Screenshots, Home + @"\Documents\Screenshot 2026-09-21 143320.png"), Facts(created: Taken)));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Screenshots, path), Facts(created: null)));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Screenshots, path), Facts(created: Taken.AddDays(-30))));
    }

    [Fact]
    public void ADeveloperItemMustStillBeInTheDeveloperTable()
    {
        Assert.True(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Developer, Home + @"\.gradle\caches", "caches"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Developer, Home + @"\.gradle\wrapper", "wrapper"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Developer, Home + @"\Source\repo\bin", "bin"), Facts()));
    }

    [Fact]
    public void AHiddenCacheOrLogEntryCannotComeBackThroughAStaleSelection()
    {
        Assert.True(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Caches, Home + @"\AppData\Local\npm-cache"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Caches, Home + @"\AppData\Local\OneDrive"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.Logs, Home + @"\AppData\Local\CredentialStore"), Facts()));
    }

    [Fact]
    public void TheRecycleBinRowIsNeverRemovedAsAFolder() =>
        Assert.False(CleanerRemovalGuard.MayRemove(CleanerOffers.RecycleBin(10)!, Facts()));

    private const string RunKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";

    [Fact]
    public void ARegistryStartupValueIsAcceptedOnlyUnderThePerUserRunKeys()
    {
        Assert.True(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, RunKey + @"\Contoso Sync", "Contoso Sync"), Facts()));
        Assert.True(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, RunKey + @"Once\Contoso Sync", "Contoso Sync"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, RunKey, "Run"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, @"HKCU\Software\Contoso\Run\Sync", "Sync"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, RunKey + @"\Microsoft Teams", "Microsoft Teams"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, RunKey + @"\Contoso Sync", "Contoso Sync"), Facts(identity: "other")));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, RunKey + @"\Contoso Sync", "Contoso Sync", null), Facts(identity: null)));
    }

    [Fact]
    public void AStartupShortcutFileGoesThroughTheFileChecks()
    {
        var startup = Home + @"\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Contoso Sync.lnk";
        Assert.True(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, startup, "Contoso Sync"), Facts()));
        Assert.False(CleanerRemovalGuard.MayRemove(Item(CleanerCategory.StartupItems, startup, "Contoso Sync"), Facts(link: true)));
    }

    // MARK: What is offered and what starts checked

    [Fact]
    public void AnUnownedLeftoverIsOfferedUncheckedWithItsOwnerAsDetail()
    {
        var item = CleanerOffers.Leftover(Packages + @"\Contoso.Gone_" + Pub, "Contoso.Gone_" + Pub, 40, Installed(), "id1")!;
        Assert.Equal(CleanerCategory.Leftovers, item.Category);
        Assert.Equal("Contoso.Gone_" + Pub, item.Detail);
        Assert.False(item.Recommended);
        Assert.False(item.Include);
        Assert.Equal("id1", item.FileIdentity);
    }

    [Fact]
    public void OwnedProtectedAndPlainFoldersAreNeverOfferedAsLeftovers()
    {
        Assert.Null(CleanerOffers.Leftover(Packages + @"\Contoso.Gone_" + Pub, "Contoso.Gone_" + Pub, 40, Installed("Contoso.Editor_" + Pub)));
        Assert.Null(CleanerOffers.Leftover(Packages + @"\Microsoft.X_8wekyb3d8bbwe", "Microsoft.X_8wekyb3d8bbwe", 40, Installed()));
        Assert.Null(CleanerOffers.Leftover(Packages + @"\Plain", "Plain", 40, Installed()));
    }

    [Fact]
    public void AnOrphanedStartupItemIsOfferedChecked()
    {
        var facts = new StartupItemFacts("Contoso Sync", [@"""C:\Gone\a.exe"""], [new StartupExecutableFact(@"C:\Gone\a.exe", false)], false);
        var item = CleanerOffers.StartupItem(RunKey + @"\Contoso Sync", facts, 0, Installed())!;
        Assert.Equal(CleanerCategory.StartupItems, item.Category);
        Assert.Equal("Contoso Sync", item.Detail);
        Assert.True(item.Include);
        Assert.Null(CleanerOffers.StartupItem(RunKey + @"\Contoso Sync", facts with { OwnerKnown = true }, 0, Installed()));
    }

    [Fact]
    public void CachesStartCheckedPerThePolicyAndHiddenEntriesAreSkipped()
    {
        var none = Installed();
        var npm = CleanerOffers.Cache(Home + @"\AppData\Local\npm-cache", "npm-cache", 10, none)!;
        Assert.True(npm.Include && npm.Recommended);
        Assert.False(CleanerOffers.Cache(Home + @"\AppData\Local\Plain", "Plain", 10, none)!.Include);
        Assert.False(CleanerOffers.Cache(Home + @"\AppData\Local\ms-playwright", "ms-playwright", 10, none)!.Include);
        Assert.Null(CleanerOffers.Cache(Home + @"\AppData\Local\OneDrive", "OneDrive", 10, none));
        Assert.Null(CleanerOffers.Cache(Home + @"\AppData\Local\.hidden", ".hidden", 10, none));
        Assert.Null(CleanerOffers.Cache(Home + @"\AppData\Local\npm-cache", "npm-cache", 0, none));
    }

    [Fact]
    public void APathClaimedByTheLeftoverScanDoesNotReappearUnderCachesOrLogs()
    {
        var leftover = CleanerOffers.Leftover(Packages + @"\Contoso.Gone_" + Pub, "Contoso.Gone_" + Pub, 40, Installed())!;
        var claimed = CleanerOffers.ClaimedPaths([leftover]);
        Assert.True(CleanerOffers.IsClaimed(@"c:/users/ME/appdata/local/packages/contoso.gone_" + Pub + "/", claimed));
        Assert.Null(CleanerOffers.Cache(leftover.Path, "Contoso.Gone_" + Pub, 40, claimed));
        Assert.Null(CleanerOffers.Log(leftover.Path, "Contoso.Gone_" + Pub, 40, claimed));
        Assert.NotNull(CleanerOffers.Cache(leftover.Path, "Contoso.Gone_" + Pub, 40, Installed()));
        Assert.False(CleanerOffers.IsClaimed(@"C:\other", claimed));
    }

    [Fact]
    public void LogsAndCrashReportsStartChecked()
    {
        var none = Installed();
        var log = CleanerOffers.Log(Home + @"\AppData\Local\Contoso\logs", "logs", 5, none)!;
        Assert.Equal(CleanerCategory.Logs, log.Category);
        Assert.True(log.Include);
        Assert.Null(CleanerOffers.Log(Home + @"\AppData\Local\Contoso\logs", "logs", 0, none));
        Assert.Null(CleanerOffers.Log(Home + @"\AppData\Local\Contoso\logs", "KeyStoreLogs", 5, none));
        var dumps = CleanerOffers.DiagnosticReports(Home + @"\AppData\Local\CrashDumps", 9)!;
        Assert.Equal("CrashDumps", dumps.Detail);
        Assert.True(dumps.Include);
        Assert.Null(CleanerOffers.DiagnosticReports(Home + @"\AppData\Local\CrashDumps", 0));
    }

    [Fact]
    public void TheRecycleBinIsOfferedUncheckedAndIgnoresHiddenBookkeeping()
    {
        var bin = CleanerOffers.RecycleBin(1234)!;
        Assert.Equal(CleanerPolicy.RecycleBinPath, bin.Path);
        Assert.False(bin.Include);
        Assert.Equal(1234, bin.Size);
        Assert.Null(CleanerOffers.RecycleBin(0));
        Assert.False(CleanerOffers.IsVisibleRecycleBinEntry("desktop.ini"));
        Assert.False(CleanerOffers.IsVisibleRecycleBinEntry("Desktop.INI"));
        Assert.False(CleanerOffers.IsVisibleRecycleBinEntry(".DS_Store"));
        Assert.True(CleanerOffers.IsVisibleRecycleBinEntry("report.docx"));
    }

    [Fact]
    public void DeviceBackupsNeverStartCheckedAndNameTheDeviceAndDate()
    {
        var path = Home + @"\Apple\MobileSync\Backup\00008110-001";
        var named = CleanerOffers.DeviceBackup(path, "00008110-001", 5_000, "Ana's iPhone", "Sep 21, 2026")!;
        Assert.Equal("Ana's iPhone, Sep 21, 2026", named.Detail);
        Assert.False(named.Include);
        Assert.Equal("Ana's iPhone", CleanerOffers.DeviceBackup(path, "00008110-001", 5, "Ana's iPhone", null)!.Detail);
        Assert.Equal("00008110-001", CleanerOffers.DeviceBackup(path, "00008110-001", 5, null, "")!.Detail);
        Assert.Null(CleanerOffers.DeviceBackup(path, "00008110-001", 0, "x", null));
        Assert.Null(CleanerOffers.DeviceBackup(path, ".hidden", 5, "x", null));
    }

    [Fact]
    public void OnlyAnOldUnopenedDefaultNamedCaptureIsListedUnchecked()
    {
        var now = Taken.AddDays(45);
        var utc = TimeZoneInfo.Utc;
        var path = Shots + @"\Screenshot 2026-09-21 143320.png";
        var found = CleanerOffers.Screenshot(path, 8192, Taken, Taken, null, now, 30, "Sep 21, 2026", utc)!;
        Assert.Equal(CleanerCategory.Screenshots, found.Category);
        Assert.False(found.Include);
        Assert.Equal("Sep 21, 2026", found.Detail);
        Assert.Null(CleanerOffers.Screenshot(path, 8192, Taken, Taken, null, now, 60, "d", utc));
        Assert.Null(CleanerOffers.Screenshot(path, 8192, Taken, Taken, now.AddDays(-1), now, 30, "d", utc));
        Assert.Null(CleanerOffers.Screenshot(Shots + @"\button spacing.png", 8192, Taken, Taken, null, now, 30, "d", utc));
        Assert.Null(CleanerOffers.Screenshot(path, 0, Taken, Taken, null, now, 30, "d", utc));
        Assert.Null(CleanerOffers.Screenshot(path, 8192, Taken, Taken, null, now, 0, "d", utc));
    }

    // MARK: Run tallies

    [Fact]
    public void ATallyKeepsTheTotalsAndAPerCategoryBreakdownInCategoryOrder()
    {
        var tally = new CleanerRunTally();
        tally.RecordFreed(CleanerCategory.Logs, 100);
        tally.RecordFreed(CleanerCategory.Caches, 300);
        tally.RecordFreed(CleanerCategory.Caches, 50);
        tally.RecordFailed(CleanerCategory.Developer);
        tally.RecordFailed(CleanerCategory.Caches, 2);
        var result = tally.Build();
        Assert.Equal(450, result.FreedBytes);
        Assert.Equal(3, result.Failed);
        Assert.Equal(3, result.Cleaned);
        Assert.Equal([CleanerCategory.Caches, CleanerCategory.Logs, CleanerCategory.Developer], result.Categories.Select(c => c.Category));
        Assert.Equal(new CleanerCategoryTally(CleanerCategory.Caches, 2, 2, 350), result.Tally(CleanerCategory.Caches));
        Assert.Equal(new CleanerCategoryTally(CleanerCategory.Developer, 0, 1, 0), result.Tally(CleanerCategory.Developer));
        Assert.Null(result.Tally(CleanerCategory.Leftovers));
        Assert.False(result.IsEmpty);
    }

    [Fact]
    public void AnEmptyTallyIsAnEmptyResultAndNegativeValuesAreIgnored()
    {
        var tally = new CleanerRunTally();
        tally.RecordFailed(CleanerCategory.Logs, 0);
        tally.RecordFailed(CleanerCategory.Logs, -4);
        tally.RecordFreed(CleanerCategory.Logs, -9);
        var result = tally.Build();
        Assert.Equal(0, result.FreedBytes);
        Assert.Equal(0, result.Failed);
        Assert.Equal(1, result.Cleaned);
        Assert.True(new CleanerRunTally().Build().IsEmpty);
        Assert.True(CleanerRunResult.Empty.IsEmpty);
        Assert.Equal((5L, 1), (CleanerRunResult.Of(5, 1).FreedBytes, CleanerRunResult.Of(5, 1).Failed));
        Assert.Equal((0L, 0), (CleanerRunResult.Of(-5, -1).FreedBytes, CleanerRunResult.Of(-5, -1).Failed));
    }

    [Fact]
    public void AnUnattendedPassCountsEveryRefusedItemAsFailed()
    {
        var tally = new CleanerRunTally();
        tally.SettleUnattended([Item(CleanerCategory.Caches, @"C:\a\b\c"), Item(CleanerCategory.Logs, @"C:\a\b\d")]);
        var result = tally.Build();
        Assert.Equal(2, result.Failed);
        Assert.Equal(0, result.FreedBytes);
    }

    [Fact]
    public void AnAttendedPassRetriesWhatIsStillSafeAndCountsWhatStaysOnDisk()
    {
        var gone = Item(CleanerCategory.Caches, @"C:\a\b\gone");
        var stays = Item(CleanerCategory.Caches, @"C:\a\b\stays");
        var unsafeNow = Item(CleanerCategory.Logs, @"C:\a\b\unsafe");
        var tally = new CleanerRunTally();
        tally.SettleEscalated([gone, stays, unsafeNow], i => i != unsafeNow, i => i == stays);
        var result = tally.Build();
        Assert.Equal(100, result.FreedBytes);
        Assert.Equal(2, result.Failed);
        Assert.Equal(new CleanerCategoryTally(CleanerCategory.Caches, 1, 1, 100), result.Tally(CleanerCategory.Caches));
        Assert.Equal(new CleanerCategoryTally(CleanerCategory.Logs, 0, 1, 0), result.Tally(CleanerCategory.Logs));
    }

    // MARK: Last run and notification text (CleanerLastRunContract, notifyIfWanted)

    private static string Bytes(long n) => $"{n} bytes";
    private const string SomeFailed = "Some items couldn\u2019t be moved to the Recycle Bin.";

    [Theory]
    [InlineData(0L, 3, "Last automatic cleanup 9:00 AM. Some items couldn\u2019t be moved to the Recycle Bin.")]
    [InlineData(0L, 0, "Last automatic cleanup 9:00 AM.")]
    [InlineData(5L, 1, "The last automatic cleanup freed 5 bytes. Some items couldn\u2019t be moved to the Recycle Bin.")]
    [InlineData(5L, 0, "The last automatic cleanup freed 5 bytes.")]
    public void AScheduledRunsLastLineReadsWhatItFreedAndWhatItLeft(long freed, int failed, string line) =>
        Assert.Equal(line, CleanerResultText.LastRunLine(freed, failed, "9:00 AM", Bytes));

    [Fact]
    public void AFinishedRunStoresItsMomentAndItsTotals()
    {
        var moment = new DateTimeOffset(2026, 7, 9, 10, 0, 30, TimeSpan.Zero);
        var last = CleanerLastRun.For(moment, 5, 1);
        Assert.Equal(new CleanerLastRun(1_783_591_230.0, 5L, 1), last);
        Assert.Equal(moment, CleanerScheduler.LastRunFromStamp(last.Stamp));
        Assert.Equal(new CleanerLastRun(1_783_591_230.0, 0L, 0), CleanerLastRun.For(moment, -5, -1));
        Assert.Equal(0, CleanerLastRun.Never.Stamp);
    }

    [Fact]
    public void TheNotificationSaysWhatWasFreedWhatWasLeftOrThatNothingWasFound()
    {
        Assert.Equal("Nothing to clean. Your PC is tidy.", CleanerResultText.NotificationBody(0, 0, Bytes));
        Assert.Equal("5 bytes freed and sent to the Recycle Bin.", CleanerResultText.NotificationBody(5, 0, Bytes));
        Assert.Equal(SomeFailed, CleanerResultText.NotificationBody(0, 2, Bytes));
        Assert.Equal("5 bytes freed and sent to the Recycle Bin. " + SomeFailed, CleanerResultText.NotificationBody(5, 1, Bytes));
        Assert.Equal("Automatic cleanup", CleanerResultText.ScheduleTitle);
    }

    [Fact]
    public void TheDefaultSizeFormatterWritesMegabytesLikeTheRestOfTheApp()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("5 MB freed and sent to the Recycle Bin.", CleanerResultText.NotificationBody(5 * 1024 * 1024, 0));
            Assert.Equal("1 byte freed and sent to the Recycle Bin.", CleanerResultText.NotificationBody(1, 0));
            Assert.Equal("The last automatic cleanup freed 1.5 GB.", CleanerResultText.LastRunLine(1_610_612_736, 0, "x"));
            Assert.Equal("1 MB freed and sent to the Recycle Bin.", CleanerResultText.FreedSentence(1_048_576));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
