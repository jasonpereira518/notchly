// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Tests/UninstallerCommandBarCleanupTests.swift and the command bar parts of Tests/UninstallerFlowTests.swift
// (which rows the uninstaller adds, the uninstall keys, the flow steps, what a removed program takes with it) as plain data tests. Upstream
// extracted production code and drove a fake scheduler, hotkey backend and preferences; here the rules return data and the App applies it.
using Notchly.Core.Uninstall;
using Xunit;
using static Notchly.Core.Tests.UninstallFixtures;

namespace Notchly.Core.Tests;

public class UninstallCommandBarTests
{
    // MARK: Rows

    [Fact]
    public void AnUninstalledFeatureAddsNoRows()
    {
        Assert.Empty(UninstallCommandBar.NavigationRows(featureAvailable: false, commandBarEnabled: true));
        Assert.Empty(UninstallCommandBar.ProgramRows([Desktop()], new HashSet<string> { "Editor" }, false, true));
        Assert.Null(UninstallCommandBar.SelectionRow(Desktop(), false, true));
    }

    [Fact]
    public void TheIntegrationStartsOffAndOnlyTheSettingsRowShows()
    {
        var rows = UninstallCommandBar.NavigationRows(featureAvailable: true, commandBarEnabled: false);
        var row = Assert.Single(rows);
        Assert.Equal("action.uninstaller", row.Id);
        Assert.Empty(UninstallCommandBar.ProgramRows([Desktop()], new HashSet<string> { "Editor" }, true, false));
        Assert.Null(UninstallCommandBar.SelectionRow(Desktop(), true, false));
    }

    [Fact]
    public void TurnedOnItAddsTheTwoNavigationRowsThatNeverCountTowardHabit()
    {
        var rows = UninstallCommandBar.NavigationRows(true, true);
        Assert.Equal(["action.uninstaller", "uninstall.browse", "uninstall.finder"], rows.Select(r => r.Id));
        var navigation = rows.Skip(1).ToList();
        Assert.All(navigation, r => { Assert.False(r.CountsUsage); Assert.True(r.KeepsBarOpen); Assert.Equal(r.Id, r.StableKey); });
        Assert.Equal("Uninstall Application", rows[1].Title);
        Assert.True(rows[0].CountsUsage);
    }

    [Fact]
    public void TheNavigationRowIdsAreTheOnesTheCommandBarAlreadyListsAsNavigation()
    {
        Assert.Equal("uninstall.browse", UninstallCommandBar.BrowseRowId);
        Assert.Equal("uninstall.finder", UninstallCommandBar.SelectedRowId);
        Assert.Equal("selection.uninstall", UninstallCommandBar.SelectionRowId);
    }

    [Fact]
    public void OnlyAcceptedNonSystemProgramsGetABrowseRow()
    {
        var editor = Desktop("Editor", code: EditorCode);
        var notchly = Desktop("Notchly");
        var system = Desktop("Hidden") with { IsSystemComponent = true };
        var refused = Desktop("Refused");
        var accepted = new HashSet<string> { editor.Id, notchly.Id, system.Id };
        var rows = UninstallCommandBar.ProgramRows([editor, notchly, system, refused], accepted, true, true);
        var row = Assert.Single(rows);
        Assert.Equal("uninstall.Editor", row.Id);
        Assert.Equal("uninstall.bundle." + EditorCode, row.StableKey);
        Assert.Equal("Editor", row.Title);
        Assert.Equal(editor.Id, row.ProgramId);
        Assert.Equal(editor.InstallLocation, row.RevealPath);
        Assert.True(row.CountsUsage);
        Assert.Contains("Editor", row.Keywords);
    }

    [Fact]
    public void AProgramWithoutASharedIdentifierKeysItsRowByItsId()
    {
        var plain = Desktop("Notepad Pro", key: "NotepadPro_is1");
        Assert.Null(UninstallCommandBar.StableId(plain));
        Assert.Equal("uninstall.NotepadPro_is1", UninstallCommandBar.StableKey(plain));
        var packaged = Packaged();
        Assert.Equal(EditorFamily, UninstallCommandBar.StableId(packaged));
        Assert.Equal("uninstall.bundle." + EditorFamily, UninstallCommandBar.StableKey(packaged));
        Assert.Equal(EditorCode, UninstallCommandBar.StableId(Desktop("E", code: EditorCode) with { PackageFamilyName = EditorFamily }));
    }

