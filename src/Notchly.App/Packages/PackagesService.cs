// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the package manager, the Windows counterpart of upstream's HomebrewManager. Installed packages and updates come from the
// installed catalog matched against winget and msstore; search asks the sources; install, upgrade and uninstall run through winget's COM
// API with its own progress, one at a time (Core's OperationLog is the gate and the log). Everything that touches COM runs on the thread
// pool, never on the UI thread. Nothing here installs or removes anything by itself: every operation starts from a person's click.
using Microsoft.Management.Deployment;
using Windows.Foundation;
using Notchly.App.Platform.Packages;
using Notchly.App.Shell;
using Notchly.Core.Packages;
using Serilog;

namespace Notchly.App.Packages;

internal sealed class PackagesService : IFeatureService
{
    private readonly OperationLog _log = new();
    private readonly object _gate = new();
    private int _run;
    private (OperationPhase Phase, double? Fraction)? _live;
    private IAsyncInfo? _active;
    private CancellationTokenSource? _upgradeAll;

    /// <summary>Raised (on any thread) whenever the lists, the operation card or the error change.</summary>
    public event Action? Changed;

    public IReadOnlyList<PackageEntry> Installed { get; private set; } = [];
    public IReadOnlyList<PackageEntry> SearchResults { get; private set; } = [];
    public bool Loading { get; private set; }
    public bool Searching { get; private set; }
    public bool WingetMissing { get; private set; }
    public string? Error { get; private set; }
    public string LogText => _log.Text;

    public IReadOnlyList<PackageEntry> Outdated => Installed.Where(p => p.IsUpdateAvailable).ToList();

    /// <summary>The live operation card (or the finished one until it expires), with COM's progress on it.</summary>
    public OperationStatus? Status
    {
        get
        {
            var status = _log.Status;
            return status is { IsActive: true } && _live is { } live ? status with { Phase = live.Phase, ProgressFraction = live.Fraction } : status;
        }
    }

    public bool IsBusy => _log.IsActive;

    public void Sync() { }

    public void Open() => PackagesWindow.Open(this);

