// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the feature service behind Media tools. It owns no state; it is how the launcher, the command bar, the tray, the island and
// the Files page open the workspace window, and it closes that window when the feature is removed.
using Notchly.App.Shell;
using Notchly.Core.Features;
using Notchly.Core.Media;

namespace Notchly.App.MediaTools;

internal sealed class MediaToolsService(App app) : IFeatureService
{
    /// <summary>
    /// Opens the workspace, with <paramref name="files"/> in it (the tool that fits them is chosen unless <paramref name="tool"/> is given).
    /// <paramref name="produced"/> hears of every file a run writes.
    /// </summary>
    public void Open(MediaTool? tool = null, IReadOnlyList<string>? files = null, Action<IReadOnlyList<string>>? produced = null)
    {
        if (!app.Settings.IsAvailable(AppFeature.MediaTools)) return;
        MediaWorkspaceWindow.Open(app, tool, files, produced);
    }

    /// <summary>Whether the files are something the tools take: pictures, or a single video.</summary>
    public static bool Accepts(IReadOnlyList<string> files) => MediaFileTools.OptimizationTool(files.ToList()) is not null;

    public void Sync()
    {
        if (!app.Settings.IsAvailable(AppFeature.MediaTools)) MediaWorkspaceWindow.CloseOpen();
    }

    public void Dispose() => MediaWorkspaceWindow.CloseOpen();
}
