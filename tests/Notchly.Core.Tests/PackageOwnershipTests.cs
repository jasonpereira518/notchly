// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the intent of upstream Tests/HomebrewOwnershipTests.swift with Windows data: a verified empty inventory permits ordinary
// removal, a same-named copy elsewhere stays independent, ambiguous ownership blocks both package and ordinary removal, a record
// that cannot be tied to the program is needs-verification rather than a guessed owner, an exact identity wins, and the verified
// package keeps a plain uninstall (no force, no purge). The process, concurrency and inventory-parsing checks of that file drive the
// macOS manager and brew JSON and are not ported.
using Notchly.Core.Packages;
using Xunit;

namespace Notchly.Core.Tests;

public class PackageOwnershipTests
{
    private const string CodeA = "{8F1A2B3C-0000-4000-8000-000000000001}";
    private const string CodeB = "{8F1A2B3C-0000-4000-8000-000000000002}";

    private static InstalledProgramFacts Program(string name = "Editor", string? publisher = "Vendor Inc.", string? code = null,
        string? family = null, string? location = null, string? version = "1.0") =>
        new(name, publisher, version, location, code, family);

    private static WingetInstalledRecord Record(string id = "Vendor.Editor", string name = "Editor", string? publisher = "Vendor",
        string? code = null, string? family = null, string? location = null, PackageSource source = PackageSource.Winget,
        string? version = "1.0") =>
        new(id, name, publisher, version, source, code, family, location);

    private static OwnershipDecision Decide(InstalledProgramFacts program, params WingetInstalledRecord[] records) =>
        PackageOwnership.Decide(program, records);

    // MARK: Exact identities

    [Fact]
    public void AProductCodeIsTheExactOwner()
    {
        var decision = Decide(Program(code: CodeA), Record(code: CodeA));
        Assert.Equal(OwnershipVerdict.Managed, decision.Verdict);
        Assert.Equal("Vendor.Editor", decision.PackageId);
        Assert.Equal(PackageSource.Winget, decision.Source);
        Assert.Equal(OwnershipEvidence.ProductCode, decision.Evidence);
        Assert.True(decision.IsManaged);
        Assert.False(decision.AllowsOrdinaryRemoval);
    }

    [Theory]
    [InlineData("{8f1a2b3c-0000-4000-8000-000000000001}")]
    [InlineData("8F1A2B3C-0000-4000-8000-000000000001")]
    [InlineData("  {8F1A2B3C-0000-4000-8000-000000000001}  ")]
    public void ProductCodesMatchWithoutBracesOrCase(string spelled) =>
        Assert.Equal(OwnershipVerdict.Managed, Decide(Program(code: spelled), Record(code: CodeA)).Verdict);

    [Fact]
    public void AnInstallerKeyThatIsNotAGuidAlsoMatches()
    {
        var decision = Decide(Program(code: "git_is1", name: "Anything"), Record(id: "Git.Git", name: "Git", code: "Git_is1"));
        Assert.Equal("Git.Git", decision.PackageId);
        Assert.Equal(OwnershipEvidence.ProductCode, decision.Evidence);
    }

    [Fact]
    public void ThePackageFamilyNameIsAnExactOwnerToo()
    {
        var decision = Decide(
            Program(name: "Calculator", publisher: null, family: "Microsoft.WindowsCalculator_8wekyb3d8bbwe"),
            Record(id: "9WZDNCRFHVN5", name: "Windows Calculator", publisher: "Microsoft", source: PackageSource.MsStore,
                family: "microsoft.windowscalculator_8WEKYB3D8BBWE"));
        Assert.Equal(OwnershipVerdict.Managed, decision.Verdict);
        Assert.Equal("9WZDNCRFHVN5", decision.PackageId);
        Assert.Equal(PackageSource.MsStore, decision.Source);
        Assert.Equal(OwnershipEvidence.PackageFamilyName, decision.Evidence);
    }

    [Fact]
    public void AnExactIdentityWinsEvenWhenTheNamesDiffer()
    {
        var decision = Decide(Program(name: "Totally Different Name", publisher: "Nobody", code: CodeA), Record(code: CodeA));
        Assert.Equal("Vendor.Editor", decision.PackageId);
    }

    [Fact]
    public void TheVersionNeverDecidesOwnership() =>
        Assert.True(Decide(Program(code: CodeA, version: "0.1"), Record(code: CodeA, version: "9.9")).IsManaged);

