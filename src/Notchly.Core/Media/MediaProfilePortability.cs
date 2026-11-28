// SPDX-License-Identifier: GPL-3.0-or-later
// Port of MediaSupport.portableImageProfiles and MediaSupport.restoringProfileLogos from upstream
// Sources/Vorssaint/Services/Media/MediaSupport.swift: how the image profiles travel in a settings backup. A logo is a path on this
// machine, so it never leaves it; a profile that had one comes back reduced to what still makes sense without it, and the logo is
// restored only for the profile on this machine with the same unique id.
namespace Notchly.Core.Media;

public static class MediaProfilePortability
{
    /// <summary>
    /// The stored profile list as it may leave this machine: every watermark loses its logo path and its kind is reduced with
    /// <see cref="MediaImageWatermarkKinds.WithoutLogo"/>. Null when the text is not a readable profile list.
    /// </summary>
    public static string? PortableProfiles(string? raw)
    {
        if (!MediaImageJson.TryParseProfiles(raw, out var profiles)) return null;
        for (var index = 0; index < profiles.Count; index++)
        {
            var profile = profiles[index];
            var watermark = profile.Options.Watermark;
            var portable = watermark with { Kind = watermark.Kind.WithoutLogo(watermark.Text), LogoPath = "" };
            profiles[index] = profile with { Options = profile.Options with { Watermark = portable } };
        }
        return MediaImageJson.SerializeProfiles(profiles);
    }

    /// <summary>
    /// The imported profile list with this machine's logos put back. Only the matching profile here can supply a logo: a profile is
    /// matched by its id, which must be non-empty and appear exactly once on both sides, so a rename, a reorder or a new profile in
    /// the portable file does not change its identity. The logo is restored only when the imported watermark is still the one the
    /// export would have produced (the person has not changed it). When nothing is restored, or either side is unreadable, the
    /// portable text comes back untouched.
    /// </summary>
    public static string RestoredProfiles(string portable, string local)
    {
        if (!MediaImageJson.TryParseProfiles(portable, out var profiles) || !MediaImageJson.TryParseProfiles(local, out var saved))
        {
            return portable;
        }
        var savedCounts = saved.GroupBy(profile => profile.Id).ToDictionary(group => group.Key, group => group.ToList());
        var incomingCounts = profiles.GroupBy(profile => profile.Id).ToDictionary(group => group.Key, group => group.Count());
        var restored = false;
        for (var index = 0; index < profiles.Count; index++)
        {
            var id = profiles[index].Id;
            if (id.Length == 0 || incomingCounts[id] != 1) continue;
            if (!savedCounts.TryGetValue(id, out var matches) || matches.Count != 1) continue;
            var original = matches[0].Options.Watermark;
            if (!original.UsesLogo) continue;
            var incoming = profiles[index].Options.Watermark;
            if (incoming.Kind != original.Kind.WithoutLogo(original.Text)) continue;
            var back = incoming with { Kind = original.Kind, LogoPath = original.LogoPath };
            profiles[index] = profiles[index] with { Options = profiles[index].Options with { Watermark = back } };
            restored = true;
        }
        return restored ? MediaImageJson.SerializeProfiles(profiles) : portable;
    }
}
