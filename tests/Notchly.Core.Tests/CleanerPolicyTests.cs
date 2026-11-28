// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the policy checks of upstream Tests/AppManagementFeatureTests.swift (precheckCacheEntry, isExcludedCacheEntry, the category
// ids, precheckDeviceBackups and precheckScreenshots, developerJunkPaths) with Windows names: Homebrew, com.apple.*, com.spotify.client
// and ms-playwright became npm-cache, Microsoft packages, Spotify and ms-playwright; the developer paths are the Windows toolchains'.
using Notchly.Core.Cleaner;
using Notchly.Core.Settings;
using Xunit;

namespace Notchly.Core.Tests;

public class CleanerPolicyTests
{
    [Fact]
    public void TheCategoriesKeepUpstreamsStableIds()
    {
        Assert.Equal(0, (int)CleanerCategory.Leftovers);
        Assert.Equal(1, (int)CleanerCategory.StartupItems);
        Assert.Equal(2, (int)CleanerCategory.Caches);
        Assert.Equal(3, (int)CleanerCategory.Logs);
        Assert.Equal(4, (int)CleanerCategory.Developer);
        Assert.Equal(5, (int)CleanerCategory.RecycleBin);
        Assert.Equal(6, (int)CleanerCategory.DeviceBackups);
        Assert.Equal(7, (int)CleanerCategory.Screenshots);
        Assert.Equal(8, CleanerCategories.All.Count);
        Assert.Equal(Enumerable.Range(0, 8), CleanerCategories.All.Select(c => (int)c));
    }

    [Fact]
    public void OnlyTheEvidenceBackedGroupsStartChecked()
    {
        Assert.False(CleanerPolicy.PrecheckLeftovers);
        Assert.True(CleanerPolicy.PrecheckStartupItems);
        Assert.True(CleanerPolicy.PrecheckLogs);
        Assert.True(CleanerPolicy.PrecheckDeveloper);
        Assert.False(CleanerPolicy.PrecheckDeviceBackups);
        Assert.False(CleanerPolicy.PrecheckScreenshots);
    }

