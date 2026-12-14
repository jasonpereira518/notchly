// SPDX-License-Identifier: GPL-3.0-or-later
// Settings → System monitor: the Windows counterpart of upstream's UI/Settings/MonitorSettings.swift and
// MonitorAlertsControls.swift: how often it reads and in which units, which blocks the panel shows, the alerts with
// their thresholds, and the tray readouts. Temperatures, fan speeds, power and per-app network use come from the elevated helper
// (M12), installed from the Helper section, which fan control uses too; upstream's reordering of the panel's blocks is not ported.
using System.Windows;
using System.Windows.Controls;
using Notchly.App.Platform.Helper;
using Notchly.Core.Features;
using Notchly.Core.Helper;
using Notchly.Core.Monitor;
using Notchly.Core.Settings;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.Shell;

internal sealed partial class SettingsPages
{
    private const string MonitorNote = "Readings are taken only while something shows them: the System page on the island, the panel, a tray readout or an alert. " +
        "Windows reports no temperatures, fan speeds or per-app network use to apps, so those come from the elevated helper below.";
    private const string TrayNote = "Each choice below adds its own icon to the notification area. Windows keeps new icons in the overflow (the ^ arrow) until you pin " +
        "them: Settings → Personalization → Taskbar → Other system tray icons.";

