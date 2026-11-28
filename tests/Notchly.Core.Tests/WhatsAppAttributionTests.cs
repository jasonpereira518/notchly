// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for WhatsAppAttribution, which replaces the check upstream's AppManagementFeatureTests.swift makes of
// WhatsAppDownloadSupport.isWhatsAppAgent ("WhatsApp" / " whatsapp " yes, "SomeBrowser" and nil no): the Windows form reads the
// Zone.Identifier stream's HostUrl and ReferrerUrl and trusts only whatsapp.com, whatsapp.net and their subdomains.
using System.Text;
using Notchly.Core.ManagedDownloads;
using Xunit;

namespace Notchly.Core.Tests;

public class WhatsAppAttributionTests
{
    private static string Zone(string? host = null, string? referrer = null, string zoneId = "3", string section = "ZoneTransfer", string newline = "\r\n")
    {
        var lines = new List<string> { "[" + section + "]", "ZoneId=" + zoneId };
        if (referrer is not null) lines.Add("ReferrerUrl=" + referrer);
        if (host is not null) lines.Add("HostUrl=" + host);
        return string.Join(newline, lines) + newline;
    }

    [Theory]
    [InlineData("https://web.whatsapp.com/")]
    [InlineData("https://web.whatsapp.com/download?x=1")]
    [InlineData("https://mmg.whatsapp.net/v/t62.7119-24/12345_n.enc")]
    [InlineData("https://media.whatsapp.net/a/b.jpg")]
    [InlineData("https://whatsapp.com/")]
    [InlineData("https://whatsapp.net/")]
    [InlineData("http://web.whatsapp.com/")]
    [InlineData("https://WEB.WhatsApp.COM/")]
    [InlineData("https://web.whatsapp.com:443/")]
    [InlineData("https://web.whatsapp.com./")]
    [InlineData("https://a.b.c.whatsapp.net/x")]
    public void AWhatsAppHostUrlIsAttributed(string url) => Assert.True(WhatsAppAttribution.IsFromWhatsApp(Zone(host: url)));

    [Theory]
    [InlineData("https://web.whatsapp.com/")]
    [InlineData("https://whatsapp.net/")]
    public void AWhatsAppReferrerAloneIsEnough(string url) => Assert.True(WhatsAppAttribution.IsFromWhatsApp(Zone(referrer: url)));

    [Fact]
    public void AWhatsAppReferrerCountsEvenWhenTheHostIsAnotherSite() =>
        Assert.True(WhatsAppAttribution.IsFromWhatsApp(Zone(host: "https://cdn.example.com/f.jpg", referrer: "https://web.whatsapp.com/")));

    [Theory]
    [InlineData("https://notwhatsapp.com/")]
    [InlineData("https://whatsapp.com.evil.test/")]
    [InlineData("https://whatsapp.company/")]
    [InlineData("https://xwhatsapp.net/")]
    [InlineData("https://whatsapp.network/")]
    [InlineData("https://evil.test/whatsapp.com")]
    [InlineData("https://evil.test/?u=https://web.whatsapp.com/")]
    [InlineData("https://whatsapp.com@evil.test/")]
    [InlineData("https://web-whatsapp.com/")]
    [InlineData("https://whatsapp.org/")]
    [InlineData("https://example.com/")]
    public void LookalikeHostsAreNotWhatsApp(string url) => Assert.False(WhatsAppAttribution.IsFromWhatsApp(Zone(host: url)));

