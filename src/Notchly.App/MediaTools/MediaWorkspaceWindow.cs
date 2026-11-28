// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the media workspace, the Windows counterpart of upstream's MediaWorkspaceView. One window with four tools (compress a video,
// make a GIF, convert images, extract text): pick or drop a file, set the options, run, and see what came out. The choices are Core's
// (Notchly.Core.Media); the work is the engines beside this file. Options are remembered in the media* settings keys as upstream does.
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Notchly.App.Platform.Recording;
using Notchly.App.Platform.Shell;
using Notchly.App.Recorder;
using Notchly.App.Tools;
using Notchly.Core.Media;
using Notchly.Core.Settings;
using Serilog;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Notchly.App.MediaTools;

internal sealed partial class MediaWorkspaceWindow : FluentWindow
{
    private static MediaWorkspaceWindow? _current;

    private readonly App _app;
    private readonly SettingsStore _settings;
    private readonly Action<IReadOnlyList<string>>? _produced;
    private MediaTool _tool;
    private MediaVideoOptions _video;
    private MediaGifOptions _gif;
    private MediaImageOptions _image;
    private bool _saveInSubfolder;
    private List<string> _inputs = [];
    private VideoFacts? _facts;
    private bool _hevcAvailable;
    private string? _customOutput;
    private string? _imageFolder;
    private CancellationTokenSource? _running;
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _previewVersion;