    private FrameworkElement MonitorPage()
    {
        var page = Page(PageTitle("System monitor"));
        page.Children.Add(Caption(MonitorNote));
        if (!app.Settings.IsAvailable(AppFeature.MonitorCPU) && !app.Settings.IsAvailable(AppFeature.MonitorMemory) && !app.Settings.IsAvailable(AppFeature.MonitorNetwork))
            page.Children.Add(Caption("Install the monitor features in Features to use them."));

        AddHelperSection(page);

        page.Children.Add(Section("Readings"));
        page.Children.Add(Card("Update every", "How often the readings refresh while they are shown.", "",
            AgentSettings.NumberChoice(app.Settings, DefaultsKey.MonitorInterval, [1, 2, 5], 2, v => v == 1 ? "1 second" : $"{v:0} seconds")));
        page.Children.Add(Choice("Temperatures", "Used wherever a temperature is shown.", DefaultsKey.TemperatureUnit, [("celsius", "Celsius (°C)"), ("fahrenheit", "Fahrenheit (°F)")], ""));
        page.Children.Add(Choice("Network speeds", "Bytes per second, or bits per second as links are quoted.", DefaultsKey.NetworkSpeedUnit, [("bytes", "MB/s"), ("bits", "Mbps")], ""));
        page.Children.Add(Choice("Memory shown", "Everything in use, or only what apps hold.", DefaultsKey.MonitorMemoryMetric, [("used", "In use"), ("app", "Apps")], ""));
        foreach (var (title, key) in new[] { ("Processor graph", DefaultsKey.MonitorGraphCPU), ("Graphics graph", DefaultsKey.MonitorGraphGPU), ("Memory graph", DefaultsKey.MonitorGraphMemory),
                                              ("Network graph", DefaultsKey.MonitorGraphNetwork), ("Disk graph", DefaultsKey.MonitorGraphDisk), ("Battery graph", DefaultsKey.MonitorGraphBattery) })
            page.Children.Add(Toggle(title, null, key, ""));

        page.Children.Add(Section("In the panel"));
        foreach (var (title, key) in new[]
                 {
                     ("System", DefaultsKey.MonitorShowSystem), ("Processor", DefaultsKey.MonitorSysCPU), ("Each core", DefaultsKey.MonitorSysCPUCores), ("Graphics", DefaultsKey.MonitorSysGPU),
                     ("Memory", DefaultsKey.MonitorSysMemory), ("Uptime", DefaultsKey.MonitorSysUptime), ("Connected devices", DefaultsKey.MonitorSysConnectedDevices),
                     ("Network", DefaultsKey.MonitorShowNetwork), ("Speed", DefaultsKey.MonitorNetSpeed), ("Totals", DefaultsKey.MonitorNetTotals), ("Addresses", DefaultsKey.MonitorNetAddresses),
                     ("Speed test", DefaultsKey.MonitorNetTest), ("Apps using the network", DefaultsKey.MonitorNetApps), ("Disk", DefaultsKey.MonitorShowDisk), ("Space", DefaultsKey.MonitorDiskUsage), ("Activity", DefaultsKey.MonitorDiskActivity),
                     ("Temperatures and fans", DefaultsKey.MonitorSysTemps),
                     ("Power", DefaultsKey.MonitorShowPower), ("Processor and graphics power", DefaultsKey.MonitorPwrSystem), ("Battery", DefaultsKey.MonitorPwrBattery), ("Time remaining", DefaultsKey.MonitorPwrTimeRemaining),
                     ("Battery health", DefaultsKey.MonitorPwrHealth), ("Accessory batteries", DefaultsKey.MonitorPwrPeripherals),
                 })
            page.Children.Add(Toggle(title, null, key, ""));

        page.Children.Add(Toggle("Fan control (beta)", "System, manual and curve control of an HP OMEN's fans, in the panel. Install Fan control in Features and the helper above.", DefaultsKey.PanelShowFanControl, ""));

        page.Children.Add(Section("Alerts"));
        page.Children.Add(Caption("Notifications for sustained load and low resources. A kind says nothing again until its cooldown is over."));
        page.Children.Add(Toggle("High processor use", "When the processor stays above the limit for a while.", DefaultsKey.MonitorAlertCPU, ""));
        page.Children.Add(Card("Processor limit", null, "", AgentSettings.NumberChoice(app.Settings, DefaultsKey.MonitorAlertCPUThreshold, Steps(50, 100, 5), 90, v => $"{v:0}%")));
        page.Children.Add(Toggle("Processor too hot", "When the processor stays above the limit for a while. Needs the helper.", DefaultsKey.MonitorAlertCPUTemperature, ""));
        page.Children.Add(Card("Temperature limit", null, "", AgentSettings.NumberChoice(app.Settings, DefaultsKey.MonitorAlertCPUTemperatureThreshold, Steps(60, 105, 5), 90, v => TemperatureSupport.Format(v, TemperatureSupport.ParseUnit(app.Settings.GetString(DefaultsKey.TemperatureUnit))))));
        page.Children.Add(Toggle("Memory running out", "When Windows reports critical memory pressure.", DefaultsKey.MonitorAlertMemory, ""));
        page.Children.Add(Toggle("Disk almost full", "For drives of 10 GB or more.", DefaultsKey.MonitorAlertDisk, ""));
        page.Children.Add(Card("Free space limit", null, "", AgentSettings.NumberChoice(app.Settings, DefaultsKey.MonitorAlertDiskFreePercent, Steps(5, 30, 5), 10, v => $"{v:0}% free")));
        page.Children.Add(Toggle("Low battery", "While the battery is not charging.", DefaultsKey.MonitorAlertBattery, ""));
        page.Children.Add(Card("Battery limit", null, "", AgentSettings.NumberChoice(app.Settings, DefaultsKey.MonitorAlertBatteryPercent, Steps(5, 50, 5), 15, v => $"{v:0}%")));
        page.Children.Add(Card("Cooldown", "The least time between two alerts of one kind.", "",
            AgentSettings.NumberChoice(app.Settings, DefaultsKey.MonitorAlertCooldownMinutes, AlertRules.Cooldowns.Select(c => (double)c).ToList(), 15, v => $"{v:0} minutes")));

        page.Children.Add(Section("Tray readouts"));
        page.Children.Add(Caption(TrayNote));
        foreach (var (title, key) in new[]
                 {
                     ("Processor", DefaultsKey.MenuBarCPU), ("Graphics", DefaultsKey.MenuBarGPU), ("Memory", DefaultsKey.MenuBarMemory), ("Network", DefaultsKey.MenuBarNetwork),
                     ("Disk space", DefaultsKey.MenuBarDiskUsage), ("Disk activity", DefaultsKey.MenuBarDiskActivity), ("Battery", DefaultsKey.MenuBarBattery),
                     ("Battery time left", DefaultsKey.MenuBarBatteryTime), ("Accessory battery", DefaultsKey.MenuBarPeripheralBattery), ("Connected devices", DefaultsKey.MenuBarConnectedDevices),
                     ("Processor temperature", DefaultsKey.MenuBarCPUTemperature), ("Graphics temperature", DefaultsKey.MenuBarGPUTemperature),
                     ("Processor and graphics power", DefaultsKey.MenuBarPower), ("Fan speed (where a sensor reports it)", DefaultsKey.MenuBarFanSpeed),
                 })
            page.Children.Add(Toggle(title, null, key, ""));
        page.Children.Add(Choice("Appearance", null, DefaultsKey.MenuBarMetricAppearance, [("values", "Values"), ("bars", "Bars")], ""));
        page.Children.Add(Choice("Disk shows", null, DefaultsKey.MenuBarDiskStyle, [("percent", "Percent used"), ("free", "Free space"), ("used", "Used space")], ""));
        page.Children.Add(Toggle("Upload above download", null, DefaultsKey.MenuBarNetworkUploadFirst, ""));
        page.Children.Add(Card("Elevated from", "Bars and values turn amber at this share.", "",
            AgentSettings.NumberChoice(app.Settings, DefaultsKey.MenuBarUsageBarMediumThreshold, Steps(40, 90, 5), 70, v => $"{v:0}%")));
        page.Children.Add(Card("Critical from", "And red at this one.", "",
            AgentSettings.NumberChoice(app.Settings, DefaultsKey.MenuBarUsageBarHighThreshold, Steps(50, 100, 5), 90, v => $"{v:0}%")));
        return page;
    }

