// SPDX-License-Identifier: GPL-3.0-or-later
// Plays the editor's sound while the preview runs: the recording's system and microphone files, mixed with the same plan the export
// uses (gains, mutes, trim and cuts), so what is heard is what is exported. WASAPI pulls the mixer on its own thread; the playhead
// moving (a seek, a cut ahead) repositions it.
using System.IO;
using NAudio.Wave;
using Notchly.Core.Recorder;
using Serilog;

namespace Notchly.App.Recorder;

internal sealed class RecorderPreviewAudio : IDisposable
{
    private const int SampleRate = 48_000;
    private readonly RecordingTake _take;
    private readonly object _gate = new();
    private readonly List<IDisposable> _sources = [];
    private AudioMixer? _mixer;
    private WasapiPlayer? _player;
    private bool _playing, _disposed;

    public RecorderPreviewAudio(RecordingTake take) => _take = take;

    /// <summary>Whether anything is left to hear with the current document.</summary>
    public bool HasSound => _mixer is not null;

    /// <summary>Builds the mix for a document; the playhead (edited seconds) is kept.</summary>
    public void Rebuild(RecorderEditDocument document, double duration, double editedSeconds)
    {
        lock (_gate)
        {
            foreach (var source in _sources) source.Dispose();
            _sources.Clear();
            var inputs = new List<AudioMixInput>();
            var files = _take.Files;
            if (document.KeepsSystemAudio && File.Exists(files.SystemAudio)) inputs.Add(Input(files.SystemAudio, document.SystemAudioGain));
            if (document.KeepsMicrophone && File.Exists(files.Microphone)) inputs.Add(Input(files.Microphone, document.MicrophoneGain));
            _mixer = inputs.Count == 0 ? null
                : new AudioMixer(new AudioMixPlan(inputs, document.KeptRanges(duration).Select(r => (r.Lower, r.Upper)).ToList(), 1, SampleRate));
            _mixer?.Seek((long)(editedSeconds * SampleRate));
        }
    }

    private AudioMixInput Input(string path, double gain)
    {
        var source = new AudioWavSource(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        _sources.Add(source);
        return new AudioMixInput(source, gain);
    }

    public async void Play(double editedSeconds)
    {
        lock (_gate)
        {
            if (_mixer is null || _disposed) return;
            _mixer.Seek((long)(editedSeconds * SampleRate));
            _playing = true;
        }
        try
        {
            if (_player is null)
            {
                var player = await new WasapiPlayerBuilder().BuildAsync();
                player.Init(new MixerProvider(this));
                lock (_gate) { if (_disposed) { player.Dispose(); return; } _player = player; }
            }
            if (_playing) _player.Play();
        }
        catch (Exception e)
        {
            Log.Debug(e, "Recorder: the preview sound could not start");
        }
    }

    public void Pause()
    {
        _playing = false;
        try { _player?.Pause(); } catch (Exception) { }
    }

    public void Seek(double editedSeconds)
    {
        lock (_gate) _mixer?.Seek((long)(editedSeconds * SampleRate));
    }

    private int Pull(Span<byte> buffer)
    {
        lock (_gate)
        {
            if (_mixer is null || !_playing)
            {
                buffer.Clear();
                return buffer.Length;
            }
            var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer);
            var frames = _mixer.Read(floats);
            var written = frames * 2;
            if (written < floats.Length) floats[written..].Clear();
            return buffer.Length;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _playing = false;
        }
        var player = _player;
        _player = null;
        if (player is not null)
            _ = Task.Run(() => { try { player.Stop(); } catch (Exception) { } player.Dispose(); });
        foreach (var source in _sources) source.Dispose();
        _sources.Clear();
    }

    private sealed class MixerProvider(RecorderPreviewAudio owner) : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);
        public int Read(Span<byte> buffer) => owner.Pull(buffer);
    }
}
