// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the decision parts of upstream Sources/Vorssaint/Services/ManagedDownloads/WhatsAppDownloadOrganizer.swift: settings(root:),
// the guards of run(manual:), schedule(after:), organize(root:settings:) (which file is next, the duplicate actions, the counters,
// the records and undo it ends with), sourceFiles(in:), sourceStillMatches, moveVerified's same volume test and sha256(of:).
// Everything that touches a disk (listing, hashing a path, moving, copying, trashing) stays in the App: it calls this class for the
// decisions and feeds the results back through WhatsAppOrganizerRun.
// Windows changes: Recycle Bin instead of Trash; the staging file of a verified copy or a replacement is named like the recorder's
// staging files (MediaNaming.TemporaryOutputPath, ".notchly-partial-GUID.ext") instead of ".vorssaint-UUID.partial"; a Windows move
// between two folders of one volume is a rename exactly as on macOS; the file id is "volumeSerial:fileIndex".
using System.Security.Cryptography;
using Notchly.Core.Media;

namespace Notchly.Core.ManagedDownloads;

/// <summary>The organizer's stored settings (upstream's private Settings).</summary>
/// <param name="Destination">The folder files are moved into.</param>
/// <param name="DelayMinutes">Quiet time before a file is moved: 1, 5, 15 or 60.</param>
/// <param name="Categories">The categories it organizes.</param>
/// <param name="Layout">Where inside the destination a file goes.</param>
/// <param name="DuplicateAction">What happens to a file whose bytes were organized before.</param>
public sealed record WhatsAppOrganizerSettings(
    string Destination,
    int DelayMinutes,
    IReadOnlySet<WhatsAppDownloadCategory> Categories,
    WhatsAppOrganizerLayout Layout,
    WhatsAppDuplicateAction DuplicateAction)
{
    /// <summary>
    /// The settings from their stored values: delay sanitised, categories decoded (a missing value means all six, the organizer's
    /// default), an unknown layout means flat, an unknown duplicate action means trashNew.
    /// </summary>
    public static WhatsAppOrganizerSettings FromStored(
        string downloadsFolder, string? destinationPath, int delayMinutes, string? categories, string? layout, string? duplicateAction) =>
        new(WhatsAppDownloadSupport.DestinationFolder(downloadsFolder, destinationPath),
            WhatsAppDownloadSupport.SanitizedOrganizerDelayMinutes(delayMinutes),
            WhatsAppDownloadSupport.DecodedCategories(categories, WhatsAppDownloadSupport.DefaultOrganizerCategories),
            WhatsAppRawValues.TryParseLayout(layout) ?? WhatsAppOrganizerLayout.Flat,
            WhatsAppRawValues.TryParseDuplicateAction(duplicateAction) ?? WhatsAppDuplicateAction.TrashNew);
}

/// <summary>A top level Downloads file the organizer may move (upstream's SourceFile).</summary>
public sealed record WhatsAppSourceFile(
    string Path,
    string Id,
    long Size,
    DateTimeOffset DownloadedAt,
    DateTimeOffset ModifiedAt,
    WhatsAppDownloadCategory Category)
{
    /// <summary>The file name.</summary>
    public string Name => WhatsAppDownloadSupport.FileNameOf(Path);
}

/// <summary>What the organizer does with a source file before reading its bytes.</summary>
public enum WhatsAppSourceDecision
{
    /// <summary>Not a category the organizer covers: ignored, not even scheduled for later.</summary>
    NotCovered,
    /// <summary>Changed or arrived too recently: look again at <see cref="WhatsAppOrganizerPlanner.NextEligible"/>.</summary>
    NotYetStable,
    /// <summary>Hash it and move it.</summary>
    Ready,
}

/// <summary>What happens to a file once its digest is known.</summary>
public enum WhatsAppDuplicateOutcome
{
    /// <summary>Move it into the destination as a new file (no duplicate, or keepBoth).</summary>
    MoveAsNew,
    /// <summary>The new copy goes to the Recycle Bin; the old one stays.</summary>
    TrashNew,
    /// <summary>The new copy replaces the old one, which goes to the Recycle Bin.</summary>
    ReplaceExisting,
}

/// <summary>What a run does next after the organizer's guards were checked.</summary>
public enum WhatsAppOrganizerGateAction
{
    /// <summary>Start the pass.</summary>
    Run,
    /// <summary>Do nothing now; look again after <see cref="WhatsAppOrganizerGate.DelaySeconds"/>.</summary>
    Retry,
    /// <summary>The organizer is off: go idle.</summary>
    Idle,
}

/// <summary>The outcome of the guards of upstream's run(manual:).</summary>
public readonly record struct WhatsAppOrganizerGate(WhatsAppOrganizerGateAction Action, double DelaySeconds = 0);

