// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the app updates list, the counterpart of upstream's AppUpdatesListView. One list of what has a newer version, ticked rows are
// updated one after another with winget, a right click skips a release or stops checking an app, and what was hidden can be brought back.
using System.Windows;
using System.Windows.Controls;
using Notchly.Core.AppUpdates;
using Notchly.Core.Packages;
using Wpf.Ui.Controls;
using CheckBox = System.Windows.Controls.CheckBox;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.AppUpdates;

internal sealed class AppUpdatesWindow : FluentWindow
{
    private static AppUpdatesWindow? _current;
    private readonly AppUpdatesService _service;
    private readonly Packages.PackagesService? _packages;
    private readonly StackPanel _body = new();
    private readonly Action _changed;

    public static void Open(AppUpdatesService service, Packages.PackagesService? packages)
    {
        if (_current is { } open) { open.Activate(); return; }
        _current = new AppUpdatesWindow(service, packages);
        _current.Closed += (_, _) => _current = null;
        ((Window)_current).Show();
    }

    public static void CloseOpen() => _current?.Close();

    private AppUpdatesWindow(AppUpdatesService service, Packages.PackagesService? packages)
    {
        _service = service;
        _packages = packages;
        Title = "App updates";
        Width = 760;
        Height = 740;
        MinWidth = 560;
        MinHeight = 420;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body, Margin = new Thickness(18, 44, 18, 14) };
        _changed = () => Dispatcher.BeginInvoke(Rebuild);
        service.Changed += _changed;
        if (packages is not null) packages.Changed += _changed;
        Closed += (_, _) => { service.Changed -= _changed; if (packages is not null) packages.Changed -= _changed; };
        Rebuild();
        service.CheckIfNeeded();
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
        _body.Children.Add(Text("App updates", 20, FontWeights.SemiBold));
        var last = _service.LastChecked;
        _body.Children.Add(Text(_service.Checking ? "Checking…" : last is null ? "Not checked yet." : $"Last checked {last.Value.LocalDateTime:g}.", 12, opacity: 0.7));
        if (_service.Error is { } error) _body.Children.Add(Text(error, 12, opacity: 0.9));
        var items = _service.Items;
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
        var update = ActionButton($"Update {(_service.Selection.Count == 0 ? "" : $"({_service.Selection.Count})")}".Trim(), () => _ = _service.UpdateSelectedAsync(), primary: true);
        update.IsEnabled = !_service.Updating && _service.Selection.Count > 0;
        top.Children.Add(update);
        top.Children.Add(ActionButton("Tick all", _service.SelectAll));
        top.Children.Add(ActionButton("Check now", () => _ = _service.CheckAsync()));
        top.Children.Add(ActionButton("Open Store updates", _service.OpenStoreUpdates));
        _body.Children.Add(top);
        if (_packages?.Status is { IsActive: true } status) _body.Children.Add(Card(status));
        if (items.Count == 0 && !_service.Checking && last is not null) _body.Children.Add(Text("Everything winget knows about is up to date.", 13, opacity: 0.8));
        foreach (var item in items) _body.Children.Add(Row(item));
        if (_service.UncomparableNames.Count > 0)
            _body.Children.Add(Text("winget cannot compare versions for: " + string.Join(", ", _service.UncomparableNames) + ".", 11, opacity: 0.65));
        if (_service.Rules.Count > 0)
        {
            _body.Children.Add(Text("Hidden", 13, FontWeights.SemiBold));
            foreach (var rule in _service.Rules)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
                row.Children.Add(Text(rule.Version is null ? $"{rule.Name}: not checked" : $"{rule.Name}: version {rule.Version} skipped", 12, opacity: 0.8));
                var back = ActionButton("Show again", () => _service.RemoveRule(rule));
                back.Margin = new Thickness(10, 0, 0, 0);
                row.Children.Add(back);
                _body.Children.Add(row);
            }
        }
    }

    private UIElement Card(OperationStatus status)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
        panel.Children.Add(Text($"{status.Package?.Name ?? "Working"}: {status.Phase.ToString().ToLowerInvariant()}", 12, opacity: 0.85));
        panel.Children.Add(new ProgressBar { Minimum = 0, Maximum = 1, Value = status.ProgressFraction ?? 0, IsIndeterminate = status.ProgressFraction is null, Height = 5, Margin = new Thickness(0, 4, 0, 0) });
        return panel;
    }

    private UIElement Row(UpdateItem item)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new CheckBox { IsChecked = _service.Selection.Contains(item.Id), IsEnabled = item.IsSelectable };
        var label = new StackPanel();
        label.Children.Add(Text(item.Name, 13, FontWeights.SemiBold));
        label.Children.Add(Text(item.VersionSummary + (item.Source == UpdateSource.Store ? "   ·   opens the Store" : ""), 11, opacity: 0.65));
        box.Content = label;
        box.Click += (_, _) => _service.Toggle(item);
        grid.Children.Add(box);
        var update = ActionButton(item.CanInstallInPlace ? "Update" : "Open Store", () => _ = _service.UpdateAsync(item));
        update.IsEnabled = !_service.Updating;
        Grid.SetColumn(update, 1);
        grid.Children.Add(update);
        var menu = new ContextMenu();
        var skip = new MenuItem { Header = $"Skip version {item.LatestVersion}" };
        skip.Click += (_, _) => _service.SkipVersion(item);
        var stop = new MenuItem { Header = "Stop checking this app" };
        stop.Click += (_, _) => _service.ExcludeApp(item);
        menu.Items.Add(skip);
        menu.Items.Add(stop);
        grid.ContextMenu = menu;
        return grid;
    }
}
