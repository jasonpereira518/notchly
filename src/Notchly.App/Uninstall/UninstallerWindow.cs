// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the uninstaller's window, the counterpart of upstream's UninstallerView and its app picker. On the left the programs Core
// accepts (desktop programs and packaged apps); on the right the checklist for the one picked: the program itself first, then what it left in
// AppData, ProgramData, the Start menu, the registry and the task list. Only an exact package or product match starts ticked.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Notchly.Core.Downloads;
using Notchly.Core.Uninstall;
using Wpf.Ui.Controls;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Notchly.App.Uninstall;

internal sealed class UninstallerWindow : FluentWindow
{
    private static UninstallerWindow? _current;
    private readonly UninstallerService _service;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly Wpf.Ui.Controls.TextBox _filter = new() { PlaceholderText = "Search programs", Margin = new Thickness(0, 0, 0, 8) };
    private readonly StackPanel _detail = new();
    private readonly Action _changed;
    private string _removing = "";

    public static void Open(UninstallerService service, InstalledProgram? program = null, bool cleanup = false)
    {
        if (_current is not { } window)
        {
            window = new UninstallerWindow(service);
            _current = window;
            window.Closed += (_, _) => _current = null;
            ((Window)window).Show();
        }
        else window.Activate();
        if (program is not null) service.Select(program, cleanup);
    }

    public static void CloseOpen() => _current?.Close();

    private UninstallerWindow(UninstallerService service)
    {
        _service = service;
        Title = "Uninstaller";
        Width = 960;
        Height = 740;
        MinWidth = 700;
        MinHeight = 440;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new Grid { Margin = new Thickness(18, 44, 18, 14) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new DockPanel { Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(_filter, Dock.Top);
        left.Children.Add(_filter);
        left.Children.Add(_list);
        root.Children.Add(left);
        var right = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _detail };
        Grid.SetColumn(right, 1);
        root.Children.Add(right);
        Content = root;
        _filter.TextChanged += (_, _) => FillList();
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is ListBoxItem { Tag: InstalledProgram program } && _service.Session.Phase is UninstallPhase.Empty or UninstallPhase.Done or UninstallPhase.Results) _service.Select(program);
        };
        _changed = () => Dispatcher.BeginInvoke(Rebuild);
        service.Changed += _changed;
        Closed += (_, _) => { service.Changed -= _changed; if (!service.Session.IsRemoving) service.Reset(); };
        _ = service.RefreshProgramsAsync();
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

