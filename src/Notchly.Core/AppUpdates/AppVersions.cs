// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the version half of upstream Sources/Vorssaint/Services/AppUpdates/AppUpdatesSupport.swift: versionCore, isUncomparable,
// compare and isNewer (and their private parts/comparePart/runs/compareDigits/stripLeadingZeros helpers).
// Kept from upstream: the numeric parts compare as numbers of any length (leading zeros never decide), a missing part counts as
// zero ("1.2" equals "1.2.0"), letters compare without case ("1.0Beta" equals "1.0beta"), a number after letters is still a number
// ("beta10" follows "beta9"), a lettered suffix compares after the number in front of it ("1.9a" is older than "1.10"), the part
// after a comma is a revision and not the version, and a leading v or V in front of a number is dropped.
// Windows changes (the extension the port asks for): a version is read as a dotted release followed by an optional pre-release
// tail, so "1.0.0-beta.2", "1.0rc1" and "1.0 preview" all rank below "1.0.0" (upstream ranked a separate "-rc1" part above the bare
// release, and only a suffix glued to the number below it); build metadata after "+" is ignored for ordering (semantic versioning);
// date versions ("2026.11.3", "2024-01-15") are plain numeric parts; winget's "Unknown", its range forms ">= 1.2" and "< 2.0", and a
// value cut short with an ellipsis are uncomparable, and IsNewer is false whenever either side is uncomparable (upstream would have
// compared "Unknown" as text). Compare itself still orders any two strings, so it is only meaningful for comparable ones.
namespace Notchly.Core.AppUpdates;

/// <summary>Version comparison for installed programs and the versions winget offers.</summary>
public static class AppVersions
{
    /// <summary>
    /// The part of a package version that lines up with what a program reports: trimmed, a leading v or V directly before a number
    /// dropped, and everything from the first comma (a package revision, "3.5.262,260717d") removed.
    /// </summary>
    public static string Core(string? version)
    {
        var comparable = (version ?? "").Trim();
        if (comparable.Length > 1 && comparable[0] is 'v' or 'V' && char.IsDigit(comparable[1])) comparable = comparable[1..];
        var comma = comparable.IndexOf(',');
        return comma < 0 ? comparable : comparable[..comma];
    }

    /// <summary>
    /// A version that carries nothing to compare: empty, "latest", winget's "Unknown", a range ("&gt;= 1.2", "&lt; 2.0"), or a value
    /// winget cut short with an ellipsis. Such a version can never be reported honestly as an update, so it is left out instead of
    /// nagging forever.
    /// </summary>
    public static bool IsUncomparable(string? version)
    {
        var value = Core(version).Trim();
        if (value.Length == 0) return true;
        if (value.Equals("latest", StringComparison.OrdinalIgnoreCase) || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return true;
        if (value[0] is '<' or '>' or '≤' or '≥') return true;
        return value.Contains('…') || value.EndsWith("...", StringComparison.Ordinal);
    }

    /// <summary>Whether the version has a pre-release tail ("1.0.0-beta.2", "2.0rc1", "3.1 preview").</summary>
    public static bool IsPreRelease(string? version) => Parse(version).Tail.Count > 0;

    /// <summary>
    /// Orders two versions: negative when <paramref name="left"/> is older, zero when they are the same release, positive when newer.
    /// The release numbers compare first, as numbers, with missing parts as zero; with equal releases a version with no tail beats one
    /// with a tail, and two tails compare identifier by identifier (numbers as numbers and before words, words without case, a longer
    /// tail after its own prefix). Only meaningful for versions that are not <see cref="IsUncomparable"/>.
    /// </summary>
    public static int Compare(string? left, string? right)
    {
        var a = Parse(left);
        var b = Parse(right);
        for (var index = 0; index < Math.Max(a.Release.Count, b.Release.Count); index++)
        {
            var result = CompareDigits(index < a.Release.Count ? a.Release[index] : "0", index < b.Release.Count ? b.Release[index] : "0");
            if (result != 0) return result;
        }
        if (a.Tail.Count == 0 && b.Tail.Count == 0) return 0;
        if (a.Tail.Count == 0) return 1;
        if (b.Tail.Count == 0) return -1;
        for (var index = 0; index < Math.Min(a.Tail.Count, b.Tail.Count); index++)
        {
            var result = CompareIdentifier(a.Tail[index], b.Tail[index]);
            if (result != 0) return result;
        }
        return a.Tail.Count.CompareTo(b.Tail.Count);
    }

    /// <summary>
    /// Orders two versions only when both can be ordered; false (and zero) when either is <see cref="IsUncomparable"/>, as with
    /// "Unknown" or "&gt;= 1.2".
    /// </summary>
    public static bool TryCompare(string? left, string? right, out int result)
    {
        result = 0;
        if (IsUncomparable(left) || IsUncomparable(right)) return false;
        result = Compare(left, right);
        return true;
    }

    /// <summary>Whether <paramref name="candidate"/> is a newer release than <paramref name="installed"/>; false if either cannot be compared.</summary>
    public static bool IsNewer(string? candidate, string? installed) =>
        TryCompare(candidate, installed, out var result) && result > 0;

    /// <summary>Whether two versions are the same release (trailing zeros, case, a leading v and build metadata do not matter).</summary>
    public static bool AreSame(string? left, string? right) =>
        TryCompare(left, right, out var result) && result == 0;

    private sealed record ParsedVersion(List<string> Release, List<string> Tail);

    // The release is the run of numbers before the first word; the tail is everything from that word on (numbers in it stay numbers).
    private static ParsedVersion Parse(string? version)
    {
        var text = Core(version);
        var plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus];
        var release = new List<string>();
        var tail = new List<string>();
        foreach (var token in Tokens(text))
        {
            if (tail.Count == 0 && char.IsAsciiDigit(token[0])) release.Add(token);
            else tail.Add(token);
        }
        return new ParsedVersion(release, tail);
    }

    // "beta10" is "beta" and "10"; anything that is neither a letter nor a digit only separates tokens.
    private static IEnumerable<string> Tokens(string text)
    {
        var start = -1;
        var digits = false;
        for (var index = 0; index <= text.Length; index++)
        {
            var kind = index < text.Length ? KindOf(text[index]) : 0;
            var isDigits = kind == 1;
            if (start >= 0 && (kind == 0 || isDigits != digits))
            {
                yield return text[start..index];
                start = -1;
            }
            if (kind != 0 && start < 0)
            {
                start = index;
                digits = isDigits;
            }
        }
    }

    private static int KindOf(char character) =>
        char.IsAsciiDigit(character) ? 1 : char.IsLetter(character) ? 2 : 0;

    private static int CompareIdentifier(string left, string right)
    {
        var leftNumber = char.IsAsciiDigit(left[0]);
        var rightNumber = char.IsAsciiDigit(right[0]);
        if (leftNumber && rightNumber) return CompareDigits(left, right);
        if (leftNumber != rightNumber) return leftNumber ? -1 : 1;
        return Math.Sign(StringComparer.OrdinalIgnoreCase.Compare(left, right));
    }

    // Compared as text after dropping leading zeros, so numbers longer than an integer still order correctly.
    private static int CompareDigits(string left, string right)
    {
        var a = left.TrimStart('0');
        var b = right.TrimStart('0');
        if (a.Length != b.Length) return a.Length < b.Length ? -1 : 1;
        return Math.Sign(string.CompareOrdinal(a, b));
    }
}
