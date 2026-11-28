// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the WhatsApp downloads review, the counterpart of upstream's review sheet. It lists the files in Downloads that Windows marks as
// coming from WhatsApp and are old enough to clean, lets the person tick what to send to the Recycle Bin, and runs or undoes the organizer.
using System.Windows;
using System.Windows.Controls;
using Notchly.Core.Downloads;
using Notchly.Core.ManagedDownloads;
using Wpf.Ui.Controls;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.ManagedDownloads;

internal sealed class WhatsAppDownloadsWindow : FluentWindow
{
    private static WhatsAppDownloadsWindow? _current;
    private readonly WhatsAppDownloadsService _service;
    private readonly StackPanel _body = new();
    private readonly Action _changed;

    public static void Open(WhatsAppDownloadsService service)
    {
        if (_current is { } open) { open.Activate(); return; }
        _current = new WhatsAppDownloadsWindow(service);
        _current.Closed += (_, _) => _current = null;
        ((Window)_current).Show();
        _ = service.ScanAsync();
    }

    public static void CloseOpen() => _current?.Close();

    private WhatsAppDownloadsWindow(WhatsAppDownloadsService service)
    {
        _service = service;
        Title = "WhatsApp downloads";
        Width = 700;
        Height = 700;
        MinWidth = 520;
        MinHeight = 400;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body, Margin = new Thickness(18, 44, 18, 14) };
        _changed = () => Dispatcher.BeginInvoke(Rebuild);
        service.Changed += _changed;
        Closed += (_, _) => service.Changed -= _changed;
        Rebuild();
    }

    private static TextBlock Text(string text, double size = 13, FontWeight? weight = null, double opacity = 1)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Opacity = opacity, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return block;
    }

    private static Wpf.Ui.Controls.Button ActionButton(string label, Action click, bool primary = false)
    {
        var button = new Wpf.Ui.Controls.Button { Content = label, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Appearance = primary ? ControlAppearance.Primary : ControlAppearance.Secondary };
        button.Click += (_, _) => click();
        return button;
    }

    private void Rebuild()
    {
        _body.Children.Clear();
        _body.Children.Add(Text("WhatsApp downloads", 20, FontWeights.SemiBold));
        _body.Children.Add(Text("Files in Downloads that Windows marks as coming from WhatsApp. Nothing is read except the mark, and nothing leaves this PC.", 12, opacity: 0.7));
        if (_service.Scanning || _service.Cleaning || _service.Organizing)
        {
            _body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 5, Margin = new Thickness(0, 10, 0, 6) });
            _body.Children.Add(Text(_service.Scanning ? "Looking…" : _service.Cleaning ? "Cleaning…" : "Organizing…", 12, opacity: 0.8));
            return;
        }
        var candidates = _service.Candidates;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
        var clean = ActionButton($"Send {WhatsAppCandidates.SelectedCount(candidates)} to the Recycle Bin ({DownloadSupport.FormatBytes(WhatsAppCandidates.SelectedBytes(candidates))})", () => _ = _service.CleanAsync(), primary: true);
        clean.IsEnabled = WhatsAppCandidates.SelectedCount(candidates) > 0;
        row.Children.Add(clean);
        row.Children.Add(ActionButton("Look again", () => _ = _service.ScanAsync()));
        _body.Children.Add(row);
        var organize = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        organize.Children.Add(ActionButton("Organize now", () => _ = _service.OrganizeAsync(manual: true)));
        var undo = ActionButton("Undo the last organizing", () => _ = _service.UndoAsync());
        undo.IsEnabled = _service.CanUndo;
        organize.Children.Add(undo);
        _body.Children.Add(organize);
        if (_service.Status is { } status) _body.Children.Add(Text(status, 12, opacity: 0.85));
        if (candidates.Count == 0) _body.Children.Add(Text("Nothing from WhatsApp is old enough to clean.", 13, opacity: 0.75));
        foreach (var candidate in candidates.Take(200))
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var box = new CheckBox { IsChecked = candidate.Include, Content = $"{candidate.Name}   ·   {candidate.Category.ToString().ToLowerInvariant()}   ·   {candidate.DownloadedAt.LocalDateTime:d}", ToolTip = candidate.Path };
            var captured = candidate;
            box.Click += (_, _) => _service.SetInclude(captured.Id, box.IsChecked == true);
            grid.Children.Add(box);
            var size = Text(DownloadSupport.FormatBytes(candidate.Size), 12, opacity: 0.65);
            Grid.SetColumn(size, 1);
            grid.Children.Add(size);
            _body.Children.Add(grid);
        }
    }
}
