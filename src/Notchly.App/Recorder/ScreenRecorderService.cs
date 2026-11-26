// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's ScreenRecorderService: one global shortcut that starts, stops or cancels a recording; the chooser's Record tab
// hands it the picked area, window or display; a countdown; then the picture (Windows.Graphics.Capture to an H.264 master), the sound
// (loopback and microphone to their own WAV files), the pointer and key times, the floating pill, a free-space watchdog and a block
// on system sleep. A stopped recording is a "take" folder the editor works from. The decisions (timing, naming, thresholds) are Core's.
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Notchly.App.Platform;
using Notchly.App.Platform.Capture;
using Notchly.App.Platform.Recording;
using Notchly.App.Platform.Windowing;
using Notchly.App.Screenshots;
using Notchly.App.Shell;
using Notchly.App.Tools;
using Notchly.Core.Capture;
using Notchly.Core.Features;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;
using Notchly.Core.Settings;
using Notchly.Core.Shortcuts;
using Serilog;

namespace Notchly.App.Recorder;

internal sealed class ScreenRecorderService : IFeatureService
{
    private enum Phase { Idle, Countdown, Starting, Recording, Finishing }

    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;

    private readonly App _app;
    private readonly SettingsStore _settings;
    private readonly Dispatcher _dispatcher;
    private readonly CaptureCountdown _countdown;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private string _registeredShortcut = "";
    private IDisposable? _hotkey;
    private CountdownHud? _hud;
    private Phase _phase = Phase.Idle;
    private int _generation;
    private Session? _session;

    public ScreenRecorderService(App app)
    {
        _app = app;
        _settings = app.Settings;
        _dispatcher = app.Dispatcher;
        _countdown = new CaptureCountdown(remaining =>
        {
            _hud ??= new CountdownHud();
            _hud.Show(remaining);
        });
        _tick.Tick += (_, _) => { _countdown.Tick(); if (!_countdown.IsActive) { _tick.Stop(); CloseHud(); } };
        _watch.Tick += (_, _) => Watch();
        _ = Task.Run(() => SweepTakes());
    }

    /// <summary>A recording is counting down, starting, running or being finished: the chooser keeps out of its way.</summary>
    public bool IsActive => _phase != Phase.Idle;

    public bool IsRecording => _phase == Phase.Recording;

    public bool IsPaused => _session?.Video.IsPaused == true;

    /// <summary>The elapsed time label while recording, else null.</summary>
    public string? ElapsedLabel => _phase == Phase.Recording && _session is { } s ? RecorderSupport.ElapsedLabel((int)s.Video.Elapsed.TotalSeconds) : null;

    public bool ShortcutUnavailable => _registeredShortcut.Length > 0 && _hotkey is null;

    public event Action? StateChanged;

    public void Sync()
    {
        var wanted = _settings.GetBool(DefaultsKey.RecorderShortcutEnabled) ? _settings.GetString(DefaultsKey.RecorderShortcut) : "";
        if (wanted == _registeredShortcut) return;
        _hotkey?.Dispose();
        _hotkey = null;
        if (wanted.Length > 0 && Shortcut.Parse(wanted) is { } shortcut)
            _hotkey = _app.Hotkeys.Register(shortcut, () => _dispatcher.BeginInvoke(() => Toggle(fromShortcut: true)));
        _registeredShortcut = wanted;
    }

    // MARK: Starting and stopping

    /// <summary>
    /// The shortcut, the launcher tile and the command bar all land here: it stops a running recording, cancels a countdown or an
    /// open chooser, or opens the chooser (or starts at once on the last area when the menu is turned off and none is needed).
    /// </summary>
    public void Toggle(bool fromShortcut = false)
    {
        switch (_phase)
        {
            case Phase.Recording: Stop(); return;
            case Phase.Starting: Cancel(); return;
            case Phase.Finishing: return;
            case Phase.Countdown: Cancel(); return;
        }
        var screenshots = _app.Features.Get<ScreenshotService>(AppFeature.Screenshot);
        if (screenshots is not null) screenshots.CaptureArea(fromShortcut, ScreenCaptureTool.Recording);
        else OpenOwnChooser(fromShortcut);
    }

