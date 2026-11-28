// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the leftover-matching sections of upstream Tests/AppManagementFeatureTests.swift (identity tokens, leftoverMatch,
// leftoverEntryMatches, ownerBundleID, containerMetadataMatches, leftoverHitRecords, searchFolders, sharedDataIsExclusive,
// exclusiveBundleIDs, nameWithoutTrailingVersion). Bundle ids, team prefixes and signed groups become the exact identifiers of a Windows
// program (MSI product code, package family name) and the publisher; display names stay name tokens. Numbers (token lengths 3, 4 and 5,
// the nesting depths 1 and 2) are upstream's.
using Notchly.Core.Uninstall;
using Xunit;
using static Notchly.Core.Tests.UninstallFixtures;

namespace Notchly.Core.Tests;

public class UninstallLeftoverMatchTests
{
    private static LeftoverMatch Match(string name, LeftoverIdentity? identity = null, bool crash = false) =>
        LeftoverMatching.Match(name, identity ?? EditorIdentity(), crash);

    private static DirEntry Dir(string name, params DirEntry[] children) => new(name, children);

    // MARK: Names

    [Fact]
    public void NamesLoseTheirDecorations()
    {
        Assert.Equal("Editor", UninstallNames.StrippedAppName("  Editor.exe "));
        Assert.Equal("Editor", UninstallNames.StrippedAppName("Editor (x64)"));
        Assert.Equal("Editor", UninstallNames.StrippedAppName("Editor x86"));
        Assert.Equal("Editor", UninstallNames.StrippedAppName("Editor Setup"));
        Assert.Equal("Editor", UninstallNames.StrippedAppName("Editor (64-bit) Setup"));
        Assert.Equal("Editor 7", UninstallNames.StrippedAppName("Editor 7 (x64) Installer"));
        Assert.Equal("Setup Factory", UninstallNames.StrippedAppName("Setup Factory"));
    }

    [Fact]
    public void ANormalizedTokenIsLettersAndDigitsOnly()
    {
        Assert.Equal("exampleapp2", UninstallNames.NormalizedToken("Example App 2"));
        Assert.Equal("exampleapp2", UninstallNames.NormalizedToken("exampleapp2"));
        Assert.Equal("notepad", UninstallNames.NormalizedToken("Notepad++ (x64)"));
        Assert.Equal("", UninstallNames.NormalizedToken("+-."));
    }

    [Fact]
    public void ATrailingVersionOrChannelIsDropped()
    {
        Assert.Equal("Example App", UninstallNames.NameWithoutTrailingVersion("Example App 2"));
        Assert.Equal("Example App", UninstallNames.NameWithoutTrailingVersion("Example App Nightly"));
        Assert.Equal("Example App", UninstallNames.NameWithoutTrailingVersion("Example App 2.14.1"));
        Assert.Equal("Example App", UninstallNames.NameWithoutTrailingVersion("Example App v3.0"));
        Assert.Equal("Example App", UninstallNames.NameWithoutTrailingVersion("Example App Developer Edition"));
        Assert.Equal("Example2", UninstallNames.NameWithoutTrailingVersion("Example2"));
    }

    [Fact]
    public void DisplayNamesDropEmptyAndPathLikeNames()
    {
        var names = UninstallNames.DisplayNames("Editor", "Editor Folder", "  ", "Pkg/Name");
        Assert.Equal(["Editor", "Editor Folder"], names);
        Assert.DoesNotContain(UninstallNames.DisplayNames("a$b", "..\\x", "C:\\x", null), n => n.Contains('$') || n.Contains(".."));
    }

    [Fact]
    public void GuidsAreRecognisedWithOrWithoutBraces()
    {
        Assert.True(UninstallNames.LooksLikeGuid(EditorCode));
        Assert.True(UninstallNames.LooksLikeGuid("11111111-2222-3333-4444-555555555555"));
        Assert.False(UninstallNames.LooksLikeGuid("Editor"));
        Assert.False(UninstallNames.LooksLikeGuid(null));
        Assert.Equal(UninstallNames.IdKey(EditorCode), UninstallNames.IdKey(EditorCode.ToUpperInvariant().Trim('{', '}')));
    }

    // MARK: Identity tokens