    private readonly StackPanel _toolRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
    private readonly StackPanel _fileList = new();
    private readonly System.Windows.Controls.Image _preview = new() { Stretch = Stretch.Uniform, MaxHeight = 220, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _options = new();
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Height = 6, Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _results = new();
    private readonly TextBox _textOutput = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private Button? _runButton;
    private Button? _cancelButton;

    /// <summary>
    /// Opens the workspace (or brings the open one forward). <paramref name="files"/> are put in it, switching to the tool that fits them
    /// when <paramref name="tool"/> is null; <paramref name="produced"/> hears of every file a run writes (the Files page adds them to the shelf).
    /// </summary>
    public static void Open(App app, MediaTool? tool = null, IReadOnlyList<string>? files = null, Action<IReadOnlyList<string>>? produced = null)
    {
        if (_current is { } open)
        {
            open.Activate();
            open.Accept(tool, files);
            return;
        }
        var window = new MediaWorkspaceWindow(app, produced);
        _current = window;
        window.Closed += (_, _) => _current = null;
        ((Window)window).Show();
        window.Accept(tool, files);
    }

    /// <summary>Closes the workspace if it is open (the feature was removed).</summary>
    public static void CloseOpen() => _current?.Close();

    private MediaWorkspaceWindow(App app, Action<IReadOnlyList<string>>? produced)
    {
        _app = app;
        _settings = app.Settings;
        _produced = produced;
        _video = MediaVideoOptions.Load(_settings);
        _gif = MediaGifOptions.Load(_settings);
        _image = MediaImageOptions.Load(_settings);
        _saveInSubfolder = MediaImageOptions.LoadSaveInSubfolder(_settings);
        _tool = Notchly.Core.Media.MediaTools.Sanitized(_settings.GetString(DefaultsKey.MediaLastTool));
        Title = "Media tools";
        Width = 920;
        Height = 760;
        MinWidth = 680;
        MinHeight = 520;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;
        Drop += (_, e) => OnDrop(e);
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _message.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Content = BuildLayout();
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); _ = RefreshPreviewAsync(); };
        Closed += (_, _) => { _running?.Cancel(); _previewTimer.Stop(); };
        _ = LoadCapabilitiesAsync();
        SelectTool(_tool, rebuildInputs: false);
    }

    private async Task LoadCapabilitiesAsync()
    {
        _hevcAvailable = await MediaCapabilities.HevcEncoderAvailableAsync();
        if (_tool is MediaTool.VideoCompressor) BuildOptions();
    }

    // MARK: Layout

    private UIElement BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(18, 40, 18, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        foreach (var (tool, label) in new[] { (MediaTool.VideoCompressor, "Compress video"), (MediaTool.GifMaker, "Make a GIF"), (MediaTool.ImageCompressor, "Convert images"), (MediaTool.TextExtractor, "Extract text") })
        {
            var button = new Wpf.Ui.Controls.Button { Content = label, Tag = tool, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0) };
            button.Click += (_, _) => SelectTool(tool, rebuildInputs: true);
            _toolRow.Children.Add(button);
        }
        root.Children.Add(_toolRow);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        left.Children.Add(Card(_fileList));
        left.Children.Add(Card(_preview));
        var leftScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = left };
        body.Children.Add(leftScroll);
        var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _options };
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        _runButton = Action_("Start", Run, primary: true);
        _cancelButton = Action_("Cancel", () => _running?.Cancel());
        _cancelButton.Visibility = Visibility.Collapsed;
        _actions.Children.Add(_runButton);
        _actions.Children.Add(_cancelButton);
        bottom.Children.Add(_actions);
        bottom.Children.Add(_progress);
        bottom.Children.Add(_message);
        bottom.Children.Add(_textOutput);
        bottom.Children.Add(_results);
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);
        return root;
    }

    private void SelectTool(MediaTool tool, bool rebuildInputs)
    {
        _tool = tool;
        _settings.Set(DefaultsKey.MediaLastTool, tool.Raw());
        foreach (Wpf.Ui.Controls.Button button in _toolRow.Children)
            button.Appearance = Equals(button.Tag, tool) ? ControlAppearance.Primary : ControlAppearance.Secondary;
        if (rebuildInputs) _inputs = _inputs.Where(p => MediaInputKinds.IsSupportedForTool(p, tool)).ToList();
        _customOutput = null;
        ClearResults();
        _ = LoadFactsAsync();
        BuildInputs();
        BuildOptions();
        SchedulePreview();
    }

    private void BuildInputs()
    {
        _fileList.Children.Clear();
        var multiple = _tool == MediaTool.ImageCompressor;
        var heading = _tool switch
        {
            MediaTool.VideoCompressor => "Video",
            MediaTool.GifMaker => "Video to turn into a GIF",
            MediaTool.ImageCompressor => "Pictures",
            _ => "Picture to read",
        };
        _fileList.Children.Add(Text(heading, 13, FontWeights.SemiBold));
        if (_inputs.Count == 0)
        {
            var hint = Text(multiple ? "Drop pictures here, or choose them." : "Drop a file here, or choose one.", 12, opacity: 0.7);
            hint.Margin = new Thickness(0, 6, 0, 8);
            _fileList.Children.Add(hint);
        }
        foreach (var path in _inputs.Take(8))
        {
            long bytes = 0;
            try { bytes = new FileInfo(path).Length; } catch (IOException) { }
            var line = Text($"{Path.GetFileName(path)}  ·  {Size(bytes)}", 12);
            line.Margin = new Thickness(0, 4, 0, 0);
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            line.TextWrapping = TextWrapping.NoWrap;
            _fileList.Children.Add(line);
        }
        if (_inputs.Count > 8) _fileList.Children.Add(Text($"and {_inputs.Count - 8} more", 12, opacity: 0.7));
        if (_facts is { } facts && _tool.UsesVideoDuration())
            _fileList.Children.Add(Text($"{facts.DisplayWidth}×{facts.DisplayHeight}  ·  {Clock(facts.Duration.TotalSeconds)}{(facts.HasAudio ? "  ·  with sound" : "")}", 11, opacity: 0.7));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(Action_(_inputs.Count == 0 ? "Choose…" : "Choose another…", ChooseFiles));
        if (_inputs.Count > 0) row.Children.Add(Action_("Clear", () => { _inputs.Clear(); _facts = null; ClearResults(); BuildInputs(); BuildOptions(); SchedulePreview(); }));
        _fileList.Children.Add(row);
        if (_tool == MediaTool.VideoCompressor && _inputs.Count == 1)
        {
            var edit = Action_("Open in the recording editor", () => _ = OpenInEditorAsync());
            edit.Margin = new Thickness(0, 6, 0, 0);
            _fileList.Children.Add(edit);
        }
    }

    // MARK: Inputs

    private void ChooseFiles()
    {
        var multiple = _tool == MediaTool.ImageCompressor;
        var dialog = new OpenFileDialog
        {
            Title = multiple ? "Choose pictures" : _tool == MediaTool.TextExtractor ? "Choose a picture" : "Choose a video",
            Multiselect = multiple,
            Filter = _tool.UsesVideoDuration()
                ? "Videos|" + string.Join(";", MediaInputKinds.VideoExtensions.Select(e => "*." + e.TrimStart('.'))) + "|All files|*.*"
                : "Pictures|" + string.Join(";", MediaInputKinds.ImageExtensions.Select(e => "*." + e.TrimStart('.'))) + "|All files|*.*",
        };
        if (dialog.ShowDialog(this) == true) Accept(_tool, dialog.FileNames);
    }

    private void OnDrop(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Accept(null, paths);
    }

    /// <summary>Takes files into the workspace: the tool that fits them is chosen unless one is asked for.</summary>
    private void Accept(MediaTool? tool, IReadOnlyList<string>? files)
    {
        if (_running is not null) return;
        if (files is null || files.Count == 0)
        {
            if (tool is { } only && only != _tool) SelectTool(only, rebuildInputs: true);
            return;
        }
        var chosen = tool ?? MediaFileTools.OptimizationTool(files) ?? _tool;
        var fitting = files.Where(p => File.Exists(p) && MediaInputKinds.IsSupportedForTool(p, chosen)).ToList();
        if (fitting.Count == 0)
        {
            Say("That file does not fit this tool.");
            return;
        }
        if (chosen != MediaTool.ImageCompressor) fitting = fitting.Take(1).ToList();
        _inputs = fitting;
        _imageFolder = null;
        _facts = null;
        if (chosen != _tool) SelectTool(chosen, rebuildInputs: false);
        else { ClearResults(); _ = LoadFactsAsync(); BuildInputs(); BuildOptions(); SchedulePreview(); }
    }

    private async Task LoadFactsAsync()
    {
        if (!_tool.UsesVideoDuration() || _inputs.Count != 1) { _facts = null; return; }
        var path = _inputs[0];
        try
        {
            var facts = await MediaVideoProbe.ProbeAsync(path);
            if (_inputs.Count != 1 || _inputs[0] != path) return;
            _facts = facts;
            if (facts is null) { Say(MediaToolException.Unsupported, failure: true); return; }
            var duration = facts.Duration.TotalSeconds;
            _video = _video with { Start = 0, End = duration };
            _gif = _gif with { Start = 0, End = Math.Min(duration, 10) };
            BuildInputs();
            BuildOptions();
            SchedulePreview();
        }
        catch (Exception e)
        {
            Log.Warning(e, "Media: the video's details could not be shown");
            Say("This video could not be read.", failure: true);
        }
    }

    // MARK: Status

    private void Say(string text, bool failure = false)
    {
        _message.Text = text;
        _message.Foreground = failure ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)) : (Brush)(TryFindResource("TextFillColorPrimaryBrush") ?? Brushes.White);
    }

    private void ClearResults()
    {
        _message.Text = "";
        _results.Children.Clear();
        _textOutput.Visibility = Visibility.Collapsed;
        _textOutput.Text = "";
    }

    private void SetRunning(bool running)
    {
        if (_runButton is not null) _runButton.IsEnabled = !running;
        if (_cancelButton is not null) _cancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _progress.Value = 0;
        foreach (Button button in _toolRow.Children) button.IsEnabled = !running;
    }

    // MARK: Running

    private async void Run()
    {
        if (_running is not null) return;
        if (_inputs.Count == 0)
        {
            Say(_tool == MediaTool.ImageCompressor ? "Choose or drop some pictures first." : "Choose or drop a file first.", failure: true);
            return;
        }
        ClearResults();
        SaveOptions();
        _running = new CancellationTokenSource();
        var token = _running.Token;
        SetRunning(true);
        Say("Working…");
        var progress = new Progress<double>(p => _progress.Value = p);
        try
        {
            switch (_tool)
            {
                case MediaTool.VideoCompressor: await RunVideoAsync(progress, token); break;
                case MediaTool.GifMaker: await RunGifAsync(progress, token); break;
                case MediaTool.ImageCompressor: await RunImagesAsync(progress, token); break;
                default: await RunTextAsync(token); break;
            }
        }
        catch (OperationCanceledException)
        {
            Say("Cancelled. Nothing was changed.");
        }
        catch (MediaToolException e)
        {
            Say(e.Message, failure: true);
        }
        catch (Exception e)
        {
            Log.Warning(e, "Media: {Tool} failed", _tool);
            Say("That did not work. " + (e is IOException or UnauthorizedAccessException ? "The result could not be saved here." : "Windows could not process this file."), failure: true);
        }
        finally
        {
            _running?.Dispose();
            _running = null;
            SetRunning(false);
        }
    }

    private string OutputFor(string input, string suffix, string extension) =>
        _customOutput ?? MediaNaming.UniqueOutputPath(input, suffix, extension, p => File.Exists(p) || Directory.Exists(p));

    private async Task RunVideoAsync(IProgress<double> progress, CancellationToken token)
    {
        var input = _inputs[0];
        var output = OutputFor(input, "-compressed", "mp4");
        var outcome = await MediaVideoCompressor.RunAsync(input, output, _video, progress, token);
        ShowFileResult(outcome);
    }

    private async Task RunGifAsync(IProgress<double> progress, CancellationToken token)
    {
        var input = _inputs[0];
        var output = OutputFor(input, "", "gif");
        var outcome = await MediaGifMaker.RunAsync(input, output, _gif, progress, token);
        ShowFileResult(outcome);
    }

    private void ShowFileResult(VideoOutcome outcome)
    {
        var grew = MediaImageSupport.OutputGrew(outcome.OriginalBytes, outcome.OutputBytes);
        var saved = outcome.OriginalBytes > 0 ? 100.0 * (outcome.OriginalBytes - outcome.OutputBytes) / outcome.OriginalBytes : 0;
        Say($"Done in {outcome.Seconds:0.#} s.  {Size(outcome.OriginalBytes)} → {Size(outcome.OutputBytes)}" + (grew ? "  (the result is larger than the original; try a lower quality or size)" : $"  ({saved:0}% smaller)"));
        AddResultRow(outcome.Output);
        _produced?.Invoke([outcome.Output]);
    }

    private async Task RunImagesAsync(IProgress<double> progress, CancellationToken token)
    {
        var folder = _imageFolder ?? Path.GetDirectoryName(Path.GetFullPath(_inputs[0]))!;
        var results = await MediaImageProcessor.RunAsync(_inputs, folder, _image, _saveInSubfolder, progress, token);
        long before = 0, after = 0;
        var written = new List<string>();
        foreach (var r in results)
        {
            if (r.Output is null)
            {
                var line = Text($"{Path.GetFileName(r.Input)}: {r.Failure}", 12);
                line.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
                _results.Children.Add(line);
                continue;
            }
            before += r.OriginalBytes;
            after += r.OutputBytes;
            written.Add(r.Output);
            AddResultRow(r.Output, $"{Size(r.OriginalBytes)} → {Size(r.OutputBytes)}");
        }
        var failed = results.Count - written.Count;
        Say(written.Count == 0 ? "Nothing was written." : $"{written.Count} {(written.Count == 1 ? "picture" : "pictures")} written.  {Size(before)} → {Size(after)}"
            + (MediaImageSupport.OutputGrew(before, after) ? "  (larger than the originals)" : "") + (failed > 0 ? $"  {failed} could not be converted." : ""), failure: written.Count == 0);
        if (written.Count > 0) _produced?.Invoke(written);
    }

    private async Task RunTextAsync(CancellationToken token)
    {
        var outcome = await MediaTextExtractor.RunAsync(_inputs[0], null, token);
        _textOutput.Text = outcome.Text;
        _textOutput.Visibility = Visibility.Visible;
        Say(outcome.Text.Length == 0 ? "No text was found in this picture." : $"Read {outcome.Text.Split('\n').Length} lines in {outcome.Seconds:0.#} s.");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(Action_("Copy text", () => { ClipboardWrite.TrySetText(outcome.Text); QuickToolHud.Show("Text copied"); }));
        row.Children.Add(Action_("Save as .txt…", () => SaveText(outcome.Text)));
        _results.Children.Add(row);
    }

    private void SaveText(string text)
    {
        var dialog = new SaveFileDialog { Title = "Save the text", Filter = "Text|*.txt", FileName = Path.GetFileNameWithoutExtension(_inputs[0]) + ".txt", InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(_inputs[0])) };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, text, new System.Text.UTF8Encoding(false)); _produced?.Invoke([dialog.FileName]); QuickToolHud.Show("Text saved"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("The text could not be saved there.", failure: true); }
    }

    private void AddResultRow(string path, string? detail = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var name = Text(Path.GetFileName(path) + (detail is null ? "" : "   " + detail), 12);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(0, 0, 12, 0);
        row.Children.Add(name);
        row.Children.Add(Action_("Show in folder", () => ShellActions.Reveal(path)));
        row.Children.Add(Action_("Open", () => ShellActions.Open(path)));
        _results.Children.Add(row);
    }

    private async Task OpenInEditorAsync()
    {
        if (_inputs.Count != 1) return;
        Say("Opening in the editor…");
        var result = await MediaVideoImporter.ImportAsync(_inputs[0], CancellationToken.None);
        if (result.Take is null) { Say(result.Failure ?? MediaVideoImporter.Unreadable, failure: true); return; }
        Say("");
        RecorderEditorWindow.OpenTake(_app, result.Take);
    }

    private void SaveOptions()
    {
        _video.Save(_settings);
        _gif.Save(_settings);
        _image.Save(_settings);
        MediaImageOptions.SaveSaveInSubfolder(_settings, _saveInSubfolder);
    }
}
