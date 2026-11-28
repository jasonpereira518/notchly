// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the "App updates" row checks of upstream Tests/UpdateFeatureTests.swift (packageUpdates, appStoreUpdates, merged, tokens,
// hasStoreSelection, singleStorePage, reconciledSelection, uncheckedAppNames) over winget's upgrade list instead of brew casks and
// app bundles. The store lookup, publisher feed and online catalog checks have nothing to port to on Windows.
using Notchly.Core.AppUpdates;
using Notchly.Core.Packages;
using Xunit;

namespace Notchly.Core.Tests;

public class AppUpdateListTests
{
    private static PackageEntry Upgrade(string id, string name, string? installed, string? available,
        PackageSource source = PackageSource.Winget, bool pending = true) =>
        new(id, name, InstalledVersion: installed, AvailableVersion: available, Source: source, IsUpdateAvailable: pending);

    private static InstalledApp App(string name, string id, string version, bool store = false, string? path = null) =>
        new(name, id, path ?? $@"C:\Program Files\{name}", version, store);

    private static readonly IReadOnlySet<string> NoSelection = new HashSet<string>();

    // MARK: Package rows

    [Fact]
    public void AnAppThatAlreadyUpdatedItselfIsNotOfferedAgain()
    {
        // The list says 1.129 while the program on disk already reports 1.130.
        var scan = UpdateList.FromPackages(
            [Upgrade("Vendor.Editor", "Editor", "1.129.0", "1.130.0")],
            [App("Editor", "Vendor.Editor", "1.130.0")]);
        Assert.Empty(scan.Items);
        Assert.Empty(scan.UncomparableNames);
    }