    /// <summary>The chooser when the screenshot feature is not installed: the Record tab alone.</summary>
    private void OpenOwnChooser(bool fromShortcut)
    {
        var audio = Audio();
        var options = new ScreenshotOverlayOptions
        {
            Tools = [ScreenCaptureTool.Recording], Tool = ScreenCaptureTool.Recording, Frozen = false, Audio = audio,
            HighlightWindows = _settings.GetBool(DefaultsKey.ScreenshotHighlightWindows),
            ShowLastRegion = false,
        };
        var overlay = new ScreenshotOverlay(options);
        ScreenshotPick? pick = null;
        overlay.Picked += p => pick = p;
        overlay.Closed += () => { if (pick is not null) _dispatcher.BeginInvoke(() => Begin(pick)); };
        try { if (!overlay.Open()) QuickToolHud.Show("The screen could not be read"); }
        catch (Exception e) { Log.Warning(e, "The recording chooser could not open"); }
    }

    /// <summary>The two sound switches for the chooser, written through to the settings as upstream does.</summary>
    public RecorderAudioChoice Audio()
    {
        var choice = new RecorderAudioChoice { SystemAudio = _settings.GetBool(DefaultsKey.RecorderSystemAudio), Microphone = _settings.GetBool(DefaultsKey.RecorderMicrophone) };
        choice.Changed += () =>
        {
            _settings.Set(DefaultsKey.RecorderSystemAudio, choice.SystemAudio);
            _settings.Set(DefaultsKey.RecorderMicrophone, choice.Microphone);
        };
        return choice;
    }

    /// <summary>The chooser returned an area, a window or a display: count down, then start.</summary>
    public void Begin(ScreenshotPick pick)
    {
        if (_phase != Phase.Idle) return;
        if (!WindowCapture.IsSupported) { QuickToolHud.Show("Recording needs Windows 10 version 2004 or later"); return; }
        var free = FreeBytes(TakeRoot());
        if (!RecorderSupport.CanStart(free)) { QuickToolHud.Show("Not enough space to record"); return; }
        _phase = Phase.Countdown;
        var generation = ++_generation;
        var delay = RecorderSupport.SanitizedCountdown(_settings.GetInt(DefaultsKey.RecorderCountdown));
        StateChanged?.Invoke();
        if (_countdown.Start(delay, () => _ = StartAsync(pick, generation))) _tick.Start();
    }

    private void Cancel()
    {
        _generation++;
        _countdown.Cancel();
        _tick.Stop();
        CloseHud();
        if (_phase is Phase.Countdown or Phase.Starting) _phase = Phase.Idle;
        StateChanged?.Invoke();
    }

    private async Task StartAsync(ScreenshotPick pick, int generation)
    {
        CloseHud();
        _tick.Stop();
        if (!RecorderSupport.PendingStartIsAuthorized(generation, _generation, _settings.IsAvailable(AppFeature.ScreenRecorder))) { _phase = Phase.Idle; return; }
        _phase = Phase.Starting;
        Session? session = null;
        try
        {
            // The chooser and the countdown leave the screen first, so the take does not open on the picker.
            await Task.Delay(160);
            session = await BuildSessionAsync(pick);
            if (!RecorderSupport.PendingStartIsAuthorized(generation, _generation, _settings.IsAvailable(AppFeature.ScreenRecorder)))
            {
                await session.AbandonAsync();
                _phase = Phase.Idle;
                return;
            }
            _session = session;
            _phase = Phase.Recording;
            SetSleepBlocked(true);
            session.ShowChrome(this);
            _watch.Start();
            _app.Features.Get<Island.IslandService>(AppFeature.Notch)?.ReactTo(Notchly.Core.Notch.Mascot.MascotMoment.Screenshot);
            StateChanged?.Invoke();
        }
        catch (Exception e)
        {
            Log.Warning(e, "The recording could not start");
            if (session is not null) await session.AbandonAsync();
            _session = null;
            _phase = Phase.Idle;
            QuickToolHud.Show(e is InvalidOperationException ? e.Message : "The recording could not start");
            StateChanged?.Invoke();
        }
    }

