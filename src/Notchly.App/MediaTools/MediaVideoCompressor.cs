// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the video compressor of upstream's MediaService (compressVideoWork, convertVideo, encodeVideoToTargetSize). Upstream runs
// avconvert presets for a resolution and a bitrate-aimed AVAssetWriter for a size; Windows has one tool for both, the media transcoder
// reading the file and writing H.264 (or HEVC where this PC has the encoder) with the size and bitrate Core plans. A size target runs
// Core's pass planner: encode, measure the file, shrink and go again, at most three passes.
using System.IO;
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Serilog;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Notchly.App.MediaTools;

/// <summary>A media tool could not finish; the message is ready to show.</summary>
internal sealed class MediaToolException(string message) : Exception(message)
{
    public const string Unsupported = "Windows cannot read this file.";
    public const string NoVideo = "This file has no video.";
    public const string TargetTooSmall = "The size target is too small for this video. Choose a larger size.";
    public const string CannotEncode = "Windows cannot write this video format on this PC.";
}

/// <summary>What a finished compression produced.</summary>
internal sealed record VideoOutcome(string Output, long OriginalBytes, long OutputBytes, double Seconds);

internal static class MediaVideoCompressor
{
    /// <summary>Compresses <paramref name="input"/> into <paramref name="output"/> (a path that does not exist yet); throws <see cref="MediaToolException"/> or <see cref="OperationCanceledException"/>.</summary>
    public static async Task<VideoOutcome> RunAsync(string input, string output, MediaVideoOptions options, IProgress<double>? progress, CancellationToken cancel)
    {
        var started = DateTime.UtcNow;
        var facts = await MediaVideoProbe.ProbeAsync(input) ?? throw new MediaToolException(MediaToolException.Unsupported);
        var trim = MediaVideoSupport.SanitizedTrim(options.Start, options.End, facts.Duration.TotalSeconds);
        if (trim.Duration <= 0) throw new MediaToolException(MediaToolException.Unsupported);
        var display = new SizeD(facts.DisplayWidth, facts.DisplayHeight);
        var hasAudio = facts.HasAudio && options.KeepAudio;
        var codec = options.Codec;
        if (codec == MediaVideoCodec.Hevc && !await MediaCapabilities.HevcEncoderAvailableAsync()) codec = MediaVideoCodec.H264;

        var directory = Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".";
        Directory.CreateDirectory(directory);
        var staged = MediaNaming.TemporaryOutputPath(output, Guid.NewGuid());
        try
        {
            if (options.Sizing == MediaSizingMode.TargetSize)
            {
                var passes = 0;
                var step = await Task.Run(() => MediaTargetEncodePlan.Run(options.TargetBytes, trim.Duration, display, facts.FrameRate > 0 ? facts.FrameRate : 30, hasAudio,
                    plan =>
                    {
                        var fraction = passes++ / (double)MediaTargetEncodePlan.MaximumPasses;
                        TranscodeAsync(input, staged, trim, facts, plan.Size, plan.VideoBitRate, plan.AudioBitRate, hasAudio, codec, Math.Min(facts.FrameRate > 0 ? facts.FrameRate : 30, 60),
                            new Progress<double>(p => progress?.Report(fraction + p / MediaTargetEncodePlan.MaximumPasses)), cancel).GetAwaiter().GetResult();
                        return new FileInfo(staged).Length;
                    }), cancel);
                if (step.Status != MediaTargetStatus.Done) throw new MediaToolException(MediaToolException.TargetTooSmall);
            }
            else
            {
                var size = MediaVideoSupport.ScaledEvenVideoSize(display, options.MaxDimension);
                var fps = MediaVideoSupport.OutputFrameRate(facts.FrameRate, options.Fps);
                var bitRate = MediaVideoSupport.ResolutionBitRate(size, fps, options.Quality, codec);
                await TranscodeAsync(input, staged, trim, facts, size, bitRate, 128_000, hasAudio, codec, fps, progress, cancel);
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(staged, output, false);
            staged = "";
            progress?.Report(1);
            return new VideoOutcome(output, facts.Bytes, new FileInfo(output).Length, (DateTime.UtcNow - started).TotalSeconds);
        }
        finally
        {
            if (staged.Length > 0) { try { File.Delete(staged); } catch (IOException) { } }
        }
    }

    private static async Task TranscodeAsync(string input, string staged, MediaTrimRange trim, VideoFacts facts, SizeD size, int videoBitRate, int audioBitRate,
        bool hasAudio, MediaVideoCodec codec, double fps, IProgress<double>? progress, CancellationToken cancel)
    {
        var profile = codec == MediaVideoCodec.Hevc ? MediaEncodingProfile.CreateHevc(VideoEncodingQuality.Auto) : MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto);
        // A sideways phone video is stored turned and says so. The transcoder reads that flag and writes the pictures upright (measured: asked
        // for the stored size, it delivers the shown size, turned the right way), so a turned source is asked for in its stored orientation.
        var turned = facts.Rotation is 90 or 270;
        profile.Video.Width = (uint)Math.Max(2, (int)Math.Round(turned ? size.Height : size.Width) & ~1);
        profile.Video.Height = (uint)Math.Max(2, (int)Math.Round(turned ? size.Width : size.Height) & ~1);
        profile.Video.Bitrate = (uint)Math.Max(1, videoBitRate);
        var rate = Math.Max(1, Math.Round(fps * 1000));
        profile.Video.FrameRate.Numerator = (uint)rate;
        profile.Video.FrameRate.Denominator = 1000;
        if (hasAudio && profile.Audio is not null) profile.Audio.Bitrate = (uint)Math.Max(32_000, audioBitRate);
        else profile.Audio = null;

        var source = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(input));
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(staged))!);
        var destination = await folder.CreateFileAsync(Path.GetFileName(staged), CreationCollisionOption.ReplaceExisting);
        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
        if (trim.Start > 0.001) transcoder.TrimStartTime = TimeSpan.FromSeconds(trim.Start);
        if (trim.End < facts.Duration.TotalSeconds - 0.05) transcoder.TrimStopTime = TimeSpan.FromSeconds(trim.End);
        var prepared = await transcoder.PrepareFileTranscodeAsync(source, destination, profile);
        if (!prepared.CanTranscode)
        {
            Log.Warning("Media: the video cannot be transcoded ({Reason})", prepared.FailureReason);
            throw new MediaToolException(prepared.FailureReason == TranscodeFailureReason.CodecNotFound ? MediaToolException.CannotEncode : MediaToolException.Unsupported);
        }
        try
        {
            await prepared.TranscodeAsync().AsTask(cancel, new Progress<double>(p => progress?.Report(Math.Clamp(p / 100.0, 0, 1))));
        }
        catch (TaskCanceledException)
        {
            throw new OperationCanceledException(cancel);
        }
    }
}
