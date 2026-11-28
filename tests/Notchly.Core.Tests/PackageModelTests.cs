// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the package checks in upstream Tests/RepositoryFeatureTests.swift ("Homebrew command building and parsing": token
// validation, search reconciliation after an install and an uninstall, updates-first ordering) with winget packages. The
// popularity, dependency graph, tap and shell configuration checks of that section have no Windows counterpart.
using Notchly.Core.Packages;
using Xunit;

namespace Notchly.Core.Tests;

public class PackageModelTests
{
    private static PackageEntry Entry(string id, string? installed = null, string? available = null, bool update = false,
        PackageSource source = PackageSource.Winget) =>
        new(id, id, InstalledVersion: installed, AvailableVersion: available, Source: source, IsUpdateAvailable: update);

    // MARK: Sources

    [Theory]
    [InlineData(PackageSource.Winget, "winget")]
    [InlineData(PackageSource.MsStore, "msstore")]
    public void SourcesUseWingetsOwnNames(PackageSource source, string raw)
    {
        Assert.Equal(raw, source.Raw());
        Assert.Equal(source, PackageSources.Parse(raw));
    }

    [Theory]
    [InlineData("WinGet", PackageSource.Winget)]
    [InlineData(" msstore ", PackageSource.MsStore)]
    [InlineData("MSSTORE", PackageSource.MsStore)]
    public void ParsingIgnoresCaseAndSpaces(string raw, PackageSource expected) =>
        Assert.Equal(expected, PackageSources.Parse(raw));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("choco")]
    [InlineData("ARP")]
    public void ASourceWingetDoesNotKnowIsNull(string? raw) => Assert.Null(PackageSources.Parse(raw));

    [Fact]
    public void WingetComesBeforeTheStoreInTheEnumOrder() =>
        Assert.Equal([PackageSource.Winget, PackageSource.MsStore], Enum.GetValues<PackageSource>());

    // MARK: Entry facts

    [Fact]
    public void TheKeyIsSourceAndLowerCaseId()
    {
        Assert.Equal("winget:git.git", Entry("Git.Git").Key);
        Assert.Equal("msstore:9nblggh4nns1", Entry("9NBLGGH4NNS1", source: PackageSource.MsStore).Key);
        Assert.Equal(Entry("Git.Git").Key, Entry("GIT.GIT").Key);
        Assert.NotEqual(Entry("A.B").Key, Entry("A.B", source: PackageSource.MsStore).Key);
    }

    [Fact]
    public void InstalledAndVersionText()
    {
        var notInstalled = Entry("A.B", available: "2.0");
        var installed = Entry("A.B", installed: "1.0", available: "2.0");
        Assert.False(notInstalled.IsInstalled);
        Assert.Equal("2.0", notInstalled.VersionText);
        Assert.True(installed.IsInstalled);
        Assert.Equal("1.0", installed.VersionText);
        Assert.Null(Entry("A.B").VersionText);
        Assert.False(Entry("A.B", installed: "").IsInstalled);
    }

    [Fact]
    public void TheVersionSummaryShowsTheJumpOnlyForAnUpdate()
    {
        Assert.Equal("1.0 -> 2.0", Entry("A.B", "1.0", "2.0", update: true).VersionSummary);
        Assert.Equal("1.0", Entry("A.B", "1.0", "2.0", update: false).VersionSummary);
        Assert.Equal("2.0", Entry("A.B", null, "2.0", update: true).VersionSummary);
        Assert.Equal("", Entry("A.B").VersionSummary);
    }

    [Fact]
    public void EntriesWithTheSameFieldsAreEqual() =>
        Assert.Equal(Entry("A.B", "1", "2", true), Entry("A.B", "1", "2", true));

    // MARK: Search reconciliation

    [Fact]
    public void SearchShowsAnInstalledPackageAsInstalled()
    {
        var results = new[] { Entry("Sample.Filter", available: "2.0"), Entry("Sample.Tool", available: "1.0") };
        var installed = new[] { Entry("Sample.Filter", installed: "2.0", available: "2.0") };
        var reconciled = SearchResults.Reconciled(results, installed);
        Assert.True(reconciled[0].IsInstalled);
        Assert.Equal("2.0", reconciled[0].InstalledVersion);
        Assert.False(reconciled[1].IsInstalled);
        Assert.Equal(["winget:sample.filter", "winget:sample.tool"], reconciled.Select(entry => entry.Key).ToList());
    }

    [Fact]
    public void SearchReturnsToInstallableAfterAnUninstall()
    {
        var installedResult = Entry("Sample.Filter", installed: "2.0", available: "2.0", update: true);
        var afterUninstall = SearchResults.Reconciled([installedResult], []);
        Assert.False(afterUninstall[0].IsInstalled);
        Assert.False(afterUninstall[0].IsUpdateAvailable);
        Assert.Equal("2.0", afterUninstall[0].AvailableVersion);
        Assert.Equal([installedResult.Key], afterUninstall.Select(entry => entry.Key).ToList());
    }

    [Fact]
    public void AnInstalledEntryKeepsItsPendingUpdateAndLearnsFromTheSearch()
    {
        var result = new PackageEntry("A.B", "A B", Publisher: "Pub", AvailableVersion: "3.0", Description: "Search blurb", Homepage: "https://a.example");
        var installed = new PackageEntry("A.B", "A B", InstalledVersion: "1.0", AvailableVersion: "3.0", IsUpdateAvailable: true);
        var merged = SearchResults.Reconciled([result], [installed]).Single();
        Assert.Equal("1.0", merged.InstalledVersion);
        Assert.True(merged.IsUpdateAvailable);
        Assert.Equal("Search blurb", merged.Description);
        Assert.Equal("Pub", merged.Publisher);
        Assert.Equal("https://a.example", merged.Homepage);
    }

    [Fact]
    public void AnInstalledEntrysOwnFieldsWinOverTheSearch()
    {
        var result = new PackageEntry("A.B", "A B", Publisher: "Search Pub", Description: "Search blurb");
        var installed = new PackageEntry("A.B", "A B", Publisher: "Real Pub", Description: "Real blurb", InstalledVersion: "1.0");
        var merged = SearchResults.Reconciled([result], [installed]).Single();
        Assert.Equal("Real Pub", merged.Publisher);
        Assert.Equal("Real blurb", merged.Description);
    }

    [Fact]
    public void SearchMatchesIdsWithoutCaseButKeepsSourcesApart()
    {
        var results = new[] { Entry("git.git", available: "2"), Entry("Git.Git", available: "2", source: PackageSource.MsStore) };
        var installed = new[] { Entry("GIT.GIT", installed: "1") };
        var reconciled = SearchResults.Reconciled(results, installed);
        Assert.True(reconciled[0].IsInstalled);
        Assert.False(reconciled[1].IsInstalled);
    }

    [Fact]
    public void SearchWithDuplicateInstalledEntriesDoesNotThrow()
    {
        var installed = new[] { Entry("A.B", installed: "1"), Entry("A.B", installed: "2") };
        Assert.Equal("1", SearchResults.Reconciled([Entry("A.B")], installed).Single().InstalledVersion);
    }

    [Fact]
    public void SearchOfNothingIsNothing()
    {
        Assert.Empty(SearchResults.Reconciled([], [Entry("A.B", installed: "1")]));
        Assert.Empty(SearchResults.Reconciled([], []));
    }

    // MARK: Ordering

    [Fact]
    public void PendingUpdatesComeFirstWithoutReorderingEitherGroup()
    {
        var packages = new[]
        {
            Entry("Alpha.Tool", "1.0"),
            Entry("Beta.Tool", "1.0", "2.0", update: true),
            Entry("Gamma.Tool", "1.0", "2.0", update: true),
            Entry("Delta.Tool", "1.0"),
        };
        Assert.Equal(["Beta.Tool", "Gamma.Tool", "Alpha.Tool", "Delta.Tool"], PackageOrdering.UpdatesFirst(packages).Select(entry => entry.Id).ToList());
    }

    [Fact]
    public void OrderingNothingIsNothing() => Assert.Empty(PackageOrdering.UpdatesFirst([]));

    // MARK: Package ids

    [Theory]
    [InlineData("Git.Git")]
    [InlineData("Microsoft.VisualStudioCode")]
    [InlineData("7zip.7zip")]
    [InlineData("Notepad++.Notepad++")]
    [InlineData("Microsoft.VCRedist.2015+.x64")]
    [InlineData("9NBLGGH4NNS1")]
    [InlineData("Python.Python.3.12")]
    [InlineData("Valve.Steam_Beta")]
    [InlineData("a")]
    [InlineData("A-B.C-D")]
    public void WingetIdsAreAccepted(string id) => Assert.True(PackageIds.IsValid(id));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("-bad")]
    [InlineData("--all")]
    [InlineData("../bad")]
    [InlineData("a..b")]
    [InlineData("bad token")]
    [InlineData("a/b")]
    [InlineData("a;b")]
    [InlineData("a&b")]
    [InlineData("a|b")]
    [InlineData("a\"b")]
    [InlineData(".hidden")]
    [InlineData("_x")]
    [InlineData("git\n")]
    [InlineData("git\r")]
    [InlineData(@"ARP\Machine\X64\{GUID}")]
    [InlineData(@"MSIX\App_1.0_x64__abc")]
    public void OptionsPathsAndUnmanagedIdsAreRejected(string? id) => Assert.False(PackageIds.IsValid(id));

    [Fact]
    public void IdLengthIsCapped()
    {
        Assert.True(PackageIds.IsValid(new string('a', PackageIds.MaxLength)));
        Assert.False(PackageIds.IsValid(new string('a', PackageIds.MaxLength + 1)));
    }
}