    [Fact]
    public void DisplayNamesBecomeMatchTokensAndRoleWordsDoNot()
    {
        var identity = EditorIdentity();
        Assert.Contains("editor", identity.NameTokens);
        Assert.DoesNotContain("helper", identity.NameTokens);
        var roles = LeftoverIdentity.Create(null, [], ["Helper", "Setup", "Windows", "Microsoft", "ab"]);
        Assert.Empty(roles.NameTokens);
    }

    [Fact]
    public void AVersionedNameYieldsTheNameWithAndWithoutItsVersion()
    {
        var identity = LeftoverIdentity.Create(null, [], ["Example App 2"]);
        Assert.Contains("exampleapp2", identity.NameTokens);
        Assert.Contains("exampleapp", identity.NameTokens);
    }

    [Fact]
    public void ThePackageFamilyNamesTheAppByItsLastComponent()
    {
        var identity = LeftoverIdentity.Create("x", ["Vendor.Browser_8wekyb3d8bbwe"], ["Vendor Browser"], ["vendor"], "Vendor.Browser_8wekyb3d8bbwe");
        Assert.Contains("browser", identity.NameTokens);
        Assert.Contains("vendorbrowser", identity.NameTokens);
        var tooShort = LeftoverIdentity.Create("x", [], [], [], "Vendor.GPU_8wekyb3d8bbwe");
        Assert.DoesNotContain("gpu", tooShort.NameTokens);
    }

    [Fact]
    public void AnIdentityIsBuiltFromAProgram()
    {
        var program = Desktop("Editor 7 (x64)", key: EditorCode, publisher: "Contoso Software, Inc.", code: EditorCode,
            location: @"C:\Program Files\Contoso Editor") with { PackageFamilyName = EditorFamily };
        var identity = LeftoverIdentity.Build(program);
        Assert.Contains(EditorCode, identity.ExactIds);
        Assert.Contains(EditorFamily, identity.ExactIds);
        Assert.Contains("editor7", identity.NameTokens);
        Assert.Contains("editor", identity.NameTokens);
        Assert.Contains("contosoeditor", identity.NameTokens);
        Assert.Contains("contoso", identity.VendorTokens);
        Assert.Equal(EditorCode, identity.PrimaryOwner);
    }

    [Fact]
    public void AGuidKeyIsAnExactIdAndAPlainKeyIsAName()
    {
        var guidKey = Desktop("Editor", key: "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}");
        Assert.Contains("{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", LeftoverIdentity.Build(guidKey).ExactIds);
        var plain = Desktop("Notepad Pro", key: "NotepadPro_is1");
        var identity = LeftoverIdentity.Build(plain);
        Assert.Empty(identity.ExactIds);
        Assert.Contains("notepadprois1", identity.NameTokens);
        Assert.Equal("NotepadPro_is1", identity.PrimaryOwner);
    }

    [Theory]
    [InlineData("Contoso Software, Inc.", "contoso")]
    [InlineData("Contoso Corporation", "contoso")]
    [InlineData("The Contoso Group LLC", "contoso")]
    [InlineData("Fabrikam GmbH", "fabrikam")]
    [InlineData("", null)]
    [InlineData("Inc.", null)]
    public void VendorTokensDropTheCorporateWords(string publisher, string? expected)
    {
        var tokens = LeftoverIdentity.VendorTokensOf(publisher);
        if (expected is null) Assert.Empty(tokens); else Assert.Equal([expected], tokens);
    }

    // MARK: leftoverMatch

