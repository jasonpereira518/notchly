// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the name helpers of upstream Sources/Vorssaint/Services/Uninstall/UninstallerSupport.swift: strippedAppName, displayNames,
// normalizedToken, nameWithoutTrailingVersion and the ignoredLastComponents list. Windows changes: a name loses a trailing ".exe",
// ".msi" or ".lnk" (upstream ".app"), architecture markers such as " (x64)" or " x86", and a trailing "Setup" or "Installer"
// word; a trailing "v1.2" style version is a version too. Role words that would claim data of other programs on Windows (windows,
// microsoft, program, data ...) join upstream's list of ignored tokens.
using System.Text.RegularExpressions;

namespace Notchly.Core.Uninstall;

/// <summary>How a program's names become comparison tokens. A name never becomes a path; it is only compared with names that exist.</summary>
public static class UninstallNames
{
    /// <summary>Tokens that name a role, not the program. Matching those as folder names would claim data that belongs to everyone.</summary>
    public static readonly IReadOnlySet<string> IgnoredTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        // Upstream (ignoredLastComponents).
        "app", "mac", "macos", "osx", "helper", "agent", "daemon", "service",
        "desktop", "client", "launcher", "plugin", "extension", "web", "free",
        "pro", "lite", "plus", "ui", "xpc", "login", "updater", "installer",
        "renderer", "gpu", "worker", "crashpad", "broker", "utility", "alert",
        "network", "audio", "server", "shared", "core", "common", "framework",
        "bundle", "process", "handler", "tool", "runtime", "electron", "java",
        "python", "node", "mono", "wine",
        // Windows additions: folders every machine has, and words that name no single program.
        "windows", "microsoft", "system", "program", "programs", "software", "application", "setup", "update",
        "data", "files", "tools", "temp", "cache", "logs", "settings", "config", "packages", "default", "users",
        "x64", "x86", "win", "win32", "win64",
    };

    private static readonly Regex ExtensionPattern = new(@"\.(exe|msi|lnk)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ArchitecturePattern = new(
        @"(\s*[\(\[](x64|x86|x86_64|amd64|arm64|64-bit|32-bit|64 bit|32 bit)[\)\]]|\s+(x64|x86|amd64|arm64|64-bit|32-bit))\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SetupWordPattern = new(@"\s+(setup|installer|uninstaller|uninstall)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TrailingVersionPattern = new(
        @"\s+(?:v?\d+(\.\d+)*|nightly|beta|alpha|dev|canary|preview|insider|stable|release|rc|lts|developer edition|technology preview)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The name without whitespace, a trailing .exe/.msi/.lnk, an architecture marker or a trailing Setup/Installer word.</summary>
    public static string StrippedAppName(string raw)
    {
        var name = raw.Trim();
        for (var round = 0; round < 8; round++)
        {
            var before = name;
            name = ExtensionPattern.Replace(name, "").Trim();
            name = ArchitecturePattern.Replace(name, "").Trim();
            name = SetupWordPattern.Replace(name, "").Trim();
            if (name == before) break;
        }
        return name;
    }

    /// <summary>
    /// The names a program is known by, cleaned: no empty ones, and none that could act as a path (a "$", a separator or "..").
    /// </summary>
    public static List<string> DisplayNames(string? displayName, string? installFolderName, string? registryKeyName, string? packageDisplayName)
    {
        var result = new List<string>();
        foreach (var candidate in new[] { displayName, installFolderName, registryKeyName, packageDisplayName })
        {
            if (candidate is null) continue;
            var name = StrippedAppName(candidate);
            if (name.Length == 0 || name.Contains('$') || name.Contains('/') || name.Contains('\\') || name.Contains("..")) continue;
            result.Add(name);
        }
        return result;
    }

    /// <summary>Lowercased letters and digits only, so "Example App 2" and "exampleapp2" compare as the same token. Punctuation never becomes a path.</summary>
    public static string NormalizedToken(string raw)
    {
        var stripped = StrippedAppName(raw).ToLowerInvariant();
        var builder = new System.Text.StringBuilder(stripped.Length);
        foreach (var character in stripped)
        {
            if (char.IsLetterOrDigit(character)) builder.Append(character);
        }
        return builder.ToString();
    }

    /// <summary>The name without a trailing version or channel word: "Example App 2" and "Example App Nightly" both read "Example App".</summary>
    public static string NameWithoutTrailingVersion(string raw)
    {
        var stripped = StrippedAppName(raw);
        return TrailingVersionPattern.Replace(stripped, "").Trim();
    }

    /// <summary>Whether a token is long enough and names the program rather than a role.</summary>
    public static bool IsUsableToken(string token, int minimumLength = 3) => token.Length >= minimumLength && !IgnoredTokens.Contains(token);

    /// <summary>Whether the text is a GUID, braces optional ("{01234567-89AB-CDEF-0123-456789ABCDEF}").</summary>
    public static bool LooksLikeGuid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}')) trimmed = trimmed[1..^1];
        return Guid.TryParseExact(trimmed, "D", out _);
    }

    /// <summary>An id with braces removed and case folded, so a product code compares equal with or without its braces.</summary>
    public static string IdKey(string id)
    {
        var trimmed = id.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '{' && trimmed[^1] == '}') trimmed = trimmed[1..^1];
        return trimmed.ToLowerInvariant();
    }

    /// <summary>
    /// Whether a name is shaped like a dotted identifier (a package family name such as Vendor.App_abc123, a GUID): at least two dot
    /// separated parts of plain identifier characters. Such names are never claimed by a display-name fragment.
    /// </summary>
    public static bool LooksLikeIdentifier(string name)
    {
        if (LooksLikeGuid(name)) return true;
        var parts = name.Split('.');
        if (parts.Length < 2) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0) return false;
            foreach (var character in part)
            {
                var ok = (character is >= 'a' and <= 'z') || (character is >= 'A' and <= 'Z') || (character is >= '0' and <= '9') || character is '-' or '_';
                if (!ok) return false;
            }
        }
        return true;
    }
}
