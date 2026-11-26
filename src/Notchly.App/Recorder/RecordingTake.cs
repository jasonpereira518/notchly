// SPDX-License-Identifier: GPL-3.0-or-later
// A stopped recording: the take folder the editor and the exporters work from (upstream's take folder).
using Notchly.Core.Recorder;

namespace Notchly.App.Recorder;

/// <summary>What a stopped recording left: the take folder, how long it ran and why it stopped. <paramref name="Rotation"/> is the clockwise turn an imported phone video is shown at (0 for a recording).</summary>
internal sealed record RecordingTake(string Folder, TimeSpan Duration, int Width, int Height, bool StoppedForDisk, bool HasSystemAudio, bool HasMicrophone, double DisplayScale, int Rotation = 0)
{
    public RecorderTakeFiles Files => new(Folder);
}
