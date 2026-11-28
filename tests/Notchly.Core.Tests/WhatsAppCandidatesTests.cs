// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for WhatsAppCandidates (upstream WhatsAppDownloadManager.swift: which files qualify, the Candidate flags, selection and
// exclusion edits, the counts, the sort order and the re-check cleanSelected makes before it trashes a file). Upstream has no
// dedicated tests for the manager; every rule here is pinned from the Swift source.
using Notchly.Core.ManagedDownloads;
using Xunit;

namespace Notchly.Core.Tests;

public class WhatsAppCandidatesTests
{
    private const string Downloads = @"C:\Users\test\Downloads";
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Old = Now.AddDays(-10);
    private static readonly DateTimeOffset Recent = Now.AddDays(-1);

    private static readonly WhatsAppCandidateLocation Top = WhatsAppCandidateLocation.TopLevel(Downloads);
    private static readonly IReadOnlySet<string> NoExclusions = new HashSet<string>();

    private static WhatsAppCleanupSettings Settings(
        int days = 7, bool includeExisting = false, DateTimeOffset? start = null, WhatsAppDownloadCategory[]? categories = null) =>
        new(days, categories is null ? WhatsAppDownloadSupport.DefaultCategories : new HashSet<WhatsAppDownloadCategory>(categories),
            includeExisting, start);

    private static DownloadFileFacts Facts(
        string name = "IMG-1.jpg", string? folder = null, string id = "1:100", long size = 1000, DateTimeOffset? created = null,
        DateTimeOffset? modified = null, DateTimeOffset? downloaded = null, bool directory = false, bool reparse = false,
        bool hidden = false, bool system = false, bool attributed = true) =>
        new(Path.Combine(folder ?? Downloads, name), id, size, created ?? Old, modified ?? Old, downloaded, directory, reparse, hidden, system, attributed);

    private static WhatsAppCandidate? Evaluate(
        DownloadFileFacts facts, WhatsAppCleanupSettings? settings = null, WhatsAppCandidateLocation? location = null,
        IReadOnlySet<string>? excluded = null) =>
        WhatsAppCandidates.Evaluate(facts, location ?? Top, settings ?? Settings(), excluded ?? NoExclusions, Now, Utc);

    private static WhatsAppCandidate Candidate(
        string id, long size = 100, bool rules = true, bool automatic = false, bool excluded = false, bool include = false,
        DateTimeOffset? downloaded = null, string name = "a.jpg") =>
        new(id, Path.Combine(Downloads, name), size, downloaded ?? Old, Old, WhatsAppDownloadCategory.Image, Downloads, false, false,
            rules, automatic, excluded, include);

    // MARK: Which files qualify

    [Fact]
    public void ARegularAttributedOldImageIsACandidateWithEveryFlagFilledIn()
    {
        var candidate = Evaluate(Facts());
        Assert.NotNull(candidate);
        Assert.Equal("1:100", candidate.Id);
        Assert.Equal(Path.Combine(Downloads, "IMG-1.jpg"), candidate.Path);
        Assert.Equal("IMG-1.jpg", candidate.Name);
        Assert.Equal(1000, candidate.Size);
        Assert.Equal(WhatsAppDownloadCategory.Image, candidate.Category);
        Assert.Equal(Old, candidate.DownloadedAt);
        Assert.Equal(Old, candidate.ModifiedAt);
        Assert.Equal(Downloads, candidate.ManagedRoot);
        Assert.False(candidate.AllowsDescendants);
        Assert.False(candidate.Organized);
        Assert.True(candidate.EligibleForRules);
        Assert.False(candidate.EligibleForAutomaticCleanup);
        Assert.False(candidate.Excluded);
        Assert.True(candidate.Include);
    }

    [Fact]
    public void TheZoneIdentifierTimeBeatsTheCreationTime()
    {
        var candidate = Evaluate(Facts(created: Old, downloaded: Recent));
        Assert.NotNull(candidate);
        Assert.Equal(Recent, candidate.DownloadedAt);
        Assert.False(candidate.EligibleForRules);
        Assert.False(candidate.Include);
    }

    [Fact]
    public void WithoutAZoneIdentifierTimeTheCreationTimeIsTheDownloadTime() =>
        Assert.Equal(Old.AddDays(-3), Evaluate(Facts(created: Old.AddDays(-3), downloaded: null))!.DownloadedAt);

    [Fact]
    public void AFileNotAttributedToWhatsAppIsNeverACandidate() => Assert.Null(Evaluate(Facts(attributed: false)));

