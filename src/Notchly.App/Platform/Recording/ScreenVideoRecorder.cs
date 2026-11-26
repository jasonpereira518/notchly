// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the picture half of a recording (upstream RecorderCaptureEngine + RecorderWriter, which use ScreenCaptureKit and
// AVAssetWriter). Windows.Graphics.Capture delivers frames of one display or window; each is copied on the graphics card (and cropped
// to the recorded area) into a texture of ours and handed to Media Foundation's H.264 encoder through a MediaStreamSource, so the
// pixels never visit the CPU. The result is a video-only MP4 "master": sound is recorded beside it and mixed at export.
//
// Time is the recording's own: the first frame is 0, a pause removes the time it lasted, and a screen that stops changing is
// repeated at the frame rate so the encoder never stalls. Stopping repeats the last frame at the stop time so a still screen keeps
// its length (upstream does the same).
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using Serilog;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Notchly.App.Platform.Recording;

/// <summary>A rectangle of whole pixels inside the captured item.</summary>
internal readonly record struct PixelBox(int X, int Y, int Width, int Height);

internal sealed record VideoRecordingOptions(GraphicsCaptureItem Item, PixelBox? Crop, int FrameRate, long Bitrate, string OutputPath, bool Borderless);

internal sealed record VideoRecordingResult(TimeSpan Duration, int Frames, int Width, int Height);

internal sealed class ScreenVideoRecorder : IDisposable
{
    private sealed record Pending(GpuTexture Texture, TimeSpan Time);

    private readonly VideoRecordingOptions _options;
    private readonly Channel<Pending> _queue = Channel.CreateUnbounded<Pending>();
    private readonly object _gate = new();
    private readonly TimeSpan _step;
    private GpuDevice? _gpu;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private MediaStreamSource? _source;
    private IRandomAccessStream? _stream;
    private Task? _transcode;
    private SizeInt32 _poolSize;
    private int _outWidth, _outHeight, _frames;
    private bool _started, _paused, _stopped, _endSent, _disposed;
    private TimeSpan _start, _pausedTotal, _pauseBegan, _stopAt, _lastEmitted = TimeSpan.MinValue;
    private GpuTexture? _last;
    private readonly List<(TimeSpan Begin, TimeSpan End)> _pauses = [];

    public ScreenVideoRecorder(VideoRecordingOptions options)
    {
        _options = options;
        _step = TimeSpan.FromSeconds(1.0 / Math.Max(1, options.FrameRate));
    }

    /// <summary>The recording's own length so far (a pause does not count); zero before the first frame.</summary>
    public TimeSpan Elapsed
    {
        get
        {
            lock (_gate)
            {
                if (!_started) return TimeSpan.Zero;
                var end = _paused ? _pauseBegan : Now();
                return end - _start - _pausedTotal;
            }
        }
    }

    public bool IsPaused { get { lock (_gate) return _paused; } }

    /// <summary>The picture ended on its own: the window closed, or the display went away. Raised once, off the UI thread.</summary>
    public event Action<string>? Ended;

    /// <summary>The encoder or capture failed. The file holds what was written before.</summary>
    public event Action<Exception>? Failed;

    /// <summary>The host clock (QPC) in seconds, the one audio buffers and the pointer sampler are stamped with.</summary>
    public static double HostSeconds() => Now().TotalSeconds;

    /// <summary>
    /// Where a moment of the host clock falls on the recording's own time line: null before the first frame and inside a pause
    /// (what was heard or done then is dropped).
    /// </summary>
    public double? RecordingTimeAt(double hostSeconds)
    {
        var moment = TimeSpan.FromSeconds(hostSeconds);
        lock (_gate)
        {
            if (!_started || moment < _start) return null;
            var paused = TimeSpan.Zero;
            foreach (var (begin, end) in _pauses)
            {
                if (moment >= begin && moment < end) return null;
                if (moment >= end) paused += end - begin;
            }
            if (_paused && moment >= _pauseBegan) return null;
            return (moment - _start - paused).TotalSeconds;
        }
    }

    private static TimeSpan Now() => TimeSpan.FromSeconds(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);

    /// <summary>The even size every frame is encoded at (video encoders want even sides).</summary>
    public (int Width, int Height) OutputSize => (_outWidth, _outHeight);

