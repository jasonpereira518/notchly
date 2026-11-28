// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the pure rule checks of upstream Tests/AppUpdateRulesTests.swift (version pins and exclusions across sources, checkedApps,
// round trip, invalid and duplicate rules), with the winget package id in place of the bundle ID. The scan completion, preference
// and Settings-view checks of that file drive the macOS service and UI and are not ported. New here: the "bundleID" alias that lets a
// macOS backup load, and tolerant reading of bad entries.
using Notchly.Core.AppUpdates;
using Xunit;

namespace Notchly.Core.Tests;

public class AppUpdateRuleTests
{
    private const string Editor = "Vendor.Editor";

    private static UpdateItem Item(string version, UpdateSource source = UpdateSource.PackageManager, string id = Editor) =>
        new(UpdateItem.RowId(source, id), source, "Editor", "2.1.1", version,
            PackageId: id, InstallPath: @"C:\Program Files\Renamed", StorePage: null);

    private static readonly InstalledApp EditorApp = new("Editor", Editor, @"C:\Program Files\Editor", "2.1.1");
    private static readonly UpdateRule Skip = new(Editor, "Editor", "v2.1.2");
    private static readonly UpdateRule Exclude = new(Editor, "Editor", null);

    // MARK: Visibility

    [Theory]
    [InlineData(UpdateSource.PackageManager)]
    [InlineData(UpdateSource.Store)]
    [InlineData(UpdateSource.OnlineCatalog)]
    public void AVersionPinFollowsTheIdAcrossSourcesAndRenames(UpdateSource source)
    {
        Assert.Empty(UpdateRules.VisibleItems([Item("2.1.2", source)], [Skip]));
        Assert.Single(UpdateRules.VisibleItems([Item("2.1.3", source)], [Skip]));
        Assert.Empty(UpdateRules.VisibleItems([Item("2.1.3", source)], [Exclude]));
    }

    [Fact]
    public void RulesNeverMatchAnotherAppByNameOrVersionAlone()
    {
        var unrelated = Item("2.1.2", id: "Other.Editor");
        Assert.Equal([unrelated], UpdateRules.VisibleItems([unrelated], [Skip, Exclude]));
    }

    [Fact]
    public void ARowWithoutAnIdIsNeverHidden()
    {
        var anonymous = Item("2.1.2") with { PackageId = null };
        Assert.Equal([anonymous], UpdateRules.VisibleItems([anonymous], [Skip, Exclude]));
    }

    [Fact]
    public void VersionPinsAreExactNotPrefixesOrRanges()
    {
        Assert.Equal(2, UpdateRules.VisibleItems([Item("2.1.2beta"), Item("2.1.20")], [Skip]).Count);
        Assert.Equal(2, UpdateRules.VisibleItems([Item("2.1.2.1"), Item("2.1.2-rc1")], [Skip]).Count);
    }

    [Theory]
    [InlineData("2.1.2")]
    [InlineData("v2.1.2")]
    [InlineData("V2.1.2")]
    [InlineData("2.1.2,260101")]
    [InlineData("2.1.2.0")]
    [InlineData("2.1.2+build7")]
    public void ThePinnedReleaseIsHiddenWhateverItsSpelling(string latest) =>
        Assert.Empty(UpdateRules.VisibleItems([Item(latest)], [Skip]));

    [Fact]
    public void PackageIdsCompareWithoutCase()
    {
        Assert.Empty(UpdateRules.VisibleItems([Item("2.1.2", id: "vendor.editor")], [Skip]));
        Assert.Empty(UpdateRules.VisibleItems([Item("9.0", id: "VENDOR.EDITOR")], [Exclude]));
    }

    [Fact]
    public void RemovingARuleRestoresTheRows()
    {
        var items = new[] { Item("2.1.2") };
        Assert.Empty(UpdateRules.VisibleItems(items, [Skip]));
        Assert.Equal(items, UpdateRules.VisibleItems(items, []));
    }

    // MARK: Checked apps

    [Fact]
    public void VersionSkippedAppsAreStillQueriedForNewReleases() =>
        Assert.Equal([EditorApp], UpdateRules.CheckedApps([EditorApp], [Skip]));

    [Fact]
    public void PermanentExclusionsLeaveTheScanCandidates()
    {
        Assert.Empty(UpdateRules.CheckedApps([EditorApp], [Exclude]));
        var other = new InstalledApp("Other", "Other.App", @"C:\Other", "1.0");
        Assert.Equal([other], UpdateRules.CheckedApps([EditorApp, other], [Exclude]));
    }

    [Fact]
    public void ExclusionMatchesTheIdWithoutCaseAndNeverAnAppWithoutAnId()
    {
        var upper = EditorApp with { PackageId = "VENDOR.EDITOR" };
        var unknown = new InstalledApp("Mystery", "", @"C:\Mystery", "1.0");
        Assert.Equal([unknown], UpdateRules.CheckedApps([upper, unknown], [Exclude]));
    }

    // MARK: Round trip

    [Fact]
    public void RulesRoundTripAndCorruptTextHidesNothing()
    {
        var raw = UpdateRules.Encode([Skip]);
        Assert.Equal([Skip], UpdateRules.Decode(raw));
        Assert.Empty(UpdateRules.Decode("broken"));
        Assert.Empty(UpdateRules.Decode(null));
        Assert.Empty(UpdateRules.Decode(""));
        Assert.Empty(UpdateRules.Decode("{\"id\":\"a\"}"));
        Assert.Empty(UpdateRules.Decode("42"));
    }

