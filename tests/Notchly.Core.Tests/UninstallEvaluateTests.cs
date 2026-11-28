// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the selection and refusal sections of upstream Tests/AppManagementFeatureTests.swift (verifiedBundleID, selection(for:),
// each refusal's rule, the refusal messages, acceptedApplicationIDs, the wrapper and Info.plist identity checks) over InstalledProgram
// facts. Bundle identifiers and Info.plist inodes become program names, package families and registry key identity.
using Notchly.Core.Uninstall;
using Xunit;
using static Notchly.Core.Tests.UninstallFixtures;

namespace Notchly.Core.Tests;

public class UninstallEvaluateTests
{
    private static Refusal? Why(InstalledProgram program, UninstallContext? context = null) => UninstallPolicy.RefusalFor(program, context);

    // MARK: Accepted

    [Fact]
    public void AClassicProgramIsAcceptedWithItsKeyAsIdentity()
    {
        var program = Desktop("Editor", ticks: 4242);
        var selection = UninstallPolicy.SelectionFor(program);
        Assert.NotNull(selection);
        Assert.Equal(program, selection.Program);
        Assert.Equal(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Editor", selection.Identity.Key);
        Assert.Equal(4242, selection.Identity.Stamp);
    }

    [Fact]
    public void ARegistryKeyPathNamesTheHive()
    {
        Assert.StartsWith(@"HKCU\SOFTWARE\Microsoft\", Desktop("A", hive: ProgramRegistryHive.CurrentUser).RegistryKeyPath);
        Assert.Contains(@"WOW6432Node", Desktop("A", hive: ProgramRegistryHive.LocalMachine32).RegistryKeyPath);
        Assert.Null(Desktop("A", hive: ProgramRegistryHive.None).RegistryKeyPath);
        Assert.Null(Packaged().RegistryKeyPath);
    }

    [Fact]
    public void APackagedAppIsAcceptedByItsPackageFullNameWithoutACommand()
    {
        var program = Packaged();
        var selection = UninstallPolicy.SelectionFor(program);
        Assert.NotNull(selection);
        Assert.Equal(program.PackageFullName, selection.Identity.Key);
        Assert.Equal(0, selection.Identity.Stamp);
    }

    [Fact]
    public void AQuietUninstallStringAloneIsACommand()
    {
        var program = Desktop("Editor") with { UninstallCommand = null, QuietUninstallCommand = "msiexec /x {GUID} /qn" };
        Assert.True(program.HasUninstallCommand);
        Assert.Null(Why(program));
    }

    [Fact]
    public void ThirdPartyNamesAreEligible()
    {
        foreach (var name in new[] { "Editor", "Contoso Editor 7", "Notepad++", "7-Zip", "Humankind" })
            Assert.Null(Why(Desktop(name)));
    }

    // MARK: Each refusal names its rule

    [Fact]
    public void NoCommandIsRefusedAsNoUninstallCommand()
    {
        var program = Desktop("Editor") with { UninstallCommand = null, QuietUninstallCommand = "  " };
        Assert.Equal(Refusal.NoUninstallCommand, Why(program));
        Assert.Null(UninstallPolicy.SelectionFor(program));
    }

    [Theory]
    [InlineData("SystemComponent")]
    [InlineData("Framework")]
    [InlineData("NonRemovable")]
    public void FlaggedSystemEntriesAreWindowsComponents(string flag)
    {
        var program = flag switch
        {
            "SystemComponent" => Desktop("Editor") with { IsSystemComponent = true },
            "Framework" => Packaged() with { IsFramework = true },
            _ => Desktop("Editor") with { IsNonRemovable = true },
        };
        Assert.Equal(Refusal.WindowsComponent, Why(program));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\Tool")]
    [InlineData(@"c:\windows\Tool")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\")]
    [InlineData(@"C:/Windows/SysWOW64/Tool/")]
    public void AnythingUnderTheWindowsFolderIsAWindowsComponent(string location)
    {
        Assert.Equal(Refusal.WindowsComponent, Why(Desktop("Editor", location: location)));
    }

    [Theory]
    [InlineData(@"C:\WindowsApps\Tool")]
    [InlineData(@"C:\Windows Tools\Tool")]
    [InlineData(@"C:\Program Files\Windows Tool")]
    [InlineData(@"D:\Windows\Tool")]
    public void AFolderThatMerelyLooksLikeTheWindowsFolderIsNot(string location)
    {
        Assert.Null(Why(Desktop("Editor", location: location)));
    }

    [Fact]
    public void TheWindowsFolderComesFromTheContext()
    {
        var program = Desktop("Editor", location: @"D:\Win\System32\Tool");
        Assert.Null(Why(program));
        Assert.Equal(Refusal.WindowsComponent, Why(program, new UninstallContext(WindowsDirectory: @"D:\Win")));
    }

    [Theory]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.38.33135")]
    [InlineData("Microsoft Visual C++ 2008 Redistributable - x86 9.0.30729.6161")]
    [InlineData("Microsoft .NET Runtime - 8.0.4 (x64)")]
    [InlineData("Microsoft Windows Desktop Runtime - 8.0.4 (x64)")]
    [InlineData("Microsoft ASP.NET Core 8.0.4 - Shared Framework (x64)")]
    [InlineData("Microsoft Edge WebView2 Runtime")]
    [InlineData("NVIDIA Graphics Driver 552.12")]
    [InlineData("NVIDIA PhysX System Software 9.23.1019")]
    [InlineData("AMD Software")]
    [InlineData("Intel(R) Wireless Bluetooth(R)")]
    [InlineData("Realtek High Definition Audio Driver")]
    [InlineData("Microsoft Update Health Tools")]
    public void SharedRuntimesAndDriversAreRefused(string name)
    {
        Assert.Equal(Refusal.SharedRuntime, Why(Desktop(name)));
    }

    [Theory]
    [InlineData("Microsoft.VCLibs.140.00_8wekyb3d8bbwe")]
    [InlineData("Microsoft.UI.Xaml.2.8_8wekyb3d8bbwe")]
    [InlineData("Microsoft.WindowsAppRuntime.1.5_8wekyb3d8bbwe")]
    [InlineData("MicrosoftCorporationII.WinAppRuntime.Main.1.5_8wekyb3d8bbwe")]
    public void FrameworkPackagesAreSharedRuntimes(string family)
    {
        Assert.Equal(Refusal.SharedRuntime, Why(Packaged("Runtime", family)));
    }

    [Fact]
    public void ADriverFromAHardwareVendorIsProtectedEvenOffTheNameList()
    {
        var program = Desktop("Touchpad Driver 3.1", publisher: "Realtek Semiconductor Corp.");
        Assert.Equal(Refusal.SharedRuntime, Why(program));
        Assert.Null(Why(Desktop("Touchpad Driver 3.1", publisher: "Contoso")));
    }

    [Fact]
    public void ThePatternListIsConfigurable()
    {
        var custom = new UninstallContext(Protected: new ProtectedProgramPatterns([@"^Contoso Runtime"], ["Contoso.Runtime"]));
        Assert.Equal(Refusal.SharedRuntime, Why(Desktop("Contoso Runtime 3"), custom));
        Assert.Equal(Refusal.SharedRuntime, Why(Packaged("Anything", "Contoso.Runtime.3_abc123abc123a"), custom));
        // The built-in list is replaced, not added to.
        Assert.Null(Why(Desktop("Microsoft .NET Runtime - 8.0.4"), custom));
    }

    [Fact]
    public void LookalikeNamesAreOrdinaryPrograms()
    {
        Assert.Null(Why(Desktop("Visual Notes")));
        Assert.Null(Why(Desktop("NVIDIA Fan Tuner Pro Deluxe Edition").WithPublisher("Hobbyist")));
        Assert.Null(Why(Desktop("Edge Cases")));
        Assert.Null(Why(Desktop("Microsoft Edge Tools Extra")));
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("kb")]
    public void UpdatesAndAddOnsAreRefusedAsUpdateEntries(string kind)
    {
        var program = kind == "parent"
            ? Desktop("Editor Language Pack") with { ParentKeyName = "Editor" }
            : Desktop("Update for Microsoft Office 2016 (KB4011226) 32-Bit Edition");
        Assert.Equal(Refusal.UpdateEntry, Why(program));
    }

    [Fact]
    public void NotchlyItselfIsRefusedByNameKeyFamilyCodeOrFolder()
    {
        Assert.Equal(Refusal.ThisApp, Why(Desktop("Notchly")));
        Assert.Equal(Refusal.ThisApp, Why(Desktop("notchly  ")));
        Assert.Equal(Refusal.ThisApp, Why(Desktop("Something", key: "Notchly")));
        Assert.Equal(Refusal.ThisApp, Why(Packaged("Any", "Notchly.App_abc123abc123a")));
        var context = new UninstallContext(ThisApp: new ThisAppIdentity(
            new HashSet<string>(), new HashSet<string> { "{AAAAAAAA-0000-0000-0000-000000000001}" }, [], new HashSet<string>(), @"C:\Tools\Mine"));
        Assert.Equal(Refusal.ThisApp, Why(Desktop("Other", code: "{aaaaaaaa-0000-0000-0000-000000000001}"), context));
        Assert.Equal(Refusal.ThisApp, Why(Desktop("Other", location: @"C:\Tools\Mine\"), context));
        Assert.Null(Why(Desktop("Other", location: @"C:\Tools\Mine2"), context));
    }

    [Fact]
    public void AReparsePointInstallLocationIsALink()
    {
        var context = new UninstallContext(IsReparsePoint: path => path == @"D:\Linked\Editor");
        Assert.Equal(Refusal.Link, Why(Desktop("Editor", location: @"D:\Linked\Editor"), context));
        Assert.Null(Why(Desktop("Editor", location: @"D:\Real\Editor"), context));
    }

    [Theory]
    [InlineData("nameless")]
    [InlineData("packagedNoFullName")]
    [InlineData("noKey")]
    public void AnEntryThatSaysNothingIsUnidentified(string kind)
    {
        var program = kind switch
        {
            "nameless" => Desktop("Editor") with { DisplayName = "  " },
            "packagedNoFullName" => Packaged() with { PackageFullName = null },
            _ => Desktop("Editor") with { SubKeyName = null },
        };
        Assert.Equal(Refusal.Unidentified, Why(program));
    }

    [Fact]
    public void TheOrderOfTheChecksIsUpstreams()
    {
        // Nothing to run comes before an update, an update before "unidentified", Windows before a shared runtime, this app before it,
        // a shared runtime before a link.
        var update = Desktop("Hotfix (KB123456)");
        Assert.Equal(Refusal.NoUninstallCommand, Why(update with { UninstallCommand = null }));
        Assert.Equal(Refusal.UpdateEntry, Why(update with { DisplayName = "  ", ParentKeyName = "X" }));
        var runtime = Desktop("Microsoft .NET Runtime - 8.0.4");
        Assert.Equal(Refusal.WindowsComponent, Why(runtime with { IsSystemComponent = true }));
        Assert.Equal(Refusal.SharedRuntime, Why(runtime, new UninstallContext(IsReparsePoint: _ => true)));
        Assert.Equal(Refusal.ThisApp, Why(Desktop("Notchly") with { IsFramework = false }, new UninstallContext(IsReparsePoint: _ => true)));
        Assert.Equal(Refusal.Link, Why(Desktop("Editor"), new UninstallContext(IsReparsePoint: _ => true)));
    }

    // MARK: Messages

    [Fact]
    public void EveryRefusalReadsAsASentenceThatNamesTheProgram()
    {
        var named = new[] { Refusal.WindowsComponent, Refusal.SharedRuntime, Refusal.UpdateEntry, Refusal.Link, Refusal.Unidentified };
        foreach (var refusal in named)
            Assert.Contains("Editor 7", new RefusedProgram("Editor 7", refusal).Message());
        Assert.Contains("Advanced", new RefusedProgram("Editor 7", Refusal.ThisApp).Message());
        Assert.Contains("Settings", new RefusedProgram("Editor 7", Refusal.ThisApp).Message("Settings"));
        Assert.False(string.IsNullOrEmpty(new RefusedProgram("Editor 7", Refusal.NoUninstallCommand).Message()));
        Assert.False(string.IsNullOrEmpty(new RefusedProgram("Editor 7", Refusal.UnverifiedRecycleBinMove).Message()));
        Assert.DoesNotContain("Editor 7", new RefusedProgram("Editor 7", Refusal.UnverifiedRecycleBinMove).Message());
    }

    [Fact]
    public void ARefusedProgramIsNamedLikeTheDropZoneSaysIt()
    {
        Assert.Equal("Editor", UninstallPolicy.Refused(Desktop("Editor"), Refusal.Link).Name);
        var unnamed = Desktop("Editor") with { DisplayName = null, SubKeyName = "Key7" };
        Assert.Equal("Key7", unnamed.ShownName);
    }

    // MARK: Lists

    [Fact]
    public void OnlyAcceptedProgramsAreOfferedAndListed()
    {
        var editor = Desktop("Editor");
        var apple = Desktop("Microsoft .NET Runtime - 8.0.4");
        var bare = Desktop("Bare") with { UninstallCommand = null };
        var flat = Desktop("Flat") with { SubKeyName = null };
        var system = Desktop("Hidden") with { IsSystemComponent = true };
        var packaged = Packaged();
        var listed = new[] { editor, apple, bare, flat, system, packaged };
        Assert.Equal([editor, packaged], UninstallPolicy.Offered(listed));
        Assert.Equal(new HashSet<string> { editor.Id, packaged.Id }, UninstallPolicy.AcceptedProgramIds(listed));
    }

    // MARK: Staying selected

    [Fact]
    public void ASelectionStaysCurrentOnlyWhileItsEntryIsTheOneThatWasVerified()
    {
        var program = Desktop("Editor", code: EditorCode, ticks: 10);
        var selection = UninstallPolicy.SelectionFor(program)!;
        Assert.True(selection.IsCurrent(Lookup(program)));
        Assert.False(selection.IsCurrent(Lookup()));
        // A key rewritten in place (same contents, new write time) is a replaced entry.
        Assert.False(selection.IsCurrent(Lookup(program with { RegistryLastWriteTicks = 11 })));
        // A different program that now sits under the same key.
        Assert.False(selection.IsCurrent(Lookup(program with { DisplayName = "Other" })));
        Assert.False(selection.IsCurrent(Lookup(program with { ProductCode = "{99999999-2222-3333-4444-555555555555}" })));
    }

    [Fact]
    public void APackagedSelectionIsProvedByItsFullNameAndFamily()
    {
        var program = Packaged();
        var selection = UninstallPolicy.SelectionFor(program)!;
        Assert.True(selection.IsCurrent(Lookup(program)));
        Assert.False(selection.IsCurrent(Lookup(program with { PackageFamilyName = "Other.Family_abc123abc123a" })));
    }

    [Fact]
    public void ASelectionIsComparedByValue()
    {
        var a = UninstallPolicy.SelectionFor(Desktop("Editor"))!;
        var b = UninstallPolicy.SelectionFor(Desktop("Editor"))!;
        Assert.Equal(a, b);
        Assert.NotEqual(a, UninstallPolicy.SelectionFor(Desktop("Editor", ticks: 5))!);
    }

    // MARK: Small types

    [Fact]
    public void AResultIsEitherAValueOrAReason()
    {
        var ok = Result<int, Refusal>.Success(7);
        Assert.True(ok.IsSuccess);
        Assert.Equal(7, ok.Value);
        Assert.Equal(7, ok.ValueOrDefault);
        Assert.Throws<InvalidOperationException>(() => ok.Error);
        var failed = Result<int, Refusal>.Failure(Refusal.Link);
        Assert.False(failed.IsSuccess);
        Assert.Equal(Refusal.Link, failed.Error);
        Assert.Equal(0, failed.ValueOrDefault);
        Assert.Throws<InvalidOperationException>(() => failed.Value);
    }

    [Fact]
    public void AScanCancellationOnlyEverGoesOneWay()
    {
        var cancellation = new ScanCancellation();
        Assert.False(cancellation.IsCancelled);
        cancellation.Cancel();
        cancellation.Cancel();
        Assert.True(cancellation.IsCancelled);
    }

    [Fact]
    public void ANameFallsBackToTheKeyThenTheId()
    {
        Assert.Equal("Editor", Desktop("Editor").ShownName);
        Assert.Equal("Key", (Desktop("Editor") with { DisplayName = null, SubKeyName = "Key" }).ShownName);
        Assert.Equal("Id", (Desktop("Editor") with { DisplayName = " ", SubKeyName = null, Id = "Id" }).ShownName);
    }
}

internal static class UninstallTestExtensions
{
    public static InstalledProgram WithPublisher(this InstalledProgram program, string publisher) => program with { Publisher = publisher };
}
