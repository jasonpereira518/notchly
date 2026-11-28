// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the log and status bookkeeping HomebrewManager keeps around a run (perform, appendLog, cancelOperation, clearLog,
// markOperationComplete, scheduleCompletedOperationCleanup, operationOutput, uninstallerLastLog) and of HomebrewOperationOutput
// (the retained tail of a log) from upstream Sources/Vorssaint/Services/Homebrew/. It is the logic that
// Tests/HomebrewOperationLogRetentionTests.swift drives through a real manager, here with no process, timer or clock of its own:
// the App starts winget, feeds the output in, and schedules the card timer with the delay this class returns.
// Kept from upstream: the log keeps the last 256 KiB of UTF-8 (the omission mark counts towards the limit and a cut never splits a
// character), the log outlives the card (it stays until the next operation or Clear), a stale timer cannot dismiss a newer card,
// a rejected request leaves the last finished run alone, and cancelling adds "\nCancelled.\n" exactly once.
// Windows changes: a limit in UTF-8 bytes is still the unit (strings here are UTF-16, so the count is taken on the encoded text),
// there is no terminal fallback command to carry (NeedsElevation only labels the result), and time is passed in.
using System.Text;

namespace Notchly.Core.Packages;

/// <summary>Which of the two things the output view can show.</summary>
public enum OperationOutputKind { Status, LastLog }

/// <summary>What the output view shows: the live or just-finished card, or the last finished run once its card expired.</summary>
public sealed record OperationOutput(OperationOutputKind Kind, OperationStatus Status);

/// <summary>What the App needs to do once a run has been closed out.</summary>
/// <param name="Result">How the run ended.</param>
/// <param name="CardDismissalDelay">When to call <see cref="OperationLog.ExpireCard"/>; null means the card stays until cleared.</param>
/// <param name="ErrorMessage">The reason to show after a failure; null for any other result.</param>
public sealed record OperationFinish(OperationResult Result, TimeSpan? CardDismissalDelay, string? ErrorMessage);

/// <summary>The output and status of the one operation running, or of the last one that finished.</summary>
public sealed class OperationLog
{
    /// <summary>Longest log kept, in UTF-8 bytes (upstream HomebrewOperationOutput.byteLimit, 256 KiB).</summary>
    public const int ByteLimit = 256 * 1024;

    /// <summary>What a cut log starts with, so it is clear the beginning is missing. Counts towards <see cref="ByteLimit"/>.</summary>
    public const string OmissionMark = "…\n";

    /// <summary>The note a cancelled run ends with.</summary>
    public const string CancelledNote = "\nCancelled.\n";

    private OperationStatus? _dismissed;
    private int _run;
    private bool _cancelRequested;

    /// <summary>The log text, at most <see cref="ByteLimit"/> bytes of UTF-8.</summary>
    public string Text { get; private set; } = "";

    /// <summary>The card of the running or just-finished operation; null before the first one, after Clear, or once the card expired.</summary>
    public OperationStatus? Status { get; private set; }

    /// <summary>Whether an operation is running.</summary>
    public bool IsActive => Status?.IsActive == true;

    /// <summary>The live card, else the last finished run when its log is still there (upstream operationOutput).</summary>
    public OperationOutput? Output
    {
        get
        {
            if (Status is { } status) return new OperationOutput(OperationOutputKind.Status, status);
            if (_dismissed is { } dismissed && Text.Length > 0) return new OperationOutput(OperationOutputKind.LastLog, dismissed);
            return null;
        }
    }

    /// <summary>
    /// The tail of a text that fits <see cref="ByteLimit"/>: the text itself when it fits, else the omission mark followed by the
    /// last bytes that fit beside it, starting on a character boundary so no character is split.
    /// </summary>
    public static string RetainedText(string? text)
    {
        text ??= "";
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= ByteLimit) return text;
        var start = bytes.Length - (ByteLimit - Encoding.UTF8.GetByteCount(OmissionMark));
        while (start < bytes.Length && (bytes[start] & 0xC0) == 0x80) start++;
        return OmissionMark + Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    /// <summary>
    /// Accepts an operation if the gate allows it (nothing else running, a valid package where one is needed) and starts a fresh log
    /// and card. Returns the run number to pass to the other calls, or null when refused, in which case nothing changes and the last
    /// finished run is still reachable.
    /// </summary>
    public int? TryStart(PackageOperation operation, PackageEntry? package, DateTimeOffset now, bool fromUninstaller = false)
    {
        if (OperationGate.Evaluate(IsActive, operation, package) != GateDecision.Allowed) return null;
        _dismissed = null;
        _cancelRequested = false;
        Text = "";
        Status = new OperationStatus
        {
            Operation = operation,
            Package = package,
            StartedAt = now,
            FromUninstaller = fromUninstaller,
        };
        return ++_run;
    }

