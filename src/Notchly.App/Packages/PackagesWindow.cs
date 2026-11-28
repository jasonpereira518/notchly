// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the package manager window, the counterpart of upstream's Homebrew panel. Installed shows what winget and the Store manage
// (updates first), Find searches both sources. Install, update and remove run one at a time with a live card, a log and a cancel.
using System.Windows;
using System.Windows.Controls;
using Notchly.Core.Packages;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Notchly.App.Packages;

internal sealed class PackagesWindow : FluentWindow
{
    private static PackagesWindow? _current;
    private readonly PackagesService _service;
    private readonly StackPanel _list = new();
    private readonly StackPanel _card = new();
    private readonly Wpf.Ui.Controls.TextBox _search = new() { PlaceholderText = "Search winget and the Store", Margin = new Thickness(0, 8, 0, 8) };
    private readonly TextBox _log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly Action _changed;
    private bool _finding;
    private System.Windows.Threading.DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(450) };

    public static void Open(PackagesService service)
    {
        if (_current is { } open) { open.Activate(); return; }
        _current = new PackagesWindow(service);
        _current.Closed += (_, _) => _current = null;
        ((Window)_current).Show();
    }

    public static void CloseOpen() => _current?.Close();

    private PackagesWindow(PackagesService service)
    {
        _service = service;
        Title = "Packages";
        Width = 780;
        Height = 760;
        MinWidth = 560;
        MinHeight = 440;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new StackPanel { Margin = new Thickness(18, 44, 18, 14) };
        root.Children.Add(Text("Packages", 20, FontWeights.SemiBold));
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        tabs.Children.Add(ActionButton("Installed", () => { _finding = false; Rebuild(); }));
        tabs.Children.Add(ActionButton("Find", () => { _finding = true; Rebuild(); _search.Focus(); }));
        tabs.Children.Add(ActionButton("Update all", () => _ = _service.UpgradeAllAsync()));
        tabs.Children.Add(ActionButton("Refresh", () => _ = _service.RefreshInstalledAsync()));
        root.Children.Add(tabs);
        root.Children.Add(_search);
        root.Children.Add(_card);
        root.Children.Add(_log);
        root.Children.Add(_list);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
        _typing.Tick += (_, _) => { _typing.Stop(); _ = _service.SearchAsync(_search.Text); };
        _search.TextChanged += (_, _) => { _finding = true; _typing.Stop(); _typing.Start(); };
        _changed = () => Dispatcher.BeginInvoke(Rebuild);
        service.Changed += _changed;
        Closed += (_, _) => service.Changed -= _changed;
        if (service.Installed.Count == 0) _ = service.RefreshInstalledAsync();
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
        _card.Children.Clear();
        _list.Children.Clear();
        _search.Visibility = _finding ? Visibility.Visible : Visibility.Collapsed;
        if (_service.WingetMissing)
        {
            _list.Children.Add(Text("winget is not installed on this PC. Install the App Installer from the Microsoft Store, then press Refresh.", 13, opacity: 0.85));
            return;
        }
        if (_service.Status is { } status) AddCard(status);
        _log.Visibility = _service.LogText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_log.Text != _service.LogText) { _log.Text = _service.LogText; _log.ScrollToEnd(); }
        if (_service.Error is { } error) _list.Children.Add(Text(error, 12, opacity: 0.9));
        var packages = _finding ? _service.SearchResults : _service.Installed;
        if (_service.Loading && !_finding) _list.Children.Add(Text("Reading what winget knows about this PC…", 12, opacity: 0.7));
        if (_service.Searching) _list.Children.Add(Text("Searching…", 12, opacity: 0.7));
        if (_finding && packages.Count == 0 && !_service.Searching && _search.Text.Trim().Length >= 2) _list.Children.Add(Text("Nothing found.", 12, opacity: 0.7));
        foreach (var package in packages) _list.Children.Add(Row(package));
    }

    private void AddCard(OperationStatus status)
    {
        var name = status.Package?.Name ?? status.Operation.ToString();
        var line = status.IsActive ? $"{name}: {status.Phase.ToString().ToLowerInvariant()}" : status.Result switch
        {
            OperationResult.Succeeded => $"{name}: done",
            OperationResult.Cancelled => $"{name}: cancelled",
            OperationResult.NeedsElevation => $"{name}: needs administrator rights",
            _ => $"{name}: failed" + (status.LastActivity is { Length: > 0 } why ? " — " + why.Trim() : ""),
        };
        _card.Children.Add(Text(line, 13, FontWeights.SemiBold));
        if (status.IsActive)
        {
            _card.Children.Add(new ProgressBar { Minimum = 0, Maximum = 1, Value = status.ProgressFraction ?? 0, IsIndeterminate = status.ProgressFraction is null, Height = 5, Margin = new Thickness(0, 6, 0, 6) });
            _card.Children.Add(ActionButton("Cancel", _service.CancelOperation));
        }
        else _card.Children.Add(ActionButton("Clear log", _service.ClearLog));
    }

    private UIElement Row(PackageEntry package)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        text.Children.Add(Text(package.Name, 13, FontWeights.SemiBold));
        var detail = $"{package.Id}  ·  {(package.IsInstalled ? (package.IsUpdateAvailable ? package.VersionSummary : package.InstalledVersion) : package.AvailableVersion)}  ·  {(package.Source == PackageSource.MsStore ? "Store" : "winget")}";
        text.Children.Add(Text(detail, 11, opacity: 0.65));
        grid.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var busy = _service.IsBusy;
        if (!package.IsInstalled) { var install = ActionButton("Install", () => _ = _service.InstallAsync(package), primary: true); install.IsEnabled = !busy; buttons.Children.Add(install); }
        else
        {
            if (package.IsUpdateAvailable) { var update = ActionButton("Update", () => _ = _service.UpgradeAsync(package), primary: true); update.IsEnabled = !busy; buttons.Children.Add(update); }
            var remove = ActionButton("Remove", () => Confirm(package));
            remove.IsEnabled = !busy;
            buttons.Children.Add(remove);
        }
        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        return grid;
    }

    private void Confirm(PackageEntry package)
    {
        var answer = System.Windows.MessageBox.Show(this, $"Remove {package.Name}?\nwinget will run its uninstaller.", "Remove", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Question);
        if (answer == System.Windows.MessageBoxResult.OK) _ = _service.UninstallAsync(package);
    }
}
