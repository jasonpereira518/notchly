// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the WhatsApp downloads manager, the counterpart of upstream's WhatsAppDownloadManager, Organizer and Scheduler. It looks only
// at the top level of Downloads and only at files Windows itself marks as coming from WhatsApp (the file's Zone.Identifier names a
// WhatsApp host); it never reads a file's content except to hash a file it is about to organize, and it never touches WhatsApp's own folders.
// Reviewed files go to the Recycle Bin; organized files are moved (verified, recorded by SHA-256) and the pass can be undone for seven days.
using System.IO;
using System.Windows.Threading;
using Notchly.App.Platform.Maintenance;
using Notchly.App.Platform.Shell;
using Notchly.App.Shell;
using Notchly.Core.Features;
using Notchly.Core.ManagedDownloads;
using Notchly.Core.Settings;
using Serilog;

namespace Notchly.App.ManagedDownloads;

internal sealed class WhatsAppDownloadsService : IFeatureService
{
    private readonly App _app;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _cleanupTimer;
    private readonly DispatcherTimer _organizeTimer;
    private FileSystemWatcher? _watcher;
    private bool _busy;

    public WhatsAppDownloadsService(App app)
    {
        _app = app;
        _dispatcher = app.Dispatcher;
        _cleanupTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _cleanupTimer.Tick += (_, _) => { _cleanupTimer.Stop(); _ = AutomaticCleanupAsync(); };
        _organizeTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromSeconds(WhatsAppOrganizerPlanner.DebounceSeconds) };
        _organizeTimer.Tick += (_, _) => { _organizeTimer.Stop(); _ = OrganizeAsync(manual: false); };
        app.Settings.Changed += OnSettingsChanged;
        Sync();
    }

    private SettingsStore Settings => _app.Settings;

    private static string DownloadsFolder => KnownFolders.Downloads;

    public IReadOnlyList<WhatsAppCandidate> Candidates { get; private set; } = [];
    public bool Scanning { get; private set; }
    public bool Cleaning { get; private set; }
    public bool Organizing { get; private set; }
    public string? Status { get; private set; }
    public event Action? Changed;

    private void Raise() => _dispatcher.BeginInvoke(() => Changed?.Invoke());

    // MARK: Settings

    private bool CleanupOn => Settings.IsAvailable(AppFeature.Cleaner) && Settings.GetBool(DefaultsKey.WhatsAppDownloadsEnabled);
    private bool AutomaticOn => CleanupOn && Settings.GetBool(DefaultsKey.WhatsAppDownloadsAutomaticEnabled);
    private bool OrganizerOn => CleanupOn && Settings.GetBool(DefaultsKey.WhatsAppOrganizerEnabled);

    private WhatsAppCleanupSettings CleanupSettings() => WhatsAppCleanupSettings.FromStored(
        Settings.GetInt(DefaultsKey.WhatsAppDownloadsRetentionDays), Settings.GetString(DefaultsKey.WhatsAppDownloadsCategories),
        Settings.GetBool(DefaultsKey.WhatsAppDownloadsIncludeExisting), Settings.GetDouble(DefaultsKey.WhatsAppDownloadsAutomaticStartDate));

    private WhatsAppOrganizerSettings OrganizerSettings() => WhatsAppOrganizerSettings.FromStored(
        DownloadsFolder, Settings.GetString(DefaultsKey.WhatsAppOrganizerDestinationPath), Settings.GetInt(DefaultsKey.WhatsAppOrganizerDelayMinutes),
        Settings.GetString(DefaultsKey.WhatsAppOrganizerCategories), Settings.GetString(DefaultsKey.WhatsAppOrganizerLayout),
        Settings.GetString(DefaultsKey.WhatsAppOrganizerDuplicateAction));

    private void OnSettingsChanged(string key)
    {
        if (key.StartsWith("whatsApp", StringComparison.Ordinal)) _dispatcher.BeginInvoke(Sync);
    }

    public void Sync()
    {
        _cleanupTimer.Stop();
        _organizeTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
        if (AutomaticOn)
        {
            if (WhatsAppDownloadScheduler.NeedsAutomaticStartDate(Settings.GetDouble(DefaultsKey.WhatsAppDownloadsAutomaticStartDate), Settings.GetBool(DefaultsKey.WhatsAppDownloadsIncludeExisting)))
                Settings.Set(DefaultsKey.WhatsAppDownloadsAutomaticStartDate, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
            var next = WhatsAppDownloadScheduler.NextFire(DateTimeOffset.Now, WhatsAppDownloadScheduler.LastRunFromStamp(Settings.GetDouble(DefaultsKey.WhatsAppDownloadsLastAutoRun)));
            _cleanupTimer.Interval = TimeSpan.FromSeconds(Math.Max(5, (next - DateTimeOffset.Now).TotalSeconds));
            _cleanupTimer.Start();
        }
        if (OrganizerOn && Directory.Exists(DownloadsFolder))
        {
            try
            {
                _watcher = new FileSystemWatcher(DownloadsFolder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler kick = (_, _) => _dispatcher.BeginInvoke(() => { _organizeTimer.Stop(); _organizeTimer.Start(); });
                _watcher.Created += kick;
                _watcher.Changed += kick;
                _watcher.Renamed += (_, _) => kick(null!, null!);
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is ArgumentException or IOException or PlatformNotSupportedException) { Log.Debug(e, "WhatsApp: Downloads cannot be watched"); }
            _organizeTimer.Start();
        }
    }

    // MARK: Review and clean

    private static IEnumerable<DownloadFileFacts> Listing()
    {
        var result = new List<DownloadFileFacts>();
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(DownloadsFolder))
            {
                var info = new FileInfo(path);
                if (!info.Exists && !Directory.Exists(path)) continue;
                var attributes = info.Attributes;
                var isDirectory = attributes.HasFlag(FileAttributes.Directory);
                var attributed = !isDirectory && SystemFacts.ZoneIdentifier(path) is { } zone && WhatsAppAttribution.IsFromWhatsApp(zone);
                var identity = PathIdentity.Read(path) ?? "";
                result.Add(new DownloadFileFacts(path, identity, isDirectory ? 0 : info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc, null, isDirectory,
                    attributes.HasFlag(FileAttributes.ReparsePoint), attributes.HasFlag(FileAttributes.Hidden), attributes.HasFlag(FileAttributes.System), attributed));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Debug(e, "WhatsApp: Downloads could not be listed"); }
        return result;
    }

    public async Task ScanAsync()
    {
        if (Scanning || Cleaning) return;
        Scanning = true;
        Status = null;
        Raise();
        try
        {
            var found = await Task.Run(() =>
            {
                var settings = CleanupSettings();
                var excluded = Settings.GetList(DefaultsKey.WhatsAppDownloadsExclusions).ToHashSet();
                return WhatsAppCandidates.Scan(Listing().Select(f => (f, WhatsAppCandidateLocation.TopLevel(DownloadsFolder))), settings, excluded, DateTimeOffset.Now);
            });
            Candidates = WhatsAppCandidates.SelectRules(found);
        }
        finally
        {
            Scanning = false;
            Raise();
        }
    }

    public void SetInclude(string id, bool include) { Candidates = WhatsAppCandidates.SetInclude(Candidates, id, include); Raise(); }

    public void Exclude(string id)
    {
        Candidates = WhatsAppCandidates.Exclude(Candidates, id);
        Settings.Set(DefaultsKey.WhatsAppDownloadsExclusions, WhatsAppCandidates.ExclusionsAfterAdding(Settings.GetList(DefaultsKey.WhatsAppDownloadsExclusions), id).ToList());
        Raise();
    }

    /// <summary>Sends the ticked files to the Recycle Bin, after looking at each again.</summary>
    public async Task CleanAsync(bool automatic = false)
    {
        var chosen = WhatsAppCandidates.Chosen(Candidates);
        if (Cleaning || chosen.Count == 0) return;
        Cleaning = true;
        Raise();
        try
        {
            var result = await Task.Run(() => TrashCandidates(chosen, automatic));
            Candidates = WhatsAppCandidates.AfterCleanup(Candidates, result.Trashed);
            Settings.Set(DefaultsKey.WhatsAppDownloadsLastCleanup, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
            Settings.Set(DefaultsKey.WhatsAppDownloadsLastCleanupCount, result.Trashed.Count);
            Settings.Set(DefaultsKey.WhatsAppDownloadsLastCleanupBytes, (int)Math.Min(int.MaxValue, result.Bytes));
            Settings.Set(DefaultsKey.WhatsAppDownloadsLastCleanupFailed, result.Failed);
            Settings.Set(DefaultsKey.WhatsAppDownloadsLastCleanupAutomatic, automatic);
            Status = $"{result.Trashed.Count} files sent to the Recycle Bin" + (result.Failed > 0 ? $", {result.Failed} left in place." : ".");
            if (automatic && Settings.GetBool(DefaultsKey.WhatsAppDownloadsNotify) && result.Trashed.Count > 0)
                _app.Tray?.Notify("WhatsApp downloads", Status);
        }
        finally
        {
            Cleaning = false;
            Raise();
        }
    }

    private (HashSet<string> Trashed, long Bytes, int Failed) TrashCandidates(IReadOnlyList<WhatsAppCandidate> chosen, bool automatic)
    {
        var settings = CleanupSettings();
        var current = WhatsAppCandidates.Scan(Listing().Select(f => (f, WhatsAppCandidateLocation.TopLevel(DownloadsFolder))), settings, new HashSet<string>(), DateTimeOffset.Now)
            .ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
        var trashed = new HashSet<string>();
        long bytes = 0;
        var failed = 0;
        foreach (var candidate in chosen)
        {
            current.TryGetValue(candidate.Path, out var now);
            switch (WhatsAppCandidates.CleanupStep(candidate, now, automatic))
            {
                case WhatsAppCleanupStep.Skip: continue;
                case WhatsAppCleanupStep.Fail: failed++; continue;
            }
            if (RecycleBin.Delete([candidate.Path]).Count == 1) { trashed.Add(candidate.Id); bytes += candidate.Size; }
            else failed++;
        }
        return (trashed, bytes, failed);
    }

    private async Task AutomaticCleanupAsync()
    {
        try
        {
            if (_busy || Scanning || Cleaning) { _cleanupTimer.Interval = TimeSpan.FromSeconds(WhatsAppDownloadScheduler.BusyRetrySeconds); _cleanupTimer.Start(); return; }
            await ScanAsync();
            Candidates = WhatsAppCandidates.SelectAutomaticRules(Candidates);
            await CleanAsync(automatic: true);
            Settings.Set(DefaultsKey.WhatsAppDownloadsLastAutoRun, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
        }
        catch (Exception e) { Log.Warning(e, "WhatsApp: the automatic cleanup failed"); }
        finally { Sync(); }
    }

    // MARK: Organizer

    public bool CanUndo => WhatsAppOrganizerRecords.CanUndo(WhatsAppOrganizerRecords.DeserializeTransactions(Settings.GetString(DefaultsKey.WhatsAppOrganizerUndoTransaction)), DateTimeOffset.Now);

    /// <summary>Moves what is settled into the organizer's folder now (the delay still applies to a file that just arrived).</summary>
    public async Task OrganizeAsync(bool manual)
    {
        if (!OrganizerOn && !manual) return;
        if (_busy || Organizing) { if (!manual) { _organizeTimer.Interval = TimeSpan.FromSeconds(WhatsAppOrganizerPlanner.BusyRetrySeconds); _organizeTimer.Start(); } return; }
        _busy = true;
        Organizing = true;
        Raise();
        try
        {
            var result = await Task.Run(OrganizePass);
            Settings.Set(DefaultsKey.WhatsAppOrganizerRecords, WhatsAppOrganizerRecords.SerializeRecords(result.Records));
            if (result.Undo is { } undo)
            {
                var stored = WhatsAppOrganizerRecords.DeserializeTransactions(Settings.GetString(DefaultsKey.WhatsAppOrganizerUndoTransaction));
                Settings.Set(DefaultsKey.WhatsAppOrganizerUndoTransaction, WhatsAppOrganizerRecords.SerializeTransactions(WhatsAppOrganizerRecords.TransactionsAfterAdding(stored, undo, DateTimeOffset.Now)));
            }
            Settings.Set(DefaultsKey.WhatsAppOrganizerLastRun, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
            Settings.Set(DefaultsKey.WhatsAppOrganizerLastMoved, result.Moved);
            Settings.Set(DefaultsKey.WhatsAppOrganizerLastDuplicates, result.Duplicates);
            Settings.Set(DefaultsKey.WhatsAppOrganizerLastFailed, result.Failed);
            Status = result.Moved + result.Duplicates + result.Failed == 0 ? "Nothing to organize." : $"{result.Moved} files organized, {result.Duplicates} duplicates" + (result.Failed > 0 ? $", {result.Failed} failed." : ".");
            if (WhatsAppOrganizerPlanner.ShouldNotify(result.Moved, result.Duplicates, Settings.GetBool(DefaultsKey.WhatsAppDownloadsNotify)) && !manual)
                _app.Tray?.Notify("WhatsApp downloads", Status);
            if (result.NextEligible is { } later) { _organizeTimer.Interval = TimeSpan.FromSeconds(WhatsAppOrganizerPlanner.DelaySecondsUntil(later, DateTimeOffset.Now)); _organizeTimer.Start(); }
        }
        catch (Exception e) { Log.Warning(e, "WhatsApp: the organizer failed"); Status = "The organizer could not finish."; }
        finally
        {
            Organizing = false;
            _busy = false;
            Raise();
        }
    }

    private WhatsAppOrganizerRunResult OrganizePass()
    {
        var settings = OrganizerSettings();
        var stored = WhatsAppOrganizerRecords.DeserializeRecords(Settings.GetString(DefaultsKey.WhatsAppOrganizerRecords));
        if (!Directory.CreateDirectory(settings.Destination).Exists) return WhatsAppOrganizerRunResult_Aborted(stored);
        var run = new WhatsAppOrganizerRun(stored, p => File.Exists(p) || Directory.Exists(p));
        var now = DateTimeOffset.Now;
        var reserved = new List<string>();
        foreach (var source in WhatsAppOrganizerPlanner.SourceFiles(Listing(), DownloadsFolder))
        {
            switch (WhatsAppOrganizerPlanner.Decide(source, settings, now))
            {
                case WhatsAppSourceDecision.NotCovered: continue;
                case WhatsAppSourceDecision.NotYetStable: run.NoteNotYetStable(WhatsAppOrganizerPlanner.NextEligible(source, settings)); continue;
            }
            try { OrganizeOne(source, settings, run, reserved, now); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Debug(e, "WhatsApp: {Path} could not be organized", source.Path); run.RecordFailure(); }
        }
        return run.Build(DateTimeOffset.Now, Guid.NewGuid());
    }

    private static WhatsAppOrganizerRunResult WhatsAppOrganizerRunResult_Aborted(IReadOnlyList<WhatsAppOrganizerRecord> stored) => WhatsAppOrganizerRun.Aborted(stored);

    private static string? DigestOf(string path)
    {
        try { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); return WhatsAppOrganizerPlanner.Sha256Hex(stream); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void OrganizeOne(WhatsAppSourceFile source, WhatsAppOrganizerSettings settings, WhatsAppOrganizerRun run, List<string> reserved, DateTimeOffset now)
    {
        var digest = DigestOf(source.Path);
        var info = new FileInfo(source.Path);
        if (digest is null || !info.Exists || !WhatsAppOrganizerPlanner.SourceStillMatches(source, PathIdentity.Read(source.Path), info.Length, info.LastWriteTimeUtc)) { run.RecordFailure(); return; }
        var duplicateIndex = WhatsAppOrganizerRecords.FirstValidRecordIndex(digest, run.Records, DigestOf);
        switch (WhatsAppOrganizerPlanner.DuplicateOutcome(settings.DuplicateAction, duplicateIndex))
        {
            case WhatsAppDuplicateOutcome.TrashNew:
                if (RecycleBin.Delete([source.Path]).Count == 1) run.RecordTrashedDuplicate([]); else run.RecordFailure();
                return;
            case WhatsAppDuplicateOutcome.ReplaceExisting when duplicateIndex is { } index:
            {
                var target = run.Records[index].DestinationPath;
                if (RecycleBin.Delete([target]).Count != 1) { run.RecordFailure(); return; }
                if (!MoveVerified(source.Path, target)) { run.RecordFailure(); return; }
                run.RecordReplaced(index, new WhatsAppOrganizerRecord(digest, target, source.Name, source.Size, now), [new WhatsAppUndoAction(WhatsAppUndoActionKind.Move, target, source.Path)]);
                return;
            }
        }
        var destination = WhatsAppOrganizerPlanner.DestinationPath(settings, source, p => File.Exists(p) || Directory.Exists(p), reserved);
        reserved.Add(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (!MoveVerified(source.Path, destination)) { run.RecordFailure(); return; }
        run.RecordMoved(new WhatsAppOrganizerRecord(digest, destination, source.Name, source.Size, now), [new WhatsAppUndoAction(WhatsAppUndoActionKind.Move, destination, source.Path)]);
    }

    /// <summary>A rename on one drive, a copy that is checked against the original (and only then the original goes to the bin) across drives.</summary>
    private static bool MoveVerified(string from, string to)
    {
        var sameVolume = string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase);
        if (sameVolume) { File.Move(from, to, overwrite: false); return File.Exists(to) && !File.Exists(from); }
        var staging = WhatsAppOrganizerPlanner.StagingPath(to, Guid.NewGuid());
        try
        {
            File.Copy(from, staging, overwrite: false);
            if (new FileInfo(staging).Length != new FileInfo(from).Length || DigestOf(staging) != DigestOf(from)) return false;
            File.Move(staging, to, overwrite: false);
            staging = "";
            return RecycleBin.Delete([from]).Count == 1;
        }
        finally { if (staging.Length > 0) { try { File.Delete(staging); } catch (IOException) { } } }
    }

    /// <summary>Reverses the latest organizer pass within its seven days, where the files are still where it left them.</summary>
    public async Task UndoAsync()
    {
        var stored = WhatsAppOrganizerRecords.DeserializeTransactions(Settings.GetString(DefaultsKey.WhatsAppOrganizerUndoTransaction));
        var valid = WhatsAppOrganizerRecords.ValidTransactions(stored, DateTimeOffset.Now);
        var records = WhatsAppOrganizerRecords.DeserializeRecords(Settings.GetString(DefaultsKey.WhatsAppOrganizerRecords));
        if (WhatsAppOrganizerRecords.Select(valid, null) is not { } transaction || !WhatsAppOrganizerRecords.RecordsAllowUndo(transaction, records)) { Status = "The last pass cannot be undone any more."; Raise(); return; }
        var restored = await Task.Run(() =>
        {
            var count = 0;
            foreach (var action in transaction.Actions)
            {
                var step = WhatsAppOrganizerRecords.UndoStepFor(action, p => File.Exists(p) || Directory.Exists(p));
                try
                {
                    if (step.Kind == WhatsAppUndoStepKind.Move) { Directory.CreateDirectory(Path.GetDirectoryName(step.To)!); File.Move(step.From, step.To, overwrite: false); count++; }
                    else if (step.Kind == WhatsAppUndoStepKind.Trash && RecycleBin.Delete([step.From]).Count == 1) count++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Debug(e, "WhatsApp: undo of {Path} failed", step.From); }
            }
            return count;
        });
        Settings.Set(DefaultsKey.WhatsAppOrganizerRecords, WhatsAppOrganizerRecords.SerializeRecords(WhatsAppOrganizerRecords.RecordsAfterUndo(transaction, records)));
        Settings.Set(DefaultsKey.WhatsAppOrganizerUndoTransaction, WhatsAppOrganizerRecords.SerializeTransactions(WhatsAppOrganizerRecords.TransactionsAfterRemoving(stored, transaction.Id)));
        Status = $"{restored} files put back in Downloads.";
        Raise();
    }

    public void Dispose()
    {
        _cleanupTimer.Stop();
        _organizeTimer.Stop();
        _watcher?.Dispose();
        _app.Settings.Changed -= OnSettingsChanged;
    }
}
