// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the uninstaller, the counterpart of upstream's AppUninstaller. Core holds the rules and the state machine (UninstallSession);
// this class reads the registry and the package list, scans the places an app leaves data, runs the program's own uninstaller, takes the
// leftovers the person ticked (files to the Recycle Bin, registry keys after a .reg backup) and watches for programs removed elsewhere.
// A program that winget manages is removed through winget, as upstream hands a cask to Homebrew. Nothing here removes anything without a
// click, and every row is checked again right before it is touched.
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using Notchly.App.Packages;
using Notchly.App.Platform.Maintenance;
using Notchly.App.Shell;
using Notchly.App.Tools;
using Notchly.Core.Features;
using Notchly.Core.Packages;
using Notchly.Core.Settings;
using Notchly.Core.Uninstall;
using Serilog;
using Windows.Management.Deployment;

namespace Notchly.App.Uninstall;

internal sealed class UninstallerService : IFeatureService
{
    private readonly App _app;
    private readonly Dispatcher _dispatcher;
    private readonly UninstallContext _context;
    private readonly DispatcherTimer _watch;
    private readonly UninstallSession _session;
    private IReadOnlyList<InstalledProgram> _all = [];
    private IReadOnlyList<InstalledProgram> _snapshot = [];
    private PackageEntry? _packageEntry;
    private bool _offerActive;
    private SearchEnvironment? _search;