    /// <summary>The helper: what it is for, whether it runs, and installing, updating or removing it (one Windows permission prompt each time).</summary>
    private void AddHelperSection(StackPanel page)
    {
        page.Children.Add(Section("Elevated helper"));
        var status = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        var hint = Caption("");
        var buttons = new WrapPanel();
        var install = ActionButton("Install helper", () => { });
        var remove = ActionButton("Remove helper", () => { });
        void Refresh(string? note = null)
        {
            var state = app.Helper.Probe();
            status.Text = "Status: " + HelperClientPolicy.Title(state) + (state == HelperState.Connected && app.Helper.HelperVersion is { } v ? $"  ·  version {v}" : "");
            hint.Text = note is null ? HelperClientPolicy.Hint(state) : note + " " + HelperClientPolicy.Hint(state);
            install.Content = HelperClientPolicy.OffersReinstall(state) || state == HelperState.Connected ? "Reinstall helper" : "Install helper";
            install.IsEnabled = HelperSetup.PayloadAvailable;
            remove.Visibility = state == HelperState.NotInstalled ? Visibility.Collapsed : Visibility.Visible;
        }
        async void Run(Func<Task<HelperSetupResult>> action)
        {
            install.IsEnabled = remove.IsEnabled = false;
            var result = await action();
            await Task.Delay(1500);
            app.Monitor.PlanChanged();
            await Task.Delay(1500);
            remove.IsEnabled = true;
            Refresh(HelperSetup.Describe(result));
        }
        install.Click += (_, _) => Run(() => HelperSetup.InstallAsync());
        remove.Click += (_, _) => Run(() => HelperSetup.UninstallAsync());
        app.Helper.Changed += () => page.Dispatcher.BeginInvoke(() => { if (page.IsLoaded) Refresh(); });
        buttons.Children.Add(install);
        buttons.Children.Add(remove);
        page.Children.Add(status);
        page.Children.Add(hint);
        page.Children.Add(buttons);
        page.Children.Add(Caption("The helper is a small Windows service that runs as an administrator and talks only to this copy of Notchly, for your account. It reads sensors, and changes fan speeds only when you ask it to in the panel's Fan control (beta, HP OMEN)."));
        Refresh();
    }

    private static IReadOnlyList<double> Steps(int from, int to, int step) => Enumerable.Range(0, (to - from) / step + 1).Select(i => (double)(from + i * step)).ToList();
}
