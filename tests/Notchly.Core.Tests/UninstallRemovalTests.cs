// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the removal decisions exercised by upstream Tests/UninstallerTrashTests.swift ("manual removal rechecks the target between the
// app and data rows", "confirmation rereads owners and moves only exclusive data", "manual confirmation preserves all selected data once
// another primary copy exists", the failed-row bookkeeping) and of the dedupe, safety filter and sort of AppUninstaller.collect. Upstream
// ran the real removal against a disposable home with a fake Trash; here every look at the disk is a fact the test hands the run.
using Notchly.Core.Uninstall;
using Xunit;

namespace Notchly.Core.Tests;

public class UninstallRemovalTests
{
    private const string Roaming = @"C:\Users\tester\AppData\Roaming";
    private const string Local = @"C:\Users\tester\AppData\Local";

    private sealed class Scene
    {
        public bool TargetCurrent = true;
        public bool TargetAbsent;
        public bool? OfferCurrent;
        public bool TargetRemovedByPackageManager;
        public long AlreadyFreed;
        public ProbeStatus ProbeResult = ProbeStatus.Exists;
        public Func<Leftover, bool> Safe = _ => true;
        public RemovalClaims Claims = new(Set("fam"), Set("ev"), true);

        public RemovalFacts Facts() => new()
        {
            TargetIsCurrent = () => TargetCurrent,
            TargetConfirmedAbsent = () => TargetAbsent,
            Probe = _ => ProbeResult,
            StillSafe = item => Safe(item),
            OfferIsCurrent = OfferCurrent is { } current ? () => OfferCurrent ?? current : null,
            TargetRemovedByPackageManager = TargetRemovedByPackageManager,
            AlreadyFreed = AlreadyFreed,
            Claims = Claims,
        };
    }

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.OrdinalIgnoreCase);

    private static Leftover App(long size = 100) => new(@"C:\Program Files\Editor", LeftoverCategory.App, size);

    private static Leftover Data(string name, string? owner = "fam", string? evidence = null, long size = 10) =>
        new(Roaming + @"\" + name, LeftoverCategory.Roaming, size, owner, evidence, LeftoverMatch.Exact);

    // MARK: Decisions before anything is touched

    [Fact]
    public void TheProgramRowIsExemptFromTheOwnershipCheckAndDataRowsAreNot()
    {
        var scene = new Scene();
        var owned = Data("owned");
        var shared = Data("shared", owner: "other");
        var nobody = Data("nobody", owner: null);
        var badEvidence = Data("evidence", evidence: "not-exclusive");
        var goodEvidence = Data("good", evidence: "ev");
        var run = new RemovalRun([App(), owned, shared, nobody, badEvidence, goodEvidence], scene.Facts());
        Assert.Equal(RemovalDecision.Remove, run.Next(run.Chosen[0]));
        Assert.Equal(RemovalDecision.Remove, run.Next(owned));
        Assert.Equal(RemovalDecision.Fail, run.Next(shared));
        Assert.Equal(RemovalDecision.Fail, run.Next(nobody));
        Assert.Equal(RemovalDecision.Fail, run.Next(badEvidence));
        Assert.Equal(RemovalDecision.Remove, run.Next(goodEvidence));
        Assert.Equal([shared, nobody, badEvidence], run.Failed);
    }

    [Fact]
    public void AProgramThatChangedBeforeTheRunKeepsEverything()
    {
        var scene = new Scene { TargetCurrent = false };
        var run = new RemovalRun([App(), Data("a")], scene.Facts());
        Assert.Equal(RemovalDecision.Fail, run.Next(run.Chosen[0]));
        Assert.Equal(RemovalDecision.Fail, run.Next(run.Chosen[1]));
        var done = run.Finish();
        Assert.Equal(0, done.Freed);
        Assert.Equal(2, done.Failed.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTargetIsRecheckedBetweenTheProgramAndTheDataRows(bool reinstalled)
    {
        var scene = new Scene();
        var data = Data("profile");
        var run = new RemovalRun([App(), data], scene.Facts());
        Assert.Equal(RemovalDecision.Remove, run.Next(run.Chosen[0]));
        run.Report(run.Chosen[0], RemovalOutcome.Removed);
        // Afterwards only this uninstall's own removal can explain the program's absence; a replacement means keep the data.
        scene.TargetAbsent = !reinstalled;
        scene.TargetCurrent = reinstalled;
        Assert.Equal(reinstalled ? RemovalDecision.Fail : RemovalDecision.Remove, run.Next(data));
        Assert.Equal(reinstalled, run.Failed.Contains(data));
    }

    [Fact]
    public void AProgramTheInstallerAlreadyRemovedLetsItsDataGoOnlyWhileTheAbsenceHolds()
    {
        var scene = new Scene { TargetRemovedByPackageManager = true, TargetAbsent = true, TargetCurrent = false, AlreadyFreed = 90 };
        var data = Data("profile");
        var run = new RemovalRun([data], scene.Facts());
        Assert.Equal(90, run.Freed);
        Assert.Equal(RemovalDecision.Remove, run.Next(data));
        scene.TargetAbsent = false;
        Assert.Equal(RemovalDecision.Fail, run.Next(data));
    }

    [Fact]
    public void WithoutConfirmedAbsenceThePackageManagersRemovalGrantsNothing()
    {
        var scene = new Scene { TargetRemovedByPackageManager = true, TargetAbsent = false, TargetCurrent = false };
        var data = Data("profile");
        var run = new RemovalRun([data], scene.Facts());
        Assert.Equal(RemovalDecision.Fail, run.Next(data));
    }

    [Fact]
    public void AnItemThatChangedSinceTheScanIsFailedUnlessItIsConfirmedGone()
    {
        var scene = new Scene { Safe = _ => false, ProbeResult = ProbeStatus.NotFound };
        var data = Data("gone", size: 7);
        var run = new RemovalRun([data], scene.Facts());
        Assert.Equal(RemovalDecision.CountFreed, run.Next(data));
        Assert.Equal(7, run.Freed);
        foreach (var status in new[] { ProbeStatus.Exists, ProbeStatus.AccessDenied, ProbeStatus.NotADirectory, ProbeStatus.Error })
        {
            scene.ProbeResult = status;
            var other = new RemovalRun([data], scene.Facts());
            Assert.Equal(RemovalDecision.Fail, other.Next(data));
            Assert.Equal(0, other.Freed);
        }
        scene.ProbeResult = ProbeStatus.ParentNotFound;
        Assert.Equal(RemovalDecision.CountFreed, new RemovalRun([data], scene.Facts()).Next(data));
    }

    // MARK: What happened

    [Fact]
    public void BytesAreFreedOnlyForRowsThatWentOrAreConfirmedGone()
    {
        var scene = new Scene();
        var a = Data("a", size: 5);
        var b = Data("b", size: 6);
        var c = Data("c", size: 7);
        var d = Data("d", size: 8);
        var run = new RemovalRun([App(30), a, b, c, d], scene.Facts());
        run.Report(run.Chosen[0], RemovalOutcome.Removed);
        run.Report(a, RemovalOutcome.Removed);
        run.Report(b, RemovalOutcome.AlreadyAbsent);
        run.Report(c, RemovalOutcome.Failed);
        run.Report(d, RemovalOutcome.Failed);
        var done = run.Finish();
        Assert.Equal(30 + 5 + 6, done.Freed);
        Assert.Equal([c, d], done.Failed);
    }

    [Fact]
    public void ARowThatNeedsAdministratorRightsIsRetriedOnceInOneBatch()
    {
        var scene = new Scene();
        var a = Data("a", size: 5);
        var b = Data("b", size: 6);
        var run = new RemovalRun([a, b], scene.Facts());
        run.Report(a, RemovalOutcome.NeedsElevation);
        run.Report(b, RemovalOutcome.NeedsElevation);
        Assert.Empty(run.Failed);
        // b changed while the batch was assembled: it is kept back before the prompt.
        scene.Safe = item => item == a;
        var batch = run.ElevationBatch();
        Assert.Equal([a], batch);
        Assert.Equal([b], run.Failed);
        // Whatever is confirmed gone afterwards counts as freed; whatever still exists is a failure.
        scene.ProbeResult = ProbeStatus.NotFound;
        run.ReportElevated(a);
        Assert.Equal(5, run.Freed);
        var again = new RemovalRun([a], scene.Facts());
        scene.ProbeResult = ProbeStatus.Exists;
        again.ReportElevated(a);
        Assert.Equal([a], again.Failed);
        Assert.Equal(0, again.Freed);
    }

    [Fact]
    public void TheBatchIsEmptyWhenNothingNeededElevation()
    {
        var run = new RemovalRun([Data("a")], new Scene().Facts());
        Assert.Empty(run.ElevationBatch());
    }

    [Fact]
    public void ABatchRowIsKeptBackWhenTheProgramNoLongerAllowsIt()
    {
        var scene = new Scene();
        var a = Data("a");
        var run = new RemovalRun([a], scene.Facts());
        run.Report(a, RemovalOutcome.NeedsElevation);
        scene.TargetCurrent = false;
        Assert.Empty(run.ElevationBatch());
        Assert.Equal([a], run.Failed);
    }

    // MARK: Cleanup of a program removed elsewhere

    [Fact]
    public void ACleanupTakesOnlyDataRowsAndOnlyWhileTheOfferHolds()
    {
        var scene = new Scene { OfferCurrent = true, TargetCurrent = false };
        var data = Data("profile");
        var run = new RemovalRun([data, App()], scene.Facts());
        Assert.Equal(RemovalDecision.Remove, run.Next(data));
        Assert.Equal(RemovalDecision.Fail, run.Next(run.Chosen[1]));
        scene.OfferCurrent = false;
        Assert.Equal(RemovalDecision.Fail, run.Next(data));
    }

    [Fact]
    public void ACleanupNeverRetriesWithAdministratorRights()
    {
        var scene = new Scene { OfferCurrent = true };
        var data = Data("profile");
        var run = new RemovalRun([data], scene.Facts());
        run.Report(data, RemovalOutcome.NeedsElevation);
        Assert.Empty(run.ElevationBatch());
        Assert.Equal([data], run.Failed);
    }

    // MARK: Claims

    private static KnownProgram K(string path, string id) => new(path, id);

    [Fact]
    public void NothingIsClaimedWithoutTheOriginalProgramOrAnOwner()
    {
        var rows = new[] { Data("a", owner: "fam") };
        const string path = @"C:\Program Files\Editor";
        var none = RemovalClaims.Compute(false, false, rows, "fam", path, []);
        Assert.False(none.MayClaimSharedData);
        Assert.Empty(none.ExclusiveOwnerIds);
        var noOwners = RemovalClaims.Compute(true, false, [Data("a", owner: null)], "fam", path, []);
        Assert.False(noOwners.MayClaimSharedData);
    }

    [Fact]
    public void ExclusiveOwnersAndEvidenceAreWhatNoOtherProgramCarries()
    {
        const string path = @"C:\Program Files\Editor";
        var rows = new[] { Data("a", owner: "fam", evidence: "ev"), Data("b", owner: "fam2", evidence: "ev2") };
        var known = new[] { K(path, "fam"), K(@"C:\Program Files\Other", "fam2") };
        var claims = RemovalClaims.Compute(true, false, rows, "fam", path, known);
        Assert.True(claims.MayClaimSharedData);
        Assert.Equal(Set("fam"), claims.ExclusiveOwnerIds);
        Assert.Equal(Set("ev", "ev2"), claims.ExclusiveEvidenceIds);
    }

    [Fact]
    public void WhenAnotherCopyOwnsThePrimaryIdentifierNothingSharedIsClaimed()
    {
        const string path = @"C:\Program Files\Editor";
        var rows = new[] { Data("a", owner: "fam") };
        var known = new[] { K(path, "fam"), K(@"D:\Portable\Editor", "fam") };
        var claims = RemovalClaims.Compute(true, false, rows, "fam", path, known);
        Assert.True(claims.MayClaimSharedData);
        Assert.Empty(claims.ExclusiveOwnerIds);
        // A program the installer removed may still claim, as long as its absence was confirmed.
        Assert.True(RemovalClaims.Compute(false, true, rows, "fam", path, [K(path, "fam")]).MayClaimSharedData);
    }

    [Fact]
    public void AnOwnerSharedWithAnotherInstalledProgramKeepsItsRowsBack()
    {
        const string path = @"C:\Program Files\Editor";
        var owned = Data("owned", owner: "fam");
        var shared = Data("shared", owner: "famShared");
        var known = new[] { K(path, "fam"), K(path, "famShared"), K(@"C:\Program Files\Reader", "famShared") };
        var claims = RemovalClaims.Compute(true, false, [owned, shared], "fam", path, known);
        var scene = new Scene { Claims = claims };
        var run = new RemovalRun([owned, shared], scene.Facts());
        Assert.Equal(RemovalDecision.Remove, run.Next(owned));
        Assert.Equal(RemovalDecision.Fail, run.Next(shared));
    }

    // MARK: Dedupe, safety filter and order

    private static LeftoverMatching.Candidate Candidate(string path, LeftoverMatch confidence, bool include,
        LeftoverCategory category = LeftoverCategory.Roaming) =>
        new(path, category, "fam", null, confidence, include);

    [Fact]
    public void ExactDuplicatesAndNestedPathsAreDropped()
    {
        var found = LeftoverResults.Dedupe([
            Candidate(Roaming + @"\Editor", LeftoverMatch.Exact, true),
            Candidate(Roaming + @"\Editor", LeftoverMatch.Exact, true),
            Candidate(Roaming + @"\Editor\cache", LeftoverMatch.NameToken, false),
            Candidate(Roaming + @"\EDITOR\logs\", LeftoverMatch.NameToken, false),
            Candidate(Local + @"\Editor", LeftoverMatch.NameToken, false),
        ]);
        Assert.Equal([Local + @"\Editor", Roaming + @"\Editor"], found.Select(c => c.Path).OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public void ARelatedParentIsDroppedWhenAnExactRowLiesBelowItButItsSiblingsStay()
    {
        var found = LeftoverResults.Dedupe([
            Candidate(Roaming + @"\Editor", LeftoverMatch.NameToken, false),
            Candidate(Roaming + @"\Editor\cache", LeftoverMatch.Exact, true),
            Candidate(Roaming + @"\EDITOR\logs\", LeftoverMatch.NameToken, false),
        ]);
        Assert.Equal([Roaming + @"\EDITOR\logs\", Roaming + @"\Editor\cache"], found.Select(c => c.Path).OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public void AnExactMatchUpgradesARelatedOneAtTheSamePathAndKeepsItChecked()
    {
        var found = LeftoverResults.Dedupe([
            Candidate(Roaming + @"\Editor", LeftoverMatch.NameToken, false),
            Candidate(Roaming + @"\editor", LeftoverMatch.Exact, true),
        ]);
        var only = Assert.Single(found);
        Assert.Equal(LeftoverMatch.Exact, only.Confidence);
        Assert.True(only.Include);
    }

    [Fact]
    public void ACheckedRowStaysCheckedWhenAnUncheckedDuplicateArrivesLater()
    {
        var found = LeftoverResults.Dedupe([
            Candidate(Roaming + @"\A", LeftoverMatch.Exact, true),
            Candidate(Roaming + @"\A", LeftoverMatch.Exact, false),
        ]);
        Assert.True(Assert.Single(found).Include);
    }

    [Fact]
    public void ARelatedParentOfAnExactRowIsDroppedButSiblingsRemain()
    {
        var found = LeftoverResults.Dedupe([
            Candidate(Roaming + @"\Browser", LeftoverMatch.NameToken, false),
            Candidate(Roaming + @"\Browser\com.vendor", LeftoverMatch.Exact, true),
            Candidate(Roaming + @"\Browser Beta", LeftoverMatch.NameToken, false),
        ]);
        Assert.Equal([Roaming + @"\Browser Beta", Roaming + @"\Browser\com.vendor"], found.Select(c => c.Path).OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public void NothingOutsideTheScannedRootsEverReachesTheRemovalList()
    {
        var candidates = new[]
        {
            Candidate(Roaming + @"\Editor", LeftoverMatch.NameToken, false),
            Candidate(@"C:\Users\tester\Documents\Editor", LeftoverMatch.NameToken, false),
            Candidate(Roaming, LeftoverMatch.NameToken, false),
            Candidate(Roaming + @"\..\Documents\x", LeftoverMatch.NameToken, false),
            Candidate(@"C:\", LeftoverMatch.NameToken, false),
            Candidate(@"HKCU\Software\Contoso\Editor", LeftoverMatch.NameToken, false, LeftoverCategory.Registry),
            Candidate(@"HKCU\Software\..\Evil", LeftoverMatch.NameToken, false, LeftoverCategory.Registry),
            Candidate(@"HKLM\SOFTWARE\Contoso", LeftoverMatch.NameToken, false, LeftoverCategory.Registry),
            Candidate(@"\Contoso\Updater", LeftoverMatch.NameToken, false, LeftoverCategory.Task),
        };
        var safe = LeftoverResults.Safe(candidates, [Roaming, Local], [@"HKCU\Software", @"\"]);
        Assert.Equal([Roaming + @"\Editor", @"HKCU\Software\Contoso\Editor", @"\Contoso\Updater"], safe.Select(c => c.Path));
    }

    [Fact]
    public void ALinkOnTheWayRemovesACandidateFromTheList()
    {
        var candidates = new[]
        {
            Candidate(Roaming + @"\Editor", LeftoverMatch.NameToken, false),
            Candidate(Roaming + @"\Linked\Editor", LeftoverMatch.NameToken, false),
        };
        var safe = LeftoverResults.Safe(candidates, [Roaming], [], p => p == Roaming + @"\Linked");
        Assert.Equal([Roaming + @"\Editor"], safe.Select(c => c.Path));
    }

    [Fact]
    public void TheProgramComesFirstThenTheGroupsInOrderLargestFirst()
    {
        var sorted = LeftoverResults.Sort([
            new Leftover(@"C:\x\task", LeftoverCategory.Task, 1),
            new Leftover(@"C:\x\small", LeftoverCategory.Roaming, 10),
            new Leftover(@"C:\x\local", LeftoverCategory.Local, 500),
            new Leftover(@"C:\x\big", LeftoverCategory.Roaming, 300),
            new Leftover(@"C:\x\app", LeftoverCategory.App, 5),
            new Leftover(@"C:\x\pkg", LeftoverCategory.PackageData, 1),
        ]);
        Assert.Equal(["app", "big", "small", "local", "pkg", "task"], sorted.Select(i => i.Name));
    }

    [Fact]
    public void ALeftoverIsNamedByItsLastPathComponent()
    {
        Assert.Equal("Editor", new Leftover(Roaming + @"\Contoso\Editor\").Name);
        Assert.Equal("Run", new Leftover(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run").Name);
        Assert.NotEqual(new Leftover("a").Id, new Leftover("a").Id);
    }
}
