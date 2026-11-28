// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the three enums at the top of upstream Sources/Vorssaint/Services/ManagedDownloads/WhatsAppDownloadSupport.swift
// (WhatsAppDownloadCategory, WhatsAppOrganizerLayout, WhatsAppDuplicateAction) and of the Phase enums of
// WhatsAppDownloadManager.swift and WhatsAppDownloadOrganizer.swift. The raw values are persisted in settings, so cases may be
// appended but never renamed; a raw value is the Swift case name ("trashNew", "keepBoth", "replaceExisting").
// Windows changes: none in the values. Swift's RawRepresentable becomes ToRaw()/TryParse...() on a static class.
namespace Notchly.Core.ManagedDownloads;

/// <summary>User-facing buckets for confirmed WhatsApp downloads. Declaration order is upstream's CaseIterable order.</summary>
public enum WhatsAppDownloadCategory
{
    /// <summary>Pictures.</summary>
    Image,
    /// <summary>Movies.</summary>
    Video,
    /// <summary>Sound, including voice notes.</summary>
    Audio,
    /// <summary>PDFs, office files and plain text.</summary>
    Document,
    /// <summary>Compressed archives and disk images.</summary>
    Archive,
    /// <summary>Everything else (programs, installers, unknown types).</summary>
    Other,
}

/// <summary>Where the organizer files a download inside its destination folder.</summary>
public enum WhatsAppOrganizerLayout
{
    /// <summary>Straight into the destination folder.</summary>
    Flat,
    /// <summary>One folder per category ("Images", "Videos", ...).</summary>
    Category,
    /// <summary>One folder per month of the download ("2026-11").</summary>
    Month,
}

/// <summary>What the organizer does with a file whose exact bytes were organized before.</summary>
public enum WhatsAppDuplicateAction
{
    /// <summary>The new copy goes to the Recycle Bin.</summary>
    TrashNew,
    /// <summary>Both are kept; the new one gets a " 2" style name.</summary>
    KeepBoth,
    /// <summary>The new copy takes the old one's place; the old one goes to the Recycle Bin.</summary>
    ReplaceExisting,
}

/// <summary>Persisted raw values of the WhatsApp enums.</summary>
public static class WhatsAppRawValues
{
    /// <summary>"image", "video", "audio", "document", "archive" or "other".</summary>
    public static string ToRaw(this WhatsAppDownloadCategory category) => category switch
    {
        WhatsAppDownloadCategory.Image => "image",
        WhatsAppDownloadCategory.Video => "video",
        WhatsAppDownloadCategory.Audio => "audio",
        WhatsAppDownloadCategory.Document => "document",
        WhatsAppDownloadCategory.Archive => "archive",
        _ => "other",
    };

    /// <summary>The category with this exact raw value (case sensitive, like Swift), or null.</summary>
    public static WhatsAppDownloadCategory? TryParseCategory(string? raw)
    {
        foreach (var category in WhatsAppDownloadSupport.AllCategories)
            if (string.Equals(category.ToRaw(), raw, StringComparison.Ordinal)) return category;
        return null;
    }

    /// <summary>"flat", "category" or "month".</summary>
    public static string ToRaw(this WhatsAppOrganizerLayout layout) => layout switch
    {
        WhatsAppOrganizerLayout.Category => "category",
        WhatsAppOrganizerLayout.Month => "month",
        _ => "flat",
    };

    /// <summary>The layout with this exact raw value, or null.</summary>
    public static WhatsAppOrganizerLayout? TryParseLayout(string? raw) => raw switch
    {
        "flat" => WhatsAppOrganizerLayout.Flat,
        "category" => WhatsAppOrganizerLayout.Category,
        "month" => WhatsAppOrganizerLayout.Month,
        _ => null,
    };

    /// <summary>"trashNew", "keepBoth" or "replaceExisting".</summary>
    public static string ToRaw(this WhatsAppDuplicateAction action) => action switch
    {
        WhatsAppDuplicateAction.KeepBoth => "keepBoth",
        WhatsAppDuplicateAction.ReplaceExisting => "replaceExisting",
        _ => "trashNew",
    };

    /// <summary>The action with this exact raw value, or null.</summary>
    public static WhatsAppDuplicateAction? TryParseDuplicateAction(string? raw) => raw switch
    {
        "trashNew" => WhatsAppDuplicateAction.TrashNew,
        "keepBoth" => WhatsAppDuplicateAction.KeepBoth,
        "replaceExisting" => WhatsAppDuplicateAction.ReplaceExisting,
        _ => null,
    };
}

