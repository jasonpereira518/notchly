// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the data side of upstream Sources/Vorssaint/Services/ManagedDownloads/WhatsAppDownloadOrganizer.swift: Record, the
// UndoTransaction and its Action, loadRecords/saveRecords, loadUndoTransactions/validUndoTransactions/saveUndoTransactions,
// recordMap, affectedRecordPaths, recordsAllowUndo, recordsAfterUndo and performUndo's per action rules.
// Windows changes: JSON through System.Text.Json (camelCase, ISO 8601 times, enum names as text) instead of Codable in
// UserDefaults; the settings value is the JSON text ("" when nothing is stored). A record is keyed by its destination path,
// compared as a normalised path without case (a Windows volume ignores case), where Swift compared exact strings. "trash" actions
// now mean the Recycle Bin. The App's restore step is told what to do by UndoStepFor (a pure version of performUndo's checks).
using System.Text.Json;
using System.Text.Json.Serialization;
using Notchly.Core.Media;

namespace Notchly.Core.ManagedDownloads;

/// <summary>
/// One organized file: its content digest (SHA-256, lower case hex), where it now lives, the name it had in Downloads, its size
/// and when it was organized.
/// </summary>
public sealed record WhatsAppOrganizerRecord(
    string Digest,
    string DestinationPath,
    string OriginalName,
    long Size,
    DateTimeOffset OrganizedAt);

/// <summary>What an undo step does.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WhatsAppUndoActionKind>))]
public enum WhatsAppUndoActionKind
{
    /// <summary>Move the item at the current path back to the restore path.</summary>
    Move,
    /// <summary>Move the item at the current path to the Recycle Bin (it was a copy made for a cross-volume move).</summary>
    Trash,
}

/// <summary>One step of an undo. A list of them is stored newest first, so replaying it from the top reverses the pass.</summary>
public sealed record WhatsAppUndoAction(WhatsAppUndoActionKind Kind, string CurrentPath, string? RestorePath);

/// <summary>Everything one organizer pass did, with the records before and after, so it can be reversed for seven days.</summary>
public sealed record WhatsAppUndoTransaction(
    Guid Id,
    IReadOnlyList<WhatsAppUndoAction> Actions,
    IReadOnlyList<WhatsAppOrganizerRecord> RecordsBefore,
    IReadOnlyList<WhatsAppOrganizerRecord> RecordsAfter,
    DateTimeOffset CreatedAt);

/// <summary>What the App does for one undo action after checking the disk.</summary>
public enum WhatsAppUndoStepKind
{
    /// <summary>Create the restore folder if needed and move <c>From</c> to <c>To</c>.</summary>
    Move,
    /// <summary>Move <c>From</c> to the Recycle Bin.</summary>
    Trash,
    /// <summary>Do nothing and count a failure.</summary>
    Fail,
}

/// <summary>An undo action resolved against the disk.</summary>
public readonly record struct WhatsAppUndoStep(WhatsAppUndoStepKind Kind, string From = "", string To = "");

/// <summary>Stored records and undo transactions, the rules for which undo may run and what it may touch.</summary>
public static class WhatsAppOrganizerRecords
{
    /// <summary>Records kept; the oldest go first.</summary>
    public const int MaximumRecords = 5_000;

    /// <summary>Undo transactions kept; the oldest go first.</summary>
    public const int MaximumUndoTransactions = 20;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    // MARK: Storage

    /// <summary>The settings text of a record list.</summary>
    public static string SerializeRecords(IEnumerable<WhatsAppOrganizerRecord> records) => JsonSerializer.Serialize(records.ToList(), Json);

    /// <summary>The records of a settings text; nothing stored or unreadable means no records (never a throw).</summary>
    public static IReadOnlyList<WhatsAppOrganizerRecord> DeserializeRecords(string? text) =>
        Deserialize<List<WhatsAppOrganizerRecord>>(text) ?? [];