/// <summary>How a file reaches its destination.</summary>
public enum WhatsAppMoveStrategy
{
    /// <summary>One volume: a rename; no byte moves, so no re-hash.</summary>
    Rename,
    /// <summary>Another volume: copy next to the destination, check the digest, rename it into place, then trash the source.</summary>
    CopyVerifyTrash,
}

/// <summary>The rules of one organizer pass.</summary>
public static class WhatsAppOrganizerPlanner
{
    /// <summary>The pause after a change in Downloads before a pass runs, in seconds.</summary>
    public const double DebounceSeconds = 2;

    /// <summary>The retry while another pass is running, in seconds.</summary>
    public const double BusyRetrySeconds = 60;

    /// <summary>The retry while the cleaner is scanning, cleaning or being reviewed, and when the folder watch could not start, in seconds.</summary>
    public const double ManagerBusyRetrySeconds = 300;

    // MARK: Which files

    /// <summary>
    /// The files of Downloads' top level the organizer may touch: the cleaner's structural rules (attributed to WhatsApp, a regular,
    /// visible, finished file with a readable id) in the root itself, never the organized ones. The file's age is its Zone.Identifier
    /// time, otherwise its creation time.
    /// </summary>
    public static WhatsAppSourceFile? SourceFile(DownloadFileFacts facts, string downloadsFolder)
    {
        if (!WhatsAppCandidates.Qualifies(facts, WhatsAppCandidateLocation.TopLevel(downloadsFolder))) return null;
        return new WhatsAppSourceFile(
            MediaNaming.NormalizedPath(facts.Path), facts.Id, Math.Max(0, facts.Size), facts.EffectiveDownloadedAt, facts.ModifiedAt,
            WhatsAppDownloadSupport.CategoryOf(facts.Name));
    }

    /// <summary>Every source file among the facts of a folder listing, in the order given.</summary>
    public static IReadOnlyList<WhatsAppSourceFile> SourceFiles(IEnumerable<DownloadFileFacts> listing, string downloadsFolder) =>
        listing.Select(facts => SourceFile(facts, downloadsFolder)).OfType<WhatsAppSourceFile>().ToList();

    /// <summary>
    /// What to do with a source file: ignore a category that is not organized, wait for one that is not yet stable (the later of its
    /// download and last change must be at least the delay old), otherwise hash and move it.
    /// </summary>
    public static WhatsAppSourceDecision Decide(WhatsAppSourceFile source, WhatsAppOrganizerSettings settings, DateTimeOffset now)
    {
        if (!settings.Categories.Contains(source.Category)) return WhatsAppSourceDecision.NotCovered;
        return WhatsAppDownloadSupport.IsStableForOrganization(source.DownloadedAt, source.ModifiedAt, now, settings.DelayMinutes)
            ? WhatsAppSourceDecision.Ready
            : WhatsAppSourceDecision.NotYetStable;
    }

    /// <summary>When a not yet stable source file becomes stable (its later time + the delay + 1 second).</summary>
    public static DateTimeOffset NextEligible(WhatsAppSourceFile source, WhatsAppOrganizerSettings settings) =>
        WhatsAppDownloadSupport.NextEligibleTime(source.DownloadedAt, source.ModifiedAt, settings.DelayMinutes);

    /// <summary>
    /// Whether the file is still the one that was listed: the same id, the same size and a last write within a millisecond. Checked
    /// before a move and again after hashing, so a file still being written is never moved.
    /// </summary>
    public static bool SourceStillMatches(WhatsAppSourceFile source, string? currentId, long currentSize, DateTimeOffset currentModifiedAt) =>
        currentId == source.Id
        && currentSize == source.Size
        && Math.Abs((currentModifiedAt - source.ModifiedAt).TotalSeconds) < 0.001;

    // MARK: Duplicates and destinations

    /// <summary>What to do with a file that has (or has not) a valid record for the same bytes.</summary>
    /// <param name="validRecordIndex">The result of <see cref="WhatsAppOrganizerRecords.FirstValidRecordIndex"/>.</param>
    public static WhatsAppDuplicateOutcome DuplicateOutcome(WhatsAppDuplicateAction action, int? validRecordIndex)
    {
        if (validRecordIndex is null) return WhatsAppDuplicateOutcome.MoveAsNew;
        return action switch
        {
            WhatsAppDuplicateAction.TrashNew => WhatsAppDuplicateOutcome.TrashNew,
            WhatsAppDuplicateAction.ReplaceExisting => WhatsAppDuplicateOutcome.ReplaceExisting,
            _ => WhatsAppDuplicateOutcome.MoveAsNew,
        };
    }

