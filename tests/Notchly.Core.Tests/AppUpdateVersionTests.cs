// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the "App updates" version checks of upstream Tests/UpdateFeatureTests.swift (compare, isNewer, versionCore, isUncomparable)
// with upstream's numbers, plus the Windows versions the C# comparison adds: dotted numbers of any length, a leading v, pre-release
// tails ("-beta.2", "-rc1", " preview") that rank below the release, build metadata after "+", date versions, trailing zero
// components, and winget's "Unknown" and range values, which can never be compared.
using Notchly.Core.AppUpdates;
using Xunit;

namespace Notchly.Core.Tests;

public class AppUpdateVersionTests
{
    // MARK: Upstream: compare

    [Theory]
    [InlineData("1.130.0", "1.129.0", 1)]
    [InlineData("0.730.0.7300790", "0.731.0", -1)]
    [InlineData("26.084.0504", "26.119.0622.0003", -1)]
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("1.2", "1.2.1", -1)]
    [InlineData("3.5.230", "3.5.230", 0)]
    [InlineData("2026.723.1724", "2026.714.1952", 1)]
    [InlineData("00123", "123", 0)]
    [InlineData("1.0Beta", "1.0beta", 0)]
    [InlineData("1.0beta", "1.0Beta", 0)]
    [InlineData("2.0", "1.9", 1)]
    [InlineData("2024.1", "2024.10", -1)]
    [InlineData("1.0b10", "1.0b2", 1)]
    [InlineData("1.0b2", "1.0b10", -1)]
    [InlineData("1.0Beta02", "1.0beta2", 0)]
    public void CompareKeepsUpstreamNumbers(string left, string right, int expected)
    {
        Assert.Equal(expected, Math.Sign(AppVersions.Compare(left, right)));
        Assert.Equal(-expected, Math.Sign(AppVersions.Compare(right, left)));
    }

    // MARK: Upstream: isNewer

    [Theory]
    [InlineData("1.10", "1.9a", true)]
    [InlineData("1.9a", "1.10", false)]
    [InlineData("3.5", "3.5beta", true)]
    [InlineData("3.5beta", "3.5", false)]
    [InlineData("1.9b", "1.9a", true)]
    [InlineData("1.9a", "1.9b", false)]
    [InlineData("3.5.0beta10", "3.5.0beta9", true)]
    [InlineData("3.5.0beta9", "3.5.0beta10", false)]
    [InlineData("2.0-rc10", "2.0-rc9", true)]
    [InlineData("1.0beta2", "1.0beta", true)]
    [InlineData("1.0rc1", "1.0beta12", true)]
    [InlineData("1.0Beta", "1.0beta", false)]
    [InlineData("1.0beta", "1.0Beta", false)]
    [InlineData("3.5.262,260717dcrpwg7m0", "3.5.230", true)]
    [InlineData("1.130.0", "1.130.0", false)]
    [InlineData("v2.0.11.1", "2.0.11.1", false)]
    [InlineData("2.0.11.1", "V2.0.11.1", false)]
    [InlineData("2.0.11.1", "v2.0.11.1", false)]
    [InlineData("v2.0.11.2", "2.0.11.1", true)]
    public void IsNewerKeepsUpstreamRules(string candidate, string installed, bool expected) =>
        Assert.Equal(expected, AppVersions.IsNewer(candidate, installed));

    // MARK: Upstream: versionCore

    [Theory]
    [InlineData("3.5.262,260717dcrpwg7m0", "3.5.262")]
    [InlineData("0.0.402", "0.0.402")]
    [InlineData(" v2.0.11.1,260925abc ", "2.0.11.1")]
    [InlineData("V2.0.11.1", "2.0.11.1")]
    [InlineData("version1", "version1")]
    [InlineData("v", "v")]
    [InlineData("vNext", "vNext")]
    [InlineData("  1.2.3  ", "1.2.3")]
    [InlineData("1.2.3,", "1.2.3")]
    [InlineData("", "")]
    public void CoreDropsTheRevisionAndALeadingV(string version, string expected) =>
        Assert.Equal(expected, AppVersions.Core(version));

    [Fact]
    public void CoreOfNullIsEmpty() => Assert.Equal("", AppVersions.Core(null));

    // MARK: Upstream: isUncomparable, extended for winget

    [Theory]
    [InlineData("latest")]
    [InlineData("Latest")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Unknown")]
    [InlineData("unknown")]
    [InlineData(">= 1.2.3")]
    [InlineData("< 2.0")]
    [InlineData("> 1")]
    [InlineData("<= 3.4")]
    [InlineData(">=1.0")]
    [InlineData("1.2.3…")]
    [InlineData("10.0.1904...")]
    public void NoNumberToCompareIsUncomparable(string version) => Assert.True(AppVersions.IsUncomparable(version));

    [Theory]
    [InlineData("1.0")]
    [InlineData("v1")]
    [InlineData("2026.11.3")]
    [InlineData("1.0.0-beta.2")]
    [InlineData("3.5.262,260717d")]
    [InlineData("0")]
    public void AVersionNumberIsComparable(string version) => Assert.False(AppVersions.IsUncomparable(version));

    [Fact]
    public void NullIsUncomparable() => Assert.True(AppVersions.IsUncomparable(null));

    // MARK: Windows: dotted numbers of any length

    [Theory]
    [InlineData("1.2.3.4", "1.2.3.5", -1)]
    [InlineData("1.2.3.4.5", "1.2.3.4", 1)]
    [InlineData("1.2.3.4.5.6.7", "1.2.3.4.5.6.8", -1)]
    [InlineData("10.0.19045.3693", "10.0.19045.3803", -1)]
    [InlineData("10.0.22631.4602", "10.0.19045.9999", 1)]
    [InlineData("1.0.0.0", "1", 0)]
    [InlineData("1", "1.0.0.0.0", 0)]
    [InlineData("0", "0.0.0", 0)]
    [InlineData("1.2.0.0", "1.2", 0)]
    [InlineData("1.2.0.1", "1.2", 1)]
    [InlineData("2", "10", -1)]
    [InlineData("9.9.9", "10.0.0", -1)]
    [InlineData("1.99999999999999999999", "1.99999999999999999998", 1)]
    [InlineData("1.000000000000000000001", "1.1", 0)]
    public void NumericPartsOfAnyLengthCompareAsNumbers(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(AppVersions.Compare(left, right)));

    // MARK: Windows: a leading v

    [Theory]
    [InlineData("v1.2.3", "1.2.3", 0)]
    [InlineData("V2", "v10", -1)]
    [InlineData("v1.2.4", "1.2.3", 1)]
    [InlineData("1.2.3", "v1.2.4", -1)]
    public void ALeadingVIsNotPartOfTheVersion(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(AppVersions.Compare(left, right)));

    // MARK: Windows: pre-release tails rank below the release

    [Theory]
    [InlineData("1.0.0-beta.2", "1.0.0", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.1", 1)]
    [InlineData("1.0.0-beta.11", "1.0.0-beta.2", 1)]
    [InlineData("1.0.0-rc1", "1.0.0-beta.2", 1)]
    [InlineData("1.0.0-rc1", "1.0.0", -1)]
    [InlineData("1.0 preview", "1.0", -1)]
    [InlineData("1.0 Preview 2", "1.0 Preview 1", 1)]
    [InlineData("2.0-alpha", "2.0-beta", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("1.0.1-beta", "1.0.0", 1)]
    [InlineData("1.0-beta", "1.0.0-beta", 0)]
    [InlineData("2.0.0-rc1", "1.9.9", 1)]
    [InlineData("3.0.0-RC1", "3.0.0-rc1", 0)]
    [InlineData("1.0.0-beta.2.1", "1.0.0-beta.2", 1)]
    public void APreReleaseIsOlderThanItsRelease(string left, string right, int expected)
    {
        Assert.Equal(expected, Math.Sign(AppVersions.Compare(left, right)));
        Assert.Equal(-expected, Math.Sign(AppVersions.Compare(right, left)));
    }

    [Theory]
    [InlineData("1.0.0-beta.2", true)]
    [InlineData("1.0rc1", true)]
    [InlineData("1.0 preview", true)]
    [InlineData("3.5beta", true)]
    [InlineData("1.0.0", false)]
    [InlineData("2026.11.3", false)]
    [InlineData("1.0.0+build.5", false)]
    public void PreReleaseIsDetected(string version, bool expected) => Assert.Equal(expected, AppVersions.IsPreRelease(version));

    [Fact]
    public void TheReleaseIsNewerThanItsPreRelease()
    {
        Assert.True(AppVersions.IsNewer("1.0.0", "1.0.0-rc1"));
        Assert.False(AppVersions.IsNewer("1.0.0-rc1", "1.0.0"));
        Assert.True(AppVersions.IsNewer("1.0.0-rc2", "1.0.0-rc1"));
    }

    // MARK: Windows: build metadata after +

    [Theory]
    [InlineData("1.0.0+build.5", "1.0.0", 0)]
    [InlineData("1.0.0+20240101", "1.0.0+20250101", 0)]
    [InlineData("1.0.0-beta+exp.sha.5114f85", "1.0.0-beta", 0)]
    [InlineData("1.2.4+1", "1.2.3+999", 1)]
    [InlineData("3.11.1108+next.727501f", "3.11.1108", 0)]
    [InlineData("1.0.0+a", "1.0.0-beta+z", 1)]
    public void BuildMetadataNeverOrdersVersions(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(AppVersions.Compare(left, right)));

    // MARK: Windows: date versions

    [Theory]
    [InlineData("2026.11.3", "2026.2.20", 1)]
    [InlineData("2026.11.3", "2026.11.03", 0)]
    [InlineData("2024-01-15", "2024-02-01", -1)]
    [InlineData("20260115", "20251231", 1)]
    [InlineData("2026.11.3", "2026.11.3.1", -1)]
    [InlineData("2026.11.27", "2026.11.3", 1)]
    [InlineData("26.2", "2026.2", -1)]
    public void DateVersionsAreNumbers(string left, string right, int expected) =>
        Assert.Equal(expected, Math.Sign(AppVersions.Compare(left, right)));

    // MARK: Windows: winget's values that cannot be compared

    [Theory]
    [InlineData("2.0", "Unknown")]
    [InlineData("Unknown", "1.0")]
    [InlineData("Unknown", "Unknown")]
    [InlineData(">= 1.0", "0.9")]
    [InlineData("2.0", "< 1.0")]
    [InlineData("2.0", "latest")]
    [InlineData("", "1.0")]
    [InlineData("1.0", "")]
    [InlineData(null, "1.0")]
    public void IsNewerIsFalseWhenEitherSideCannotBeCompared(string? candidate, string? installed)
    {
        Assert.False(AppVersions.IsNewer(candidate, installed));
        Assert.False(AppVersions.TryCompare(candidate, installed, out var result));
        Assert.Equal(0, result);
    }

    [Fact]
    public void TryCompareOrdersComparableVersions()
    {
        Assert.True(AppVersions.TryCompare("2.0", "1.9", out var newer));
        Assert.True(newer > 0);
        Assert.True(AppVersions.TryCompare("1.9", "2.0", out var older));
        Assert.True(older < 0);
        Assert.True(AppVersions.TryCompare("1.2", "1.2.0", out var same));
        Assert.Equal(0, same);
    }

    [Theory]
    [InlineData("1.2", "1.2.0", true)]
    [InlineData("v1.2", "1.2.0.0", true)]
    [InlineData("1.0Beta", "1.0beta", true)]
    [InlineData("1.0.0+5", "1.0.0", true)]
    [InlineData("1.2", "1.3", false)]
    [InlineData("Unknown", "Unknown", false)]
    public void AreSameMeansTheSameRelease(string left, string right, bool expected) =>
        Assert.Equal(expected, AppVersions.AreSame(left, right));

    // MARK: Ordering is a total order on comparable versions

    [Fact]
    public void ASortedListStaysSortedInEveryDirection()
    {
        string[] ascending =
        [
            "0.9", "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11",
            "1.0.0-rc.1", "1.0.0", "1.0.1", "1.1", "1.10", "2.0.0-rc1", "2.0", "10.0", "2026.11.3",
        ];
        for (var i = 0; i < ascending.Length; i++)
        {
            for (var j = 0; j < ascending.Length; j++)
            {
                Assert.Equal(i.CompareTo(j), Math.Sign(AppVersions.Compare(ascending[i], ascending[j])));
            }
        }
    }
}
