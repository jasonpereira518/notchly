// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Tests/HomebrewOperationLogRetentionTests.swift. Upstream drives a real HomebrewManager with fixture shell
// processes and captured timers; here the OperationLog is driven directly with the exit code and output a process would have
// produced, and the card timer is the caller's: the delay Finish returns is checked and ExpireCard is called by hand.
using System.Text;
using Notchly.Core.Packages;
using Xunit;

namespace Notchly.Core.Tests;

public class PackageOperationLogTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static DateTimeOffset At(int seconds) => T0.AddSeconds(seconds);
    private static readonly PackageEntry Editor = new("Vendor.Editor", "Editor", InstalledVersion: "1.0");

    private static int Start(OperationLog log, PackageOperation operation = PackageOperation.UpgradeAll, PackageEntry? package = null,
        int seconds = 0, bool fromUninstaller = false) =>
        log.TryStart(operation, package, At(seconds), fromUninstaller) ?? throw new InvalidOperationException("the gate refused");

    private static (OperationFinish Finish, OperationStatus Status) End(OperationLog log, int run, int exit, string output, int seconds)
    {
        var finish = log.Finish(run, exit, output, At(seconds));
        Assert.NotNull(finish);
        var status = log.Status;
        Assert.NotNull(status);
        return (finish, status);
    }

    // MARK: Starting

    [Fact]
    public void AnAppUpdateStartsWithoutALog()
    {
        var log = new OperationLog();
        Assert.Null(log.Output);
        Assert.Null(log.Status);
        Assert.Equal("", log.Text);
        Assert.False(log.IsActive);
    }

    [Fact]
    public void TheRunningCommandHasALiveCard()
    {
        var log = new OperationLog();
        Start(log);
        Assert.True(log.IsActive);
        Assert.Equal(OperationOutputKind.Status, log.Output!.Kind);
        Assert.Equal(OperationResult.Running, log.Status!.Result);
        Assert.Equal(At(0), log.Status.StartedAt);
    }

    [Fact]
    public void ASecondOperationIsRefusedWhileOneRunsAndNothingChanges()
    {
        var log = new OperationLog();
        var run = Start(log);
        log.Append(run, "working\n");
        Assert.Null(log.TryStart(PackageOperation.Install, Editor, At(1)));
        Assert.Equal("working\n", log.Text);
        Assert.Equal(PackageOperation.UpgradeAll, log.Status!.Operation);
    }

    [Fact]
    public void ARejectedRequestPreservesTheLastFinishedRun()
    {
        var log = new OperationLog();
        var run = Start(log);
        log.Append(run, "downloaded\ninstalled\n");
        var (finish, success) = End(log, run, 0, "downloaded\ninstalled\n", 5);
        Assert.True(log.ExpireCard(success.TargetKey, success.FinishedAt!.Value));
        var expected = new OperationOutput(OperationOutputKind.LastLog, success);
        Assert.Equal(expected, log.Output);

        Assert.Null(log.TryStart(PackageOperation.Install, null, At(9)));         // no package
        Assert.Null(log.TryStart(PackageOperation.Upgrade, Editor with { Id = "--all" }, At(9)));  // unsafe id
        Assert.Equal(expected, log.Output);
        Assert.Equal(OperationResult.Succeeded, finish.Result);
    }

    [Fact]
    public void AnAcceptedRunStartsWithAFreshLog()
    {
        var log = new OperationLog();
        var run = Start(log);
        End(log, run, 0, "old output\n", 1);
        Start(log, seconds: 2);
        Assert.Equal("", log.Text);
    }

    [Fact]
    public void RunNumbersIncrease()
    {
        var log = new OperationLog();
        var first = Start(log);
        End(log, first, 0, "", 1);
        Assert.True(Start(log, seconds: 2) > first);
    }

    // MARK: Success

    [Fact]
    public void SuccessKeepsTheEightSecondCardAndThenTheLogStaysReachable()
    {
        var log = new OperationLog();
        var run = Start(log);
        log.Append(run, "downloaded\n");
        var (finish, success) = End(log, run, 0, "downloaded\ninstalled\n", 3);
        Assert.Equal(OperationResult.Succeeded, finish.Result);
        Assert.Equal(TimeSpan.FromSeconds(8), finish.CardDismissalDelay);
        Assert.Null(finish.ErrorMessage);
        Assert.Equal(OperationPhase.Done, success.Phase);
        Assert.Equal(1.0, success.ProgressFraction);
        Assert.Equal(At(3), success.FinishedAt);

        Assert.True(log.ExpireCard(success.TargetKey, success.FinishedAt!.Value));
        Assert.Null(log.Status);
        Assert.Equal("downloaded\ninstalled\n", log.Text);
        Assert.Equal(new OperationOutput(OperationOutputKind.LastLog, success), log.Output);
    }

    [Fact]
    public void TheCompleteOutputReplacesTheStreamedText()
    {
        var log = new OperationLog();
        var run = Start(log);
        log.Append(run, "partial chun");
        End(log, run, 0, "the whole output\n", 1);
        Assert.Equal("the whole output\n", log.Text);
    }

    [Fact]
    public void StreamedOutputMovesTheLiveCard()
    {
        var log = new OperationLog();
        var run = Start(log, PackageOperation.Install, Editor);
        Assert.True(log.Append(run, "Downloading https://example.com/e.exe\n  40%\n"));
        Assert.Equal(OperationPhase.Downloading, log.Status!.Phase);
        Assert.Equal(0.4, log.Status.ProgressFraction!.Value, 6);
        Assert.Equal("Downloading https://example.com/e.exe", log.Status.LastActivity);
    }

    // MARK: Cancel

    [Fact]
    public void CancellationKeepsOutputAndItsNoteAfterExpiry()
    {
        var log = new OperationLog();
        var run = Start(log);
        log.Append(run, "working\n");
        Assert.True(log.RequestCancel(run));
        Assert.Equal("working\n\nCancelled.\n", log.Text);
        var (finish, cancelled) = End(log, run, 1, "working\n", 4);
        Assert.Equal(OperationResult.Cancelled, finish.Result);
        Assert.Equal(TimeSpan.FromSeconds(6), finish.CardDismissalDelay);
        Assert.Equal(OperationPhase.Cancelled, cancelled.Phase);
        Assert.Equal("working\n\nCancelled.\n", log.Text);

        Assert.True(log.ExpireCard(cancelled.TargetKey, cancelled.FinishedAt!.Value));
        Assert.Null(log.Status);
        Assert.Equal("working\n\nCancelled.\n", log.Text);
        Assert.Equal(new OperationOutput(OperationOutputKind.LastLog, cancelled), log.Output);
    }

    [Fact]
    public void ClearRemovesTheArchivedOutput()
    {
        var log = new OperationLog();
        var run = Start(log);
        var (_, status) = End(log, run, 1, "x\n", 1);
        log.ExpireCard(status.TargetKey, status.FinishedAt!.Value);
        log.Clear();
        Assert.Null(log.Output);
        Assert.Equal("", log.Text);
    }

    [Fact]
    public void CancellingNothingOrAStaleRunDoesNothing()
    {
        var log = new OperationLog();
        Assert.False(log.RequestCancel(1));
        var run = Start(log);
        Assert.False(log.RequestCancel(run + 1));
        Assert.Equal("", log.Text);
    }

    [Fact]
    public void AProcessThatFinishedTheJobAfterACancelRequestStillSucceeded()
    {
        var log = new OperationLog();
        var run = Start(log);
        log.RequestCancel(run);
        var (finish, _) = End(log, run, 0, "done\n", 2);
        Assert.Equal(OperationResult.Succeeded, finish.Result);
        Assert.Equal("done\n\nCancelled.\n", log.Text);
    }

    [Fact]
    public void ACancelRequestDoesNotLeakIntoTheNextRun()
    {
        var log = new OperationLog();
        var first = Start(log);
        log.RequestCancel(first);
        End(log, first, 1, "", 1);
        var second = Start(log, seconds: 2);
        var (finish, _) = End(log, second, 1, "error: boom\n", 3);
        Assert.Equal(OperationResult.Failed, finish.Result);
        Assert.Equal("error: boom\n", log.Text);
    }

    // MARK: Failure keeps its explanation

    [Fact]
    public void ADelayedTimerFromAnEarlierRunCannotDismissANewerFailure()
    {
        var log = new OperationLog();
        var first = Start(log);
        var (_, oldSuccess) = End(log, first, 0, "ok\n", 1);
        var oldKey = oldSuccess.TargetKey;
        var oldFinish = oldSuccess.FinishedAt!.Value;

        var second = Start(log, seconds: 2);
        var (finish, failed) = End(log, second, 1, "error: fixture failed\n", 3);
        Assert.False(log.ExpireCard(oldKey, oldFinish));
        Assert.Equal(OperationResult.Failed, finish.Result);
        Assert.Null(finish.CardDismissalDelay);
        Assert.Equal("error: fixture failed", finish.ErrorMessage);
        Assert.Equal("error: fixture failed", failed.LastActivity);
        Assert.Equal(OperationPhase.Failed, failed.Phase);
        Assert.Equal("error: fixture failed\n", log.Text);
        Assert.Equal(new OperationOutput(OperationOutputKind.Status, failed), log.Output);
    }

    [Fact]
    public void AnAdministratorRequestKeepsItsMessageAndHasNoTimer()
    {
        var log = new OperationLog();
        var run = Start(log);
        var (finish, status) = End(log, run, 1, "This installer requires administrator privileges.\n", 1);
        Assert.Equal(OperationResult.NeedsElevation, finish.Result);
        Assert.Null(finish.CardDismissalDelay);
        Assert.Null(finish.ErrorMessage);
        Assert.Equal("This installer requires administrator privileges.", status.LastActivity);
        Assert.Equal(OperationPhase.Failed, status.Phase);
        Assert.Equal(new OperationOutput(OperationOutputKind.Status, status), log.Output);
    }

    [Fact]
    public void ClearDismissesAFailureDiagnostic()
    {
        var log = new OperationLog();
        var run = Start(log);
        End(log, run, 1, "error: nope\n", 1);
        log.Clear();
        Assert.Null(log.Output);
        Assert.Null(log.Status);
        Assert.Equal("", log.Text);
    }

    [Fact]
    public void AFailureWithNoVisibleLinesStillExplainsItself()
    {
        var log = new OperationLog();
        var run = Start(log);
        var (finish, _) = End(log, run, 5, "  ███ 100%\n", 1);
        Assert.Equal(OperationResult.Failed, finish.Result);
        Assert.Equal("███ 100%", finish.ErrorMessage);
    }

    [Fact]
    public void ClearWhileRunningEmptiesTheLogButKeepsTheCard()
    {
        var log = new OperationLog();
        var run = Start(log);
        log.Append(run, "text\n");
        log.Clear();
        Assert.Equal("", log.Text);
        Assert.True(log.IsActive);
        Assert.NotNull(log.Status);
    }

    // MARK: Stale runs

    [Fact]
    public void LateOutputOfAnEndedOrEarlierRunIsIgnored()
    {
        var log = new OperationLog();
        var first = Start(log);
        End(log, first, 0, "one\n", 1);
        Assert.False(log.Append(first, "late\n"));
        var second = Start(log, seconds: 2);
        Assert.False(log.Append(first, "stale\n"));
        Assert.True(log.Append(second, "fresh\n"));
        Assert.Equal("fresh\n", log.Text);
    }

    [Fact]
    public void AStaleOrRepeatedFinishDoesNothing()
    {
        var log = new OperationLog();
        var run = Start(log);
        Assert.Null(log.Finish(run + 1, 0, "x", At(1)));
        Assert.NotNull(log.Finish(run, 0, "x", At(1)));
        Assert.Null(log.Finish(run, 1, "y", At(2)));
        Assert.Equal(OperationResult.Succeeded, log.Status!.Result);
    }

    [Fact]
    public void ExpiringNeedsTheLiveCardOfTheSameRun()
    {
        var log = new OperationLog();
        Assert.False(log.ExpireCard("winget:upgradeAll", At(1)));
        var run = Start(log);
        Assert.False(log.ExpireCard("winget:upgradeAll", At(1)));  // still running
        var (_, status) = End(log, run, 0, "x\n", 1);
        Assert.False(log.ExpireCard("winget:other", status.FinishedAt!.Value));
        Assert.False(log.ExpireCard(status.TargetKey, At(99)));
        Assert.True(log.ExpireCard(status.TargetKey, status.FinishedAt.Value));
        Assert.False(log.ExpireCard(status.TargetKey, status.FinishedAt.Value));
    }

    [Fact]
    public void ACardWithNoOutputLeavesNoLastLog()
    {
        var log = new OperationLog();
        var run = Start(log);
        var (_, status) = End(log, run, 0, "", 1);
        Assert.True(log.ExpireCard(status.TargetKey, status.FinishedAt!.Value));
        Assert.Null(log.Output);
    }

    // MARK: The uninstaller's log

    [Fact]
    public void TheCompletionScreenCanReopenTheRemovalLogWithoutDuplicatingAMatchingLiveCard()
    {
        var log = new OperationLog();
        var run = Start(log, PackageOperation.Uninstall, Editor, fromUninstaller: true);
        var (_, removal) = End(log, run, 0, "removed Editor\n", 1);
        Assert.Null(log.UninstallerLastLog(Editor.Key));
        Assert.Equal(removal, log.UninstallerLastLog(null));
        Assert.Equal(removal, log.UninstallerLastLog("winget:someone.else"));

        log.ExpireCard(removal.TargetKey, removal.FinishedAt!.Value);
        Assert.Equal(removal, log.UninstallerLastLog(Editor.Key));
    }

    [Fact]
    public void TheNextAppUpdateDoesNotBecomeAnUninstallerLog()
    {
        var log = new OperationLog();
        var removal = Start(log, PackageOperation.Uninstall, Editor, fromUninstaller: true);
        End(log, removal, 0, "removed\n", 1);
        var update = Start(log, seconds: 2);
        End(log, update, 0, "updated\n", 3);
        Assert.Null(log.UninstallerLastLog(null));
    }

    [Fact]
    public void ARunningUninstallIsNotAFinishedLog()
    {
        var log = new OperationLog();
        Start(log, PackageOperation.Uninstall, Editor, fromUninstaller: true);
        Assert.Null(log.UninstallerLastLog(null));
    }

    [Fact]
    public void AFailedRemovalIsReopenableEvenWithoutOutput()
    {
        var log = new OperationLog();
        var run = Start(log, PackageOperation.Uninstall, Editor, fromUninstaller: true);
        var (_, failed) = End(log, run, 1, "", 1);
        log.Clear();
        Assert.Null(log.UninstallerLastLog(null));  // Clear removed the card
        var again = Start(log, PackageOperation.Uninstall, Editor, seconds: 2, fromUninstaller: true);
        var (_, second) = End(log, again, 1, "", 3);
        Assert.Equal(second, log.UninstallerLastLog(null));
        Assert.NotEqual(failed, second);
    }

    [Fact]
    public void ASuccessfulRemovalWithNoOutputHasNothingToReopen()
    {
        var log = new OperationLog();
        var run = Start(log, PackageOperation.Uninstall, Editor, fromUninstaller: true);
        End(log, run, 0, "", 1);
        Assert.Null(log.UninstallerLastLog(null));
    }

    // MARK: Retention

    [Fact]
    public void TheLimitIsTwoFiftySixKibibytes() => Assert.Equal(262_144, OperationLog.ByteLimit);

    [Fact]
    public void AnOutputAtTheLimitStaysIntact()
    {
        var exact = new string('x', OperationLog.ByteLimit);
        Assert.Equal(exact, OperationLog.RetainedText(exact));
        Assert.Equal("", OperationLog.RetainedText(null));
        Assert.Equal("short", OperationLog.RetainedText("short"));
    }

    [Fact]
    public void TruncationMarksTheCutAndKeepsCompleteCharacters()
    {
        var oversized = string.Concat(Enumerable.Repeat("\U0001F37A", OperationLog.ByteLimit / 4)) + "end";
        var tail = OperationLog.RetainedText(oversized);
        Assert.True(Encoding.UTF8.GetByteCount(tail) <= OperationLog.ByteLimit);
        Assert.StartsWith("…\n", tail);
        Assert.EndsWith("\U0001F37Aend", tail);
        Assert.DoesNotContain("�", tail);
    }

    [Fact]
    public void TheOmissionMarkCountsTowardsTheLimit()
    {
        var tail = OperationLog.RetainedText(new string('x', OperationLog.ByteLimit + 1));
        Assert.Equal(OperationLog.ByteLimit, Encoding.UTF8.GetByteCount(tail));
        Assert.StartsWith(OperationLog.OmissionMark, tail);
    }

    [Fact]
    public void ACutNeverSplitsATwoOrThreeByteCharacter()
    {
        foreach (var unit in new[] { "é", "€", "日", "\U0001F37A" })
        {
            var text = string.Concat(Enumerable.Repeat(unit, OperationLog.ByteLimit)) + "!";
            var tail = OperationLog.RetainedText(text);
            Assert.DoesNotContain("�", tail);
            Assert.True(Encoding.UTF8.GetByteCount(tail) <= OperationLog.ByteLimit);
            Assert.EndsWith(unit + "!", tail);
        }
    }

    [Fact]
    public void TheManagerRetainsOnlyTheMarkedTailOfAnOversizedProcess()
    {
        var log = new OperationLog();
        var run = Start(log);
        var output = new string('0', OperationLog.ByteLimit + 32) + "\nend\n";
        var (finish, status) = End(log, run, 0, output, 1);
        Assert.Equal(OperationResult.Succeeded, finish.Result);
        Assert.True(log.ExpireCard(status.TargetKey, status.FinishedAt!.Value));
        Assert.Equal(OperationLog.ByteLimit, Encoding.UTF8.GetByteCount(log.Text));
        Assert.StartsWith("…\n", log.Text);
        Assert.EndsWith("\nend\n", log.Text);
        Assert.NotNull(log.Output);
    }

    [Fact]
    public void StreamingPastTheLimitKeepsTheTail()
    {
        var log = new OperationLog();
        var run = Start(log);
        var chunk = new string('a', 200_000);
        log.Append(run, chunk);
        log.Append(run, chunk);
        log.Append(run, "last line\n");
        Assert.True(Encoding.UTF8.GetByteCount(log.Text) <= OperationLog.ByteLimit);
        Assert.StartsWith("…\n", log.Text);
        Assert.EndsWith("last line\n", log.Text);
    }

    [Fact]
    public void ALongFailureReasonIsRetained()
    {
        var log = new OperationLog();
        var run = Start(log);
        var (finish, _) = End(log, run, 1, new string('x', OperationLog.ByteLimit + 500), 1);
        Assert.True(Encoding.UTF8.GetByteCount(finish.ErrorMessage!) <= OperationLog.ByteLimit);
    }
}
