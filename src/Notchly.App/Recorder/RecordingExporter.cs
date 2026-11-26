// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's RecorderExporter: turns a take and its edit document into the finished file. Every finished frame is drawn by the
// same renderer the editor previews with, from the master's picture at the moment the frame reaches back to (through the trim, the cuts
// and the export speed). MP4: the frames go to Media Foundation's H.264 encoder with the mixed sound as one AAC track. GIF: the frames
// go to Core's GIF encoder. The result is written beside the destination as a hidden partial file and moved into place only when
// it is complete, so a cancel or a failure never touches a file that was already there.
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Notchly.App.Platform.Recording;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;
using Serilog;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Notchly.App.Recorder;

internal sealed record ExportRequest(
    RecordingTake Take, RecorderEditDocument Document, RecorderPointerTrack Track, double Duration, string DestinationPath,
    RecorderExportFormat Format, int FrameRate);

internal static class RecordingExporter
{
    private const int SampleRate = 48_000, AudioChunkFrames = 4_800;

    /// <summary>Exports; throws <see cref="OperationCanceledException"/> when cancelled. Progress is 0...1.</summary>
    public static async Task ExportAsync(ExportRequest request, IProgress<double>? progress, CancellationToken token)
    {
        var destination = request.DestinationPath;
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        var partial = RecorderNaming.StagingPath(destination, Guid.NewGuid());
        try
        {
            if (request.Format == RecorderExportFormat.Gif) await ExportGifAsync(request, partial, progress, token);
            else await ExportVideoAsync(request, partial, progress, token);
            token.ThrowIfCancellationRequested();
            File.Move(partial, destination, overwrite: true);
            progress?.Report(1);
        }
        finally
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { }
        }
    }

    // MARK: What both share

    private sealed record Prepared(RecorderFramePlan Plan, int OutputFrames, double Speed, int FrameRate)
    {
        /// <summary>The edited frame an output frame shows (speed skips or repeats frames).</summary>
        public int EditedFrame(int output) => Math.Min(Plan.FrameCount - 1, (int)Math.Round(output * Speed));
    }

    private static Prepared Prepare(ExportRequest request, int frameRate)
    {
        var document = request.Document;
        var gif = request.Format == RecorderExportFormat.Gif;
        var scale = document.OutputScale(request.Format);
        var plan = RecorderFramePlan.Build(document, request.Track, new SizeD(request.Take.Width, request.Take.Height), frameRate, request.Duration, scale, request.Format)
                   ?? throw new InvalidOperationException("There is nothing left to export.");
        var speed = document.ExportTiming.Speed;
        var count = Math.Max(1, (int)Math.Round(plan.FrameCount / speed));
        _ = gif;
        return new Prepared(plan, count, speed, frameRate);
    }

    private static void RunOnSta(Action work)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { work(); }
            catch (Exception e) { failure = e; }
        }) { IsBackground = true, Name = "Recorder export" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // MARK: GIF

    private static Task ExportGifAsync(ExportRequest request, string partial, IProgress<double>? progress, CancellationToken token) => Task.Run(() =>
    {
        var prepared = Prepare(request, request.Document.ResolvedGifFrameRate);
        RunOnSta(() =>
        {
            using var frames = SequentialFrames.Open(request.Take.Files.Video, request.Take.Rotation) ?? throw new InvalidOperationException("The recording could not be read.");
            var renderer = new RecorderFrameRenderer(prepared.Plan, request.Document, request.Track);
            var width = (int)prepared.Plan.CanvasSize.Width;
            var height = (int)prepared.Plan.CanvasSize.Height;
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var pixels = new byte[width * height * 4];
            using var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
            using var encoder = new GifEncoder(file, prepared.FrameRate);
            for (var n = 0; n < prepared.OutputFrames; n++)
            {
                token.ThrowIfCancellationRequested();
                var edited = prepared.EditedFrame(n);
                var state = prepared.Plan.At(edited);
                var source = frames.FrameAt(state.SourceTime) ?? throw new InvalidOperationException("A picture of the recording could not be read.");
                renderer.Render(edited, source, target);
                target.CopyPixels(pixels, width * 4, 0);
                encoder.AddFrame(pixels, width, height, width * 4);
                progress?.Report(0.98 * (n + 1) / prepared.OutputFrames);
            }
            encoder.Finish();
        });
    }, token);

    // MARK: MP4

    private static async Task ExportVideoAsync(ExportRequest request, string partial, IProgress<double>? progress, CancellationToken token)
    {
        var prepared = Prepare(request, request.Document.ResolvedQuality == RecorderQuality.Small ? Math.Min(30, request.FrameRate) : request.FrameRate);
        var width = (int)prepared.Plan.CanvasSize.Width;
        var height = (int)prepared.Plan.CanvasSize.Height;
        var fps = prepared.FrameRate;
        var mixer = BuildMixer(request, prepared.Speed);

        var video = Channel.CreateBounded<MediaStreamSample>(new BoundedChannelOptions(6) { SingleWriter = true, SingleReader = false });
        var audio = Channel.CreateUnbounded<MediaStreamSample>();
        var properties = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)width, (uint)height);
        properties.FrameRate.Numerator = (uint)fps;
        properties.FrameRate.Denominator = 1;
        var videoDescriptor = new VideoStreamDescriptor(properties);
        var source = mixer is null
            ? new MediaStreamSource(videoDescriptor)
            : new MediaStreamSource(videoDescriptor, new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(SampleRate, 2, 16)));
        source.BufferTime = TimeSpan.Zero;
        source.CanSeek = false;
        source.Starting += (_, args) => args.Request.SetActualStartPosition(TimeSpan.Zero);
        source.SampleRequested += async (_, args) =>
        {
            var deferral = args.Request.GetDeferral();
            try
            {
                var channel = args.Request.StreamDescriptor is VideoStreamDescriptor ? video : audio;
                args.Request.Sample = await channel.Reader.WaitToReadAsync() && channel.Reader.TryRead(out var sample) ? sample : null;
            }
            catch (Exception) { args.Request.Sample = null; }
            finally { deferral.Complete(); }
        };

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        profile.Video.Width = (uint)width;
        profile.Video.Height = (uint)height;
        profile.Video.Bitrate = (uint)RecorderSupport.AverageBitRate(width, height, fps, request.Document.ResolvedQuality);
        profile.Video.FrameRate.Numerator = (uint)fps;
        profile.Video.FrameRate.Denominator = 1;
        profile.Audio = mixer is null ? null : AudioEncodingProperties.CreateAac(SampleRate, 2, 160_000);

        Exception? producerFailure = null;
        var producer = Task.Run(() =>
        {
            try { ProduceVideo(request, prepared, mixer, video.Writer, audio.Writer, progress, token); }
            catch (Exception e) { producerFailure = e; }
            finally { video.Writer.TryComplete(); audio.Writer.TryComplete(); }
        });

        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(partial)!);
        var file = await folder.CreateFileAsync(Path.GetFileName(partial), CreationCollisionOption.ReplaceExisting);
        using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite))
        {
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepare = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, stream, profile);
            if (!prepare.CanTranscode) throw new InvalidOperationException("Windows cannot encode this video: " + prepare.FailureReason);
            await prepare.TranscodeAsync();
        }
        await producer;
        if (producerFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(producerFailure).Throw();
        token.ThrowIfCancellationRequested();
    }

    private static AudioMixer? BuildMixer(ExportRequest request, double speed)
    {
        var document = request.Document;
        var inputs = new List<AudioMixInput>();
        var files = request.Take.Files;
        if (document.KeepsSystemAudio && File.Exists(files.SystemAudio))
            inputs.Add(new AudioMixInput(new AudioWavSource(File.OpenRead(files.SystemAudio)), document.SystemAudioGain));
        if (document.KeepsMicrophone && File.Exists(files.Microphone))
            inputs.Add(new AudioMixInput(new AudioWavSource(File.OpenRead(files.Microphone)), document.MicrophoneGain));
        if (inputs.Count == 0) return null;
        var kept = document.KeptRanges(request.Duration).Select(r => (r.Lower, r.Upper)).ToList();
        return new AudioMixer(new AudioMixPlan(inputs, kept, speed, SampleRate));
    }

    /// <summary>Draws and queues every frame (and the sound that goes with it a little ahead), on a thread of its own with a message loop WPF is happy with.</summary>
    private static void ProduceVideo(ExportRequest request, Prepared prepared, AudioMixer? mixer, ChannelWriter<MediaStreamSample> video,
        ChannelWriter<MediaStreamSample> audio, IProgress<double>? progress, CancellationToken token)
    {
        RunOnSta(() =>
        {
            using var frames = SequentialFrames.Open(request.Take.Files.Video, request.Take.Rotation) ?? throw new InvalidOperationException("The recording could not be read.");
            var renderer = new RecorderFrameRenderer(prepared.Plan, request.Document, request.Track);
            var width = (int)prepared.Plan.CanvasSize.Width;
            var height = (int)prepared.Plan.CanvasSize.Height;
            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var pixels = new byte[width * height * 4];
            var step = TimeSpan.FromSeconds(1.0 / prepared.FrameRate);
            var floats = new float[AudioChunkFrames * 2];
            long audioFrames = 0;
            var audioDone = mixer is null;

            void FeedAudio(double upToSeconds)
            {
                while (!audioDone && audioFrames / (double)SampleRate < upToSeconds)
                {
                    var read = mixer!.Read(floats);
                    if (read <= 0) { audioDone = true; break; }
                    var shorts = new short[read * 2];
                    AudioPcm16.FromFloat(floats.AsSpan(0, read * 2), shorts);
                    var bytes = new byte[shorts.Length * 2];
                    Buffer.BlockCopy(shorts, 0, bytes, 0, bytes.Length);
                    var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), TimeSpan.FromSeconds(audioFrames / (double)SampleRate));
                    sample.Duration = TimeSpan.FromSeconds(read / (double)SampleRate);
                    audio.TryWrite(sample);
                    audioFrames += read;
                    if (read < AudioChunkFrames) audioDone = true;
                }
            }

            for (var n = 0; n < prepared.OutputFrames; n++)
            {
                token.ThrowIfCancellationRequested();
                var edited = prepared.EditedFrame(n);
                var state = prepared.Plan.At(edited);
                var picture = frames.FrameAt(state.SourceTime) ?? throw new InvalidOperationException("A picture of the recording could not be read.");
                renderer.Render(edited, picture, target);
                target.CopyPixels(pixels, width * 4, 0);
                var time = TimeSpan.FromTicks(step.Ticks * n);
                FeedAudio(time.TotalSeconds + 0.5);
                var sample = MediaStreamSample.CreateFromBuffer(((byte[])pixels.Clone()).AsBuffer(), time);
                sample.Duration = step;
                // Waits while the encoder is behind, and gives up promptly when the export is cancelled.
                while (!video.TryWrite(sample))
                {
                    token.ThrowIfCancellationRequested();
                    Thread.Sleep(2);
                }
                progress?.Report(0.98 * (n + 1) / prepared.OutputFrames);
            }
            FeedAudio(double.MaxValue);
        });
    }
}