    [Fact]
    public void TheScreenshotAgesKeepUpstreamsChoicesAndDefault()
    {
        Assert.Equal(new[] { 7, 14, 30, 60, 90 }, CleanerPolicy.ScreenshotAgeChoices);
        Assert.Equal(30, CleanerPolicy.DefaultScreenshotAgeDays);
        Assert.Contains(CleanerPolicy.DefaultScreenshotAgeDays, CleanerPolicy.ScreenshotAgeChoices);
        var store = SettingsStore.InMemory();
        store.RegisterDefaults(Defaults.Registered);
        Assert.Equal(CleanerPolicy.DefaultScreenshotAgeDays, store.GetInt(DefaultsKey.CleanerScreenshotAgeDays));
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(int.MinValue, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(30, 30)]
    [InlineData(3650, 3650)]
    [InlineData(3651, 3650)]
    [InlineData(int.MaxValue, 3650)]
    public void TheScreenshotAgeIsSanitizedToZeroThroughTenYears(int raw, int expected) =>
        Assert.Equal(expected, CleanerPolicy.SanitizedScreenshotAgeDays(raw));

    // MARK: Hidden cache entries (isExcludedCacheEntry)

    [Theory]
    [InlineData("Notchly")]
    [InlineData("notchly-cache")]
    [InlineData("NOTCHLY")]
    [InlineData("Islet")]
    [InlineData("OneDrive")]
    [InlineData("Dropbox")]
    [InlineData("GoogleDriveFS")]
    [InlineData("Google Drive")]
    [InlineData("iCloudDrive")]
    [InlineData("CredentialStore")]
    [InlineData("MyVault")]
    [InlineData("WindowsCredentialVault")]
    [InlineData("KeyStore")]
    [InlineData("Passwords")]
    [InlineData("TokenBroker")]
    [InlineData("FontCache")]
    [InlineData("Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy")]
    [InlineData("Spotify")]
    [InlineData("SPOTIFY")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0")]
    [InlineData("FabFilter")]
    [InlineData("Native Instruments")]
    [InlineData("iLok")]
    [InlineData("")]
    [InlineData("  ")]
    public void CachesThatBreakThingsOrHoldSecretsAreNeverOffered(string name) =>
        Assert.True(CleanerPolicy.IsExcludedCacheEntry(name));

    [Theory]
    [InlineData("Contoso.Editor_abc123def4567")]
    [InlineData("ms-playwright")]
    [InlineData("npm-cache")]
    [InlineData("pip")]
    [InlineData("PlainVendorFolder")]
    [InlineData("Microsoft.Todos_8wekyb3d8bbwe")]
    public void OrdinaryAndDownloadableSensitiveCachesRemainAvailableForReview(string name) =>
        Assert.False(CleanerPolicy.IsExcludedCacheEntry(name));

    [Fact]
    public void ANullNameIsExcluded() => Assert.True(CleanerPolicy.IsExcludedCacheEntry(null));

    // MARK: Pre-checked cache entries (precheckCacheEntry)

    [Theory]
    [InlineData("npm-cache")]
    [InlineData("NPM-CACHE")]
    [InlineData("pip")]
    [InlineData("Yarn")]
    [InlineData("node-gyp")]
    [InlineData("electron")]
    [InlineData("Cypress")]
    [InlineData("typescript")]
    [InlineData("puppeteer")]
    [InlineData("http-cache")]
    [InlineData("v3-cache")]
    [InlineData("gradle")]
    [InlineData("Contoso.Editor_abc123def4567")]
    public void DownloadCachesAndThirdPartyPackageCachesStartChecked(string name) =>
        Assert.True(CleanerPolicy.PrecheckCacheEntry(name));

    [Theory]
    [InlineData("PlainVendorFolder")]
    [InlineData("Google")]
    [InlineData("Microsoft.Todos_8wekyb3d8bbwe")]
    [InlineData("Contoso.Shell_cw5n1h2txyewy")]
    [InlineData("Spotify")]
    [InlineData("OneDrive")]
    [InlineData("Notchly")]
    [InlineData("ms-playwright")]
    [InlineData("ms-playwright-go")]
    [InlineData("Selenium")]
    [InlineData("webdriver-manager")]
    [InlineData("")]
    public void SystemSensitiveAndUnattributableCachesStartUnchecked(string name) =>
        Assert.False(CleanerPolicy.PrecheckCacheEntry(name));

    [Fact]
    public void AHiddenEntryIsNeverPrecheckedEvenWhenItsNameIsOtherwiseSafe() =>
        Assert.False(CleanerPolicy.PrecheckCacheEntry("npm-credentials"));

    [Fact]
    public void ThePlainNamesKnownToBeSafeAreThoseTheSpecNames()
    {
        foreach (var name in new[] { "npm-cache", "pip", "yarn", "node-gyp", "electron", "cypress", "typescript", "puppeteer", "http-cache" })
            Assert.Contains(name, CleanerPolicy.SafePlainNames, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("google", CleanerPolicy.SafePlainNames, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheFixedRootsAreRelativeToTheProfile()
    {
        Assert.Equal([@"AppData\Local\Packages"], CleanerPolicy.LeftoverRoots);
        Assert.All(CleanerPolicy.DiagnosticReportPaths, p => Assert.False(CleanerPaths.IsAbsolute(p)));
        Assert.All(CleanerPolicy.DeviceBackupRoots, p => Assert.False(CleanerPaths.IsAbsolute(p)));
        Assert.Equal("Recycle Bin", CleanerPolicy.RecycleBinPath);
    }

    // MARK: Developer junk (developerJunkPaths)

    [Fact]
    public void TheDeveloperTableCoversTheWindowsToolchains()
    {
        Assert.Contains(@"AppData\Local\Microsoft\VisualStudio\*\ComponentModelCache", CleanerDeveloperJunk.Paths);
        Assert.Contains(@".gradle\caches", CleanerDeveloperJunk.Paths);
        Assert.Contains(@"AppData\Local\NuGet\v3-cache", CleanerDeveloperJunk.Paths);
        Assert.Contains(@"AppData\Local\NuGet\http-cache", CleanerDeveloperJunk.Paths);
        Assert.Contains(@"AppData\Local\pip\Cache", CleanerDeveloperJunk.Paths);
        Assert.Contains(@"AppData\Local\npm-cache", CleanerDeveloperJunk.Paths);
        Assert.Contains(@".nuget\packages", CleanerDeveloperJunk.Paths);
        Assert.Equal(CleanerDeveloperJunk.Locations.Count, CleanerDeveloperJunk.Paths.Count);
        Assert.All(CleanerDeveloperJunk.Paths, p => Assert.False(CleanerPaths.IsAbsolute(p)));
        Assert.Single(CleanerDeveloperJunk.Locations, CleanerDeveloperJunk.HasWildcard);
    }

    [Theory]
    [InlineData(@".gradle\caches", true, true)]
    [InlineData(@".GRADLE/caches", true, true)]
    [InlineData(@"AppData\Local\NuGet\v3-cache", true, true)]
    [InlineData(@"AppData\Local\NuGet\http-cache", true, true)]
    [InlineData(@"AppData\Local\pip\Cache", true, true)]
    [InlineData(@"AppData\Local\npm-cache", true, true)]
    [InlineData(@"AppData\Local\Microsoft\VisualStudio\17.0_abcd1234\ComponentModelCache", true, true)]
    [InlineData(@".nuget\packages", true, false)]
    [InlineData(@"AppData\Local\Microsoft\VisualStudio\ComponentModelCache", false, false)]
    [InlineData(@"AppData\Local\Microsoft\VisualStudio\*\ComponentModelCache", false, false)]
    [InlineData(@"AppData\Local\Microsoft\VisualStudio\17.0\a\ComponentModelCache", false, false)]
    [InlineData(@".gradle", false, false)]
    [InlineData(@".gradle\caches\modules-2", false, false)]
    [InlineData(@"Documents", false, false)]
    [InlineData(@"AppData\Local\NuGet", false, false)]
    [InlineData(@"..\.gradle\caches", false, false)]
    [InlineData(@"C:\.gradle\caches", false, false)]
    [InlineData("", false, false)]
    public void OnlyTheTableIsEverOfferedAndTheNuGetStoreIsNeverPrechecked(string relative, bool offered, bool precheck)
    {
        var decision = CleanerDeveloperJunk.Evaluate(relative);
        Assert.Equal(offered, decision.Offered);
        Assert.Equal(precheck, decision.Precheck);
        Assert.Equal(offered, decision.Label is not null);
    }

    [Fact]
    public void AFullPathIsReadRelativeToTheProfile()
    {
        var home = @"C:\Users\me";
        Assert.True(CleanerDeveloperJunk.Evaluate(@"C:\Users\me\.gradle\caches", home).Offered);
        Assert.True(CleanerDeveloperJunk.Evaluate(@"c:/users/ME/.gradle/caches/", home).Precheck);
        Assert.False(CleanerDeveloperJunk.Evaluate(@"C:\Users\me\.nuget\packages", home).Precheck);
        Assert.False(CleanerDeveloperJunk.Evaluate(@"C:\Users\other\.gradle\caches", home).Offered);
        Assert.False(CleanerDeveloperJunk.Evaluate(@"D:\Users\me\.gradle\caches", home).Offered);
        Assert.False(CleanerDeveloperJunk.Evaluate(home, home).Offered);
    }

    [Fact]
    public void DeveloperFindsOnlyStartCheckedWhereTheTableSaysSo()
    {
        var home = @"C:\Users\me";
        Assert.True(CleanerOffers.Developer(@"C:\Users\me\.gradle\caches", home, 10)!.Include);
        var packages = CleanerOffers.Developer(@"C:\Users\me\.nuget\packages", home, 10)!;
        Assert.False(packages.Include);
        Assert.False(packages.Recommended);
        Assert.Null(CleanerOffers.Developer(@"C:\Users\me\.gradle\caches", home, 0));
        Assert.Null(CleanerOffers.Developer(@"C:\Users\me\Documents", home, 10));
    }
}