    [Fact]
    public void EncodingUsesUpstreamsShapeWithAnIdAndLeavesOutAMissingVersion()
    {
        Assert.Equal("[{\"id\":\"Vendor.Editor\",\"name\":\"Editor\",\"version\":\"v2.1.2\"}]", UpdateRules.Encode([Skip]));
        Assert.Equal("[{\"id\":\"Vendor.Editor\",\"name\":\"Editor\"}]", UpdateRules.Encode([Exclude]));
        Assert.Equal("[]", UpdateRules.Encode([]));
    }

    [Fact]
    public void ExclusionsAreRestorableToo() =>
        Assert.Equal([Exclude], UpdateRules.Decode(UpdateRules.Encode([Exclude])));

    [Fact]
    public void NamesWithUnicodeAndQuotesSurviveTheRoundTrip()
    {
        var rule = new UpdateRule("Pub.App", "Caf\u00E9 \"Pro\" \u2013 \u65E5\u672C", "1.0");
        Assert.Equal([rule], UpdateRules.Decode(UpdateRules.Encode([rule])));
    }

    // MARK: Invalid and duplicate rules

    [Fact]
    public void InvalidExactVersionsNeverBecomePermanentExclusions()
    {
        UpdateRule[] invalid =
        [
            new("", "Empty", null),
            new(Editor, "Editor", ""),
            new(Editor, "Editor", "latest"),
            new(Editor, "Editor", "Unknown"),
            new(Editor, "Editor", ">= 1.0"),
        ];
        Assert.Empty(UpdateRules.Decode(UpdateRules.Encode(invalid)));
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("has/slash")]
    [InlineData("tab\tid")]
    [InlineData("")]
    public void IdsThatAReloadWouldDropAreNeverKept(string id) =>
        Assert.Empty(UpdateRules.Decode(UpdateRules.Encode([new UpdateRule(id, "Editor", null)])));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void ABlankNameIsDropped(string name) =>
        Assert.Empty(UpdateRules.Decode(UpdateRules.Encode([new UpdateRule(Editor, name, null)])));

    [Fact]
    public void DuplicateImportedIdentitiesProduceOnlyOneEditableRule()
    {
        Assert.Single(UpdateRules.Decode(UpdateRules.Encode([Skip, Exclude])));
        Assert.Single(UpdateRules.Decode(UpdateRules.Encode([Skip, new UpdateRule("VENDOR.EDITOR", "Editor", null)])));
        Assert.Equal(Skip, UpdateRules.Decode(UpdateRules.Encode([Skip, Exclude]))[0]);
    }

    [Fact]
    public void ABadEntryIsSkippedWithoutLosingTheGoodOnes()
    {
        const string raw = "[1,{\"id\":\"A.One\",\"name\":\"One\"},{\"id\":5,\"name\":\"x\"},{\"id\":\"B.Two\"},{\"id\":\"C.Three\",\"name\":\"Three\",\"version\":3},\"x\",{\"id\":\"D.Four\",\"name\":\"Four\",\"version\":null}]";
        Assert.Equal([new UpdateRule("A.One", "One"), new UpdateRule("D.Four", "Four")], UpdateRules.Decode(raw));
    }

    // MARK: A macOS backup

    [Fact]
    public void ABundleIdKeyFromAMacBackupLoadsWhenTheIdCanMatch()
    {
        const string raw = "[{\"bundleID\":\"Vendor.Editor\",\"name\":\"Editor\",\"version\":\"v2.1.2\"}]";
        Assert.Equal([Skip], UpdateRules.Decode(raw));
    }

    [Theory]
    [InlineData("com.apple.Safari")]
    [InlineData("org.mozilla.firefox")]
    [InlineData("net.whatsapp.WhatsApp")]
    [InlineData("io.github.foo")]
    [InlineData("ru.keepcoder.Telegram")]
    public void ReverseDnsBundleIdsFromAMacBackupAreIgnored(string bundleId)
    {
        var raw = $"[{{\"bundleID\":\"{bundleId}\",\"name\":\"App\"}}]";
        Assert.Empty(UpdateRules.Decode(raw));
    }

    [Fact]
    public void TheIdKeyWinsOverTheAliasAndIsNotFilteredAsABundleId()
    {
        const string raw = "[{\"id\":\"Vendor.Editor\",\"bundleID\":\"com.vendor.editor\",\"name\":\"Editor\"}]";
        Assert.Equal([Exclude], UpdateRules.Decode(raw));
    }

    [Theory]
    [InlineData("com.apple.Safari", true)]
    [InlineData("org.videolan.vlc", true)]
    [InlineData("us.zoom.xos", true)]
    [InlineData("Microsoft.VisualStudioCode", false)]
    [InlineData("Git.Git", false)]
    [InlineData("9NBLGGH4NNS1", false)]
    [InlineData("Com.Vendor.App", false)]
    [InlineData("com", false)]
    [InlineData("", false)]
    public void BundleIdentifiersAreTheReverseDnsOnes(string id, bool expected) =>
        Assert.Equal(expected, UpdateRules.LooksLikeBundleIdentifier(id));

    // MARK: Hides

    [Fact]
    public void HidesComparesVersionsOnlyForAPin()
    {
        Assert.True(Exclude.Hides(Item("99.0")));
        Assert.True(Skip.Hides(Item("2.1.2")));
        Assert.False(Skip.Hides(Item("2.1.3")));
    }
}
