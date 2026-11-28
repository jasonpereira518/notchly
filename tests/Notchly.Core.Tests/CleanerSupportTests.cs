// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the ownership and eligibility checks of upstream Tests/AppManagementFeatureTests.swift (the CleanerSupport sections: protected
// owners, entry-name mapping, vendor namespace, direct children, GUID detection, launch plist rules) and Tests/CleanerEligibilityTests.swift
// (the screenshot rules and the orphaned startup item case). Bundle identifiers became package family names ("Publisher.Name_8wekyb3d8bbwe");
// the upstream numbers and shapes of each check are kept.
using Notchly.Core.Cleaner;
using Xunit;

namespace Notchly.Core.Tests;

public class CleanerSupportTests
{
    private const string Pub = "abc123def4567";
    private static string Family(string name) => name + "_" + Pub;
    private static IReadOnlySet<string> Installed(params string[] ids) => new HashSet<string>(ids);

    // MARK: Package family names (looksLikeBundleID)

    [Theory]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe")]
    [InlineData("Contoso.Editor_abc123def4567")]
    [InlineData("7EE7776C.LinkedInforWindows_w1wdnht996qgy")]
    [InlineData("Notepad_8wekyb3d8bbwe")]
    [InlineData("A-B.C_8wekyb3d8bbwe")]
    [InlineData("Contoso.Editor_ABC123DEF4567")]
    public void FamilyNamesAreRecognized(string name) => Assert.True(CleanerSupport.LooksLikePackageFamilyName(name));

    [Theory]
    [InlineData("VendorFolder")]
    [InlineData("Editor")]
    [InlineData("com.vendor.editor")]
    [InlineData("Foo_abc")]
    [InlineData("Contoso..Editor_8wekyb3d8bbwe")]
    [InlineData(".Contoso_8wekyb3d8bbwe")]
    [InlineData("Contoso._8wekyb3d8bbwe")]
    [InlineData("Contoso.Edi tor_8wekyb3d8bbwe")]
    [InlineData("1.57.0_8wekyb3d8bbwe")]
    [InlineData("Contoso.Edítor_8wekyb3d8bbwe")]
    [InlineData("Contoso.Editor_8wekyb3d8bbwi")]
    [InlineData("Contoso.Editor_8wekyb3d8bbw")]
    [InlineData("Contoso.Editor_8wekyb3d8bbwes")]
    [InlineData("ab_8wekyb3d8bbwe")]
    [InlineData("")]
    public void PlainNamesEmptyPartsAndOddCharactersNeverMatchByName(string name) =>
        Assert.False(CleanerSupport.LooksLikePackageFamilyName(name));

    [Fact]
    public void AnOverlongPackageNameIsNotAFamilyName()
    {
        Assert.False(CleanerSupport.LooksLikePackageFamilyName(new string('a', 51) + "_8wekyb3d8bbwe"));
        Assert.True(CleanerSupport.LooksLikePackageFamilyName(new string('a', 50) + "_8wekyb3d8bbwe"));
        Assert.False(CleanerSupport.LooksLikePackageFamilyName(null));
    }

    [Fact]
    public void TheNameAndPublisherAreTakenApart()
    {
        Assert.Equal("Contoso.Editor", CleanerSupport.PackageNameOf(Family("Contoso.Editor")));
        Assert.Equal(Pub, CleanerSupport.PublisherIdOf(Family("Contoso.Editor")));
        Assert.Equal("abc123def4567", CleanerSupport.PublisherIdOf("Contoso.Editor_ABC123DEF4567"));
        Assert.Null(CleanerSupport.PackageNameOf("Plain"));
        Assert.Null(CleanerSupport.PublisherIdOf("Plain"));
    }

    // MARK: Protected owners (isProtectedBundleID)

