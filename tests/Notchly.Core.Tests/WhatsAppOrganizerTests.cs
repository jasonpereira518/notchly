// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for the organizer rules of upstream WhatsAppDownloadOrganizer.swift (records keyed by digest, firstValidRecordIndex, the
// duplicate actions, unique destinations, the undo transaction with its seven day lifetime, recordsAllowUndo, recordsAfterUndo,
// performUndo's per action checks, the guards and schedule) plus WhatsAppDownloadSupport's organizer settings. Upstream has no
// dedicated tests for the organizer; the numbers come from the Swift source.
using Notchly.Core.ManagedDownloads;
using Xunit;

namespace Notchly.Core.Tests;

public class WhatsAppOrganizerTests
{
    private const string Downloads = @"C:\Users\test\Downloads";
    private const string Sorted = @"C:\Sorted";
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    private static WhatsAppOrganizerRecord Rec(string digest, string name, int minutesAgo = 10, string folder = Sorted, long size = 10, string? original = null) =>
        new(digest, Path.Combine(folder, name), original ?? name, size, Now.AddMinutes(-minutesAgo));

    private static WhatsAppUndoAction Move(string current, string restore) => new(WhatsAppUndoActionKind.Move, current, restore);

    private static WhatsAppUndoTransaction Transaction(
        IReadOnlyList<WhatsAppOrganizerRecord> before, IReadOnlyList<WhatsAppOrganizerRecord> after, DateTimeOffset? createdAt = null,
        Guid? id = null, IReadOnlyList<WhatsAppUndoAction>? actions = null) =>
        new(id ?? Guid.NewGuid(), actions ?? [Move(@"C:\Sorted\a.jpg", @"C:\Users\test\Downloads\a.jpg")], before, after, createdAt ?? Now.AddHours(-1));

    // MARK: Storage

    [Fact]
    public void RecordsRoundTripThroughTheSettingsText()
    {
        var records = new[] { Rec("aa", "a.jpg", 30), Rec("bb", "b.jpg", 20, original: "IMG b.jpg") };
        var text = WhatsAppOrganizerRecords.SerializeRecords(records);
        Assert.Equal(records, WhatsAppOrganizerRecords.DeserializeRecords(text).ToArray());
    }

