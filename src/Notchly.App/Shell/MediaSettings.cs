// SPDX-License-Identifier: GPL-3.0-or-later
// Settings → Tools → Media tools: the starting choices of the picture converter and the way the other tools behave. The workspace remembers
// what was last used, so these are where a fresh start begins. Video and GIF choices live in the workspace itself.
using System.Windows.Controls;
using Notchly.App.MediaTools;
using Notchly.Core.Features;
using Notchly.Core.Media;
using Notchly.Core.Settings;

namespace Notchly.App.Shell;

internal sealed partial class SettingsPages
{
    private const string MediaNote = "Compress a video to a size, turn a clip into a GIF, convert and resize pictures in batches, or read the text in a picture. Everything runs on this PC with Windows' own encoders. Drop pictures or a video on the island's Files page to start.";

    private void AddMediaSection(StackPanel page)
    {
        var settings = app.Settings;
        page.Children.Add(Section("Media tools"));
        page.Children.Add(Caption(MediaNote));
        if (!settings.IsAvailable(AppFeature.MediaTools)) page.Children.Add(Caption("Install Media tools in Features to use it."));
        var formats = new List<(string Value, string Label)> { ("jpeg", "JPEG"), ("png", "PNG"), ("pdf", "PDF") };
        if (MediaCapabilities.HeicEncoderAvailable) formats.Insert(1, ("heic", "HEIC"));
        page.Children.Add(Choice("Picture format", "What converted pictures are saved as to begin with.", DefaultsKey.MediaImageFormat, formats.ToArray()));
        page.Children.Add(Toggle("Remove camera and location details", "Pictures are saved without the details cameras and phones add.", DefaultsKey.MediaImageStripMetadata, ""));
        page.Children.Add(Toggle("Keep the original's modified date", null, DefaultsKey.MediaImagePreserveModificationDate, ""));
        page.Children.Add(Toggle("Put converted pictures in a “Converted” folder", "Off saves them beside the originals.", DefaultsKey.MediaImageSaveInSubfolder, ""));
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Open media tools", () => app.Features.Get<MediaToolsService>(AppFeature.MediaTools)?.Open()));
        buttons.Children.Add(ActionButton("Forget saved picture settings", () =>
        {
            settings.Set(DefaultsKey.MediaImageProfiles, "[]");
            settings.Set(DefaultsKey.MediaImageSelectedProfileId, "");
        }));
        page.Children.Add(buttons);
    }
}