    [Theory]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe")]
    [InlineData("Contoso.App_8wekyb3d8bbwe")]
    [InlineData("Contoso.Shell_cw5n1h2txyewy")]
    [InlineData("Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy")]
    [InlineData("Microsoft Edge")]
    [InlineData("microsoft")]
    [InlineData("MICROSOFT EDGE")]
    [InlineData("Windows.Photos")]
    [InlineData("Notchly")]
    [InlineData("Notchly.Utils")]
    [InlineData("io.notchly.app")]
    [InlineData("Islet")]
    [InlineData("Google Update")]
    [InlineData("GoogleUpdateTaskMachineCore")]
    [InlineData("Squirrel.Windows")]
    [InlineData("SquirrelTemp")]
    [InlineData("Crashpad")]
    [InlineData("Sentry.Native")]
    [InlineData("SENTRY.NATIVE")]
    [InlineData("io.sentry.Native")]
    [InlineData("NVIDIA Corporation")]
    [InlineData("Intel Driver Updater")]
    [InlineData("Realtek HD Audio")]
    public void SystemDomainsThisAppAndSharedInfrastructureCanNeverBeJunkOwners(string owner) =>
        Assert.True(CleanerSupport.IsProtectedOwner(owner));

    [Theory]
    [InlineData("Contoso.Editor_abc123def4567")]
    [InlineData("Sentrybox.App")]
    [InlineData("Microsoftware.Thing")]
    [InlineData("Amdocs.Tool")]
    [InlineData("Intelligent.Notes")]
    [InlineData("Windowsill.App")]
    [InlineData("SquirrelFan.Tool")]
    [InlineData("Segmentfault.Reader")]
    [InlineData("Amplitudestudios.Humankind")]
    [InlineData("Dotnetfoundation.Tool")]
    [InlineData("Contoso.Windowsomething")]
    [InlineData("")]
    public void AnotherVendorWhoseNameMerelyStartsLikeASharedDomainIsAnOrdinaryApp(string owner) =>
        Assert.False(CleanerSupport.IsProtectedOwner(owner));

    [Fact]
    public void EverySharedInfrastructurePrefixIsItselfProtected()
    {
        Assert.NotEmpty(CleanerSupport.SharedInfrastructurePrefixes);
        Assert.All(CleanerSupport.SharedInfrastructurePrefixes, p => Assert.True(CleanerSupport.IsProtectedOwner(p), p));
    }

    [Fact]
    public void ANullOwnerIsNotProtected() => Assert.False(CleanerSupport.IsProtectedOwner(null));

    // MARK: Ownership (isOwned, sharesVendorNamespace)

    [Theory]
    [InlineData("Contoso.Editor_abc123def4567", true)]
    [InlineData("contoso.editor_abc123def4567", true)]
    [InlineData("Contoso.Editor.Helper_abc123def4567", true)]
    [InlineData("Contoso_abc123def4567", true)]
    [InlineData("Contoso.Editor_zzzzzzzzzzzzz", true)]
    [InlineData("Contoso.EditorPro_abc123def4567", false)]
    [InlineData("Contoso.Edit_abc123def4567", false)]
    [InlineData("Fabrikam.Editor_abc123def4567", false)]
    [InlineData("", false)]
    public void AnInstalledPackageOwnsItsFamilyInEitherDirectionOnADotBoundary(string candidate, bool owned) =>
        Assert.Equal(owned, CleanerSupport.IsOwned(candidate, new[] { Family("Contoso.Editor") }));

    [Fact]
    public void InstalledNamesWithoutAPublisherOwnToo()
    {
        Assert.True(CleanerSupport.IsOwned(Family("Contoso.Editor"), new[] { "contoso.editor" }));
        Assert.False(CleanerSupport.IsOwned(Family("Contoso.Editor"), Array.Empty<string>()));
    }

    [Fact]
    public void AVendorsUpdatersAreOwnedWhileAnyAppOfThatVendorIsInstalled()
    {
        Assert.True(CleanerSupport.SharesVendorNamespace(Family("Contoso.Updater"), new[] { Family("Contoso.Editor") }));
        Assert.True(CleanerSupport.SharesVendorNamespace(Family("Publisher.Agent"), new[] { Family("Publisher.Browser") }));
    }

    [Fact]
    public void TheSamePublisherIdCountsAsTheSameVendor()
    {
        Assert.True(CleanerSupport.SharesVendorNamespace(Family("Alpha.Tool"), new[] { Family("Beta.Thing") }));
        Assert.False(CleanerSupport.SharesVendorNamespace("Alpha.Tool_zzzzzzzzzzzzz", new[] { Family("Beta.Thing") }));
    }