    private void FillList()
    {
        var query = _filter.Text.Trim();
        var selectedId = (_list.SelectedItem as ListBoxItem)?.Tag is InstalledProgram chosen ? chosen.Id : null;
        _list.Items.Clear();
        foreach (var program in _service.Programs.Where(p => query.Length == 0 || p.ShownName.Contains(query, StringComparison.CurrentCultureIgnoreCase) || (p.Publisher?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)))
        {
            var panel = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
            panel.Children.Add(Text(program.ShownName, 13, FontWeights.SemiBold));
            var detail = string.Join("  ·  ", new[] { program.Publisher, program.Version, program.Kind == ProgramKind.Packaged ? "Store app" : null }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (detail.Length > 0) panel.Children.Add(Text(detail, 11, opacity: 0.65));
            var item = new ListBoxItem { Content = panel, Tag = program };
            _list.Items.Add(item);
            if (program.Id == selectedId) item.IsSelected = true;
        }
    }

    private void Rebuild()
    {
        if (_list.Items.Count == 0 || _service.Programs.Count != _list.Items.Count && _filter.Text.Length == 0) FillList();
        _detail.Children.Clear();
        _detail.Children.Add(Text("Uninstaller", 20, FontWeights.SemiBold));
        if (_service.PendingOffer is { } offer && _service.Session.Phase is UninstallPhase.Empty or UninstallPhase.Done)
        {
            var banner = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
            banner.Children.Add(Text($"{offer.ShownName} was removed. Look for what it left behind?", 13));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            row.Children.Add(ActionButton("Look for leftovers", () => _service.Select(offer, cleanupOnly: true), primary: true));
            row.Children.Add(ActionButton("Not now", _service.ClearPendingOffer));
            banner.Children.Add(row);
            _detail.Children.Add(banner);
        }
        var session = _service.Session;
        if (session.Refusal is { } refusal) _detail.Children.Add(Text(refusal.Message(), 12, opacity: 0.85));
        switch (session.Phase)
        {
            case UninstallPhase.Empty: _detail.Children.Add(Text(_service.Loading ? "Reading what is installed…" : "Pick a program on the left. Its own uninstaller runs first, then you review what it left behind.", 13, opacity: 0.75)); break;
            case UninstallPhase.Scanning: Busy($"Looking for what {session.Target?.Name} uses…"); break;
            case UninstallPhase.Results: Results(session); break;
            case UninstallPhase.Removing: Busy(_removing.Length > 0 ? _removing : "Removing…"); break;
            default: DonePanel(session); break;
        }
    }

    private void Busy(string message)
    {
        _detail.Children.Add(Text(message, 13, opacity: 0.85));
        _detail.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 10, 0, 10) });
    }

    private static string GroupTitle(LeftoverCategory category) => category switch
    {
        LeftoverCategory.App => "The program",
        LeftoverCategory.Roaming => "Settings and data in AppData (Roaming)",
        LeftoverCategory.Local => "Data in AppData (Local)",
        LeftoverCategory.ProgramData => "Shared data in ProgramData (needs administrator)",
        LeftoverCategory.PackageData => "Store app data",
        LeftoverCategory.StartMenu => "Start menu entries",
        LeftoverCategory.Startup => "Start-up entries",
        LeftoverCategory.Registry => "Registry entries",
        LeftoverCategory.Task => "Scheduled tasks",
        _ => "Other",
    };

    private void Results(UninstallSession session)
    {
        _detail.Children.Add(Text(session.Target?.Name ?? "", 16, FontWeights.SemiBold));
        if (session.PackageCheckFailed)
        {
            _detail.Children.Add(Text("Windows could not tell whether winget manages this program, so nothing is removed yet.", 12, opacity: 0.85));
            _detail.Children.Add(ActionButton("Check again", session.RetryPackageCheck));
        }
        else if (session.PackageId is { } id) _detail.Children.Add(Text($"winget manages this program ({id}); it will be removed with winget.", 12, opacity: 0.75));
        if (session.Offer is not null) _detail.Children.Add(Text("The program is already removed; these are what it left behind.", 12, opacity: 0.75));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
        var remove = ActionButton($"Remove ({DownloadSupport.FormatBytes(session.SelectedSize)})", () => { _removing = "Removing…"; _ = _service.RemoveAsync(new Progress<string>(m => { _removing = m; Dispatcher.BeginInvoke(Rebuild); })); }, primary: true);
        remove.IsEnabled = session.CanRemoveSelected;
        actions.Children.Add(remove);
        actions.Children.Add(ActionButton(session.Bulk == BulkSelection.All ? "Clear all" : "Tick all", () => { session.SetAllIncluded(session.Bulk.NextInclude()); Rebuild(); }));
        actions.Children.Add(ActionButton("Cancel", _service.Reset));
        _detail.Children.Add(actions);
        foreach (var group in session.Items.GroupBy(i => i.Category).OrderBy(g => (int)g.Key))
        {
            var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            panel.Children.Add(Text(GroupTitle(group.Key), 13, FontWeights.SemiBold));
            foreach (var item in group.Take(80))
            {
                var row = new Grid { Margin = new Thickness(14, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = item.Category == LeftoverCategory.App ? item.Name : item.Confidence == LeftoverMatch.Exact ? item.Name : $"{item.Name}   ·   a guess from the name";
                var box = new CheckBox { IsChecked = item.Include, Content = label, ToolTip = item.Path };
                var captured = item;
                box.Click += (_, _) => { session.SetInclude(box.IsChecked == true, captured.Id); Rebuild(); };
                row.Children.Add(box);
                if (item.Size > 0)
                {
                    var size = Text(DownloadSupport.FormatBytes(item.Size), 12, opacity: 0.65);
                    size.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(size, 1);
                    row.Children.Add(size);
                }
                panel.Children.Add(row);
            }
            _detail.Children.Add(panel);
        }
    }

    private void DonePanel(UninstallSession session)
    {
        var done = session.Done;
        _detail.Children.Add(Text(done is { HasLeftovers: false } or null ? $"Removed. {DownloadSupport.FormatBytes(done?.Freed ?? 0)} freed." : $"{DownloadSupport.FormatBytes(done.Freed)} freed. {done.Failed.Count} items could not be removed.", 14, opacity: 0.95));
        if (done is { HasLeftovers: true })
        {
            if (done.NeedsAdministrator) _detail.Children.Add(Text("Some of them are in places only an administrator may change. Run the uninstaller again and accept the Windows prompt.", 12, opacity: 0.8));
            foreach (var failed in done.Failed.Take(20)) _detail.Children.Add(Text(failed.Path, 11, opacity: 0.65));
        }
        if (_service.Note is { } note) _detail.Children.Add(Text(note, 12, opacity: 0.8));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(ActionButton("Done", () => { _service.Reset(); _ = _service.RefreshProgramsAsync(); }, primary: true));
        _detail.Children.Add(row);
    }
}