    [Fact]
    public void TwoDifferentOwnersOfOneProductCodeBlockEverything()
    {
        var decision = Decide(Program(code: CodeA), Record(id: "A.One", code: CodeA), Record(id: "B.Two", code: CodeA));
        Assert.Equal(OwnershipVerdict.Unverifiable, decision.Verdict);
        Assert.Equal(OwnershipEvidence.Ambiguous, decision.Evidence);
        Assert.Null(decision.PackageId);
        Assert.False(decision.IsManaged);
        Assert.False(decision.AllowsOrdinaryRemoval);
    }

    [Fact]
    public void TheSameIdListedTwiceIsOneOwner() =>
        Assert.True(Decide(Program(code: CodeA), Record(code: CodeA), Record(code: CodeA)).IsManaged);

    [Fact]
    public void TheSameIdInTwoSourcesIsAmbiguous()
    {
        var decision = Decide(Program(code: CodeA), Record(id: "9ABC", code: CodeA), Record(id: "9ABC", code: CodeA, source: PackageSource.MsStore));
        Assert.Equal(OwnershipVerdict.Unverifiable, decision.Verdict);
    }

    [Fact]
    public void TwoOwnersOfOneFamilyBlockEverything() =>
        Assert.Equal(OwnershipVerdict.Unverifiable,
            Decide(Program(family: "Fam_abc"), Record(id: "A.One", family: "Fam_abc"), Record(id: "B.Two", family: "fam_ABC")).Verdict);

    // MARK: Name and publisher

    [Fact]
    public void NameAndPublisherTogetherAreEnoughWithoutAnyIdentity()
    {
        var decision = Decide(Program(), Record());
        Assert.Equal(OwnershipVerdict.Managed, decision.Verdict);
        Assert.Equal(OwnershipEvidence.NameAndPublisher, decision.Evidence);
        Assert.Equal("Vendor.Editor", decision.PackageId);
    }

    [Fact]
    public void ADisplayNameWithItsVersionAndArchitectureStillMatches()
    {
        var decision = Decide(
            Program(name: "7-Zip 23.01 (x64)", publisher: "Igor Pavlov"),
            Record(id: "7zip.7zip", name: "7-Zip", publisher: "Igor Pavlov"));
        Assert.Equal("7zip.7zip", decision.PackageId);
    }

    [Fact]
    public void ACompanySuffixOnThePublisherDoesNotMatter() =>
        Assert.True(Decide(Program(publisher: "Mozilla Corporation", name: "Mozilla Firefox (x64 en-US)"),
            Record(id: "Mozilla.Firefox", name: "Mozilla Firefox", publisher: "Mozilla")).IsManaged);

    [Fact]
    public void ThePlusInAProgramNameIsPartOfIt()
    {
        Assert.Equal(OwnershipVerdict.Unmanaged,
            Decide(Program(name: "Notepad++", publisher: "Don Ho"), Record(id: "Microsoft.Notepad", name: "Notepad", publisher: "Don Ho")).Verdict);
        Assert.True(Decide(Program(name: "Notepad++", publisher: "Don Ho"),
            Record(id: "Notepad++.Notepad++", name: "Notepad++", publisher: "Don Ho")).IsManaged);
    }

    [Fact]
    public void ASameNamedProgramFromAnotherPublisherStaysIndependent()
    {
        var decision = Decide(Program(publisher: "Somebody Else"), Record(publisher: "Vendor"));
        Assert.Equal(OwnershipVerdict.Unmanaged, decision.Verdict);
        Assert.True(decision.AllowsOrdinaryRemoval);
        Assert.Null(decision.PackageId);
    }

    [Fact]
    public void ASimilarButDifferentNameIsNotAMatch() =>
        Assert.Equal(OwnershipVerdict.Unmanaged, Decide(Program(name: "Editor Pro"), Record(name: "Editor")).Verdict);

    [Fact]
    public void ANameWithoutAPublisherToCompareIsNeverGuessed()
    {
        var noRecordPublisher = Decide(Program(), Record(publisher: null));
        Assert.Equal(OwnershipVerdict.Unverifiable, noRecordPublisher.Verdict);
        Assert.Equal(OwnershipEvidence.WeakNameMatch, noRecordPublisher.Evidence);
        Assert.Equal(OwnershipVerdict.Unverifiable, Decide(Program(publisher: null), Record()).Verdict);
        Assert.Equal(OwnershipVerdict.Unverifiable, Decide(Program(publisher: "  "), Record()).Verdict);
        Assert.False(noRecordPublisher.AllowsOrdinaryRemoval);
    }