    private async Task<Session> BuildSessionAsync(ScreenshotPick pick)
    {
        var display = Displays.All().FirstOrDefault(d => d.DeviceName == pick.DisplayId)
                      ?? Displays.AtPoint((pick.Area.Left + pick.Area.Right) / 2, (pick.Area.Top + pick.Area.Bottom) / 2)
                      ?? Displays.All().First();
        var fps = RecorderSupport.SanitizedFrameRate(_settings.GetInt(DefaultsKey.RecorderFrameRate));
        var borderless = await WindowCapture.AllowBorderlessAsync();
        Windows.Graphics.Capture.GraphicsCaptureItem? item;
        PixelBox? crop = null;
        Func<Native.RECT> areaOnScreen;
        string? windowOwnerName = null;
        uint? windowProcess = null;
        if (pick.Window is { } window)
        {
            item = CaptureItems.ForWindow(window.Handle);
            var handle = window.Handle;
            areaOnScreen = () => WindowFrame(handle) ?? window.Bounds;
            windowProcess = (uint)window.ProcessId;
            windowOwnerName = window.Title;
        }
        else
        {
            item = CaptureItems.ForMonitor(display.Handle);
            var bounds = new RectD(0, 0, display.Bounds.Width, display.Bounds.Height);
            var wanted = new RectD(pick.Area.Left - display.Bounds.Left, pick.Area.Top - display.Bounds.Top, pick.Area.Width, pick.Area.Height);
            var snapped = RecorderSupport.SnappedPixelRect(wanted, bounds);
            crop = new PixelBox((int)snapped.X, (int)snapped.Y, (int)snapped.Width, (int)snapped.Height);
            var area = new Native.RECT { Left = display.Bounds.Left + crop.Value.X, Top = display.Bounds.Top + crop.Value.Y, Right = display.Bounds.Left + crop.Value.X + crop.Value.Width, Bottom = display.Bounds.Top + crop.Value.Y + crop.Value.Height };
            areaOnScreen = () => area;
        }
        if (item is null) throw new InvalidOperationException("Windows could not capture that. Try another area.");

        var folder = Path.Combine(TakeRoot(), RecorderTakeRules.FolderName(Guid.NewGuid()));
        Directory.CreateDirectory(folder);
        var files = new RecorderTakeFiles(folder);
        var size = crop is { } c ? new SizeD(c.Width, c.Height) : new SizeD(item.Size.Width, item.Size.Height);
        var even = RecorderSupport.EvenSize(size);
        var bitrate = RecorderSupport.AverageBitRate((int)even.Width, (int)even.Height, fps, RecorderQuality.High);
        var video = new ScreenVideoRecorder(new VideoRecordingOptions(item, crop, fps, bitrate, files.Video, borderless));
        var session = new Session(folder, files, video, display, pick.Window is not null, areaOnScreen);
        video.Failed += e => _dispatcher.BeginInvoke(() => { Log.Warning(e, "Recording failed"); if (_session == session) Stop(); });
        video.Ended += _ => _dispatcher.BeginInvoke(() => { if (_session == session && _phase == Phase.Recording) Stop(); });
        try
        {
            await video.StartAsync();
            var wantsSystem = _settings.GetBool(DefaultsKey.RecorderSystemAudio);
            var wantsMic = _settings.GetBool(DefaultsKey.RecorderMicrophone);
            if (wantsSystem || wantsMic)
            {
                session.Audio = new RecordingAudio(
                    wantsSystem ? files.SystemAudio : null, wantsMic ? files.Microphone : null, video.RecordingTimeAt,
                    windowProcess, _settings.GetString(DefaultsKey.RecorderMicrophoneDevice));
                await session.Audio.StartAsync();
                if (wantsMic && session.Audio.MicrophoneUnavailable) QuickToolHud.Show("Microphone unavailable");
            }
            session.Pointer = new PointerSampler(areaOnScreen, () => video.IsPaused ? null : (double?)video.Elapsed.TotalSeconds);
            session.Pointer.Start();
        }
        catch
        {
            await session.AbandonAsync();
            throw;
        }
        return session;
    }

    private static Native.RECT? WindowFrame(IntPtr handle) =>
        Native.DwmGetWindowRect(handle, 9, out var rect, Marshal.SizeOf<Native.RECT>()) == 0 ? rect : null;

    public void TogglePause()
    {
        if (_session is not { } session || _phase != Phase.Recording) return;
        if (session.Video.IsPaused) session.Video.Resume(); else session.Video.Pause();
        session.Pill?.SetPaused(session.Video.IsPaused);
        StateChanged?.Invoke();
    }

    /// <summary>Stops the recording and hands the take on.</summary>
    public void Stop() => _ = StopAsync(stoppedForDisk: false);

    private async Task StopAsync(bool stoppedForDisk)
    {
        if (_phase != Phase.Recording || _session is not { } session) return;
        _phase = Phase.Finishing;
        _watch.Stop();
        session.CloseChrome();
        StateChanged?.Invoke();
        RecordingTake? take = null;
        try
        {
            take = await session.FinishAsync(stoppedForDisk);
        }
        catch (Exception e)
        {
            Log.Warning(e, "The recording could not be finished");
            QuickToolHud.Show("The recording could not be saved");
        }
        finally
        {
            SetSleepBlocked(false);
            _session = null;
            _phase = Phase.Idle;
            StateChanged?.Invoke();
        }
        if (take is not null) Deliver(take);
    }

