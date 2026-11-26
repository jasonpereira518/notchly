// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the pure rules of upstream Sources/Vorssaint/Services/Recorder/RecorderTakeStore.swift (and the take constants of
// RecorderSupport.swift): how a take folder and its files are named, when an orphan is swept, and which files may be imported.
// Everything is a pure function over file facts the caller reads; this assembly does no file IO. A take is a small folder
// holding the untouched master, so the editor can always start over from the original pixels instead of an already rendered
// result, and it lives exactly as long as the editor that owns it. Deliberate change: the master is take.mp4 (upstream take.mov)
// and the system and microphone sound are kept as their own WAV tracks.
namespace Notchly.Core.Recorder;

/// <summary>What the sweep knows about a take folder. FinishedAt is the master's last write time; CreatedAt is the folder's creation time.</summary>
public readonly record struct RecorderTakeFacts(Guid Id, DateTime? FinishedAt, DateTime? CreatedAt);

/// <summary>What the caller read about a source file before it is copied in as a master or a picture.</summary>
/// <param name="IsRegularFile">A plain file (not a folder or device).</param>
/// <param name="IsLink">A symbolic link or other reparse point, which is never followed.</param>
/// <param name="Size">Its length in bytes.</param>
public readonly record struct RecorderImportSource(bool IsRegularFile, bool IsLink, long Size);

public enum RecorderImportDecision { Allowed, NotARegularFile, IsLink, Empty, NotEnoughSpace }

/// <summary>What the caller read about a take before it is handed to sharing.</summary>
/// <param name="Folder">The take folder as given.</param>
/// <param name="FolderIsDirectory">It is a real directory.</param>
/// <param name="FolderIsLink">It is a link, so it could point outside the store.</param>
/// <param name="MasterIsRegularFile">The master video is a plain file.</param>
/// <param name="MasterIsLink">The master is a link.</param>
/// <param name="MasterSize">The master's length in bytes.</param>
public readonly record struct RecorderTakeOwnershipFacts(
    string Folder, bool FolderIsDirectory, bool FolderIsLink, bool MasterIsRegularFile, bool MasterIsLink, long MasterSize);

/// <summary>The files of one take folder, by name.</summary>
public readonly record struct RecorderTakeFiles(string Folder)
{
    public string Video => Path.Combine(Folder, RecorderTakeRules.VideoName);
    public string SystemAudio => Path.Combine(Folder, RecorderTakeRules.SystemAudioName);
    public string Microphone => Path.Combine(Folder, RecorderTakeRules.MicrophoneName);
    public string Pointer => Path.Combine(Folder, RecorderTakeRules.PointerName);
    public string Typing => Path.Combine(Folder, RecorderTakeRules.TypingName);
    public string Edit => Path.Combine(Folder, RecorderTakeRules.EditName);
}

public static class RecorderTakeRules
{
    public const string VideoName = "take.mp4";
    public const string SystemAudioName = "system.wav";
    public const string MicrophoneName = "mic.wav";
    public const string PointerName = "pointer.bin";
    public const string TypingName = "typing.bin";
    public const string EditName = "edit.json";
    public const string FolderPrefix = "Take-";

    /// <summary>A finished take nobody owns any more is swept after this long (24 hours).</summary>
    public static readonly TimeSpan OrphanMaxAge = TimeSpan.FromHours(24);

    /// <summary>A folder with no master yet is a recording still being written, or one that died before writing a frame; swept after an hour.</summary>
    public static readonly TimeSpan UnwrittenMaxAge = TimeSpan.FromHours(1);

    /// <summary>Free space that must remain after an import copies a file in (500 MB, the same floor a running recording stops at).</summary>
    public const long ImportFreeSpaceMargin = RecorderSupport.MinimumFreeBytesToContinue;

    /// <summary>"Take-" and the id, upper case like Swift writes a UUID.</summary>
    public static string FolderName(Guid id) => FolderPrefix + id.ToString("D").ToUpperInvariant();

