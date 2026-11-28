// SPDX-License-Identifier: GPL-3.0-or-later
// Replaces upstream's WhatsAppDownloadSupport.isWhatsAppAgent (macOS: the LSQuarantineAgentName of the quarantine record must be
// "WhatsApp"). Windows records where a download came from in the NTFS alternate stream "Zone.Identifier", an INI text:
//   [ZoneTransfer]
//   ZoneId=3
//   ReferrerUrl=https://web.whatsapp.com/
//   HostUrl=https://mmg.whatsapp.net/v/t62.7119-24/...
// The App reads that stream and hands the text here; this class only parses it. A file is attributed to WhatsApp only when the
// host of HostUrl or ReferrerUrl is exactly whatsapp.com or whatsapp.net or a subdomain of them, over http or https. The opaque
// "HostUrl=about:internet" Windows writes when the origin is unknown, file: URLs and anything unparsable are never attributable.
using System.Text;

namespace Notchly.Core.ManagedDownloads;

/// <summary>Decides from a Zone.Identifier stream's text whether a download came from WhatsApp.</summary>
public static class WhatsAppAttribution
{
    /// <summary>The registrable domains that count as WhatsApp (and their subdomains).</summary>
    public static readonly IReadOnlyList<string> TrustedDomains = ["whatsapp.com", "whatsapp.net"];

    /// <summary>The section a Zone.Identifier stream keeps its values in.</summary>
    public const string SectionName = "ZoneTransfer";

    /// <summary>
    /// Whether the stream text attributes the file to WhatsApp. Tolerates a byte order mark, CRLF or LF lines, any key case, quoted
    /// values, missing keys, other sections and garbage (all of which just mean "not attributable").
    /// </summary>
    public static bool IsFromWhatsApp(string? zoneIdentifierText)
    {
        foreach (var value in OriginUrls(zoneIdentifierText))
            if (UrlIsWhatsApp(value)) return true;
        return false;
    }

    /// <summary>The HostUrl and ReferrerUrl values of the [ZoneTransfer] section, unquoted and trimmed, in file order.</summary>
    public static IReadOnlyList<string> OriginUrls(string? zoneIdentifierText)
    {
        var urls = new List<string>();
        if (string.IsNullOrWhiteSpace(zoneIdentifierText)) return urls;
        var inZoneTransfer = false;
        foreach (var rawLine in zoneIdentifierText.Split('\n'))
        {
            var line = rawLine.Trim('\r', ' ', '\t', '﻿');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[')
            {
                var close = line.IndexOf(']');
                inZoneTransfer = close > 0
                    && string.Equals(line[1..close].Trim(), SectionName, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inZoneTransfer) continue;
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            var key = line[..equals].Trim();
            if (!key.Equals("HostUrl", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("ReferrerUrl", StringComparison.OrdinalIgnoreCase)) continue;
            var value = Unquoted(line[(equals + 1)..].Trim());
            if (value.Length > 0) urls.Add(value);
        }
        return urls;
    }

    /// <summary>Whether a URL is an http or https address on a WhatsApp host.</summary>
    public static bool UrlIsWhatsApp(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        return HostIsWhatsApp(uri.Host);
    }

    /// <summary>
    /// Whether a host is whatsapp.com, whatsapp.net or a subdomain of either. The comparison is on whole labels: "notwhatsapp.com",
    /// "whatsapp.com.evil.test" and "whatsapp.company" are not WhatsApp. One trailing dot (an absolute DNS name) is allowed.
    /// </summary>
    public static bool HostIsWhatsApp(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var name = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (name.Length == 0 || name[0] == '.' || name.Contains("..", StringComparison.Ordinal)) return false;
        foreach (var domain in TrustedDomains)
            if (name == domain || name.EndsWith("." + domain, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string Unquoted(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            return value[1..^1].Trim();
        return value;
    }

    /// <summary>The text of a stream read as bytes: UTF-8 (or UTF-16 with a byte order mark), the way Windows writes it.</summary>
    public static string DecodeStream(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.UTF8.GetString(bytes);
    }
}
