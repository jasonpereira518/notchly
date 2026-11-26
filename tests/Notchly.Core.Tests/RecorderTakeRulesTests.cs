// SPDX-License-Identifier: GPL-3.0-or-later
// Ports of the take rows of upstream RecorderFeatureTests (folder naming, the orphan sweep, the import space margin) and the pure half
// of RecorderTakeStore (which files may be imported, what counts as owned). The file operations themselves are the caller's.
using Notchly.Core.Recorder;

namespace Notchly.Core.Tests;

public class RecorderTakeRulesTests
{
    private static readonly DateTime Now = new(2026, 7, 24, 12, 0, 0, DateTimeKind.Utc);

    // ---- Names -----------------------------------------------------------------------------------

    [Fact]
    public void ARecordingFolderNameRoundTripsItsId()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, RecorderTakeRules.TakeId(RecorderTakeRules.FolderName(id)));
    }

    [Fact]
    public void AFolderNameIsThePrefixAndAnUpperCaseId()
    {
        var id = Guid.Parse("7f2b1e0c-8b3a-4e43-9c66-0a8e0d8e2d11");
        Assert.Equal("Take-7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11", RecorderTakeRules.FolderName(id));
    }

    [Fact]
    public void ALowerCaseIdInAFolderNameIsStillRecognised() =>
        Assert.Equal(Guid.Parse("7f2b1e0c-8b3a-4e43-9c66-0a8e0d8e2d11"), RecorderTakeRules.TakeId("Take-7f2b1e0c-8b3a-4e43-9c66-0a8e0d8e2d11"));

    [Theory]
    [InlineData("Downloads")]
    [InlineData("")]
    [InlineData("Take-")]
    [InlineData("Take-not-a-guid")]
    [InlineData("take-7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11")]
    [InlineData("Take-7F2B1E0C8B3A4E439C660A8E0D8E2D11")]
    [InlineData("Take-{7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11}")]
    [InlineData("Take-7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11-extra")]
    [InlineData("My Take-7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11")]
    public void AnUnrelatedFolderIsNeverMistakenForARecording(string name) =>
        Assert.Null(RecorderTakeRules.TakeId(name));

    [Fact]
    public void TheTakeFilesHaveTheirFixedNames()
    {
        Assert.Equal("take.mp4", RecorderTakeRules.VideoName);
        Assert.Equal("system.wav", RecorderTakeRules.SystemAudioName);
        Assert.Equal("mic.wav", RecorderTakeRules.MicrophoneName);
        Assert.Equal("pointer.bin", RecorderTakeRules.PointerName);
        Assert.Equal("typing.bin", RecorderTakeRules.TypingName);
        Assert.Equal("edit.json", RecorderTakeRules.EditName);
        Assert.Equal("Take-", RecorderTakeRules.FolderPrefix);
    }

    [Fact]
    public void TheFilesOfATakeLiveInsideItsFolder()
    {
        var files = new RecorderTakeFiles(@"C:\Rec\Take-X");
        Assert.Equal(@"C:\Rec\Take-X\take.mp4", files.Video);
        Assert.Equal(@"C:\Rec\Take-X\system.wav", files.SystemAudio);
        Assert.Equal(@"C:\Rec\Take-X\mic.wav", files.Microphone);
        Assert.Equal(@"C:\Rec\Take-X\pointer.bin", files.Pointer);
        Assert.Equal(@"C:\Rec\Take-X\typing.bin", files.Typing);
        Assert.Equal(@"C:\Rec\Take-X\edit.json", files.Edit);
    }

    [Fact]
    public void EveryTakeFileNameIsDistinct()
    {
        string[] names = [RecorderTakeRules.VideoName, RecorderTakeRules.SystemAudioName, RecorderTakeRules.MicrophoneName,
            RecorderTakeRules.PointerName, RecorderTakeRules.TypingName, RecorderTakeRules.EditName];
        Assert.Equal(names.Length, names.Distinct().Count());
    }

    // ---- The sweep -------------------------------------------------------------------------------

    [Fact]
    public void TheSweepOnlyTakesWhatACrashOrAQuitLeftBehind()
    {
        Guid beingEdited = Guid.NewGuid(), leftBehind = Guid.NewGuid(), beingWritten = Guid.NewGuid(), deadOnArrival = Guid.NewGuid();
        var takes = new[]
        {
            new RecorderTakeFacts(beingEdited, Now.AddMinutes(-10), Now.AddMinutes(-12)),
            new RecorderTakeFacts(leftBehind, Now.AddDays(-3), Now.AddDays(-3)),
            new RecorderTakeFacts(beingWritten, null, Now.AddSeconds(-5)),
            new RecorderTakeFacts(deadOnArrival, null, Now.AddHours(-8)),
        };
        var swept = RecorderTakeRules.OrphanTakeIds(takes, Now).ToHashSet();
        Assert.Equal(new HashSet<Guid> { leftBehind, deadOnArrival }, swept);
        Assert.DoesNotContain(beingEdited, swept);
        Assert.DoesNotContain(beingWritten, swept);
    }

    [Fact]
    public void ARecordingWhoseEditorIsOpenIsNeverSweptWhateverItsAge()
    {
        var owned = Guid.NewGuid();
        var takes = new[] { new RecorderTakeFacts(owned, Now.AddDays(-30), Now.AddDays(-30)) };
        Assert.Empty(RecorderTakeRules.OrphanTakeIds(takes, Now, new HashSet<Guid> { owned }));
        Assert.Single(RecorderTakeRules.OrphanTakeIds(takes, Now));
    }

    [Fact]
    public void AnOwnedTakeWithNoMasterYetIsNotSweptEither()
    {
        var owned = Guid.NewGuid();
        var takes = new[] { new RecorderTakeFacts(owned, null, Now.AddDays(-2)) };
        Assert.Empty(RecorderTakeRules.OrphanTakeIds(takes, Now, new HashSet<Guid> { owned }));
    }

    [Theory]
    [InlineData(23.99, false)]
    [InlineData(24, false)]
    [InlineData(24.01, true)]
    [InlineData(100, true)]
    public void AFinishedTakeIsSweptOnlyAfterTwentyFourHours(double hours, bool swept)
    {
        var take = new RecorderTakeFacts(Guid.NewGuid(), Now.AddHours(-hours), Now.AddHours(-hours - 1));
        Assert.Equal(swept, RecorderTakeRules.OrphanTakeIds([take], Now).Count == 1);
    }

    [Theory]
    [InlineData(0.99, false)]
    [InlineData(1, false)]
    [InlineData(1.01, true)]
    [InlineData(8, true)]
    public void ATakeWithNoMasterIsSweptOnlyAfterAnHour(double hours, bool swept)
    {
        var take = new RecorderTakeFacts(Guid.NewGuid(), null, Now.AddHours(-hours));
        Assert.Equal(swept, RecorderTakeRules.OrphanTakeIds([take], Now).Count == 1);
    }

    [Fact]
    public void ATakeWeKnowNothingAboutIsLeftAlone() =>
        Assert.Empty(RecorderTakeRules.OrphanTakeIds([new RecorderTakeFacts(Guid.NewGuid(), null, null)], Now));

    [Fact]
    public void TheMastersAgeWinsOverTheFoldersWhenBothAreKnown()
    {
        // Created three days ago but its master was written ten minutes ago: still being worked on.
        var take = new RecorderTakeFacts(Guid.NewGuid(), Now.AddMinutes(-10), Now.AddDays(-3));
        Assert.Empty(RecorderTakeRules.OrphanTakeIds([take], Now));
    }

    [Fact]
    public void TheSweepAgesAreTwentyFourHoursAndOneHour()
    {
        Assert.Equal(TimeSpan.FromHours(24), RecorderTakeRules.OrphanMaxAge);
        Assert.Equal(TimeSpan.FromHours(1), RecorderTakeRules.UnwrittenMaxAge);
    }

    [Fact]
    public void AnEmptyListSweepsNothing() =>
        Assert.Empty(RecorderTakeRules.OrphanTakeIds([], Now));

    [Fact]
    public void TheSweepReportsEveryOrphanInOrder()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var takes = new[]
        {
            new RecorderTakeFacts(a, Now.AddDays(-2), null),
            new RecorderTakeFacts(Guid.NewGuid(), Now.AddMinutes(-1), null),
            new RecorderTakeFacts(b, null, Now.AddDays(-2)),
        };
        Assert.Equal([a, b], RecorderTakeRules.OrphanTakeIds(takes, Now));
    }

    // ---- Import space ------------------------------------------------------------------------------

    [Fact]
    public void VideoImportReservesEnoughFreeSpaceBeforeCopyingTheMaster()
    {
        Assert.False(RecorderTakeRules.CanImport(600_000_000, 1_000_000_000));
        Assert.True(RecorderTakeRules.CanImport(600_000_000, 1_100_000_000));
    }

    [Theory]
    [InlineData(100, 500_000_100, true)]
    [InlineData(100, 500_000_099, false)]
    [InlineData(100, 99, false)]
    [InlineData(0, 10_000_000_000, false)]
    [InlineData(-5, 10_000_000_000, false)]
    public void AnImportMustLeaveHalfAGigabyteFree(long size, long available, bool allowed) =>
        Assert.Equal(allowed, RecorderTakeRules.CanImport(size, available));

    [Fact]
    public void TheMarginIsTheFloorARunningRecordingStopsAt() =>
        Assert.Equal(RecorderSupport.MinimumFreeBytesToContinue, RecorderTakeRules.ImportFreeSpaceMargin);

    // ---- Import validation -------------------------------------------------------------------------

    [Fact]
    public void APlainFileThatFitsMayBeImported() =>
        Assert.Equal(RecorderImportDecision.Allowed,
            RecorderTakeRules.DecideImport(new RecorderImportSource(true, false, 1_000_000), 5_000_000_000));

    [Fact]
    public void AFolderOrDeviceIsNotAFile() =>
        Assert.Equal(RecorderImportDecision.NotARegularFile,
            RecorderTakeRules.DecideImport(new RecorderImportSource(false, false, 1_000_000), 5_000_000_000));

    [Fact]
    public void ALinkIsNeverFollowed() =>
        Assert.Equal(RecorderImportDecision.IsLink,
            RecorderTakeRules.DecideImport(new RecorderImportSource(true, true, 1_000_000), 5_000_000_000));

    [Fact]
    public void AnEmptyFileIsRefused() =>
        Assert.Equal(RecorderImportDecision.Empty,
            RecorderTakeRules.DecideImport(new RecorderImportSource(true, false, 0), 5_000_000_000));

    [Fact]
    public void AFileThatWouldFillTheDiskIsRefused() =>
        Assert.Equal(RecorderImportDecision.NotEnoughSpace,
            RecorderTakeRules.DecideImport(new RecorderImportSource(true, false, 600_000_000), 1_000_000_000));

    [Fact]
    public void ANonFileIsReportedBeforeALinkOrAnEmptySize() =>
        Assert.Equal(RecorderImportDecision.NotARegularFile,
            RecorderTakeRules.DecideImport(new RecorderImportSource(false, true, 0), 0));

    // ---- Ownership ---------------------------------------------------------------------------------

    private static RecorderTakeOwnershipFacts Good(string folder) => new(folder, true, false, true, false, 1234);

    [Fact]
    public void ATakeInsideItsExactPrivateFolderIsOwned()
    {
        var id = Guid.NewGuid();
        var folder = Path.Combine(@"C:\Recordings", RecorderTakeRules.FolderName(id));
        Assert.True(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(folder)));
    }

    [Fact]
    public void OwnershipIgnoresCaseSlashStyleAndATrailingSeparator()
    {
        var id = Guid.NewGuid();
        var folder = @"c:/recordings/" + RecorderTakeRules.FolderName(id).ToLowerInvariant() + "/";
        Assert.True(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(folder)));
    }

    [Fact]
    public void AFolderForAnotherIdIsNotOwned()
    {
        var folder = Path.Combine(@"C:\Recordings", RecorderTakeRules.FolderName(Guid.NewGuid()));
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", Guid.NewGuid(), Good(folder)));
    }

    [Fact]
    public void AFolderOutsideTheStoreIsNotOwned()
    {
        var id = Guid.NewGuid();
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(Path.Combine(@"D:\Elsewhere", RecorderTakeRules.FolderName(id)))));
    }

    [Fact]
    public void ANestedFolderIsNotOwned()
    {
        var id = Guid.NewGuid();
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(Path.Combine(@"C:\Recordings\Sub", RecorderTakeRules.FolderName(id)))));
    }

    [Fact]
    public void ALinkedFolderOrMasterIsNotOwned()
    {
        var id = Guid.NewGuid();
        var folder = Path.Combine(@"C:\Recordings", RecorderTakeRules.FolderName(id));
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(folder) with { FolderIsLink = true }));
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(folder) with { MasterIsLink = true }));
    }

    [Fact]
    public void AMissingOrEmptyMasterIsNotOwned()
    {
        var id = Guid.NewGuid();
        var folder = Path.Combine(@"C:\Recordings", RecorderTakeRules.FolderName(id));
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(folder) with { MasterIsRegularFile = false }));
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(folder) with { MasterSize = 0 }));
        Assert.False(RecorderTakeRules.OwnsTake(@"C:\Recordings", id, Good(folder) with { FolderIsDirectory = false }));
    }

    // ---- Preset pictures ----------------------------------------------------------------------------

    [Fact]
    public void APresetPictureIsExactlyOneFileInsideAnIdFolderOfTheStore()
    {
        var store = @"C:\Notchly\RecorderPresetImages";
        var id = Guid.NewGuid();
        var path = Path.Combine(store, RecorderTakeRules.ImageFolderName(id), "logo.png");
        Assert.True(RecorderTakeRules.IsPresetImagePath(store, path));
        Assert.True(RecorderTakeRules.IsPresetImagePath(store + "\\", path.Replace('\\', '/')));
    }

    [Theory]
    [InlineData(@"C:\Notchly\RecorderPresetImages\logo.png")]
    [InlineData(@"C:\Notchly\RecorderPresetImages\not-a-guid\logo.png")]
    [InlineData(@"C:\Elsewhere\7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11\logo.png")]
    [InlineData(@"C:\Notchly\RecorderPresetImages\7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11\sub\logo.png")]
    [InlineData(@"C:\Notchly\RecorderPresetImages\7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11\")]
    [InlineData(@"C:\Notchly\RecorderPresetImages\7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11")]
    [InlineData(@"C:\Notchly\RecorderPresetImagesX\7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11\logo.png")]
    [InlineData(@"C:\Notchly\RecorderPresetImages\..\7F2B1E0C-8B3A-4E43-9C66-0A8E0D8E2D11\logo.png")]
    public void AnythingElseIsNotAPresetPicture(string path) =>
        Assert.False(RecorderTakeRules.IsPresetImagePath(@"C:\Notchly\RecorderPresetImages", path));
}
