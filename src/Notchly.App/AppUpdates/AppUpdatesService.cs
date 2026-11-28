// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: app updates, the counterpart of upstream's AppUpdatesService. The sources are winget (installed programs with a newer
// version in its catalog) and the Store (msstore, through the same catalog, which winget cannot always update: those rows open the Store).
// Core decides what is a real update (UpdateList), what the person asked not to see (UpdateRules), when a check is due and what is new
// enough to announce (UpdateSchedule, UpdateNotifications). A check only reads; an update runs only when the person presses Update.
using System.Diagnostics;
using System.Windows.Threading;
using Notchly.App.Packages;
using Notchly.App.Shell;
using Notchly.Core.AppUpdates;
using Notchly.Core.Features;
using Notchly.Core.Packages;
using Notchly.Core.Settings;
using Serilog;

namespace Notchly.App.AppUpdates;

internal sealed class AppUpdatesService : IFeatureService
{
    private readonly App _app;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly UpdateHandoffs _handoffs = new();
    private IReadOnlyList<UpdateItem> _found = [];
    private bool _checkedThisSession;

    public AppUpdatesService(App app)
    {
        _app = app;
        _dispatcher = app.Dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _timer.Tick += (_, _) => OnTimer();
        app.Settings.Changed += OnSettingsChanged;
        Sync();
    }

    private SettingsStore Settings => _app.Settings;
    private PackagesService? Packages => _app.Features.Get<PackagesService>(AppFeature.Homebrew);

    /// <summary>The rows the person can see: found, minus what rules hide.</summary>
    public IReadOnlyList<UpdateItem> Items => UpdateRules.VisibleItems(_found, Rules);

    public IReadOnlyList<UpdateRule> Rules => UpdateRules.Decode(Settings.GetString(DefaultsKey.AppUpdatesRules));

    public ISet<string> Selection { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public bool Checking { get; private set; }
    public bool Updating { get; private set; }
    public string? Error { get; private set; }
    public IReadOnlyList<string> UncomparableNames { get; private set; } = [];
    public DateTimeOffset? LastChecked => UpdateSchedule.FromStamp(Settings.GetDouble(DefaultsKey.AppUpdatesLastCheck));

    public event Action? Changed;

    public void Open() => AppUpdatesWindow.Open(this, Packages);

    private void Raise() => _dispatcher.BeginInvoke(() => Changed?.Invoke());

    // MARK: Checking

    public async Task CheckAsync(bool automatic = false)
    {
        if (Checking || Packages is not { } packages) return;
        Checking = true;
        Error = null;
        Raise();
        try
        {
            await packages.RefreshInstalledAsync();
            if (packages.WingetMissing) { Error = "winget is not installed on this PC. Install the App Installer from the Microsoft Store."; return; }
            if (packages.Error is { } failure) { Error = failure; return; }
            var includeWinget = Settings.GetBool(DefaultsKey.AppUpdatesIncludeHomebrewApps);
            var includeStore = Settings.GetBool(DefaultsKey.AppUpdatesIncludeAppStore);
            var outdated = packages.Outdated.Where(p => p.Source == PackageSource.Winget ? includeWinget : includeStore).ToList();
            var ignored = Rules.Where(r => r.Version is null).Select(r => r.Id).ToList();
            var scan = UpdateList.FromPackages(outdated, [], ignored);
            _found = UpdateList.Merged(scan.Items);
            UncomparableNames = scan.UncomparableNames;
            Selection.IntersectWith(_found.Select(i => i.Id));
            _checkedThisSession = true;
            Settings.Set(DefaultsKey.AppUpdatesLastCheck, UpdateSchedule.ToStamp(DateTimeOffset.Now));
            var visible = Items;
            Settings.Set(DefaultsKey.AppUpdatesLastCount, visible.Count);
            var plan = UpdateNotifications.Plan(visible, Settings.GetList(DefaultsKey.AppUpdatesNotifiedIds), automatic, Settings.GetBool(DefaultsKey.AppUpdatesNotify));
            Settings.Set(DefaultsKey.AppUpdatesNotifiedIds, plan.NotifiedIds.ToList());
            if (plan.Notify)
                _app.Tray?.Notify("App updates", plan.IsSingular ? $"{visible[0].Name} has an update." : $"{plan.FreshCount} apps have new updates ({plan.Total} in all).");
        }
        catch (Exception e)
        {
            Log.Warning(e, "App updates: the check failed");
            Error = "The check failed. Try again in a moment.";
        }
        finally
        {
            Checking = false;
            Raise();
            Sync();
        }
    }

    /// <summary>Checks when the window opens, unless a fresh result is already there.</summary>
    public void CheckIfNeeded()
    {
        if (UpdateSchedule.ShouldRecheck(_checkedThisSession, _handoffs.Pending, LastChecked, DateTimeOffset.Now)) _ = CheckAsync();
    }

    // MARK: Updating

    public void Toggle(UpdateItem item)
    {
        if (!item.IsSelectable) return;
        if (!Selection.Remove(item.Id)) Selection.Add(item.Id);
        Raise();
    }

    public void SelectAll() { foreach (var item in Items.Where(i => i.IsSelectable)) Selection.Add(item.Id); Raise(); }

    public void SelectNone() { Selection.Clear(); Raise(); }

    /// <summary>Updates the ticked rows one after another with winget; a Store row opens the Store's updates page instead.</summary>
    public async Task UpdateSelectedAsync()
    {
        if (Updating || Packages is not { } packages) return;
        var chosen = Items.Where(i => Selection.Contains(i.Id)).ToList();
        if (chosen.Count == 0) return;
        Updating = true;
        Raise();
        try
        {
            foreach (var item in chosen)
            {
                if (item.CanInstallInPlace && item.PackageId is { } id)
                {
                    var entry = packages.Outdated.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (entry is null) continue;
                    if (!await packages.UpgradeAsync(entry, fromUpdates: true) && packages.Status?.Result == OperationResult.Cancelled) break;
                }
                else if (item.StorePage is { } page) OpenStore(page);
            }
        }
        finally
        {
            Updating = false;
            Selection.Clear();
            await CheckAsync();
        }
    }

    public Task UpdateAsync(UpdateItem item)
    {
        Selection.Clear();
        Selection.Add(item.Id);
        return UpdateSelectedAsync();
    }

    public void OpenStoreUpdates() => OpenStore("ms-windows-store://downloadsandupdates");

    private void OpenStore(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); _handoffs.Begin(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Error = "The Microsoft Store could not be opened."; Raise(); }
    }

