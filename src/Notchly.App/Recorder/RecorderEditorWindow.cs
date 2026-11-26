// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's RecorderEditorController window and RecorderEditorView: the preview with its transport, the timeline, the
// inspector, and Save / Save As / Copy. The preview draws every frame with the same renderer the export uses, from the master's
// pictures, with the mixed sound playing beside it. Closing deletes the take, after asking when nothing was saved.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Notchly.App.Platform.Capture;
using Notchly.App.Platform.Recording;
using Notchly.App.Tools;
using Notchly.Core;
using Notchly.Core.Features;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;
using Notchly.Core.Settings;
using Serilog;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using MessageBox = System.Windows.MessageBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.Recorder;

internal sealed class RecorderEditorWindow : FluentWindow
{
    private static readonly List<RecorderEditorWindow> Open = [];

    private readonly App _app;
    private readonly SettingsStore _settings;
    private readonly RecorderEditorSession _session;
    private readonly RecorderTimelineControl _timeline = new();
    private readonly RecorderInspector _inspector;
    private readonly RecorderPreviewAudio _audio;
    private readonly System.Windows.Controls.Image _preview = new() { Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly DispatcherTimer _audioDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private readonly TextBlock _timeLabel = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Button _play = new() { Padding = new Thickness(14, 6, 14, 6), MinWidth = 78 };
    private readonly Button _undo = new() { Content = "Undo", Padding = new Thickness(12, 6, 12, 6) };
    private readonly Button _redo = new() { Content = "Redo", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(4, 0, 0, 0) };
    private readonly ProgressBar _progress = new() { Width = 140, Height = 6, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _cancelExport = new() { Content = "Cancel", Padding = new Thickness(12, 6, 12, 6), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 8, 0) };
    private readonly List<Button> _exportButtons = [];
    private RenderTargetBitmap? _surface;
    private RecorderEditDocument _audioDocument;
    private CancellationTokenSource? _exportCancel;
    private double _edited, _clockBase;
    private int _shown = -1;
    private bool _playing, _dirty = true, _exported, _closing;

    private RecorderEditorWindow(App app, RecorderEditorSession session)
    {
        _app = app;
        _settings = app.Settings;
        _session = session;
        _audioDocument = session.Document;
        _audio = new RecorderPreviewAudio(session.Take);
        _audio.Rebuild(session.Document, session.Duration, 0);
        Title = "Edit recording";
        Width = 1240;
        Height = 820;
        MinWidth = 980;
        MinHeight = 620;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _inspector = new RecorderInspector(_settings, session, () => _timeline.Selected, PickPicture);
        _timeline.Attach(session, LoadWaveform(session.Take));
        _timeline.Seeked += source => { if (_playing) Pause(); SeekToSource(source); };
        _timeline.Scrubbing += () => { };
        _timeline.SelectionChanged += _inspector.Rebuild;
        session.Changed += OnSessionChanged;

        Content = BuildLayout();
        _timer.Tick += (_, _) => Tick();
        _audioDebounce.Tick += (_, _) => { _audioDebounce.Stop(); _audio.Rebuild(_session.Document, _session.Duration, _edited); _audioDocument = _session.Document; };
        _play.Click += (_, _) => TogglePlay();
        _undo.Click += (_, _) => { session.Undo(); _inspector.Rebuild(); };
        _redo.Click += (_, _) => { session.Redo(); _inspector.Rebuild(); };
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        Closed += (_, _) => Teardown();
        Loaded += (_, _) => { Render(force: true); UpdateChrome(); };
    }

    /// <summary>The take folders open editors are working on (never swept).</summary>
    public static IReadOnlyList<string> OpenFolders() => Open.Select(w => w._session.Take.Folder).ToList();

    /// <summary>Opens the editor for a take; an open one for the same take is brought forward.</summary>
    public static void OpenTake(App app, RecordingTake take)
    {
        if (Open.FirstOrDefault(w => w._session.Take.Folder == take.Folder) is { } existing) { existing.Activate(); return; }
        var session = RecorderEditorSession.Open(take, app.Settings.GetBool(DefaultsKey.RecorderAutomaticZoom));
        if (session is null)
        {
            QuickToolHud.Show("That recording could not be opened");
            return;
        }
        var window = new RecorderEditorWindow(app, session);
        Open.Add(window);
        window.Show();
    }

    // MARK: Layout

    private UIElement BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(16, 40, 16, 12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_undo);
        left.Children.Add(_redo);
        foreach (var (label, lane) in new[] { ("+ Cut", RecorderLane.Cut), ("+ Zoom", RecorderLane.Zoom), ("+ Caption", RecorderLane.Text), ("+ Picture", RecorderLane.Image), ("+ Blur", RecorderLane.Blur) })
        {
            var add = new Button { Content = label, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(lane == RecorderLane.Cut ? 16 : 4, 0, 0, 0) };
            var captured = lane;
            add.Click += (_, _) => AddItem(captured);
            left.Children.Add(add);
        }
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _cancelExport.Click += (_, _) => _exportCancel?.Cancel();
        right.Children.Add(_progress);
        right.Children.Add(_cancelExport);
        var copy = ExportButton("Copy", () => _ = ExportAsync(copyToClipboard: true));
        var saveAs = ExportButton("Save as…", () => _ = ExportAsync(askWhere: true));
        var save = ExportButton("Save", () => _ = ExportAsync());
        save.Appearance = ControlAppearance.Primary;
        foreach (var button in new[] { copy, saveAs, save }) { button.Margin = new Thickness(6, 0, 0, 0); right.Children.Add(button); }
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(left);
        Grid.SetRow(bar, 0);
        root.Children.Add(bar);

        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stage = new Border
        {
            CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x16)), Margin = new Thickness(0, 0, 12, 0),
            Child = _preview, ClipToBounds = true,
        };
        Grid.SetColumn(stage, 0);
        Grid.SetColumn(_inspector.Root, 1);
        middle.Children.Add(stage);
        middle.Children.Add(_inspector.Root);
        Grid.SetRow(middle, 1);
        root.Children.Add(middle);

        var transport = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
        transport.Children.Add(_play);
        transport.Children.Add(_timeLabel);
        Grid.SetRow(transport, 2);
        root.Children.Add(transport);
        Grid.SetRow(_timeline, 3);
        root.Children.Add(_timeline);
        return root;
    }

    private Wpf.Ui.Controls.Button ExportButton(string text, Action click)
    {
        var button = new Wpf.Ui.Controls.Button { Content = text, Padding = new Thickness(14, 6, 14, 6) };
        button.Click += (_, _) => click();
        _exportButtons.Add(button);
        return button;
    }

    private string? PickPicture()
    {
        var dialog = new OpenFileDialog { Title = "Choose a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private static WaveformPeaksView? LoadWaveform(RecordingTake take)
    {
        try
        {
            const int bins = 600;
            var peak = new float[bins];
            var any = false;
            foreach (var path in new[] { take.Files.SystemAudio, take.Files.Microphone })
            {
                if (!File.Exists(path)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var source = new AudioWavSource(stream, leaveOpen: true);
                var computed = WaveformPeaks.Compute(source, bins);
                for (var i = 0; i < bins && i < computed.Length; i++) peak[i] = Math.Max(peak[i], computed[i].Peak);
                any = true;
            }
            return any ? new WaveformPeaksView(peak) : null;
        }
        catch (Exception e)
        {
            Log.Debug(e, "Recorder: the waveform could not be read");
            return null;
        }
    }

    // MARK: Playback

    private double EditedDuration => _session.Document.OutputDuration(_session.Duration);

    /// <summary>The edited time of a moment of the recording (inside a cut, the moment the cut ends).</summary>
    private double EditedFor(double source)
    {
        var document = _session.Document;
        var elapsed = 0.0;
        foreach (var range in document.KeptRanges(_session.Duration))
        {
            if (source < range.Lower) return elapsed;
            if (source <= range.Upper) return elapsed + (source - range.Lower);
            elapsed += range.Upper - range.Lower;
        }
        return elapsed;
    }

    private double SourceFor(double edited)
    {
        var document = _session.Document;
        return RecorderTimeline.SourceTime(edited, document.Trim(_session.Duration), RecorderTimeline.Normalized(document.Cuts, _session.Duration));
    }

    private void SeekToSource(double source)
    {
        _edited = Math.Clamp(EditedFor(source), 0, EditedDuration);
        _audio.Seek(_edited);
        Render(force: false);
        UpdateTimeLabel();
    }

    private void TogglePlay()
    {
        if (_playing) Pause();
        else Play();
    }

    private void Play()
    {
        if (_session.Plan is null) return;
        if (_edited >= EditedDuration - 0.05) _edited = 0;
        _clockBase = _edited;
        _clock.Restart();
        _playing = true;
        _audio.Play(_edited);
        _timer.Start();
        UpdateChrome();
    }

    private void Pause()
    {
        _playing = false;
        _timer.Stop();
        _clock.Stop();
        _audio.Pause();
        UpdateChrome();
    }

    private void Tick()
    {
        if (!_playing) return;
        _edited = _clockBase + _clock.Elapsed.TotalSeconds;
        if (_edited >= EditedDuration)
        {
            _edited = EditedDuration;
            Pause();
        }
        Render(force: false);
        UpdateTimeLabel();
    }

    private void OnSessionChanged()
    {
        _dirty = true;
        if (_edited > EditedDuration) _edited = EditedDuration;
        if (_session.Document.AffectsAudio(_audioDocument) || _session.Document.AffectsTiming(_audioDocument))
        {
            _audioDebounce.Stop();
            _audioDebounce.Start();
        }
        Render(force: true);
        UpdateChrome();
        UpdateTimeLabel();
    }

    // MARK: Drawing the preview

    private void Render(bool force)
    {
        var plan = _session.Plan;
        var renderer = _session.Renderer;
        if (plan is null || renderer is null) return;
        var frame = plan.FrameAt(_edited);
        if (!force && !_dirty && frame == _shown) return;
        var state = plan.At(frame);
        var picture = _session.FrameAt(state.SourceTime);
        if (picture is null) return;
        var k = Math.Min(1, 1280 / Math.Max(plan.CanvasSize.Width, plan.CanvasSize.Height));
        var width = Math.Max(2, (int)Math.Round(plan.CanvasSize.Width * k));
        var height = Math.Max(2, (int)Math.Round(plan.CanvasSize.Height * k));
        if (_surface is null || _surface.PixelWidth != width || _surface.PixelHeight != height)
        {
            _surface = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            _preview.Source = _surface;
        }
        _surface.Clear();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) renderer.Draw(dc, frame, picture, k);
        _surface.Render(visual);
        _shown = frame;
        _dirty = false;
        _timeline.Playhead = state.SourceTime;
    }

    private void UpdateTimeLabel() =>
        _timeLabel.Text = $"{RecorderSupport.ElapsedLabel((int)_edited)} / {RecorderSupport.ElapsedLabel((int)Math.Round(EditedDuration))}";

    private void UpdateChrome()
    {
        _play.Content = _playing ? "Pause" : "Play";
        _undo.IsEnabled = _session.CanUndo;
        _redo.IsEnabled = _session.CanRedo;
        foreach (var button in _exportButtons) button.IsEnabled = _exportCancel is null;
    }

    // MARK: Editing

    private void AddItem(RecorderLane lane)
    {
        var source = _timeline.Playhead;
        string? picture = null;
        if (lane == RecorderLane.Image && (picture = PickPicture()) is null) return;
        var (document, added) = RecorderEditOps.Add(_session.Document, lane, source, _session.Duration, picture);
        if (added is null)
        {
            QuickToolHud.Show(lane == RecorderLane.Zoom ? "There is no room for a zoom here" : "That could not be added here");
            return;
        }
        _session.Commit(document);
        _timeline.Select(added);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var typing = Keyboard.FocusedElement is System.Windows.Controls.TextBox or Wpf.Ui.Controls.TextBox;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && e.Key == Key.S) { _ = ExportAsync(askWhere: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; return; }
        if (ctrl && e.Key == Key.C && !typing && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) { _ = ExportAsync(copyToClipboard: true); e.Handled = true; return; }
        if (typing) return;
        if (ctrl && e.Key == Key.Z) { _session.Undo(); _inspector.Rebuild(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y) { _session.Redo(); _inspector.Rebuild(); e.Handled = true; }
        else if (e.Key == Key.Space) { TogglePlay(); e.Handled = true; }
        else if (e.Key == Key.Escape) { _timeline.Select(null); e.Handled = true; }
        else if (e.Key == Key.Delete && _timeline.Selected is { } item)
        {
            _session.Commit(RecorderEditOps.Remove(_session.Document, item));
            _timeline.Select(null);
            e.Handled = true;
        }
    }

    // MARK: Saving

    private async Task ExportAsync(bool askWhere = false, bool copyToClipboard = false)
    {
        if (_exportCancel is not null) return;
        if (_playing) Pause();
        _session.WriteDocument();
        var document = _session.Document;
        var format = document.ResolvedExportFormat;
        var extension = format == RecorderExportFormat.Gif ? "gif" : "mp4";
        string destination;
        if (copyToClipboard)
        {
            var copies = Path.Combine(RecorderStore.CopiesFolder);
            Directory.CreateDirectory(copies);
            destination = Path.Combine(copies, RecorderNaming.FileName(null, DateTime.Now, extension));
        }
        else if (askWhere)
        {
            var (folder, name) = Resolve(extension);
            var dialog = new SaveFileDialog { Title = "Save recording", FileName = name, InitialDirectory = folder, Filter = format == RecorderExportFormat.Gif ? "GIF|*.gif" : "MP4 video|*.mp4", DefaultExt = extension };
            if (dialog.ShowDialog(this) != true) return;
            destination = dialog.FileName;
        }
        else
        {
            var (folder, name) = Resolve(extension);
            destination = Path.Combine(folder, name);
        }

        _exportCancel = new CancellationTokenSource();
        _progress.Value = 0;
        _progress.Visibility = _cancelExport.Visibility = Visibility.Visible;
        UpdateChrome();
        try
        {
            var fps = RecorderSupport.SanitizedFrameRate(_settings.GetInt(DefaultsKey.RecorderFrameRate));
            var request = new ExportRequest(_session.Take, document, _session.Track, _session.Duration, destination, format, fps);
            await RecordingExporter.ExportAsync(request, new Progress<double>(p => _progress.Value = p), _exportCancel.Token);
            _exported = true;
            if (copyToClipboard)
            {
                var files = new System.Collections.Specialized.StringCollection { destination };
                Clipboard.SetFileDropList(files);
                QuickToolHud.Show(extension == "gif" ? "GIF copied" : "Video copied");
            }
            else
            {
                AddToHistory(destination);
                QuickToolHud.Show("Saved " + Path.GetFileName(destination));
                if (_settings.GetBool(DefaultsKey.ScreenshotAddToShelf) && _settings.IsAvailable(AppFeature.Shelf)) _app.Shelf.AddFiles([destination]);
            }
        }
        catch (OperationCanceledException) { QuickToolHud.Show("Export cancelled"); }
        catch (Exception e)
        {
            Log.Warning(e, "The recording could not be exported");
            QuickToolHud.Show("The recording could not be saved");
        }
        finally
        {
            _exportCancel?.Dispose();
            _exportCancel = null;
            _progress.Visibility = _cancelExport.Visibility = Visibility.Collapsed;
            UpdateChrome();
        }
    }

    private (string Folder, string Name) Resolve(string extension) => RecorderNaming.ResolveDestination(
        _settings.GetString(DefaultsKey.RecorderSaveFolder), null, DateTime.Now, extension,
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Directory.Exists, File.Exists);

    private void AddToHistory(string path)
    {
        try
        {
            var trim = _session.Document.Trim(_session.Duration);
            if (_session.FrameAt(trim.Start + 0.05) is not { } frame) return;
            var image = new CapturedImage(frame.Bgra, frame.Width, frame.Height, frame.Width * 4);
            _app.Captures.AddRecording(path, image);
        }
        catch (Exception e) { Log.Debug(e, "Recorder: the recording could not be added to the history"); }
    }

    // MARK: Closing

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closing) return;
        if (_exportCancel is not null)
        {
            e.Cancel = true;
            QuickToolHud.Show("Wait for the export, or cancel it first");
            return;
        }
        if (!_exported)
        {
            var answer = MessageBox.Show(this, "Close without saving this recording?\n\nThe recording is deleted when the editor closes.", "Edit recording",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
        }
        _closing = true;
    }

    private void Teardown()
    {
        Open.Remove(this);
        _timer.Stop();
        _audioDebounce.Stop();
        _session.Changed -= OnSessionChanged;
        _audio.Dispose();
        var folder = _session.Take.Folder;
        _session.Dispose();
        try { Directory.Delete(folder, true); }
        catch (Exception e) { Log.Debug(e, "Recorder: the take could not be deleted"); }
    }
}

/// <summary>Where the recorder keeps what it writes besides the recordings themselves.</summary>
internal static class RecorderStore
{
    public static string CopiesFolder => Path.Combine(ScreenRecorderService.TakeRoot(), "Copies");
}