    [Fact]
    public void RecordsKeepTheirTimesToTheTick()
    {
        var record = new WhatsAppOrganizerRecord("d", @"C:\x", "x", 5, new DateTimeOffset(2026, 11, 27, 12, 0, 0, 123, TimeSpan.Zero).AddTicks(4567));
        Assert.Equal(record, WhatsAppOrganizerRecords.DeserializeRecords(WhatsAppOrganizerRecords.SerializeRecords([record])).Single());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[{\"digest\": 5}]")]
    [InlineData("[")]
    public void StoredRecordsThatAreMissingOrUnreadableMeanNoRecords(string? text) =>
        Assert.Empty(WhatsAppOrganizerRecords.DeserializeRecords(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("{}")]
    public void StoredTransactionsThatAreMissingOrUnreadableMeanNone(string? text) =>
        Assert.Empty(WhatsAppOrganizerRecords.DeserializeTransactions(text));

    [Fact]
    public void ATransactionRoundTripsWithItsActionsAndRecords()
    {
        var before = new[] { Rec("aa", "a.jpg") };
        var after = new[] { Rec("aa", "a.jpg"), Rec("bb", "b.jpg", 5) };
        var transaction = Transaction(before, after, id: Guid.Parse("5f1c0f0e-8c0b-4c0e-9c8a-0d1d7d6b9a11"), actions:
        [
            new WhatsAppUndoAction(WhatsAppUndoActionKind.Trash, @"C:\Sorted\b.jpg", null),
            Move(@"C:\Users\test\.Trash\b.jpg", @"C:\Users\test\Downloads\b.jpg"),
        ]);
        var back = WhatsAppOrganizerRecords.DeserializeTransactions(WhatsAppOrganizerRecords.SerializeTransactions([transaction])).Single();
        Assert.Equal(transaction.Id, back.Id);
        Assert.Equal(transaction.CreatedAt, back.CreatedAt);
        Assert.Equal(transaction.Actions.ToArray(), back.Actions.ToArray());
        Assert.Equal(transaction.RecordsBefore.ToArray(), back.RecordsBefore.ToArray());
        Assert.Equal(transaction.RecordsAfter.ToArray(), back.RecordsAfter.ToArray());
        Assert.Equal(WhatsAppUndoActionKind.Trash, back.Actions[0].Kind);
        Assert.Null(back.Actions[0].RestorePath);
    }

    // MARK: Records

    [Fact]
    public void PruningOrdersByTimeAndKeepsTheNewestFiveThousand()
    {
        var records = Enumerable.Range(0, 5_003).Select(i => new WhatsAppOrganizerRecord("d" + i, @"C:\S\f" + i, "f", 1, Now.AddMinutes(i))).Reverse().ToList();
        var pruned = WhatsAppOrganizerRecords.Pruned(records);
        Assert.Equal(5_000, pruned.Count);
        Assert.Equal("d3", pruned[0].Digest);
        Assert.Equal("d5002", pruned[^1].Digest);
        Assert.Equal(pruned.OrderBy(record => record.OrganizedAt).ToArray(), pruned.ToArray());
    }

    [Fact]
    public void PruningFewerThanTheCapOnlyOrders()
    {
        var pruned = WhatsAppOrganizerRecords.Pruned([Rec("b", "b.jpg", 1), Rec("a", "a.jpg", 9)]);
        Assert.Equal(new[] { "a", "b" }, pruned.Select(record => record.Digest).ToArray());
    }

    [Fact]
    public void ARunStartsFromTheRecordsWhoseDestinationStillExists()
    {
        var kept = WhatsAppOrganizerRecords.WithExistingDestinations([Rec("a", "a.jpg"), Rec("b", "gone.jpg")], path => path.EndsWith("a.jpg"));
        Assert.Equal("a", Assert.Single(kept).Digest);
    }

    [Fact]
    public void ManagedDestinationsAreNormalisedPathsWithoutCase()
    {
        var paths = WhatsAppOrganizerRecords.ManagedDestinationPaths([Rec("a", "a.jpg"), new WhatsAppOrganizerRecord("b", "c:/sorted/./B.jpg", "B.jpg", 1, Now)]);
        Assert.True(paths.Contains(@"C:\Sorted\a.jpg"));
        Assert.True(paths.Contains(@"C:\SORTED\b.JPG"));
        Assert.Equal(2, paths.Count);
    }

    [Fact]
    public void TheFirstRecordWithTheSameBytesIsTheDuplicate()
    {
        var records = new List<WhatsAppOrganizerRecord> { Rec("x", "x.jpg"), Rec("y", "y.jpg"), Rec("x", "x2.jpg") };
        var index = WhatsAppOrganizerRecords.FirstValidRecordIndex("x", records, path => path.EndsWith("x.jpg") ? "x" : null);
        Assert.Equal(0, index);
        Assert.Equal(3, records.Count);
    }

    [Fact]
    public void ARecordWhoseFileIsGoneIsDroppedOnTheWay()
    {
        var records = new List<WhatsAppOrganizerRecord> { Rec("x", "x.jpg"), Rec("y", "y.jpg"), Rec("x", "x2.jpg") };
        var index = WhatsAppOrganizerRecords.FirstValidRecordIndex("x", records, path => path.EndsWith("x2.jpg") ? "x" : null);
        Assert.Equal(1, index);
        Assert.Equal(new[] { "y.jpg", "x2.jpg" }, records.Select(record => Path.GetFileName(record.DestinationPath)).ToArray());
    }

    [Fact]
    public void ARecordWhoseFileChangedContentIsDroppedToo()
    {
        var records = new List<WhatsAppOrganizerRecord> { Rec("x", "x.jpg") };
        Assert.Null(WhatsAppOrganizerRecords.FirstValidRecordIndex("x", records, _ => "somethingelse"));
        Assert.Empty(records);
    }

    [Fact]
    public void NoRecordWithThatDigestMeansNoDuplicateAndNothingIsDropped()
    {
        var records = new List<WhatsAppOrganizerRecord> { Rec("y", "y.jpg") };
        var hashed = 0;
        Assert.Null(WhatsAppOrganizerRecords.FirstValidRecordIndex("x", records, _ => { hashed++; return "y"; }));
        Assert.Single(records);
        Assert.Equal(0, hashed);
    }

    [Fact]
    public void DigestsCompareWithoutCase() =>
        Assert.Equal(0, WhatsAppOrganizerRecords.FirstValidRecordIndex("ABCDEF", [Rec("abcdef", "a.jpg")], _ => "AbCdEf"));

    // MARK: Undo transactions

    [Fact]
    public void OnlyTransactionsInsideTheirSevenDaysAreValidOldestFirst()
    {
        var fresh = Transaction([], [], Now.AddDays(-1));
        var older = Transaction([], [], Now.AddDays(-6));
        var expired = Transaction([], [], Now.AddDays(-7));
        var future = Transaction([], [], Now.AddMinutes(1));
        var valid = WhatsAppOrganizerRecords.ValidTransactions([fresh, expired, older, future], Now);
        Assert.Equal(new[] { older.Id, fresh.Id }, valid.Select(transaction => transaction.Id).ToArray());
    }

    [Fact]
    public void AddingATransactionKeepsTheTwentyNewestValidOnes()
    {
        var stored = Enumerable.Range(1, 25).Select(i => Transaction([], [], Now.AddHours(-i))).ToList();
        var added = Transaction([], [], Now);
        var result = WhatsAppOrganizerRecords.TransactionsAfterAdding(stored, added, Now);
        Assert.Equal(20, result.Count);
        Assert.Equal(added.Id, result[^1].Id);
        Assert.DoesNotContain(stored[24].Id, result.Select(transaction => transaction.Id));
        Assert.Contains(stored[1].Id, result.Select(transaction => transaction.Id));
    }

    [Fact]
    public void AddingATransactionDropsTheExpiredOnes()
    {
        var expired = Transaction([], [], Now.AddDays(-8));
        var added = Transaction([], [], Now);
        Assert.Equal(new[] { added.Id }, WhatsAppOrganizerRecords.TransactionsAfterAdding([expired], added, Now).Select(transaction => transaction.Id).ToArray());
    }

    [Fact]
    public void WithoutAnIdTheNewestValidTransactionIsUndone()
    {
        var first = Transaction([], [], Now.AddHours(-5));
        var last = Transaction([], [], Now.AddHours(-1));
        Assert.Equal(last.Id, WhatsAppOrganizerRecords.Select([first, last], null)!.Id);
    }

    [Fact]
    public void AnIdPicksThatTransactionAndAnUnknownIdPicksNone()
    {
        var first = Transaction([], [], Now.AddHours(-5));
        var last = Transaction([], [], Now.AddHours(-1));
        Assert.Equal(first.Id, WhatsAppOrganizerRecords.Select([first, last], first.Id)!.Id);
        Assert.Null(WhatsAppOrganizerRecords.Select([first, last], Guid.NewGuid()));
        Assert.Null(WhatsAppOrganizerRecords.Select([], null));
        Assert.Null(WhatsAppOrganizerRecords.Select([], Guid.NewGuid()));
    }

    [Fact]
    public void AnExpiredTransactionCannotBePickedByIdEvenThoughItIsStored()
    {
        var expired = Transaction([], [], Now.AddDays(-9));
        var valid = WhatsAppOrganizerRecords.ValidTransactions([expired], Now);
        Assert.Null(WhatsAppOrganizerRecords.Select(valid, expired.Id));
        Assert.False(WhatsAppOrganizerRecords.CanUndo([expired], Now));
    }

    [Fact]
    public void UndoIsAvailableWhileAnyTransactionIsValid()
    {
        Assert.True(WhatsAppOrganizerRecords.CanUndo([Transaction([], [], Now.AddDays(-6))], Now));
        Assert.False(WhatsAppOrganizerRecords.CanUndo([], Now));
    }

    [Fact]
    public void AnUndoneTransactionLeavesTheList()
    {
        var one = Transaction([], [], Now.AddHours(-2));
        var two = Transaction([], [], Now.AddHours(-1));
        Assert.Equal(new[] { two.Id }, WhatsAppOrganizerRecords.TransactionsAfterRemoving([one, two], one.Id).Select(transaction => transaction.Id).ToArray());
    }

    // MARK: Which records an undo may touch

    [Fact]
    public void RecordMapsAreKeyedByNormalisedDestinationAndTheLaterRecordWins()
    {
        var first = new WhatsAppOrganizerRecord("a", @"C:\Sorted\a.jpg", "a", 1, Now);
        var second = new WhatsAppOrganizerRecord("b", @"c:/sorted/./A.JPG", "a", 1, Now);
        var map = WhatsAppOrganizerRecords.RecordMap([first, second]);
        Assert.Single(map);
        Assert.Equal("b", map[@"C:\Sorted\a.jpg"].Digest);
    }

    [Fact]
    public void AffectedPathsAreTheOnesWhoseRecordDiffers()
    {
        var a = Rec("a", "a.jpg");
        var b = Rec("b", "b.jpg");
        var aReplaced = a with { Digest = "a2", Size = 99 };
        Assert.Empty(WhatsAppOrganizerRecords.AffectedRecordPaths(Transaction([a], [a])));
        Assert.Equal(new[] { b.DestinationPath }, WhatsAppOrganizerRecords.AffectedRecordPaths(Transaction([a], [a, b])).ToArray());
        Assert.Equal(new[] { a.DestinationPath }, WhatsAppOrganizerRecords.AffectedRecordPaths(Transaction([a], [aReplaced])).ToArray());
        Assert.Equal(new[] { a.DestinationPath }, WhatsAppOrganizerRecords.AffectedRecordPaths(Transaction([a, b], [b])).ToArray());
    }

    [Fact]
    public void AnUndoRunsWhenTheRecordsStillHoldWhatTheTransactionLeft()
    {
        var a = Rec("a", "a.jpg");
        var b = Rec("b", "b.jpg");
        Assert.True(WhatsAppOrganizerRecords.RecordsAllowUndo(Transaction([a], [a, b]), [a, b]));
    }

    [Fact]
    public void AnUndoStillRunsWhenALaterPassOnlyAddedUnrelatedRecords()
    {
        var a = Rec("a", "a.jpg");
        var b = Rec("b", "b.jpg");
        var later = Rec("c", "c.jpg");
        Assert.True(WhatsAppOrganizerRecords.RecordsAllowUndo(Transaction([a], [a, b]), [a, b, later]));
    }

    [Fact]
    public void AnUndoDoesNotRunWhenALaterPassChangedARecordItWouldTouch()
    {
        var a = Rec("a", "a.jpg");
        var b = Rec("b", "b.jpg");
        var bChanged = b with { Digest = "b2" };
        Assert.False(WhatsAppOrganizerRecords.RecordsAllowUndo(Transaction([a], [a, b]), [a, bChanged]));
    }

    [Fact]
    public void AnUndoDoesNotRunWhenTheRecordItWouldTouchIsGone()
    {
        var a = Rec("a", "a.jpg");
        var b = Rec("b", "b.jpg");
        Assert.False(WhatsAppOrganizerRecords.RecordsAllowUndo(Transaction([a], [a, b]), [a]));
    }

    [Fact]
    public void AnUndoDoesNotRunWhenARecordItRemovedCameBack()
    {
        var a = Rec("a", "a.jpg");
        var b = Rec("b", "b.jpg");
        Assert.False(WhatsAppOrganizerRecords.RecordsAllowUndo(Transaction([a, b], [a]), [a, b]));
    }

    [Fact]
    public void ATransactionThatChangedNoRecordAlwaysAllowsUndo() =>
        Assert.True(WhatsAppOrganizerRecords.RecordsAllowUndo(Transaction([Rec("a", "a.jpg")], [Rec("a", "a.jpg")]), []));

    [Fact]
    public void AfterAnUndoAddedRecordsAreRemovedAndReplacedOnesComeBack()
    {
        var a = Rec("a", "a.jpg", 30);
        var aNew = a with { Digest = "a2", OrganizedAt = Now };
        var b = Rec("b", "b.jpg", 20);
        var later = Rec("c", "c.jpg", 5);
        var transaction = Transaction([a], [aNew, b]);
        var result = WhatsAppOrganizerRecords.RecordsAfterUndo(transaction, [aNew, b, later]);
        Assert.Equal(new[] { a, later }, result.ToArray());
    }

    [Fact]
    public void AfterAnUndoARemovedRecordReturns()
    {
        var a = Rec("a", "a.jpg", 30);
        var b = Rec("b", "b.jpg", 20);
        Assert.Equal(new[] { a, b }, WhatsAppOrganizerRecords.RecordsAfterUndo(Transaction([a, b], [b]), [b]).ToArray());
    }

    [Fact]
    public void AfterAnUndoRecordsAreOrderedByTime()
    {
        var old = Rec("o", "o.jpg", 100);
        var mid = Rec("m", "m.jpg", 50);
        var added = Rec("n", "n.jpg", 1);
        var result = WhatsAppOrganizerRecords.RecordsAfterUndo(Transaction([old, mid], [old, mid, added]), [mid, added, old]);
        Assert.Equal(new[] { old, mid }, result.ToArray());
    }

    // MARK: performUndo

    private static Func<string, bool> Existing(params string[] paths)
    {
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        return set.Contains;
    }

    [Fact]
    public void AMoveBackWhenTheItemIsThereAndTheOriginalPlaceIsFree()
    {
        var step = WhatsAppOrganizerRecords.UndoStepFor(Move(@"C:\Sorted\a.jpg", @"C:\D\a.jpg"), Existing(@"C:\Sorted\a.jpg"));
        Assert.Equal(new WhatsAppUndoStep(WhatsAppUndoStepKind.Move, @"C:\Sorted\a.jpg", @"C:\D\a.jpg"), step);
    }

    [Fact]
    public void AMoveFailsWhenTheItemIsGone() =>
        Assert.Equal(WhatsAppUndoStepKind.Fail, WhatsAppOrganizerRecords.UndoStepFor(Move(@"C:\Sorted\a.jpg", @"C:\D\a.jpg"), Existing()).Kind);

    [Fact]
    public void AMoveFailsWhenSomethingTookTheOriginalPlace() =>
        Assert.Equal(WhatsAppUndoStepKind.Fail, WhatsAppOrganizerRecords.UndoStepFor(
            Move(@"C:\Sorted\a.jpg", @"C:\D\a.jpg"), Existing(@"C:\Sorted\a.jpg", @"C:\D\a.jpg")).Kind);

    [Fact]
    public void AMoveWithoutARestorePathFails()
    {
        Assert.Equal(WhatsAppUndoStepKind.Fail, WhatsAppOrganizerRecords.UndoStepFor(
            new WhatsAppUndoAction(WhatsAppUndoActionKind.Move, @"C:\Sorted\a.jpg", null), Existing(@"C:\Sorted\a.jpg")).Kind);
        Assert.Equal(WhatsAppUndoStepKind.Fail, WhatsAppOrganizerRecords.UndoStepFor(
            new WhatsAppUndoAction(WhatsAppUndoActionKind.Move, @"C:\Sorted\a.jpg", ""), Existing(@"C:\Sorted\a.jpg")).Kind);
    }

    [Fact]
    public void ATrashActionTrashesTheItemWhenItIsStillThere()
    {
        var action = new WhatsAppUndoAction(WhatsAppUndoActionKind.Trash, @"C:\Sorted\a.jpg", null);
        Assert.Equal(new WhatsAppUndoStep(WhatsAppUndoStepKind.Trash, @"C:\Sorted\a.jpg"), WhatsAppOrganizerRecords.UndoStepFor(action, Existing(@"C:\Sorted\a.jpg")));
        Assert.Equal(WhatsAppUndoStepKind.Fail, WhatsAppOrganizerRecords.UndoStepFor(action, Existing()).Kind);
    }

    // MARK: Planner: source files and stability

    private static DownloadFileFacts Facts(
        string name = "a.jpg", string? folder = null, DateTimeOffset? modified = null, DateTimeOffset? created = null,
        bool attributed = true, bool directory = false, string id = "1:1") =>
        new(Path.Combine(folder ?? Downloads, name), id, 500, created ?? Now.AddHours(-1), modified ?? Now.AddHours(-1), null, directory, false, false, false, attributed);

    private static WhatsAppOrganizerSettings Settings(
        WhatsAppOrganizerLayout layout = WhatsAppOrganizerLayout.Flat, int delay = 5, WhatsAppDuplicateAction action = WhatsAppDuplicateAction.TrashNew,
        WhatsAppDownloadCategory[]? categories = null) =>
        new(Sorted, delay, categories is null ? WhatsAppDownloadSupport.DefaultOrganizerCategories : new HashSet<WhatsAppDownloadCategory>(categories), layout, action);

    [Fact]
    public void ASourceFileIsAQualifyingTopLevelFile()
    {
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts("clip.mp4", created: Now.AddHours(-3)), Downloads);
        Assert.NotNull(source);
        Assert.Equal(Path.Combine(Downloads, "clip.mp4"), source.Path);
        Assert.Equal("clip.mp4", source.Name);
        Assert.Equal("1:1", source.Id);
        Assert.Equal(WhatsAppDownloadCategory.Video, source.Category);
        Assert.Equal(Now.AddHours(-3), source.DownloadedAt);
    }

    [Fact]
    public void SubfoldersFoldersUnattributedAndIncompleteFilesAreNeverSources()
    {
        Assert.Null(WhatsAppOrganizerPlanner.SourceFile(Facts(folder: Path.Combine(Downloads, "WhatsApp")), Downloads));
        Assert.Null(WhatsAppOrganizerPlanner.SourceFile(Facts(directory: true), Downloads));
        Assert.Null(WhatsAppOrganizerPlanner.SourceFile(Facts(attributed: false), Downloads));
        Assert.Null(WhatsAppOrganizerPlanner.SourceFile(Facts("a.jpg.crdownload"), Downloads));
        Assert.Null(WhatsAppOrganizerPlanner.SourceFile(Facts("Unconfirmed 1.jpg"), Downloads));
        Assert.Null(WhatsAppOrganizerPlanner.SourceFile(Facts(id: ""), Downloads));
    }

    [Fact]
    public void SourceFilesKeepTheListingOrderAndSkipTheRest()
    {
        var sources = WhatsAppOrganizerPlanner.SourceFiles([Facts("b.jpg"), Facts("x.jpg", attributed: false), Facts("a.jpg")], Downloads);
        Assert.Equal(new[] { "b.jpg", "a.jpg" }, sources.Select(source => source.Name).ToArray());
    }

    [Fact]
    public void ACategoryTheOrganizerDoesNotCoverIsIgnoredWithoutAWait()
    {
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts("doc.pdf", modified: Now), Downloads)!;
        Assert.Equal(WhatsAppSourceDecision.NotCovered, WhatsAppOrganizerPlanner.Decide(source, Settings(categories: [WhatsAppDownloadCategory.Image]), Now));
    }