    // MARK: Rules

    public void SkipVersion(UpdateItem item) => SetRule(item, item.LatestVersion);

    public void ExcludeApp(UpdateItem item) => SetRule(item, null);

    private void SetRule(UpdateItem item, string? version)
    {
        if (item.PackageId is not { } id) return;
        var rules = Rules.Where(r => !string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)).Append(new UpdateRule(id, item.Name, version)).ToList();
        Settings.Set(DefaultsKey.AppUpdatesRules, UpdateRules.Encode(rules));
        Selection.Remove(item.Id);
        Raise();
    }

    public void RemoveRule(UpdateRule rule)
    {
        Settings.Set(DefaultsKey.AppUpdatesRules, UpdateRules.Encode(Rules.Where(r => !string.Equals(r.Id, rule.Id, StringComparison.OrdinalIgnoreCase))));
        Raise();
    }

    // MARK: Schedule

    private void OnSettingsChanged(string key)
    {
        if (key == DefaultsKey.AppUpdatesCheckFrequency) _dispatcher.BeginInvoke(Sync);
    }

    public void Sync()
    {
        _timer.Stop();
        if (!Settings.IsAvailable(AppFeature.AppUpdates)) return;
        var frequency = CheckFrequencies.Sanitized(Settings.GetString(DefaultsKey.AppUpdatesCheckFrequency));
        if (frequency == CheckFrequency.Off) return;
        var now = DateTimeOffset.Now;
        var next = UpdateSchedule.IsDue(LastChecked, frequency, now) ? now + UpdateSchedule.CatchUpDelay : UpdateSchedule.NextCheckDate(LastChecked, frequency, now) ?? now + frequency.Interval();
        _timer.Interval = next - now < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : next - now;
        _timer.Start();
    }

    private void OnTimer()
    {
        _timer.Stop();
        if (Checking) { _timer.Interval = TimeSpan.FromMinutes(10); _timer.Start(); return; }
        _ = CheckAsync(automatic: true);
    }

    public void Dispose()
    {
        _timer.Stop();
        _app.Settings.Changed -= OnSettingsChanged;
        AppUpdatesWindow.CloseOpen();
    }
}
