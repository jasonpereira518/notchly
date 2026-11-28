// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: which optional encoders this PC has. H.264, JPEG and PNG always exist; HEVC video and HEIC pictures come from codec
// extensions (or the GPU's HEVC encoder), so the tools offer them only when Windows can really write them.
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Serilog;

namespace Notchly.App.MediaTools;

internal static class MediaCapabilities
{
    private static Task<bool>? _hevc;
    private static bool? _heic;

    /// <summary>Whether Windows has a video encoder for HEVC (a codec extension or a GPU encoder).</summary>
    public static Task<bool> HevcEncoderAvailableAsync() => _hevc ??= Task.Run(async () =>
    {
        try
        {
            var found = await new CodecQuery().FindAllAsync(CodecKind.Video, CodecCategory.Encoder, CodecSubtypes.VideoFormatHevc);
            Log.Information("Media: {Count} HEVC encoder(s)", found.Count);
            return found.Count > 0;
        }
        catch (Exception e)
        {
            Log.Debug(e, "Media: HEVC encoders could not be listed");
            return false;
        }
    });

    /// <summary>Whether Windows can write HEIC pictures (the HEIF image extension is installed).</summary>
    public static bool HeicEncoderAvailable => _heic ??= Probe();

    private static bool Probe()
    {
        try
        {
            return BitmapEncoder.GetEncoderInformationEnumerator().Any(info => info.CodecId == BitmapEncoder.HeifEncoderId);
        }
        catch (Exception e)
        {
            Log.Debug(e, "Media: picture encoders could not be listed");
            return false;
        }
    }
}