    [Fact]
    public void TheSelectedProgramGetsOneRowOnlyWhenItWouldBeAccepted()
    {
        var row = UninstallCommandBar.SelectionRow(Desktop("Editor"), true, true);
        Assert.NotNull(row);
        Assert.Equal("selection.uninstall", row.Id);
        Assert.Equal("Uninstall Editor…", row.Title);
        Assert.Equal("Uninstall Editor…", row.Keywords);
        Assert.Equal("Editor", row.ProgramId);
        Assert.Null(UninstallCommandBar.SelectionRow(Desktop("Editor") with { IsSystemComponent = true }, true, true));
        Assert.Null(UninstallCommandBar.SelectionRow(Desktop("Microsoft .NET Runtime - 8.0.4"), true, true));
        Assert.Null(UninstallCommandBar.SelectionRow(null, true, true));
    }

    [Fact]
    public void ARowTitleIsAFormat()
    {
        Assert.Equal("Uninstall Foo…", string.Format(UninstallCommandBar.UninstallProgramFormat, "Foo"));
    }

    // MARK: Keys and steps

    [Theory]
    [InlineData(UninstallKey.Tab)]
    [InlineData(UninstallKey.Space)]
    [InlineData(UninstallKey.Up)]
    [InlineData(UninstallKey.Down)]
    [InlineData(UninstallKey.Other)]
    public void ChecklistKeysReachTheNativeControl(UninstallKey key)
    {
        Assert.Equal(UninstallKeyAction.PassThrough, UninstallCommandBar.HandleKey(key, searchFieldFocused: false));
        Assert.Equal(UninstallKeyAction.PassThrough, UninstallCommandBar.HandleKey(key, searchFieldFocused: true));
    }

    [Fact]
    public void ReturnOnAFocusedControlCannotSubmitRemovalButReturnInTheSearchFieldCan()
    {
        Assert.Equal(UninstallKeyAction.PassThrough, UninstallCommandBar.HandleKey(UninstallKey.Return, searchFieldFocused: false));
        Assert.Equal(UninstallKeyAction.RunSelected, UninstallCommandBar.HandleKey(UninstallKey.Return, searchFieldFocused: true));
    }

    [Fact]
    public void EscapeAlwaysStepsBack()
    {
        Assert.Equal(UninstallKeyAction.StepBack, UninstallCommandBar.HandleKey(UninstallKey.Escape, false));
        Assert.Equal(UninstallKeyAction.StepBack, UninstallCommandBar.HandleKey(UninstallKey.Escape, true));
    }

    [Fact]
    public void EscapeCancelsJustThePackageConfirmationFirst()
    {
        Assert.Equal(UninstallFlowMode.Review, UninstallCommandBar.StepBack(UninstallFlowMode.PackageConfirm));
        Assert.Equal(UninstallFlowMode.Search, UninstallCommandBar.StepBack(UninstallFlowMode.Review));
        Assert.Null(UninstallCommandBar.StepBack(UninstallFlowMode.Search));
    }

    [Fact]
    public void ANewQueryLeavesBothUninstallStepsAndOnlyThose()
    {
        Assert.True(UninstallCommandBar.NewQueryLeavesFlow(UninstallFlowMode.Review));
        Assert.True(UninstallCommandBar.NewQueryLeavesFlow(UninstallFlowMode.PackageConfirm));
        Assert.False(UninstallCommandBar.NewQueryLeavesFlow(UninstallFlowMode.Search));
    }

    [Fact]
    public void AManagedProgramNeedsItsOwnConfirmationStep()
    {
        Assert.Equal(UninstallFlowMode.PackageConfirm, UninstallCommandBar.ConfirmDestination(packageManaged: true));
        Assert.Equal(UninstallFlowMode.Review, UninstallCommandBar.ConfirmDestination(packageManaged: false));
    }

    [Fact]
    public void ARunningRemovalOutranksTheNotRemovableWarning()
    {
        Assert.Equal("Removing…", UninstallCommandBar.Warning(isRemoving: true));
        Assert.Equal(UninstallCommandBar.SelectionUnavailableWarning, UninstallCommandBar.Warning(isRemoving: false));
    }