    /// <summary>The id a take folder's name carries; null for any other folder name.</summary>
    public static Guid? TakeId(string folderName)
    {
        if (!folderName.StartsWith(FolderPrefix, StringComparison.Ordinal)) return null;
        return Guid.TryParseExact(folderName[FolderPrefix.Length..], "D", out var id) ? id : null;
    }

    /// <summary>
    /// The takes the sweep removes: what a crash or a quit left behind. A take the caller names as <paramref name="owned"/> (its
    /// editor is open, or it is recording) is never touched, whatever its age. A finished take is swept after 24 hours, one with no
    /// master yet after one hour, and one the caller could not read any time for is left alone.
    /// </summary>
    public static IReadOnlyList<Guid> OrphanTakeIds(IEnumerable<RecorderTakeFacts> takes, DateTime now, IReadOnlySet<Guid>? owned = null)
    {
        var result = new List<Guid>();
        foreach (var take in takes)
        {
            if (owned is not null && owned.Contains(take.Id)) continue;
            if (take.FinishedAt is { } finished)
            {
                if (now - finished > OrphanMaxAge) result.Add(take.Id);
            }
            else if (take.CreatedAt is { } created && now - created > UnwrittenMaxAge)
            {
                result.Add(take.Id);
            }
        }
        return result;
    }

    /// <summary>Whether a file of <paramref name="fileSize"/> bytes can be copied in with <paramref name="availableBytes"/> free and still leave the 500 MB margin.</summary>
    public static bool CanImport(long fileSize, long availableBytes)
    {
        if (fileSize <= 0 || availableBytes < fileSize) return false;
        return availableBytes - fileSize >= ImportFreeSpaceMargin;
    }

    /// <summary>Whether a movie or picture may be copied into a take: a plain, non-empty, non-link file that fits with the margin left.</summary>
    public static RecorderImportDecision DecideImport(RecorderImportSource source, long availableBytes)
    {
        if (!source.IsRegularFile) return RecorderImportDecision.NotARegularFile;
        if (source.IsLink) return RecorderImportDecision.IsLink;
        if (source.Size <= 0) return RecorderImportDecision.Empty;
        return CanImport(source.Size, availableBytes) ? RecorderImportDecision.Allowed : RecorderImportDecision.NotEnoughSpace;
    }

    /// <summary>
    /// Sharing never accepts a raw caller-supplied path: the staged master must still be the plain file inside the exact private
    /// folder this store assigned to its id, with no link escape. <paramref name="root"/> is the recordings folder.
    /// </summary>
    public static bool OwnsTake(string root, Guid id, RecorderTakeOwnershipFacts facts)
    {
        var expected = Path.Combine(root, FolderName(id));
        return SamePath(facts.Folder, expected)
            && facts.FolderIsDirectory && !facts.FolderIsLink
            && facts.MasterIsRegularFile && !facts.MasterIsLink && facts.MasterSize > 0;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path) =>
        path.Replace('/', '\\').TrimEnd('\\');

    /// <summary>A picture copied into a take (or a saved preset's folder) lives at "folder/&lt;guid&gt;/name"; this is the per-picture folder name.</summary>
    public static string ImageFolderName(Guid id) => id.ToString("D").ToUpperInvariant();

    /// <summary>Whether a path is exactly one picture copy inside the preset picture store: "store/&lt;guid&gt;/file" (the store itself is not it).</summary>
    public static bool IsPresetImagePath(string storeFolder, string imagePath)
    {
        var normalizedStore = Normalize(storeFolder);
        var normalized = imagePath.Replace('/', '\\');
        if (!normalized.StartsWith(normalizedStore + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = normalized[(normalizedStore.Length + 1)..].Split('\\');
        return parts.Length == 2 && parts[1].Length > 0 && parts[0].Length > 0
            && Guid.TryParseExact(parts[0], "D", out _)
            && !parts[0].Equals("..", StringComparison.Ordinal) && !parts[1].Equals("..", StringComparison.Ordinal);
    }
}
