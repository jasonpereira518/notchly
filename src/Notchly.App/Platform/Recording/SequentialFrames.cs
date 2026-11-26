// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the picture of a video at a time, for the editor's playhead and the exporters. Frames are read in order, so playing or
// exporting forward costs one decode per frame; a jump (a scrub, a cut) seeks, and the decoder reads on from the keyframe before it.
namespace Notchly.App.Platform.Recording;

internal sealed class SequentialFrames : IDisposable
{
    private readonly VideoFrameReader _reader;
    private VideoFrame? _current, _ahead;
    private byte[]? _spare;

    public SequentialFrames(VideoFrameReader reader) => _reader = reader;

    public int Width => _reader.Width;
    public int Height => _reader.Height;
    public TimeSpan Duration => _reader.Duration;

    public static SequentialFrames? Open(string path, int rotationDegrees = 0) => VideoFrameReader.Open(path, rotationDegrees) is { } reader ? new SequentialFrames(reader) : null;

    /// <summary>The last picture at or before <paramref name="seconds"/> (the first one when asked before it); null for an unreadable file.</summary>
    public VideoFrame? FrameAt(double seconds)
    {
        seconds = Math.Max(0, seconds);
        lock (_reader)
        {
            if (_current is not null && seconds >= _current.Time.TotalSeconds
                && (_ahead is null ? seconds - _current.Time.TotalSeconds < 0.5 : seconds < _ahead.Time.TotalSeconds))
                return _current;
            if (_current is null || seconds < _current.Time.TotalSeconds || seconds > _current.Time.TotalSeconds + 1.0)
            {
                _reader.Seek(TimeSpan.FromSeconds(seconds));
                _current = null;
                _ahead = _reader.Next();
            }
            while (_ahead is not null && _ahead.Time.TotalSeconds <= seconds + 0.0005)
            {
                var recycled = _current?.Bgra ?? _spare;
                _current = _ahead;
                _spare = recycled;
                _ahead = _reader.Next(_spare);
            }
            // Seeking lands before the wanted time, and nothing before it means the file starts later than asked.
            if (_current is null && _ahead is not null) { _current = _ahead; _ahead = _reader.Next(); }
            return _current;
        }
    }

    public void Dispose()
    {
        lock (_reader) _reader.Dispose();
    }
}
