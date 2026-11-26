// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the sound half of a recording (upstream: RecorderSystemAudioTap and the microphone input of RecorderCaptureEngine).
// What the PC plays (WASAPI loopback of the default output, or just the recorded window's process) and the microphone are each
// written to a WAV file of their own in the take, 48 kHz stereo float. Every buffer carries the time WASAPI captured it, and Core's
// AudioChunkAligner places it on the recording's own time line (pauses cut out, gaps filled with silence), so a sample's place in the
// file is its time in the video. The editor mutes, adjusts and mixes them at export.
using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Notchly.Core.Recorder;
using Serilog;

namespace Notchly.App.Platform.Recording;

internal sealed class RecordingAudio
{
    private readonly Track? _system;
    private readonly Track? _microphone;

    /// <param name="systemPath">Where the output mix goes, or null for none.</param>
    /// <param name="microphonePath">Where the microphone goes, or null for none.</param>
    /// <param name="hostToRecording">Recording seconds for a host-clock time (null inside a pause).</param>
    /// <param name="windowProcess">When a window is recorded, only its process (and children) is heard.</param>
    /// <param name="microphoneDevice">An endpoint id, or empty for the default input.</param>
    public RecordingAudio(string? systemPath, string? microphonePath, Func<double, double?> hostToRecording, uint? windowProcess, string? microphoneDevice)
    {
        if (systemPath is not null) _system = new Track(systemPath, hostToRecording, builder => windowProcess is { } pid
            ? builder.WithProcessLoopback(pid, ProcessLoopbackMode.IncludeTargetProcessTree)
            : builder.WithLoopbackCapture());
        if (microphonePath is not null) _microphone = new Track(microphonePath, hostToRecording, builder =>
        {
            builder.WithDevice(MicrophoneEndpoint(microphoneDevice));
            return builder;
        });
    }

    public bool HasSystemAudio => _system?.Running == true;
    public bool HasMicrophone => _microphone?.Running == true;
    public bool MicrophoneUnavailable => _microphone is not null && !_microphone.Running;

    public async Task StartAsync()
    {
        // A source that cannot start is left out; the recording carries on with the rest.
        if (_system is not null) await _system.StartAsync("system audio");
        if (_microphone is not null) await _microphone.StartAsync("microphone");
    }

    /// <summary>Stops both, pads each file to <paramref name="recordingSeconds"/> and fixes its header.</summary>
    public async Task StopAsync(double? recordingSeconds = null)
    {
        if (_system is not null) await _system.StopAsync(recordingSeconds);
        if (_microphone is not null) await _microphone.StopAsync(recordingSeconds);
    }

    private static MMDevice MicrophoneEndpoint(string? id)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!string.IsNullOrEmpty(id))
            try { return enumerator.GetDevice(id); } catch (Exception) { }
        return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
    }

    private sealed class Track
    {
        private readonly string _path;
        private readonly Func<WasapiRecorderBuilder, WasapiRecorderBuilder> _configure;
        private readonly Func<double, double?> _hostToRecording;
        private readonly object _gate = new();
        private FileStream? _file;
        private WasapiRecorder? _recorder;
        private AudioChunkAligner? _aligner;
        private float[] _scratch = new float[48_000 * 2];
        private bool _stopped;

        public Track(string path, Func<double, double?> hostToRecording, Func<WasapiRecorderBuilder, WasapiRecorderBuilder> configure)
        {
            _path = path;
            _hostToRecording = hostToRecording;
            _configure = configure;
        }

        public bool Running { get; private set; }

        public async Task StartAsync(string what)
        {
            try
            {
                _file = new FileStream(_path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                WavFile.WriteHeader(_file, WavFormat.Recorder);
                _aligner = new AudioChunkAligner(_hostToRecording, samples => { lock (_gate) WavFile.WriteSamples(_file!, samples); });
                var builder = _configure(new WasapiRecorderBuilder()).WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2));
                _recorder = await builder.BuildAsync();
                _recorder.DataAvailable += OnData;
                _recorder.StartRecording();
                Running = true;
            }
            catch (Exception e)
            {
                Log.Warning(e, "Recorder: {What} could not be recorded", what);
                Running = false;
                Close();
            }
        }

        private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
        {
            if (_stopped || _aligner is null || _recorder is null || buffer.IsEmpty) return;
            var format = _recorder.WaveFormat;
            var host = qpcPosition / 1e7;
            var frames = buffer.Length / Math.Max(1, format.BlockAlign);
            if (frames == 0) return;
            if (_scratch.Length < frames * 2) _scratch = new float[frames * 2];
            var output = _scratch.AsSpan(0, frames * 2);
            if ((flags & AudioClientBufferFlags.Silent) != 0) output.Clear();
            else if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32) ToStereo(MemoryMarshal.Cast<byte, float>(buffer), format.Channels, output);
            else if (format.BitsPerSample == 16) ToStereo(MemoryMarshal.Cast<byte, short>(buffer), format.Channels, output);
            else return;
            try { _aligner.Add(host, output); }
            catch (Exception e) { Log.Debug(e, "Recorder: an audio buffer was dropped"); }
        }

        private static void ToStereo(ReadOnlySpan<float> input, int channels, Span<float> output)
        {
            for (var i = 0; i < output.Length / 2; i++)
            {
                output[i * 2] = input[i * channels];
                output[i * 2 + 1] = channels > 1 ? input[i * channels + 1] : input[i * channels];
            }
        }

        private static void ToStereo(ReadOnlySpan<short> input, int channels, Span<float> output)
        {
            for (var i = 0; i < output.Length / 2; i++)
            {
                output[i * 2] = input[i * channels] / 32768f;
                output[i * 2 + 1] = (channels > 1 ? input[i * channels + 1] : input[i * channels]) / 32768f;
            }
        }

        public async Task StopAsync(double? recordingSeconds)
        {
            _stopped = true;
            var recorder = _recorder;
            _recorder = null;
            if (recorder is not null)
            {
                recorder.DataAvailable -= OnData;
                // Stopping can wait on the capture thread.
                await Task.Run(() =>
                {
                    try { recorder.StopRecording(); } catch (Exception) { }
                    recorder.Dispose();
                });
            }
            try
            {
                if (_aligner is not null && recordingSeconds is { } seconds) _aligner.PadTo(seconds);
            }
            catch (Exception e) { Log.Debug(e, "Recorder: audio padding failed"); }
            Close();
        }

        private void Close()
        {
            lock (_gate)
            {
                if (_file is null) return;
                try { WavFile.PatchSizes(_file); } catch (Exception) { }
                try { _file.Dispose(); } catch (Exception) { }
                _file = null;
            }
        }
    }
}