    [Fact]
    public void DifferentVendorsNeverOwnEachOther()
    {
        Assert.False(CleanerSupport.SharesVendorNamespace("Contoso.Editor_zzzzzzzzzzzzz", new[] { Family("Publisher.Browser") }));
        Assert.False(CleanerSupport.SharesVendorNamespace(Family("Contoso.Editor"), Array.Empty<string>()));
    }

    [Fact]
    public void ASingleWordNameHasNoVendorNamespaceOfItsOwn()
    {
        Assert.False(CleanerSupport.SharesVendorNamespace("Notepad_zzzzzzzzzzzzz", new[] { "Other.Thing_yyyyyyyyyyyyy" }));
        Assert.True(CleanerSupport.SharesVendorNamespace("Notepad_zzzzzzzzzzzzz", new[] { "Other_zzzzzzzzzzzzz" }));
    }

    [Fact]
    public void ALivingOwnerIsAFamilyMatchOrASharedVendor()
    {
        var installed = Installed(Family("Contoso.Editor"));
        Assert.True(CleanerSupport.HasLivingOwner(Family("Contoso.Editor.Helper"), installed));
        Assert.True(CleanerSupport.HasLivingOwner(Family("Contoso.Updater"), installed));
        Assert.False(CleanerSupport.HasLivingOwner("Fabrikam.Tool_zzzzzzzzzzzzz", installed));
    }

    // MARK: Entry names (bundleIDCandidate)

    [Theory]
    [InlineData("Contoso.Gone_abc123def4567", "Contoso.Gone_abc123def4567")]
    [InlineData("  Contoso.Gone_abc123def4567  ", "Contoso.Gone_abc123def4567")]
    [InlineData("Contoso.Dictionary_abc123def4567", "Contoso.Dictionary_abc123def4567")]
    [InlineData("Io.App_abc123def4567", "Io.App_abc123def4567")]
    [InlineData("Contoso.V2.Editor_abc123def4567", "Contoso.V2.Editor_abc123def4567")]
    public void AFamilyNamedFolderNamesItsOwner(string entry, string owner) =>
        Assert.Equal(owner, CleanerSupport.OwnerCandidate(entry));

    [Theory]
    [InlineData("app-0.0.409")]
    [InlineData("0.0.409")]
    [InlineData("1.57.0")]
    [InlineData("MCXTools.log")]
    [InlineData("install.LOG")]
    [InlineData("PlainVendorFolder")]
    [InlineData(".hidden_8wekyb3d8bbwe")]
    [InlineData("Contoso.Gone_abc123def4567.plist")]
    [InlineData("Contoso.B787EFF9-B8E2-5296-96AF-DF9D3CD3AC4F_abc123def4567")]
    [InlineData("1527c705-839a-4832-9118-54d4bd6a0c89_cw5n1h2txyewy")]
    [InlineData("")]
    public void VersionDirectoriesPlainNamesAndGuidsNeverBecomeOwnershipEvidence(string entry) =>
        Assert.Null(CleanerSupport.OwnerCandidate(entry));

    [Fact]
    public void ANullEntryNamesNoOwner() => Assert.Null(CleanerSupport.OwnerCandidate(null));

    [Fact]
    public void ADottedNameWithAGuidIsNotAttributable()
    {
        Assert.False(CleanerSupport.IsAttributableOwner("Contoso.B787EFF9-B8E2-5296-96AF-DF9D3CD3AC4F_abc123def4567"));
        Assert.True(CleanerSupport.IsAttributableOwner(Family("Contoso.Editor")));
        Assert.False(CleanerSupport.IsAttributableOwner("Contoso"));
        Assert.False(CleanerSupport.IsAttributableOwner(""));
    }

