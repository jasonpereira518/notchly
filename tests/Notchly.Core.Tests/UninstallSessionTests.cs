// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Tests/UninstallerFlowTests.swift and Tests/UninstallerBulkSelectionTests.swift (selection and scan delivery, late
// and cancelled scans, refusal notes, the package manager answer, retry, the bulk checkbox, removal locks, confirmation expiry) over the
// pure UninstallSession. Upstream drove the production class with fake dispatch queues, a fake Homebrew manager and disposable bundles;
// here the scan result and the package answer are two calls with a scan token, the program list is a lookup delegate, and Homebrew is
// winget. The numbers (rows of 100/20/30/40 bytes, a 190 byte total) are upstream's.
using Notchly.Core.Uninstall;
using Xunit;
using static Notchly.Core.Tests.UninstallFixtures;

namespace Notchly.Core.Tests;

public class UninstallSessionTests
{
    private sealed class World
    {
        public readonly Dictionary<string, InstalledProgram> Programs = new(StringComparer.OrdinalIgnoreCase);
        public readonly UninstallSession Session;

        public World(params InstalledProgram[] programs)
        {
            foreach (var p in programs) Programs[p.IdentityKey!] = p;
            Session = new UninstallSession(key => Programs.GetValueOrDefault(key));
        }
    }

    private static readonly InstalledProgram First = Desktop("First", key: "First", location: @"C:\Program Files\First");
    private static readonly InstalledProgram Second = Desktop("Second", key: "Second", location: @"C:\Program Files\Second");

    private static Leftover AppRow(string path = @"C:\Program Files\Editor", long size = 100) => new(path, LeftoverCategory.App, size);

    /// <summary>Selects the program and delivers a one-row scan with the given package answer.</summary>
    private static World Results(InstalledProgram program, PackageAnswer? answer = null, IReadOnlyList<Leftover>? rows = null)
    {
        var world = new World(program, First, Second);
        Assert.True(world.Session.Select(program));
        var scan = world.Session.ActiveScan;
        world.Session.ScanFinished(scan, rows ?? [AppRow()]);
        world.Session.PackageAnswered(scan, answer ?? PackageAnswer.Unmanaged);
        return world;
    }

    // MARK: Selection and refusal notes

    [Fact]
    public void AnAcceptedSelectionStartsScanning()
    {
        var world = new World(First);
        Assert.True(world.Session.Select(First));
        Assert.Equal(UninstallPhase.Scanning, world.Session.Phase);
        Assert.Equal("First", world.Session.Target?.Name);
        Assert.Equal(First.IdentityKey, world.Session.Target?.Key);
        Assert.Null(world.Session.Refusal);
    }

    [Fact]
    public void ARefusedSelectionKeepsTheEmptyStateAndRecordsWhy()
    {
        var link = Desktop("Link", location: @"D:\Linked");
        var world = new World(link);
        var linked = new UninstallSession(key => world.Programs.GetValueOrDefault(key), new UninstallContext(IsReparsePoint: p => p == @"D:\Linked"));
        Assert.False(linked.Select(link));
        Assert.Equal(new RefusedProgram("Link", Refusal.Link), linked.Refusal);
        Assert.Equal(UninstallPhase.Empty, linked.Phase);
        Assert.Null(linked.Target);
        linked.Reset();
        Assert.Null(linked.Refusal);
        Assert.False(linked.Select(link));
        Assert.NotNull(linked.Refusal);
    }

    [Fact]
    public void AnAcceptedSelectionClearsTheLastRefusal()
    {
        var world = new World(First);
        Assert.False(world.Session.Select(Desktop("NoCmd") with { UninstallCommand = null }));
        Assert.Equal(Refusal.NoUninstallCommand, world.Session.Refusal?.Refusal);
        Assert.True(world.Session.Select(First));
        Assert.Null(world.Session.Refusal);
        world.Session.ClearRefusal();
        Assert.Null(world.Session.Refusal);
    }

