// SPDX-License-Identifier: GPL-3.0-or-later
// Port of CleanerPolicy.developerJunkPaths and CleanerPolicy.precheckDeveloper from upstream Sources/Vorssaint/Services/Cleaner/
// CleanerPolicy.swift (and scanDeveloperJunk in JunkCleaner.swift: only ever offered when they exist and hold something).
// Windows changes: upstream listed Xcode DerivedData, documentation and simulator caches and the DeviceSupport symbol folders
// under ~/Library/Developer; here the same idea is the build and package caches of the Windows toolchains, as paths relative to the
// user profile. One entry may hold a "*" step standing for exactly one folder name (Visual Studio keeps a cache per installed
// version). The .nuget\packages folder is offered but never pre-checked: it is the machine-wide package store that offline builds
// restore from, rebuildable only with a network. Upstream pre-checked every developer find.
namespace Notchly.Core.Cleaner;

/// <summary>One developer cache location.</summary>
/// <param name="RelativePath">Relative to the user profile, backslash separated; a "*" step stands for one folder name.</param>
/// <param name="Label">What the row is called.</param>
/// <param name="Precheck">Whether a find here starts checked.</param>
public sealed record DeveloperJunkLocation(string RelativePath, string Label, bool Precheck);

/// <summary>The cleaner's verdict for one path against the developer table.</summary>
/// <param name="Offered">Whether the path is a developer junk location at all.</param>
/// <param name="Precheck">Whether it starts checked (false when not offered).</param>
/// <param name="Label">The matching location's label.</param>
public sealed record DeveloperJunkDecision(bool Offered, bool Precheck, string? Label)
{
    /// <summary>A path that is not in the table: never offered.</summary>
    public static readonly DeveloperJunkDecision NotOffered = new(false, false, null);
}

/// <summary>The developer junk table and the decision over it.</summary>
public static class CleanerDeveloperJunk
{
    /// <summary>Every location, in display order. Only ever offered when it exists and holds something.</summary>
    public static readonly IReadOnlyList<DeveloperJunkLocation> Locations =
    [
        new(@"AppData\Local\Microsoft\VisualStudio\*\ComponentModelCache", "Visual Studio component cache", CleanerPolicy.PrecheckDeveloper),
        new(@".gradle\caches", "Gradle caches", CleanerPolicy.PrecheckDeveloper),
        new(@"AppData\Local\NuGet\v3-cache", "NuGet v3 cache", CleanerPolicy.PrecheckDeveloper),
        new(@"AppData\Local\NuGet\http-cache", "NuGet HTTP cache", CleanerPolicy.PrecheckDeveloper),
        new(@"AppData\Local\pip\Cache", "pip cache", CleanerPolicy.PrecheckDeveloper),
        new(@"AppData\Local\npm-cache", "npm cache", CleanerPolicy.PrecheckDeveloper),
        new(@".nuget\packages", "NuGet global packages", false),
    ];

    /// <summary>The relative paths of <see cref="Locations"/> (upstream developerJunkPaths).</summary>
    public static IReadOnlyList<string> Paths { get; } = Locations.Select(l => l.RelativePath).ToArray();

    /// <summary>Whether the location needs a folder name filled in for its "*" step before it can be looked up.</summary>
    public static bool HasWildcard(DeveloperJunkLocation location) => location.RelativePath.Contains('*');

    /// <summary>The decision for a path relative to the user profile.</summary>
    public static DeveloperJunkDecision Evaluate(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return DeveloperJunkDecision.NotOffered;
        var candidate = CleanerPaths.Normalize(relativePath);
        if (CleanerPaths.IsAbsolute(candidate) || CleanerPaths.HasParentStep(candidate)) return DeveloperJunkDecision.NotOffered;
        var parts = candidate.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var location in Locations)
        {
            var pattern = location.RelativePath.Split('\\');
            if (pattern.Length != parts.Length) continue;
            var match = true;
            for (var i = 0; i < pattern.Length && match; i++)
                match = pattern[i] == "*" ? parts[i] != "*" : string.Equals(pattern[i], parts[i], StringComparison.OrdinalIgnoreCase);
            if (match) return new DeveloperJunkDecision(true, location.Precheck, location.Label);
        }
        return DeveloperJunkDecision.NotOffered;
    }

    /// <summary>The decision for a full path below <paramref name="userProfile"/>; a path outside the profile is never offered.</summary>
    public static DeveloperJunkDecision Evaluate(string fullPath, string userProfile)
    {
        var path = CleanerPaths.Segments(fullPath);
        var root = CleanerPaths.Segments(userProfile);
        if (root.Length == 0 || path.Length <= root.Length || !CleanerPaths.IsInside(fullPath, userProfile))
            return DeveloperJunkDecision.NotOffered;
        return Evaluate(string.Join('\\', path.Skip(root.Length)));
    }
}
