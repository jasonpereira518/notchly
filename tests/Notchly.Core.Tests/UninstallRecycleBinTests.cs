// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Tests/UninstallerTrashTests.swift (witnessed Trash moves, discarded downloads, intervening events, unrelated inodes,
// the last-copy rule, trusted install roots) rewritten for the Recycle Bin, plus tests for the new RemovalWatch that replaces
// TrashAppWatcher's intent. Upstream ran FSEvents against a disposable home; here the rename records and every look at the disk are
// plain values. Trash becomes Recycle Bin, .app becomes a program folder, the inode becomes a file ID (FileStamp.Index).
using Notchly.Core.Uninstall;
using Xunit;
using static Notchly.Core.Tests.UninstallFixtures;

namespace Notchly.Core.Tests;

public class UninstallRecycleBinTests
{
    private const string Bin = @"C:\$Recycle.Bin\S-1-5-21-1";
    private const string Original = @"C:\Program Files\Editor";
    private const string Recycled = Bin + @"\$R1A2B3C";

    private static readonly InstalledProgram EditorProgram = Desktop("Editor", location: Original);

    private sealed class Disk
    {
        public readonly Dictionary<string, ProbeStatus> Probes = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Selection?> Selections = new(StringComparer.OrdinalIgnoreCase);
        public long? Volume = 7;
        public List<string> Roots = [@"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\tester\AppData\Local\Programs"];

        public Disk()
        {
            Selections[Original] = UninstallPolicy.SelectionFor(EditorProgram);
            Probes[Original] = ProbeStatus.NotFound;
        }

        public MoveFacts Facts() => new(
            Roots,
            [Bin],
            path => Probes.GetValueOrDefault(path, ProbeStatus.NotFound),
            path => Selections.GetValueOrDefault(path),
            _ => Volume);
    }

    private static FileStamp Stamp(long id = 5) => new(7, id);

    private static RecycleBinMove? Witness(Disk disk, string source, ulong destinationEvent = 101, long destinationId = 5, long sourceId = 5)
    {
        var events = new RecycleRenames();
        _ = events.Accept(source, sourceId, 100, Stamp(sourceId), disk.Facts());
        return events.Accept(Recycled, destinationId, destinationEvent, Stamp(destinationId), disk.Facts());
    }

    // MARK: Where things live

