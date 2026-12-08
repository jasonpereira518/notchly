// SPDX-License-Identifier: GPL-3.0-or-later
// The flyout above the notification area: the Windows counterpart of upstream's menu-bar popover
// (UI/MenuPanel). Sections appear as their features are ported; for now, the island's controls.
using System.Windows;
using Notchly.App.Island;
using Notchly.Core.Features;
using Notchly.Core.Settings;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Notchly.App.Shell;

public partial class PanelWindow : FluentWindow
{
    private readonly App _app;
    private bool _updating;
    private readonly PanelMixer _mixer;
    private readonly PanelMonitor _monitor;
    private readonly Fans.PanelFanControl _fans;
    private readonly PanelEnergy _energy;
    private readonly PanelTools _tools;

    public PanelWindow(App app)
    {
        _app = app;
        InitializeComponent();
        // A tall panel (the monitor's sections) scrolls instead of running off the screen.
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        _mixer = new PanelMixer(MixerSection);
        _monitor = new PanelMonitor(MonitorSections, app.Settings);
        _fans = new Fans.PanelFanControl(FanSection, app.Settings, app.Helper, () => { Hide(); app.ShowSettings(SettingsPage.Monitor); });
        _energy = new PanelEnergy(KeepAwakeSection, BrightnessSection, app.Settings);
        _tools = new PanelTools(ToolsSection, app.Settings);
        // Clicking the tray icon to close the panel deactivates it first: the click that follows must not open it again.
        Deactivated += (_, _) => { if (IsVisible) _hiddenByDeactivation = DateTime.UtcNow; Hide(); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) { _mixer.Hide(); _monitor.Hide(); _fans.Hide(); _energy.Hide(); _tools.Hide(); } };
        SystemThemeWatcher.Watch(this);
    }

    private DateTime _hiddenByDeactivation = DateTime.MinValue;

    public void Toggle()
    {
        if (IsVisible) { Hide(); return; }
        if (DateTime.UtcNow - _hiddenByDeactivation < TimeSpan.FromMilliseconds(300)) return;
        Refresh();
        Show();
        PlaceAboveTray();
        Activate();
    }

    private void Refresh()
    {
        _updating = true;
        var installed = _app.Settings.IsAvailable(AppFeature.Notch);
        IslandSection.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        IslandToggle.IsChecked = _app.Settings.GetBool(DefaultsKey.NotchEnabled);
        IslandStatus.Text = _app.Features.Get<IslandService>(AppFeature.Notch)?.StatusText ?? "Install it from Features.";
        var planned = FeatureCatalog.All.Count(i => i.Status is WindowsStatus.Planned or WindowsStatus.NativeToggle);
        var mixer = _app.Features.Get<Sound.MixerService>(AppFeature.Mixer);
        MixerSection.Visibility = mixer is not null && _app.Settings.GetBool(DefaultsKey.MonitorShowMixer) ? Visibility.Visible : Visibility.Collapsed;
        _mixer.Show(MixerSection.Visibility == Visibility.Visible ? mixer : null);
        _monitor.Show(_app.Monitor);
        _fans.Show(_app.Features.Get<Fans.FanControlService>(AppFeature.FanControl));
        var keepAwake = _app.Features.Get<Energy.KeepAwakeService>(AppFeature.KeepAwake);
        var brightness = _app.Settings.IsEngaged(AppFeature.Brightness) ? _app.Features.Get<Energy.BrightnessService>(AppFeature.Brightness) : null;
        _energy.Show(keepAwake, brightness);
        var toggles = _app.Features.Get<Tools.QuickTogglesService>(AppFeature.QuickToggles);
        if (toggles is not null) { toggles.DismissPanel -= Hide; toggles.DismissPanel += Hide; }
        _tools.Show(toggles);
        ComingSoon.Text = $"Window switcher, clipboard and {planned - 4} more features are on the way. See Features for the plan.";
        _updating = false;
    }

    /// <summary>Bottom-right of the work area, above the notification area.</summary>
    private void PlaceAboveTray()
    {
        UpdateLayout();
        var work = SystemParameters.WorkArea;
        Left = work.Right - ActualWidth - 12;
        Top = work.Bottom - ActualHeight - 12;
    }

    private void OnIslandToggled(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        _app.Settings.Set(DefaultsKey.NotchEnabled, IslandToggle.IsChecked == true);
        Dispatcher.BeginInvoke(Refresh);
    }

    private void OnOpenIsland(object sender, RoutedEventArgs e)
    {
        Hide();
        _app.Features.Get<IslandService>(AppFeature.Notch)?.Open(takeFocus: true);
    }

    private void OnQuickTimer(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out var minutes))
            _app.Features.Get<IslandService>(AppFeature.Notch)?.StartTimer(minutes);
        Hide();
    }

    private void OnSettings(object sender, RoutedEventArgs e) { Hide(); _app.ShowSettings(SettingsPage.General); }
    private void OnFeatures(object sender, RoutedEventArgs e) { Hide(); _app.ShowSettings(SettingsPage.Features); }
    private void OnQuit(object sender, RoutedEventArgs e) => _app.Quit();
}