    [Theory]
    [InlineData(ProbeStatus.NotFound, true)]
    [InlineData(ProbeStatus.ParentNotFound, true)]
    [InlineData(ProbeStatus.Exists, false)]
    [InlineData(ProbeStatus.AccessDenied, false)]
    public void AFailedRemovalKeepsTheProgramInBothListsAConfirmedOneDropsIt(ProbeStatus status, bool dropped)
    {
        Assert.Equal(dropped, UninstallCommandBar.RemoveFromListsAfterReview(status));
    }

    // MARK: What a removed program takes with it

    private const string RemovedPath = @"C:\Program Files\Editor";

    [Fact]
    public void AnotherInstalledCopyKeepsTheSharedShortcutAliasPinAndHiddenState()
    {
        var keys = UninstallCommandBar.CleanupKeys(EditorCode, [RemovedPath], hasStoredSharedState: true, new HashSet<string> { EditorCode });
        Assert.DoesNotContain("uninstall.bundle." + EditorCode, keys.TargetKeys);
        Assert.DoesNotContain("app.bundle." + EditorCode, keys.TargetKeys);
        // Removing one copy clears only its own path row and usage.
        Assert.Equal(new HashSet<string> { "app." + RemovedPath, "uninstall." + RemovedPath }, keys.TargetKeys);
        Assert.Contains("app." + RemovedPath, keys.UsageKeys);
    }

    [Fact]
    public void TheLastCopyReleasesAllSharedPreferences()
    {
        var keys = UninstallCommandBar.CleanupKeys(EditorCode, [RemovedPath], true, new HashSet<string>());
        Assert.Contains("app.bundle." + EditorCode, keys.TargetKeys);
        Assert.Contains("uninstall.bundle." + EditorCode, keys.TargetKeys);
        Assert.Contains("app." + RemovedPath, keys.TargetKeys);
        Assert.Contains("uninstall." + RemovedPath, keys.TargetKeys);
        Assert.True(keys.TargetKeys.IsSubsetOf(keys.UsageKeys));
    }

    [Fact]
    public void RemainingCopiesAreComparedWithoutRegardToCase()
    {
        var keys = UninstallCommandBar.CleanupKeys(EditorFamily, [RemovedPath], true, new HashSet<string> { EditorFamily.ToUpperInvariant() });
        Assert.DoesNotContain(keys.TargetKeys, k => k.Contains("bundle"));
    }

    [Fact]
    public void PathOnlyPreferencesNeedNoScanOfTheRemainingPrograms()
    {
        Assert.False(UninstallCommandBar.NeedsRemainingScan(EditorCode, hasStoredSharedState: false));
        Assert.False(UninstallCommandBar.NeedsRemainingScan(null, hasStoredSharedState: true));
        Assert.True(UninstallCommandBar.NeedsRemainingScan(EditorCode, true));
        foreach (var id in new string?[] { EditorCode, null })
        {
            var keys = UninstallCommandBar.CleanupKeys(id, [RemovedPath], hasStoredSharedState: false, new HashSet<string>());
            Assert.Equal(new HashSet<string> { "app." + RemovedPath, "uninstall." + RemovedPath }, keys.TargetKeys);
        }
    }

    [Fact]
    public void ABlankPathTakesNothingWithIt()
    {
        var keys = UninstallCommandBar.CleanupKeys(null, ["", "  "], false, new HashSet<string>());
        Assert.Empty(keys.TargetKeys);
        Assert.Empty(keys.UsageKeys);
    }

    [Fact]
    public void EveryRemovedPathIsCoveredAndUsageKeepsTheOtherCopiesCounts()
    {
        const string other = @"D:\Portable\Editor";
        var keys = UninstallCommandBar.CleanupKeys(EditorCode, [RemovedPath, other], true, new HashSet<string> { EditorCode });
        Assert.Contains("app." + RemovedPath, keys.UsageKeys);
        Assert.Contains("app." + other, keys.UsageKeys);
        Assert.DoesNotContain(@"app.C:\Program Files\Survivor", keys.UsageKeys);
    }
}
