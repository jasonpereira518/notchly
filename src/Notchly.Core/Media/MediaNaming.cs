// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the naming half of upstream Sources/Vorssaint/Services/Media/MediaSupport.swift (outputURL, visibleOutputBaseName,
// uniqueOutputURL, imageOutputURL, outputURLByReplacingExtension, urlsInProviderOrder, sanitizedFileBaseName,
// fileURLsReferToSameItem, temporaryOutputURL) and of MediaImageRenamePattern.outputBaseName, for every media tool. Everything works
// on path strings and asks the caller whether a path is taken, so this assembly does no file IO.
// Windows changes: a file name loses the characters < > : " / \ | ? * and control characters (each becomes "-", upstream
// replaced / : \ NUL and controls), a trailing dot or space is trimmed, a reserved device name (CON, PRN, AUX, NUL, COM1-9,
// LPT1-9, with or without an extension) gets an underscore after the name, and the cap is 255 UTF-16 characters for name plus
// extension (upstream: 255 UTF-8 bytes on macOS). The two upstream overloads called outputURL(for:suffix:) and outputURL(in:baseName:)
// differ only by argument label in Swift, so here the folder form is OutputPathIn / UniqueOutputPathIn. The inode comparison of
// fileURLsReferToSameItem becomes a comparison of normalised paths (hard links and junctions need file IO the caller does). The
// staging name reuses the recorder's convention (.notchly-partial-<guid>.<ext>, next to the destination) instead of macOS's
// item replacement directory.
using System.Globalization;
using System.Text;
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.Core.Media;

public static class MediaNaming
{
    /// <summary>Longest file name Windows allows in one path component, in UTF-16 characters.</summary>
    public const int MaxFileNameLength = 255;

    /// <summary>What a name falls back to when nothing visible is left.</summary>
    public const string FallbackBaseName = "Output";

    private static readonly char[] TrimmedAtEnds = ['.', '-', ' '];

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    // MARK: File names

    /// <summary>
    /// A file base name that is safe on Windows: invalid characters become "-", leading and trailing whitespace, dots and dashes go,
    /// nothing visible left means "Output", a reserved device name gets an underscore, and the name is cut (never inside a character)
    /// so that name, the extension and the room kept for a " 2" style suffix fit in 255 characters.
    /// </summary>
    /// <param name="fileExtension">The extension that will follow, without the dot; counted against the cap.</param>
    /// <param name="uniquenessSuffixReservation">Characters kept free for a collision suffix such as " 12".</param>
    public static string SanitizedFileBaseName(string? value, string fileExtension = "", int uniquenessSuffixReservation = 0)
    {
        var builder = new StringBuilder(value?.Length ?? 0);
        foreach (var character in value ?? "") builder.Append(IsInvalidFileNameCharacter(character) ? '-' : character);
        var clean = builder.ToString().Trim().Trim(TrimmedAtEnds);
        var visible = clean.Length == 0 ? FallbackBaseName : clean;
        var extensionLength = string.IsNullOrEmpty(fileExtension) ? 0 : fileExtension.Length + 1;
        var limit = Math.Max(1, MaxFileNameLength - extensionLength - Math.Max(0, uniquenessSuffixReservation));

        // Fitting and avoiding a device name each change the length; a few rounds settle it.
        var room = limit;
        var result = visible;
        for (var round = 0; round < 4; round++)
        {
            var shortened = Fit(visible, room);
            var safe = AvoidReservedDeviceName(shortened);
            result = safe;
            if (safe.Length <= limit) break;
            room = Math.Max(1, room - (safe.Length - limit));
        }
        return result;
    }

    /// <summary>The characters Windows forbids in a file name, plus the line separators Swift's newline set covers.</summary>
    public static bool IsInvalidFileNameCharacter(char character) =>
        character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
        || (int)character is 0x85 or 0x2028 or 0x2029
        || char.IsControl(character);

