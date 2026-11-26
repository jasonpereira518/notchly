// SPDX-License-Identifier: GPL-3.0-or-later
// Settings → Tools → Screen recorder: the Windows counterpart of upstream's ScreenRecorderSettings view. The shortcut (off until turned
// on), what is recorded and how, where it goes, and what happens afterwards. Quality, frame rate and audio choices apply to the next
// recording; the editor's own choices (looks, zoom amount, export format) live in the editor.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Notchly.App.Platform.Audio;
using Notchly.App.Recorder;
using Notchly.Core.Features;
using Notchly.Core.Settings;
using Wpf.Ui.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using FontFamily = System.Windows.Media.FontFamily;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.Shell;

internal sealed partial class SettingsPages
{
    private const string RecorderNote = "Record an area, a window or a whole display, with the computer's sound and the microphone. When you stop, an editor opens to trim, cut, zoom, add captions or hide parts, then save as MP4 or GIF. The shortcut is off until you turn it on.";

    private void AddRecorderSection(StackPanel page)
    {
        var settings = app.Settings;
        page.Children.Add(Section("Screen recorder"));
        page.Children.Add(Caption(RecorderNote));
        if (!settings.IsAvailable(AppFeature.ScreenRecorder)) page.Children.Add(Caption("Install Screen recording in Features to use it."));
        page.Children.Add(Toggle("Recording shortcut", "Starts a recording, and stops the one that is running.", DefaultsKey.RecorderShortcutEnabled, ""));
        page.Children.Add(Card("Shortcut", ShortcutNote, "", new ShortcutRecorder(settings, DefaultsKey.RecorderShortcut)));
        page.Children.Add(Toggle("Show the capture menu on the shortcut", "Off starts straight at choosing an area.", DefaultsKey.RecorderShowCaptureMenuOnShortcut, ""));
        page.Children.Add(NumberChoice("Countdown", "Seconds to wait after choosing what to record.", DefaultsKey.RecorderCountdown,
            [(0, "None"), (3, "3 seconds"), (5, "5 seconds"), (10, "10 seconds")]));
        page.Children.Add(NumberChoice("Frame rate", "Sixty is smoother; thirty makes smaller files.", DefaultsKey.RecorderFrameRate, [(30, "30 per second"), (60, "60 per second")]));
        page.Children.Add(Choice("Quality", "How much detail the saved video keeps. Small also halves its size on screen.", DefaultsKey.RecorderQuality,
            [("small", "Small file"), ("balanced", "Balanced"), ("high", "High")]));
        page.Children.Add(Toggle("Record the computer's sound", "Everything playing, or just the window when one window is recorded.", DefaultsKey.RecorderSystemAudio, ""));
        page.Children.Add(Toggle("Record the microphone", "Windows may ask whether apps can use the microphone.", DefaultsKey.RecorderMicrophone, ""));
        page.Children.Add(MicrophoneCard());
        page.Children.Add(Toggle("Open the editor afterwards", "Off saves the recording straight away, with the click zooms and the pointer added.", DefaultsKey.RecorderOpenEditor, ""));
        page.Children.Add(Toggle("Zoom in on clicks", "Starts every new recording with zooms where you clicked and typed.", DefaultsKey.RecorderAutomaticZoom, ""));
        page.Children.Add(RecorderFolderCard());
        page.Children.Add(NumberChoice("GIF frame rate", "For recordings exported as a GIF.", DefaultsKey.RecorderGifFrameRate, [(8, "8 per second"), (12, "12 per second"), (15, "15 per second")]));

        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("Record now", () => app.Features.Get<ScreenRecorderService>(AppFeature.ScreenRecorder)?.Toggle()));
        buttons.Children.Add(ActionButton("Forget saved looks", () => settings.Set(DefaultsKey.RecorderEditorPresets, "[]")));
        buttons.Children.Add(ActionButton("Delete leftover recordings", () => { ScreenRecorderService.SweepTakes(); }));
        page.Children.Add(buttons);
    }

    private CardControl MicrophoneCard()
    {
        var combo = new ComboBox { MinWidth = 240 };
        combo.Items.Add(new ComboBoxItem { Content = "The default microphone", Tag = "" });
        foreach (var device in AudioDevices.List(input: true)) combo.Items.Add(new ComboBoxItem { Content = device.Name, Tag = device.Id });
        var current = app.Settings.GetString(DefaultsKey.RecorderMicrophoneDevice);
        foreach (ComboBoxItem item in combo.Items) if ((string)item.Tag == current) combo.SelectedItem = item;
        if (combo.SelectedItem is null) combo.SelectedIndex = 0;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string id }) app.Settings.Set(DefaultsKey.RecorderMicrophoneDevice, id); };
        return Card("Microphone", null, "", combo);
    }

    private CardControl RecorderFolderCard()
    {
        var path = new TextBlock { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360, Margin = new Thickness(0, 2, 0, 0) };
        string Show() => app.Settings.GetString(DefaultsKey.RecorderSaveFolder) is { Length: > 0 } folder ? folder : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) + "  (Desktop)";
        path.Text = Show();
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = "Save recordings to", FontSize = 14 });
        header.Children.Add(path);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(ActionButton("Choose folder…", () =>
        {
            var dialog = new OpenFolderDialog { Title = "Choose where recordings are saved" };
            if (dialog.ShowDialog(Window.GetWindow(path)) != true) return;
            app.Settings.Set(DefaultsKey.RecorderSaveFolder, dialog.FolderName);
            path.Text = Show();
        }));
        buttons.Children.Add(ActionButton("Use the Desktop", () => { app.Settings.Set(DefaultsKey.RecorderSaveFolder, ""); path.Text = Show(); }));
        buttons.Children.Add(ActionButton("Open folder", () =>
        {
            var folder = app.Settings.GetString(DefaultsKey.RecorderSaveFolder);
            Platform.Shell.ShellActions.Open(Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        }));
        return new CardControl { Header = header, Icon = new FontIcon { Glyph = "", FontFamily = new FontFamily("Segoe Fluent Icons") }, Content = buttons, Margin = new Thickness(0, 0, 0, 4) };
    }
}
