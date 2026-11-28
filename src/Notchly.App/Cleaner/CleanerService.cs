// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the cleaner as a feature, the counterpart of upstream's JunkCleaner session plus CleanerScheduler. A person's scan walks every
// category into a review list and cleans what stays checked; the schedule (daily or weekly, with a catch-up after a missed run) does the same
// unattended but only for what the policy pre-checks, never for anything that needs a second look. Core owns the state machine
// (CleanerSession), the schedule maths and the wording; this class owns the work, the timer and the settings keys.
using System.Windows.Threading;
using Notchly.App.Shell;
using Notchly.Core.Cleaner;
using Notchly.Core.Features;
using Notchly.Core.Settings;
using Serilog;

namespace Notchly.App.Cleaner;

internal sealed class CleanerService : IFeatureService
{
    private readonly App _app;
    private readonly CleanerSession _session = new();
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private CleanerScanTicket? _scan;
    private CancellationTokenSource? _cleanCancel;
    private bool _passWatched;

    public CleanerService(App app)
    {
        _app = app;
        _dispatcher = app.Dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _timer.Tick += (_, _) => OnTimer();
        _app.Settings.Changed += OnSettingsChanged;
        WhatsApp = new ManagedDownloads.WhatsAppDownloadsService(app);
        Sync();
    }

    public CleanerSession Session => _session;

    /// <summary>The WhatsApp downloads manager rides on the cleaner feature (it is not a feature of its own).</summary>
    public ManagedDownloads.WhatsAppDownloadsService WhatsApp { get; }

    public void Open() => CleanerWindow.Open(_app, this);

    /// <summary>The category being scanned right now, for the busy view.</summary>
    public CleanerCategory? Scanning => _session.ScanningCategory;

    public double CleanProgress { get; private set; }

    public event Action? Changed;

    private void Raise() => _dispatcher.BeginInvoke(() => Changed?.Invoke());

    private SettingsStore Settings => _app.Settings;

    private CleanerEnvironment Environment_() => CleanerEnvironment.Real(Settings.GetString(DefaultsKey.ScreenshotSaveFolder));

    // MARK: Manual session

    /// <summary>Scans every category the person can review. Safe to call again: a second call while scanning is ignored.</summary>
    public async Task ScanAsync()
    {
        if (_session.Phase == CleanerPhase.Scanning || _session.Phase == CleanerPhase.Cleaning) return;
        var ticket = _session.BeginScan(attended: true, Settings.GetInt(DefaultsKey.CleanerScreenshotAgeDays, CleanerPolicy.DefaultScreenshotAgeDays));
        if (ticket is null) return;
        _scan = ticket;
        Raise();
        await RunScanAsync(ticket);
    }

    private async Task RunScanAsync(CleanerScanTicket ticket)
    {
        var env = Environment_();
        var found = new List<CleanerItem>();
        try
        {
            foreach (var category in ticket.Categories)
            {
                if (ticket.Cancellation.IsCancelled) return;
                if (!_session.NoteScanning(ticket, category)) return;
                Raise();
                var items = await Task.Run(() => CleanerScanner.Scan(category, env, found, ticket.ScreenshotDays, CancellationToken.None));
                if (ticket.Cancellation.IsCancelled) return;
                var sorted = CleanerSelection.Sorted(items);
                found.AddRange(sorted);
                if (!_session.Deliver(ticket, sorted)) return;
                Raise();
            }
            _session.CompleteScan(ticket);
        }
        catch (Exception e)
        {
            Log.Warning(e, "Cleaner: the scan failed");
            _session.Reset();
        }
        Raise();
    }

    public void CancelScan()
    {
        _scan?.Cancellation.Cancel();
        _session.Reset();
        Raise();
    }

    public void SetInclude(Guid id, bool include) { _session.SetInclude(include, id); Raise(); }

    public void SetInclude(CleanerCategory category, bool include) { _session.SetInclude(include, category); Raise(); }

    public void Reset() { _session.Reset(); Raise(); }

    /// <summary>Cleans what is checked, then shows the result.</summary>
    public async Task CleanAsync()
    {
        var chosen = _session.BeginClean();
        if (chosen is null) return;
        CleanProgress = 0;
        Raise();
        _cleanCancel = new CancellationTokenSource();
        CleanerRunResult result;
        try
        {
            result = await CleanerExecutor.CleanAsync(chosen, Environment_(), new Progress<double>(p => { CleanProgress = p; Raise(); }), _cleanCancel.Token);
        }
        catch (OperationCanceledException) { result = CleanerRunResult.Empty; }
        _session.FinishClean(result);
        Raise();
    }

