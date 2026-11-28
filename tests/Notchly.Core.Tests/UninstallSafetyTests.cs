// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the removal-safety sections of upstream Tests/AppManagementFeatureTests.swift (removalPathIsSafe, isConfirmedAbsent,
// isNestedBundle, the done symbol and the Full Disk Access failure hint). The disposable folders, symlinks, chmod and dangling links
// of upstream become facts a caller would read (reparse point and existence delegates, a ProbeStatus per look) because this assembly
// does no file IO. "Full Disk Access" becomes "needs administrator".
using Notchly.Core.Uninstall;
using Xunit;

namespace Notchly.Core.Tests;

public class UninstallSafetyTests
{
    private const string Root = @"C:\Users\tester\AppData\Roaming";

    // MARK: Normalisation

    [Theory]
    [InlineData(@"C:\a\b", @"C:\a\b")]
    [InlineData(@"C:/a/b", @"C:\a\b")]
    [InlineData(@"C:\a\b\", @"C:\a\b")]
    [InlineData(@"C:\\a\\\b", @"C:\a\b")]
    [InlineData(@"C:\a\.\b", @"C:\a\b")]
    [InlineData(@"\\?\C:\a\b", @"C:\a\b")]
    [InlineData(@"\\?\UNC\server\share\x", @"\\server\share\x")]
    [InlineData(@"\\server\share\x\", @"\\server\share\x")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"  C:\a  ", @"C:\a")]
    public void PathsAreNormalisedForComparison(string input, string expected)
    {
        Assert.Equal(expected, RemovalPaths.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankPathIsNothing(string? input)
    {
        Assert.Null(RemovalPaths.Normalize(input));
    }

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:", true)]
    [InlineData(@"c:\", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\?\C:\", true)]
    [InlineData(@"\\server", true)]
    [InlineData(@"C:\Users", false)]
    [InlineData(@"\\server\share\folder", false)]
    [InlineData("", true)]
    public void DriveAndShareRootsAreRecognised(string path, bool isRoot)
    {
        Assert.Equal(isRoot, RemovalPaths.IsDriveOrShareRoot(path));
    }

    [Fact]
    public void ParentAndLastComponentWalkThePath()
    {
        Assert.Equal(@"C:\a", RemovalPaths.Parent(@"C:\a\b"));
        Assert.Equal(@"C:\", RemovalPaths.Parent(@"C:\a"));
        Assert.Null(RemovalPaths.Parent(@"C:\"));
        Assert.Equal("b", RemovalPaths.LastComponent(@"C:\a\b\"));
        Assert.Equal("a", RemovalPaths.LastComponent(@"C:\a"));
        Assert.Equal("", RemovalPaths.LastComponent(null));
    }

    [Fact]
    public void AFolderIsNotInsideItselfAndASiblingPrefixIsNotInside()
    {
        Assert.True(RemovalPaths.IsInside(@"C:\a\b", @"C:\a"));
        Assert.True(RemovalPaths.IsInside(@"c:\A\b", @"C:\a\"));
        Assert.False(RemovalPaths.IsInside(@"C:\a", @"C:\a"));
        Assert.False(RemovalPaths.IsInside(@"C:\ab", @"C:\a"));
        Assert.False(RemovalPaths.IsInside(null, @"C:\a"));
        Assert.True(RemovalPaths.AreSame(@"C:\A\", @"c:/a"));
    }

    [Fact]
    public void OnlyBackgroundProgramsNestedInsideTheSelectedFolderAreNested()
    {
        const string program = @"C:\Program Files\Editor";
        Assert.True(RemovalPaths.IsNested(@"C:\Program Files\Editor\Helpers\Background.exe", program));
        Assert.False(RemovalPaths.IsNested(program, program));
        Assert.False(RemovalPaths.IsNested(@"C:\Program Files\Editor-copy\Background.exe", program));
        Assert.False(RemovalPaths.IsNested(null, program));
    }

    // MARK: removalPathIsSafe

    [Fact]
    public void AnItemBelowTheRootIsSafe()
    {
        Assert.True(RemovalPaths.RemovalPathIsSafe(Root + @"\Contoso\Editor", Root));
        Assert.True(RemovalPaths.RemovalPathIsSafe(Root + @"\safe.json", [Root]));
    }

    [Fact]
    public void TheRootItselfAndItsSiblingsAreNotSafe()
    {
        Assert.False(RemovalPaths.RemovalPathIsSafe(Root, Root));
        Assert.False(RemovalPaths.RemovalPathIsSafe(Root + @"\", Root));
        Assert.False(RemovalPaths.RemovalPathIsSafe(Root + "2" + @"\x", Root));
        Assert.False(RemovalPaths.RemovalPathIsSafe(@"C:\Users\tester\AppData\Local\x", Root));
        Assert.False(RemovalPaths.RemovalPathIsSafe(@"C:\Users\tester\Documents\x", Root));
    }

    [Fact]
    public void CaseSeparatorsAndPrefixesDoNotChangeTheAnswer()
    {
        Assert.True(RemovalPaths.RemovalPathIsSafe(@"c:\users\TESTER\appdata\roaming\Editor", Root));
        Assert.True(RemovalPaths.RemovalPathIsSafe(@"\\?\C:\Users\tester\AppData\Roaming\Editor", Root));
        Assert.True(RemovalPaths.RemovalPathIsSafe(@"C:/Users/tester/AppData/Roaming/Editor/", Root));
        Assert.True(RemovalPaths.RemovalPathIsSafe(Root + @"\Editor", @"\\?\" + Root + @"\"));
    }

    [Theory]
    [InlineData(@"C:\Users\tester\AppData\Roaming\..\Local\x")]
    [InlineData(@"C:\Users\tester\AppData\Roaming\Editor\..\..\..\..")]
    [InlineData(@"C:\Users\tester\AppData\Roaming\Editor\..")]
    [InlineData(@"C:\Users\tester\AppData\Roaming/../x")]
    public void ADotDotIsNeverSafe(string path)
    {
        Assert.False(RemovalPaths.RemovalPathIsSafe(path, Root));
    }

    [Fact]
    public void ADotDotInsideANameIsNotASegment()
    {
        Assert.True(RemovalPaths.RemovalPathIsSafe(Root + @"\a..b", Root));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:")]
    [InlineData(@"\\server\share")]
    public void ADriveRootIsNeverRemovedAndNeverARoot(string path)
    {
        Assert.False(RemovalPaths.RemovalPathIsSafe(path, [@"C:\", Root]));
        // A drive root listed as an allowed root is ignored rather than allowing everything below it.
        Assert.False(RemovalPaths.RemovalPathIsSafe(@"C:\Windows\System32\x", [@"C:\"]));
        Assert.False(RemovalPaths.RemovalPathIsSafe(@"\\server\share\x", [@"\\server\share"]));
    }

    [Fact]
    public void AReparsePointFromTheItemThroughTheRootIsRejected()
    {
        // A junction named "link" under the root points outside it, as upstream's symlink fixture does.
        var link = Root + @"\link";
        bool Reparse(string p) => string.Equals(p, link, StringComparison.OrdinalIgnoreCase);
        Assert.False(RemovalPaths.RemovalPathIsSafe(link + @"\foreign.json", Root, Reparse));
        Assert.False(RemovalPaths.RemovalPathIsSafe(link, Root, Reparse));
        Assert.True(RemovalPaths.RemovalPathIsSafe(Root + @"\safe.json", Root, Reparse));
        // The item itself being a link is rejected too.
        Assert.False(RemovalPaths.RemovalPathIsSafe(Root + @"\Editor", Root, p => p.EndsWith(@"\Editor", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void EveryComponentMustStillExistWhenTheCallerSaysSo()
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Root, Root + @"\Contoso", Root + @"\Contoso\Editor" };
        Assert.True(RemovalPaths.RemovalPathIsSafe(Root + @"\Contoso\Editor", Root, null, present.Contains));
        present.Remove(Root + @"\Contoso");
        Assert.False(RemovalPaths.RemovalPathIsSafe(Root + @"\Contoso\Editor", Root, null, present.Contains));
        Assert.False(RemovalPaths.RemovalPathIsSafe(Root + @"\Missing", Root, null, present.Contains));
    }

    [Fact]
    public void AnyOfSeveralRootsWillDo()
    {
        string[] roots = [Root, @"C:\ProgramData"];
        Assert.True(RemovalPaths.RemovalPathIsSafe(@"C:\ProgramData\Editor", roots));
        Assert.False(RemovalPaths.RemovalPathIsSafe(@"C:\Program Files\Editor", roots));
        Assert.False(RemovalPaths.RemovalPathIsSafe(null, roots));
        Assert.False(RemovalPaths.RemovalPathIsSafe(@"C:\ProgramData\Editor", []));
        Assert.False(RemovalPaths.RemovalPathIsSafe(@"C:\ProgramData\Editor", [@"C:\ProgramData\.."]));
    }

    // MARK: Still safe at removal time

    private static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Root + @"\Editor", Root + @"\Other", @"C:\Program Files\Editor",
    };

    [Fact]
    public void AnItemMustStillBeWhatTheScanFound()
    {
        var stamp = new FileStamp(7, 42);
        var item = new Leftover(Root + @"\Editor", LeftoverCategory.Roaming, 5, Stamp: stamp);
        Assert.True(RemovalRun.RemovalIsStillSafe(item, stamp, Allowed, @"C:\Program Files\Editor", [Root]));
        // Replaced: same path, new identity.
        Assert.False(RemovalRun.RemovalIsStillSafe(item, new FileStamp(7, 43), Allowed, @"C:\Program Files\Editor", [Root]));
        Assert.False(RemovalRun.RemovalIsStillSafe(item, null, Allowed, @"C:\Program Files\Editor", [Root]));
        // Not a path the scan produced.
        Assert.False(RemovalRun.RemovalIsStillSafe(item with { Path = Root + @"\Else" }, stamp, Allowed, @"C:\Program Files\Editor", [Root]));
        // No target.
        Assert.False(RemovalRun.RemovalIsStillSafe(item, stamp, Allowed, null, [Root]));
        // A reparse point on the way.
        Assert.False(RemovalRun.RemovalIsStillSafe(item, stamp, Allowed, @"C:\Program Files\Editor", [Root], p => p.EndsWith("Editor")));
    }

    [Fact]
    public void TheProgramsOwnFolderNeedsNoRootButMayNotBeALink()
    {
        var stamp = new FileStamp(1, 2);
        var program = new Leftover(@"C:\Program Files\Editor", LeftoverCategory.App, 9, Stamp: stamp);
        Assert.True(RemovalRun.RemovalIsStillSafe(program, stamp, Allowed, @"c:\program files\editor\", [Root]));
        Assert.False(RemovalRun.RemovalIsStillSafe(program, stamp, Allowed, @"C:\Program Files\Editor", [Root], _ => true));
    }

    // MARK: isConfirmedAbsent

    [Theory]
    [InlineData(ProbeStatus.NotFound, true)]
    [InlineData(ProbeStatus.ParentNotFound, true)]
    [InlineData(ProbeStatus.Exists, false)]
    [InlineData(ProbeStatus.AccessDenied, false)]
    [InlineData(ProbeStatus.NotADirectory, false)]
    [InlineData(ProbeStatus.Error, false)]
    public void OnlyAClearNotThereIsAbsence(ProbeStatus status, bool absent)
    {
        Assert.Equal(absent, RemovalPaths.IsConfirmedAbsent(status));
        Assert.Equal(absent, RemovalPaths.IsConfirmedAbsent(@"C:\x", _ => status));
    }

    [Theory]
    [InlineData(0, ProbeStatus.Exists)]          // a path that still exists, a dangling link included
    [InlineData(2, ProbeStatus.NotFound)]        // a missing child under a readable parent
    [InlineData(3, ProbeStatus.ParentNotFound)]  // the item and its parent folder are both gone
    [InlineData(5, ProbeStatus.AccessDenied)]    // a file that became inaccessible remains a failure
    [InlineData(32, ProbeStatus.Exists)]         // a sharing violation: there, only busy
    [InlineData(33, ProbeStatus.Exists)]
    [InlineData(267, ProbeStatus.NotADirectory)] // a parent replaced by a regular file
    [InlineData(123, ProbeStatus.NotADirectory)]
    [InlineData(1921, ProbeStatus.Error)]        // a reparse point loop is an error, not confirmed absence
    [InlineData(1, ProbeStatus.Error)]
    public void AWin32ErrorMapsToWhatItProves(int error, ProbeStatus expected)
    {
        Assert.Equal(expected, RemovalPaths.ProbeFromWin32Error(error));
    }

    [Fact]
    public void LostAccessIsNeverSuccess()
    {
        Assert.False(RemovalPaths.IsConfirmedAbsent(RemovalPaths.ProbeFromWin32Error(5)));
        Assert.False(RemovalPaths.IsConfirmedAbsent(RemovalPaths.ProbeFromWin32Error(1921)));
        Assert.True(RemovalPaths.IsConfirmedAbsent(RemovalPaths.ProbeFromWin32Error(3)));
    }

    // MARK: Done state

    [Fact]
    public void ATickIsForAnEmptyHandedRemovalAndAWarningForSurvivors()
    {
        Assert.Equal(LeftoverPolicy.CheckGlyph, LeftoverPolicy.DoneSymbol(hasLeftovers: false));
        Assert.Equal(LeftoverPolicy.WarningGlyph, LeftoverPolicy.DoneSymbol(hasLeftovers: true));
        Assert.NotEqual(LeftoverPolicy.CheckGlyph, LeftoverPolicy.WarningGlyph);
        var clean = new UninstallDone(10, []);
        var dirty = new UninstallDone(10, [new Leftover(Root + @"\x")]);
        Assert.False(clean.HasLeftovers);
        Assert.Equal(LeftoverPolicy.CheckGlyph, clean.Symbol);
        Assert.True(dirty.HasLeftovers);
        Assert.Equal(LeftoverPolicy.WarningGlyph, dirty.Symbol);
    }

    [Theory]
    [InlineData(@"C:\ProgramData\Contoso\Editor", true)]
    [InlineData(@"C:\Program Files\Contoso\Editor", true)]
    [InlineData(@"C:\Program Files (x86)\Contoso\Editor", true)]
    [InlineData(@"C:\Windows\Temp\x", true)]
    [InlineData(@"HKLM\SOFTWARE\Contoso", true)]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Contoso", true)]
    [InlineData(@"C:\Users\tester\AppData\Roaming\Contoso", false)]
    [InlineData(@"HKCU\Software\Contoso", false)]
    public void OnlyMachineWideLocationsAreGatedByAdministratorRights(string path, bool needsAdministrator)
    {
        Assert.Equal(needsAdministrator, LeftoverPolicy.FailureNeedsAdministrator([path]));
    }

    [Fact]
    public void AFailureKeptBackForOwnershipNeverOffersElevation()
    {
        string[] paths = [@"C:\Users\tester\AppData\Roaming\A", @"C:\Users\tester\AppData\Local\B"];
        Assert.False(LeftoverPolicy.FailureNeedsAdministrator(paths));
        Assert.True(LeftoverPolicy.FailureNeedsAdministrator([.. paths, @"C:\ProgramData\C"]));
        Assert.False(LeftoverPolicy.FailureNeedsAdministrator([]));
        Assert.False(new UninstallDone(0, [new Leftover(paths[0])]).NeedsAdministrator);
        Assert.True(new UninstallDone(0, [new Leftover(@"C:\ProgramData\C")]).NeedsAdministrator);
    }
}
