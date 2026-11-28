// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the safety helpers of upstream Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift: removalPathIsSafe,
// isConfirmedAbsent, isNestedBundle and the path comparisons of sharedDataIsExclusive / applicationIsInTrustedInstallRoot.
// Windows changes: paths are compared case-insensitively with "\" separators; "\\?\" and "\\?\UNC\" prefixes, forward slashes,
// repeated and trailing separators are normalised first; a "..", a drive root or a share root is never safe. Symbolic link checks
// become reparse point checks answered by a caller-supplied fact (this assembly does no file IO), and lstat's errno becomes
// the Win32 error the caller saw (ProbeStatus).
namespace Notchly.Core.Uninstall;

/// <summary>What looking up one path told the caller. Only a clear "not there" counts as absence.</summary>
public enum ProbeStatus
{
    /// <summary>The entry exists, a dangling link included (a link still occupies its name).</summary>
    Exists,
    /// <summary>The entry is missing under a readable parent (ERROR_FILE_NOT_FOUND).</summary>
    NotFound,
    /// <summary>The entry and a parent folder are missing (ERROR_PATH_NOT_FOUND).</summary>
    ParentNotFound,
    /// <summary>The lookup was refused (ERROR_ACCESS_DENIED): lost access is not absence.</summary>
    AccessDenied,
    /// <summary>A parent is a file, or the name is invalid: not a confirmed removal.</summary>
    NotADirectory,
    /// <summary>Any other failure, such as a reparse point loop.</summary>
    Error,
}

public static class RemovalPaths
{
    /// <summary>
    /// A path cleaned for comparison: "\\?\" and "\\?\UNC\" prefixes removed, "/" turned into "\", repeated and trailing separators and "." segments
    /// dropped. ".." segments are kept so <see cref="HasParentSegment"/> can refuse them. Case is kept. Null for an empty path.
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var text = path.Trim().Replace('/', '\\');
        var unc = false;
        if (text.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) { text = text[8..]; unc = true; }
        else if (text.StartsWith(@"\\?\", StringComparison.Ordinal) || text.StartsWith(@"\\.\", StringComparison.Ordinal)) text = text[4..];
        else if (text.StartsWith(@"\\", StringComparison.Ordinal)) unc = true;
        var segments = text.Split('\\', StringSplitOptions.RemoveEmptyEntries).Where(s => s != ".").ToList();
        if (segments.Count == 0) return null;
        var joined = string.Join('\\', segments);
        if (unc) return @"\\" + joined;
        // A bare drive ("C:") keeps its separator so it reads as a root.
        return segments.Count == 1 && segments[0].Length == 2 && segments[0][1] == ':' ? joined + @"\" : joined;
    }

    /// <summary>Whether any segment of the path is "..".</summary>
    public static bool HasParentSegment(string? path) =>
        path is not null && path.Replace('/', '\\').Split('\\').Any(s => s == "..");

    /// <summary>A drive root ("C:\"), a share root ("\\server\share") or a bare server: never removable and never a legitimate scan root.</summary>
    public static bool IsDriveOrShareRoot(string? path)
    {
        var normalized = Normalize(path);
        if (normalized is null) return true;
        if (normalized.Length == 3 && normalized[1] == ':' && normalized[2] == '\\') return true;
        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return normalized[2..].Split('\\').Length <= 2;
        }
        return false;
    }