    public async Task StartAsync()
    {
        var item = _options.Item;
        _gpu = GpuDevice.Create() ?? throw new InvalidOperationException("This PC has no graphics device Windows can capture with.");
        var box = _options.Crop ?? new PixelBox(0, 0, item.Size.Width, item.Size.Height);
        _outWidth = Math.Max(2, box.Width & ~1);
        _outHeight = Math.Max(2, box.Height & ~1);
        _gpu.SetOutputSize(_outWidth, _outHeight);
        _poolSize = item.Size;

        var properties = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)_outWidth, (uint)_outHeight);
        properties.FrameRate.Numerator = (uint)_options.FrameRate;
        properties.FrameRate.Denominator = 1;
        _source = new MediaStreamSource(new VideoStreamDescriptor(properties)) { BufferTime = TimeSpan.Zero, CanSeek = false };
        _source.Starting += (_, args) => args.Request.SetActualStartPosition(TimeSpan.Zero);
        _source.SampleRequested += OnSampleRequested;

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Video.Width = (uint)_outWidth;
        profile.Video.Height = (uint)_outHeight;
        profile.Video.Bitrate = (uint)Math.Clamp(_options.Bitrate, 800_000, 60_000_000);
        profile.Video.FrameRate.Numerator = (uint)_options.FrameRate;
        profile.Video.FrameRate.Denominator = 1;
        profile.Audio = null;

        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(_options.OutputPath)!);
        var file = await folder.CreateFileAsync(Path.GetFileName(_options.OutputPath), CreationCollisionOption.ReplaceExisting);
        _stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(_source, _stream, profile);
        if (!prepared.CanTranscode) throw new InvalidOperationException("Windows cannot encode this recording: " + prepared.FailureReason);
        _transcode = RunTranscodeAsync(prepared);

        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_gpu.Direct3D, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, _poolSize);
        _pool.FrameArrived += OnFrameArrived;
        item.Closed += OnItemClosed;
        _session = _pool.CreateCaptureSession(item);
        // The editor draws the pointer from its own track, so the picture is captured without one.
        try { _session.IsCursorCaptureEnabled = false; } catch (Exception e) { Log.Debug(e, "Recorder: cursor switch unavailable"); }
        if (_options.Borderless)
            try { _session.IsBorderRequired = false; } catch (Exception e) { Log.Debug(e, "Recorder: the capture border stays"); }
        _session.StartCapture();
    }

    private async Task RunTranscodeAsync(PrepareTranscodeResult prepared)
    {
        try { await prepared.TranscodeAsync(); }
        catch (Exception e)
        {
            Log.Warning(e, "Recorder: the encoder stopped");
            Failed?.Invoke(e);
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args) => Ended?.Invoke("The recorded window or display went away.");

    // MARK: Frames in

    private void OnFrameArrived(Direct3D11CaptureFramePool pool, object _)
    {
        using var frame = pool.TryGetNextFrame();
        if (frame is null) return;
        GpuTexture? texture = null;
        TimeSpan time;
        lock (_gate)
        {
            if (_stopped || _disposed || _paused) return;
            var arrived = frame.SystemRelativeTime;
            if (!_started)
            {
                _started = true;
                _start = arrived;
            }
            time = arrived - _start - _pausedTotal;
            if (time < TimeSpan.Zero) time = TimeSpan.Zero;
            var content = frame.ContentSize;
            if (content.Width != _poolSize.Width || content.Height != _poolSize.Height)
            {
                _poolSize = content;
                pool.Recreate(_gpu!.Direct3D, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, _poolSize);
            }
            texture = _gpu!.Rent();
            if (texture is null) return; // the encoder is behind: this frame is dropped
            var crop = _options.Crop ?? new PixelBox(0, 0, content.Width, content.Height);
            var left = Math.Clamp(crop.X, 0, Math.Max(0, content.Width - 1));
            var top = Math.Clamp(crop.Y, 0, Math.Max(0, content.Height - 1));
            var width = Math.Min(_outWidth, content.Width - left);
            var height = Math.Min(_outHeight, content.Height - top);
            if (width <= 0 || height <= 0 || !_gpu.Copy(frame.Surface, left, top, width, height, texture))
            {
                texture.Release();
                return;
            }
        }
        _queue.Writer.TryWrite(new Pending(texture, time));
    }

    // MARK: Samples out

    private async void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        var deferral = args.Request.GetDeferral();
        try { args.Request.Sample = await NextSampleAsync(); }
        catch (Exception e)
        {
            Log.Warning(e, "Recorder: a frame could not be passed on");
            Failed?.Invoke(e);
        }
        finally { deferral.Complete(); }
    }

    private async Task<MediaStreamSample?> NextSampleAsync()
    {
        while (true)
        {
            if (_queue.Reader.TryRead(out var pending)) return Emit(pending.Texture, pending.Time, ownsHold: true);
            if (_queue.Reader.Completion.IsCompleted)
            {
                // Out of frames after a stop: the last one stays up until the stop time, then the file ends.
                GpuTexture? last;
                TimeSpan at;
                lock (_gate)
                {
                    last = _endSent ? null : _last;
                    _endSent = true;
                    at = _stopAt > _lastEmitted ? _stopAt : _lastEmitted + TimeSpan.FromTicks(1);
                }
                return last is null ? null : Emit(last, at, ownsHold: false);
            }
            using var timeout = new CancellationTokenSource(_step);
            try
            {
                if (!await _queue.Reader.WaitToReadAsync(timeout.Token)) continue;
            }
            catch (OperationCanceledException)
            {
                // A still screen sends no frames: repeat the last one at the frame rate (not while paused).
                GpuTexture? last;
                TimeSpan at;
                lock (_gate)
                {
                    if (_paused || _stopped || !_started || _last is null) continue;
                    last = _last;
                    at = Now() - _start - _pausedTotal;
                    if (at <= _lastEmitted) at = _lastEmitted + TimeSpan.FromTicks(1);
                }
                return Emit(last, at, ownsHold: false);
            }
        }
    }

    private MediaStreamSample Emit(GpuTexture texture, TimeSpan time, bool ownsHold)
    {
        lock (_gate)
        {
            if (time <= _lastEmitted) time = _lastEmitted + TimeSpan.FromTicks(1);
            _lastEmitted = time;
            _frames++;
            // The newest frame is kept so a still screen can be repeated.
            if (!ReferenceEquals(_last, texture))
            {
                texture.Hold();
                _last?.Release();
                _last = texture;
            }
        }
        if (!ownsHold) texture.Hold();
        var sample = MediaStreamSample.CreateFromDirect3D11Surface(texture.Surface, time);
        sample.Duration = _step;
        sample.Processed += (_, _) => texture.Release();
        return sample;
    }

    // MARK: Control

    public void Pause()
    {
        lock (_gate)
        {
            if (_paused || _stopped) return;
            _paused = true;
            _pauseBegan = Now();
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (!_paused) return;
            _paused = false;
            var resumed = Now();
            _pausedTotal += resumed - _pauseBegan;
            _pauses.Add((_pauseBegan, resumed));
        }
    }

    /// <summary>Ends the capture and finishes the file. The result is what was written.</summary>
    public async Task<VideoRecordingResult> StopAsync()
    {
        lock (_gate)
        {
            if (!_stopped)
            {
                _stopped = true;
                _stopAt = !_started ? TimeSpan.Zero : (_paused ? _pauseBegan : Now()) - _start - _pausedTotal;
                if (_stopAt < TimeSpan.Zero) _stopAt = TimeSpan.Zero;
                _paused = false;
            }
        }
        try { _session?.Dispose(); } catch (Exception) { }
        if (_pool is not null) _pool.FrameArrived -= OnFrameArrived;
        _options.Item.Closed -= OnItemClosed;
        _queue.Writer.TryComplete();
        if (_transcode is not null) await _transcode;
        try { _stream?.Dispose(); } catch (Exception) { }
        _stream = null;
        int frames;
        TimeSpan duration;
        lock (_gate) { frames = _frames; duration = _stopAt; }
        return new VideoRecordingResult(duration, frames, _outWidth, _outHeight);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _stopped = true;
        }
        try { _session?.Dispose(); } catch (Exception) { }
        try { _pool?.Dispose(); } catch (Exception) { }
        _queue.Writer.TryComplete();
        try { _stream?.Dispose(); } catch (Exception) { }
        _last = null;
        _gpu?.Dispose();
    }
}