    /// <summary>
    /// Adds streamed output to the log and moves the card along with it. Ignored when that run is not the live one (a late chunk of an
    /// earlier run, or after it ended). Returns whether it was taken.
    /// </summary>
    public bool Append(int run, string chunk)
    {
        if (run != _run || Status is not { IsActive: true } status) return false;
        AppendText(chunk);
        Status = OperationOutputParser.Apply(status, chunk);
        return true;
    }

    private void AppendText(string text)
    {
        Text = Encoding.UTF8.GetByteCount(Text) + Encoding.UTF8.GetByteCount(text) <= ByteLimit
            ? Text + text
            : RetainedText(Text + text);
    }

    /// <summary>Marks the live run as cancelled by the person and notes it in the log; false when nothing is running.</summary>
    public bool RequestCancel(int run)
    {
        if (run != _run || !IsActive) return false;
        _cancelRequested = true;
        AppendText(CancelledNote);
        return true;
    }

    /// <summary>
    /// Closes out a run with winget's exit code and its complete output (which replaces the streamed text, since a pipe read can end
    /// mid-character). Zero is Succeeded (even after a cancel request, as winget finished the job); else a cancel request is
    /// Cancelled, an administrator-rights message is NeedsElevation, and anything else is Failed with the last lines as the reason.
    /// Null when the run is not the live one.
    /// </summary>
    public OperationFinish? Finish(int run, int exitCode, string? fullOutput, DateTimeOffset now)
    {
        if (run != _run || Status is not { IsActive: true } status) return null;
        var output = fullOutput ?? "";
        Text = RetainedText(output);
        if (_cancelRequested) AppendText(CancelledNote);

        OperationResult result;
        string? error = null;
        string? activity = null;
        if (exitCode == 0)
        {
            result = OperationResult.Succeeded;
        }
        else if (_cancelRequested)
        {
            result = OperationResult.Cancelled;
        }
        else if (OperationOutputParser.NeedsElevation(output))
        {
            result = OperationResult.NeedsElevation;
            activity = OperationOutputParser.VisibleError(output);
        }
        else
        {
            result = OperationResult.Failed;
            var visible = OperationOutputParser.VisibleError(output);
            error = RetainedText(visible.Length == 0 ? output.Trim() : visible);
            activity = error;
        }
        _cancelRequested = false;

        Status = status with
        {
            Result = result,
            Phase = result switch
            {
                OperationResult.Succeeded => OperationPhase.Done,
                OperationResult.Cancelled => OperationPhase.Cancelled,
                _ => OperationPhase.Failed,
            },
            FinishedAt = now,
            ProgressFraction = result == OperationResult.Succeeded ? 1 : status.ProgressFraction,
            LastActivity = string.IsNullOrEmpty(activity) ? status.LastActivity : RetainedText(activity),
        };
        return new OperationFinish(result, CompletedOperationCleanup.CardDismissalDelay(result), error);
    }

    /// <summary>
    /// The card timer firing: dismisses the card of that exact finished run (same target, same finish time) and keeps its log reachable
    /// as the last run. A timer left over from an earlier run finds a different card and does nothing. Returns whether a card went.
    /// </summary>
    public bool ExpireCard(string targetKey, DateTimeOffset finishedAt)
    {
        if (IsActive || Status is not { } status || status.TargetKey != targetKey || status.FinishedAt != finishedAt) return false;
        _dismissed = Text.Length == 0 ? null : status;
        Status = null;
        return true;
    }

    /// <summary>
    /// Clear log: drops the archived output and the text; a finished card goes too, a running one stays (its text restarts empty).
    /// The App also drops its error message and elevation hint.
    /// </summary>
    public void Clear()
    {
        _dismissed = null;
        Text = "";
        if (!IsActive) Status = null;
    }

    /// <summary>
    /// The run the uninstaller's completion screen can reopen: the latest uninstaller run, finished, with something to show, and not the
    /// one a matching live card on the checklist already shows (<paramref name="showingKey"/> is that card's package key).
    /// </summary>
    public OperationStatus? UninstallerLastLog(string? showingKey)
    {
        var status = Status ?? _dismissed;
        if (status is null || !status.FromUninstaller || status.IsActive) return null;
        if (Status is not null && status.Package?.Key == showingKey) return null;
        var hasContent = Text.Length > 0 || status.Result is OperationResult.Failed or OperationResult.NeedsElevation;
        return hasContent ? status : null;
    }
}