    [Theory]
    [InlineData(Bin + @"\$R1A2B3C", true)]
    [InlineData(Bin + @"\$R1A2B3C\child", false)]
    [InlineData(Bin, false)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21-2\$R1", false)]
    [InlineData(@"C:\Users\tester\Downloads\Editor", false)]
    [InlineData(@"c:\$recycle.bin\s-1-5-21-1\$r1", true)]
    public void OnlyDirectChildrenOfTheRecycleBinCount(string path, bool inBin)
    {
        Assert.Equal(inBin, RecycleBin.IsInRecycleBin(path, [Bin]));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Editor", true)]
    [InlineData(@"C:\Program Files (x86)\Editor", true)]
    [InlineData(@"C:\Users\tester\AppData\Local\Programs\Editor", true)]
    [InlineData(@"C:\Program Files", false)]
    [InlineData(@"C:\Users\tester\Downloads\Editor", false)]
    [InlineData(Bin + @"\$R1A2B3C", false)]
    [InlineData(Bin + @"\Old Stuff\Editor", false)]
    public void ARecycleBinPathAloneNeverGrantsOwnershipOfSharedData(string path, bool trusted)
    {
        Assert.Equal(trusted, RecycleBin.IsInTrustedInstallRoot(path, new Disk().Roots));
    }

    [Fact]
    public void TheTrustedRootsComeFromTheMachine()
    {
        Assert.Equal([@"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\tester\AppData\Local\Programs"],
            RecycleBin.TrustedRoots(@"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\tester\AppData\Local"));
        Assert.Equal(2, RecycleBin.TrustedRoots(@"C:\Program Files", null, @"C:\L").Count);
    }

    // MARK: Witnessed moves

    [Fact]
    public void AMoveFromTheProgramFilesFolderToTheRecycleBinIsRecognised()
    {
        var move = Witness(new Disk(), Original);
        Assert.NotNull(move);
        Assert.Equal(Original, move.OriginalPath);
        Assert.Equal(UninstallPolicy.SelectionFor(EditorProgram), move.Selection);
        Assert.Equal(move.Selection, move.ToOffer().Selection);
        Assert.Equal(Original, move.ToOffer().OriginalPath);
    }

    [Fact]
    public void DiscardedDownloadsInterveningMovesAndUnrelatedIdsGrantNoOwnership()
    {
        var disk = new Disk();
        // A download that is deleted never was in a trusted root.
        Assert.Null(Witness(disk, @"C:\Users\tester\Downloads\Editor"));
        // Another event came between the two sides of the rename.
        Assert.Null(Witness(disk, Original, destinationEvent: 103));
        // The destination carries another file ID.
        Assert.Null(Witness(disk, Original, destinationId: 6));
        // An id of zero is no id at all.
        Assert.Null(Witness(disk, Original, destinationId: 0, sourceId: 0));
    }

    [Fact]
    public void ALostEventOrAnUpdateReplacingTheOriginalGrantsNothing()
    {
        var disk = new Disk();
        var events = new RecycleRenames();
        events.Accept(Original, 5, 100, Stamp(), disk.Facts());
        events.Reset();
        Assert.Null(events.Accept(Recycled, 5, 101, Stamp(), disk.Facts()));
        // Two sources in a row: only the last can pair.
        events.Accept(Original, 5, 100, Stamp(), disk.Facts());
        events.Accept(@"C:\Program Files\Other", 6, 101, Stamp(6), disk.Facts());
        Assert.Null(events.Accept(Recycled, 5, 102, Stamp(), disk.Facts()));
        // The pair is consumed: the same destination cannot pair twice.
        var paired = Witness(disk, Original);
        Assert.NotNull(paired);
        Assert.Null(new RecycleRenames().Accept(Recycled, 5, 101, Stamp(), disk.Facts()));
    }

    [Fact]
    public void ANewSourceReplacesTheOldOne()
    {
        var disk = new Disk();
        var events = new RecycleRenames();
        events.Accept(Original, 5, 100, Stamp(), disk.Facts());
        // The next record is itself in a trusted root: it becomes the new source, and nothing is installed there to offer.
        Assert.Null(events.Accept(@"C:\Program Files\Other", 6, 101, Stamp(6), disk.Facts()));
        Assert.Null(events.Accept(Recycled, 6, 102, Stamp(6), disk.Facts()));
    }

    [Fact]
    public void TheEventNumberWrapsAroundWithoutBreakingThePair()
    {
        var disk = new Disk();
        var events = new RecycleRenames();
        events.Accept(Original, 5, ulong.MaxValue, Stamp(), disk.Facts());
        Assert.NotNull(events.Accept(Recycled, 5, 0, Stamp(), disk.Facts()));
    }

    [Fact]
    public void AMoveMustCheckOutOnTheDiskToo()
    {
        var disk = new Disk();
        // The original still exists, or cannot be read: not confirmed gone.
        foreach (var status in new[] { ProbeStatus.Exists, ProbeStatus.AccessDenied, ProbeStatus.Error })
        {
            disk.Probes[Original] = status;
            Assert.Null(Witness(disk, Original));
        }
        disk.Probes[Original] = ProbeStatus.ParentNotFound;
        Assert.NotNull(Witness(disk, Original));
        // No accepted program is installed there.
        disk.Selections[Original] = null;
        Assert.Null(Witness(disk, Original));
    }

    [Fact]
    public void AMoveAcrossVolumesIsNotARenameOfTheSameFolder()
    {
        var disk = new Disk { Volume = 8 };
        Assert.Null(Witness(disk, Original));
        disk.Volume = null;
        Assert.Null(Witness(disk, Original));
    }

    [Fact]
    public void OnlyAPlainNonHiddenFolderThatLandedDirectlyInTheBinCounts()
    {
        var disk = new Disk();
        // Hidden component, a parent segment, or a destination that is not in the bin.
        Assert.Null(RecycleBinMove.TryCreate(@"C:\Program Files\.staging\Editor", Recycled, 5, Stamp(), disk.Facts()));
        Assert.Null(RecycleBinMove.TryCreate(@"C:\Program Files\x\..\Editor", Recycled, 5, Stamp(), disk.Facts()));
        Assert.Null(RecycleBinMove.TryCreate(Original, @"C:\Users\tester\Downloads\Editor", 5, Stamp(), disk.Facts()));
        Assert.Null(RecycleBinMove.TryCreate(Original, Bin + @"\Folder\Editor", 5, Stamp(), disk.Facts()));
        Assert.Null(RecycleBinMove.TryCreate(@"C:\Users\tester\Downloads\Editor", Recycled, 5, Stamp(), disk.Facts()));
        Assert.Null(RecycleBinMove.TryCreate("", Recycled, 5, Stamp(), disk.Facts()));
        Assert.NotNull(RecycleBinMove.TryCreate(Original, Recycled, 5, Stamp(), disk.Facts()));
    }

    // MARK: Staying current and the last copy

    [Fact]
    public void AMoveStaysCurrentOnlyWhileTheOriginalIsAbsentAndTheEntryUnchanged()
    {
        var disk = new Disk();
        var move = Witness(disk, Original)!;
        var lookup = Lookup(EditorProgram);
        Assert.True(move.IsCurrent(disk.Facts().Probe, lookup));
        // Replaced: a new copy arrived at the original path.
        disk.Probes[Original] = ProbeStatus.Exists;
        Assert.False(move.IsCurrent(disk.Facts().Probe, lookup));
        disk.Probes[Original] = ProbeStatus.NotFound;
        // The program's entry changed or vanished.
        Assert.False(move.IsCurrent(disk.Facts().Probe, Lookup()));
        Assert.False(move.IsCurrent(disk.Facts().Probe, Lookup(EditorProgram with { RegistryLastWriteTicks = 200 })));
    }

    [Fact]
    public void ARunningProgramOrALiveRegisteredCopyIsNotTheLastCopy()
    {
        var disk = new Disk();
        var move = Witness(disk, Original)!;
        var lookup = Lookup(EditorProgram);
        var facts = disk.Facts();
        Assert.True(move.IsLastCopy([], running: false, facts, lookup, _ => null));
        Assert.False(move.IsLastCopy([], running: true, facts, lookup, _ => null));
        // A copy that is registered and still on disk, even in Downloads.
        var copy = @"C:\Users\tester\Downloads\Editor Copy";
        disk.Probes[copy] = ProbeStatus.Exists;
        Assert.False(move.IsLastCopy([copy], false, disk.Facts(), lookup, _ => EditorCode));
        Assert.False(move.IsLastCopy([copy], false, disk.Facts(), lookup, _ => null));
    }

    [Fact]
    public void OtherRegisteredPathsThatAreGoneInTheBinOrNowSomethingElseDoNotCount()
    {
        var disk = new Disk();
        var program = Desktop("Editor", code: EditorCode, location: Original);
        disk.Selections[Original] = UninstallPolicy.SelectionFor(program);
        var move = Witness(disk, Original)!;
        var lookup = Lookup(program);
        var gone = @"C:\Program Files\Editor Old";
        disk.Probes[gone] = ProbeStatus.NotFound;
        var binned = Bin + @"\$R9";
        disk.Probes[binned] = ProbeStatus.Exists;
        var reused = @"C:\Program Files\Reused";
        disk.Probes[reused] = ProbeStatus.Exists;
        Assert.True(move.IsLastCopy([gone, binned], false, disk.Facts(), lookup, _ => null));
        Assert.True(move.IsLastCopy([reused], false, disk.Facts(), lookup, _ => "{99999999-0000-0000-0000-000000000000}"));
        Assert.False(move.IsLastCopy([reused], false, disk.Facts(), lookup, _ => EditorCode.ToUpperInvariant()));
    }

    // MARK: Removal watch

    private static InstalledProgram P(string name, string? key = null, string? code = null, string publisher = "Contoso", string version = "1.0") =>
        Desktop(name, key: key ?? name, code: code, publisher: publisher) with { Version = version };

    [Fact]
    public void AProgramThatDisappearedIsReported()
    {
        var editor = P("Editor");
        var reader = P("Reader");
        Assert.Equal([editor], RemovalWatch.Vanished([editor, reader], [reader]));
        Assert.Equal([editor, reader], RemovalWatch.Vanished([editor, reader], []));
        Assert.Empty(RemovalWatch.Vanished([], [editor]));
        Assert.Empty(RemovalWatch.Vanished([editor], [editor]));
    }

    [Fact]
    public void AVersionBumpUnderTheSameKeyIsNotARemoval()
    {
        var editor = P("Editor", version: "1.0");
        Assert.Empty(RemovalWatch.Vanished([editor], [P("Editor", version: "2.0") with { RegistryLastWriteTicks = 500 }]));
    }

    [Fact]
    public void AReinstallThatBringsBackTheSameProductCodeOrFamilyIsNotARemoval()
    {
        var before = P("Editor", key: "{AAAA}", code: "{AAAAAAAA-0000-0000-0000-000000000000}");
        var rekeyed = P("Something Else", key: "{BBBB}", code: "{aaaaaaaa-0000-0000-0000-000000000000}", publisher: "Other");
        Assert.Empty(RemovalWatch.Vanished([before], [rekeyed]));
        var packagedBefore = Packaged("Editor", EditorFamily, "Contoso.Editor_1.0.0.0_x64__8wekyb3d8bbwe");
        var packagedAfter = Packaged("Editor", EditorFamily, "Contoso.Editor_2.0.0.0_x64__8wekyb3d8bbwe");
        Assert.Empty(RemovalWatch.Vanished([packagedBefore], [packagedAfter]));
        Assert.Equal([packagedBefore], RemovalWatch.Vanished([packagedBefore], []));
    }

    [Fact]
    public void AnUpgradeThatReKeyedTheEntryButKeptNameAndPublisherIsNotARemoval()
    {
        var before = P("Editor", key: "Editor_1.0");
        var after = P("Editor", key: "Editor_2.0");
        Assert.Empty(RemovalWatch.Vanished([before], [after]));
        Assert.Equal([before], RemovalWatch.Vanished([before], [P("Editor", key: "Editor_2.0", publisher: "Fabrikam")]));
    }

    [Fact]
    public void UpdatesAndAddOnsComeAndGoWithTheirProgram()
    {
        var update = P("Update for Editor (KB5001234)");
        var addOn = P("Editor Language Pack") with { ParentKeyName = "Editor" };
        Assert.Empty(RemovalWatch.Vanished([update, addOn], []));
    }

    [Fact]
    public void ADuplicateListingIsReportedOnce()
    {
        var editor = P("Editor");
        Assert.Single(RemovalWatch.Vanished([editor, editor with { Version = "1.1" }], []));
    }

    [Fact]
    public void OnlyOrdinaryProgramsAreOffered()
    {
        Assert.True(RemovalWatch.ShouldOffer(P("Editor")));
        Assert.True(RemovalWatch.ShouldOffer(Packaged()));
        Assert.False(RemovalWatch.ShouldOffer(P("Editor") with { IsSystemComponent = true }));
        Assert.False(RemovalWatch.ShouldOffer(P("Microsoft Visual C++ 2015-2022 Redistributable (x64)")));
        Assert.False(RemovalWatch.ShouldOffer(P("Notchly")));
        Assert.False(RemovalWatch.ShouldOffer(P("Update for X (KB1234567)")));
        Assert.False(RemovalWatch.ShouldOffer(P("Editor") with { UninstallCommand = null }));
        Assert.False(RemovalWatch.ShouldOffer(P("Editor"), new UninstallContext(IsReparsePoint: _ => true)));
    }

    [Fact]
    public void AnOfferWaitsForAnIdleChecklistAndAProgramThatIsReallyGone()
    {
        var editor = P("Editor");
        var world = new UninstallSession(Lookup(P("Reader")));
        Assert.True(RemovalWatch.CanOfferNow(world, editor, [P("Reader")], running: false));
        Assert.False(RemovalWatch.CanOfferNow(world, editor, [P("Reader")], running: true));
        // Another copy is still installed.
        Assert.False(RemovalWatch.CanOfferNow(world, editor, [P("Editor", key: "Editor")], running: false));
        Assert.False(RemovalWatch.CanOfferNow(world, P("Editor") with { IsSystemComponent = true }, [], running: false));
        // The person is using the checklist.
        var reader = P("Reader");
        Assert.True(world.Select(reader));
        Assert.False(RemovalWatch.CanOfferNow(world, editor, [], running: false));
        // Once the checklist is dismissed, offers resume.
        world.Reset();
        Assert.True(RemovalWatch.CanOfferNow(world, editor, [], running: false));
    }
}