    [Fact]
    public void TwoRecordsThatBothMatchAreAmbiguous()
    {
        var decision = Decide(Program(), Record(id: "A.Editor"), Record(id: "B.Editor"));
        Assert.Equal(OwnershipVerdict.Unverifiable, decision.Verdict);
        Assert.Equal(OwnershipEvidence.Ambiguous, decision.Evidence);
    }

    [Fact]
    public void AMatchingRecordNextToAWeakOneIsStillTheOwner() =>
        Assert.Equal("A.Editor", Decide(Program(), Record(id: "A.Editor"), Record(id: "B.Editor", publisher: "Other")).PackageId);

    [Fact]
    public void AWeakRecordNextToADifferentPublisherIsUnverifiable() =>
        Assert.Equal(OwnershipVerdict.Unverifiable,
            Decide(Program(), Record(id: "A.Editor", publisher: "Other"), Record(id: "B.Editor", publisher: null)).Verdict);

    // MARK: A same-named copy elsewhere

    [Fact]
    public void ARecordWithAnotherProductCodeIsADifferentProgram()
    {
        var decision = Decide(Program(code: CodeA), Record(code: CodeB));
        Assert.Equal(OwnershipVerdict.Unmanaged, decision.Verdict);
    }

    [Fact]
    public void ARecordWithAnotherFamilyIsADifferentProgram() =>
        Assert.Equal(OwnershipVerdict.Unmanaged, Decide(Program(family: "A_abc"), Record(family: "B_abc")).Verdict);

    [Fact]
    public void ARecordInAnotherFolderIsADifferentProgram()
    {
        var decision = Decide(
            Program(location: @"C:\Users\test\Desktop\Editor"),
            Record(location: @"C:\Program Files\Editor"));
        Assert.Equal(OwnershipVerdict.Unmanaged, decision.Verdict);
    }

    [Fact]
    public void TheSameFolderWithSlashesAndCaseUnifiedStillMatches() =>
        Assert.True(Decide(Program(location: @"C:/Program Files/Editor/"), Record(location: @"c:\program files\editor")).IsManaged);

    [Fact]
    public void AnUnknownFolderOnEitherSideContradictsNothing()
    {
        Assert.True(Decide(Program(location: @"C:\Program Files\Editor"), Record()).IsManaged);
        Assert.True(Decide(Program(), Record(location: @"C:\Program Files\Editor")).IsManaged);
    }

    [Fact]
    public void ARecordThatLacksAnIdentityContradictsNothing() =>
        Assert.True(Decide(Program(code: CodeA, family: "Fam_abc"), Record()).IsManaged);

    [Fact]
    public void ACopyInTheWrongFolderDoesNotHideTheRealOwner()
    {
        var decision = Decide(
            Program(location: @"D:\Apps\Editor"),
            Record(id: "Copy.Editor", location: @"C:\Other\Editor"),
            Record(id: "Real.Editor", location: @"D:\Apps\Editor"));
        Assert.Equal("Real.Editor", decision.PackageId);
    }

    // MARK: Nothing to match

    [Fact]
    public void AVerifiedEmptyInventoryPermitsOrdinaryRemoval()
    {
        var decision = PackageOwnership.Decide(Program(code: CodeA), []);
        Assert.Equal(OwnershipVerdict.Unmanaged, decision.Verdict);
        Assert.True(decision.AllowsOrdinaryRemoval);
        Assert.False(decision.IsManaged);
    }

    [Fact]
    public void AProgramWithNoNameAndNoIdentityIsUnmanaged() =>
        Assert.Equal(OwnershipVerdict.Unmanaged, Decide(new InstalledProgramFacts(""), Record(name: "")).Verdict);

    [Theory]
    [InlineData(@"ARP\Machine\X64\{8F1A2B3C-0000-4000-8000-000000000001}")]
    [InlineData(@"ARP\User\X64\Editor_is1")]
    [InlineData(@"MSIX\Vendor.Editor_1.0.0.0_x64__abc123")]
    public void IdsOfProgramsWingetDoesNotManageNeverOwn(string id) =>
        Assert.Equal(OwnershipVerdict.Unmanaged, Decide(Program(code: CodeA), Record(id: id, code: CodeA)).Verdict);

    // MARK: A package to uninstall

    [Fact]
    public void AVerifiedPackageKeepsNormalUninstall()
    {
        var decision = Decide(Program(code: CodeA), Record(code: CodeA));
        var entry = new PackageEntry(decision.PackageId!, "Editor", Source: decision.Source!.Value);
        var command = PackageCommands.Uninstall(entry);
        Assert.Equal(["uninstall", "--id", "Vendor.Editor", "--exact", "--source", "winget"], command!.Arguments.Take(6).ToList());
        Assert.DoesNotContain("--force", command.Arguments);
        Assert.DoesNotContain("--purge", command.Arguments);
    }