    [Fact]
    public void TheGuidDetectorMatchesDashedGuidsAndNothingElse()
    {
        Assert.True(CleanerSupport.ContainsGuidComponent("x.B787EFF9-B8E2-5296-96AF-DF9D3CD3AC4F"));
        Assert.True(CleanerSupport.ContainsGuidComponent("b787eff9-b8e2-5296-96af-df9d3cd3ac4f"));
        Assert.False(CleanerSupport.ContainsGuidComponent("Contoso.Editor"));
        Assert.False(CleanerSupport.ContainsGuidComponent("B787EFF9-B8E2-5296-96AF-DF9D3CD3AC4"));
        Assert.False(CleanerSupport.ContainsGuidComponent("B787EFF9B8E2529696AFDF9D3CD3AC4F"));
        Assert.False(CleanerSupport.ContainsGuidComponent("G787EFF9-B8E2-5296-96AF-DF9D3CD3AC4F"));
        Assert.False(CleanerSupport.ContainsGuidComponent(""));
        Assert.False(CleanerSupport.ContainsGuidComponent(null));
    }

    // MARK: Leftover decisions

    [Fact]
    public void AnUnownedFamilyIsALeftoverCandidate()
    {
        var decision = CleanerSupport.EvaluateLeftover(Family("Contoso.Gone"), Installed());
        Assert.Equal(LeftoverVerdict.Candidate, decision.Verdict);
        Assert.Equal(Family("Contoso.Gone"), decision.Owner);
        Assert.True(decision.IsOffered);
    }

    [Fact]
    public void AnInstalledOwnerOrSiblingProtectsTheFolder()
    {
        Assert.Equal(LeftoverVerdict.Owned, CleanerSupport.EvaluateLeftover(Family("Contoso.Gone"), Installed(Family("Contoso.Gone"))).Verdict);
        Assert.Equal(LeftoverVerdict.Owned, CleanerSupport.EvaluateLeftover(Family("Contoso.Gone"), Installed(Family("Contoso.Editor"))).Verdict);
        Assert.Equal(LeftoverVerdict.Owned, CleanerSupport.EvaluateLeftover(Family("Contoso.Gone"), Installed("contoso.gone")).Verdict);
    }

    [Theory]
    [InlineData("Microsoft.Foo_8wekyb3d8bbwe")]
    [InlineData("Contoso.Gone_8wekyb3d8bbwe")]
    [InlineData("Notchly.App_abc123def4567")]
    [InlineData("Sentry.Native_abc123def4567")]
    public void ProtectedOwnersAreNeverOffered(string entry)
    {
        var decision = CleanerSupport.EvaluateLeftover(entry, Installed());
        Assert.Equal(LeftoverVerdict.Protected, decision.Verdict);
        Assert.False(decision.IsOffered);
    }

    [Theory]
    [InlineData(".hidden")]
    [InlineData("PlainFolder")]
    [InlineData("AC")]
    [InlineData("")]
    public void NamesThatMapToNoPackageAreNotCandidates(string entry) =>
        Assert.Equal(LeftoverVerdict.NotACandidate, CleanerSupport.EvaluateLeftover(entry, Installed()).Verdict);

    // MARK: Direct children and paths