    /// <summary>The settings text of the undo transactions.</summary>
    public static string SerializeTransactions(IEnumerable<WhatsAppUndoTransaction> transactions) =>
        JsonSerializer.Serialize(transactions.ToList(), Json);

    /// <summary>The undo transactions of a settings text; nothing stored or unreadable means none.</summary>
    public static IReadOnlyList<WhatsAppUndoTransaction> DeserializeTransactions(string? text) =>
        Deserialize<List<WhatsAppUndoTransaction>>(text) ?? [];

    private static T? Deserialize<T>(string? text) where T : class
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonSerializer.Deserialize<T>(text, Json); }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    // MARK: Records

    /// <summary>The records ordered by when they were organized (oldest first) and cut to the newest <see cref="MaximumRecords"/>.</summary>
    public static IReadOnlyList<WhatsAppOrganizerRecord> Pruned(IEnumerable<WhatsAppOrganizerRecord> records) =>
        records.OrderBy(record => record.OrganizedAt).TakeLast(MaximumRecords).ToList();

    /// <summary>The records whose destination still exists (a pass starts from these).</summary>
    public static List<WhatsAppOrganizerRecord> WithExistingDestinations(IEnumerable<WhatsAppOrganizerRecord> records, Func<string, bool> exists) =>
        records.Where(record => exists(record.DestinationPath)).ToList();

    /// <summary>The destinations of the stored records as normalised paths: where the cleaner also looks for organized files.</summary>
    public static IReadOnlySet<string> ManagedDestinationPaths(IEnumerable<WhatsAppOrganizerRecord> records) =>
        records.Select(record => MediaNaming.NormalizedPath(record.DestinationPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The index of the first record with this digest whose file still exists with the same content. A record whose file is gone, or
    /// whose content no longer hashes to the digest, is dropped from the list on the way (the list is edited in place).
    /// </summary>
    /// <param name="digestOf">The digest of the file at a path, or null when it is missing or unreadable.</param>
    public static int? FirstValidRecordIndex(string digest, List<WhatsAppOrganizerRecord> records, Func<string, string?> digestOf)
    {
        var index = 0;
        while (index < records.Count)
        {
            if (!DigestsEqual(records[index].Digest, digest)) { index++; continue; }
            var current = digestOf(records[index].DestinationPath);
            if (current is null || !DigestsEqual(current, digest))
            {
                records.RemoveAt(index);
                continue;
            }
            return index;
        }
        return null;
    }

    private static bool DigestsEqual(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    // MARK: Undo transactions

    /// <summary>The transactions that can still run, oldest first.</summary>
    public static IReadOnlyList<WhatsAppUndoTransaction> ValidTransactions(IEnumerable<WhatsAppUndoTransaction> stored, DateTimeOffset now) =>
        stored.Where(transaction => WhatsAppDownloadSupport.OrganizerUndoIsValid(transaction.CreatedAt, now))
            .OrderBy(transaction => transaction.CreatedAt)
            .ToList();

    /// <summary>The valid transactions plus a new one, the newest <see cref="MaximumUndoTransactions"/> of them.</summary>
    public static IReadOnlyList<WhatsAppUndoTransaction> TransactionsAfterAdding(
        IEnumerable<WhatsAppUndoTransaction> stored, WhatsAppUndoTransaction added, DateTimeOffset now) =>
        ValidTransactions(stored, now).Append(added).TakeLast(MaximumUndoTransactions).ToList();

    /// <summary>The transactions with one taken out (after it was undone).</summary>
    public static IReadOnlyList<WhatsAppUndoTransaction> TransactionsAfterRemoving(IEnumerable<WhatsAppUndoTransaction> stored, Guid id) =>
        stored.Where(transaction => transaction.Id != id).ToList();

    /// <summary>
    /// The transaction an undo request means: the newest valid one when no id is given, the one with that id when it is valid, and
    /// none when the id is unknown or expired.
    /// </summary>
    public static WhatsAppUndoTransaction? Select(IReadOnlyList<WhatsAppUndoTransaction> valid, Guid? id) =>
        id is { } wanted ? valid.FirstOrDefault(transaction => transaction.Id == wanted) : valid.LastOrDefault();

    /// <summary>Whether any undo can run (upstream canUndo).</summary>
    public static bool CanUndo(IEnumerable<WhatsAppUndoTransaction> stored, DateTimeOffset now) => ValidTransactions(stored, now).Count > 0;

    /// <summary>Records by destination path (normalised, without case); when a path appears twice the later record wins.</summary>
    public static IReadOnlyDictionary<string, WhatsAppOrganizerRecord> RecordMap(IEnumerable<WhatsAppOrganizerRecord> records)
    {
        var map = new Dictionary<string, WhatsAppOrganizerRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records) map[MediaNaming.NormalizedPath(record.DestinationPath)] = record;
        return map;
    }

    /// <summary>The destination paths whose record differs between the transaction's before and after lists: the only ones an undo may touch.</summary>
    public static IReadOnlySet<string> AffectedRecordPaths(WhatsAppUndoTransaction transaction)
    {
        var before = RecordMap(transaction.RecordsBefore);
        var after = RecordMap(transaction.RecordsAfter);
        var paths = new HashSet<string>(before.Keys, StringComparer.OrdinalIgnoreCase);
        paths.UnionWith(after.Keys);
        paths.RemoveWhere(path => before.TryGetValue(path, out var left) == after.TryGetValue(path, out var right) && Equals(left, right));
        return paths;
    }

    /// <summary>
    /// Whether the stored records still hold exactly what the transaction left at every path it affected. When a later pass changed
    /// one of them the undo would put back something stale, so it does not run.
    /// </summary>
    public static bool RecordsAllowUndo(WhatsAppUndoTransaction transaction, IEnumerable<WhatsAppOrganizerRecord> current)
    {
        var expected = RecordMap(transaction.RecordsAfter);
        var now = RecordMap(current);
        foreach (var path in AffectedRecordPaths(transaction))
        {
            var has = now.TryGetValue(path, out var actual);
            var wants = expected.TryGetValue(path, out var wanted);
            if (has != wants || !Equals(actual, wanted)) return false;
        }
        return true;
    }

    /// <summary>
    /// The records after an undo: every record kept as it is except at the affected paths, which go back to what they were before the
    /// pass (and disappear when there was none). Ordered by when they were organized.
    /// </summary>
    public static IReadOnlyList<WhatsAppOrganizerRecord> RecordsAfterUndo(WhatsAppUndoTransaction transaction, IEnumerable<WhatsAppOrganizerRecord> current)
    {
        var before = RecordMap(transaction.RecordsBefore);
        var result = new Dictionary<string, WhatsAppOrganizerRecord>(RecordMap(current), StringComparer.OrdinalIgnoreCase);
        foreach (var path in AffectedRecordPaths(transaction))
        {
            if (before.TryGetValue(path, out var original)) result[path] = original;
            else result.Remove(path);
        }
        return result.Values.OrderBy(record => record.OrganizedAt).ThenBy(record => record.DestinationPath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// What to do for one undo action (performUndo): an item that is no longer where the action left it fails; a move without a
    /// restore path, or onto a path that is taken now, fails; otherwise the item is moved back or trashed.
    /// </summary>
    /// <param name="exists">Whether a path exists on disk now.</param>
    public static WhatsAppUndoStep UndoStepFor(WhatsAppUndoAction action, Func<string, bool> exists)
    {
        if (!exists(action.CurrentPath)) return new WhatsAppUndoStep(WhatsAppUndoStepKind.Fail);
        if (action.Kind == WhatsAppUndoActionKind.Trash) return new WhatsAppUndoStep(WhatsAppUndoStepKind.Trash, action.CurrentPath);
        if (string.IsNullOrEmpty(action.RestorePath) || exists(action.RestorePath)) return new WhatsAppUndoStep(WhatsAppUndoStepKind.Fail);
        return new WhatsAppUndoStep(WhatsAppUndoStepKind.Move, action.CurrentPath, action.RestorePath);
    }
}