    public void CancelClean() => _cleanCancel?.Cancel();

    // MARK: Schedule

    private void OnSettingsChanged(string key)
    {
        if (key.StartsWith("cleanerSchedule", StringComparison.Ordinal)) _dispatcher.BeginInvoke(Sync);
    }

    private CleanerScheduleSettings Schedule => CleanerScheduleSettings.FromRaw(
        Settings.GetString(DefaultsKey.CleanerScheduleFrequency), Settings.GetInt(DefaultsKey.CleanerScheduleHour), Settings.GetInt(DefaultsKey.CleanerScheduleMinute),
        Settings.GetInt(DefaultsKey.CleanerScheduleWeekday));

    /// <summary>Plans (or cancels) the next automatic run from the settings and the last run; called at start and when the schedule changes.</summary>
    public void Sync()
    {
        _timer.Stop();
        if (!CleanerScheduler.ShouldArm(Schedule.Frequency, Settings.IsAvailable(AppFeature.Cleaner))) return;
        if (CleanerScheduler.PlanNext(DateTimeOffset.Now, Settings.GetDouble(DefaultsKey.CleanerLastAutoRun), Schedule) is not { } plan) return;
        Arm(plan.FireAt - DateTimeOffset.Now);
    }

    private void Arm(TimeSpan delay)
    {
        _timer.Interval = delay < TimeSpan.FromSeconds(CleanerScheduler.TimerToleranceSeconds) ? TimeSpan.FromSeconds(CleanerScheduler.TimerToleranceSeconds) : delay;
        _timer.Start();
    }

    private void OnTimer()
    {
        _timer.Stop();
        if (CleanerScheduler.DecideRunStart(_session.Phase, _passWatched) == CleanerRunStart.RetryLater)
        {
            Arm(CleanerScheduler.BusyRetryDelay);
            return;
        }
        _ = RunScheduledPassAsync();
    }

    /// <summary>One unattended pass: scan what policy allows, clean only what starts checked, record and announce the result.</summary>
    private async Task RunScheduledPassAsync()
    {
        _passWatched = true;
        try
        {
            var ticket = _session.BeginScan(attended: false);
            if (ticket is null) return;
            _scan = ticket;
            await RunScanAsync(ticket);
            CleanerRunResult result;
            switch (CleanerScheduler.NextStep(_session.Phase, _session.SelectedCount))
            {
                case CleanerPassStep.Clean:
                {
                    var chosen = _session.BeginClean()!;
                    result = await CleanerExecutor.CleanAsync(chosen, Environment_(), null, CancellationToken.None);
                    _session.FinishClean(result);
                    break;
                }
                case CleanerPassStep.FinishNothing: result = CleanerRunResult.Empty; break;
                default: return;
            }
            var last = CleanerLastRun.For(DateTimeOffset.Now, result.FreedBytes, result.Failed);
            Settings.Set(DefaultsKey.CleanerLastAutoRun, last.Stamp);
            Settings.Set(DefaultsKey.CleanerLastAutoFreed, last.Freed);
            Settings.Set(DefaultsKey.CleanerLastAutoFailed, last.Failed);
            if (Settings.GetBool(DefaultsKey.CleanerScheduleNotify))
                _app.Tray?.Notify(CleanerResultText.ScheduleTitle, CleanerResultText.NotificationBody(result.FreedBytes, result.Failed));
        }
        catch (Exception e)
        {
            Log.Warning(e, "Cleaner: the scheduled pass failed");
        }
        finally
        {
            _passWatched = false;
            _session.Reset();
            Raise();
            Sync();
        }
    }

    public CleanerLastRun LastAutomaticRun => new(Settings.GetDouble(DefaultsKey.CleanerLastAutoRun), Settings.GetInt(DefaultsKey.CleanerLastAutoFreed), Settings.GetInt(DefaultsKey.CleanerLastAutoFailed));

    public void Dispose()
    {
        _timer.Stop();
        _app.Settings.Changed -= OnSettingsChanged;
        _scan?.Cancellation.Cancel();
        _cleanCancel?.Cancel();
        WhatsApp.Dispose();
        CleanerWindow.CloseOpen();
        ManagedDownloads.WhatsAppDownloadsWindow.CloseOpen();
    }
}
