// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the cleaner's window, the counterpart of upstream's CleanerView. A scan fills a review list grouped by category; each row
// can be ticked or cleared, and only what is ticked is cleaned. Evidence decides what starts ticked (Core's policy): strong and cheap to
// rebuild is ticked, anything that is a guess waits unticked for the person's eye.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Notchly.Core.Cleaner;
using Notchly.Core.Downloads;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.Cleaner;

internal sealed class CleanerWindow : FluentWindow
{
    private static CleanerWindow? _current;
    private readonly CleanerService _service;
    private readonly StackPanel _body = new();
    private readonly Action _changed;

    public static void Open(App app, CleanerService service)
    {
        if (_current is { } open) { open.Activate(); return; }
        _current = new CleanerWindow(service);
        _current.Closed += (_, _) => _current = null;
        ((Window)_current).Show();
    }

    public static void CloseOpen() => _current?.Close();

    private CleanerWindow(CleanerService service)
    {
        _service = service;
        Title = "Cleaner";
        Width = 720;
        Height = 760;
        MinWidth = 520;
        MinHeight = 420;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body, Margin = new Thickness(18, 44, 18, 14) };
        Content = scroll;
        _changed = () => Dispatcher.BeginInvoke(Rebuild);
        service.Changed += _changed;
        Closed += (_, _) => { service.Changed -= _changed; if (service.Session.Phase is CleanerPhase.Scanning) service.CancelScan(); else if (service.Session.Phase is CleanerPhase.Results or CleanerPhase.Done) service.Reset(); };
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
        var button = new Wpf.Ui.Controls.Button { Content = label, Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0), Appearance = primary ? ControlAppearance.Primary : ControlAppearance.Secondary };
        button.Click += (_, _) => click();
        return button;
    }

    private static string CategoryTitle(CleanerCategory category) => category switch
    {
        CleanerCategory.Leftovers => "Leftover app data",
        CleanerCategory.StartupItems => "Start-up entries that go nowhere",
        CleanerCategory.Caches => "Caches",
        CleanerCategory.Logs => "Logs and crash reports",
        CleanerCategory.Developer => "Developer caches",
        CleanerCategory.RecycleBin => "Recycle Bin",
        CleanerCategory.DeviceBackups => "Phone and tablet backups",
        _ => "Old screenshots",
    };

    private static string CategoryNote(CleanerCategory category) => category switch
    {
        CleanerCategory.Leftovers => "Data of packaged apps that are no longer installed. Check each before cleaning: this is a guess from the folder's name.",
        CleanerCategory.StartupItems => "Programs that start with Windows but are not there any more.",
        CleanerCategory.Caches => "Temporary data apps rebuild when they need it. They may start slower once.",
        CleanerCategory.Logs => "Diagnostic text apps write again as they run.",
        CleanerCategory.Developer => "Package and build caches that download again on the next build.",
        CleanerCategory.RecycleBin => "Everything in the Recycle Bin, deleted for good.",
        CleanerCategory.DeviceBackups => "Backups of your devices can be the only copy. Never ticked for you.",
        _ => "Screenshots that kept their default name and went untouched for a while.",
    };

    private void Rebuild()
    {
        _body.Children.Clear();
        _body.Children.Add(Text("Cleaner", 20, FontWeights.SemiBold));
        var session = _service.Session;
        switch (session.Phase)
        {
            case CleanerPhase.Idle: Idle(); break;
            case CleanerPhase.Scanning: Scanning(); break;
            case CleanerPhase.Results: Results(session); break;
            case CleanerPhase.Cleaning: Cleaning(); break;
            default: Done(session); break;
        }
    }

    private void Idle()
    {
        _body.Children.Add(Text("Finds caches, logs, forgotten leftovers and other things your PC can do without, and shows you what it found before anything is removed. Nothing is deleted until you press Clean.", 13, opacity: 0.8));
        var last = _service.LastAutomaticRun;
        if (last.Stamp > 0)
        {
            var when = DateTimeOffset.FromUnixTimeSeconds((long)last.Stamp).LocalDateTime.ToString("g");
            _body.Children.Add(Text(CleanerResultText.LastRunLine(last.Freed, last.Failed, when), 12, opacity: 0.7));
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(ActionButton("Scan", () => _ = _service.ScanAsync(), primary: true));
        _body.Children.Add(row);
    }

    private void Scanning()
    {
        var category = _service.Scanning;
        _body.Children.Add(Text(category is null ? "Looking…" : $"Looking at: {CategoryTitle(category.Value).ToLowerInvariant()}…", 13, opacity: 0.85));
        _body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 10, 0, 10) });
        var found = _service.Session.Items.Count;
        if (found > 0) _body.Children.Add(Text($"{found} found so far, {CleanerResultText_Size(_service.Session.TotalSize)}", 12, opacity: 0.7));
        _body.Children.Add(ActionButton("Stop", _service.CancelScan));
    }

    private static string CleanerResultText_Size(long bytes) => DownloadSupport.FormatBytes(bytes);

    private void Results(CleanerSession session)
    {
        if (session.Items.Count == 0)
        {
            _body.Children.Add(Text(CleanerResultText.NothingFound, 14, opacity: 0.9));
            _body.Children.Add(ActionButton("Scan again", () => { _service.Reset(); _ = _service.ScanAsync(); }));
            return;
        }
        _body.Children.Add(Text($"{session.Items.Count} things found, {CleanerResultText_Size(session.TotalSize)} in all. {session.SelectedCount} ticked, {CleanerResultText_Size(session.SelectedSize)}.", 13, opacity: 0.85));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
        var clean = ActionButton($"Clean {CleanerResultText_Size(session.SelectedSize)}", () => _ = _service.CleanAsync(), primary: true);
        clean.IsEnabled = session.SelectedCount > 0;
        actions.Children.Add(clean);
        actions.Children.Add(ActionButton("Scan again", () => { _service.Reset(); _ = _service.ScanAsync(); }));
        _body.Children.Add(actions);
        foreach (var category in CleanerCategories.All)
        {
            var items = session.ItemsIn(category);
            if (items.Count == 0) continue;
            _body.Children.Add(Section(category, items));
        }
    }

    private UIElement Section(CleanerCategory category, IReadOnlyList<CleanerItem> items)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var allOn = items.All(i => i.Include);
        var header = new CheckBox { IsChecked = allOn ? true : items.Any(i => i.Include) ? null : false, IsThreeState = true, Content = $"{CategoryTitle(category)}   ({items.Count}, {CleanerResultText_Size(items.Sum(i => i.Size))})", FontWeight = FontWeights.SemiBold };
        header.Click += (_, _) => _service.SetInclude(category, header.IsChecked == true || (header.IsChecked is null && !allOn));
        panel.Children.Add(header);
        var note = Text(CategoryNote(category), 11, opacity: 0.65);
        note.Margin = new Thickness(24, 2, 0, 4);
        panel.Children.Add(note);
        foreach (var item in items.Take(60))
        {
            var row = new Grid { Margin = new Thickness(24, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var box = new CheckBox { IsChecked = item.Include, Content = ItemLabel(item), ToolTip = item.Path };
            var captured = item;
            box.Click += (_, _) => _service.SetInclude(captured.Id, box.IsChecked == true);
            row.Children.Add(box);
            var size = Text(CleanerResultText_Size(item.Size), 12, opacity: 0.7);
            size.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(size, 1);
            row.Children.Add(size);
            panel.Children.Add(row);
        }
        if (items.Count > 60) panel.Children.Add(Text($"and {items.Count - 60} smaller ones (ticking the group above includes them)", 11, opacity: 0.6));
        return panel;
    }

    private static string ItemLabel(CleanerItem item) =>
        item.Category == CleanerCategory.RecycleBin ? "Everything in the Recycle Bin"
        : string.IsNullOrEmpty(item.Detail) || item.Detail == item.Name ? item.Name : $"{item.Name}   ·   {item.Detail}";

    private void Cleaning()
    {
        _body.Children.Add(Text("Cleaning…", 13, opacity: 0.85));
        _body.Children.Add(new ProgressBar { Minimum = 0, Maximum = 1, Value = _service.CleanProgress, Height = 6, Margin = new Thickness(0, 10, 0, 10) });
        _body.Children.Add(ActionButton("Stop", _service.CancelClean));
    }

    private void Done(CleanerSession session)
    {
        var result = session.Result ?? CleanerRunResult.Empty;
        _body.Children.Add(Text(CleanerResultText.NotificationBody(result.FreedBytes, result.Failed), 14, opacity: 0.95));
        foreach (var tally in result.Categories)
            _body.Children.Add(Text($"{CategoryTitle(tally.Category)}: {tally.Cleaned} cleaned" + (tally.Failed > 0 ? $", {tally.Failed} left in place" : "") + $" ({CleanerResultText_Size(tally.FreedBytes)})", 12, opacity: 0.7));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(ActionButton("Done", () => { _service.Reset(); }, primary: true));
        row.Children.Add(ActionButton("Scan again", () => { _service.Reset(); _ = _service.ScanAsync(); }));
        _body.Children.Add(row);
    }
}