    public void Dispose()
    {
        try { _active?.Cancel(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        _upgradeAll?.Cancel();
        PackagesWindow.CloseOpen();
    }

    private void Raise() => Changed?.Invoke();

    // MARK: Lists

    /// <summary>Reads the installed packages that winget or the Store knows, with their update flags.</summary>
    public async Task RefreshInstalledAsync()
    {
        if (Loading) return;
        Loading = true;
        Error = null;
        Raise();
        try
        {
            var found = await Task.Run(async () =>
            {
                if (!await WingetCom.IsAvailableAsync()) return (List<PackageEntry>?)null;
                var catalog = await WingetCom.ConnectInstalledAsync();
                if (catalog is null) throw new InvalidOperationException("winget could not read the installed packages.");
                var result = await catalog.FindPackagesAsync(new FindPackagesOptions());
                var list = new List<PackageEntry>();
                for (var i = 0; i < result.Matches.Count; i++)
                    if (Map(result.Matches[i].CatalogPackage) is { } entry && PackageIds.IsValid(entry.Id)) list.Add(entry);
                return list;
            });
            WingetMissing = found is null;
            Installed = found is null ? [] : PackageOrdering.UpdatesFirst(found);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or InvalidCastException)
        {
            Log.Warning(e, "Packages: the installed list failed");
            Error = "The installed packages could not be read.";
        }
        finally
        {
            Loading = false;
            Raise();
        }
    }

    /// <summary>Searches winget and the Store by name or id.</summary>
    public async Task SearchAsync(string query)
    {
        query = query.Trim();
        if (query.Length < 2) { SearchResults = []; Raise(); return; }
        Searching = true;
        Error = null;
        Raise();
        try
        {
            var found = await Task.Run(async () =>
            {
                var results = new List<PackageEntry>();
                foreach (var source in new[] { "winget", "msstore" })
                {
                    var catalog = await WingetCom.ConnectAsync(source);
                    if (catalog is null) continue;
                    var options = new FindPackagesOptions { ResultLimit = 40 };
                    foreach (var field in new[] { PackageMatchField.Name, PackageMatchField.Id, PackageMatchField.Moniker })
                        options.Selectors.Add(new PackageMatchFilter { Field = field, Option = PackageFieldMatchOption.ContainsCaseInsensitive, Value = query });
                    var result = await catalog.FindPackagesAsync(options);
                    for (var i = 0; i < result.Matches.Count; i++)
                        if (Map(result.Matches[i].CatalogPackage, source) is { } entry && PackageIds.IsValid(entry.Id)) results.Add(entry);
                }
                return results;
            });
            SearchResults = SearchResultsFor(found);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or InvalidCastException)
        {
            Log.Warning(e, "Packages: the search failed");
            Error = "The search failed. Check the connection and try again.";
        }
        finally
        {
            Searching = false;
            Raise();
        }
    }

    private IReadOnlyList<PackageEntry> SearchResultsFor(IEnumerable<PackageEntry> found) =>
        Core_Reconciled(found.GroupBy(p => p.Key).Select(g => g.First()));

    private IReadOnlyList<PackageEntry> Core_Reconciled(IEnumerable<PackageEntry> results) => SearchResults_Reconcile(results, Installed);

    private static IReadOnlyList<PackageEntry> SearchResults_Reconcile(IEnumerable<PackageEntry> results, IEnumerable<PackageEntry> installed) =>
        Notchly.Core.Packages.SearchResults.Reconciled(results, installed);

    private static PackageEntry? Map(CatalogPackage package, string? fallbackSource = null)
    {
        var version = package.DefaultInstallVersion;
        var sourceName = version?.PackageCatalog?.Info.Name ?? fallbackSource ?? "winget";
        var source = PackageSources.Parse(sourceName) ?? PackageSource.Winget;
        var installed = package.InstalledVersion?.Version;
        return new PackageEntry(
            package.Id, package.Name, version?.Publisher, string.IsNullOrEmpty(installed) ? null : installed, version?.Version,
            source, null, null, installed is not null && package.IsUpdateAvailable);
    }


    /// <summary>
    /// What winget knows about each installed package it manages, with the product codes and package families it correlates, for the
    /// uninstaller's ownership check ("does winget manage this program, and under which id?").
    /// </summary>
    public async Task<IReadOnlyList<WingetInstalledRecord>?> OwnershipRecordsAsync()
    {
        try
        {
            return await Task.Run(async () =>
            {
                if (!await WingetCom.IsAvailableAsync()) return null;
                var catalog = await WingetCom.ConnectInstalledAsync();
                if (catalog is null) return null;
                var result = await catalog.FindPackagesAsync(new FindPackagesOptions());
                var records = new List<WingetInstalledRecord>();
                for (var i = 0; i < result.Matches.Count; i++)
                {
                    var package = result.Matches[i].CatalogPackage;
                    if (Map(package) is not { } entry || !PackageIds.IsValid(entry.Id)) continue;
                    var installed = package.InstalledVersion;
                    var codes = new List<string?>();
                    var families = new List<string?>();
                    if (installed is not null)
                    {
                        for (var c = 0; c < installed.ProductCodes.Count; c++) codes.Add(installed.ProductCodes[c]);
                        for (var f = 0; f < installed.PackageFamilyNames.Count; f++) families.Add(installed.PackageFamilyNames[f]);
                    }
                    var count = Math.Max(1, Math.Max(codes.Count, families.Count));
                    for (var n = 0; n < count; n++)
                        records.Add(WingetInstalledRecord.From(entry, n < codes.Count ? codes[n] : null, n < families.Count ? families[n] : null));
                }
                return (IReadOnlyList<WingetInstalledRecord>?)records;
            });
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException or InvalidOperationException)
        {
            Log.Debug(e, "Packages: ownership records could not be read");
            return null;
        }
    }

    // MARK: Operations

    public Task<bool> InstallAsync(PackageEntry package) => RunAsync(PackageOperation.Install, package, false);

    public Task<bool> UpgradeAsync(PackageEntry package, bool fromUpdates = false) => RunAsync(PackageOperation.Upgrade, package, false);

    public Task<bool> UninstallAsync(PackageEntry package, bool fromUninstaller = false) => RunAsync(PackageOperation.Uninstall, package, fromUninstaller);

    /// <summary>Upgrades every package with an update, one after another (stops at the first cancel).</summary>
    public async Task UpgradeAllAsync()
    {
        var targets = Outdated;
        if (targets.Count == 0 || IsBusy) return;
        _upgradeAll = new CancellationTokenSource();
        try
        {
            foreach (var package in targets)
            {
                if (_upgradeAll.IsCancellationRequested) break;
                if (!await UpgradeAsync(package) && _log.Status?.Result == OperationResult.Cancelled) break;
            }
        }
        finally { _upgradeAll = null; }
    }

    /// <summary>Asks the running operation to stop; winget may still finish a step it is in.</summary>
    public void CancelOperation()
    {
        _upgradeAll?.Cancel();
        lock (_gate)
        {
            if (_log.RequestCancel(_run)) { try { _active?.Cancel(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { } }
        }
        Raise();
    }

    public void ClearLog()
    {
        _log.Clear();
        Raise();
    }

    private async Task<bool> RunAsync(PackageOperation operation, PackageEntry package, bool fromUninstaller)
    {
        int run;
        lock (_gate)
        {
            if (_log.TryStart(operation, package, DateTimeOffset.Now, fromUninstaller) is not { } started) return false;
            run = _run = started;
            _live = (OperationPhase.Queued, null);
        }
        Error = null;
        Raise();
        var finish = await Task.Run(async () => await ExecuteAsync(operation, package, run));
        lock (_gate)
        {
            _active = null;
            _live = null;
        }
        if (finish is not null)
        {
            Error = finish.ErrorMessage;
            Raise();
            if (finish.CardDismissalDelay is { } delay) ScheduleExpiry(package.Key, _log.Status?.FinishedAt, delay);
            if (finish.Result == OperationResult.Succeeded) await RefreshInstalledAsync();
        }
        return finish?.Result == OperationResult.Succeeded;
    }

    private void ScheduleExpiry(string key, DateTimeOffset? finishedAt, TimeSpan delay)
    {
        if (finishedAt is not { } stamp) return;
        _ = Task.Delay(delay).ContinueWith(_ => { if (_log.ExpireCard(key, stamp)) Raise(); });
    }

    private async Task<OperationFinish?> ExecuteAsync(PackageOperation operation, PackageEntry entry, int run)
    {
        string text;
        int exit;
        try
        {
            if (WingetCom.Manager() is not { } manager) return Close(run, 1, "winget is not available on this PC.");
            var package = await ResolveAsync(manager, entry, operation != PackageOperation.Install);
            if (package is null) return Close(run, 1, $"{entry.Name} could not be found in the package sources.");
            Append(run, $"{Describe(operation)} {entry.Name} ({entry.Id})\n");
            if (operation == PackageOperation.Uninstall)
            {
                var options = new UninstallOptions { PackageUninstallMode = PackageUninstallMode.Silent };
                var action = manager.UninstallPackageAsync(package, options);
                lock (_gate) _active = action;
                action.Progress = (_, p) => Progress(run, p.State switch
                {
                    PackageUninstallProgressState.Queued => (OperationPhase.Queued, null, "Waiting…"),
                    PackageUninstallProgressState.Uninstalling => (OperationPhase.Installing, p.UninstallationProgress, "Removing…"),
                    PackageUninstallProgressState.PostUninstall => (OperationPhase.Finishing, 0.98, "Finishing…"),
                    _ => (OperationPhase.Finishing, 1, "Done"),
                });
                var result = await action;
                (exit, text) = result.Status == UninstallResultStatus.Ok ? (0, "Removed.\n") : (1, UninstallFailure(result));
            }
            else
            {
                var options = new InstallOptions { PackageInstallMode = PackageInstallMode.Silent, AcceptPackageAgreements = true };
                var action = operation == PackageOperation.Install ? manager.InstallPackageAsync(package, options) : manager.UpgradePackageAsync(package, options);
                lock (_gate) _active = action;
                action.Progress = (_, p) => Progress(run, p.State switch
                {
                    PackageInstallProgressState.Queued => (OperationPhase.Queued, null, "Waiting…"),
                    PackageInstallProgressState.Downloading => (OperationPhase.Downloading, p.DownloadProgress * 0.5, $"Downloading… {p.DownloadProgress * 100:0}%"),
                    PackageInstallProgressState.Installing => (OperationPhase.Installing, 0.5 + p.InstallationProgress * 0.5, "Installing…"),
                    PackageInstallProgressState.PostInstall => (OperationPhase.Finishing, 0.98, "Finishing…"),
                    _ => (OperationPhase.Finishing, 1, "Done"),
                });
                var result = await action;
                (exit, text) = result.Status == InstallResultStatus.Ok ? (0, result.RebootRequired ? "Done. A restart is needed to finish.\n" : "Done.\n") : (1, InstallFailure(result));
            }
        }
        catch (OperationCanceledException)
        {
            (exit, text) = (1, "Cancelled.\n");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException or InvalidOperationException)
        {
            Log.Warning(e, "Packages: {Operation} of {Id} failed", operation, entry.Id);
            (exit, text) = (1, "winget could not finish this operation: " + e.Message + "\n");
        }
        return Close(run, exit, text);
    }

    private OperationFinish? Close(int run, int exit, string text)
    {
        lock (_gate)
        {
            Append(run, text);
            return _log.Finish(run, exit, _log.Text, DateTimeOffset.Now);
        }
    }

    private void Append(int run, string chunk)
    {
        lock (_gate) _log.Append(run, chunk);
        Raise();
    }

    private void Progress(int run, (OperationPhase Phase, double? Fraction, string Line) step)
    {
        lock (_gate)
        {
            if (run != _run) return;
            _live = (step.Phase, step.Fraction is { } f ? Math.Clamp(f, 0, 1) : null);
        }
        Raise();
    }

    private static string Describe(PackageOperation operation) => operation switch
    {
        PackageOperation.Install => "Installing",
        PackageOperation.Upgrade => "Updating",
        PackageOperation.Uninstall => "Removing",
        _ => "Working on",
    };

    private static string InstallFailure(InstallResult result) => result.Status switch
    {
        InstallResultStatus.BlockedByPolicy => "A policy on this PC blocks this package.\n",
        InstallResultStatus.NoApplicableInstallers => "No installer of this package fits this PC.\n",
        InstallResultStatus.NoApplicableUpgrade => "There is no newer version that applies.\n",
        InstallResultStatus.PackageAgreementsNotAccepted => "The package's agreements were not accepted.\n",
        InstallResultStatus.DownloadError => "The download failed. Check the connection and try again.\n",
        InstallResultStatus.CatalogError => "The package source returned an error.\n",
        InstallResultStatus.ManifestError => "The package's description is invalid.\n",
        _ => result.InstallerErrorCode switch
        {
            740 => "The installer requires administrator rights. Run the update again and accept the Windows prompt.\n",
            1223 => "The administrator prompt was declined.\n",
            0 => "The installation failed.\n",
            var code => $"The installer stopped with code {code}.\n",
        },
    };

    private static string UninstallFailure(UninstallResult result) => result.Status switch
    {
        UninstallResultStatus.BlockedByPolicy => "A policy on this PC blocks removing this package.\n",
        UninstallResultStatus.CatalogError => "The package source returned an error.\n",
        _ => result.UninstallerErrorCode switch
        {
            740 => "The uninstaller requires administrator rights. Run it again and accept the Windows prompt.\n",
            1223 => "The administrator prompt was declined.\n",
            0 => "The removal failed.\n",
            var code => $"The uninstaller stopped with code {code}.\n",
        },
    };

    /// <summary>The catalog package an operation acts on: from the installed catalog (upgrade, uninstall) or from its source (install).</summary>
    private static async Task<CatalogPackage?> ResolveAsync(PackageManager manager, PackageEntry entry, bool fromInstalled)
    {
        var catalog = fromInstalled ? await WingetCom.ConnectInstalledAsync() : await WingetCom.ConnectAsync(entry.Source.Raw());
        if (catalog is null) return null;
        var options = new FindPackagesOptions { ResultLimit = 5 };
        options.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.Id, Option = PackageFieldMatchOption.EqualsCaseInsensitive, Value = entry.Id });
        var result = await catalog.FindPackagesAsync(options);
        return result.Matches.Count > 0 ? result.Matches[0].CatalogPackage : null;
    }
}