    private void Watch()
    {
        if (_session is not { } session || _phase != Phase.Recording) return;
        session.Pill?.SetElapsed(RecorderSupport.ElapsedLabel((int)session.Video.Elapsed.TotalSeconds));
        if (++session.Ticks % 4 != 0) return;
        if (RecorderSupport.ShouldStopForDisk(FreeBytes(session.Folder))) _ = StopAsync(stoppedForDisk: true);
    }

    // MARK: After the recording

    /// <summary>
    /// Hands a finished take on, as upstream does: the editor opens on it, unless that was switched off (or the disk ran out), when it is
    /// exported as it is and the take is thrown away.
    /// </summary>
    private void Deliver(RecordingTake take)
    {
        if (take.StoppedForDisk) QuickToolHud.Show("Recording stopped, the disk is almost full");
        Taken?.Invoke(take);
        if (_settings.GetBool(DefaultsKey.RecorderOpenEditor) && !take.StoppedForDisk) { RecorderEditorWindow.OpenTake(_app, take); return; }
        _ = SaveDirectlyAsync(take);
    }

    /// <summary>A take is ready to edit or save.</summary>
    public event Action<RecordingTake>? Taken;

    private async Task SaveDirectlyAsync(RecordingTake take)
    {
        try
        {
            QuickToolHud.Show("Saving the recording…");
            var duration = take.Duration.TotalSeconds;
            var track = File.Exists(take.Files.Pointer) ? RecorderPointerTrack.Decoded(File.ReadAllBytes(take.Files.Pointer)) : new RecorderPointerTrack();
            var typing = File.Exists(take.Files.Typing) ? RecorderTypingTrack.Decoded(File.ReadAllBytes(take.Files.Typing)) : new RecorderTypingTrack();
            var zooms = _settings.GetBool(DefaultsKey.RecorderAutomaticZoom)
                ? RecorderMotion.ZoomSegments(track.Clicks, typing.Times, duration)
                    .Select(z => new RecorderTimeline.ZoomSegment(Guid.NewGuid(), z.Start, z.End, RecorderSupport.DefaultZoomAmount)).ToList()
                : [];
            var document = new RecorderEditDocument { KeepsSystemAudio = take.HasSystemAudio, KeepsMicrophone = take.HasMicrophone, ZoomSegments = zooms, ZoomsGenerated = true }
                .Applying(RecorderLook.Clean).Sanitized(duration);
            var (folder, name) = RecorderNaming.ResolveDestination(_settings.GetString(DefaultsKey.RecorderSaveFolder), null, DateTime.Now, "mp4",
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Directory.Exists, File.Exists);
            var path = Path.Combine(folder, name);
            var fps = RecorderSupport.SanitizedFrameRate(_settings.GetInt(DefaultsKey.RecorderFrameRate));
            await RecordingExporter.ExportAsync(new ExportRequest(take, document, track, duration, path, RecorderExportFormat.Video, fps), null, CancellationToken.None);
            using (var frames = SequentialFrames.Open(take.Files.Video))
                if (frames?.FrameAt(0.05) is { } frame) _app.Captures.AddRecording(path, new CapturedImage(frame.Bgra, frame.Width, frame.Height, frame.Width * 4));
            if (_settings.GetBool(DefaultsKey.ScreenshotAddToShelf) && _settings.IsAvailable(AppFeature.Shelf)) _app.Shelf.AddFiles([path]);
            QuickToolHud.Show("Saved " + name);
            try { Directory.Delete(take.Folder, true); } catch (IOException) { }
        }
        catch (Exception e)
        {
            // Nothing is lost: the editor opens on the take so it can be saved by hand.
            Log.Warning(e, "The recording could not be saved directly");
            _dispatcher.Invoke(() => RecorderEditorWindow.OpenTake(_app, take));
        }
    }

    // MARK: Leftovers