    [Fact]
    public void AVanishedOrUnremovableProgramReportsARejectionWithoutAnEmptyReview()
    {
        var world = new World();
        Assert.False(world.Session.Select(Desktop("Missing") with { UninstallCommand = null }));
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
        Assert.Equal(UninstallCommandBar.SelectionUnavailableWarning, UninstallCommandBar.Warning(isRemoving: false));
    }

    // MARK: Scan delivery

    [Fact]
    public void CancellingWhileScanningStopsTheLateResultFromReturning()
    {
        var world = new World(First);
        world.Session.Select(First);
        var late = world.Session.ActiveScan;
        world.Session.Reset();
        world.Session.PackageAnswered(late, PackageAnswer.Unmanaged);
        world.Session.ScanFinished(late, [AppRow()]);
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
        Assert.Null(world.Session.Target);
        Assert.Empty(world.Session.Items);
    }

    [Fact]
    public void ACancelledScanCannotDeliverIntoANewScanOfTheSameProgram()
    {
        var world = new World(First);
        world.Session.Select(First);
        var cancelled = world.Session.ActiveScan;
        world.Session.Reset();
        world.Session.Select(First);
        Assert.NotEqual(cancelled, world.Session.ActiveScan);
        world.Session.PackageAnswered(cancelled, PackageAnswer.Unmanaged);
        world.Session.ScanFinished(cancelled, [AppRow()]);
        Assert.Equal(UninstallPhase.Scanning, world.Session.Phase);
        Assert.Empty(world.Session.Items);
    }

    [Fact]
    public void ANewSelectionSupersedesAScanStillRunning()
    {
        var world = new World(First, Second);
        world.Session.Select(First);
        var firstScan = world.Session.ActiveScan;
        world.Session.Select(Second);
        world.Session.ScanFinished(firstScan, [AppRow(@"C:\Program Files\First")]);
        world.Session.PackageAnswered(firstScan, PackageAnswer.Unmanaged);
        Assert.Equal(UninstallPhase.Scanning, world.Session.Phase);
        Assert.Equal("Second", world.Session.Target?.Name);
        Assert.Empty(world.Session.Items);
    }

    [Fact]
    public void TheCurrentScanDeliversTheAcceptedProgram()
    {
        var world = Results(First);
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        Assert.Single(world.Session.Items);
        Assert.True(world.Session.CanRemoveSelected);
        Assert.Equal(0, world.Session.ActiveScan);
    }

    [Fact]
    public void APackageAnswerAloneDoesNotEndTheScanAndEitherOrderDelivers()
    {
        var world = new World(First);
        world.Session.Select(First);
        var scan = world.Session.ActiveScan;
        world.Session.PackageAnswered(scan, PackageAnswer.Unmanaged);
        Assert.Equal(UninstallPhase.Scanning, world.Session.Phase);
        Assert.Empty(world.Session.Items);
        world.Session.ScanFinished(scan, [AppRow()]);
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        Assert.Single(world.Session.Items);
    }