/// <summary>What the cleaner page is doing (upstream WhatsAppDownloadManager.Phase).</summary>
public enum WhatsAppManagerPhaseKind
{
    /// <summary>Nothing running, nothing listed.</summary>
    Idle,
    /// <summary>Reading Downloads.</summary>
    Scanning,
    /// <summary>The candidates are listed.</summary>
    Results,
    /// <summary>Moving the selection to the Recycle Bin.</summary>
    Cleaning,
    /// <summary>A cleanup finished; see the counts.</summary>
    Done,
    /// <summary>Downloads could not be read.</summary>
    Failed,
}

/// <summary>The cleaner page's phase; <see cref="Done"/> carries the counts of the finished cleanup.</summary>
public readonly record struct WhatsAppManagerPhase(WhatsAppManagerPhaseKind Kind, int Moved = 0, long Bytes = 0, int Failed = 0)
{
    /// <summary>Nothing running.</summary>
    public static WhatsAppManagerPhase Idle => new(WhatsAppManagerPhaseKind.Idle);
    /// <summary>Scanning Downloads.</summary>
    public static WhatsAppManagerPhase Scanning => new(WhatsAppManagerPhaseKind.Scanning);
    /// <summary>Candidates are listed.</summary>
    public static WhatsAppManagerPhase Results => new(WhatsAppManagerPhaseKind.Results);
    /// <summary>Cleaning in progress.</summary>
    public static WhatsAppManagerPhase Cleaning => new(WhatsAppManagerPhaseKind.Cleaning);
    /// <summary>Scanning failed.</summary>
    public static WhatsAppManagerPhase FailedScan => new(WhatsAppManagerPhaseKind.Failed);
    /// <summary>A finished cleanup.</summary>
    public static WhatsAppManagerPhase Done(int moved, long bytes, int failed) => new(WhatsAppManagerPhaseKind.Done, moved, bytes, failed);

    /// <summary>Scanning or cleaning: a second pass must not start.</summary>
    public bool IsBusy => Kind is WhatsAppManagerPhaseKind.Scanning or WhatsAppManagerPhaseKind.Cleaning;
}

/// <summary>What the organizer is doing (upstream WhatsAppDownloadOrganizer.Phase).</summary>
public enum WhatsAppOrganizerPhaseKind
{
    /// <summary>Off or nothing scheduled.</summary>
    Idle,
    /// <summary>A pass is scheduled.</summary>
    Waiting,
    /// <summary>A pass is moving files.</summary>
    Organizing,
    /// <summary>An undo is running.</summary>
    Undoing,
    /// <summary>A pass finished; see the counts.</summary>
    Done,
    /// <summary>The last undo failed.</summary>
    Failed,
}

/// <summary>The organizer's phase; <see cref="Done"/> carries the counts of the finished pass.</summary>
public readonly record struct WhatsAppOrganizerPhase(WhatsAppOrganizerPhaseKind Kind, int Moved = 0, int Duplicates = 0, int Failed = 0)
{
    /// <summary>Off or nothing scheduled.</summary>
    public static WhatsAppOrganizerPhase Idle => new(WhatsAppOrganizerPhaseKind.Idle);
    /// <summary>A pass is scheduled.</summary>
    public static WhatsAppOrganizerPhase Waiting => new(WhatsAppOrganizerPhaseKind.Waiting);
    /// <summary>A pass is running.</summary>
    public static WhatsAppOrganizerPhase Organizing => new(WhatsAppOrganizerPhaseKind.Organizing);
    /// <summary>An undo is running.</summary>
    public static WhatsAppOrganizerPhase Undoing => new(WhatsAppOrganizerPhaseKind.Undoing);
    /// <summary>The last undo failed.</summary>
    public static WhatsAppOrganizerPhase FailedUndo => new(WhatsAppOrganizerPhaseKind.Failed);
    /// <summary>A finished pass.</summary>
    public static WhatsAppOrganizerPhase Done(int moved, int duplicates, int failed) =>
        new(WhatsAppOrganizerPhaseKind.Done, moved, duplicates, failed);

    /// <summary>Whether a pass finished (upstream isDone).</summary>
    public bool IsDone => Kind == WhatsAppOrganizerPhaseKind.Done;

    /// <summary>Organizing or undoing: nothing else may start.</summary>
    public bool IsBusy => Kind is WhatsAppOrganizerPhaseKind.Organizing or WhatsAppOrganizerPhaseKind.Undoing;
}