    [Fact]
    public void TheGeneralCleanerAcceptsOnlyDirectChildrenOfEachLeftoverRoot()
    {
        var root = @"C:\Users\tester\AppData\Local\Packages";
        Assert.True(CleanerPaths.IsDirectChild(root + @"\Contoso.Editor_abc123def4567", root));
        Assert.True(CleanerPaths.IsDirectChild("c:/users/TESTER/appdata/local/packages/x", root + @"\"));
        Assert.False(CleanerPaths.IsDirectChild(root + @"\vendor\app-0.0.409", root));
        Assert.False(CleanerPaths.IsDirectChild(root, root));
        Assert.False(CleanerPaths.IsDirectChild(@"C:\Users\tester\AppData\Local\Other\x", root));
    }

    [Theory]
    [InlineData(@"C:\Users\tester\x", 3)]
    [InlineData(@"C:\Users\tester", 2)]
    [InlineData(@"C:\", 0)]
    [InlineData(@"\\server\share\a", 3)]
    public void DepthCountsNamesBelowTheDrive(string path, int depth) => Assert.Equal(depth, CleanerPaths.Depth(path));

    [Theory]
    [InlineData("C:/a//b/", @"C:\a\b")]
    [InlineData("C:", @"C:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\srv\share\", @"\\srv\share")]
    [InlineData("  ", "")]
    public void PathsAreNormalized(string raw, string expected) => Assert.Equal(expected, CleanerPaths.Normalize(raw));

    // MARK: Startup commands (executablePaths(inLaunchPlist:))

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --silent", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Program Files\\App\\app.exe --silent", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\a.exe", "C:\\Tools\\a.exe")]
    [InlineData("C:\\Tools\\RUN.CMD /x", "C:\\Tools\\RUN.CMD")]
    [InlineData("\\\\server\\share\\x.exe -a", "\\\\server\\share\\x.exe")]
    [InlineData("\"C:\\Unterminated\\app.exe", "C:\\Unterminated\\app.exe")]
    [InlineData("C:\\NoExt\\program --flag", "C:\\NoExt\\program")]
    public void AnAbsoluteProgramIsFoundInACommandLine(string command, string expected) =>
        Assert.Equal(expected, CleanerSupport.ExecutablePathInCommand(command));

    [Theory]
    [InlineData("rundll32.exe shell32.dll,Foo")]
    [InlineData("cmd /c start x")]
    [InlineData("app.exe")]
    [InlineData("%LOCALAPPDATA%\\App\\app.exe")]
    [InlineData("\"%ProgramFiles%\\a.exe\" -x")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ABareCommandOrUnresolvedVariableSaysNothingAboutAnAppBeingGone(string? command) =>
        Assert.Null(CleanerSupport.ExecutablePathInCommand(command));

    [Fact]
    public void SeveralCommandsGiveTheirProgramsInOrderWithoutRepeats()
    {
        var paths = CleanerSupport.ExecutablePathsInCommands(
            ["\"C:\\A\\a.exe\" -x", "cmd /c y", "c:\\a\\A.EXE", "D:\\b.exe", null]);
        Assert.Equal(["C:\\A\\a.exe", "D:\\b.exe"], paths);
    }

    // MARK: Orphaned startup items (launchPlistIsRemovableOrphan)

    private static StartupItemFacts Item(string name, bool ownerKnown = false, params StartupExecutableFact[] executables) =>
        new(name, executables.Select(e => "\"" + e.Path + "\"").ToList(), executables, ownerKnown);

    private static StartupExecutableFact Gone(string path = @"C:\Gone\app.exe") => new(path, false);
    private static StartupExecutableFact There(string path = @"C:\There\app.exe") => new(path, true);

    [Fact]
    public void AnItemWhoseEveryProgramIsGoneAndWhoseNameHasNoOwnerIsAnOrphan()
    {
        var facts = Item("Contoso Sync", false, Gone(), Gone(@"C:\Gone\helper.exe"));
        Assert.Equal(StartupItemVerdict.RemovableOrphan, StartupItemRules.Decide(facts));
        Assert.True(StartupItemRules.IsRemovableOrphan(facts));
    }

    [Fact]
    public void OneProgramStillThereKeepsTheItem()
    {
        Assert.Equal(StartupItemVerdict.ExecutablePresent, StartupItemRules.Decide(Item("Contoso Sync", false, Gone(), There())));
    }

    [Fact]
    public void AMissingProgramOnAnUnavailableDriveIsInconclusiveAndKeepsTheItem()
    {
        var facts = Item("Contoso Sync", false, new StartupExecutableFact(@"E:\Tools\app.exe", false, VolumeAvailable: false));
        Assert.Equal(StartupItemVerdict.ExecutablePresent, StartupItemRules.Decide(facts));
    }

    [Fact]
    public void AnItemThatNamesNoProgramIsUndecidable()
    {
        Assert.Equal(StartupItemVerdict.NoExecutable, StartupItemRules.Decide(Item("Contoso Sync")));
    }

    [Theory]
    [InlineData("Microsoft Teams")]
    [InlineData("Microsoft.Edge")]
    [InlineData("Notchly")]
    [InlineData("Google Update")]
    public void ProtectedNamesAreNeverRemovableOrphans(string name) =>
        Assert.Equal(StartupItemVerdict.Protected, StartupItemRules.Decide(Item(name, false, Gone())));

    [Fact]
    public void OnlyANameThatStandsForTheOwnerIsProtectedNotOneThatMerelyStartsLikeIt() =>
        Assert.Equal(StartupItemVerdict.RemovableOrphan, StartupItemRules.Decide(Item("Microsoftware Sync", false, Gone())));

    [Fact]
    public void AMissingProgramUnderTheWindowsFolderIsSystemStateAndStaysUntouched()
    {
        Assert.Equal(StartupItemVerdict.Protected,
            StartupItemRules.Decide(Item("Contoso Sync", false, Gone(@"C:\Windows\System32\gone.exe"))));
    }

    [Fact]
    public void ALivingOwnerKeepsAnItemWhoseBinaryMerelyMoved()
    {
        Assert.Equal(StartupItemVerdict.LivingOwner, StartupItemRules.Decide(Item("Contoso Sync", true, Gone())));
        var installed = Installed(Family("Contoso.Editor"));
        Assert.Equal(StartupItemVerdict.LivingOwner, StartupItemRules.Decide(Item("Contoso.Updater", false, Gone()), installed));
        Assert.Equal(StartupItemVerdict.LivingOwner, StartupItemRules.Decide(Item("contoso.editor", false, Gone()), installed));
        Assert.Equal(StartupItemVerdict.RemovableOrphan, StartupItemRules.Decide(Item("Fabrikam.Sync", false, Gone()), installed));
    }

    [Fact]
    public void AnUnnamedItemWithOnlyMissingProgramsIsStillAnOrphan()
    {
        Assert.Equal(StartupItemVerdict.RemovableOrphan, StartupItemRules.Decide(Item("", false, Gone()), Installed("x.y")));
    }

    // MARK: Screenshots (runScreenshotRules)

    private const string Home = @"C:\Users\someone";

    [Theory]
    [InlineData(null, @"C:\Users\someone\Pictures\Screenshots")]
    [InlineData("  ", @"C:\Users\someone\Pictures\Screenshots")]
    [InlineData("~\\Documents\\Shots", @"C:\Users\someone\Documents\Shots")]
    [InlineData("~/Documents/Shots", @"C:\Users\someone\Documents\Shots")]
    [InlineData("~", @"C:\Users\someone")]
    [InlineData("%USERPROFILE%\\Pictures\\S", @"C:\Users\someone\Pictures\S")]
    [InlineData("%userprofile%/Pictures/S", @"C:\Users\someone\Pictures\S")]
    [InlineData("D:\\Work\\Shots", @"D:\Work\Shots")]
    [InlineData("\\\\nas\\share\\shots", @"\\nas\share\shots")]
    [InlineData("relative", @"C:\Users\someone\Pictures\Screenshots")]
    public void TheScreenshotFolderFollowsTheSettingAndFallsBackToPicturesScreenshots(string? location, string expected) =>
        Assert.Equal(expected, CleanerSupport.ScreenshotFolder(location, Home));

    [Fact]
    public void AProfileWithATrailingSeparatorDoesNotDoubleIt() =>
        Assert.Equal(@"C:\Users\someone\Pictures\Screenshots", CleanerSupport.ScreenshotFolder(null, @"C:\Users\someone\"));

    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTime Taken = new(2026, 9, 21, 14, 33, 20, DateTimeKind.Unspecified);

    [Theory]
    [InlineData("Screenshot 2026-09-21 143320.png")]
    [InlineData("Screenshot 2026-09-21 143320.PNG")]
    [InlineData("Screenshot 2026-09-21 143320")]
    [InlineData("Screenshot 2026-09-21_143320.png")]
    [InlineData("Captura de Tela 2026-09-21 143320 (2).png")]
    [InlineData("Capture d\u2019\u00E9cran 2026-09-21 143320.png")]
    [InlineData("Screenshot (12).png")]
    [InlineData("Screenshot (1).jpg")]
    public void ACaptureKeepingItsDefaultNameIsStillADefaultScreenshot(string name) =>
        Assert.True(CleanerSupport.ScreenshotKeepsDefaultName(name, Taken, Utc));

    [Theory]
    [InlineData("button spacing.png")]
    [InlineData("Screenshot 2026-03-01 090000.png")]
    [InlineData("button spacing 2026-09-21.png")]
    [InlineData("Screenshot 2026-09-21 143320 copy.png")]
    [InlineData("Screenshot 2026-09-21 143320 ui.png")]
    [InlineData("Screenshot 2026-09-21 143320 ok.png")]
    [InlineData("Screenshot 2026-09-21 143320 !.png")]
    [InlineData("Screenshot 2026-09-21 143320 \U0001F525.png")]
    [InlineData("Screenshot 2026-09-21 143320 \u200B.png")]
    [InlineData("Screenshot 2026-09-21 143320\u200B.png")]
    [InlineData("Screenshot 2026-09-21 253320.png")]
    [InlineData("Screenshot 2026-09-21 146120.png")]
    [InlineData("Screenshot 2026-09-21 143360.png")]
    [InlineData("Screenshot 2026-09-21 14.33.20.png")]
    [InlineData("Screenshot (x).png")]
    [InlineData("My Screenshot (12).png")]
    [InlineData("Screenshot (12) copy.png")]
    public void ARenamedCaptureIsNoLongerADefaultScreenshot(string name) =>
        Assert.False(CleanerSupport.ScreenshotKeepsDefaultName(name, Taken, Utc));

    [Fact]
    public void ACreationTimeInUtcIsReadInTheZoneOfTheName()
    {
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var created = new DateTime(2026, 9, 22, 1, 0, 0, DateTimeKind.Utc); // 21:00 on the 21st in New York
        Assert.True(CleanerSupport.ScreenshotKeepsDefaultName("Screenshot 2026-09-21 210000.png", created, eastern));
        Assert.False(CleanerSupport.ScreenshotKeepsDefaultName("Screenshot 2026-09-21 210000.png", created, Utc));
        Assert.True(CleanerSupport.ScreenshotKeepsDefaultName("Screenshot 2026-09-22 010000.png", created, Utc));
    }

    [Fact]
    public void TheCopyIndexIsDroppedOnlyAtTheEnd()
    {
        Assert.Equal("a", CleanerSupport.StrippingCaptureCopyIndex("a (2)"));
        Assert.Equal("a", CleanerSupport.StrippingCaptureCopyIndex("a(12)"));
        Assert.Equal("a (2) b", CleanerSupport.StrippingCaptureCopyIndex("a (2) b"));
    }

    [Fact]
    public void AScreenshotIsForgottenOnlyAfterTheChosenDaysWithoutBeingOpened()
    {
        var taken = new DateTime(2026, 9, 21, 14, 13, 20);
        var now = taken.AddDays(31);
        Assert.True(CleanerSupport.IsForgottenScreenshot(taken, taken, null, now, 30));
        Assert.False(CleanerSupport.IsForgottenScreenshot(taken, taken, now.AddDays(-1), now, 30));
        Assert.False(CleanerSupport.IsForgottenScreenshot(taken, null, null, now, 60));
        Assert.False(CleanerSupport.IsForgottenScreenshot(taken, null, null, now, 0));
        Assert.False(CleanerSupport.IsForgottenScreenshot(taken, null, null, now, -5));
    }

    [Fact]
    public void ThirtyDaysToTheSecondIsForgottenAndOneSecondLessIsNot()
    {
        var taken = new DateTime(2026, 9, 21, 14, 13, 20);
        Assert.True(CleanerSupport.IsForgottenScreenshot(taken, null, null, taken.AddDays(30), 30));
        Assert.False(CleanerSupport.IsForgottenScreenshot(taken, null, null, taken.AddDays(30).AddSeconds(-1), 30));
        Assert.False(CleanerSupport.IsForgottenScreenshot(taken, taken.AddDays(10), null, taken.AddDays(30), 30));
        Assert.True(CleanerSupport.IsForgottenScreenshot(taken, taken.AddDays(10), null, taken.AddDays(40), 30));
    }
}