    [Fact]
    public void TheVersionTheProgramReportsBeatsTheListedOne()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("Vendor.Chat", "Chat", "0.0.374", "0.0.402")],
            [App("Chat", "Vendor.Chat", "0.0.401")]);
        var row = Assert.Single(scan.Items);
        Assert.Equal("0.0.401", row.InstalledVersion);
        Assert.Equal("0.0.402", row.LatestVersion);
    }

    [Fact]
    public void WithoutAMatchedProgramTheListedVersionIsUsed()
    {
        var scan = UpdateList.FromPackages([Upgrade("Vendor.Tool", "Tool", "1.0", "2.0")], []);
        var row = Assert.Single(scan.Items);
        Assert.Equal("1.0", row.InstalledVersion);
        Assert.Equal("Tool", row.Name);
        Assert.Null(row.InstallPath);
    }

    [Fact]
    public void ARowTakesTheProgramsNameAndPath()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("Vendor.Tool", "Tool (winget name)", "1.0", "2.0")],
            [App("My Tool", "Vendor.Tool", "1.0", path: @"D:\Apps\Tool")]);
        var row = Assert.Single(scan.Items);
        Assert.Equal("My Tool", row.Name);
        Assert.Equal(@"D:\Apps\Tool", row.InstallPath);
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("Unknown")]
    [InlineData("")]
    [InlineData(">= 1.0")]
    [InlineData("1.2.3\u2026")]
    public void ARollingOrMissingAvailableVersionStaysOut(string available) =>
        Assert.Empty(UpdateList.FromPackages([Upgrade("Vendor.Rolling", "Rolling", "1.0", available)], []).Items);

    [Fact]
    public void ARowWithoutAnAvailableVersionStaysOut() =>
        Assert.Empty(UpdateList.FromPackages([Upgrade("Vendor.Tool", "Tool", "1.0", null)], []).Items);

    [Fact]
    public void AnEntryWithoutAPendingUpdateIsNotARow() =>
        Assert.Empty(UpdateList.FromPackages([Upgrade("Vendor.Tool", "Tool", "1.0", "2.0", pending: false)], []).Items);

    [Theory]
    [InlineData("2.0", "2.0")]
    [InlineData("1.9", "2.0")]
    [InlineData("2.0.0", "2.0")]
    [InlineData("v2.0", "2.0")]
    [InlineData("2.0-beta", "2.0")]
    public void OnlyAGenuinelyNewerVersionIsARow(string available, string installed) =>
        Assert.Empty(UpdateList.FromPackages([Upgrade("Vendor.Tool", "Tool", installed, available)], []).Items);

    [Fact]
    public void ARevisionAfterACommaIsNotPartOfTheOfferedVersion()
    {
        var row = Assert.Single(UpdateList.FromPackages([Upgrade("Vendor.Tool", "Tool", "3.5.230", "3.5.262,260717d")], []).Items);
        Assert.Equal("3.5.262", row.LatestVersion);
    }

    [Fact]
    public void TheAppsOwnIdIsIgnoredWithoutCase()
    {
        var entries = new[] { Upgrade("Notchly.Notchly", "Notchly", "3.1.12", "3.2.0") };
        Assert.Empty(UpdateList.FromPackages(entries, [], ["notchly.notchly"]).Items);
        Assert.Single(UpdateList.FromPackages(entries, [], []).Items);
        Assert.Single(UpdateList.FromPackages(entries, []).Items);
    }

    [Theory]
    [InlineData(@"ARP\Machine\X64\{1234}")]
    [InlineData(@"MSIX\Some.App_1.0.0.0_x64__abc")]
    [InlineData("bad id")]
    [InlineData("--all")]
    [InlineData("")]
    public void AnIdThatIsUnsafeForTheCommandLineNeverBecomesARow(string id) =>
        Assert.Empty(UpdateList.FromPackages([Upgrade(id, "Thing", "1.0", "2.0")], []).Items);

    [Fact]
    public void PackageRowsCanBeInstalledOnTheSpot()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("A.One", "One", "1", "2"), Upgrade("B.Two", "Two", "1", "3")], []);
        Assert.Equal(2, scan.Items.Count);
        Assert.All(scan.Items, row =>
        {
            Assert.True(row.CanInstallInPlace);
            Assert.Equal(UpdateSource.PackageManager, row.Source);
            Assert.Equal($"packageManager:{row.PackageId}", row.Id);
        });
    }

    [Fact]
    public void AStoreInstallIsNotClaimedByThePackageManager()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("Vendor.Editor", "Editor", "1.0", "2.0")],
            [App("Editor", "Vendor.Editor", "1.0", store: true)]);
        Assert.Empty(scan.Items);
    }

    [Fact]
    public void AStoreSourceEntryBecomesAStoreRowThatOnlyOpensThePage()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("9NBLGGH4NNS1", "Some Store App", "1.0", "2.0", PackageSource.MsStore)], []);
        var row = Assert.Single(scan.Items);
        Assert.Equal(UpdateSource.Store, row.Source);
        Assert.Equal("store:9NBLGGH4NNS1", row.Id);
        Assert.False(row.CanInstallInPlace);
        Assert.True(row.IsSelectable);
        Assert.Equal("https://apps.microsoft.com/detail/9nblggh4nns1", row.StorePage);
    }

    [Fact]
    public void AStoreEntryIsStillAStoreRowWhenTheProgramIsAStoreInstall()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("9NBLGGH4NNS1", "Some Store App", "1.0", "2.0", PackageSource.MsStore)],
            [App("Some Store App", "9NBLGGH4NNS1", "1.0", store: true)]);
        Assert.Equal(UpdateSource.Store, Assert.Single(scan.Items).Source);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("")]
    [InlineData("< 1.0")]
    public void AnUnjudgeableInstalledVersionIsNamedNotListed(string installed)
    {
        var scan = UpdateList.FromPackages([Upgrade("Vendor.Tool", "Tool", installed, "2.0")], []);
        Assert.Empty(scan.Items);
        Assert.Equal(["Tool"], scan.UncomparableNames);
    }

    [Fact]
    public void UncomparableNamesAreListedOnceAndUseTheProgramsName()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("A.Tool", "Tool", "Unknown", "2.0"), Upgrade("B.Tool", "Tool", "Unknown", "3.0")],
            [App("My Tool", "A.Tool", "")]);
        Assert.Equal(["My Tool", "Tool"], scan.UncomparableNames.Order().ToList());
    }

    [Fact]
    public void AReportedVersionRescuesAnUnknownListedOne()
    {
        var scan = UpdateList.FromPackages(
            [Upgrade("Vendor.Tool", "Tool", "Unknown", "2.0")], [App("Tool", "Vendor.Tool", "1.0")]);
        Assert.Equal("1.0", Assert.Single(scan.Items).InstalledVersion);
        Assert.Empty(scan.UncomparableNames);
    }

    // MARK: Merged

    [Fact]
    public void TheMergedListPutsWhatCanBeUpdatedHereFirst()
    {
        var package = UpdateList.FromPackages([Upgrade("Z.Zed", "Zed", "1", "2")], []).Items;
        var store = UpdateList.FromPackages([Upgrade("9ABC", "Alpha", "1", "2", PackageSource.MsStore)], []).Items;
        var merged = UpdateList.Merged(store, package);
        Assert.Equal(2, merged.Count);
        Assert.True(merged[0].CanInstallInPlace);
        Assert.False(merged[^1].CanInstallInPlace);
    }

    [Fact]
    public void MergedKeepsTheFirstRowPerIdAndSortsEachGroupWithoutCase()
    {
        UpdateItem Row(string name, UpdateSource source, string id) =>
            new(UpdateItem.RowId(source, id), source, name, "1", "2", id);
        var first = Row("beta", UpdateSource.PackageManager, "B.Beta");
        var duplicate = first with { Name = "other name" };
        var merged = UpdateList.Merged(
            [Row("Online", UpdateSource.OnlineCatalog, "O.One"), Row("store b", UpdateSource.Store, "2")],
            [Row("Alpha", UpdateSource.PackageManager, "A.Alpha"), first, duplicate, Row("Store A", UpdateSource.Store, "1")]);
        Assert.Equal(["Alpha", "beta", "Store A", "store b", "Online"], merged.Select(row => row.Name).ToList());
    }

    [Fact]
    public void MergedOfNothingIsEmpty() => Assert.Empty(UpdateList.Merged());

    [Theory]
    [InlineData(UpdateSource.PackageManager, 0, "packageManager")]
    [InlineData(UpdateSource.Store, 1, "store")]
    [InlineData(UpdateSource.OnlineCatalog, 2, "onlineCatalog")]
    public void SourcesHaveTheirOrderAndRawName(UpdateSource source, int order, string raw)
    {
        Assert.Equal(order, source.SortOrder());
        Assert.Equal(raw, source.Raw());
    }

    // MARK: Item facts

    [Fact]
    public void ItemFactsFollowTheSource()
    {
        var winget = new UpdateItem("packageManager:A.One", UpdateSource.PackageManager, "One", "1.0", "2.0", "A.One");
        var noId = winget with { PackageId = null };
        var emptyId = winget with { PackageId = "" };
        var store = winget with { Source = UpdateSource.Store };
        var online = winget with { Source = UpdateSource.OnlineCatalog };
        Assert.True(winget.CanInstallInPlace);
        Assert.False(noId.CanInstallInPlace);
        Assert.False(emptyId.CanInstallInPlace);
        Assert.False(store.CanInstallInPlace);
        Assert.False(online.CanInstallInPlace);
        Assert.True(winget.IsSelectable && store.IsSelectable);
        Assert.False(online.IsSelectable);
        Assert.Equal("1.0 \u2192 2.0", winget.VersionSummary);
        Assert.Equal("store:9ABC", UpdateItem.RowId(UpdateSource.Store, "9ABC"));
    }

    // MARK: Selection

    private static IReadOnlyList<UpdateItem> MixedRows()
    {
        var package = UpdateList.FromPackages([Upgrade("Vendor.Chat", "Chat", "1", "2")], []).Items;
        var store = UpdateList.FromPackages([Upgrade("9ABC", "Blocker", "1", "2", PackageSource.MsStore)], []).Items;
        return UpdateList.Merged(store, package);
    }

    [Fact]
    public void TheSelectionSplitsIntoPackageIdsAndStoreHandOffs()
    {
        var rows = MixedRows();
        var everything = rows.Select(row => row.Id).ToHashSet();
        Assert.Equal(["Vendor.Chat"], UpdateList.PackageIdsIn(rows, everything));
        Assert.True(UpdateList.HasStoreSelection(rows, everything));
    }

    [Fact]
    public void AnEmptySelectionAsksForNothing()
    {
        var rows = MixedRows();
        Assert.Empty(UpdateList.PackageIdsIn(rows, NoSelection));
        Assert.False(UpdateList.HasStoreSelection(rows, NoSelection));
        Assert.Null(UpdateList.SingleStorePage(rows, NoSelection));
    }

    [Fact]
    public void PackageIdsFollowListOrder()
    {
        var rows = UpdateList.FromPackages(
            [Upgrade("Z.Zed", "Zed", "1", "2"), Upgrade("A.Alpha", "Alpha", "1", "2"), Upgrade("M.Mid", "Mid", "1", "2")], []).Items;
        var merged = UpdateList.Merged(rows);
        Assert.Equal(["A.Alpha", "M.Mid", "Z.Zed"], UpdateList.PackageIdsIn(merged, merged.Select(row => row.Id).ToHashSet()));
    }

    [Fact]
    public void OneTickedStoreRowHandsOffToItsOwnPage()
    {
        var rows = MixedRows();
        Assert.Equal("https://apps.microsoft.com/detail/9abc", UpdateList.SingleStorePage(rows, rows.Select(row => row.Id).ToHashSet()));
    }

    [Fact]
    public void TwoStoreRowsHaveNoSinglePageToLandOn()
    {
        var rows = UpdateList.FromPackages(
            [Upgrade("9ABC", "One", "1", "2", PackageSource.MsStore), Upgrade("9DEF", "Two", "1", "2", PackageSource.MsStore)], []).Items;
        Assert.Null(UpdateList.SingleStorePage(rows, rows.Select(row => row.Id).ToHashSet()));
    }

    [Fact]
    public void ARowThatDisappearedLeavesTheSelectionBehind()
    {
        var rows = MixedRows();
        var kept = UpdateList.ReconciledSelection([rows[0].Id, "gone:row"], rows.Select(row => row.Id), rows);
        Assert.Equal(new HashSet<string> { rows[0].Id }, kept);
    }

    [Fact]
    public void FindingsNotSeenYetArriveTicked()
    {
        var rows = MixedRows();
        Assert.Equal(rows.Select(row => row.Id).ToHashSet(), UpdateList.ReconciledSelection([], [], rows));
    }

    [Fact]
    public void ARowTheyUntickedStaysUntickedWhileItIsKnown()
    {
        var rows = MixedRows();
        var ids = rows.Select(row => row.Id).ToList();
        Assert.Empty(UpdateList.ReconciledSelection([], ids, rows));
    }

    [Fact]
    public void OnlineFindingsAreNeverSelected()
    {
        var online = new UpdateItem("onlineCatalog:A.One", UpdateSource.OnlineCatalog, "One", "1", "2", "A.One");
        Assert.Empty(UpdateList.ReconciledSelection([online.Id], [], [online]));
    }

    // MARK: Unchecked names

    [Fact]
    public void PartialChecksNameOnlyPendingAppsAndCoalesceRepeats()
    {
        var checkedApp = App("Editor", "A.Editor", "1.0");
        var reader = App("Reader", "A.Reader", "1.0");
        var names = UpdateList.UncheckedAppNames([checkedApp, reader, reader], new HashSet<string> { checkedApp.Path });
        Assert.Equal(["Reader"], names);
    }

    [Fact]
    public void ASuccessfulAnswerRemovesTheAppFromTheUncheckedNames()
    {
        var reader = App("Reader", "A.Reader", "1.0");
        Assert.Empty(UpdateList.UncheckedAppNames([reader], new HashSet<string> { reader.Path }));
    }

    [Fact]
    public void UncheckedNamesSortNaturally()
    {
        var apps = new[] { "App 10", "app 2", "App 1", "Zebra", "alpha" }.Select(name => App(name, "", "1")).ToList();
        Assert.Equal(["alpha", "App 1", "app 2", "App 10", "Zebra"], UpdateList.UncheckedAppNames(apps, new HashSet<string>()));
    }

    [Theory]
    [InlineData("App 2", "App 10", -1)]
    [InlineData("App 10", "App 2", 1)]
    [InlineData("app", "APP", 0)]
    [InlineData("a", "b", -1)]
    [InlineData("abc", "ab", 1)]
    [InlineData("v02", "v2", 0)]
    [InlineData("", "a", -1)]
    public void NaturalCompareOrdersNumbersAsNumbers(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(UpdateList.NaturalCompare(left, right)));
}