    [Fact]
    public void AFileChangedMoreRecentlyThanTheDelayWaits()
    {
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts(created: Now.AddHours(-3), modified: Now.AddMinutes(-4)), Downloads)!;
        Assert.Equal(WhatsAppSourceDecision.NotYetStable, WhatsAppOrganizerPlanner.Decide(source, Settings(delay: 5), Now));
        Assert.Equal(Now.AddMinutes(-4).AddSeconds(5 * 60 + 1), WhatsAppOrganizerPlanner.NextEligible(source, Settings(delay: 5)));
    }

    [Fact]
    public void AFileSettledForTheDelayIsReadyAndOneTickEarlierIsNot()
    {
        var ready = WhatsAppOrganizerPlanner.SourceFile(Facts(created: Now.AddMinutes(-5), modified: Now.AddMinutes(-5)), Downloads)!;
        var early = WhatsAppOrganizerPlanner.SourceFile(Facts(created: Now.AddMinutes(-5).AddTicks(1), modified: Now.AddMinutes(-5)), Downloads)!;
        Assert.Equal(WhatsAppSourceDecision.Ready, WhatsAppOrganizerPlanner.Decide(ready, Settings(delay: 5), Now));
        Assert.Equal(WhatsAppSourceDecision.NotYetStable, WhatsAppOrganizerPlanner.Decide(early, Settings(delay: 5), Now));
    }

    [Theory]
    [InlineData(1, 61, WhatsAppSourceDecision.Ready)]
    [InlineData(1, 59, WhatsAppSourceDecision.NotYetStable)]
    [InlineData(15, 14 * 60, WhatsAppSourceDecision.NotYetStable)]
    [InlineData(15, 15 * 60, WhatsAppSourceDecision.Ready)]
    [InlineData(60, 59 * 60, WhatsAppSourceDecision.NotYetStable)]
    [InlineData(60, 61 * 60, WhatsAppSourceDecision.Ready)]
    public void TheDelayDecidesWhenAFileIsReady(int delay, int ageSeconds, WhatsAppSourceDecision expected)
    {
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts(created: Now.AddSeconds(-ageSeconds), modified: Now.AddSeconds(-ageSeconds)), Downloads)!;
        Assert.Equal(expected, WhatsAppOrganizerPlanner.Decide(source, Settings(delay: delay), Now));
    }

    [Fact]
    public void ASourceStillMatchesOnlyWithTheSameIdSizeAndModificationTime()
    {
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts(modified: Now.AddHours(-1)), Downloads)!;
        Assert.True(WhatsAppOrganizerPlanner.SourceStillMatches(source, "1:1", 500, Now.AddHours(-1)));
        Assert.True(WhatsAppOrganizerPlanner.SourceStillMatches(source, "1:1", 500, Now.AddHours(-1).AddTicks(5_000)));
        Assert.False(WhatsAppOrganizerPlanner.SourceStillMatches(source, "1:1", 500, Now.AddHours(-1).AddMilliseconds(1)));
        Assert.False(WhatsAppOrganizerPlanner.SourceStillMatches(source, "1:1", 500, Now.AddHours(-1).AddSeconds(-1)));
        Assert.False(WhatsAppOrganizerPlanner.SourceStillMatches(source, "1:2", 500, Now.AddHours(-1)));
        Assert.False(WhatsAppOrganizerPlanner.SourceStillMatches(source, null, 500, Now.AddHours(-1)));
        Assert.False(WhatsAppOrganizerPlanner.SourceStillMatches(source, "1:1", 501, Now.AddHours(-1)));
    }

    // MARK: Planner: duplicates and destinations

    [Theory]
    [InlineData(WhatsAppDuplicateAction.TrashNew, null, WhatsAppDuplicateOutcome.MoveAsNew)]
    [InlineData(WhatsAppDuplicateAction.KeepBoth, null, WhatsAppDuplicateOutcome.MoveAsNew)]
    [InlineData(WhatsAppDuplicateAction.ReplaceExisting, null, WhatsAppDuplicateOutcome.MoveAsNew)]
    [InlineData(WhatsAppDuplicateAction.TrashNew, 0, WhatsAppDuplicateOutcome.TrashNew)]
    [InlineData(WhatsAppDuplicateAction.TrashNew, 3, WhatsAppDuplicateOutcome.TrashNew)]
    [InlineData(WhatsAppDuplicateAction.KeepBoth, 0, WhatsAppDuplicateOutcome.MoveAsNew)]
    [InlineData(WhatsAppDuplicateAction.ReplaceExisting, 2, WhatsAppDuplicateOutcome.ReplaceExisting)]
    public void TheDuplicateActionDecidesWhatHappensToAKnownFile(WhatsAppDuplicateAction action, int? index, WhatsAppDuplicateOutcome expected) =>
        Assert.Equal(expected, WhatsAppOrganizerPlanner.DuplicateOutcome(action, index));

    [Theory]
    [InlineData(WhatsAppOrganizerLayout.Flat, @"C:\Sorted")]
    [InlineData(WhatsAppOrganizerLayout.Category, @"C:\Sorted\Images")]
    [InlineData(WhatsAppOrganizerLayout.Month, @"C:\Sorted\2026-11")]
    public void TheTargetFolderFollowsTheLayout(WhatsAppOrganizerLayout layout, string expected)
    {
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts("a.jpg", created: Now), Downloads)!;
        Assert.Equal(expected, WhatsAppOrganizerPlanner.TargetFolder(Settings(layout), source, Utc));
    }

    [Fact]
    public void TheMonthFolderUsesTheDownloadDateNotTheOrganizeDate()
    {
        var october = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts("a.jpg", created: october, modified: october), Downloads)!;
        Assert.Equal(@"C:\Sorted\2026-10", WhatsAppOrganizerPlanner.TargetFolder(Settings(WhatsAppOrganizerLayout.Month), source, Utc));
    }

    [Fact]
    public void TheDestinationPathIsTheFolderPlusAUniqueName()
    {
        var source = WhatsAppOrganizerPlanner.SourceFile(Facts("a.jpg", created: Now), Downloads)!;
        var settings = Settings(WhatsAppOrganizerLayout.Category);
        Assert.Equal(@"C:\Sorted\Images\a.jpg", WhatsAppOrganizerPlanner.DestinationPath(settings, source, _ => false, null, Utc));
        Assert.Equal(@"C:\Sorted\Images\a 2.jpg",
            WhatsAppOrganizerPlanner.DestinationPath(settings, source, path => path == @"C:\Sorted\Images\a.jpg", null, Utc));
        Assert.Equal(@"C:\Sorted\Images\a 3.jpg",
            WhatsAppOrganizerPlanner.DestinationPath(settings, source, _ => false, [@"C:\Sorted\Images\a.jpg", @"C:\Sorted\Images\a 2.jpg"], Utc));
    }

    [Fact]
    public void AStagingFileSitsBesideTheDestinationWithItsExtension()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var staging = WhatsAppOrganizerPlanner.StagingPath(@"C:\Sorted\Images\a.jpg", id);
        Assert.Equal(@"C:\Sorted\Images", Path.GetDirectoryName(staging));
        Assert.Equal(".jpg", Path.GetExtension(staging));
        Assert.StartsWith(".notchly-partial-", Path.GetFileName(staging));
        Assert.Contains("11111111-2222-3333-4444-555555555555", Path.GetFileName(staging));
    }

    // MARK: Digest

    [Fact]
    public void Sha256MatchesTheKnownVectors()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", WhatsAppOrganizerPlanner.Sha256Hex("abc"u8));
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", WhatsAppOrganizerPlanner.Sha256Hex(ReadOnlySpan<byte>.Empty));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", WhatsAppOrganizerPlanner.Sha256Hex(new MemoryStream("abc"u8.ToArray())));
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", WhatsAppOrganizerPlanner.Sha256Hex(new MemoryStream()));
    }

    [Fact]
    public void AStreamLongerThanTheReadBufferHashesLikeTheSameBytes()
    {
        var bytes = new byte[2_621_447];
        new Random(7).NextBytes(bytes);
        Assert.Equal(WhatsAppOrganizerPlanner.Sha256Hex(bytes), WhatsAppOrganizerPlanner.Sha256Hex(new MemoryStream(bytes)));
        Assert.Equal(64, WhatsAppOrganizerPlanner.Sha256Hex(bytes).Length);
        Assert.Equal(WhatsAppOrganizerPlanner.Sha256Hex(bytes).ToLowerInvariant(), WhatsAppOrganizerPlanner.Sha256Hex(bytes));
    }

    // MARK: Guards and schedule

    [Fact]
    public void ARunWhileAnotherPassIsRunningRetriesInAMinute()
    {
        foreach (var phase in new[] { WhatsAppOrganizerPhase.Organizing, WhatsAppOrganizerPhase.Undoing })
            Assert.Equal(new WhatsAppOrganizerGate(WhatsAppOrganizerGateAction.Retry, 60),
                WhatsAppOrganizerPlanner.Gate(phase, true, true, true, WhatsAppManagerPhase.Idle, false, false));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void ATurnedOffFeatureOrMissingFolderGoesIdle(bool feature, bool organizer, bool folder) =>
        Assert.Equal(WhatsAppOrganizerGateAction.Idle,
            WhatsAppOrganizerPlanner.Gate(WhatsAppOrganizerPhase.Waiting, feature, organizer, folder, WhatsAppManagerPhase.Idle, false, true).Action);

    [Fact]
    public void ACleanerThatIsScanningOrCleaningMakesEvenAManualRunWaitFiveMinutes()
    {
        foreach (var manager in new[] { WhatsAppManagerPhase.Scanning, WhatsAppManagerPhase.Cleaning })
            foreach (var manual in new[] { true, false })
                Assert.Equal(new WhatsAppOrganizerGate(WhatsAppOrganizerGateAction.Retry, 300),
                    WhatsAppOrganizerPlanner.Gate(WhatsAppOrganizerPhase.Idle, true, true, true, manager, false, manual));
    }

    [Fact]
    public void AnOpenReviewBlocksAnAutomaticRunButNotAManualOne()
    {
        Assert.Equal(new WhatsAppOrganizerGate(WhatsAppOrganizerGateAction.Retry, 300),
            WhatsAppOrganizerPlanner.Gate(WhatsAppOrganizerPhase.Idle, true, true, true, WhatsAppManagerPhase.Results, true, false));
        Assert.Equal(WhatsAppOrganizerGateAction.Run,
            WhatsAppOrganizerPlanner.Gate(WhatsAppOrganizerPhase.Idle, true, true, true, WhatsAppManagerPhase.Results, true, true).Action);
    }

    [Fact]
    public void WhenNothingIsInTheWayThePassRuns()
    {
        foreach (var phase in new[] { WhatsAppOrganizerPhase.Idle, WhatsAppOrganizerPhase.Waiting, WhatsAppOrganizerPhase.Done(1, 0, 0), WhatsAppOrganizerPhase.FailedUndo })
            Assert.Equal(WhatsAppOrganizerGateAction.Run,
                WhatsAppOrganizerPlanner.Gate(phase, true, true, true, WhatsAppManagerPhase.Idle, false, false).Action);
    }

    [Fact]
    public void ABusyPassOutranksEveryOtherGuard() =>
        Assert.Equal(60, WhatsAppOrganizerPlanner.Gate(WhatsAppOrganizerPhase.Organizing, false, false, false, WhatsAppManagerPhase.Scanning, true, false).DelaySeconds);

    [Fact]
    public void TheDelayToAWantedTimeIsAtLeastOneSecond()
    {
        Assert.Equal(90, WhatsAppOrganizerPlanner.DelaySecondsUntil(Now.AddSeconds(90), Now));
        Assert.Equal(1, WhatsAppOrganizerPlanner.DelaySecondsUntil(Now.AddSeconds(-30), Now));
        Assert.Equal(1, WhatsAppOrganizerPlanner.DelaySecondsUntil(Now.AddMilliseconds(200), Now));
        Assert.Equal(Now.AddSeconds(2), WhatsAppOrganizerPlanner.FireTime(Now, WhatsAppOrganizerPlanner.DebounceSeconds));
        Assert.Equal(Now.AddSeconds(1), WhatsAppOrganizerPlanner.FireTime(Now, 0));
    }

    [Fact]
    public void ANewRequestOnlyReplacesAPendingTimerThatFiresLater()
    {
        Assert.True(WhatsAppOrganizerPlanner.ShouldReplaceTimer(null, Now));
        Assert.True(WhatsAppOrganizerPlanner.ShouldReplaceTimer(Now.AddSeconds(10), Now.AddSeconds(2)));
        Assert.False(WhatsAppOrganizerPlanner.ShouldReplaceTimer(Now.AddSeconds(2), Now.AddSeconds(2)));
        Assert.False(WhatsAppOrganizerPlanner.ShouldReplaceTimer(Now.AddSeconds(1), Now.AddSeconds(2)));
    }

    [Fact]
    public void SchedulingKeepsADoneResultAndABusyPassAndOtherwiseWaits()
    {
        var done = WhatsAppOrganizerPhase.Done(2, 1, 0);
        Assert.Equal(done, WhatsAppOrganizerPlanner.PhaseAfterScheduling(done));
        Assert.Equal(WhatsAppOrganizerPhase.Organizing, WhatsAppOrganizerPlanner.PhaseAfterScheduling(WhatsAppOrganizerPhase.Organizing));
        Assert.Equal(WhatsAppOrganizerPhase.Undoing, WhatsAppOrganizerPlanner.PhaseAfterScheduling(WhatsAppOrganizerPhase.Undoing));
        Assert.Equal(WhatsAppOrganizerPhase.Waiting, WhatsAppOrganizerPlanner.PhaseAfterScheduling(WhatsAppOrganizerPhase.Idle));
        Assert.Equal(WhatsAppOrganizerPhase.Waiting, WhatsAppOrganizerPlanner.PhaseAfterScheduling(WhatsAppOrganizerPhase.FailedUndo));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(5, 1)]
    [InlineData(60, 6)]
    [InlineData(300, 10)]
    [InlineData(10_000, 10)]
    public void TheTimerToleranceIsATenthOfTheDelayBetweenOneAndTenSeconds(double delay, double expected) =>
        Assert.Equal(expected, WhatsAppOrganizerPlanner.TimerToleranceSeconds(delay));

    [Theory]
    [InlineData(1, 0, true, true)]
    [InlineData(0, 1, true, true)]
    [InlineData(0, 0, true, false)]
    [InlineData(3, 2, false, false)]
    public void ANotificationNeedsSomethingDoneAndTheSettingOn(int moved, int duplicates, bool notify, bool expected) =>
        Assert.Equal(expected, WhatsAppOrganizerPlanner.ShouldNotify(moved, duplicates, notify));

    [Fact]
    public void OrganizerPhasesCarryTheirCounts()
    {
        var done = WhatsAppOrganizerPhase.Done(3, 2, 1);
        Assert.True(done.IsDone);
        Assert.Equal((3, 2, 1), (done.Moved, done.Duplicates, done.Failed));
        Assert.False(done.IsBusy);
        Assert.True(WhatsAppOrganizerPhase.Organizing.IsBusy);
        Assert.True(WhatsAppOrganizerPhase.Undoing.IsBusy);
        Assert.False(WhatsAppOrganizerPhase.Waiting.IsBusy);
        Assert.False(WhatsAppOrganizerPhase.Idle.IsDone);
    }

    // MARK: Settings

    [Fact]
    public void TheOrganizersDefaultsAreFlatTrashNewFiveMinutesAllCategoriesInWhatsApp()
    {
        var settings = WhatsAppOrganizerSettings.FromStored(Downloads, "", 5, "image,video,audio,document,archive,other", "flat", "trashNew");
        Assert.Equal(Path.Combine(Downloads, "WhatsApp"), settings.Destination);
        Assert.Equal(5, settings.DelayMinutes);
        Assert.Equal(6, settings.Categories.Count);
        Assert.Equal(WhatsAppOrganizerLayout.Flat, settings.Layout);
        Assert.Equal(WhatsAppDuplicateAction.TrashNew, settings.DuplicateAction);
    }

    [Fact]
    public void UnknownStoredChoicesFallBackToUpstreamsDefaults()
    {
        var settings = WhatsAppOrganizerSettings.FromStored(Downloads, null, 999, null, "year", "overwrite");
        Assert.Equal(5, settings.DelayMinutes);
        Assert.Equal(WhatsAppOrganizerLayout.Flat, settings.Layout);
        Assert.Equal(WhatsAppDuplicateAction.TrashNew, settings.DuplicateAction);
        Assert.Equal(WhatsAppDownloadSupport.DefaultOrganizerCategories, settings.Categories);
    }

    [Fact]
    public void StoredChoicesAreReadAsTheyWere()
    {
        var settings = WhatsAppOrganizerSettings.FromStored(Downloads, @"D:\Sorted", 15, "document,image", "month", "replaceExisting");
        Assert.Equal(@"D:\Sorted", settings.Destination);
        Assert.Equal(15, settings.DelayMinutes);
        Assert.True(settings.Categories.SetEquals([WhatsAppDownloadCategory.Document, WhatsAppDownloadCategory.Image]));
        Assert.Equal(WhatsAppOrganizerLayout.Month, settings.Layout);
        Assert.Equal(WhatsAppDuplicateAction.ReplaceExisting, settings.DuplicateAction);
    }

    [Fact]
    public void ADestinationOfDownloadsItselfBecomesTheWhatsAppFolder() =>
        Assert.Equal(Path.Combine(Downloads, "WhatsApp"),
            WhatsAppOrganizerSettings.FromStored(Downloads, Downloads + @"\", 5, "image", "flat", "keepBoth").Destination);

    // MARK: A whole pass

    private static WhatsAppUndoAction[] Actions(string moved) => [Move(Path.Combine(Sorted, moved), Path.Combine(Downloads, moved))];

    [Fact]
    public void ANothingToDoPassHasNoUndoAndKeepsTheRecords()
    {
        var run = new WhatsAppOrganizerRun([Rec("a", "a.jpg", 5)], _ => true);
        var result = run.Build(Now, Guid.NewGuid());
        Assert.Equal((0, 0, 0), (result.Moved, result.Duplicates, result.Failed));
        Assert.Null(result.Undo);
        Assert.Null(result.NextEligible);
        Assert.Single(result.Records);
    }

    [Fact]
    public void MovedFilesAreCountedRecordedAndUndoableNewestFirst()
    {
        var stored = new[] { Rec("old", "old.jpg", 500) };
        var run = new WhatsAppOrganizerRun(stored, _ => true);
        run.RecordMoved(Rec("n1", "one.jpg", 0), Actions("one.jpg"));
        run.RecordMoved(Rec("n2", "two.jpg", 0), Actions("two.jpg"));
        var id = Guid.NewGuid();
        var result = run.Build(Now, id);
        Assert.Equal(2, result.Moved);
        Assert.Equal(0, result.Duplicates);
        Assert.Equal(new[] { "old", "n1", "n2" }, result.Records.Select(record => record.Digest).ToArray());
        var undo = result.Undo!;
        Assert.Equal(id, undo.Id);
        Assert.Equal(Now, undo.CreatedAt);
        Assert.Equal(new[] { Path.Combine(Sorted, "two.jpg"), Path.Combine(Sorted, "one.jpg") }, undo.Actions.Select(action => action.CurrentPath).ToArray());
        Assert.Equal(stored, undo.RecordsBefore.ToArray());
        Assert.Equal(result.Records.ToArray(), undo.RecordsAfter.ToArray());
    }

    [Fact]
    public void AMoveWithTwoActionsKeepsThemInOrderAheadOfEarlierMoves()
    {
        var run = new WhatsAppOrganizerRun([], _ => true);
        run.RecordMoved(Rec("a", "a.jpg"), Actions("a.jpg"));
        WhatsAppUndoAction[] crossVolume =
        [
            new(WhatsAppUndoActionKind.Trash, @"C:\Sorted\b.jpg", null),
            Move(@"C:\Trash\b.jpg", @"C:\Users\test\Downloads\b.jpg"),
        ];
        run.RecordMoved(Rec("b", "b.jpg"), crossVolume);
        var actions = run.Build(Now, Guid.NewGuid()).Undo!.Actions;
        Assert.Equal(3, actions.Count);
        Assert.Equal(WhatsAppUndoActionKind.Trash, actions[0].Kind);
        Assert.Equal(@"C:\Trash\b.jpg", actions[1].CurrentPath);
        Assert.Equal(Path.Combine(Sorted, "a.jpg"), actions[2].CurrentPath);
    }

    [Fact]
    public void ATrashedDuplicateCountsAsADuplicateAndNotAsMoved()
    {
        var run = new WhatsAppOrganizerRun([Rec("x", "x.jpg")], _ => true);
        run.RecordTrashedDuplicate([Move(@"C:\Trash\x.jpg", @"C:\Users\test\Downloads\x.jpg")]);
        var result = run.Build(Now, Guid.NewGuid());
        Assert.Equal((0, 1, 0), (result.Moved, result.Duplicates, result.Failed));
        Assert.NotNull(result.Undo);
        Assert.Single(result.Records);
    }

    [Fact]
    public void ATrashedDuplicateWithoutAnUndoLocationHasNoUndo()
    {
        var run = new WhatsAppOrganizerRun([Rec("x", "x.jpg")], _ => true);
        run.RecordTrashedDuplicate([]);
        var result = run.Build(Now, Guid.NewGuid());
        Assert.Equal(1, result.Duplicates);
        Assert.Null(result.Undo);
    }

    [Fact]
    public void AReplacedDuplicateCountsAsMovedAndDuplicateAndSwapsTheRecord()
    {
        var run = new WhatsAppOrganizerRun([Rec("x", "x.jpg", 100), Rec("y", "y.jpg", 50)], _ => true);
        var replacement = Rec("x", "x.jpg", 0, original: "IMG new.jpg");
        run.RecordReplaced(0, replacement, Actions("x.jpg"));
        var result = run.Build(Now, Guid.NewGuid());
        Assert.Equal((1, 1, 0), (result.Moved, result.Duplicates, result.Failed));
        Assert.Contains(replacement, result.Records);
        Assert.Equal(2, result.Records.Count);
        Assert.Equal(new[] { Path.Combine(Sorted, "x.jpg") }, WhatsAppOrganizerRecords.AffectedRecordPaths(result.Undo!).ToArray());
    }

    [Fact]
    public void KeepBothMovesTheSecondCopyAsANewRecordWithTheSameDigest()
    {
        var run = new WhatsAppOrganizerRun([Rec("x", "x.jpg", 100)], _ => true);
        run.RecordMoved(Rec("x", "x 2.jpg", 0), Actions("x 2.jpg"));
        var result = run.Build(Now, Guid.NewGuid());
        Assert.Equal((1, 0, 0), (result.Moved, result.Duplicates, result.Failed));
        Assert.Equal(2, result.Records.Count(record => record.Digest == "x"));
    }

    [Fact]
    public void FailuresAreCountedAndAFailureAloneLeavesNoUndo()
    {
        var run = new WhatsAppOrganizerRun([], _ => true);
        run.RecordFailure();
        run.RecordFailure();
        var result = run.Build(Now, Guid.NewGuid());
        Assert.Equal(2, result.Failed);
        Assert.Null(result.Undo);
    }

    [Fact]
    public void ThePassRemembersTheEarliestTimeAWaitingFileBecomesReady()
    {
        var run = new WhatsAppOrganizerRun([], _ => true);
        run.NoteNotYetStable(Now.AddMinutes(4));
        run.NoteNotYetStable(Now.AddMinutes(2));
        run.NoteNotYetStable(Now.AddMinutes(9));
        Assert.Equal(Now.AddMinutes(2), run.Build(Now, Guid.NewGuid()).NextEligible);
    }

    [Fact]
    public void ARecordWhoseDestinationVanishedIsDroppedFromThePassButKeptInTheUndoBaseline()
    {
        var gone = Rec("g", "gone.jpg", 20);
        var kept = Rec("k", "kept.jpg", 10);
        var run = new WhatsAppOrganizerRun([gone, kept], path => !path.EndsWith("gone.jpg"));
        run.RecordMoved(Rec("n", "new.jpg", 0), Actions("new.jpg"));
        var result = run.Build(Now, Guid.NewGuid());
        Assert.DoesNotContain(gone, result.Records);
        Assert.Equal(new[] { gone, kept }, result.Undo!.RecordsBefore.ToArray());
        Assert.True(WhatsAppOrganizerRecords.AffectedRecordPaths(result.Undo!).Contains(gone.DestinationPath));
    }

    [Fact]
    public void ThePassCapsItsRecordsAtFiveThousand()
    {
        var stored = Enumerable.Range(0, 5_000).Select(i => new WhatsAppOrganizerRecord("d" + i, @"C:\S\f" + i, "f", 1, Now.AddDays(-30).AddMinutes(i))).ToList();
        var run = new WhatsAppOrganizerRun(stored, _ => true);
        run.RecordMoved(Rec("fresh", "fresh.jpg", 0), Actions("fresh.jpg"));
        var result = run.Build(Now, Guid.NewGuid());
        Assert.Equal(5_000, result.Records.Count);
        Assert.DoesNotContain(result.Records, record => record.Digest == "d0");
        Assert.Equal("fresh", result.Records[^1].Digest);
    }

    [Fact]
    public void AnAbortedPassIsOneFailureAndTouchesNoRecords()
    {
        var stored = new[] { Rec("a", "a.jpg") };
        var result = WhatsAppOrganizerRun.Aborted(stored);
        Assert.Equal((0, 0, 1), (result.Moved, result.Duplicates, result.Failed));
        Assert.Null(result.Undo);
        Assert.Null(result.NextEligible);
        Assert.Equal(stored, result.Records.ToArray());
    }

    [Fact]
    public void APassCanBeUndoneRightAfterItRunsAndTheRecordsGoBackToWhatTheyWere()
    {
        var existing = Rec("x", "x.jpg", 100);
        var run = new WhatsAppOrganizerRun([existing], _ => true);
        run.RecordMoved(Rec("n", "new.jpg", 0), Actions("new.jpg"));
        var result = run.Build(Now, Guid.NewGuid());
        Assert.True(WhatsAppOrganizerRecords.RecordsAllowUndo(result.Undo!, result.Records));
        Assert.Equal(new[] { existing }, WhatsAppOrganizerRecords.RecordsAfterUndo(result.Undo!, result.Records).ToArray());
    }

    [Fact]
    public void ATwoPassHistoryUndoesOnlyTheNewestWhileItsRecordsAreUntouched()
    {
        var first = new WhatsAppOrganizerRun([], _ => true);
        first.RecordMoved(Rec("a", "a.jpg", 30), Actions("a.jpg"));
        var firstResult = first.Build(Now.AddHours(-2), Guid.NewGuid());
        var second = new WhatsAppOrganizerRun(firstResult.Records, _ => true);
        second.RecordMoved(Rec("b", "b.jpg", 10), Actions("b.jpg"));
        var secondResult = second.Build(Now.AddHours(-1), Guid.NewGuid());

        var history = WhatsAppOrganizerRecords.TransactionsAfterAdding([firstResult.Undo!], secondResult.Undo!, Now);
        var newest = WhatsAppOrganizerRecords.Select(history, null)!;
        Assert.Equal(secondResult.Undo!.Id, newest.Id);
        Assert.True(WhatsAppOrganizerRecords.RecordsAllowUndo(newest, secondResult.Records));
        var afterUndo = WhatsAppOrganizerRecords.RecordsAfterUndo(newest, secondResult.Records);
        Assert.Equal(firstResult.Records.ToArray(), afterUndo.ToArray());
        // With the newer pass undone, the older transaction is still allowed to run.
        Assert.True(WhatsAppOrganizerRecords.RecordsAllowUndo(firstResult.Undo!, afterUndo));
    }
}