    public UninstallerService(App app)
    {
        _app = app;
        _dispatcher = app.Dispatcher;
        _context = new UninstallContext(Environment.GetFolderPath(Environment.SpecialFolder.Windows), IsReparsePoint: FolderMeasure.IsLink);
        _session = new UninstallSession(Lookup, _context);
        _watch = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromSeconds(75) };
        _watch.Tick += (_, _) => _ = CheckRemovedAsync();
        app.Settings.Changed += OnSettingsChanged;
        SyncWatch();
    }

    public UninstallSession Session => _session;

    /// <summary>The programs the picker lists (what the rules accept), by name.</summary>
    public IReadOnlyList<InstalledProgram> Programs { get; private set; } = [];

    public bool Loading { get; private set; }

    public void Open(InstalledProgram? program = null) => UninstallerWindow.Open(this, program);

    /// <summary>A program that was removed elsewhere and whose leftovers can be reviewed; shown as a banner until used or dismissed.</summary>
    public InstalledProgram? PendingOffer { get; private set; }

    public string? Note { get; private set; }

    public event Action? Changed;

    private void Raise() => _dispatcher.BeginInvoke(() => Changed?.Invoke());

    private PackagesService? Packages => _app.Features.Get<PackagesService>(AppFeature.Homebrew);

    private string WindowsDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public void Sync() => SyncWatch();

    private void OnSettingsChanged(string key)
    {
        if (key == DefaultsKey.UninstallerWatchesTrash) _dispatcher.BeginInvoke(SyncWatch);
    }

    private void SyncWatch()
    {
        _watch.Stop();
        if (!_app.Settings.GetBool(DefaultsKey.UninstallerWatchesTrash) || !_app.Settings.IsAvailable(AppFeature.Uninstaller)) { _snapshot = []; return; }
        _ = Task.Run(() => { _snapshot = ReadAll(); }).ContinueWith(_ => _dispatcher.BeginInvoke(_watch.Start));
    }

    // MARK: Inventory

    private static ProgramRegistryHive HiveOf(string hive) => hive switch { "HKCU" => ProgramRegistryHive.CurrentUser, "HKLM32" => ProgramRegistryHive.LocalMachine32, _ => ProgramRegistryHive.LocalMachine };

    private static InstalledProgram MapDesktop(RawProgram raw) => new(
        Id: raw.KeyPath, DisplayName: raw.DisplayName, Publisher: raw.Publisher, Version: raw.Version, Kind: ProgramKind.Desktop,
        UninstallCommand: raw.UninstallString, QuietUninstallCommand: raw.QuietUninstallString, InstallLocation: raw.InstallLocation,
        RegistryHive: HiveOf(raw.Hive), SubKeyName: raw.SubKeyName,
        ProductCode: raw.SubKeyName.StartsWith('{') && raw.SubKeyName.EndsWith('}') ? raw.SubKeyName : null,
        IsSystemComponent: raw.SystemComponent, IsWindowsInstaller: raw.WindowsInstaller, ParentKeyName: raw.ParentKeyName, EstimatedSizeKb: raw.EstimatedSizeKb,
        DisplayIcon: raw.DisplayIcon, RegistryLastWriteTicks: raw.LastWriteTicks);

    private static InstalledProgram MapPackaged(RawPackage raw) => new(
        Id: raw.FullName, DisplayName: raw.DisplayName, Publisher: raw.Publisher, Version: raw.Version, Kind: ProgramKind.Packaged,
        InstallLocation: raw.InstallLocation, PackageFamilyName: raw.FamilyName, PackageFullName: raw.FullName,
        IsSystemComponent: raw.IsSystem, IsFramework: raw.IsFramework, IsNonRemovable: raw.IsSystem);

    private static List<InstalledProgram> ReadAll() =>
        InstalledPrograms.Desktop().Select(MapDesktop)
            .Concat(InstalledPrograms.Packaged().Where(p => !p.IsResource && !string.IsNullOrWhiteSpace(p.DisplayName) && !p.DisplayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)).Select(MapPackaged))
            .ToList();

    /// <summary>The current entry for an identity key (a registry key path or a package full name), or null when it is gone.</summary>
    private InstalledProgram? Lookup(string key) => ReadAll().FirstOrDefault(p => string.Equals(p.IdentityKey, key, StringComparison.OrdinalIgnoreCase));

    public async Task RefreshProgramsAsync()
    {
        if (Loading) return;
        Loading = true;
        Raise();
        try
        {
            var all = await Task.Run(ReadAll);
            _all = all;
            Programs = UninstallPolicy.Offered(all, _context).OrderBy(p => p.ShownName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        finally
        {
            Loading = false;
            Raise();
        }
    }

    // MARK: Selecting and scanning

    /// <summary>Picks a program and scans for its leftovers; false (with <see cref="UninstallSession.Refusal"/> set) when a rule refuses it.</summary>
    public bool Select(InstalledProgram program, bool cleanupOnly = false)
    {
        Note = null;
        _offerActive = cleanupOnly;
        CleanupOffer? offer = null;
        if (cleanupOnly && UninstallPolicy.SelectionFor(program, _context) is { } selection) offer = new CleanupOffer(selection, program.InstallLocation ?? program.ShownName);
        var accepted = cleanupOnly
            ? _session.Select(program, offer, () => _offerActive, programAlreadyRemoved: true)
            : _session.Select(program);
        Raise();
        if (!accepted) return false;
        var scan = _session.ActiveScan;
        _ = ScanAsync(program, scan, cleanupOnly);
        return true;
    }

    public void ClearPendingOffer() { PendingOffer = null; Raise(); }

    public void Reset() { _session.Reset(); _packageEntry = null; _offerActive = false; Note = null; Raise(); }

    private SearchEnvironment SearchEnv() => _search ??= new SearchEnvironment(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));

    private async Task ScanAsync(InstalledProgram program, int scan, bool cleanupOnly)
    {
        try
        {
            var found = await Task.Run(() => FindLeftovers(program, cleanupOnly));
            _session.ScanFinished(scan, found);
            Raise();
            var answer = await PackageAnswerAsync(program);
            _session.PackageAnswered(scan, answer);
        }
        catch (Exception e)
        {
            Log.Warning(e, "Uninstaller: the scan of {Name} failed", program.ShownName);
            _session.PackageAnswered(scan, PackageAnswer.Failed);
            _session.ScanFinished(scan, []);
        }
        Raise();
    }

    private async Task<PackageAnswer> PackageAnswerAsync(InstalledProgram program)
    {
        if (Packages is not { } packages) return PackageAnswer.Unmanaged;
        var records = await packages.OwnershipRecordsAsync();
        if (records is null) return PackageAnswer.Unmanaged; // winget missing: nothing manages it
        var facts = new InstalledProgramFacts(program.ShownName, program.Publisher, program.Version, program.InstallLocation, program.ProductCode, program.PackageFamilyName);
        var decision = PackageOwnership.Decide(facts, records);
        return decision.Verdict switch
        {
            OwnershipVerdict.Managed => AnswerFor(decision, records),
            OwnershipVerdict.Unmanaged => PackageAnswer.Unmanaged,
            _ => PackageAnswer.Failed,
        };
    }

    private PackageAnswer AnswerFor(OwnershipDecision decision, IReadOnlyList<WingetInstalledRecord> records)
    {
        var id = decision.PackageId;
        if (id is null) return PackageAnswer.Failed;
        var record = records.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
        _packageEntry = record is null ? null : new PackageEntry(record.Id, record.Name, record.Publisher, record.Version, null, record.Source, null, null, false);
        return PackageAnswer.Managed(id);
    }

    private List<Leftover> FindLeftovers(InstalledProgram program, bool cleanupOnly)
    {
        var rows = new List<Leftover>();
        if (!cleanupOnly)
        {
            var path = program.InstallLocation is { Length: > 0 } location && Directory.Exists(location) ? location : program.IdentityKey ?? program.Id;
            var size = Directory.Exists(path) ? FolderMeasure.Size(path) : program.EstimatedSizeKb * 1024;
            if (size == 0) size = program.EstimatedSizeKb * 1024;
            rows.Add(new Leftover(path, LeftoverCategory.App, size, program.ProductCode ?? program.PackageFamilyName, null, LeftoverMatch.Exact, StampOf(path), Include: true));
        }
        var known = KnownProgram.ExpandAll(_all.Count > 0 ? _all : ReadAll());
        var selectedPath = program.InstallLocation is { Length: > 0 } l ? l : program.IdentityKey ?? program.Id;
        var identity = LeftoverIdentity.Build(program).RestrictToExclusive(selectedPath, known);
        var env = SearchEnv();
        var candidates = new List<LeftoverMatching.Candidate>();
        foreach (var folder in LeftoverSearch.SearchFolders(env))
        {
            var listing = Listing(folder);
            if (listing is not null) candidates.AddRange(LeftoverMatching.CandidatesIn(folder, listing, identity));
        }
        var fileRoots = LeftoverSearch.AllowedRoots(env);
        var named = new[] { @"HKCU\Software", @"HKLM\SOFTWARE", @"HKLM\SOFTWARE\WOW6432Node", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"\" };
        var safe = LeftoverResults.Safe(LeftoverResults.Dedupe(candidates), fileRoots, named, FolderMeasure.IsLink, p => File.Exists(p) || Directory.Exists(p));
        foreach (var candidate in safe)
        {
            if (LeftoverSearch.IsPersonalFolderPath(candidate.Path)) continue;
            if (RemovalPaths.AreSame(candidate.Path, selectedPath) || RemovalPaths.IsInside(candidate.Path, selectedPath) && !cleanupOnly) continue; // the program's own folder is the first row
            var isFile = candidate.Category is not (LeftoverCategory.Registry or LeftoverCategory.Task);
            var size = isFile ? FolderMeasure.Size(candidate.Path) : 0;
            rows.Add(new Leftover(candidate.Path, candidate.Category, size, candidate.OwnerId, candidate.EvidenceId, candidate.Confidence, isFile ? StampOf(candidate.Path) : null, candidate.Include));
        }
        return LeftoverResults.Sort(rows);
    }

    private static FileStamp? StampOf(string path)
    {
        var identity = PathIdentity.Read(path);
        if (identity is null) return null;
        var parts = identity.Split(':');
        return parts.Length == 2 && long.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out var volume) && long.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out var index)
            ? new FileStamp(volume, index) : null;
    }

    /// <summary>What one search location holds, as Core wants it: names (and nested names), with a package folder's own name as its owner.</summary>
    private static DirListing? Listing(SearchFolder folder)
    {
        try
        {
            if (folder.IsFileSystem)
            {
                if (!Directory.Exists(folder.Path)) return null;
                return new DirListing(folder.Path, EntriesOf(folder.Path, folder.ExtraChildDepth, folder.ReadsOwnerMetadata));
            }
            if (folder.Kind == SearchFolderKind.Task)
                return new DirListing(@"\", SystemFacts.ScheduledTasks().Select(t => new DirEntry(t.Name)).ToList());
            var (hive, subKey) = SplitKey(folder.Path);
            using var key = hive?.OpenSubKey(subKey);
            if (key is null) return null;
            var entries = new List<DirEntry>();
            foreach (var name in key.GetSubKeyNames()) entries.Add(new DirEntry(name));
            foreach (var value in key.GetValueNames()) if (value.Length > 0) entries.Add(new DirEntry(value));
            return new DirListing(folder.Path, entries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static List<DirEntry> EntriesOf(string folder, int depth, bool ownerFromName)
    {
        var entries = new List<DirEntry>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var child in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            List<DirEntry>? below = null;
            if (depth > 0 && child is DirectoryInfo directory) below = EntriesOf(directory.FullName, depth - 1, false);
            entries.Add(new DirEntry(child.Name, below, ownerFromName ? child.Name : null));
        }
        return entries;
    }

    private static (RegistryKey? Hive, string SubKey) SplitKey(string path)
    {
        var split = path.IndexOf('\\');
        var hive = path[..split] switch { "HKCU" => Registry.CurrentUser, "HKLM" => Registry.LocalMachine, _ => null };
        return (hive, path[(split + 1)..]);
    }

    // MARK: Removal

    /// <summary>Removes what is checked: the program through winget when it manages it, otherwise by its own uninstaller; then the ticked leftovers.</summary>
    public async Task RemoveAsync(IProgress<string>? note = null)
    {
        if (_session.SelectedPackage is { } package && _packageEntry is { } entry && _session.TargetSelection is { } selection && Packages is { } packages)
        {
            note?.Report($"Removing {_session.Target?.Name} with winget…");
            Raise();
            _session.PackageOperation = new PackageManagerOperation(package, IsUninstall: true, IsActive: true);
            var ok = await packages.UninstallAsync(entry, fromUninstaller: true);
            _session.PackageOperation = new PackageManagerOperation(package, IsUninstall: true, IsActive: false);
            var probe = ProbeProgram(selection.Program);
            if (ok || probe != ProbeStatus.Exists)
            {
                var finish = _session.FinishAfterPackageManager(package, probe);
                Raise();
                if (finish != PackageFinish.RemoveRest) return;
            }
            else
            {
                Note = packages.Error ?? "winget could not remove it.";
                Raise();
                return;
            }
        }
        if (_session.BeginRemoval() is not { } start) { Raise(); return; }
        Raise();
        var chosen = start.Chosen;
        var done = await Task.Run(() => RunRemoval(chosen, note));
        _session.Complete(done);
        if (_offerActive) { _offerActive = false; PendingOffer = null; }
        Raise();
    }

    private ProbeStatus ProbeProgram(InstalledProgram program) => Lookup(program.IdentityKey ?? program.Id) is null ? ProbeStatus.NotFound : ProbeStatus.Exists;

    private UninstallDone RunRemoval(IReadOnlyList<Leftover> chosen, IProgress<string>? note)
    {
        var selection = _session.TargetSelection!;
        var program = selection.Program;
        var known = KnownProgram.ExpandAll(ReadAll());
        var identity = LeftoverIdentity.Build(program);
        var selectedPath = program.InstallLocation is { Length: > 0 } l ? l : program.IdentityKey ?? program.Id;
        var removedByManager = _session.PackageRemovedApplication;
        var env = SearchEnv();
        var roots = LeftoverSearch.AllowedRoots(env);
        var named = new[] { @"HKCU\Software", @"HKLM\SOFTWARE", @"HKLM\SOFTWARE\WOW6432Node", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"\" };
        var claims = RemovalClaims.Compute(selection.IsCurrent(Lookup) || removedByManager, removedByManager, chosen, identity.PrimaryOwner ?? "", selectedPath, known);
        var facts = new RemovalFacts
        {
            TargetIsCurrent = () => selection.IsCurrent(Lookup),
            TargetConfirmedAbsent = () => Lookup(program.IdentityKey ?? program.Id) is null,
            Probe = ProbeRow,
            StillSafe = item => StillSafe(item, roots, named, selectedPath),
            OfferIsCurrent = _session.Offer is not null ? () => _offerActive : null,
            TargetRemovedByPackageManager = removedByManager,
            AlreadyFreed = _session.PackageRemovalSize,
            Claims = claims,
        };
        var run = new RemovalRun(chosen, facts);
        foreach (var item in chosen)
        {
            switch (run.Next(item))
            {
                case RemovalDecision.Remove:
                    note?.Report("Removing " + item.Name + "…");
                    run.Report(item, RemoveRow(item, program));
                    break;
            }
        }
        var batch = run.ElevationBatch();
        if (batch.Count > 0)
        {
            note?.Report("Asking Windows for administrator rights…");
            RemoveElevated(batch);
            foreach (var item in batch) run.ReportElevated(item);
        }
        return run.Finish();
    }

    private bool StillSafe(Leftover item, IEnumerable<string> roots, IEnumerable<string> named, string selectedPath)
    {
        if (item.Category is LeftoverCategory.Registry or LeftoverCategory.Task)
            return !RemovalPaths.HasParentSegment(item.Path) && named.Any(r => item.Path.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) && ProbeRow(item) == ProbeStatus.Exists;
        var allowed = new HashSet<string>(_session.AllowedRemovalPaths, StringComparer.OrdinalIgnoreCase);
        return RemovalRun.RemovalIsStillSafe(item, StampOf(item.Path), allowed, item.Category == LeftoverCategory.App ? item.Path : selectedPath, roots, FolderMeasure.IsLink,
            p => File.Exists(p) || Directory.Exists(p));
    }

    private static ProbeStatus ProbeRow(Leftover item)
    {
        try
        {
            if (item.Category == LeftoverCategory.Registry) return RegistryRowExists(item.Path) ? ProbeStatus.Exists : ProbeStatus.NotFound;
            if (item.Category == LeftoverCategory.Task) return SystemFacts.ScheduledTasks().Any(t => string.Equals(t.Name, RemovalPaths.LastComponent(item.Path), StringComparison.OrdinalIgnoreCase)) ? ProbeStatus.Exists : ProbeStatus.NotFound;
            if (File.Exists(item.Path) || Directory.Exists(item.Path)) return ProbeStatus.Exists;
            return Directory.Exists(Path.GetDirectoryName(item.Path)) ? ProbeStatus.NotFound : ProbeStatus.ParentNotFound;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { return ProbeStatus.AccessDenied; }
    }

    private static bool RegistryRowExists(string path)
    {
        var (hive, subKey) = SplitKey(path);
        if (hive is null) return false;
        using var key = hive.OpenSubKey(subKey);
        if (key is not null) return true;
        var slash = subKey.LastIndexOf('\\');
        if (slash < 0) return false;
        using var parent = hive.OpenSubKey(subKey[..slash]);
        return parent?.GetValue(subKey[(slash + 1)..]) is not null;
    }

    private RemovalOutcome RemoveRow(Leftover item, InstalledProgram program)
    {
        try
        {
            switch (item.Category)
            {
                case LeftoverCategory.App: return RunProgramUninstaller(program) ? RemovalOutcome.Removed : RemovalOutcome.Failed;
                case LeftoverCategory.Registry: return RemoveRegistryRow(item);
                case LeftoverCategory.Task:
                {
                    var result = BoundedProcess.RunAsync("schtasks.exe", $"/delete /tn \"{item.Path.TrimStart('\\')}\" /f", TimeSpan.FromSeconds(20), CancellationToken.None).GetAwaiter().GetResult();
                    return result.Succeeded ? RemovalOutcome.Removed : ProbeRow(item) == ProbeStatus.Exists ? RemovalOutcome.NeedsElevation : RemovalOutcome.AlreadyAbsent;
                }
                default:
                {
                    if (Notchly.App.Platform.Maintenance.RecycleBin.Delete([item.Path]).Count == 1) return RemovalOutcome.Removed;
                    var probe = ProbeRow(item);
                    return RemovalPaths.IsConfirmedAbsent(probe) ? RemovalOutcome.AlreadyAbsent : probe == ProbeStatus.Exists ? RemovalOutcome.NeedsElevation : RemovalOutcome.Failed;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Debug(e, "Uninstaller: {Path} could not be removed", item.Path);
            return RemovalOutcome.Failed;
        }
    }

    private bool RunProgramUninstaller(InstalledProgram program)
    {
        if (program.Kind == ProgramKind.Packaged)
        {
            try
            {
                var result = new PackageManager().RemovePackageAsync(program.PackageFullName!).AsTask().GetAwaiter().GetResult();
                return string.IsNullOrEmpty(result.ErrorText) && Lookup(program.IdentityKey!) is null;
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { return false; }
        }
        var command = !string.IsNullOrWhiteSpace(program.QuietUninstallCommand) ? program.QuietUninstallCommand! : program.UninstallCommand!;
        // Windows Installer entries often say "MsiExec.exe /I{...}" (repair/modify); the uninstall verb is /X.
        if (command.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) command = System.Text.RegularExpressions.Regex.Replace(command, @"/I(\s*\{)", "/X$1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (BoundedProcess.Split(command) is not { } split) return false;
        var outcome = BoundedProcess.RunAsync(split.Program, split.Arguments, TimeSpan.FromMinutes(30), CancellationToken.None).GetAwaiter().GetResult();
        if (outcome.Declined || outcome.Cancelled) return false;
        // Exit codes are not trusted (3010 means "restart", some uninstallers return 1 when they spawn a child): the registry decides.
        for (var i = 0; i < 20 && Lookup(program.IdentityKey!) is not null; i++) Thread.Sleep(500);
        return Lookup(program.IdentityKey!) is null;
    }

    private RemovalOutcome RemoveRegistryRow(Leftover item)
    {
        var (hive, subKey) = SplitKey(item.Path);
        if (hive is null) return RemovalOutcome.Failed;
        if (!item.Path.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase)) return RemovalOutcome.NeedsElevation;
        var backup = Path.Combine(CleanerBackupFolder, $"uninstall-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.reg");
        using (var key = hive.OpenSubKey(subKey))
        {
            if (key is not null)
            {
                if (!SystemFacts.ExportRegistryAsync(item.Path, backup).GetAwaiter().GetResult()) return RemovalOutcome.Failed;
                hive.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
                return RegistryRowExists(item.Path) ? RemovalOutcome.Failed : RemovalOutcome.Removed;
            }
        }
        var slash = subKey.LastIndexOf('\\');
        using var parent = hive.OpenSubKey(slash < 0 ? "" : subKey[..slash], writable: true);
        var name = subKey[(slash + 1)..];
        if (parent?.GetValue(name) is null) return RemovalOutcome.AlreadyAbsent;
        SystemFacts.ExportRegistryAsync(item.Path[..item.Path.LastIndexOf('\\')], backup).GetAwaiter().GetResult();
        parent.DeleteValue(name, throwOnMissingValue: false);
        return parent.GetValue(name) is null ? RemovalOutcome.Removed : RemovalOutcome.Failed;
    }

    private static string CleanerBackupFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notchly", "Uninstaller", "Backups");

    /// <summary>One administrator prompt for everything that needed it: folders removed with rd, registry keys with reg delete.</summary>
    private static void RemoveElevated(IReadOnlyList<Leftover> batch)
    {
        var lines = new List<string>();
        foreach (var item in batch)
        {
            if (item.Category == LeftoverCategory.Registry) lines.Add($"reg delete \"{item.Path}\" /f");
            else if (Directory.Exists(item.Path)) lines.Add($"rd /s /q \"{item.Path}\"");
            else if (File.Exists(item.Path)) lines.Add($"del /f /q \"{item.Path}\"");
        }
        if (lines.Count == 0) return;
        BoundedProcess.RunAsync("cmd.exe", "/c " + string.Join(" & ", lines), TimeSpan.FromMinutes(5), CancellationToken.None, elevate: true).GetAwaiter().GetResult();
    }

    // MARK: Removal watch

    private async Task CheckRemovedAsync()
    {
        try
        {
            var before = _snapshot;
            var after = await Task.Run(ReadAll);
            _snapshot = after;
            if (before.Count == 0) return;
            foreach (var gone in RemovalWatch.Vanished(before, after))
            {
                if (!RemovalWatch.CanOfferNow(_session, gone, after, running: false, _context)) continue;
                PendingOffer = gone;
                _app.Tray?.Notify("Look for leftovers?", $"{gone.ShownName} was removed. Open the Uninstaller to review what it left behind.");
                QuickToolHud.Show($"{gone.ShownName} was removed. Uninstaller can look for leftovers.");
                Raise();
                break;
            }
        }
        catch (Exception e) { Log.Debug(e, "Uninstaller: the removal check failed"); }
    }

    public void Dispose()
    {
        _watch.Stop();
        _app.Settings.Changed -= OnSettingsChanged;
        UninstallerWindow.CloseOpen();
    }
}
