// SPDX-License-Identifier: GPL-3.0-or-later
// Port of JunkCleaner.Item and the item arithmetic of JunkCleaner (selectedSize, totalSize, selectedCount, items(in:), setInclude, the
// sorted(_:) helper) from upstream Sources/Vorssaint/Services/Cleaner/JunkCleaner.swift. Items are immutable records; changing the
// selection returns a new list, so the interface can diff them. Windows changes: the URL is a path string, the file identity is an
// opaque string the app reads (volume serial plus file index) and compares, and the Recycle Bin row has the synthetic path
// "Recycle Bin".
namespace Notchly.Core.Cleaner;

/// <summary>One find on the review list.</summary>
/// <param name="Id">Identity of the row.</param>
/// <param name="Path">The full path (the synthetic "Recycle Bin" for that category).</param>
/// <param name="Category">What kind of find it is.</param>
/// <param name="Size">Its size on disk in bytes.</param>
/// <param name="Detail">A short secondary line: the owning package family, the startup entry's name, the device and date.</param>
/// <param name="FileIdentity">The identity observed when the item was found; the removal guard compares it again. Null refuses removal.</param>
/// <param name="Recommended">Whether the find is safe enough to clean without a second look; recommended items start selected.</param>
/// <param name="Include">Whether the user (or the policy) selected it.</param>
public sealed record CleanerItem(
    Guid Id, string Path, CleanerCategory Category, long Size, string Detail, string? FileIdentity, bool Recommended, bool Include)
{
    /// <summary>The last name of the path.</summary>
    public string Name => CleanerPaths.LastSegment(Path);

    /// <summary>A new find: it starts selected exactly when it is recommended.</summary>
    public static CleanerItem Create(string path, CleanerCategory category, long size, string detail, bool recommended,
                                     string? fileIdentity = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), path, category, size, detail, fileIdentity, recommended, recommended);
}

/// <summary>Sizes, counts, selection changes and ordering over a list of items.</summary>
public static class CleanerSelection
{
    /// <summary>The size of everything selected.</summary>
    public static long SelectedSize(IEnumerable<CleanerItem> items) => items.Where(i => i.Include).Sum(i => i.Size);

    /// <summary>The size of everything found.</summary>
    public static long TotalSize(IEnumerable<CleanerItem> items) => items.Sum(i => i.Size);

    /// <summary>How many items are selected.</summary>
    public static int SelectedCount(IEnumerable<CleanerItem> items) => items.Count(i => i.Include);

    /// <summary>The items of one category, in list order.</summary>
    public static IReadOnlyList<CleanerItem> In(IEnumerable<CleanerItem> items, CleanerCategory category) =>
        items.Where(i => i.Category == category).ToList();

    /// <summary>The list with one item's selection changed; an unknown id changes nothing.</summary>
    public static IReadOnlyList<CleanerItem> WithInclude(IEnumerable<CleanerItem> items, Guid id, bool include) =>
        items.Select(i => i.Id == id ? i with { Include = include } : i).ToList();

    /// <summary>The list with every item of a category selected or cleared.</summary>
    public static IReadOnlyList<CleanerItem> WithInclude(IEnumerable<CleanerItem> items, CleanerCategory category, bool include) =>
        items.Select(i => i.Category == category ? i with { Include = include } : i).ToList();

    /// <summary>Biggest first; equal sizes keep the order they were found in.</summary>
    public static IReadOnlyList<CleanerItem> Sorted(IEnumerable<CleanerItem> items) =>
        items.OrderByDescending(i => i.Size).ToList();
}