    [Fact]
    public void ADeliveredScanAllowsExactlyItsPaths()
    {
        var world = Results(First, rows: [AppRow(@"C:\Program Files\First"), new Leftover(@"C:\Users\tester\AppData\Roaming\First\", LeftoverCategory.Roaming, 5)]);
        Assert.Contains(@"C:\Program Files\First", world.Session.AllowedRemovalPaths);
        Assert.Contains(@"C:\Users\tester\AppData\Roaming\First", world.Session.AllowedRemovalPaths);
        Assert.DoesNotContain(@"C:\Users\tester\AppData\Roaming", world.Session.AllowedRemovalPaths);
    }

    [Fact]
    public void AProgramThatChangedDuringTheScanIsNeverShown()
    {
        var world = new World(First);
        world.Session.Select(First);
        var scan = world.Session.ActiveScan;
        world.Programs[First.IdentityKey!] = First with { RegistryLastWriteTicks = 999 };
        world.Session.ScanFinished(scan, [AppRow()]);
        world.Session.PackageAnswered(scan, PackageAnswer.Unmanaged);
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
        Assert.Null(world.Session.Target);
    }

    // MARK: The package manager

    [Fact]
    public void AFailedPackageCheckKeepsTheReviewButAuthorisesNeitherRoute()
    {
        var world = Results(First, PackageAnswer.Failed);
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        Assert.True(world.Session.PackageCheckFailed);
        Assert.False(world.Session.CanRemoveSelected);
        Assert.Null(world.Session.RemovalConfirmation);
        Assert.Null(world.Session.BeginRemoval());
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
    }

    [Fact]
    public void ARetryChecksTheSameProgramAgainAndIgnoresLateRepliesFromTheOldScan()
    {
        var world = Results(First, PackageAnswer.Failed);
        var oldScan = 1;
        world.Session.RetryPackageCheck();
        Assert.Equal(UninstallPhase.Scanning, world.Session.Phase);
        Assert.False(world.Session.CanRemoveSelected);
        var retry = world.Session.ActiveScan;
        Assert.NotEqual(oldScan, retry);
        world.Session.ScanFinished(retry, [AppRow()]);
        world.Session.PackageAnswered(retry, PackageAnswer.Managed("recovered"));
        world.Session.PackageAnswered(oldScan, PackageAnswer.Failed);
        Assert.True(world.Session.CanRemoveSelected);
        Assert.False(world.Session.PackageCheckFailed);
        Assert.Equal("recovered", world.Session.RemovalConfirmation?.PackageId);
    }

    [Fact]
    public void ARetryOnlyAppliesToAFailedCheck()
    {
        var world = Results(First);
        var before = world.Session.Items.ToList();
        world.Session.RetryPackageCheck();
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        Assert.Equal(before, world.Session.Items);
    }

    [Fact]
    public void APlainRemovalCannotBypassAManagedPackage()
    {
        var world = Results(First, PackageAnswer.Managed("first"));
        Assert.Equal("first", world.Session.SelectedPackage);
        Assert.Null(world.Session.BeginRemoval());
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        // With the program row cleared the rest is an ordinary removal.
        world.Session.SetInclude(false, world.Session.Items[0].Id);
        Assert.Null(world.Session.SelectedPackage);
    }

    // MARK: Active removals are never disturbed

    [Fact]
    public void AnActivePlainRemovalKeepsItsTargetItsRowsAndItsSelection()
    {
        var world = Results(First);
        var original = world.Session.Items.ToList();
        var start = world.Session.BeginRemoval();
        Assert.NotNull(start);
        Assert.False(start.NeedsPackageRecheck);
        Assert.Equal(UninstallPhase.Removing, world.Session.Phase);
        Assert.True(world.Session.IsRemoving);
        // Choosing another program, resetting or editing the selection changes nothing.
        Assert.False(world.Session.Select(Second));
        Assert.Equal("First", world.Session.Target?.Name);
        world.Session.Reset();
        Assert.Equal(UninstallPhase.Removing, world.Session.Phase);
        Assert.Equal("First", world.Session.Target?.Name);
        world.Session.SetInclude(false, original[0].Id);
        world.Session.SetAllIncluded(false);
        Assert.Equal(original, world.Session.Items);
    }

    [Fact]
    public void APackageRemovalInProgressCannotBeDiscardedEither()
    {
        var world = Results(First, PackageAnswer.Managed("first"));
        world.Session.PackageOperation = new PackageManagerOperation("first", IsUninstall: true, IsActive: true);
        Assert.True(world.Session.IsRemovingWithPackageManager && world.Session.IsRemoving);
        world.Session.Reset();
        Assert.Equal("First", world.Session.Target?.Name);
        Assert.Equal("first", world.Session.PackageId);
        Assert.False(world.Session.Select(Second));
        // The operation finished: a finished state can be dismissed normally.
        world.Session.PackageOperation = null;
        world.Session.Reset();
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
    }

    [Fact]
    public void AFinishedRemovalCanBeDismissed()
    {
        var world = Results(First);
        world.Session.BeginRemoval();
        Assert.True(world.Session.Complete(new UninstallDone(1, [])));
        Assert.Equal(UninstallPhase.Done, world.Session.Phase);
        Assert.Empty(world.Session.Items);
        world.Session.Reset();
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
        Assert.Null(world.Session.Done);
    }

    [Fact]
    public void ADismissedFlowDropsALateCompletion()
    {
        var world = Results(First);
        Assert.False(world.Session.Complete(new UninstallDone(5, [])));
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        world.Session.BeginRemoval();
        Assert.True(world.Session.Complete(new UninstallDone(5, [AppRow()])));
        Assert.Equal(5, world.Session.Done?.Freed);
        Assert.True(world.Session.Done?.HasLeftovers);
        Assert.False(world.Session.Complete(new UninstallDone(9, [])));
        Assert.Equal(5, world.Session.Done?.Freed);
    }

    [Fact]
    public void AnotherPackagesOperationDoesNotLockThisSelection()
    {
        var world = Results(First, PackageAnswer.Managed("first"));
        world.Session.PackageOperation = new PackageManagerOperation("another-app", IsUninstall: true, IsActive: true);
        Assert.False(world.Session.IsRemoving);
        world.Session.SetAllIncluded(false);
        Assert.Equal(BulkSelection.None, world.Session.Bulk);
        world.Session.PackageOperation = new PackageManagerOperation("first", IsUninstall: false, IsActive: true);
        Assert.False(world.Session.IsRemovingWithPackageManager);
    }

    // MARK: Bulk selection

    [Theory]
    [InlineData(0, 0, BulkSelection.None)]
    [InlineData(0, 3, BulkSelection.None)]
    [InlineData(1, 3, BulkSelection.Some)]
    [InlineData(3, 3, BulkSelection.All)]
    [InlineData(2, 2, BulkSelection.All)]
    [InlineData(5, 3, BulkSelection.All)]
    public void TheSelectAllBoxReadsEmptyMixedOrFull(int included, int total, BulkSelection expected)
    {
        Assert.Equal(expected, BulkSelectionRules.From(included, total));
    }

    [Fact]
    public void ClickingAnEmptyOrMixedBoxSelectsEverythingAndAFullOneClears()
    {
        Assert.True(BulkSelection.None.NextInclude());
        Assert.True(BulkSelection.Some.NextInclude());
        Assert.False(BulkSelection.All.NextInclude());
    }

    private static readonly Leftover[] Rows =
    [
        new(@"C:\Program Files\Editor", LeftoverCategory.App, 100),
        new(@"C:\Users\tester\AppData\Roaming\Editor", LeftoverCategory.Roaming, 20),
        new(@"C:\Users\tester\AppData\Local\Editor", LeftoverCategory.Local, 30, Confidence: LeftoverMatch.NameToken, Include: false),
        new(@"C:\ProgramData\Editor", LeftoverCategory.ProgramData, 40, Confidence: LeftoverMatch.VendorApp, Include: false),
    ];

    private static void Expect(UninstallSession session, bool[] flags, BulkSelection state, int count, long size, string context)
    {
        var expected = Rows.Select((row, i) => row with { Include = flags[i] }).ToList();
        // Record equality also checks ids, paths, categories, sizes and confidence.
        Assert.True(expected.SequenceEqual(session.Items), $"{context} changes only the requested inclusion flags on the same rows");
        Assert.True(session.Bulk == state && session.Items.Count(i => i.Include) == count && session.SelectedSize == size && session.TotalSize == 190,
            $"{context} updates the mixed state, count and byte totals together");
    }

    [Fact]
    public void TheBulkBoxWalksThroughMixedFullEmptyAndBack()
    {
        var world = Results(First, rows: Rows);
        var session = world.Session;
        Expect(session, [true, true, false, false], BulkSelection.Some, 2, 120, "initial mixed results");
        session.SetAllIncluded(session.Bulk.NextInclude());
        Expect(session, [true, true, true, true], BulkSelection.All, 4, 190, "selecting all including optional rows");
        session.SetInclude(false, Rows[2].Id);
        Expect(session, [true, true, false, true], BulkSelection.Some, 3, 160, "unchecking one optional exception");
        session.SetAllIncluded(session.Bulk.NextInclude());
        Expect(session, [true, true, true, true], BulkSelection.All, 4, 190, "selecting all after an exception");
        session.SetAllIncluded(session.Bulk.NextInclude());
        Expect(session, [false, false, false, false], BulkSelection.None, 0, 0, "clearing a full selection");
        Assert.False(session.CanRemoveSelected);
        session.SetAllIncluded(session.Bulk.NextInclude());
        Expect(session, [true, true, true, true], BulkSelection.All, 4, 190, "selecting all from nothing");
        Assert.True(session.Phase == UninstallPhase.Results && session.CanRemoveSelected);
    }

    [Fact]
    public void AnEmptyResultStaysEmptyAndCannotEnableRemoval()
    {
        var world = Results(First, rows: []);
        foreach (var include in new[] { true, false })
        {
            world.Session.SetAllIncluded(include);
            Assert.Empty(world.Session.Items);
            Assert.Equal(BulkSelection.None, world.Session.Bulk);
            Assert.Equal(0, world.Session.SelectedSize);
            Assert.Equal(0, world.Session.TotalSize);
            Assert.False(world.Session.CanRemoveSelected);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BulkAndPerRowChangesAreBlockedWhileARemovalRuns(bool withPackageManager)
    {
        var world = Results(First, PackageAnswer.Managed("editor"), Rows);
        var session = world.Session;
        if (withPackageManager)
        {
            session.PackageOperation = new PackageManagerOperation("editor", IsUninstall: true, IsActive: true);
        }
        else
        {
            session.SetAllIncluded(false);
            session.SetInclude(true, Rows[1].Id);
            Assert.NotNull(session.BeginRemoval());
            Assert.Equal(UninstallPhase.Removing, session.Phase);
        }
        var before = session.Items.ToList();
        Assert.True(session.IsRemoving);
        Assert.Equal(withPackageManager, session.IsRemovingWithPackageManager);
        session.SetAllIncluded(true);
        session.SetAllIncluded(false);
        session.SetInclude(false, Rows[1].Id);
        session.SetInclude(true, Rows[2].Id);
        Assert.Equal(before, session.Items);
    }

    [Fact]
    public void EditingIsAllowedAgainOnceTheRemovalStops()
    {
        var world = Results(First, PackageAnswer.Managed("editor"), Rows);
        world.Session.PackageOperation = new PackageManagerOperation("editor", IsUninstall: true, IsActive: true);
        world.Session.SetAllIncluded(false);
        Assert.Equal(BulkSelection.Some, world.Session.Bulk);
        world.Session.PackageOperation = null;
        world.Session.SetAllIncluded(false);
        Assert.Equal(BulkSelection.None, world.Session.Bulk);
    }

    // MARK: Package confirmation

    [Fact]
    public void AConfirmationDescribesExactlyTheCheckedRowsOfTheCurrentProgram()
    {
        var world = Results(First, PackageAnswer.Managed("editor"), Rows);
        var session = world.Session;
        var mixed = session.RemovalConfirmation!;
        Assert.Equal("editor", mixed.PackageId);
        Assert.Equal(First.IdentityKey, mixed.TargetKey);
        Assert.Equal(2, mixed.SelectedIds.Count);
        Assert.True(session.ConfirmationIsValid(mixed));
        // Selecting extra rows invalidates the earlier confirmation, though the program and package stay removable.
        session.SetAllIncluded(true);
        Assert.True(session.CanRemoveSelected && session.SelectedPackage == "editor");
        Assert.False(session.ConfirmationIsValid(mixed));
        var full = session.RemovalConfirmation!;
        Assert.True(session.ConfirmationIsValid(full));
        // Keeping only the program is still legitimate, yet the old confirmation is stale even though the same program is selected again.
        session.SetAllIncluded(false);
        session.SetInclude(true, Rows[0].Id);
        Assert.True(session.CanRemoveSelected && session.SelectedPackage == "editor");
        Assert.False(session.ConfirmationIsValid(full));
        var current = session.RemovalConfirmation!;
        Assert.True(session.ConfirmationIsValid(current));
    }

    [Fact]
    public void AConfirmationForAnotherPackageOrProgramRunsNothing()
    {
        var world = Results(First, PackageAnswer.Managed("first"), Rows);
        var confirmation = world.Session.RemovalConfirmation!;
        Assert.False(world.Session.ConfirmationIsValid(confirmation with { PackageId = "second" }));
        Assert.False(world.Session.ConfirmationIsValid(confirmation with { TargetKey = Second.IdentityKey! }));
        Assert.False(world.Session.ConfirmationIsValid(confirmation, packageManagerBusy: true));
        Assert.True(world.Session.ConfirmationIsValid(confirmation));
        // The program itself changed under the checklist.
        world.Programs[First.IdentityKey!] = First with { RegistryLastWriteTicks = 5 };
        Assert.False(world.Session.ConfirmationIsValid(confirmation));
    }

    [Fact]
    public void ThereIsNoConfirmationWithoutAPackageOrWhileRemoving()
    {
        var plain = Results(First, PackageAnswer.Unmanaged, Rows);
        Assert.Null(plain.Session.RemovalConfirmation);
        var managed = Results(First, PackageAnswer.Managed("p"), Rows);
        managed.Session.PackageOperation = new PackageManagerOperation("p", IsUninstall: true, IsActive: true);
        Assert.Null(managed.Session.RemovalConfirmation);
    }

    // MARK: After the package manager

    [Fact]
    public void ProgramOnlyRemovalByThePackageManagerIsDoneAndCreditsItsSizeAfterConfirmedAbsence()
    {
        var world = Results(First, PackageAnswer.Managed("first"), [AppRow(size: 12)]);
        Assert.Equal(PackageFinish.Done, world.Session.FinishAfterPackageManager("first", ProbeStatus.NotFound));
        Assert.Equal(UninstallPhase.Done, world.Session.Phase);
        Assert.Equal(12, world.Session.Done?.Freed);
        Assert.False(world.Session.Done?.HasLeftovers);
        Assert.True(world.Session.PackageRemovedApplication);
        Assert.Null(world.Session.PackageId);
    }

    [Fact]
    public void WithLeftoversTheRestIsRemovedUnderThePackageFlag()
    {
        var world = Results(First, PackageAnswer.Managed("first"), [AppRow(size: 12), new Leftover(@"C:\Users\tester\AppData\Roaming\First", LeftoverCategory.Roaming, 3)]);
        Assert.Equal(PackageFinish.RemoveRest, world.Session.FinishAfterPackageManager("first", ProbeStatus.ParentNotFound));
        Assert.Equal(12, world.Session.PackageRemovalSize);
        Assert.False(world.Session.Items[0].Include);
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        // The ordinary removal may now start: the package is cleared and the program row is not taken twice.
        var start = world.Session.BeginRemoval();
        Assert.NotNull(start);
        Assert.Single(start.Chosen);
        Assert.Equal(LeftoverCategory.Roaming, start.Chosen[0].Category);
    }

    [Fact]
    public void AProgramLeftBehindIsSelectedAgainAndNotCredited()
    {
        var world = Results(First, PackageAnswer.Managed("first"), [AppRow(size: 12)]);
        Assert.Equal(PackageFinish.RemoveRest, world.Session.FinishAfterPackageManager("first", ProbeStatus.Exists));
        Assert.Equal(0, world.Session.PackageRemovalSize);
        Assert.True(world.Session.Items[0].Include);
        Assert.True(world.Session.PackageRemovedApplication);
    }

    [Fact]
    public void AFailedLookupIsNotProofOfRemoval()
    {
        var world = Results(First, PackageAnswer.Managed("first"), [AppRow(size: 12)]);
        Assert.Equal(PackageFinish.Failed, world.Session.FinishAfterPackageManager("first", ProbeStatus.AccessDenied));
        Assert.Equal(UninstallPhase.Done, world.Session.Phase);
        var done = world.Session.Done!;
        Assert.Equal(0, done.Freed);
        Assert.Single(done.Failed);
        Assert.True(done.Failed[0].Include);
        Assert.False(world.Session.PackageRemovedApplication);
    }

    [Fact]
    public void ACompletionThatIsNotForThisChecklistChangesNothing()
    {
        var world = Results(First, PackageAnswer.Managed("first"), [AppRow()]);
        Assert.Equal(PackageFinish.Ignored, world.Session.FinishAfterPackageManager("second", ProbeStatus.NotFound));
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        Assert.Equal("first", world.Session.PackageId);
        world.Session.SetAllIncluded(false);
        Assert.Equal(PackageFinish.Ignored, world.Session.FinishAfterPackageManager("first", ProbeStatus.NotFound));
    }

    // MARK: Cleanup offers (programs removed outside Notchly)

    private static CleanupOffer OfferFor(InstalledProgram program) => new(UninstallPolicy.SelectionFor(program)!, program.InstallLocation!);

    [Fact]
    public void AProgramAlreadyGoneNeedsAnOfferThatIsStillCurrent()
    {
        var world = new World(First);
        var offer = OfferFor(First);
        Assert.False(world.Session.Select(First, programAlreadyRemoved: true));
        Assert.Equal(Refusal.UnverifiedRecycleBinMove, world.Session.Refusal?.Refusal);
        Assert.False(world.Session.Select(First, offer, () => false));
        Assert.Equal(Refusal.UnverifiedRecycleBinMove, world.Session.Refusal?.Refusal);
        Assert.False(world.Session.Select(First, OfferFor(Second), () => true));
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
        Assert.True(world.Session.Select(First, offer, () => true));
        Assert.Equal(UninstallPhase.Scanning, world.Session.Phase);
        Assert.Null(world.Session.Refusal);
    }

    [Fact]
    public void ARunningPackageOperationBlocksAnOffer()
    {
        var world = new World(First);
        world.Session.PackageOperation = new PackageManagerOperation("other", IsUninstall: true, IsActive: true);
        Assert.False(world.Session.Select(First, OfferFor(First), () => true));
        Assert.Equal(Refusal.UnverifiedRecycleBinMove, world.Session.Refusal?.Refusal);
    }

    [Fact]
    public void APackageStillOwningTheOriginalInstallProtectsItsFiles()
    {
        var world = new World(First);
        world.Session.Select(First, OfferFor(First), () => true);
        var scan = world.Session.ActiveScan;
        world.Session.ScanFinished(scan, [new Leftover(@"C:\Users\tester\AppData\Roaming\First", LeftoverCategory.Roaming, 3, Include: false)]);
        world.Session.PackageAnswered(scan, PackageAnswer.Managed("first"));
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
        Assert.Equal(Refusal.UnverifiedRecycleBinMove, world.Session.Refusal?.Refusal);
        Assert.Null(world.Session.Target);
    }

    [Fact]
    public void AnOfferThatStopsBeingCurrentBeforeTheResultsShowIsDropped()
    {
        var world = new World(First);
        var current = true;
        world.Session.Select(First, OfferFor(First), () => current);
        var scan = world.Session.ActiveScan;
        current = false;
        world.Session.ScanFinished(scan, []);
        world.Session.PackageAnswered(scan, PackageAnswer.Unmanaged);
        Assert.Equal(UninstallPhase.Empty, world.Session.Phase);
        Assert.Equal(Refusal.UnverifiedRecycleBinMove, world.Session.Refusal?.Refusal);
    }

    private static (World world, List<Leftover> data) OfferResults(Func<bool> current)
    {
        var world = new World(First);
        world.Session.Select(First, OfferFor(First), current);
        var scan = world.Session.ActiveScan;
        var data = new List<Leftover>
        {
            new(@"C:\Users\tester\AppData\Roaming\First", LeftoverCategory.Roaming, 3, Include: false),
            new(@"C:\Users\tester\AppData\Local\First", LeftoverCategory.Local, 4, Include: false),
        };
        world.Session.ScanFinished(scan, data);
        world.Session.PackageAnswered(scan, PackageAnswer.Unmanaged);
        return (world, data);
    }

    [Fact]
    public void ACleanupOpensEveryRowUncheckedAndCannotRemoveUntilChosen()
    {
        var (world, _) = OfferResults(() => true);
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        Assert.All(world.Session.Items, i => Assert.False(i.Include));
        Assert.DoesNotContain(world.Session.Items, i => i.Category == LeftoverCategory.App);
        Assert.False(world.Session.CanRemoveSelected);
        world.Session.SetAllIncluded(world.Session.Bulk.NextInclude());
        Assert.True(world.Session.CanRemoveSelected);
    }

    [Fact]
    public void ACleanupRemovalAsksThePackageManagerOnceMoreAndContinuesOnlyOnACleanNo()
    {
        var (world, _) = OfferResults(() => true);
        world.Session.SetAllIncluded(true);
        var start = world.Session.BeginRemoval();
        Assert.NotNull(start);
        Assert.True(start.NeedsPackageRecheck);
        Assert.Equal(UninstallPhase.Removing, world.Session.Phase);
        var chosen = world.Session.ContinueOfferRemoval(start.Chosen, PackageAnswer.Unmanaged);
        Assert.Equal(start.Chosen, chosen);
        Assert.Equal(UninstallPhase.Removing, world.Session.Phase);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("managed")]
    public void AFailedOrPositivePackageRecheckPreservesTheData(string answer)
    {
        var (world, data) = OfferResults(() => true);
        world.Session.SetAllIncluded(true);
        var start = world.Session.BeginRemoval()!;
        var result = world.Session.ContinueOfferRemoval(start.Chosen, answer == "failed" ? PackageAnswer.Failed : PackageAnswer.Managed("first"));
        Assert.Null(result);
        Assert.Equal(UninstallPhase.Done, world.Session.Phase);
        Assert.Equal(0, world.Session.Done?.Freed);
        Assert.Equal(start.Chosen, world.Session.Done?.Failed);
    }

    [Fact]
    public void AReplacementArrivingAfterConfirmationKeepsTheProfile()
    {
        var current = true;
        var (world, _) = OfferResults(() => current);
        world.Session.SetAllIncluded(true);
        var start = world.Session.BeginRemoval()!;
        current = false;
        Assert.Null(world.Session.ContinueOfferRemoval(start.Chosen, PackageAnswer.Unmanaged));
        Assert.Equal(0, world.Session.Done?.Freed);
        Assert.Equal(2, world.Session.Done?.Failed.Count);
    }

    [Fact]
    public void AnOfferThatLapsedBeforeConfirmationEndsInADoneStateThatKeptEverything()
    {
        var current = true;
        var (world, _) = OfferResults(() => current);
        world.Session.SetAllIncluded(true);
        current = false;
        Assert.Null(world.Session.BeginRemoval());
        Assert.Equal(UninstallPhase.Done, world.Session.Phase);
        Assert.Equal(2, world.Session.Done?.Failed.Count);
        Assert.Equal(0, world.Session.Done?.Freed);
    }

    [Fact]
    public void AnUnsolicitedOfferNeverReplacesAChecklistInUse()
    {
        var world = Results(First);
        var offer = OfferFor(Second);
        Assert.False(world.Session.CanOfferCleanup(offer, offerIsCurrent: true));
        world.Session.BeginRemoval();
        Assert.False(world.Session.CanOfferCleanup(offer, true));
        world.Session.Complete(new UninstallDone(1, []));
        Assert.True(world.Session.CanOfferCleanup(offer, true));
        Assert.False(world.Session.CanOfferCleanup(offer, false));
        Assert.False(world.Session.CanOfferCleanup(OfferFor(First), true));
        world.Session.Reset();
        Assert.True(world.Session.CanOfferCleanup(OfferFor(First), true));
        world.Session.Select(Second);
        Assert.False(world.Session.CanOfferCleanup(OfferFor(First), true));
    }

    [Fact]
    public void AnotherProgramArrivingDuringAReviewPreservesTheTargetAndTheChoices()
    {
        var world = Results(Second, rows: Rows);
        world.Session.SetAllIncluded(false);
        var rows = world.Session.Items.ToList();
        Assert.False(world.Session.CanOfferCleanup(OfferFor(First), true));
        Assert.Equal("Second", world.Session.Target?.Name);
        Assert.Equal(UninstallPhase.Results, world.Session.Phase);
        Assert.Equal(rows, world.Session.Items);
    }
}
