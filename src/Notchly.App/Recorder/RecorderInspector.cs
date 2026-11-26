// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's RecorderInspector: the editor's side panel. Looks and saved presets, the picture (backdrop, padding, corners,
// aspect), the pointer, the zoom, the sound, the export, and, when something on the timeline is selected, that item's own settings.
// Every change is one edit of the document (a slider drag is one undo step); the panel is rebuilt only when the selection, a look or
// an undo changes what it shows, never in the middle of a drag.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;
using Notchly.Core.Settings;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Notchly.App.Recorder;

internal sealed class RecorderInspector
{
    private readonly SettingsStore _settings;
    private readonly RecorderEditorSession _session;
    private readonly Func<RecorderItemRef?> _selection;
    private readonly Func<string?> _pickPicture;
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 0, 8, 12) };

    public RecorderInspector(SettingsStore settings, RecorderEditorSession session, Func<RecorderItemRef?> selection, Func<string?> pickPicture)
    {
        _settings = settings;
        _session = session;
        _selection = selection;
        _pickPicture = pickPicture;
        Root = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _panel, Width = 300 };
        Rebuild();
    }

    public FrameworkElement Root { get; }

    private RecorderEditDocument Document => _session.Document;

    private void Edit(Func<RecorderEditDocument, RecorderEditDocument> change) => _session.Commit(change(_session.Document));

    public void Rebuild()
    {
        _panel.Children.Clear();
        if (_selection() is { } item) SelectedSection(item);
        LooksSection();
        PictureSection();
        PointerSection();
        ZoomSection();
        AudioSection();
        ExportSection();
    }

    // MARK: Pieces

    private static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return block;
    }

    private static TextBlock Caption(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 2), TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return block;
    }

    private FrameworkElement Slider(string label, double min, double max, Func<double> get, Action<double> set, string format = "0.00")
    {
        var value = new TextBlock { FontSize = 12, Opacity = 0.75, HorizontalAlignment = HorizontalAlignment.Right };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(get(), min, max), Margin = new Thickness(0, 2, 0, 4) };
        void Show() => value.Text = slider.Value.ToString(format);
        Show();
        slider.PreviewMouseLeftButtonDown += (_, _) => _session.BeginGesture();
        slider.PreviewMouseLeftButtonUp += (_, _) => _session.EndGesture();
        slider.ValueChanged += (_, e) => { Show(); set(e.NewValue); };
        var head = new DockPanel { Children = { value } };
        DockPanel.SetDock(value, Dock.Right);
        head.Children.Add(Caption(label));
        return new StackPanel { Children = { head, slider } };
    }

    private static FrameworkElement Toggle(string label, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 4, 0, 2) };
        box.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        box.Click += (_, _) => set(box.IsChecked == true);
        return box;
    }

    private static FrameworkElement Combo<T>(string label, IReadOnlyList<(string Text, T Value)> items, T current, Action<T> set)
    {
        var combo = new ComboBox { Margin = new Thickness(0, 2, 0, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (text, _) in items) combo.Items.Add(text);
        var index = items.ToList().FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, current));
        combo.SelectedIndex = Math.Max(0, index);
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) set(items[combo.SelectedIndex].Value); };
        return new StackPanel { Children = { Caption(label), combo } };
    }

    private static Button Action(string text, Action click)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 4, 6, 4), Padding = new Thickness(12, 5, 12, 5) };
        button.Click += (_, _) => click();
        return button;
    }

    // MARK: Sections

    private void LooksSection()
    {
        _panel.Children.Add(Heading("Look"));
        var row = new WrapPanel();
        foreach (var (lookName, look) in new[] { ("Raw", RecorderLook.Raw), ("Clean", RecorderLook.Clean), ("Studio", RecorderLook.Studio) })
        {
            var button = Action(lookName, () => { Edit(d => d.Applying(look)); Rebuild(); });
            if (Document.Matches(look)) button.FontWeight = FontWeights.Bold;
            row.Children.Add(button);
        }
        _panel.Children.Add(row);

        var presets = RecorderEditPreset.DecodeList(_settings.GetString(DefaultsKey.RecorderEditorPresets)) ?? [];
        if (presets.Count > 0)
        {
            var combo = new ComboBox { Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var preset in presets) combo.Items.Add(preset.Name);
            combo.SelectedIndex = -1;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex < 0) return;
                var chosen = presets[combo.SelectedIndex];
                Edit(chosen.ApplyingTo);
                Rebuild();
            };
            _panel.Children.Add(Caption("Saved looks"));
            _panel.Children.Add(combo);
            var delete = Action("Delete a saved look…", () => { });
            delete.Visibility = Visibility.Collapsed;
            _panel.Children.Add(delete);
        }
        var name = new Wpf.Ui.Controls.TextBox { PlaceholderText = "Name this look", Margin = new Thickness(0, 4, 0, 2) };
        var save = Action("Save this look", () =>
        {
            var text = name.Text.Trim();
            if (text.Length == 0) return;
            var next = presets.Where(p => !string.Equals(p.Name, text, StringComparison.OrdinalIgnoreCase)).Append(RecorderEditPreset.From(text, Document)).ToList();
            _settings.Set(DefaultsKey.RecorderEditorPresets, RecorderEditPreset.EncodeList(next));
            Rebuild();
        });
        _panel.Children.Add(name);
        _panel.Children.Add(save);
        if (presets.Count > 0)
            _panel.Children.Add(Action("Forget saved looks", () => { _settings.Set(DefaultsKey.RecorderEditorPresets, "[]"); Rebuild(); }));
    }

    private void PictureSection()
    {
        _panel.Children.Add(Heading("Picture"));
        var style = Document.ResolvedBackdrop;
        var kinds = new List<(string, string)> { ("None", "") };
        foreach (var id in Enum.GetValues<BackdropId>().Where(i => i != BackdropId.None)) kinds.Add((id.ToString(), BackdropIds.Raw(id)));
        var current = style.Kind == BackdropKind.Preset ? style.PresetId ?? "" : "";
        _panel.Children.Add(Combo("Background", kinds, current, value =>
        {
            Edit(d => d with
            {
                Backdrop = value.Length == 0 ? ""
                    : new BackdropStyle { Kind = BackdropKind.Preset, PresetId = value, Padding = style.Padding > 0 ? style.Padding : 0.45, CornerRadius = style.CornerRadius > 0 ? style.CornerRadius : 0.35 }.Encoded(),
            });
            Rebuild();
        }));
        if (style.Kind != BackdropKind.None)
        {
            _panel.Children.Add(Slider("Margin", 0, 1, () => style.Padding, v => Edit(d => d with { Backdrop = (d.ResolvedBackdrop with { Padding = v }).Encoded() })));
            _panel.Children.Add(Slider("Rounded corners", 0, 1, () => style.CornerRadius, v => Edit(d => d with { Backdrop = (d.ResolvedBackdrop with { CornerRadius = v }).Encoded() })));
        }
        _panel.Children.Add(Combo("Shape", new (string, RecorderAspect)[]
        {
            ("Original", RecorderAspect.Original), ("Wide 16:9", RecorderAspect.Wide), ("Square 1:1", RecorderAspect.Square), ("Vertical 9:16", RecorderAspect.Vertical),
        }, Document.ResolvedAspect, value => Edit(d => d with { Aspect = value.Raw() })));
    }

    private void PointerSection()
    {
        _panel.Children.Add(Heading("Pointer"));
        _panel.Children.Add(Toggle("Show the pointer", Document.ShowsPointer, v => { Edit(d => d with { ShowsPointer = v }); }));
        _panel.Children.Add(Combo("Smoothing", new (string, PointerSmoothing)[]
        {
            ("Off", PointerSmoothing.Off), ("Light", PointerSmoothing.Light), ("Smooth", PointerSmoothing.Smooth), ("Cinematic", PointerSmoothing.Cinematic),
        }, Document.ResolvedSmoothing, value => Edit(d => d with { PointerSmoothing = value.Raw() })));
        _panel.Children.Add(Slider("Size", 0.5, 2, () => Document.PointerSize, v => Edit(d => d with { PointerSize = v })));
        _panel.Children.Add(Toggle("Ring on clicks", Document.ShowsClickRing, v => Edit(d => d with { ShowsClickRing = v })));
    }

    private void ZoomSection()
    {
        _panel.Children.Add(Heading("Zoom"));
        _panel.Children.Add(Toggle("Zoom in on clicks", Document.ZoomEnabled, v =>
        {
            Edit(d => d with { ZoomEnabled = v });
            if (v) _session.RestoreAutomaticZooms();
            Rebuild();
        }));
        _panel.Children.Add(Slider("New zoom amount", RecorderSupport.ZoomAmountMin, RecorderSupport.ZoomAmountMax, () => Document.ZoomAmount, v => Edit(d => d with { ZoomAmount = v }), "0.0×"));
        _panel.Children.Add(Toggle("Stay on the field while typing", Document.ZoomsOnTyping, v => Edit(d => d with { ZoomsOnTyping = v })));
    }

    private void AudioSection()
    {
        _panel.Children.Add(Heading("Sound"));
        if (_session.Take.HasSystemAudio)
        {
            _panel.Children.Add(Toggle("Keep the computer's sound", Document.KeepsSystemAudio, v => Edit(d => d with { KeepsSystemAudio = v })));
            _panel.Children.Add(Slider("Computer volume", 0, 1, () => Document.SystemAudioGain, v => Edit(d => d with { SystemAudioGain = v })));
        }
        if (_session.Take.HasMicrophone)
        {
            _panel.Children.Add(Toggle("Keep the microphone", Document.KeepsMicrophone, v => Edit(d => d with { KeepsMicrophone = v })));
            _panel.Children.Add(Slider("Microphone volume", 0, 1, () => Document.MicrophoneGain, v => Edit(d => d with { MicrophoneGain = v })));
        }
        if (!_session.Take.HasSystemAudio && !_session.Take.HasMicrophone) _panel.Children.Add(Caption("This recording has no sound."));
    }

    private void ExportSection()
    {
        _panel.Children.Add(Heading("Export"));
        _panel.Children.Add(Combo("Format", new (string, RecorderExportFormat)[] { ("Video (MP4)", RecorderExportFormat.Video), ("GIF", RecorderExportFormat.Gif) },
            Document.ResolvedExportFormat, value => { Edit(d => d with { ExportFormat = value.Raw() }); _settings.Set(DefaultsKey.RecorderExportFormat, value == RecorderExportFormat.Gif ? "gif" : "mp4"); Rebuild(); }));
        _panel.Children.Add(Combo("Speed", RecorderExportTiming.Presets.Select(s => ($"{s:0.##}×", s)).ToList(),
            Document.ExportTiming.Speed, value => Edit(d => d with { ExportSpeed = value })));
        if (Document.ResolvedExportFormat == RecorderExportFormat.Gif)
        {
            _panel.Children.Add(Combo("Frame rate", new (string, int)[] { ("8 per second", 8), ("12 per second", 12), ("15 per second", 15) },
                Document.ResolvedGifFrameRate, value => Edit(d => d with { GifFrameRate = value })));
            _panel.Children.Add(Slider("Size", 25, 100, () => Document.ResolvedGifScalePercent, v => Edit(d => d with { GifScalePercent = (int)Math.Round(v) }), "0\\%"));
        }
        else
        {
            _panel.Children.Add(Combo("Quality", new (string, RecorderQuality)[] { ("Small file", RecorderQuality.Small), ("Balanced", RecorderQuality.Balanced), ("High", RecorderQuality.High) },
                Document.ResolvedQuality, value => Edit(d => d with { Quality = value.Raw() })));
        }
    }

    // MARK: The selected item

    private void SelectedSection(RecorderItemRef item)
    {
        if (RecorderEditOps.Find(Document, item) is null) return;
        switch (item.Lane)
        {
            case RecorderLane.Cut:
                _panel.Children.Add(Heading("Cut"));
                _panel.Children.Add(Caption("This stretch is left out of the video. Drag its edges on the timeline to change it, or press Delete to bring it back."));
                break;
            case RecorderLane.Zoom: ZoomItem(item.Id); break;
            case RecorderLane.Text: TextItem(item.Id); break;
            case RecorderLane.Image: PictureItem(item.Id); break;
            case RecorderLane.Blur: BlurItem(item.Id); break;
        }
    }

    private void ZoomItem(Guid id)
    {
        if (Document.ZoomSegments.FirstOrDefault(z => z.Id == id) is not { } zoom) return;
        void Change(Func<RecorderTimeline.ZoomSegment, RecorderTimeline.ZoomSegment> f) =>
            Edit(d => d with { ZoomSegments = d.ZoomSegments.Select(z => z.Id == id ? f(z) : z).ToList() });
        _panel.Children.Add(Heading("Selected zoom"));
        _panel.Children.Add(Slider("Amount", RecorderSupport.ZoomAmountMin, RecorderSupport.ZoomAmountMax, () => zoom.Amount, v => Change(z => z with { Amount = v }), "0.0×"));
        _panel.Children.Add(Toggle("Follow the pointer", zoom.FollowsPointer, v =>
        {
            Change(z => v ? z with { FocusX = null, FocusY = null } : z with { FocusX = 0.5, FocusY = 0.5 });
            Rebuild();
        }));
        if (!zoom.FollowsPointer)
        {
            _panel.Children.Add(Slider("Aim across", 0, 1, () => zoom.FocusX ?? 0.5, v => Change(z => z with { FocusX = v })));
            _panel.Children.Add(Slider("Aim down", 0, 1, () => zoom.FocusY ?? 0.5, v => Change(z => z with { FocusY = v })));
        }
    }

    private static readonly (string, RecorderAnchor)[] Anchors =
    [
        ("Top left", RecorderAnchor.TopLeading), ("Top", RecorderAnchor.Top), ("Top right", RecorderAnchor.TopTrailing),
        ("Left", RecorderAnchor.Leading), ("Middle", RecorderAnchor.Center), ("Right", RecorderAnchor.Trailing),
        ("Bottom left", RecorderAnchor.BottomLeading), ("Bottom", RecorderAnchor.Bottom), ("Bottom right", RecorderAnchor.BottomTrailing),
    ];

    private void TextItem(Guid id)
    {
        if (Document.Texts.FirstOrDefault(t => t.Id == id) is not { } text) return;
        void Change(Func<RecorderTextOverlay, RecorderTextOverlay> f) => Edit(d => d with { Texts = d.Texts.Select(t => t.Id == id ? f(t) : t).ToList() });
        _panel.Children.Add(Heading("Selected caption"));
        var box = new TextBox { Text = text.Text, MaxLength = RecorderTextOverlay.MaximumLength, AcceptsReturn = false, Margin = new Thickness(0, 4, 0, 4) };
        box.TextChanged += (_, _) => Change(t => t with { Text = box.Text });
        _panel.Children.Add(box);
        _panel.Children.Add(Combo("Place", Anchors, text.Anchor, v => Change(t => t with { Anchor = v })));
        _panel.Children.Add(Slider("Size", RecorderTextOverlay.MinimumSize, RecorderTextOverlay.MaximumSize, () => text.Size, v => Change(t => t with { Size = v })));
        _panel.Children.Add(Combo("Colour", Enum.GetValues<RecorderTextPalette>().Select(p => (p.ToString(), p)).ToList(), text.Palette, v => Change(t => t with { Palette = v })));
    }

    private void PictureItem(Guid id)
    {
        if (Document.Images.FirstOrDefault(p => p.Id == id) is not { } picture) return;
        void Change(Func<RecorderImageOverlay, RecorderImageOverlay> f) => Edit(d => d with { Images = d.Images.Select(p => p.Id == id ? f(p) : p).ToList() });
        _panel.Children.Add(Heading("Selected picture"));
        _panel.Children.Add(Caption(System.IO.Path.GetFileName(picture.Path)));
        _panel.Children.Add(Combo("Place", Anchors, picture.Anchor, v => Change(p => p with { Anchor = v })));
        _panel.Children.Add(Slider("Size", RecorderImageOverlay.MinimumSize, RecorderImageOverlay.MaximumSize, () => picture.Size, v => Change(p => p with { Size = v })));
        _panel.Children.Add(Slider("Opacity", RecorderImageOverlay.MinimumOpacity, RecorderImageOverlay.MaximumOpacity, () => picture.Opacity, v => Change(p => p with { Opacity = v })));
        _panel.Children.Add(Action("Use another picture…", () =>
        {
            if (_pickPicture() is { } path) { Change(p => p with { Path = path }); Rebuild(); }
        }));
    }

    private void BlurItem(Guid id)
    {
        if (Document.Blurs.FirstOrDefault(b => b.Id == id) is not { } blur) return;
        void Change(Func<RecorderBlurRegion, RecorderBlurRegion> f) => Edit(d => d with { Blurs = d.Blurs.Select(b => b.Id == id ? f(b) : b).ToList() });
        _panel.Children.Add(Heading("Selected blur"));
        _panel.Children.Add(Slider("Strength", PixelOps.MinimumLevel, PixelOps.MaximumLevel, () => blur.Strength, v => Change(b => b with { Strength = (int)Math.Round(v) }), "0"));
        _panel.Children.Add(Slider("Left", 0, 1, () => blur.X, v => Change(b => b with { X = Math.Min(v, 1 - b.Width) })));
        _panel.Children.Add(Slider("Top", 0, 1, () => blur.Y, v => Change(b => b with { Y = Math.Min(v, 1 - b.Height) })));
        _panel.Children.Add(Slider("Width", RecorderBlurRegion.MinimumSide, 1, () => blur.Width, v => Change(b => b with { Width = Math.Min(v, 1 - b.X) })));
        _panel.Children.Add(Slider("Height", RecorderBlurRegion.MinimumSide, 1, () => blur.Height, v => Change(b => b with { Height = Math.Min(v, 1 - b.Y) })));
    }
}