    [Fact]
    public void AFolderIsNeverACandidate() => Assert.Null(Evaluate(Facts("Photos", directory: true)));

    [Fact]
    public void ALinkJunctionOrPlaceholderIsNeverACandidate() => Assert.Null(Evaluate(Facts(reparse: true)));

    [Fact]
    public void AHiddenFileIsNeverACandidate() => Assert.Null(Evaluate(Facts(hidden: true)));

    [Fact]
    public void ASystemFileIsNeverACandidate() => Assert.Null(Evaluate(Facts(system: true)));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AFileWhoseIdCouldNotBeReadIsNeverACandidate(string id) => Assert.Null(Evaluate(Facts(id: id)));

    [Fact]
    public void ASubfolderOfDownloadsIsNeverScanned() =>
        Assert.Null(Evaluate(Facts(folder: Path.Combine(Downloads, "Chats"))));

    [Fact]
    public void AFileInAnotherFolderIsNeverScanned() =>
        Assert.Null(Evaluate(Facts(folder: @"C:\Users\test\Documents")));

    [Theory]
    [InlineData("photo.jpg.crdownload")]
    [InlineData("photo.jpg.part")]
    [InlineData("photo.jpg.partial")]
    [InlineData("photo.jpg.tmp")]
    [InlineData("photo.jpg.download")]
    [InlineData("photo.jpg.opdownload")]
    [InlineData("Unconfirmed 123456.crdownload")]
    [InlineData("Unconfirmed 123456.jpg")]
    public void ADownloadStillInProgressIsNeverACandidate(string name) => Assert.Null(Evaluate(Facts(name)));

    [Fact]
    public void ADisabledCategoryIsListedButNeverSelected()
    {
        var candidate = Evaluate(Facts("clip.mp4"), Settings(categories: [WhatsAppDownloadCategory.Image]));
        Assert.NotNull(candidate);
        Assert.Equal(WhatsAppDownloadCategory.Video, candidate.Category);
        Assert.False(candidate.EligibleForRules);
        Assert.False(candidate.Include);
    }

    [Fact]
    public void ANegativeSizeCountsAsZero() => Assert.Equal(0, Evaluate(Facts(size: -5))!.Size);

    [Fact]
    public void ACandidateKeepsAnExcludedIdOutOfTheSelectionButStaysEligible()
    {
        var candidate = Evaluate(Facts(), excluded: new HashSet<string> { "1:100" })!;
        Assert.True(candidate.Excluded);
        Assert.True(candidate.EligibleForRules);
        Assert.False(candidate.Include);
    }

    [Fact]
    public void AnExclusionOfAnotherIdChangesNothing() =>
        Assert.True(Evaluate(Facts(), excluded: new HashSet<string> { "1:101", "2:100" })!.Include);

    [Fact]
    public void ARecentEditPostponesCleanupAtTheCandidateLevel()
    {
        var candidate = Evaluate(Facts(created: Old, modified: Recent))!;
        Assert.False(candidate.EligibleForRules);
        Assert.False(candidate.Include);
    }

    [Fact]
    public void ThePathIsStoredNormalised() =>
        Assert.Equal(Path.Combine(Downloads, "a.jpg"), Evaluate(Facts("a.jpg") with { Path = @"c:/Users/test/Downloads/./sub/../a.jpg" })!.Path, ignoreCase: true);

    // MARK: Automation

    [Fact]
    public void WithoutIncludeExistingOnlyFilesAfterTheStartDateAreAutomatic()
    {
        Assert.False(Evaluate(Facts(), Settings(start: Recent))!.EligibleForAutomaticCleanup);
        Assert.True(Evaluate(Facts(), Settings(start: Old))!.EligibleForAutomaticCleanup);
        Assert.True(Evaluate(Facts(), Settings(start: Old.AddDays(-1)))!.EligibleForAutomaticCleanup);
        Assert.False(Evaluate(Facts(), Settings(start: null))!.EligibleForAutomaticCleanup);
    }

    [Fact]
    public void IncludeExistingAdmitsEveryOldMatch() =>
        Assert.True(Evaluate(Facts(), Settings(includeExisting: true, start: Recent))!.EligibleForAutomaticCleanup);

    [Fact]
    public void AnOrganizedFileIsReviewableButNeverAutomatic()
    {
        var facts = Facts("a.jpg", folder: @"C:\Sorted\Images");
        var candidate = Evaluate(facts, Settings(includeExisting: true), WhatsAppCandidateLocation.OrganizedAt(facts.Path))!;
        Assert.True(candidate.Organized);
        Assert.True(candidate.EligibleForRules);
        Assert.False(candidate.EligibleForAutomaticCleanup);
        Assert.True(candidate.Include);
        Assert.Equal(@"C:\Sorted\Images", candidate.ManagedRoot);
    }