    [Theory]
    [InlineData("file:///C:/Users/a/whatsapp.com")]
    [InlineData("about:internet")]
    [InlineData("about:blank")]
    [InlineData("ftp://web.whatsapp.com/")]
    [InlineData("web.whatsapp.com")]
    [InlineData("whatsapp.com")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    public void ANonWebOrOpaqueUrlIsNeverAttributed(string url) => Assert.False(WhatsAppAttribution.IsFromWhatsApp(Zone(host: url)));

    [Fact]
    public void ABadHostUrlDoesNotHideAGoodReferrer() =>
        Assert.True(WhatsAppAttribution.IsFromWhatsApp(Zone(host: "about:internet", referrer: "https://web.whatsapp.com/")));

    [Fact]
    public void AGoodHostUrlSurvivesABadReferrer() =>
        Assert.True(WhatsAppAttribution.IsFromWhatsApp(Zone(host: "https://web.whatsapp.com/", referrer: "garbage")));

    [Fact]
    public void ATextWithoutAnOriginIsNotAttributed()
    {
        Assert.False(WhatsAppAttribution.IsFromWhatsApp("[ZoneTransfer]\r\nZoneId=3\r\n"));
        Assert.False(WhatsAppAttribution.IsFromWhatsApp(null));
        Assert.False(WhatsAppAttribution.IsFromWhatsApp(""));
        Assert.False(WhatsAppAttribution.IsFromWhatsApp("   \r\n  "));
    }

    [Fact]
    public void AByteOrderMarkDoesNotHideTheSectionHeader() =>
        Assert.True(WhatsAppAttribution.IsFromWhatsApp("\uFEFF" + Zone(host: "https://web.whatsapp.com/")));

    [Fact]
    public void BothLineEndingsParse()
    {
        Assert.True(WhatsAppAttribution.IsFromWhatsApp(Zone(host: "https://web.whatsapp.com/", newline: "\n")));
        Assert.True(WhatsAppAttribution.IsFromWhatsApp(Zone(host: "https://web.whatsapp.com/", newline: "\r\n")));
    }

    [Fact]
    public void KeysAndSectionNamesIgnoreCase() =>
        Assert.True(WhatsAppAttribution.IsFromWhatsApp("[zonetransfer]\r\nHOSTURL=https://web.whatsapp.com/\r\n"));

    [Fact]
    public void ValuesMayBeQuotedOrPadded()
    {
        Assert.True(WhatsAppAttribution.IsFromWhatsApp("[ZoneTransfer]\r\nHostUrl=\"https://web.whatsapp.com/\"\r\n"));
        Assert.True(WhatsAppAttribution.IsFromWhatsApp("[ZoneTransfer]\r\n  HostUrl =  https://web.whatsapp.com/  \r\n"));
        Assert.True(WhatsAppAttribution.IsFromWhatsApp("[ZoneTransfer]\r\nHostUrl='https://web.whatsapp.com/'\r\n"));
    }

    [Fact]
    public void AKeyOutsideTheZoneTransferSectionIsIgnored()
    {
        Assert.False(WhatsAppAttribution.IsFromWhatsApp(Zone(host: "https://web.whatsapp.com/", section: "Other")));
        Assert.False(WhatsAppAttribution.IsFromWhatsApp("HostUrl=https://web.whatsapp.com/\r\n"));
        Assert.False(WhatsAppAttribution.IsFromWhatsApp("[ZoneTransfer]\r\nZoneId=3\r\n[Other]\r\nHostUrl=https://web.whatsapp.com/\r\n"));
    }

    [Fact]
    public void CommentsAndGarbageLinesAreSkipped()
    {
        var text = "\u0001\u0002 junk\r\n; HostUrl=https://web.whatsapp.com/\r\n[ZoneTransfer]\r\n# HostUrl=https://web.whatsapp.com/\r\n=\r\n===\r\nZoneId=3\r\n";
        Assert.False(WhatsAppAttribution.IsFromWhatsApp(text));
        Assert.True(WhatsAppAttribution.IsFromWhatsApp(text + "HostUrl=https://mmg.whatsapp.net/x\r\n"));
    }

    [Fact]
    public void OriginUrlsListsTheValuesInFileOrder()
    {
        var urls = WhatsAppAttribution.OriginUrls("[ZoneTransfer]\r\nReferrerUrl=https://a.test/\r\nZoneId=3\r\nHostUrl=\"https://b.test/\"\r\n");
        Assert.Equal(new[] { "https://a.test/", "https://b.test/" }, urls.ToArray());
    }

    [Theory]
    [InlineData("whatsapp.com", true)]
    [InlineData("WhatsApp.NET", true)]
    [InlineData("web.whatsapp.com", true)]
    [InlineData("mmg.whatsapp.net", true)]
    [InlineData("whatsapp.com.", true)]
    [InlineData(".whatsapp.com", false)]
    [InlineData("notwhatsapp.com", false)]
    [InlineData("whatsapp.com.evil.test", false)]
    [InlineData("whatsapp.company", false)]
    [InlineData("com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void HostIsWhatsAppMatchesWholeLabels(string? host, bool expected) => Assert.Equal(expected, WhatsAppAttribution.HostIsWhatsApp(host));

    [Fact]
    public void StreamBytesDecodeWhateverEncodingWindowsWrote()
    {
        var text = Zone(host: "https://web.whatsapp.com/");
        var utf8Bom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
        var utf16Be = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray();
        Assert.Equal(text, WhatsAppAttribution.DecodeStream(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(text, WhatsAppAttribution.DecodeStream(utf8Bom));
        Assert.Equal(text, WhatsAppAttribution.DecodeStream(utf16));
        Assert.Equal(text, WhatsAppAttribution.DecodeStream(utf16Be));
        Assert.True(WhatsAppAttribution.IsFromWhatsApp(WhatsAppAttribution.DecodeStream(utf8Bom)));
    }
}
