// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the option cards of the media workspace, one set per tool, and the picture beside them. Every control edits an immutable
// Core options record and saves it, as upstream's @AppStorage bindings do; sizes, ranges and defaults are Core's.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Notchly.App.Platform.Recording;
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Notchly.App.MediaTools;

internal sealed partial class MediaWorkspaceWindow
{
    private void BuildOptions()
    {
        _options.Children.Clear();
        switch (_tool)
        {
            case MediaTool.VideoCompressor: BuildVideoOptions(); break;
            case MediaTool.GifMaker: BuildGifOptions(); break;
            case MediaTool.ImageCompressor: BuildImageOptions(); break;
            default: BuildTextOptions(); break;
        }
        if (_runButton is not null) _runButton.Content = _tool switch { MediaTool.TextExtractor => "Read the text", MediaTool.ImageCompressor => "Convert", MediaTool.GifMaker => "Make the GIF", _ => "Compress" };
    }

    // MARK: Trim

    private FrameworkElement TrimRows(double start, double end, Action<double, double> changed)
    {
        var duration = _facts?.Duration.TotalSeconds ?? 0;
        var panel = new StackPanel();
        if (duration <= 0)
        {
            panel.Children.Add(Text("Choose a video to set where it starts and ends.", 12, opacity: 0.7));
            return panel;
        }
        end = end <= 0 ? duration : Math.Min(end, duration);
        StackPanel? startRow = null, endRow = null;
        startRow = SliderRow(0, duration, start, Clock, v =>
        {
            start = v;
            if (end - start < 0.1) { end = Math.Min(duration, start + 0.1); if (endRow?.Tag is Slider s) s.Value = end; }
            changed(start, end);
            SchedulePreview();
        });
        endRow = SliderRow(0, duration, end, Clock, v =>
        {
            end = v;
            if (end - start < 0.1) { start = Math.Max(0, end - 0.1); if (startRow?.Tag is Slider s) s.Value = start; }
            changed(start, end);
        });
        panel.Children.Add(Row("Starts at", startRow));
        panel.Children.Add(Row("Ends at", endRow));
        return panel;
    }

    // MARK: Video

    private static readonly IReadOnlyList<(int, string)> Dimensions =
        [(480, "480 px"), (720, "720 px"), (1080, "1080 px"), (1280, "1280 px"), (1440, "1440 px"), (1920, "1920 px (Full HD)"), (2560, "2560 px"), (3840, "3840 px (4K)")];

    private static readonly IReadOnlyList<(MediaSizingMode, string)> Sizings = [(MediaSizingMode.Resolution, "Choose a size and quality"), (MediaSizingMode.TargetSize, "Aim for a file size")];

    private FrameworkElement SizingChoice(MediaSizingMode current, Action<MediaSizingMode> changed) =>
        Row("Compress by", Choice(Sizings, current, v => { changed(v); BuildOptions(); }));