    [Fact]
    public void ExactIdentifiersAreExactInAnyLetterCaseWithOrWithoutBraces()
    {
        Assert.Equal(LeftoverMatch.Exact, Match(EditorCode));
        Assert.Equal(LeftoverMatch.Exact, Match("11111111-2222-3333-4444-555555555555"));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorCode.ToUpperInvariant()));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorFamily));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorFamily.ToUpperInvariant()));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorCode + ".json"));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorFamily + ".LNK"));
    }

    [Fact]
    public void NamesAndPrefixesAreRelatedAndForeignIdentifiersAreNot()
    {
        Assert.Equal(LeftoverMatch.NameToken, Match("Editor"));
        Assert.Equal(LeftoverMatch.NameToken, Match("editor"));
        Assert.Equal(LeftoverMatch.NameToken, Match("Editor.lnk"));
        Assert.Equal(LeftoverMatch.NameToken, Match(EditorFamily + ".Extra"));
        Assert.Equal(LeftoverMatch.NameToken, Match("Editorial"));
        Assert.Equal(LeftoverMatch.None, Match("Google"));
        Assert.Equal(LeftoverMatch.None, Match("Contoso.Editor2_8wekyb3d8bbwe"));
        Assert.Equal(LeftoverMatch.None, Match("{99999999-2222-3333-4444-555555555555}"));
        Assert.Equal(LeftoverMatch.None, Match("Wrapper." + EditorFamily));
        Assert.Equal(LeftoverMatch.None, Match("Editor/Nested"));
        Assert.Equal(LeftoverMatch.None, Match(@"Editor\Nested"));
        Assert.Equal(LeftoverMatch.None, Match(".Editor"));
        Assert.Equal(LeftoverMatch.None, Match("..Editor"));
        Assert.Equal(LeftoverMatch.None, Match("Ed"));
    }

    [Fact]
    public void ALongTokenClaimsOnlyNamesThatStartWithIt()
    {
        var identity = LeftoverIdentity.Create(null, [], ["Examplesoft"]);
        Assert.Equal(LeftoverMatch.NameToken, Match("Examplesoft Tools", identity));
        Assert.Equal(LeftoverMatch.NameToken, Match("ExamplesoftCache", identity));
        // A dotted identifier is never claimed by a display-name fragment.
        Assert.Equal(LeftoverMatch.None, Match("Examplesoft.Other_8wekyb3d8bbwe", identity));
        var shortToken = LeftoverIdentity.Create(null, [], ["Edit"]);
        Assert.Equal(LeftoverMatch.None, Match("Editorial", shortToken));
    }

    [Fact]
    public void SensitiveRootsAcceptTechnicalOwnershipAndNeverADisplayName()
    {
        var technical = EditorIdentity().Technical();
        Assert.Equal(LeftoverMatch.None, Match("Editor", technical));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorFamily, technical));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorCode, technical));
    }

    [Fact]
    public void CrashDumpsMayUseTheNameAsAPrefixOnlyInTheirFolder()
    {
        Assert.True(LeftoverMatching.EntryMatches("Editor_2024-01-01-120000_PC.log", EditorIdentity(), crashReporter: true));
        Assert.False(LeftoverMatching.EntryMatches("Editor_2024-01-01-120000_PC.log", EditorIdentity(), crashReporter: false));
        Assert.True(LeftoverMatching.EntryMatches("Editor.exe.4242.dmp", EditorIdentity(), crashReporter: true));
        Assert.False(LeftoverMatching.EntryMatches("Editor.exe.4242.dmp", EditorIdentity(), crashReporter: false));
        Assert.Equal(LeftoverMatch.Exact, Match(EditorFamily + "_2024-01-01.dmp", crash: true));
    }

    [Fact]
    public void RoleWordsOfHelperProcessesAreNeverClaimed()
    {
        var identity = LeftoverIdentity.Create("Contoso.Chat_8wekyb3d8bbwe", ["Contoso.Chat_8wekyb3d8bbwe"], ["Chat App"], [], "Contoso.Chat_8wekyb3d8bbwe");
        Assert.DoesNotContain("renderer", identity.NameTokens);
        Assert.DoesNotContain("gpu", identity.NameTokens);
        Assert.Contains("chatapp", identity.NameTokens);
        Assert.Equal(LeftoverMatch.None, Match("renderer.log", identity));
    }

    [Fact]
    public void ASpaceOrTrailingVersionDoesNotHideALeftoverNamedAfterTheApp()
    {
        var identity = LeftoverIdentity.Create("{x}", [], ["Example App 2"]);
        Assert.Equal(LeftoverMatch.NameToken, Match("Example App", identity));
        Assert.True(LeftoverMatching.EntryMatches("ExampleApp2.json", identity));
    }

    [Fact]
    public void AVendorFolderIsClaimedOnlyWhenNoOtherProgramSharesIt()
    {
        var shared = EditorIdentity();
        Assert.Equal(LeftoverMatch.None, Match("Contoso", shared));
        var exclusive = shared with { ExclusiveVendorTokens = new HashSet<string> { "contoso" } };
        Assert.Equal(LeftoverMatch.VendorApp, Match("Contoso", exclusive));
        Assert.Equal(LeftoverMatch.VendorApp, Match("contoso", exclusive));
    }

    // MARK: Owner

    [Fact]
    public void TheMostSpecificIdentifierOwnsAnEntry()
    {
        var identity = EditorIdentity();
        Assert.Equal(EditorCode, LeftoverMatching.OwnerId(EditorCode + ".json", identity));
        Assert.Equal(EditorFamily, LeftoverMatching.OwnerId(EditorFamily, identity));
        // Only a name matched: the shortest identifier owns it.
        Assert.Equal(EditorFamily, LeftoverMatching.OwnerId("Editor", identity));
        Assert.Null(LeftoverMatching.OwnerId("Unrelated", identity));
    }

    [Fact]
    public void AProgramWithoutIdentifiersFallsBackToItsPrimaryOwner()
    {
        var identity = LeftoverIdentity.Build(Desktop("Notepad Pro", key: "NotepadPro_is1"));
        Assert.Equal("NotepadPro_is1", LeftoverMatching.OwnerId("Notepad Pro", identity));
        Assert.Null(LeftoverMatching.OwnerId("Other", identity));
    }

    [Fact]
    public void ContainerMetadataKeepsTheExactOwner()
    {
        var identity = EditorIdentity();
        Assert.Equal(LeftoverMatch.Exact, LeftoverMatching.ContainerMetadataMatches(EditorFamily, identity));
        Assert.Equal(LeftoverMatch.Exact, LeftoverMatching.ContainerMetadataMatches(EditorCode, identity));
        Assert.Equal(LeftoverMatch.Exact, LeftoverMatching.ContainerMetadataMatches("{11111111-2222-3333-4444-555555555555}.json", identity));
        Assert.Equal(LeftoverMatch.None, LeftoverMatching.ContainerMetadataMatches("Other.App_8wekyb3d8bbwe", identity));
    }

    [Fact]
    public void AnOwnerIdIsReadOutOfAnEntryName()
    {
        Assert.Equal("Contoso.Editor_8wekyb3d8bbwe", LeftoverMatching.OwnerIdCandidate("Contoso.Editor_8wekyb3d8bbwe.json"));
        Assert.Equal("{11111111-2222-3333-4444-555555555555}", LeftoverMatching.OwnerIdCandidate("{11111111-2222-3333-4444-555555555555}"));
        Assert.Null(LeftoverMatching.OwnerIdCandidate("Editor"));
        Assert.Null(LeftoverMatching.OwnerIdCandidate("1.57.0"));
        Assert.Null(LeftoverMatching.OwnerIdCandidate("notes.txt"));
    }

    // MARK: Hit records

    private static LeftoverIdentity BrowserIdentity() =>
        LeftoverIdentity.Create("Vendor.Browser_8wekyb3d8bbwe", ["Vendor.Browser_8wekyb3d8bbwe"], ["Vendor Browser"], ["vendor"], "Vendor.Browser_8wekyb3d8bbwe");

    private static List<DirEntry> BrowserListings() =>
    [
        Dir("Vendor", Dir("Browser"), Dir("Docs")),
        Dir("SuiteApp", Dir("logs")),
        Dir("Vendor.Browser_8wekyb3d8bbwe"),
    ];

    [Fact]
    public void ALeftoverNestedUnderAVendorFolderIsFoundWithoutTakingTheWholeVendorFolder()
    {
        var hits = LeftoverMatching.HitRecords(BrowserListings(), BrowserIdentity(), extraChildDepth: 1);
        Assert.Equal(["Vendor/Browser", "Vendor.Browser_8wekyb3d8bbwe"], hits.Select(h => h.Path));
        Assert.Equal(LeftoverMatch.VendorApp, hits[0].Confidence);
        Assert.Equal(LeftoverMatch.Exact, hits[1].Confidence);
    }

    [Fact]
    public void VendorNestingIsNotSearchedWhenTheFolderIsALeafLocation()
    {
        var hits = LeftoverMatching.HitRecords(BrowserListings(), BrowserIdentity(), extraChildDepth: 0);
        Assert.Equal(["Vendor.Browser_8wekyb3d8bbwe"], hits.Select(h => h.Path));
    }

    [Fact]
    public void AnExactChildWinsOverABroaderRelatedParent()
    {
        var hits = LeftoverMatching.HitRecords([Dir("Browser", Dir("Vendor.Browser_8wekyb3d8bbwe"))], BrowserIdentity(), 1);
        Assert.Equal(["Browser/Vendor.Browser_8wekyb3d8bbwe"], hits.Select(h => h.Path));
    }

    [Fact]
    public void AnEntrysOwnMetadataFindsAnEntryWhoseNameDoesNotIdentifyTheApp()
    {
        var hits = LeftoverMatching.HitRecords([new DirEntry("Folder1", null, "Vendor.Browser_8wekyb3d8bbwe")], BrowserIdentity(), 0);
        var hit = Assert.Single(hits);
        Assert.Equal(LeftoverMatch.Exact, hit.Confidence);
        Assert.Equal("Vendor.Browser_8wekyb3d8bbwe", hit.OwnerId);
    }

    [Fact]
    public void ARoamingFolderIsSearchedTwoLevelsForVendorMidAppNesting()
    {
        var hits = LeftoverMatching.HitRecords([Dir("Vendor", Dir("Mid", Dir("Editor")))], EditorIdentity(), extraChildDepth: 2);
        Assert.Equal(["Vendor/Mid/Editor"], hits.Select(h => h.Path));
        Assert.Equal(LeftoverMatch.NameToken, hits[0].Confidence);
    }

    [Fact]
    public void ARelatedParentWithNoMatchingChildIsTakenItself()
    {
        var hits = LeftoverMatching.HitRecords([Dir("Editor", Dir("cache"), Dir("logs"))], EditorIdentity(), 2);
        Assert.Equal(["Editor"], hits.Select(h => h.Path));
    }

    [Fact]
    public void AnUnrelatedTreeYieldsNothing()
    {
        Assert.Empty(LeftoverMatching.HitRecords([Dir("Google", Dir("Chrome", Dir("User Data")))], EditorIdentity(), 2));
    }

    // MARK: Candidates

    private static SearchFolder Folder(SearchFolderKind kind, params string[] unused) =>
        LeftoverSearch.SearchFolders(Env()).First(f => f.Kind == kind);

    [Fact]
    public void PackageDataAcceptsOnlyTheExactFamilyAndStartsChecked()
    {
        var folder = Folder(SearchFolderKind.PackageData);
        var listing = new DirListing(folder.Path, [Dir(EditorFamily), Dir("Editor"), Dir("Other.App_8wekyb3d8bbwe")]);
        var found = LeftoverMatching.CandidatesIn(folder, listing, EditorIdentity());
        var candidate = Assert.Single(found);
        Assert.Equal(folder.Path + @"\" + EditorFamily, candidate.Path);
        Assert.Equal(LeftoverCategory.PackageData, candidate.Category);
        Assert.Equal(EditorFamily, candidate.OwnerId);
        Assert.True(candidate.Include);
    }

    [Fact]
    public void PackageDataReadsTheOwnerMetadataOfFoldersWithOtherNames()
    {
        var folder = Folder(SearchFolderKind.PackageData);
        var listing = new DirListing(folder.Path, [new DirEntry("Folder1", null, EditorFamily), new DirEntry("Folder2", null, "Other.App_8wekyb3d8bbwe")]);
        var candidate = Assert.Single(LeftoverMatching.CandidatesIn(folder, listing, EditorIdentity()));
        Assert.EndsWith(@"\Folder1", candidate.Path);
        Assert.Equal(LeftoverMatch.Exact, candidate.Confidence);
        Assert.Equal(EditorFamily, candidate.OwnerId);
    }

    [Fact]
    public void NameMatchesStartUncheckedAndCarryTheProgramsPrimaryOwner()
    {
        var folder = Folder(SearchFolderKind.Roaming);
        var listing = new DirListing(folder.Path, [Dir("Contoso", Dir("Editor"), Dir("Reader")), Dir("Editor Backup")]);
        var found = LeftoverMatching.CandidatesIn(folder, listing, EditorIdentity());
        Assert.Equal([folder.Path + @"\Contoso\Editor", folder.Path + @"\Editor Backup"], found.Select(c => c.Path));
        Assert.All(found, c => { Assert.False(c.Include); Assert.Equal(EditorFamily, c.OwnerId); Assert.Equal(LeftoverCategory.Roaming, c.Category); });
        Assert.Equal(LeftoverMatch.VendorApp, found[0].Confidence);
    }

    [Fact]
    public void ARootThatRefusesNamesIgnoresNameMatches()
    {
        var folder = Folder(SearchFolderKind.Other);
        Assert.False(folder.AllowsNameMatches);
        var listing = new DirListing(folder.Path, [Dir("Editor"), Dir(EditorFamily)]);
        var found = LeftoverMatching.CandidatesIn(folder, listing, EditorIdentity());
        Assert.Equal([folder.Path + @"\" + EditorFamily], found.Select(c => c.Path));
    }

    [Fact]
    public void AProgramThatMayNotClaimSharedDataFindsNoLeftovers()
    {
        var known = KnownProgram.ExpandAll([Desktop("Editor", code: EditorCode), Desktop("Editor", key: "EditorCopy", code: EditorCode, location: @"D:\Portable\Editor")]);
        var restricted = EditorIdentity().RestrictToExclusive(@"C:\Program Files\Editor", known);
        Assert.Null(restricted.PrimaryOwner);
        Assert.Empty(restricted.ExactIds);
        var folder = Folder(SearchFolderKind.Roaming);
        var found = LeftoverMatching.CandidatesIn(folder, new DirListing(folder.Path, [Dir("Editor"), Dir(EditorFamily)]), restricted);
        Assert.Empty(found);
    }

    [Fact]
    public void AnEmptyListingYieldsNothing()
    {
        var folder = Folder(SearchFolderKind.Roaming);
        Assert.Empty(LeftoverMatching.CandidatesIn(folder, new DirListing(folder.Path, []), EditorIdentity()));
    }

    // MARK: Shared data

    private static KnownProgram K(string path, string id) => new(path, id);

    [Fact]
    public void SharedDataIsExclusiveOnlyWhenNoOtherCopyOwnsTheIdentifier()
    {
        const string id = "Contoso.Editor_8wekyb3d8bbwe";
        Assert.False(SharedData.IsExclusive(@"C:\Users\test\Downloads\Editor", id,
            [K(@"C:\Users\test\Downloads\Editor", id), K(@"C:\Program Files\Editor", id)]));
        Assert.True(SharedData.IsExclusive(@"C:\Program Files\Editor", id,
            [K(@"C:\Program Files\Editor", id), K(@"C:\Program Files\Other", "other")]));
    }

    [Fact]
    public void EmbeddedHelpersBelongToTheSelectedProgram()
    {
        Assert.True(SharedData.IsExclusive(@"C:\Program Files\Editor", "Contoso.Editor.Helper",
            [K(@"C:\Program Files\Editor\Helpers\Helper", "Contoso.Editor.Helper")]));
        // A sibling folder that merely starts with the same text is another program.
        Assert.False(SharedData.IsExclusive(@"C:\Program Files\Editor", "x", [K(@"C:\Program Files\Editor2", "X")]));
    }

    [Fact]
    public void IdsCompareWithoutCaseAndWithoutBraces()
    {
        Assert.False(SharedData.IsExclusive(@"C:\A", EditorCode, [K(@"C:\B", EditorCode.ToUpperInvariant().Trim('{', '}'))]));
    }

    [Fact]
    public void ExclusivityFiltersTheCandidates()
    {
        var candidates = new[] { "Contoso.Editor", "Contoso.Editor.Helper" };
        Assert.Equal(new HashSet<string>(candidates), SharedData.ExclusiveIds(candidates, @"C:\Program Files\Editor", []));
        Assert.Equal(new HashSet<string> { "Contoso.Editor" }, SharedData.ExclusiveIds(candidates, @"C:\Program Files\Editor",
            [K(@"C:\Program Files\Other", "Contoso.Editor.Helper")]));
    }

    [Fact]
    public void TheVendorIsExclusiveOnlyWhenNoOtherInstalledProgramHasIt()
    {
        var editor = Desktop("Editor", code: EditorCode);
        var sibling = Desktop("Reader", key: "Reader", location: @"C:\Program Files\Reader");
        var foreign = Desktop("Writer", key: "Writer", publisher: "Fabrikam", location: @"C:\Program Files\Writer");
        var identity = LeftoverIdentity.Build(editor);
        var withSibling = identity.RestrictToExclusive(editor.InstallLocation!, KnownProgram.ExpandAll([editor, sibling]));
        Assert.Empty(withSibling.ExclusiveVendors);
        Assert.Contains("contoso", withSibling.VendorTokens);
        var alone = identity.RestrictToExclusive(editor.InstallLocation!, KnownProgram.ExpandAll([editor, foreign]));
        Assert.Equal(new HashSet<string> { "contoso" }, alone.ExclusiveVendors);
        Assert.Equal(EditorCode, alone.PrimaryOwner);
    }

    [Fact]
    public void ProgramsWithoutAnInstallLocationAreKeptApartByTheirKey()
    {
        var a = Desktop("Editor", key: "Editor") with { InstallLocation = null };
        var b = Desktop("Editor", key: "Editor2") with { InstallLocation = null };
        var known = KnownProgram.ExpandAll([a, b]);
        var restricted = LeftoverIdentity.Build(a).RestrictToExclusive(a.IdentityKey!, known);
        // Both carry the same vendor, not the same primary owner.
        Assert.Equal("Editor", restricted.PrimaryOwner);
        Assert.Empty(restricted.ExclusiveVendors);
    }

    [Fact]
    public void ATrustedInstallRootIsAFolderBelowAProgramRoot()
    {
        var roots = new[] { @"C:\Program Files", @"C:\Users\test\AppData\Local\Programs" };
        Assert.True(SharedData.IsInTrustedInstallRoot(@"C:\Program Files\Editor", roots));
        Assert.True(SharedData.IsInTrustedInstallRoot(@"c:\program files\Editor\bin", roots));
        Assert.False(SharedData.IsInTrustedInstallRoot(@"C:\Users\test\Downloads\Editor", roots));
        Assert.False(SharedData.IsInTrustedInstallRoot(@"C:\Program Files", roots));
        Assert.False(SharedData.IsInTrustedInstallRoot(@"C:\Program Files (x86)\Editor", roots));
    }

    // MARK: Search folders

    [Fact]
    public void TheSearchCoversTheUserAndMachineDataLocationsAndNeverThePersonalFolders()
    {
        var folders = LeftoverSearch.SearchFolders(Env());
        SearchFolder Find(string path) => folders.First(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
        var roaming = Find(@"C:\Users\tester\AppData\Roaming");
        Assert.Equal(SearchFolderKind.Roaming, roaming.Kind);
        Assert.Equal(2, roaming.ExtraChildDepth);
        Assert.True(roaming.AllowsNameMatches);
        Assert.Equal(SearchFolderKind.Local, Find(@"C:\Users\tester\AppData\Local").Kind);
        Assert.Equal(SearchFolderKind.ProgramData, Find(@"C:\ProgramData").Kind);
        Assert.True(Find(@"C:\ProgramData").NeedsAdministrator);
        var packages = Find(@"C:\Users\tester\AppData\Local\Packages");
        Assert.True(packages.ReadsOwnerMetadata && packages.RequiresExactOwner && !packages.AllowsNameMatches);
        Assert.Equal(SearchFolderKind.PackageData, packages.Kind);
        Assert.True(Find(@"C:\Users\tester\AppData\Local\CrashDumps").CrashReporter);
        Assert.False(Find(@"C:\ProgramData\Package Cache").AllowsNameMatches);
        Assert.False(Find(@"C:\Users\tester\.config").AllowsNameMatches);
        Assert.Equal(SearchFolderKind.StartMenu, Find(@"C:\Users\tester\AppData\Roaming\Microsoft\Windows\Start Menu\Programs").Kind);
        Assert.Equal(SearchFolderKind.StartMenu, Find(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs").Kind);
        Assert.Equal(SearchFolderKind.Startup, Find(@"C:\Users\tester\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup").Kind);
        Assert.Equal(SearchFolderKind.Startup, Find(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Startup").Kind);
        Assert.DoesNotContain(folders, f => LeftoverSearch.IsPersonalFolderPath(f.Path));
    }

    [Fact]
    public void RegistryAndTaskNamesAreSearchedAsNamedEntries()
    {
        var folders = LeftoverSearch.SearchFolders(Env());
        var software = folders.First(f => f.Path == @"HKCU\Software");
        Assert.False(software.IsFileSystem);
        Assert.Equal(SearchFolderKind.Registry, software.Kind);
        Assert.Equal(1, software.ExtraChildDepth);
        Assert.Contains(folders, f => f.Path == @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run" && f.Kind == SearchFolderKind.Registry);
        Assert.Contains(folders, f => f.Kind == SearchFolderKind.Task && !f.IsFileSystem);
        Assert.All(folders.Where(f => f.Path.StartsWith("HKLM")), f => Assert.True(f.NeedsAdministrator));
    }

    [Fact]
    public void RemovalRootsAreOnlyTheFileSystemLocations()
    {
        var roots = LeftoverSearch.AllowedRoots(Env());
        Assert.DoesNotContain(roots, r => r.StartsWith("HKCU") || r.StartsWith("HKLM") || r == @"\");
        Assert.Contains(@"C:\Users\tester\AppData\Roaming", roots);
        Assert.All(roots, r => Assert.False(RemovalPaths.IsDriveOrShareRoot(r)));
    }

    [Fact]
    public void StartMenuLocationsCanBeGivenExplicitly()
    {
        var env = Env() with { StartMenuPrograms = @"D:\Menu\Programs", Startup = @"D:\Menu\Startup" };
        var paths = LeftoverSearch.SearchFolders(env).Select(f => f.Path).ToList();
        Assert.Contains(@"D:\Menu\Programs", paths);
        Assert.Contains(@"D:\Menu\Startup", paths);
    }

    [Theory]
    [InlineData(@"C:\Users\tester\Desktop\Editor", true)]
    [InlineData(@"C:\Users\tester\Documents\Editor\x", true)]
    [InlineData(@"C:\Users\tester\Downloads", true)]
    [InlineData(@"C:\Users\tester\Pictures\Editor", true)]
    [InlineData(@"C:\Users\tester\AppData\Roaming\Editor", false)]
    [InlineData(@"C:\ProgramData\Editor", false)]
    public void PersonalFoldersAreNeverSearched(string path, bool personal)
    {
        Assert.Equal(personal, LeftoverSearch.IsPersonalFolderPath(path));
    }

    // MARK: Policy

    [Fact]
    public void OnlyExactEvidenceStartsChecked()
    {
        Assert.True(LeftoverPolicy.StartsChecked(LeftoverMatch.Exact));
        Assert.False(LeftoverPolicy.StartsChecked(LeftoverMatch.VendorApp));
        Assert.False(LeftoverPolicy.StartsChecked(LeftoverMatch.NameToken));
        Assert.False(LeftoverPolicy.StartsChecked(LeftoverMatch.None));
        Assert.False(LeftoverPolicy.StartsChecked(LeftoverMatch.Exact, programAlreadyRemoved: true));
        Assert.True(LeftoverPolicy.StartsChecked(LeftoverMatch.Exact, programAlreadyRemoved: false));
        Assert.Contains("product code", LeftoverPolicy.Rule);
    }

    [Fact]
    public void LeftoverCategoriesFollowTheSearchKinds()
    {
        Assert.Equal(LeftoverCategory.PackageData, LeftoverCategories.For(SearchFolderKind.PackageData));
        Assert.Equal(LeftoverCategory.Other, LeftoverCategories.For(SearchFolderKind.Other));
        Assert.Equal(0, LeftoverCategories.SortRank(LeftoverCategory.App));
        Assert.True(LeftoverCategories.SortRank(LeftoverCategory.Roaming) < LeftoverCategories.SortRank(LeftoverCategory.Task));
        foreach (var kind in Enum.GetValues<SearchFolderKind>())
            Assert.NotEqual(LeftoverCategory.App, LeftoverCategories.For(kind));
    }
}