    /// <summary>
    /// The folder a file goes to: the destination plus the layout's folders ("Images", "2026-11"), by the category and by the month
    /// of the download.
    /// </summary>
    public static string TargetFolder(WhatsAppOrganizerSettings settings, WhatsAppSourceFile source, TimeZoneInfo? zone = null) =>
        WhatsAppDownloadSupport.OrganizerRelativeComponents(settings.Layout, source.Category, source.DownloadedAt, zone)
            .Aggregate(settings.Destination, (folder, part) => Path.Combine(folder, part));

    /// <summary>The path a file takes in its target folder, with " 2", " 3" ... when the name is taken.</summary>
    public static string DestinationPath(
        WhatsAppOrganizerSettings settings, WhatsAppSourceFile source, Func<string, bool> exists,
        IEnumerable<string>? reservedPaths = null, TimeZoneInfo? zone = null)
    {
        var folder = TargetFolder(settings, source, zone);
        return Path.Combine(folder, WhatsAppDownloadSupport.UniqueDestinationName(folder, source.Name, exists, reservedPaths));
    }

    /// <summary>A rename on one volume, a verified copy across volumes (an unknown volume counts as another one).</summary>
    public static WhatsAppMoveStrategy MoveStrategy(string? sourceVolume, string? destinationVolume) =>
        WhatsAppDownloadSupport.IsSameVolume(sourceVolume, destinationVolume) ? WhatsAppMoveStrategy.Rename : WhatsAppMoveStrategy.CopyVerifyTrash;

    /// <summary>The hidden sibling of a destination a copy or a replaced file is staged in.</summary>
    public static string StagingPath(string destinationPath, Guid id) => MediaNaming.TemporaryOutputPath(destinationPath, id);

    /// <summary>The SHA-256 of a stream as lower case hex (the digest records are keyed by); reads in 1 MiB steps.</summary>
    public static string Sha256Hex(Stream stream)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1_048_576];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) hash.AppendData(buffer, 0, read);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The SHA-256 of bytes as lower case hex.</summary>
    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // MARK: Guards and schedule

    /// <summary>
    /// The guards of a run, in upstream's order: another pass running means retry in a minute; the feature or the organizer off,
    /// or no Downloads folder, means idle; the cleaner scanning or cleaning, or (for a pass nobody asked for) open for review,
    /// means retry in five minutes; otherwise run.
    /// </summary>
    public static WhatsAppOrganizerGate Gate(
        WhatsAppOrganizerPhase phase, bool featureEnabled, bool organizerEnabled, bool hasDownloadsFolder,
        WhatsAppManagerPhase managerPhase, bool reviewVisible, bool manual)
    {
        if (phase.IsBusy) return new(WhatsAppOrganizerGateAction.Retry, BusyRetrySeconds);
        if (!featureEnabled || !organizerEnabled || !hasDownloadsFolder) return new(WhatsAppOrganizerGateAction.Idle);
        if (managerPhase.IsBusy || (!manual && reviewVisible)) return new(WhatsAppOrganizerGateAction.Retry, ManagerBusyRetrySeconds);
        return new(WhatsAppOrganizerGateAction.Run);
    }

    /// <summary>Seconds until the next pass at a wanted moment: the time left, at least one second.</summary>
    public static double DelaySecondsUntil(DateTimeOffset wanted, DateTimeOffset now) => Math.Max(1, (wanted - now).TotalSeconds);

    /// <summary>The moment a scheduled pass fires: the delay (at least one second) from now.</summary>
    public static DateTimeOffset FireTime(DateTimeOffset now, double delaySeconds) => now.AddSeconds(Math.Max(1, delaySeconds));

    /// <summary>Whether a new schedule request replaces the pending timer: not when one is pending at or before the new time.</summary>
    public static bool ShouldReplaceTimer(DateTimeOffset? pending, DateTimeOffset requested) => pending is null || pending.Value > requested;

    /// <summary>The phase after scheduling: a finished pass keeps showing its result and a busy one stays busy; anything else waits.</summary>
    public static WhatsAppOrganizerPhase PhaseAfterScheduling(WhatsAppOrganizerPhase phase) =>
        phase.IsBusy || phase.IsDone ? phase : WhatsAppOrganizerPhase.Waiting;

    /// <summary>The tolerance of a timer: a tenth of the delay, between one and ten seconds.</summary>
    public static double TimerToleranceSeconds(double delaySeconds) => Math.Min(10, Math.Max(1, delaySeconds / 10));

    /// <summary>Whether a finished pass posts a notification: it moved or removed something and notifications are on.</summary>
    public static bool ShouldNotify(int moved, int duplicates, bool notifyEnabled) => moved + duplicates > 0 && notifyEnabled;
}