    private FrameworkElement TargetRow(long bytes, Action<long> changed) =>
        Row("Largest file", new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Field(MediaVideoSupport.TargetMegabytes(bytes).ToString(), text => { if (int.TryParse(text, out var mb)) changed(MediaVideoSupport.TargetBytes(MediaVideoSupport.SanitizedTargetMegabytes(mb))); }, 80),
                new TextBlock { Text = "  MB (1 to 512)", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center },
            },
        }, "The video is encoded to land at or under this, so it may come out smaller and a little softer.");

    private void BuildVideoOptions()
    {
        var o = _video;
        var panel = new StackPanel();
        panel.Children.Add(TrimRows(o.Start, o.End, (s, e) => { _video = _video with { Start = s, End = e }; }));
        panel.Children.Add(SizingChoice(o.Sizing, v => _video = _video with { Sizing = v }));
        if (o.Sizing == MediaSizingMode.Resolution)
        {
            panel.Children.Add(Row("Longest side", Choice(Dimensions, Dimensions.Select(d => d.Item1).OrderBy(d => Math.Abs(d - o.MaxDimension)).First(), v => _video = _video with { MaxDimension = v })));
            panel.Children.Add(Row("Quality", SliderRow(0.2, 1, o.Quality, v => $"{v * 100:0}%", v => _video = _video with { Quality = v })));
        }
        else panel.Children.Add(TargetRow(o.TargetBytes, v => _video = _video with { TargetBytes = v }));
        panel.Children.Add(Row("Sound", Toggle("Keep the sound", o.KeepAudio, v => _video = _video with { KeepAudio = v })));
        var codecs = new List<(MediaVideoCodec, string)> { (MediaVideoCodec.H264, "H.264 (plays everywhere)") };
        if (_hevcAvailable) codecs.Add((MediaVideoCodec.Hevc, "HEVC (smaller, newer devices)"));
        panel.Children.Add(Row("Format", Choice(codecs, o.Codec == MediaVideoCodec.Hevc && !_hevcAvailable ? MediaVideoCodec.H264 : o.Codec, v => _video = _video with { Codec = v }),
            _hevcAvailable ? null : "HEVC needs the HEVC Video Extensions from the Microsoft Store."));
        panel.Children.Add(OutputRow("mp4"));
        _options.Children.Add(Card(panel));
    }

    private FrameworkElement OutputRow(string extension)
    {
        var name = Text(_customOutput is null ? "Next to the original" : _customOutput, 12, opacity: 0.8);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.VerticalAlignment = VerticalAlignment.Center;
        var change = Action_("Save as…", () =>
        {
            if (_inputs.Count == 0) return;
            var dialog = new SaveFileDialog
            {
                Title = "Save as", Filter = $"{extension.ToUpperInvariant()}|*.{extension}",
                FileName = Path.GetFileName(MediaNaming.UniqueOutputPath(_inputs[0], extension == "gif" ? "" : "-compressed", extension, p => File.Exists(p))),
                InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(_inputs[0])), OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) != true) return;
            _customOutput = dialog.FileName;
            name.Text = _customOutput;
        });
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(change);
        panel.Children.Add(name);
        return Row("Save", panel);
    }

    // MARK: GIF

    private static readonly IReadOnlyList<(int, string)> GifWidths = [(320, "320 px"), (480, "480 px"), (640, "640 px"), (720, "720 px"), (960, "960 px"), (1280, "1280 px")];
    private static readonly IReadOnlyList<(double, string)> GifRates = [(6, "6 per second"), (8, "8 per second"), (10, "10 per second"), (12, "12 per second"), (15, "15 per second"), (20, "20 per second"), (24, "24 per second"), (30, "30 per second")];

    private void BuildGifOptions()
    {
        var o = _gif;
        var panel = new StackPanel();
        panel.Children.Add(TrimRows(o.Start, o.End, (s, e) => { _gif = _gif with { Start = s, End = e }; }));
        panel.Children.Add(SizingChoice(o.Sizing, v => _gif = _gif with { Sizing = v }));
        if (o.Sizing == MediaSizingMode.Resolution)
        {
            panel.Children.Add(Row("Longest side", Choice(GifWidths, GifWidths.Select(d => d.Item1).OrderBy(d => Math.Abs(d - o.Width)).First(), v => _gif = _gif with { Width = v })));
            panel.Children.Add(Row("Frame rate", Choice(GifRates, GifRates.Select(d => d.Item1).OrderBy(d => Math.Abs(d - o.Fps)).First(), v => _gif = _gif with { Fps = v }),
                $"A GIF holds at most {MediaVideoSupport.MaximumGifFrames} frames, so a long clip needs a lower rate."));
            panel.Children.Add(Row("Quality", SliderRow(0.2, 1, o.Quality, v => $"{v * 100:0}%", v => _gif = _gif with { Quality = v }), "Lower quality reduces the colours for a smaller file."));
        }
        else panel.Children.Add(TargetRow(o.TargetBytes, v => _gif = _gif with { TargetBytes = v }));
        panel.Children.Add(Row("Playback", Toggle("Play again and again", o.Loops, v => _gif = _gif with { Loops = v })));
        panel.Children.Add(OutputRow("gif"));
        _options.Children.Add(Card(panel));
    }

    // MARK: Text

    private void BuildTextOptions()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Windows reads the text on this PC, in the languages of your Windows profile. Nothing is uploaded.", 12, opacity: 0.8));
        if (!Platform.Ocr.TextRecognizer.IsAvailable)
            panel.Children.Add(Text(MediaTextExtractor.NoLanguage, 12, opacity: 0.9));
        _options.Children.Add(Card(panel));
    }

    // MARK: Images

    private static readonly IReadOnlyList<(MediaImageResizeKind, string)> ResizeKinds =
        [(MediaImageResizeKind.None, "Keep the size"), (MediaImageResizeKind.MaxDimension, "Longest side"), (MediaImageResizeKind.Width, "Width"), (MediaImageResizeKind.Height, "Height"), (MediaImageResizeKind.Exact, "Exact size")];

    private static readonly IReadOnlyList<(MediaImageExactResizeMode, string)> ExactModes =
        [(MediaImageExactResizeMode.Stretch, "Stretch to fit"), (MediaImageExactResizeMode.Fit, "Fit inside, keep the shape"), (MediaImageExactResizeMode.Fill, "Fill, cropping the edges")];

    private static readonly IReadOnlyList<(MediaImageWatermarkKind, string)> WatermarkKinds =
        [(MediaImageWatermarkKind.Off, "None"), (MediaImageWatermarkKind.Text, "Text"), (MediaImageWatermarkKind.Logo, "Logo"), (MediaImageWatermarkKind.TextAndLogo, "Logo and text")];

    private static readonly IReadOnlyList<(MediaImageWatermarkPosition, string)> WatermarkPositions =
        [(MediaImageWatermarkPosition.TopLeft, "Top left"), (MediaImageWatermarkPosition.TopRight, "Top right"), (MediaImageWatermarkPosition.Center, "Centre"), (MediaImageWatermarkPosition.BottomLeft, "Bottom left"), (MediaImageWatermarkPosition.BottomRight, "Bottom right")];

    private void Edit(Func<MediaImageOptions, MediaImageOptions> change, bool rebuild = false)
    {
        _image = change(_image);
        if (rebuild) BuildOptions();
        SchedulePreview();
    }

    private void BuildImageOptions()
    {
        var o = _image;
        var presets = new StackPanel { Orientation = Orientation.Horizontal };
        presets.Children.Add(Action_("Web", () => ApplyImage(new MediaImageOptions(0.72, 1600, MediaImageFormat.Jpeg, true, MediaImageResizeMode.ForMaxDimension(1600), renamePattern: new MediaImageRenamePattern("{name}-web")))));
        presets.Children.Add(Action_("Social", () => ApplyImage(new MediaImageOptions(0.82, 2048, MediaImageFormat.Png, true, MediaImageResizeMode.ForMaxDimension(2048), renamePattern: new MediaImageRenamePattern("{name}-social")))));
        presets.Children.Add(Action_("Documents", () => ApplyImage(new MediaImageOptions(0.7, 1600, MediaImageFormat.Pdf, true, MediaImageResizeMode.ForMaxDimension(1600), background: MediaImageBackground.White, preserveModificationDate: true))));
        var top = new StackPanel();
        top.Children.Add(Row("Quick settings", presets));
        top.Children.Add(ProfileRow());
        _options.Children.Add(Card(top));

        var output = new StackPanel();
        var formats = new List<(MediaImageFormat, string)> { (MediaImageFormat.Jpeg, "JPEG"), (MediaImageFormat.Png, "PNG"), (MediaImageFormat.Pdf, "PDF") };
        if (MediaCapabilities.HeicEncoderAvailable) formats.Insert(1, (MediaImageFormat.Heic, "HEIC"));
        output.Children.Add(Row("Format", Choice(formats, o.Format == MediaImageFormat.Heic && !MediaCapabilities.HeicEncoderAvailable ? MediaImageFormat.Jpeg : o.Format, v => Edit(x => x with { Format = v }, rebuild: true)),
            MediaCapabilities.HeicEncoderAvailable ? null : "HEIC needs the HEIF Image Extensions from the Microsoft Store."));
        if (o.Format != MediaImageFormat.Png)
            output.Children.Add(Row("Quality", SliderRow(0.1, 1, o.Quality, v => $"{v * 100:0}%", v => Edit(x => x with { Quality = v }))));
        output.Children.Add(Row("Details", Toggle("Remove camera and location details", o.StripMetadata, v => Edit(x => x with { StripMetadata = v }))));
        output.Children.Add(Row("Dates", Toggle("Keep the original's modified date", o.PreserveModificationDate, v => Edit(x => x with { PreserveModificationDate = v }))));
        output.Children.Add(Row("Background", Choice([(MediaImageBackground.Transparent, "Transparent (white for JPEG and PDF)"), (MediaImageBackground.White, "White"), (MediaImageBackground.Black, "Black")], o.Background, v => Edit(x => x with { Background = v }))));
        _options.Children.Add(Card(output));

        var resize = new StackPanel();
        resize.Children.Add(Row("Size", Choice(ResizeKinds, o.ResizeMode.Kind, v => Edit(x => x with { ResizeMode = x.ResizeMode with { Kind = v } }, rebuild: true))));
        switch (o.ResizeMode.Kind)
        {
            case MediaImageResizeKind.MaxDimension:
                resize.Children.Add(Row("Longest side", NumberField(o.ResizeMode.MaxDimension, v => Edit(x => x with { MaxDimension = v, ResizeMode = x.ResizeMode with { MaxDimension = v } }), "px")));
                break;
            case MediaImageResizeKind.Width:
                resize.Children.Add(Row("Width", NumberField(o.ResizeMode.Width, v => Edit(x => x with { ResizeMode = x.ResizeMode with { Width = v } }), "px")));
                break;
            case MediaImageResizeKind.Height:
                resize.Children.Add(Row("Height", NumberField(o.ResizeMode.Height, v => Edit(x => x with { ResizeMode = x.ResizeMode with { Height = v } }), "px")));
                break;
            case MediaImageResizeKind.Exact:
                resize.Children.Add(Row("Width", NumberField(o.ResizeMode.Width, v => Edit(x => x with { ResizeMode = x.ResizeMode with { Width = v } }), "px")));
                resize.Children.Add(Row("Height", NumberField(o.ResizeMode.Height, v => Edit(x => x with { ResizeMode = x.ResizeMode with { Height = v } }), "px")));
                resize.Children.Add(Row("Other shapes", Choice(ExactModes, o.ResizeMode.ExactMode, v => Edit(x => x with { ResizeMode = x.ResizeMode with { ExactMode = v } }))));
                break;
        }
        _options.Children.Add(Card(resize));

        var mark = new StackPanel();
        var w = o.Watermark;
        mark.Children.Add(Row("Watermark", Choice(WatermarkKinds, w.Kind, v => Edit(x => x with { Watermark = x.Watermark with { Kind = v } }, rebuild: true))));
        if (w.Kind != MediaImageWatermarkKind.Off)
        {
            if (w.Kind is MediaImageWatermarkKind.Text or MediaImageWatermarkKind.TextAndLogo)
                mark.Children.Add(Row("Text", Field(w.Text, v => Edit(x => x with { Watermark = x.Watermark with { Text = v } }), 240)));
            if (w.Kind is MediaImageWatermarkKind.Logo or MediaImageWatermarkKind.TextAndLogo)
            {
                var logo = new StackPanel { Orientation = Orientation.Horizontal };
                var logoName = Text(string.IsNullOrEmpty(w.LogoPath) ? "No logo chosen" : Path.GetFileName(w.LogoPath), 12, opacity: 0.8);
                logoName.VerticalAlignment = VerticalAlignment.Center;
                logo.Children.Add(Action_("Choose…", () =>
                {
                    var dialog = new OpenFileDialog { Title = "Choose a logo", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*" };
                    if (dialog.ShowDialog(this) != true) return;
                    Edit(x => x with { Watermark = x.Watermark with { LogoPath = dialog.FileName } }, rebuild: true);
                }));
                logo.Children.Add(logoName);
                mark.Children.Add(Row("Logo", logo));
            }
            mark.Children.Add(Row("Position", Choice(WatermarkPositions, w.Position, v => Edit(x => x with { Watermark = x.Watermark with { Position = v } }))));
            mark.Children.Add(Row("Opacity", SliderRow(0.1, 1, w.Opacity, v => $"{v * 100:0}%", v => Edit(x => x with { Watermark = x.Watermark with { Opacity = v } }))));
            mark.Children.Add(Row("Size", SliderRow(0.05, 0.5, w.Scale, v => $"{v * 100:0}%", v => Edit(x => x with { Watermark = x.Watermark with { Scale = v } }))));
            mark.Children.Add(Row("Margin", NumberField(w.Margin, v => Edit(x => x with { Watermark = x.Watermark with { Margin = v } }), "px")));
        }
        _options.Children.Add(Card(mark));

        var names = new StackPanel();
        names.Children.Add(Row("File names", Field(o.RenamePattern.RawValue, v => Edit(x => x with { RenamePattern = new MediaImageRenamePattern(v) }), 240),
            "Leave empty to keep the name. Use {name} {date} {time} {width} {height} {index} {index:03}."));
        names.Children.Add(Row("Folder", Toggle("Put the results in a “Converted” folder", _saveInSubfolder, v => _saveInSubfolder = v)));
        var where = Text(_imageFolder ?? "Next to the originals", 12, opacity: 0.8);
        where.VerticalAlignment = VerticalAlignment.Center;
        where.TextTrimming = TextTrimming.CharacterEllipsis;
        var pick = new StackPanel { Orientation = Orientation.Horizontal };
        pick.Children.Add(Action_("Choose folder…", () =>
        {
            var dialog = new OpenFolderDialog { Title = "Where should the results go?" };
            if (dialog.ShowDialog(this) != true) return;
            _imageFolder = dialog.FolderName;
            where.Text = _imageFolder;
        }));
        pick.Children.Add(where);
        names.Children.Add(Row("Save to", pick));
        _options.Children.Add(Card(names));
    }

    private static TextBox NumberField(int value, Action<int> changed, string unit)
    {
        var box = Field(value.ToString(), text => { if (int.TryParse(text, out var n) && n > 0) changed(n); }, 90);
        box.ToolTip = unit;
        return box;
    }

    private void ApplyImage(MediaImageOptions options)
    {
        _image = options;
        BuildOptions();
        SchedulePreview();
    }

    // MARK: Saved profiles

    private FrameworkElement ProfileRow()
    {
        var profiles = MediaImageProfile.LoadAll(_settings).ToList();
        var selected = MediaImageProfile.LoadSelectedId(_settings);
        var items = new List<(string, string)> { ("", "Saved settings…") };
        items.AddRange(profiles.Select(p => (p.Id, p.Name)));
        var box = Choice(items, profiles.Any(p => p.Id == selected) ? selected : "", id =>
        {
            MediaImageProfile.SaveSelectedId(_settings, id);
            if (profiles.FirstOrDefault(p => p.Id == id) is { } profile) ApplyImage(profile.Options);
        });
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(box);
        var save = Action_("Save these", () =>
        {
            var name = AskName(profiles.FirstOrDefault(p => p.Id == selected)?.Name ?? "My settings");
            if (string.IsNullOrWhiteSpace(name)) return;
            var existing = profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            var profile = new MediaImageProfile(existing?.Id, name.Trim(), _image);
            profiles.RemoveAll(p => p.Id == profile.Id);
            profiles.Add(profile);
            MediaImageProfile.SaveAll(_settings, profiles);
            MediaImageProfile.SaveSelectedId(_settings, profile.Id);
            BuildOptions();
        });
        save.Margin = new Thickness(8, 0, 8, 0);
        panel.Children.Add(save);
        if (profiles.Any(p => p.Id == selected))
            panel.Children.Add(Action_("Delete", () =>
            {
                profiles.RemoveAll(p => p.Id == selected);
                MediaImageProfile.SaveAll(_settings, profiles);
                MediaImageProfile.SaveSelectedId(_settings, "");
                BuildOptions();
            }));
        return Row("Saved settings", panel);
    }

    private string? AskName(string initial)
    {
        string? result = null;
        var box = new TextBox { Text = initial, Width = 260, Margin = new Thickness(0, 8, 0, 12) };
        var dialog = new Wpf.Ui.Controls.FluentWindow
        {
            Title = "Name these settings", Width = 340, Height = 190, Owner = this, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ExtendsContentIntoTitleBar = true, WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica,
        };
        var ok = new Button { Content = "Save", Padding = new Thickness(16, 5, 16, 5), IsDefault = true };
        ok.Click += (_, _) => { result = box.Text; dialog.Close(); };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var stack = new StackPanel { Margin = new Thickness(20, 44, 20, 12) };
        stack.Children.Add(Text("Name these settings"));
        stack.Children.Add(box);
        stack.Children.Add(buttons);
        dialog.Content = stack;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        dialog.ShowDialog();
        return result;
    }

    // MARK: Preview

    private void SchedulePreview()
    {
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private async Task RefreshPreviewAsync()
    {
        var version = ++_previewVersion;
        _preview.Source = null;
        if (_inputs.Count == 0) return;
        var path = _inputs[0];
        var tool = _tool;
        var image = _image;
        var start = _tool == MediaTool.GifMaker ? _gif.Start : _video.Start;
        var facts = _facts;
        BitmapSource? source = null;
        try
        {
            source = tool.UsesVideoDuration()
                ? await Task.Run(() => VideoStill(path, facts, start))
                : await StaRunner.Run(() => ImagePreview(path, image, tool == MediaTool.ImageCompressor));
        }
        catch (Exception e) when (e is IOException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException) { }
        if (version == _previewVersion) _preview.Source = source;
    }

    private static BitmapSource? VideoStill(string path, VideoFacts? facts, double start)
    {
        using var frames = SequentialFrames.Open(path, facts?.Rotation ?? 0);
        var frame = frames?.FrameAt(start);
        if (frame is null) return null;
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, frame.Bgra, frame.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource? ImagePreview(string path, MediaImageOptions options, bool process)
    {
        var decoded = MediaImageSource.Decode(path);
        if (decoded is null) return null;
        BitmapSource shown = decoded.Pixels;
        var longest = Math.Max(shown.PixelWidth, shown.PixelHeight);
        var scale = longest > 720 ? 720.0 / longest : 1;
        if (scale < 1) shown = new TransformedBitmap(shown, new ScaleTransform(scale, scale));
        if (process)
        {
            // Draw the watermark and background at preview size; the resize is only shown when it changes the shape.
            var preview = options with
            {
                ResizeMode = options.ResizeMode.Kind == MediaImageResizeKind.Exact
                    ? options.ResizeMode with { Width = Math.Max(1, (int)Math.Round(options.ResizeMode.Width * scale)), Height = Math.Max(1, (int)Math.Round(options.ResizeMode.Height * scale)) }
                    : MediaImageResizeMode.None,
                Watermark = options.Watermark with { Margin = (int)Math.Round(options.Watermark.Margin * scale) },
            };
            shown = MediaImageProcessor.Render(shown, preview, options.Watermark.UsesLogo ? MediaImageProcessor.LoadLogo(options.Watermark.LogoPath) : null);
        }
        if (shown.CanFreeze) shown.Freeze();
        return shown;
    }
}