    /// <summary>
    /// Deletes takes nobody is editing any more (a crash, a power cut, an editor that could not delete): a finished one after a day, one
    /// that never got its picture after an hour. Also the temporary copies made for the clipboard. Returns how many takes went.
    /// </summary>
    public static int SweepTakes()
    {
        var removed = 0;
        try
        {
            var root = TakeRoot();
            if (!Directory.Exists(root)) return 0;
            var owned = RecorderEditorWindow.OpenFolders().Select(f => RecorderTakeRules.TakeId(Path.GetFileName(f.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))).OfType<Guid>().ToHashSet();
            var facts = new List<RecorderTakeFacts>();
            foreach (var folder in Directory.EnumerateDirectories(root))
            {
                if (RecorderTakeRules.TakeId(Path.GetFileName(folder)) is not { } id) continue;
                var video = new RecorderTakeFiles(folder).Video;
                facts.Add(new RecorderTakeFacts(id, File.Exists(video) ? File.GetLastWriteTime(video) : null, Directory.GetCreationTime(folder)));
            }
            foreach (var id in RecorderTakeRules.OrphanTakeIds(facts, DateTime.Now, owned))
            {
                try { Directory.Delete(Path.Combine(root, RecorderTakeRules.FolderName(id)), true); removed++; } catch (IOException) { }
            }
            if (Directory.Exists(RecorderStore.CopiesFolder))
                foreach (var file in Directory.EnumerateFiles(RecorderStore.CopiesFolder).Where(f => DateTime.Now - File.GetLastWriteTime(f) > TimeSpan.FromHours(24)))
                    try { File.Delete(file); } catch (IOException) { }
        }
        catch (Exception e) { Log.Debug(e, "Recorder: leftover takes could not be swept"); }
        return removed;
    }

    // MARK: Helpers

    internal static string TakeRoot() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notchly", "Recorder");

    private static long FreeBytes(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
        }
        catch (Exception) { return long.MaxValue; }
    }

    private void CloseHud()
    {
        _hud?.Close();
        _hud = null;
    }

    private static void SetSleepBlocked(bool blocked) => SetThreadExecutionState(blocked ? EsContinuous | EsSystemRequired : EsContinuous);

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    public void Dispose()
    {
        _hotkey?.Dispose();
        _watch.Stop();
        _tick.Stop();
        CloseHud();
        if (_session is { } session)
        {
            session.CloseChrome();
            _ = session.AbandonAsync();
        }
        _session = null;
    }

    // MARK: One recording

    private sealed class Session(string folder, RecorderTakeFiles files, ScreenVideoRecorder video, DisplayInfo display, bool isWindow, Func<Native.RECT> area)
    {
        public string Folder { get; } = folder;
        public RecorderTakeFiles Files { get; } = files;
        public ScreenVideoRecorder Video { get; } = video;
        public RecordingAudio? Audio { get; set; }
        public PointerSampler? Pointer { get; set; }
        public RecorderPill? Pill { get; private set; }
        public int Ticks { get; set; }
        private RecordingGuideWindow? _guide;

        public void ShowChrome(ScreenRecorderService owner)
        {
            if (!isWindow) { _guide = new RecordingGuideWindow(area(), display); _guide.Show(); }
            Pill = new RecorderPill(owner.TogglePause, owner.Stop);
            Pill.PlaceOn(display);
        }

        public void CloseChrome()
        {
            try { Pill?.Close(); } catch (Exception) { }
            try { _guide?.Close(); } catch (Exception) { }
            Pill = null;
            _guide = null;
        }

        public async Task<RecordingTake> FinishAsync(bool stoppedForDisk)
        {
            var (samples, clicks, keys) = Pointer?.Finish() ?? ([], [], []);
            var result = await Video.StopAsync();
            if (Audio is not null) await Audio.StopAsync(result.Duration.TotalSeconds);
            Video.Dispose();
            if (result.Frames == 0) throw new InvalidOperationException("The recording had no picture.");
            var track = new RecorderPointerTrack { Samples = samples, Clicks = clicks, SystemScale = 1, DisplayScale = display.Scale };
            await File.WriteAllBytesAsync(Files.Pointer, track.Encoded());
            await File.WriteAllBytesAsync(Files.Typing, new RecorderTypingTrack { Times = keys }.Encoded());
            return new RecordingTake(Folder, result.Duration, result.Width, result.Height, stoppedForDisk,
                Audio?.HasSystemAudio == true, Audio?.HasMicrophone == true, display.Scale);
        }

        public async Task AbandonAsync()
        {
            CloseChrome();
            try { Pointer?.Dispose(); } catch (Exception) { }
            try { if (Audio is not null) await Audio.StopAsync(); } catch (Exception) { }
            try { await Video.StopAsync(); } catch (Exception) { }
            try { Video.Dispose(); } catch (Exception) { }
            try { Directory.Delete(Folder, true); } catch (Exception) { }
        }
    }
}