/// <summary>The result of one pass, ready to be stored.</summary>
/// <param name="Moved">Files moved into the destination (a replaced duplicate counts here and in Duplicates).</param>
/// <param name="Duplicates">Files that were exact duplicates.</param>
/// <param name="Failed">Files that could not be handled.</param>
/// <param name="Records">The records after the pass, oldest first and capped.</param>
/// <param name="Undo">What reverses the pass, or null when nothing was moved or trashed.</param>
/// <param name="NextEligible">When the earliest not yet stable file becomes stable, or null.</param>
public sealed record WhatsAppOrganizerRunResult(
    int Moved,
    int Duplicates,
    int Failed,
    IReadOnlyList<WhatsAppOrganizerRecord> Records,
    WhatsAppUndoTransaction? Undo,
    DateTimeOffset? NextEligible);

/// <summary>
/// The bookkeeping of one pass (the mutable locals of upstream's organize): the App decides per file with
/// <see cref="WhatsAppOrganizerPlanner"/>, does the file work, and reports what happened here; <see cref="Build"/> gives the result.
/// </summary>
public sealed class WhatsAppOrganizerRun
{
    private readonly List<WhatsAppOrganizerRecord> _records;
    private readonly List<WhatsAppUndoAction> _actions = [];
    private readonly IReadOnlyList<WhatsAppOrganizerRecord> _recordsBefore;
    private DateTimeOffset? _nextEligible;

    /// <summary>Starts a pass from the stored records, keeping only those whose destination still exists.</summary>
    public WhatsAppOrganizerRun(IReadOnlyList<WhatsAppOrganizerRecord> storedRecords, Func<string, bool> destinationExists)
    {
        _recordsBefore = storedRecords;
        _records = WhatsAppOrganizerRecords.WithExistingDestinations(storedRecords, destinationExists);
    }

    /// <summary>The working records; <see cref="WhatsAppOrganizerRecords.FirstValidRecordIndex"/> edits them in place.</summary>
    public List<WhatsAppOrganizerRecord> Records => _records;

    /// <summary>Files moved so far.</summary>
    public int Moved { get; private set; }

    /// <summary>Exact duplicates met so far.</summary>
    public int Duplicates { get; private set; }

    /// <summary>Files that failed so far.</summary>
    public int Failed { get; private set; }

    /// <summary>A file could not be handled (changed under the pass, unreadable, a move that failed).</summary>
    public void RecordFailure() => Failed++;

    /// <summary>A file was not yet stable: remember the earliest time worth looking again.</summary>
    public void NoteNotYetStable(DateTimeOffset eligibleAt) =>
        _nextEligible = _nextEligible is { } known && known <= eligibleAt ? known : eligibleAt;

    /// <summary>A new copy of a known file went to the Recycle Bin (trashNew); <paramref name="undoActions"/> reverse it, if any.</summary>
    public void RecordTrashedDuplicate(IEnumerable<WhatsAppUndoAction> undoActions)
    {
        Prepend(undoActions);
        Duplicates++;
    }

    /// <summary>A new copy replaced the file at <paramref name="recordIndex"/> (replaceExisting): it counts as moved and as a duplicate.</summary>
    public void RecordReplaced(int recordIndex, WhatsAppOrganizerRecord replacement, IEnumerable<WhatsAppUndoAction> undoActions)
    {
        _records[recordIndex] = replacement;
        Prepend(undoActions);
        Moved++;
        Duplicates++;
    }

    /// <summary>A file was moved into the destination as a new file (also keepBoth's second copy).</summary>
    public void RecordMoved(WhatsAppOrganizerRecord record, IEnumerable<WhatsAppUndoAction> undoActions)
    {
        Prepend(undoActions);
        _records.Add(record);
        Moved++;
    }

    /// <summary>Newer actions go first, so an undo replays them from the top and reverses the pass last move first.</summary>
    private void Prepend(IEnumerable<WhatsAppUndoAction> actions) => _actions.InsertRange(0, actions);

    /// <summary>The pass's result: records oldest first and capped at 5000, and an undo transaction when anything was done.</summary>
    public WhatsAppOrganizerRunResult Build(DateTimeOffset now, Guid transactionId)
    {
        var records = WhatsAppOrganizerRecords.Pruned(_records);
        var undo = _actions.Count == 0
            ? null
            : new WhatsAppUndoTransaction(transactionId, _actions.ToList(), _recordsBefore, records, now);
        return new WhatsAppOrganizerRunResult(Moved, Duplicates, Failed, records, undo, _nextEligible);
    }

    /// <summary>The result of a pass that could not start (the destination could not be created, Downloads could not be read): one failure, the stored records untouched.</summary>
    public static WhatsAppOrganizerRunResult Aborted(IReadOnlyList<WhatsAppOrganizerRecord> storedRecords) =>
        new(0, 0, 1, storedRecords, null, null);
}