    [Fact]
    public void AnOrganizedLocationIsTheFilesOwnFolder()
    {
        var location = WhatsAppCandidateLocation.OrganizedAt(@"C:\Sorted\2026-11\a.jpg");
        Assert.Equal(@"C:\Sorted\2026-11", location.ManagedRoot);
        Assert.True(location.Organized);
        Assert.False(location.AllowsDescendants);
        Assert.True(WhatsAppCandidates.Qualifies(Facts("a.jpg", folder: @"C:\Sorted\2026-11"), location));
        Assert.False(WhatsAppCandidates.Qualifies(Facts("a.jpg", folder: @"C:\Sorted"), location));
    }

    [Fact]
    public void ALocationThatAllowsDescendantsAcceptsDeepFilesButNotTheRootsOwnChildrenElsewhere()
    {
        var location = new WhatsAppCandidateLocation(Downloads, AllowsDescendants: true);
        Assert.True(WhatsAppCandidates.Qualifies(Facts(folder: Path.Combine(Downloads, "a", "b")), location));
        Assert.True(WhatsAppCandidates.Qualifies(Facts(), location));
        Assert.False(WhatsAppCandidates.Qualifies(Facts(folder: @"C:\Users\test\Downloads2"), location));
    }

    // MARK: Settings

    [Fact]
    public void StoredSettingsAreSanitisedWhenRead()
    {
        var settings = WhatsAppCleanupSettings.FromStored(3, "audio,bogus,image", true, 1_700_000_000);
        Assert.Equal(7, settings.RetentionDays);
        Assert.True(settings.Categories.SetEquals([WhatsAppDownloadCategory.Audio, WhatsAppDownloadCategory.Image]));
        Assert.True(settings.IncludeExisting);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), settings.AutomaticStartDate);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void ANonPositiveStartStampMeansNoStartDate(double stamp) =>
        Assert.Null(WhatsAppCleanupSettings.FromStored(7, null, false, stamp).AutomaticStartDate);

    [Fact]
    public void AMissingCategoriesSettingMeansImageVideoAudio() =>
        Assert.Equal(WhatsAppDownloadSupport.DefaultCategories, WhatsAppCleanupSettings.FromStored(7, null, false, 0).Categories);

    // MARK: Sorting and scanning

    [Fact]
    public void CandidatesAreSortedNewestFirstThenByNameIgnoringCase()
    {
        var sorted = WhatsAppCandidates.Sorted([
            Candidate("1", downloaded: Old, name: "b.jpg"),
            Candidate("2", downloaded: Old.AddDays(1), name: "z.jpg"),
            Candidate("3", downloaded: Old, name: "A.jpg"),
            Candidate("4", downloaded: Old.AddDays(-1), name: "a.jpg"),
        ]);
        Assert.Equal(["2", "3", "1", "4"], sorted.Select(candidate => candidate.Id).ToArray());
    }

    [Fact]
    public void ScanKeepsOnlyQualifyingFilesAndSortsThem()
    {
        var files = new (DownloadFileFacts, WhatsAppCandidateLocation)[]
        {
            (Facts("b.jpg", id: "1:2", created: Old), Top),
            (Facts("a.jpg", id: "1:1", created: Old), Top),
            (Facts("newer.jpg", id: "1:3", created: Old.AddDays(1)), Top),
            (Facts("c.jpg", id: "1:4", attributed: false), Top),
            (Facts("d.jpg.crdownload", id: "1:5"), Top),
            (Facts("sub", id: "1:6", directory: true), Top),
        };
        var found = WhatsAppCandidates.Scan(files, Settings(), NoExclusions, Now, Utc);
        Assert.Equal(["newer.jpg", "a.jpg", "b.jpg"], found.Select(candidate => candidate.Name).ToArray());
    }

    // MARK: Counts

    private static readonly IReadOnlyList<WhatsAppCandidate> Mixed =
    [
        Candidate("1", size: 100, rules: true, automatic: true, include: true),
        Candidate("2", size: 200, rules: true, automatic: false, include: true),
        Candidate("3", size: 400, rules: true, automatic: true, excluded: true),
        Candidate("4", size: 800, rules: false, automatic: false),
    ];

    [Fact]
    public void SelectedCountAndBytesFollowTheCheckboxes()
    {
        Assert.Equal(2, WhatsAppCandidates.SelectedCount(Mixed));
        Assert.Equal(300, WhatsAppCandidates.SelectedBytes(Mixed));
    }

    [Fact]
    public void EligibleCountsSkipExcludedFiles()
    {
        Assert.Equal(2, WhatsAppCandidates.EligibleCount(Mixed));
        Assert.Equal(1, WhatsAppCandidates.AutomaticEligibleCount(Mixed));
    }

    [Fact]
    public void TotalBytesCountsEveryCandidate() => Assert.Equal(1500, WhatsAppCandidates.TotalBytes(Mixed));

    [Fact]
    public void CountsOfNothingAreZero()
    {
        Assert.Equal(0, WhatsAppCandidates.SelectedCount([]));
        Assert.Equal(0, WhatsAppCandidates.SelectedBytes([]));
        Assert.Equal(0, WhatsAppCandidates.TotalBytes([]));
    }

    [Fact]
    public void SelectedBytesDoNotOverflowAnInt() =>
        Assert.Equal(6_000_000_000L, WhatsAppCandidates.SelectedBytes([
            Candidate("1", size: 3_000_000_000L, include: true), Candidate("2", size: 3_000_000_000L, include: true)]));

    // MARK: Selection

    [Fact]
    public void ACheckboxToggleChangesOnlyItsRow()
    {
        var after = WhatsAppCandidates.SetInclude(Mixed, "4", true);
        Assert.True(after.Single(candidate => candidate.Id == "4").Include);
        Assert.Equal(3, WhatsAppCandidates.SelectedCount(after));
        Assert.False(WhatsAppCandidates.SetInclude(Mixed, "1", false).Single(candidate => candidate.Id == "1").Include);
    }

    [Fact]
    public void AnExcludedRowCannotBeChecked() =>
        Assert.False(WhatsAppCandidates.SetInclude(Mixed, "3", true).Single(candidate => candidate.Id == "3").Include);

    [Fact]
    public void AnUnknownIdChangesNothing() => Assert.Equal(Mixed, WhatsAppCandidates.SetInclude(Mixed, "nope", true));

    [Fact]
    public void SelectRulesChecksExactlyTheEligibleNotExcludedRows()
    {
        var after = WhatsAppCandidates.SelectRules(Mixed);
        Assert.Equal(["1", "2"], after.Where(candidate => candidate.Include).Select(candidate => candidate.Id).ToArray());
    }

    [Fact]
    public void SelectAutomaticRulesChecksExactlyTheAutomaticNotExcludedRows()
    {
        var after = WhatsAppCandidates.SelectAutomaticRules(Mixed);
        Assert.Equal(["1"], after.Where(candidate => candidate.Include).Select(candidate => candidate.Id).ToArray());
        Assert.Equal(WhatsAppCandidates.AutomaticEligibleCount(Mixed), WhatsAppCandidates.SelectedCount(after));
    }

    [Fact]
    public void SelectRulesUnchecksWhatTheRulesDoNotCover()
    {
        var all = Mixed.Select(candidate => candidate with { Include = true }).ToList();
        Assert.Equal(2, WhatsAppCandidates.SelectedCount(WhatsAppCandidates.SelectRules(all)));
    }

    [Fact]
    public void ExcludingARowMarksAndUnchecksIt()
    {
        var after = WhatsAppCandidates.Exclude(Mixed, "1").Single(candidate => candidate.Id == "1");
        Assert.True(after.Excluded);
        Assert.False(after.Include);
    }

    [Fact]
    public void RemovingAnExclusionChecksTheRowWhenTheRulesCoverIt()
    {
        var covered = WhatsAppCandidates.RemoveExclusion(Mixed, "3").Single(candidate => candidate.Id == "3");
        Assert.False(covered.Excluded);
        Assert.True(covered.Include);
        var uncovered = WhatsAppCandidates.RemoveExclusion(WhatsAppCandidates.Exclude(Mixed, "4"), "4").Single(candidate => candidate.Id == "4");
        Assert.False(uncovered.Excluded);
        Assert.False(uncovered.Include);
    }

    [Fact]
    public void StoredExclusionsAreASortedSetOfIds()
    {
        Assert.Equal(new[] { "1:1", "1:2", "9:1" }, WhatsAppCandidates.ExclusionsAfterAdding(["9:1", "1:2"], "1:1").ToArray());
        Assert.Equal(new[] { "1:2" }, WhatsAppCandidates.ExclusionsAfterAdding(["1:2"], "1:2").ToArray());
        Assert.Equal(new[] { "1:2" }, WhatsAppCandidates.ExclusionsAfterRemoving(["9:1", "1:2"], "9:1").ToArray());
        Assert.Equal(new[] { "1:2" }, WhatsAppCandidates.ExclusionsAfterRemoving(["1:2"], "7:7").ToArray());
        Assert.Empty(WhatsAppCandidates.ExclusionsAfterRemoving(["1:2"], "1:2"));
    }

    // MARK: Cleanup

    [Fact]
    public void ChosenAreTheCheckedRows() =>
        Assert.Equal(["1", "2"], WhatsAppCandidates.Chosen(Mixed).Select(candidate => candidate.Id).ToArray());

    [Fact]
    public void ACleanupStepFailsWhenTheFileIsGoneOrChangedIdentity()
    {
        var original = Candidate("1", include: true);
        Assert.Equal(WhatsAppCleanupStep.Fail, WhatsAppCandidates.CleanupStep(original, null, false));
        Assert.Equal(WhatsAppCleanupStep.Fail, WhatsAppCandidates.CleanupStep(original, Candidate("2"), false));
        Assert.Equal(WhatsAppCleanupStep.Fail, WhatsAppCandidates.CleanupStep(original, null, true));
    }

    [Fact]
    public void AManualCleanupTrashesAnyFileThatStillMatches() =>
        Assert.Equal(WhatsAppCleanupStep.Trash, WhatsAppCandidates.CleanupStep(
            Candidate("1", include: true), Candidate("1", automatic: false), automatic: false));

    [Fact]
    public void AnUnattendedCleanupSkipsAFileTheAutomationNoLongerCovers()
    {
        var original = Candidate("1", automatic: true, include: true);
        Assert.Equal(WhatsAppCleanupStep.Skip, WhatsAppCandidates.CleanupStep(original, Candidate("1", automatic: false), automatic: true));
        Assert.Equal(WhatsAppCleanupStep.Trash, WhatsAppCandidates.CleanupStep(original, Candidate("1", automatic: true), automatic: true));
    }

    [Fact]
    public void ACleanupNeedsSomethingChosenAndNoCleanupRunning()
    {
        Assert.True(WhatsAppCandidates.CanClean(WhatsAppManagerPhase.Results, Mixed));
        Assert.False(WhatsAppCandidates.CanClean(WhatsAppManagerPhase.Results, [Candidate("1")]));
        Assert.False(WhatsAppCandidates.CanClean(WhatsAppManagerPhase.Cleaning, Mixed));
        Assert.False(WhatsAppCandidates.CanClean(WhatsAppManagerPhase.Results, []));
    }

    [Fact]
    public void AScanMayStartUnlessOneIsScanningOrCleaning()
    {
        Assert.True(WhatsAppCandidates.CanScan(WhatsAppManagerPhase.Idle));
        Assert.True(WhatsAppCandidates.CanScan(WhatsAppManagerPhase.Results));
        Assert.True(WhatsAppCandidates.CanScan(WhatsAppManagerPhase.Done(1, 2, 3)));
        Assert.True(WhatsAppCandidates.CanScan(WhatsAppManagerPhase.FailedScan));
        Assert.False(WhatsAppCandidates.CanScan(WhatsAppManagerPhase.Scanning));
        Assert.False(WhatsAppCandidates.CanScan(WhatsAppManagerPhase.Cleaning));
    }

    [Fact]
    public void TrashedRowsLeaveTheList() =>
        Assert.Equal(["2", "4"], WhatsAppCandidates.AfterCleanup(Mixed, new HashSet<string> { "1", "3" }).Select(candidate => candidate.Id).ToArray());

    [Fact]
    public void PhasesCarryTheirCounts()
    {
        var done = WhatsAppManagerPhase.Done(4, 9_000_000_000L, 1);
        Assert.Equal(WhatsAppManagerPhaseKind.Done, done.Kind);
        Assert.Equal((4, 9_000_000_000L, 1), (done.Moved, done.Bytes, done.Failed));
        Assert.True(WhatsAppManagerPhase.Scanning.IsBusy);
        Assert.True(WhatsAppManagerPhase.Cleaning.IsBusy);
        Assert.False(done.IsBusy);
        Assert.NotEqual(WhatsAppManagerPhase.Done(4, 9, 1), WhatsAppManagerPhase.Done(4, 9, 2));
        Assert.Equal(WhatsAppManagerPhase.Idle, WhatsAppManagerPhase.Idle);
    }
}