    /// <summary>Whether the path lies strictly below the folder (the folder itself is not inside itself).</summary>
    public static bool IsInside(string? path, string? folder)
    {
        var p = Normalize(path);
        var f = Normalize(folder);
        if (p is null || f is null) return false;
        var prefix = f.EndsWith('\\') ? f : f + @"\";
        return p.Length > prefix.Length && p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether both paths name the same place (case-insensitively, after normalising).</summary>
    public static bool AreSame(string? a, string? b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        return x is not null && y is not null && string.Equals(x.TrimEnd('\\'), y.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The path's parent folder, or null at a root.</summary>
    public static string? Parent(string? path)
    {
        var normalized = Normalize(path)?.TrimEnd('\\');
        if (normalized is null) return null;
        var index = normalized.LastIndexOf('\\');
        if (index <= 0) return null;
        var parent = normalized[..index];
        return parent.Length == 2 && parent[1] == ':' ? parent + @"\" : parent;
    }

    /// <summary>The last component of the path.</summary>
    public static string LastComponent(string? path)
    {
        var normalized = Normalize(path)?.TrimEnd('\\') ?? "";
        var index = normalized.LastIndexOf('\\');
        return index < 0 ? normalized : normalized[(index + 1)..];
    }

    /// <summary>
    /// A removal path must lie below one of the allowed roots, be neither a root nor a drive root, contain no "..", and no component from the
    /// item through its root may be a reparse point. When <paramref name="exists"/> is given every one of those components must also still
    /// exist. Both facts come from the caller, which reads them at removal time.
    /// </summary>
    public static bool RemovalPathIsSafe(string? path, IEnumerable<string> roots, Func<string, bool>? isReparsePoint = null, Func<string, bool>? exists = null)
    {
        if (HasParentSegment(path)) return false;
        var item = Normalize(path);
        if (item is null || IsDriveOrShareRoot(item)) return false;
        foreach (var raw in roots)
        {
            if (HasParentSegment(raw)) continue;
            var root = Normalize(raw);
            if (root is null || IsDriveOrShareRoot(root) || !IsInside(item, root)) continue;
            return ComponentsAreSafe(item, root.TrimEnd('\\'), isReparsePoint, exists);
        }
        return false;
    }

    /// <summary>The single-root form of <see cref="RemovalPathIsSafe(string?, IEnumerable{string}, Func{string, bool}?, Func{string, bool}?)"/>.</summary>
    public static bool RemovalPathIsSafe(string? path, string root, Func<string, bool>? isReparsePoint = null, Func<string, bool>? exists = null) =>
        RemovalPathIsSafe(path, [root], isReparsePoint, exists);

    private static bool ComponentsAreSafe(string item, string root, Func<string, bool>? isReparsePoint, Func<string, bool>? exists)
    {
        var current = item;
        while (true)
        {
            if (exists is not null && !exists(current)) return false;
            if (isReparsePoint is not null && isReparsePoint(current)) return false;
            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) return true;
            var parent = Parent(current);
            if (parent is null || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) return false;
            current = parent;
        }
    }

    /// <summary>Whether a candidate (a running process' image, a nested program) lies inside the program's folder; not the folder itself.</summary>
    public static bool IsNested(string? candidate, string? programFolder) => candidate is not null && IsInside(candidate, programFolder);

    /// <summary>
    /// A missing entry or ancestor is absence; an unreadable or invalid path is not. Use the same lookup for both the entry and its error so an
    /// earlier directory listing cannot turn lost access into success.
    /// </summary>
    public static bool IsConfirmedAbsent(ProbeStatus status) => status is ProbeStatus.NotFound or ProbeStatus.ParentNotFound;

    /// <summary>Looks the path up through the caller's probe and reports whether it is confirmed absent.</summary>
    public static bool IsConfirmedAbsent(string path, Func<string, ProbeStatus> probe) => IsConfirmedAbsent(probe(path));

    /// <summary>Maps the Win32 error a lookup returned (0 = found) to a <see cref="ProbeStatus"/>.</summary>
    public static ProbeStatus ProbeFromWin32Error(int error) => error switch
    {
        0 => ProbeStatus.Exists,
        2 => ProbeStatus.NotFound,          // ERROR_FILE_NOT_FOUND
        3 => ProbeStatus.ParentNotFound,    // ERROR_PATH_NOT_FOUND
        5 => ProbeStatus.AccessDenied,      // ERROR_ACCESS_DENIED
        32 or 33 => ProbeStatus.Exists,     // sharing and lock violations: the item is there, only busy
        123 or 161 or 267 => ProbeStatus.NotADirectory, // invalid name, bad path, a parent that is a file
        _ => ProbeStatus.Error,             // for example 1921 (a reparse loop)
    };
}