    [Fact]
    public void FromBuildsARecordOfAListedEntry()
    {
        var entry = new PackageEntry("Git.Git", "Git", "The Git Community", "2.40", Source: PackageSource.Winget);
        var record = WingetInstalledRecord.From(entry, CodeA, "Fam_abc", @"C:\Git");
        Assert.Equal(new WingetInstalledRecord("Git.Git", "Git", "The Git Community", "2.40", PackageSource.Winget, CodeA, "Fam_abc", @"C:\Git"), record);
    }

    // MARK: Normalisation

    [Theory]
    [InlineData("7-Zip 23.01 (x64)", "7zip")]
    [InlineData("Mozilla Firefox (x64 en-US)", "mozillafirefox")]
    [InlineData("Git version 2.43.0", "git")]
    [InlineData("Microsoft\u00AE Office\u2122", "microsoftoffice")]
    [InlineData("Notepad++", "notepadplusplus")]
    [InlineData("C# Studio", "csharpstudio")]
    [InlineData("Visual Studio Code 1.85.2", "visualstudiocode")]
    [InlineData("App v2.0 64-bit", "app")]
    [InlineData("Python 3.12.1 (64-bit)", "python")]
    [InlineData("  Spaced   Out  ", "spacedout")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NamesNormaliseToWhatIdentifiesThem(string? name, string expected) =>
        Assert.Equal(expected, PackageOwnership.NormalizeName(name));

    [Theory]
    [InlineData("Mozilla Corporation", "mozilla")]
    [InlineData("Microsoft Corporation", "microsoft")]
    [InlineData("The Git Development Community", "gitdevelopmentcommunity")]
    [InlineData("Igor Pavlov", "igorpavlov")]
    [InlineData("Vendor, Inc.", "vendor")]
    [InlineData("Acme GmbH", "acme")]
    [InlineData("Co", "co")]
    [InlineData("Inc", "inc")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void PublishersLoseTheirCompanySuffix(string? publisher, string expected) =>
        Assert.Equal(expected, PackageOwnership.NormalizePublisher(publisher));

    [Theory]
    [InlineData("{ABC}", "ABC")]
    [InlineData("abc", "ABC")]
    [InlineData(" {abc} ", "ABC")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ProductCodesNormalise(string? code, string expected) => Assert.Equal(expected, PackageOwnership.NormalizeProductCode(code));

    [Theory]
    [InlineData(@"C:\Program Files\App\", @"c:\program files\app")]
    [InlineData("C:/Apps/App", @"c:\apps\app")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void LocationsNormalise(string? location, string expected) => Assert.Equal(expected, PackageOwnership.NormalizeLocation(location));

    // MARK: Identities hidden in unmanaged ids

    [Fact]
    public void AnArpIdCarriesTheRegistryKey()
    {
        Assert.Equal(("{8F1A2B3C-0000-4000-8000-000000000001}", null),
            PackageOwnership.IdentitiesInUnmanagedId(@"ARP\Machine\X64\{8F1A2B3C-0000-4000-8000-000000000001}"));
        Assert.Equal(("Git_is1", null), PackageOwnership.IdentitiesInUnmanagedId(@"ARP\User\X64\Git_is1"));
    }

    [Fact]
    public void AnMsixIdCarriesThePackageFamily() =>
        Assert.Equal((null, "Microsoft.WindowsCalculator_8wekyb3d8bbwe"),
            PackageOwnership.IdentitiesInUnmanagedId(@"MSIX\Microsoft.WindowsCalculator_11.2310.1.0_x64__8wekyb3d8bbwe"));

    [Theory]
    [InlineData("Git.Git")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(@"ARP\")]
    [InlineData(@"MSIX\NoDoubleUnderscore_1.0_x64")]
    [InlineData(@"MSIX\Name__")]
    public void OtherIdsCarryNoIdentity(string? id) => Assert.Null(PackageOwnership.IdentitiesInUnmanagedId(id));

    [Fact]
    public void AnUnmanagedIdsIdentitiesCanFeedADecision()
    {
        var identities = PackageOwnership.IdentitiesInUnmanagedId(@"ARP\Machine\X64\{8F1A2B3C-0000-4000-8000-000000000001}")!.Value;
        Assert.True(Decide(Program(code: identities.ProductCode), Record(code: CodeA)).IsManaged);
    }
}