    /// <summary>"CON" and "CON.txt" are devices on Windows: the underscore goes after the device name ("CON_", "CON_.txt").</summary>
    private static string AvoidReservedDeviceName(string name)
    {
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        return ReservedDeviceNames.Contains(stem) ? name.Insert(stem.Length, "_") : name;
    }

    /// <summary>The text cut to the limit on a text element boundary (a surrogate pair or a combining sequence is never split).</summary>
    private static string Fit(string text, int limit)
    {
        if (text.Length <= limit) return text;
        var builder = new StringBuilder();
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = (string)elements.Current;
            if (builder.Length + element.Length > limit) break;
            builder.Append(element);
        }
        var shortened = builder.ToString().Trim().Trim(TrimmedAtEnds);
        return shortened.Length == 0 ? FallbackBaseName : shortened;
    }

    /// <summary>
    /// The name an input contributes to its output: the file name without its extension, trimmed, with leading dots dropped so the
    /// output is not hidden; "Output" when nothing is left. A name that is only an extension (".mov") is a name, not an extension.
    /// </summary>
    public static string VisibleOutputBaseName(string inputPath)
    {
        var raw = StripExtension(FileNameOf(inputPath));
        var visible = raw.Trim().TrimStart('.');
        return visible.Length == 0 ? FallbackBaseName : visible;
    }

    /// <summary>Whether a file the tool writes should be made visible after the write: any name not starting with a dot.</summary>
    public static bool ShouldForceVisibleOutput(string outputPath)
    {
        var name = FileNameOf(outputPath).Trim();
        return name.Length > 0 && !name.StartsWith('.');
    }

    // MARK: Output paths

    /// <summary>
    /// "folder\Name-suffix.ext" next to the input: the input's visible name, the suffix, the extension (no dot), made safe.
    /// </summary>
    public static string OutputPath(string inputPath, string suffix, string extension)
    {
        var directory = DirectoryOf(inputPath);
        return OutputPathIn(directory, VisibleOutputBaseName(inputPath) + suffix, extension);
    }

    /// <summary>"folder\Base.ext" with the base made safe, leaving room for a collision suffix of up to four characters.</summary>
    public static string OutputPathIn(string directory, string baseName, string extension) =>
        Combine(directory, SanitizedFileBaseName(baseName, extension, 4) + DotExtension(extension));

    /// <summary>
    /// <see cref="OutputPath(string,string,string)"/> that does not collide: when the path is taken it becomes "Name 2.ext", "Name 3.ext" and so on.
    /// </summary>
    /// <param name="exists">Whether a full path is taken.</param>
    public static string UniqueOutputPath(string inputPath, string suffix, string extension, Func<string, bool> exists) =>
        Unique(OutputPath(inputPath, suffix, extension), null, exists);

    /// <summary>
    /// <see cref="OutputPathIn"/> that does not collide with an existing file or with a path already handed out in this run.
    /// </summary>
    /// <param name="exists">Whether a full path is taken on disk.</param>
    /// <param name="reservedPaths">Paths reserved earlier in the run (compared as normalised paths, ignoring case).</param>
    public static string UniqueOutputPathIn(
        string directory, string baseName, string extension, Func<string, bool> exists, IEnumerable<string>? reservedPaths = null) =>
        Unique(OutputPathIn(directory, baseName, extension), reservedPaths, exists);

    /// <summary>
    /// The path for one image of a run: the rename pattern's name (the source's name when it is blank), the format's extension, made
    /// unique against the disk and the paths already reserved.
    /// </summary>
    /// <param name="outputDirectory">The folder, already including the "Converted" subfolder when that is on.</param>
    /// <param name="index">1 based position in the batch.</param>
    /// <param name="outputSize">The size of the image about to be written, for {width} and {height}.</param>
    public static string ImageOutputPath(
        string inputPath, string outputDirectory, MediaImageOptions options, int index, SizeD outputSize,
        Func<string, bool> exists, IEnumerable<string>? reservedPaths = null, DateTimeOffset? date = null)
    {
        var baseName = options.RenamePattern.OutputBaseName(inputPath, index, outputSize, options.Format, date);
        return UniqueOutputPathIn(outputDirectory, baseName, options.Format.FileExtension(), exists, reservedPaths);
    }

    /// <summary>The folder a batch of images goes to: the chosen folder, or its "Converted" subfolder.</summary>
    public static string ImageOutputDirectory(string chosenDirectory, bool saveInSubfolder) =>
        saveInSubfolder ? Combine(chosenDirectory, MediaImageOptions.OutputSubfolderName) : chosenDirectory;

    /// <summary>
    /// The same path with another extension, for a manually chosen output when the format changes. Unchanged when the extension
    /// already matches (ignoring case); when the new name is taken it becomes "Name 2.ext" rather than overwriting.
    /// </summary>
    public static string OutputPathByReplacingExtension(string outputPath, string extension, Func<string, bool> exists)
    {
        var name = FileNameOf(outputPath);
        if (string.Equals(ExtensionOf(name), extension, StringComparison.OrdinalIgnoreCase)) return outputPath;
        var candidate = Combine(DirectoryOf(outputPath), StripExtension(name) + DotExtension(extension));
        return Unique(candidate, null, exists);
    }

    /// <summary>The paths of files dropped together, in the order the person dropped them (by offset), whatever order they arrived in.</summary>
    public static IReadOnlyList<string> PathsInProviderOrder(IEnumerable<(int Offset, string Path)> indexedPaths) =>
        indexedPaths.OrderBy(item => item.Offset).Select(item => item.Path).ToList();

    /// <summary>
    /// The hidden sibling an output is written to before it takes its place (".notchly-partial-GUID.ext" in the same folder, so
    /// putting it in place is a rename on one volume). The recorder's convention.
    /// </summary>
    public static string TemporaryOutputPath(string outputPath, Guid id) => RecorderNaming.StagingPath(outputPath, id);

    /// <summary>
    /// Whether two paths name the same file as far as the text goes: separators, repeated separators, "." and ".." segments and case
    /// do not matter (a Windows volume is case insensitive). Blank paths never match. A hard link or a junction to the input needs
    /// a file system look the caller does.
    /// </summary>
    public static bool PathsReferToSameItem(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right)
        && string.Equals(NormalizedPath(left), NormalizedPath(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>The path with backslashes only, no repeated or trailing separators and no "." or ".." segments (upstream's standardizedFileURL).</summary>
    public static string NormalizedPath(string path)
    {
        var text = path.Replace('/', '\\');
        var prefix = text.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\" : text.StartsWith('\\') ? @"\" : "";
        var segments = new List<string>();
        foreach (var segment in text.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment != "..") { segments.Add(segment); continue; }
            var canClimb = segments.Count > 0 && segments[^1] != ".." && !segments[^1].EndsWith(':');
            if (canClimb) segments.RemoveAt(segments.Count - 1);
            else if (prefix.Length == 0 && (segments.Count == 0 || segments[^1] == "..")) segments.Add(segment);
            // else: ".." at the root (or just after a drive) stays at the root.
        }
        return prefix + string.Join('\\', segments);
    }

    // MARK: Rename pattern

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// Expands a rename pattern: {name} (the input's visible base name), {date} yyyyMMdd, {time} HHmmss, {datetime} yyyyMMdd-HHmmss
    /// (the UTC value of <paramref name="date"/>, invariant culture), {width} and {height} (the rounded output size, at least 1),
    /// {format} and {ext} (the format's extension), {index} and {counter} (at least 1) and their zero padded forms {index:02} to
    /// {index:06} and {counter:02} to {counter:06}. A blank pattern means {name}. Tokens are replaced in upstream's order, so text
    /// that an earlier token brought in (a file called "{date}.png") is expanded by the later ones. The result is a safe file base
    /// name; when nothing usable is left it is the input's name.
    /// </summary>
    public static string ExpandRenamePattern(
        string pattern, string inputPath, int index, DateTimeOffset date, SizeD size, MediaImageFormat format)
    {
        var effective = string.IsNullOrWhiteSpace(pattern) ? "{name}" : pattern;
        var baseName = VisibleOutputBaseName(inputPath);
        var utc = date.UtcDateTime;
        var count = Math.Max(1, index);
        var width = RoundedAtLeastOne(size.Width);
        var height = RoundedAtLeastOne(size.Height);
        var output = effective
            .Replace("{name}", baseName, StringComparison.Ordinal)
            .Replace("{date}", utc.ToString("yyyyMMdd", Invariant), StringComparison.Ordinal)
            .Replace("{time}", utc.ToString("HHmmss", Invariant), StringComparison.Ordinal)
            .Replace("{datetime}", utc.ToString("yyyyMMdd-HHmmss", Invariant), StringComparison.Ordinal)
            .Replace("{width}", width.ToString(Invariant), StringComparison.Ordinal)
            .Replace("{height}", height.ToString(Invariant), StringComparison.Ordinal)
            .Replace("{format}", format.FileExtension(), StringComparison.Ordinal)
            .Replace("{ext}", format.FileExtension(), StringComparison.Ordinal)
            .Replace("{index}", count.ToString(Invariant), StringComparison.Ordinal)
            .Replace("{counter}", count.ToString(Invariant), StringComparison.Ordinal);
        for (var digits = 2; digits <= 6; digits++)
        {
            var padded = count.ToString("D" + digits, Invariant);
            output = output
                .Replace("{index:0" + digits + "}", padded, StringComparison.Ordinal)
                .Replace("{counter:0" + digits + "}", padded, StringComparison.Ordinal);
        }
        var clean = SanitizedFileBaseName(output);
        return clean.Length == 0 ? baseName : clean;
    }

    // MARK: Internals

    private static int RoundedAtLeastOne(double value) =>
        double.IsFinite(value) ? (int)Math.Max(1, Math.Min(int.MaxValue, RectMath.Rounded(value))) : 1;

    /// <summary>
    /// The candidate when free, otherwise "base 2", "base 3" ... with the base re-cut so the suffix always fits the length cap, and
    /// never a path that is taken or reserved.
    /// </summary>
    private static string Unique(string candidate, IEnumerable<string>? reservedPaths, Func<string, bool> exists)
    {
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (reservedPaths is not null) foreach (var path in reservedPaths) reserved.Add(NormalizedPath(path));
        bool Taken(string path) => reserved.Contains(NormalizedPath(path)) || exists(path);

        if (!Taken(candidate)) return candidate;
        var directory = DirectoryOf(candidate);
        var name = FileNameOf(candidate);
        var extension = ExtensionOf(name);
        var baseName = StripExtension(name);
        for (var index = 2; ; index++)
        {
            var suffix = " " + index.ToString(Invariant);
            var uniqueBase = SanitizedFileBaseName(baseName, extension, suffix.Length);
            var path = Combine(directory, uniqueBase + suffix + DotExtension(extension));
            if (!Taken(path)) return path;
        }
    }

    private static string DotExtension(string extension) => string.IsNullOrEmpty(extension) ? "" : "." + extension;

    private static string Combine(string directory, string name) => string.IsNullOrEmpty(directory) ? name : Path.Combine(directory, name);

    /// <summary>The last path component, for a path with either separator.</summary>
    private static string FileNameOf(string path)
    {
        var cut = path.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? path : path[(cut + 1)..];
    }

    /// <summary>Everything before the last component; empty for a bare name.</summary>
    private static string DirectoryOf(string path)
    {
        var cut = path.LastIndexOfAny(['\\', '/']);
        if (cut < 0) return "";
        // A root keeps its separator: "C:" alone would mean the current folder of drive C.
        return cut == 0 || path[cut - 1] == ':' ? path[..(cut + 1)] : path[..cut];
    }

    /// <summary>The extension of a file name, without the dot. A dot at the start or the end does not start one (".mov" and "a." have none).</summary>
    private static string ExtensionOf(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[(dot + 1)..] : "";
    }

    private static string StripExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[..dot] : name;
    }
}
