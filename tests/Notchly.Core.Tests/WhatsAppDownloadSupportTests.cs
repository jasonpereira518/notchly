// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the WhatsApp checks of upstream Tests/AppManagementFeatureTests.swift (buckets, partial downloads, retention, direct
// children and descendants, organizer stability, the seven day undo window, the folder layouts, volume identity) over WhatsAppDownloadSupport,
// plus the Windows rules: extension lists, browser temp names, the "2026-11" month folder, destination naming. Dates keep the
// upstream test's shape (now = the 20th at 12:00, old = the 10th, recent = the 19th) in UTC.
using Notchly.Core.ManagedDownloads;
using Xunit;

namespace Notchly.Core.Tests;

public class WhatsAppDownloadSupportTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static DateTimeOffset At(int day, int hour = 12, int minute = 0, int month = 7) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Now = At(20);
    private static readonly DateTimeOffset Old = At(10);
    private static readonly DateTimeOffset Recent = At(19);

    private static readonly IReadOnlySet<WhatsAppDownloadCategory> Images = new HashSet<WhatsAppDownloadCategory> { WhatsAppDownloadCategory.Image };

    // MARK: Raw values and categories

    [Fact]
    public void CategoryRawValuesAreThePersistedOnes()
    {
        Assert.Equal(["image", "video", "audio", "document", "archive", "other"],
            WhatsAppDownloadSupport.AllCategories.Select(category => category.ToRaw()).ToArray());
        Assert.Equal(["flat", "category", "month"],
            new[] { WhatsAppOrganizerLayout.Flat, WhatsAppOrganizerLayout.Category, WhatsAppOrganizerLayout.Month }.Select(layout => layout.ToRaw()).ToArray());
        Assert.Equal(["trashNew", "keepBoth", "replaceExisting"],
            new[] { WhatsAppDuplicateAction.TrashNew, WhatsAppDuplicateAction.KeepBoth, WhatsAppDuplicateAction.ReplaceExisting }.Select(action => action.ToRaw()).ToArray());
    }

    [Fact]
    public void RawValuesParseBackAndUnknownOnesAreNull()
    {
        foreach (var category in WhatsAppDownloadSupport.AllCategories) Assert.Equal(category, WhatsAppRawValues.TryParseCategory(category.ToRaw()));
        foreach (var layout in Enum.GetValues<WhatsAppOrganizerLayout>()) Assert.Equal(layout, WhatsAppRawValues.TryParseLayout(layout.ToRaw()));
        foreach (var action in Enum.GetValues<WhatsAppDuplicateAction>()) Assert.Equal(action, WhatsAppRawValues.TryParseDuplicateAction(action.ToRaw()));
        Assert.Null(WhatsAppRawValues.TryParseCategory("Image"));
        Assert.Null(WhatsAppRawValues.TryParseCategory(""));
        Assert.Null(WhatsAppRawValues.TryParseCategory(null));
        Assert.Null(WhatsAppRawValues.TryParseLayout("Flat"));
        Assert.Null(WhatsAppRawValues.TryParseLayout("year"));
        Assert.Null(WhatsAppRawValues.TryParseDuplicateAction("trashnew"));
        Assert.Null(WhatsAppRawValues.TryParseDuplicateAction(null));
    }

    [Fact]
    public void TheDefaultCategoriesAreImageVideoAudioAndTheOrganizersAreAllSix()
    {
        Assert.Equal(3, WhatsAppDownloadSupport.DefaultCategories.Count);
        Assert.Contains(WhatsAppDownloadCategory.Image, WhatsAppDownloadSupport.DefaultCategories);
        Assert.Contains(WhatsAppDownloadCategory.Video, WhatsAppDownloadSupport.DefaultCategories);
        Assert.Contains(WhatsAppDownloadCategory.Audio, WhatsAppDownloadSupport.DefaultCategories);
        Assert.Equal(6, WhatsAppDownloadSupport.DefaultOrganizerCategories.Count);
    }

    [Theory]
    [InlineData("photo.jpg", WhatsAppDownloadCategory.Image)]
    [InlineData("photo.jpeg", WhatsAppDownloadCategory.Image)]
    [InlineData("IMG-20260101-WA0001.JPG", WhatsAppDownloadCategory.Image)]
    [InlineData("sticker.webp", WhatsAppDownloadCategory.Image)]
    [InlineData("shot.png", WhatsAppDownloadCategory.Image)]
    [InlineData("live.heic", WhatsAppDownloadCategory.Image)]
    [InlineData("clip.mp4", WhatsAppDownloadCategory.Video)]
    [InlineData("clip.MOV", WhatsAppDownloadCategory.Video)]
    [InlineData("clip.3gp", WhatsAppDownloadCategory.Video)]
    [InlineData("clip.mkv", WhatsAppDownloadCategory.Video)]
    [InlineData("song.mp3", WhatsAppDownloadCategory.Audio)]
    [InlineData("PTT-20260101-WA0002.opus", WhatsAppDownloadCategory.Audio)]
    [InlineData("voice.ogg", WhatsAppDownloadCategory.Audio)]
    [InlineData("voice.m4a", WhatsAppDownloadCategory.Audio)]
    [InlineData("voice.wav", WhatsAppDownloadCategory.Audio)]
    [InlineData("report.pdf", WhatsAppDownloadCategory.Document)]
    [InlineData("report.docx", WhatsAppDownloadCategory.Document)]
    [InlineData("sheet.xlsx", WhatsAppDownloadCategory.Document)]
    [InlineData("deck.pptx", WhatsAppDownloadCategory.Document)]
    [InlineData("notes.txt", WhatsAppDownloadCategory.Document)]
    [InlineData("table.csv", WhatsAppDownloadCategory.Document)]
    [InlineData("old.doc", WhatsAppDownloadCategory.Document)]
    [InlineData("book.epub", WhatsAppDownloadCategory.Document)]
    [InlineData("a.zip", WhatsAppDownloadCategory.Archive)]
    [InlineData("a.7z", WhatsAppDownloadCategory.Archive)]
    [InlineData("a.rar", WhatsAppDownloadCategory.Archive)]
    [InlineData("a.cab", WhatsAppDownloadCategory.Archive)]
    [InlineData("disk.iso", WhatsAppDownloadCategory.Archive)]
    [InlineData("a.tar.gz", WhatsAppDownloadCategory.Archive)]
    [InlineData("disk.dmg", WhatsAppDownloadCategory.Archive)]
    [InlineData("setup.exe", WhatsAppDownloadCategory.Other)]
    [InlineData("setup.msi", WhatsAppDownloadCategory.Other)]
    [InlineData("app.apk", WhatsAppDownloadCategory.Other)]
    [InlineData("data.bin", WhatsAppDownloadCategory.Other)]
    [InlineData("README", WhatsAppDownloadCategory.Other)]
    [InlineData(".gitignore", WhatsAppDownloadCategory.Other)]
    [InlineData("pdf", WhatsAppDownloadCategory.Other)]
    [InlineData("report.", WhatsAppDownloadCategory.Other)]
    [InlineData("C:\\Users\\t\\Downloads\\x.pdf", WhatsAppDownloadCategory.Document)]
    public void FilesLandInTheExpectedBuckets(string name, WhatsAppDownloadCategory expected) =>
        Assert.Equal(expected, WhatsAppDownloadSupport.CategoryOf(name));

    [Theory]
    [InlineData("image,video,audio", "image,video,audio")]
    [InlineData("audio,image", "image,audio")]
    [InlineData("other,archive,document,audio,video,image", "image,video,audio,document,archive,other")]
    [InlineData("image,bogus,audio", "image,audio")]
    [InlineData("image,image", "image")]
    [InlineData("", "")]
    [InlineData("Image,VIDEO", "")]
    [InlineData("image,,video", "image,video")]
    [InlineData(" image,video", "video")]
    public void CategoryStringsRoundTripWithUnknownIdsDropped(string stored, string expectedEncoded)
    {
        var decoded = WhatsAppDownloadSupport.DecodedCategories(stored);
        Assert.Equal(expectedEncoded, WhatsAppDownloadSupport.EncodedCategories(decoded));
        Assert.Equal(decoded, WhatsAppDownloadSupport.DecodedCategories(WhatsAppDownloadSupport.EncodedCategories(decoded)));
    }

    [Fact]
    public void EveryCombinationOfCategoriesSurvivesAStoreAndReload()
    {
        var all = WhatsAppDownloadSupport.AllCategories;
        for (var mask = 0; mask < 1 << all.Count; mask++)
        {
            var chosen = all.Where((_, i) => (mask & (1 << i)) != 0).ToHashSet();
            var stored = WhatsAppDownloadSupport.EncodedCategories(chosen);
            Assert.True(chosen.SetEquals(WhatsAppDownloadSupport.DecodedCategories(stored)), stored);
        }
    }

    [Fact]
    public void AMissingCategoriesValueMeansTheDefaultsAndAnEmptyOneMeansNone()
    {
        Assert.Equal(WhatsAppDownloadSupport.DefaultCategories, WhatsAppDownloadSupport.DecodedCategories(null));
        Assert.Equal(WhatsAppDownloadSupport.DefaultOrganizerCategories,
            WhatsAppDownloadSupport.DecodedCategories(null, WhatsAppDownloadSupport.DefaultOrganizerCategories));
        Assert.Empty(WhatsAppDownloadSupport.DecodedCategories(""));
        Assert.Equal("image,video,audio,document,archive,other", WhatsAppDownloadSupport.EncodedCategories(WhatsAppDownloadSupport.DefaultOrganizerCategories));
    }

    // MARK: Incomplete downloads

    [Theory]
    [InlineData("a.crdownload")]
    [InlineData("a.part")]
    [InlineData("a.PART")]
    [InlineData("a.partial")]
    [InlineData("a.tmp")]
    [InlineData("a.download")]
    [InlineData("a.opdownload")]
    [InlineData("a.jpg.crdownload")]
    [InlineData(".crdownload")]
    [InlineData("Unconfirmed 123456.crdownload")]
    [InlineData("Unconfirmed 99.bin")]
    [InlineData("unconfirmed 5.jpg")]
    [InlineData("C:\\Users\\t\\Downloads\\a.PartiaL")]
    public void ABrowsersUnfinishedDownloadIsIncomplete(string name) => Assert.True(WhatsAppDownloadSupport.IsIncompleteFile(name));

    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("report.pdf")]
    [InlineData("Unconfirmed.jpg")]
    [InlineData("Unconfirmedfile.jpg")]
    [InlineData("partial.jpg")]
    [InlineData("a.tmp.jpg")]
    [InlineData("a.parts")]
    [InlineData("a.part1")]
    [InlineData("a.")]
    [InlineData("download")]
    [InlineData("")]
    public void AFinishedFileIsNotIncomplete(string name) => Assert.False(WhatsAppDownloadSupport.IsIncompleteFile(name));

    [Fact]
    public void IncompleteExtensionsMatchWithoutCaseOrDot()
    {
        Assert.True(WhatsAppDownloadSupport.IsIncompleteExtension("download"));
        Assert.True(WhatsAppDownloadSupport.IsIncompleteExtension("PART"));
        Assert.True(WhatsAppDownloadSupport.IsIncompleteExtension(".crdownload"));
        Assert.True(WhatsAppDownloadSupport.IsIncompleteExtension("opdownload"));
        Assert.False(WhatsAppDownloadSupport.IsIncompleteExtension("pdf"));
        Assert.False(WhatsAppDownloadSupport.IsIncompleteExtension(""));
        Assert.False(WhatsAppDownloadSupport.IsIncompleteExtension(null));
    }

    // MARK: Settings values

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(7, 7)]
    [InlineData(14, 14)]
    [InlineData(30, 30)]
    [InlineData(0, 7)]
    [InlineData(3, 7)]
    [InlineData(8, 7)]
    [InlineData(31, 7)]
    [InlineData(-7, 7)]
    public void RetentionDaysAreOneOfTheAllowedValues(int value, int expected) =>
        Assert.Equal(expected, WhatsAppDownloadSupport.SanitizedRetentionDays(value));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(15, 15)]
    [InlineData(60, 60)]
    [InlineData(0, 5)]
    [InlineData(2, 5)]
    [InlineData(30, 5)]
    [InlineData(999, 5)]
    [InlineData(-1, 5)]
    public void OrganizerDelaysAreOneOfTheAllowedValues(int value, int expected) =>
        Assert.Equal(expected, WhatsAppDownloadSupport.SanitizedOrganizerDelayMinutes(value));

    [Fact]
    public void TheAllowedListsAreUpstreams()
    {
        Assert.Equal([1, 2, 7, 14, 30], WhatsAppDownloadSupport.AllowedRetentionDays.ToArray());
        Assert.Equal([1, 5, 15, 60], WhatsAppDownloadSupport.AllowedOrganizerDelayMinutes.ToArray());
        Assert.Equal(TimeSpan.FromDays(7), WhatsAppDownloadSupport.OrganizerUndoLifetime);
    }

    // MARK: Retention

    [Fact]
    public void AnUntouchedOldDownloadPassesRetention() =>
        Assert.True(WhatsAppDownloadSupport.IsOldEnough(Old, Old, Now, 7, Utc));

    [Fact]
    public void ARecentEditPostponesCleanup() =>
        Assert.False(WhatsAppDownloadSupport.IsOldEnough(Old, Recent, Now, 7, Utc));

    [Fact]
    public void ARecentDownloadWithAnOldModificationDateIsNotOldEnough() =>
        Assert.False(WhatsAppDownloadSupport.IsOldEnough(Recent, Old, Now, 7, Utc));

    [Fact]
    public void ExactlyTheRetentionAgeCountsAndOneSecondLessDoesNot()
    {
        var cutoff = Now.AddDays(-7);
        Assert.True(WhatsAppDownloadSupport.IsOldEnough(cutoff, cutoff, Now, 7, Utc));
        Assert.False(WhatsAppDownloadSupport.IsOldEnough(cutoff.AddSeconds(1), cutoff, Now, 7, Utc));
        Assert.False(WhatsAppDownloadSupport.IsOldEnough(cutoff, cutoff.AddSeconds(1), Now, 7, Utc));
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 0, false)]
    [InlineData(2, 2, true)]
    [InlineData(14, 13, false)]
    [InlineData(14, 14, true)]
    [InlineData(30, 29, false)]
    [InlineData(30, 30, true)]
    [InlineData(3, 7, true)]
    [InlineData(3, 6, false)]
    public void TheRetentionWindowFollowsTheSetting(int retentionDays, int ageDays, bool expected)
    {
        var downloaded = Now.AddDays(-ageDays);
        Assert.Equal(expected, WhatsAppDownloadSupport.IsOldEnough(downloaded, downloaded, Now, retentionDays, Utc));
    }

    [Fact]
    public void RetentionCountsCalendarDaysAcrossAClockChange()
    {
        var eastern = EasternZone();
        if (eastern is null) return;
        // The clocks went back on 2026-11-01: seven calendar days before Monday 12:00 EST is Monday 12:00 EDT, 169 hours earlier.
        var now = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.FromHours(-5));
        var cutoff = WhatsAppDownloadSupport.CalendarDaysBefore(now, 7, eastern);
        Assert.Equal(new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.FromHours(-4)), cutoff);
        Assert.Equal(TimeSpan.FromHours(169), now - cutoff);
        Assert.Equal(TimeSpan.FromDays(7), now - WhatsAppDownloadSupport.CalendarDaysBefore(now, 7, Utc));
    }

    private static TimeZoneInfo? EasternZone()
    {
        foreach (var id in new[] { "Eastern Standard Time", "America/New_York" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
        }
        return null;
    }

    [Fact]
    public void RulesNeedAnEnabledCategoryAndAnOldEnoughFile()
    {
        Assert.True(WhatsAppDownloadSupport.IsEligibleForRules(WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, Utc));
        Assert.False(WhatsAppDownloadSupport.IsEligibleForRules(WhatsAppDownloadCategory.Video, Old, Old, Now, 7, Images, Utc));
        Assert.False(WhatsAppDownloadSupport.IsEligibleForRules(WhatsAppDownloadCategory.Image, Recent, Recent, Now, 7, Images, Utc));
        Assert.False(WhatsAppDownloadSupport.IsEligibleForRules(WhatsAppDownloadCategory.Image, Old, Old, Now, 7,
            new HashSet<WhatsAppDownloadCategory>(), Utc));
    }

    [Fact]
    public void FutureOnlyAutomationLeavesPreExistingDownloadsAlone() =>
        Assert.False(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, false, Recent, Utc));

    [Fact]
    public void IncludingExistingDownloadsAdmitsOldMatches() =>
        Assert.True(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, true, Recent, Utc));

    [Fact]
    public void WithoutAStartDateOnlyIncludeExistingAdmitsAFile()
    {
        Assert.False(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, false, null, Utc));
        Assert.True(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, true, null, Utc));
    }

    [Fact]
    public void AFileDownloadedAtOrAfterTheStartDateIsAdmitted()
    {
        Assert.True(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, false, Old, Utc));
        Assert.True(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, false, Old.AddDays(-1), Utc));
        Assert.False(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Old, Old, Now, 7, Images, false, Old.AddSeconds(1), Utc));
    }

    [Fact]
    public void AutomaticCleanupStillNeedsTheReviewRulesToo()
    {
        Assert.False(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Video, Old, Old, Now, 7, Images, true, null, Utc));
        Assert.False(WhatsAppDownloadSupport.IsEligibleForAutomaticCleanup(
            WhatsAppDownloadCategory.Image, Recent, Recent, Now, 7, Images, true, null, Utc));
    }

    // MARK: Paths

    private const string Downloads = @"C:\Users\test\Downloads";

    [Theory]
    [InlineData(@"C:\Users\test\Downloads\file.pdf", true)]
    [InlineData(@"c:\users\TEST\downloads\file.pdf", true)]
    [InlineData("C:/Users/test/Downloads/file.pdf", true)]
    [InlineData(@"C:\Users\test\Downloads\sub\..\file.pdf", true)]
    [InlineData(@"C:\Users\test\Downloads\.\file.pdf", true)]
    [InlineData(@"C:\Users\test\Downloads\folder\file.pdf", false)]
    [InlineData(@"C:\Users\test\Documents\file.pdf", false)]
    [InlineData(@"C:\Users\test\Downloads\..\Documents\file.pdf", false)]
    [InlineData(@"C:\Users\test\Downloads2\file.pdf", false)]
    [InlineData(@"C:\Users\test\Download\file.pdf", false)]
    [InlineData(@"C:\Users\test\Downloads", false)]
    [InlineData(@"C:\Users\test", false)]
    [InlineData("", false)]
    public void OnlyDirectChildrenOfDownloadsQualify(string path, bool expected) =>
        Assert.Equal(expected, WhatsAppDownloadSupport.IsDirectChild(path, Downloads));

    [Fact]
    public void TheRootMayCarryATrailingSeparator() =>
        Assert.True(WhatsAppDownloadSupport.IsDirectChild(@"C:\Users\test\Downloads\file.pdf", Downloads + @"\"));

    [Fact]
    public void ABlankRootMatchesNothing()
    {
        Assert.False(WhatsAppDownloadSupport.IsDirectChild(@"C:\x.pdf", ""));
        Assert.False(WhatsAppDownloadSupport.IsDescendant(@"C:\x.pdf", " "));
    }

    [Theory]
    [InlineData(@"C:\Users\test\Downloads\WhatsApp\2026-07\file.pdf", true)]
    [InlineData(@"C:\Users\test\Downloads\file.pdf", true)]
    [InlineData(@"c:\USERS\test\downloads\a\b\c", true)]
    [InlineData(@"C:\Users\test\Downloads", false)]
    [InlineData(@"C:\Users\test\Downloads\", false)]
    [InlineData(@"C:\Users\test\Download\file.pdf", false)]
    [InlineData(@"C:\Users\test\Downloads2\file.pdf", false)]
    [InlineData(@"C:\Users\test", false)]
    [InlineData(@"D:\Users\test\Downloads\file.pdf", false)]
    public void OrganizedFilesMayBeAnywhereBelowTheRootWithoutPrefixConfusion(string path, bool expected) =>
        Assert.Equal(expected, WhatsAppDownloadSupport.IsDescendant(path, Downloads));

    // MARK: Organizer stability

    [Fact]
    public void OrganizationWaitsForBothDownloadAndModificationToSettle()
    {
        var fourMinutesAgo = Now.AddMinutes(-4);
        var sixMinutesAgo = Now.AddMinutes(-6);
        Assert.False(WhatsAppDownloadSupport.IsStableForOrganization(sixMinutesAgo, fourMinutesAgo, Now, 5));
        Assert.False(WhatsAppDownloadSupport.IsStableForOrganization(fourMinutesAgo, sixMinutesAgo, Now, 5));
        Assert.True(WhatsAppDownloadSupport.IsStableForOrganization(sixMinutesAgo, sixMinutesAgo, Now, 5));
    }

    [Fact]
    public void ExactlyTheDelayIsStableAndOneTickLessIsNot()
    {
        var fiveMinutesAgo = Now.AddMinutes(-5);
        Assert.True(WhatsAppDownloadSupport.IsStableForOrganization(fiveMinutesAgo, fiveMinutesAgo, Now, 5));
        Assert.False(WhatsAppDownloadSupport.IsStableForOrganization(fiveMinutesAgo.AddTicks(1), fiveMinutesAgo, Now, 5));
    }

    [Theory]
    [InlineData(1, 59, false)]
    [InlineData(1, 60, true)]
    [InlineData(5, 299, false)]
    [InlineData(5, 300, true)]
    [InlineData(15, 899, false)]
    [InlineData(15, 900, true)]
    [InlineData(60, 3599, false)]
    [InlineData(60, 3600, true)]
    [InlineData(999, 299, false)]
    [InlineData(999, 300, true)]
    [InlineData(0, 299, false)]
    [InlineData(0, 300, true)]
    public void TheDelayIsOneOfOneFiveFifteenSixtyMinutes(int delayMinutes, int ageSeconds, bool expected)
    {
        var time = Now.AddSeconds(-ageSeconds);
        Assert.Equal(expected, WhatsAppDownloadSupport.IsStableForOrganization(time, time, Now, delayMinutes));
    }

    [Fact]
    public void AFileFromTheFutureIsNotStable() =>
        Assert.False(WhatsAppDownloadSupport.IsStableForOrganization(Now.AddMinutes(1), Now.AddMinutes(1), Now, 1));

    [Fact]
    public void SettlingUsesTheLaterOfDownloadAndModification()
    {
        var quiet = TimeSpan.FromSeconds(30);
        Assert.True(WhatsAppDownloadSupport.IsSettled(Now.AddMinutes(-2), Now.AddSeconds(-30), Now, quiet));
        Assert.False(WhatsAppDownloadSupport.IsSettled(Now.AddMinutes(-2), Now.AddSeconds(-29), Now, quiet));
        Assert.False(WhatsAppDownloadSupport.IsSettled(Now.AddSeconds(-1), Now.AddMinutes(-2), Now, quiet));
    }

    [Fact]
    public void TheNextEligibleTimeIsTheLaterTimePlusTheDelayPlusOneSecond()
    {
        Assert.Equal(At(20, 11, 55).AddSeconds(5 * 60 + 1), WhatsAppDownloadSupport.NextEligibleTime(At(20, 11, 50), At(20, 11, 55), 5));
        Assert.Equal(At(20, 11, 55).AddSeconds(5 * 60 + 1), WhatsAppDownloadSupport.NextEligibleTime(At(20, 11, 55), At(20, 11, 50), 5));
        Assert.Equal(At(20, 11, 55).AddSeconds(60 * 60 + 1), WhatsAppDownloadSupport.NextEligibleTime(At(20, 11, 55), At(20, 11, 55), 60));
        Assert.Equal(At(20, 11, 55).AddSeconds(5 * 60 + 1), WhatsAppDownloadSupport.NextEligibleTime(At(20, 11, 55), At(20, 11, 55), 7));
    }

    // MARK: Undo window

    [Fact]
    public void UndoIsExecutableOnlyDuringItsSevenDayWindow()
    {
        Assert.True(WhatsAppDownloadSupport.OrganizerUndoIsValid(Now.AddDays(-6), Now));
        Assert.False(WhatsAppDownloadSupport.OrganizerUndoIsValid(Now.AddDays(-7), Now));
        Assert.False(WhatsAppDownloadSupport.OrganizerUndoIsValid(Now.AddSeconds(1), Now));
    }

    [Fact]
    public void TheUndoWindowBoundariesAreExact()
    {
        Assert.True(WhatsAppDownloadSupport.OrganizerUndoIsValid(Now, Now));
        Assert.True(WhatsAppDownloadSupport.OrganizerUndoIsValid(Now.AddDays(-7).AddTicks(1), Now));
        Assert.False(WhatsAppDownloadSupport.OrganizerUndoIsValid(Now.AddDays(-7).AddTicks(-1), Now));
        Assert.False(WhatsAppDownloadSupport.OrganizerUndoIsValid(Now.AddDays(-30), Now));
    }

    // MARK: Layout

    [Fact]
    public void TheOrganizerProducesStableFlatTypeAndMonthFolderLayouts()
    {
        Assert.Empty(WhatsAppDownloadSupport.OrganizerRelativeComponents(WhatsAppOrganizerLayout.Flat, WhatsAppDownloadCategory.Image, At(20), Utc));
        Assert.Equal(["Images"], WhatsAppDownloadSupport.OrganizerRelativeComponents(WhatsAppOrganizerLayout.Category, WhatsAppDownloadCategory.Image, At(20), Utc).ToArray());
        Assert.Equal(["2026-07"], WhatsAppDownloadSupport.OrganizerRelativeComponents(WhatsAppOrganizerLayout.Month, WhatsAppDownloadCategory.Image, At(20), Utc).ToArray());
    }

    [Theory]
    [InlineData(WhatsAppDownloadCategory.Image, "Images")]
    [InlineData(WhatsAppDownloadCategory.Video, "Videos")]
    [InlineData(WhatsAppDownloadCategory.Audio, "Audio")]
    [InlineData(WhatsAppDownloadCategory.Document, "Documents")]
    [InlineData(WhatsAppDownloadCategory.Archive, "Archives")]
    [InlineData(WhatsAppDownloadCategory.Other, "Other")]
    public void EachCategoryHasAnEnglishFolder(WhatsAppDownloadCategory category, string folder)
    {
        Assert.Equal(folder, WhatsAppDownloadSupport.OrganizerCategoryFolder(category));
        Assert.Equal(folder + @"\x.bin", WhatsAppDownloadSupport.OrganizerRelativePath(WhatsAppOrganizerLayout.Category, category, Now, "x.bin", Utc));
    }

    [Fact]
    public void RelativePathsFollowTheLayout()
    {
        var november = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("a.jpg", WhatsAppDownloadSupport.OrganizerRelativePath(WhatsAppOrganizerLayout.Flat, WhatsAppDownloadCategory.Image, november, "a.jpg", Utc));
        Assert.Equal(@"Images\a.jpg", WhatsAppDownloadSupport.OrganizerRelativePath(WhatsAppOrganizerLayout.Category, WhatsAppDownloadCategory.Image, november, "a.jpg", Utc));
        Assert.Equal(@"2026-11\a.jpg", WhatsAppDownloadSupport.OrganizerRelativePath(WhatsAppOrganizerLayout.Month, WhatsAppDownloadCategory.Image, november, "a.jpg", Utc));
    }

    [Fact]
    public void TheMonthFolderIsTheMonthOnTheLocalWallClock()
    {
        var plusTwo = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");
        var minusEight = TimeZoneInfo.CreateCustomTimeZone("minus8", TimeSpan.FromHours(-8), "minus8", "minus8");
        var lateNovember = new DateTimeOffset(2026, 11, 30, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal(["2026-12"], WhatsAppDownloadSupport.OrganizerRelativeComponents(WhatsAppOrganizerLayout.Month, WhatsAppDownloadCategory.Other, lateNovember, plusTwo).ToArray());
        Assert.Equal(["2026-11"], WhatsAppDownloadSupport.OrganizerRelativeComponents(WhatsAppOrganizerLayout.Month, WhatsAppDownloadCategory.Other, lateNovember, Utc).ToArray());
        var earlyJanuary = new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal(["2026-12"], WhatsAppDownloadSupport.OrganizerRelativeComponents(WhatsAppOrganizerLayout.Month, WhatsAppDownloadCategory.Other, earlyJanuary, minusEight).ToArray());
    }

    [Fact]
    public void TheMonthFolderIsZeroPaddedAndIgnoresTheMachineCulture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo arabic;
        try { arabic = new System.Globalization.CultureInfo("ar-SA"); }
        catch (System.Globalization.CultureNotFoundException) { return; }
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = arabic;
            Assert.Equal(["2026-03"], WhatsAppDownloadSupport.OrganizerRelativeComponents(
                WhatsAppOrganizerLayout.Month, WhatsAppDownloadCategory.Image, new DateTimeOffset(2026, 3, 5, 0, 0, 0, TimeSpan.Zero), Utc).ToArray());
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    // MARK: Volumes

    [Fact]
    public void TwoEqualVolumeIdentifiersAreOneVolume()
    {
        Assert.True(WhatsAppDownloadSupport.IsSameVolume("1A2B-3C4D", "1A2B-3C4D"));
        Assert.True(WhatsAppDownloadSupport.IsSameVolume("1a2b-3c4d", "1A2B-3C4D"));
        Assert.True(WhatsAppDownloadSupport.IsSameVolume(new string("67456400".ToCharArray()), "67456400"));
    }

    [Fact]
    public void DifferentOrUnknownVolumeIdentitiesKeepTheVerifiedCopy()
    {
        Assert.False(WhatsAppDownloadSupport.IsSameVolume("67456400", "69986600"));
        Assert.False(WhatsAppDownloadSupport.IsSameVolume("67456400", null));
        Assert.False(WhatsAppDownloadSupport.IsSameVolume(null, "67456400"));
        Assert.False(WhatsAppDownloadSupport.IsSameVolume(null, null));
        Assert.False(WhatsAppDownloadSupport.IsSameVolume("", ""));
        Assert.Equal(WhatsAppMoveStrategy.Rename, WhatsAppOrganizerPlanner.MoveStrategy("A", "A"));
        Assert.Equal(WhatsAppMoveStrategy.CopyVerifyTrash, WhatsAppOrganizerPlanner.MoveStrategy("A", "B"));
        Assert.Equal(WhatsAppMoveStrategy.CopyVerifyTrash, WhatsAppOrganizerPlanner.MoveStrategy(null, null));
    }

    // MARK: Destination folder

    [Theory]
    [InlineData(null, @"C:\Users\test\Downloads\WhatsApp")]
    [InlineData("", @"C:\Users\test\Downloads\WhatsApp")]
    [InlineData("   ", @"C:\Users\test\Downloads\WhatsApp")]
    [InlineData(@"D:\Sorted", @"D:\Sorted")]
    [InlineData(@"D:\Sorted\", @"D:\Sorted")]
    [InlineData("D:/Sorted/Chat", @"D:\Sorted\Chat")]
    [InlineData(@"C:\Users\test\Downloads", @"C:\Users\test\Downloads\WhatsApp")]
    [InlineData(@"c:\users\TEST\downloads\", @"C:\Users\test\Downloads\WhatsApp")]
    [InlineData(@"C:\Users\test\Downloads\Chats", @"C:\Users\test\Downloads\Chats")]
    public void TheDestinationIsTheChosenFolderOrWhatsAppInsideDownloadsAndNeverDownloadsItself(string? configured, string expected) =>
        Assert.Equal(expected, WhatsAppDownloadSupport.DestinationFolder(Downloads, configured), ignoreCase: true);

    [Fact]
    public void ADestinationMustBeAnExistingFolderOtherThanDownloads()
    {
        Assert.True(WhatsAppDownloadSupport.IsAcceptableDestination(@"D:\Sorted", Downloads, true));
        Assert.False(WhatsAppDownloadSupport.IsAcceptableDestination(@"D:\Sorted", Downloads, false));
        Assert.False(WhatsAppDownloadSupport.IsAcceptableDestination(Downloads, Downloads, true));
        Assert.False(WhatsAppDownloadSupport.IsAcceptableDestination(@"c:/users/test/DOWNLOADS/", Downloads, true));
        Assert.False(WhatsAppDownloadSupport.IsAcceptableDestination("", Downloads, true));
    }

    // MARK: Destination names

    private const string Folder = @"C:\Sorted";

    private static Func<string, bool> Taken(params string[] names)
    {
        var paths = new HashSet<string>(names.Select(name => Path.Combine(Folder, name)), StringComparer.OrdinalIgnoreCase);
        return paths.Contains;
    }

    [Fact]
    public void AFreeNameIsKeptExactly() =>
        Assert.Equal("IMG-20260101-WA0001.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "IMG-20260101-WA0001.jpg", Taken()));

    [Fact]
    public void ATakenNameGetsATwoAndThenCountsUp()
    {
        Assert.Equal("a 2.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a.jpg", Taken("a.jpg")));
        Assert.Equal("a 3.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a.jpg", Taken("a.jpg", "a 2.jpg")));
        Assert.Equal("a 4.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a.jpg", Taken("a.jpg", "a 2.jpg", "a 3.jpg")));
    }

    [Fact]
    public void AGapInTheNumberingIsFilledFirst() =>
        Assert.Equal("a 3.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a.jpg", Taken("a.jpg", "a 2.jpg", "a 4.jpg")));

    [Fact]
    public void ANameWithoutAnExtensionGetsTheSuffixAtTheEnd() =>
        Assert.Equal("README 2", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "README", Taken("README")));

    [Fact]
    public void OnlyTheLastExtensionIsKeptAfterTheSuffix() =>
        Assert.Equal("backup.tar 2.gz", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "backup.tar.gz", Taken("backup.tar.gz")));

    [Fact]
    public void TheExtensionKeepsItsCase() =>
        Assert.Equal("a 2.JPG", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a.JPG", Taken("a.JPG")));

    [Fact]
    public void ANameTakenOnlyByDifferentCaseCountsAsTakenOnWindows() =>
        Assert.Equal("a 2.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a.jpg", Taken("A.JPG")));

    [Fact]
    public void APathHandedOutEarlierInTheRunCountsAsTaken() =>
        Assert.Equal("a 2.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a.jpg", Taken(), [Path.Combine(Folder, "a.jpg")]));

    [Fact]
    public void AnInputPathIsReducedToItsFileName() =>
        Assert.Equal("a.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, @"C:\Users\test\Downloads\a.jpg", Taken()));

    [Fact]
    public void AFileNameStartingWithADashOrDotKeepsItsName()
    {
        Assert.Equal("-x.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "-x.jpg", Taken()));
        Assert.Equal(".hidden.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, ".hidden.jpg", Taken()));
    }

    [Fact]
    public void ANameWindowsRefusesIsMadeSafe()
    {
        Assert.Equal("a-b.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a:b.jpg", Taken()));
        Assert.Equal("CON_.txt", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "CON.txt", Taken()));
        Assert.Equal("a-b 2.jpg", WhatsAppDownloadSupport.UniqueDestinationName(Folder, "a:b.jpg", Taken("a-b.jpg")));
    }

    [Fact]
    public void ATooLongNameIsCutToFit()
    {
        var name = WhatsAppDownloadSupport.UniqueDestinationName(Folder, new string('a', 300) + ".jpg", Taken());
        Assert.True(name.Length <= 255);
        Assert.EndsWith(".jpg", name);
    }

    [Fact]
    public void ANameAtTheLimitWithASuffixStillFits()
    {
        var longName = new string('a', 251) + ".jpg";
        Assert.Equal(255, longName.Length);
        Assert.Equal(longName, WhatsAppDownloadSupport.UniqueDestinationName(Folder, longName, Taken()));
        var second = WhatsAppDownloadSupport.UniqueDestinationName(Folder, longName, Taken(longName));
        Assert.True(second.Length <= 255);
        Assert.EndsWith(" 2.jpg", second);
    }

    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("-x.jpg", true)]
    [InlineData("a b (1).jpg", true)]
    [InlineData("a:b.jpg", false)]
    [InlineData("a?.jpg", false)]
    [InlineData("a.", false)]
    [InlineData("a ", false)]
    [InlineData("CON", false)]
    [InlineData("nul.txt", false)]
    [InlineData("Com1.jpg", false)]
    [InlineData("console.jpg", true)]
    [InlineData("", false)]
    public void ANameIsUsableWhenWindowsAcceptsItAsItIs(string name, bool expected) =>
        Assert.Equal(expected, WhatsAppDownloadSupport.NameIsUsableOnWindows(name));
}
