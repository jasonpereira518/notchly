// SPDX-License-Identifier: GPL-3.0-or-later
// Windows twin of the URL helpers the upstream cleaner leans on (standardizedFileURL, deletingLastPathComponent, isDirectChild in
// CleanerSupport.swift, pathComponents.count in JunkCleaner.mayRemove). Works on strings only, so this assembly does no file IO:
// separators are unified to a backslash, repeated separators collapse (a leading \\ for a network path stays), trailing
// separators go (a drive root keeps its backslash) and every comparison ignores case, as NTFS does.
using System.Text;

namespace Notchly.Core.Cleaner;

/// <summary>String-only path helpers for the cleaner's scope and removal checks.</summary>
public static class CleanerPaths
{
    /// <summary>Unifies separators, collapses repeats and trims trailing separators; "C:\" keeps its backslash.</summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var text = path.Trim().Replace('/', '\\');
        var builder = new StringBuilder(text.Length);
        var unc = text.StartsWith("\\\\", StringComparison.Ordinal);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && builder.Length > 0 && builder[^1] == '\\' && !(unc && builder.Length == 1)) continue;
            builder.Append(text[i]);
        }
        var result = builder.ToString();
        while (result.Length > 1 && result[^1] == '\\' && !(result.Length == 3 && result[1] == ':') && result != "\\\\")
            result = result[..^1];
        if (result.Length == 2 && result[1] == ':') result += "\\";
        return result;
    }

    /// <summary>The names of a path in order, the drive ("C:") first when there is one.</summary>
    public static string[] Segments(string? path) =>
        Normalize(path).Split('\\', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The last name of a path ("C:\a\b.txt" gives "b.txt"); empty for a bare drive root.</summary>
    public static string LastSegment(string? path)
    {
        var segments = Segments(path);
        if (segments.Length == 0) return "";
        var last = segments[^1];
        return last.Length == 2 && last[1] == ':' ? "" : last;
    }

    /// <summary>The same place, ignoring case and separator style.</summary>
    public static bool PathEquals(string? a, string? b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="path"/> sits directly inside <paramref name="root"/> (upstream isDirectChild).</summary>
    public static bool IsDirectChild(string? path, string? root)
    {
        var child = Segments(path);
        var parent = Segments(root);
        if (parent.Length == 0 || child.Length != parent.Length + 1) return false;
        for (var i = 0; i < parent.Length; i++)
            if (!string.Equals(child[i], parent[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or anywhere below it.</summary>
    public static bool IsInside(string? path, string? root)
    {
        var child = Segments(path);
        var parent = Segments(root);
        if (parent.Length == 0 || child.Length < parent.Length) return false;
        for (var i = 0; i < parent.Length; i++)
            if (!string.Equals(child[i], parent[i], StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>Joins a root and a relative path with backslashes.</summary>
    public static string Combine(string root, string relative)
    {
        var left = Normalize(root);
        var right = relative.Replace('/', '\\').Trim('\\');
        if (left.Length == 0) return Normalize(right);
        return Normalize(left.EndsWith('\\') ? left + right : left + "\\" + right);
    }

    /// <summary>How many names sit below the drive: "C:\Users\me\x" is 3 (upstream: pathComponents.count - 1).</summary>
    public static int Depth(string? path)
    {
        var segments = Segments(path);
        var skip = segments.Length > 0 && segments[0].Length == 2 && segments[0][1] == ':' ? 1 : 0;
        return segments.Length - skip;
    }

    /// <summary>Whether the path carries a ".." step, which no scoped cleaner path ever does.</summary>
    public static bool HasParentStep(string? path) => Segments(path).Any(s => s == "..");

    /// <summary>Whether the path starts with a drive letter or a network share.</summary>
    public static bool IsAbsolute(string? path)
    {
        var text = Normalize(path);
        if (text.StartsWith("\\\\", StringComparison.Ordinal)) return text.Length > 2;
        return text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] == '\\';
    }
}
