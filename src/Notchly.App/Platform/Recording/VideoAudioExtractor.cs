// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: pulls the sound track out of a video file into the 48 kHz stereo float WAV the recording editor keeps for a take's
// computer sound, so a video imported from elsewhere plays, mutes and exports with its own sound. Media Foundation's source reader
// decodes whatever the file holds and converts it to that format; only the few slots used are called, through their vtables.
using System.IO;
using System.Runtime.InteropServices;
using Notchly.Core.Recorder;

namespace Notchly.App.Platform.Recording;

internal static unsafe class VideoAudioExtractor
{
    private const uint FirstAudioStream = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE;
    private const uint EndOfStream = 0x2;
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid AudioMajor = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid FloatFormat = new("00000003-0000-0010-8000-00AA00389B71");
    private static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid SampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private static readonly Guid BlockAlign = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    private static readonly Guid BytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    private static readonly Guid Independent = new("c9173739-5e56-461c-b713-46fb995cb95f");
    private static bool _started;
    private static readonly object StartGate = new();

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

    private static IntPtr Slot(IntPtr instance, int index) => (*(IntPtr**)instance)[index];

    private static bool Startup()
    {
        lock (StartGate)
        {
            if (_started) return true;
            if (MFStartup(0x00020070, 0) < 0) return false;
            _started = true;
            return true;
        }
    }

    /// <summary>
    /// Writes the sound of <paramref name="videoPath"/> to <paramref name="wavPath"/> (48 kHz stereo float, gaps filled with silence so it
    /// lines up with the picture). False, and no file, when the video has no sound Windows can decode.
    /// </summary>
    public static bool Extract(string videoPath, string wavPath, CancellationToken cancel = default)
    {
        if (!Startup() || !File.Exists(videoPath)) return false;
        IntPtr reader = IntPtr.Zero, wanted = IntPtr.Zero;
        try
        {
            if (MFCreateSourceReaderFromURL(videoPath, IntPtr.Zero, out reader) < 0) return false;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, AllStreams, 0);
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, FirstAudioStream, 1) < 0) return false;

            if (MFCreateMediaType(out wanted) < 0) return false;
            var major = MajorType; var audio = AudioMajor; var subtype = Subtype; var floating = FloatFormat;
            var setGuid = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(wanted, 24);
            var setUInt = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(wanted, 21);
            var channels = Channels; var rate = SampleRate; var bits = BitsPerSample; var align = BlockAlign; var bytes = BytesPerSecond; var independent = Independent;
            if (setGuid(wanted, &major, &audio) < 0 || setGuid(wanted, &subtype, &floating) < 0) return false;
            if (setUInt(wanted, &channels, 2) < 0 || setUInt(wanted, &rate, 48000) < 0 || setUInt(wanted, &bits, 32) < 0
                || setUInt(wanted, &align, 8) < 0 || setUInt(wanted, &bytes, 48000 * 8) < 0 || setUInt(wanted, &independent, 1) < 0) return false;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(reader, 7))(reader, FirstAudioStream, IntPtr.Zero, wanted) < 0) return false;

            var format = WavFormat.Recorder;
            var written = 0L; // frames (one per sample time) written so far
            var temporary = wavPath + ".part";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    WavFile.WriteHeader(stream, format);
                    while (!cancel.IsCancellationRequested)
                    {
                        uint flags;
                        long stamp;
                        IntPtr sample = IntPtr.Zero;
                        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Slot(reader, 9))(
                            reader, FirstAudioStream, 0, null, &flags, &stamp, &sample);
                        if (hr < 0) break;
                        try
                        {
                            if ((flags & EndOfStream) != 0) break;
                            if (sample == IntPtr.Zero) continue;
                            var startFrame = (long)Math.Round(stamp / 1e7 * format.SampleRate);
                            // Silence for a late start or a gap, so the sound stays on the picture's clock.
                            if (startFrame > written + 2) WriteSilence(stream, startFrame - written);
                            if (startFrame > written) written = startFrame;
                            written += Append(stream, sample);
                        }
                        finally { if (sample != IntPtr.Zero) Marshal.Release(sample); }
                    }
                    WavFile.PatchSizes(stream);
                }
                if (cancel.IsCancellationRequested || written <= 0) { File.Delete(temporary); return false; }
                File.Move(temporary, wavPath, true);
                return true;
            }
            catch (Exception)
            {
                try { File.Delete(temporary); } catch (IOException) { }
                return false;
            }
        }
        finally
        {
            if (wanted != IntPtr.Zero) Marshal.Release(wanted);
            if (reader != IntPtr.Zero) Marshal.Release(reader);
        }
    }

    private static void WriteSilence(FileStream stream, long frames)
    {
        var block = new float[4800 * 2];
        while (frames > 0)
        {
            var now = (int)Math.Min(frames, 4800);
            WavFile.WriteSamples(stream, block.AsSpan(0, now * 2));
            frames -= now;
        }
    }

    /// <summary>Appends one decoded sample's float pairs; returns how many sample frames went in.</summary>
    private static long Append(FileStream stream, IntPtr sample)
    {
        IntPtr buffer;
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(sample, 41))(sample, &buffer) < 0) return 0;
        try
        {
            byte* data;
            uint maximum, length;
            if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &maximum, &length) < 0) return 0;
            try
            {
                var floats = (int)(length / 4) & ~1; // whole stereo pairs
                if (floats <= 0) return 0;
                WavFile.WriteSamples(stream, new ReadOnlySpan<float>(data, floats));
                return floats / 2;
            }
            finally { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer); }
        }
        finally { Marshal.Release(buffer); }
    }
}
