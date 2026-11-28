// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the operation checks in upstream Tests/RepositoryFeatureTests.swift (command arguments, HomebrewProgressParser: progress,
// phase, activity, visible error) and Tests/UpdateFeatureTests.swift (upgradeCasks rejecting unsafe tokens) for winget: argument
// lists instead of brew shell commands, winget's own progress bars and sentences, and the one-operation-at-a-time gate.
using Notchly.Core.Packages;
using Xunit;

namespace Notchly.Core.Tests;

public class PackageOperationTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static readonly PackageEntry Git = new("Git.Git", "Git", InstalledVersion: "2.40.0");
    private static readonly PackageEntry Store = new("9NBLGGH4NNS1", "Store App", Source: PackageSource.MsStore);

    // MARK: Operation facts

    [Theory]
    [InlineData(PackageOperation.Install, "install", false, true)]
    [InlineData(PackageOperation.Uninstall, "uninstall", true, true)]
    [InlineData(PackageOperation.Upgrade, "upgrade", false, true)]
    [InlineData(PackageOperation.UpgradeAll, "upgradeAll", false, false)]
    [InlineData(PackageOperation.RefreshSources, "refreshSources", false, false)]
    public void OperationFacts(PackageOperation operation, string raw, bool clearsSelection, bool needsPackage)
    {
        Assert.Equal(raw, operation.Raw());
        Assert.Equal(clearsSelection, operation.ClearsSelectionOnSuccess());
        Assert.Equal(needsPackage, operation.NeedsPackage());
    }

    [Fact]
    public void PhasesRunInOrderFromQueuedToCancelled() =>
        Assert.Equal(
            [OperationPhase.Queued, OperationPhase.Downloading, OperationPhase.Installing, OperationPhase.Finishing,
             OperationPhase.Done, OperationPhase.Failed, OperationPhase.Cancelled],
            Enum.GetValues<OperationPhase>());

    // MARK: Status

    [Fact]
    public void ANewStatusIsQueuedAndRunning()
    {
        var status = new OperationStatus { Operation = PackageOperation.Install, Package = Git, StartedAt = T0 };
        Assert.Equal(OperationPhase.Queued, status.Phase);
        Assert.Equal(OperationResult.Running, status.Result);
        Assert.True(status.IsActive);
        Assert.Null(status.ProgressFraction);
        Assert.Null(status.FinishedAt);
        Assert.False(status.FromUninstaller);
    }

    [Fact]
    public void AFinishedStatusIsNotActive()
    {
        var status = new OperationStatus { Operation = PackageOperation.Install, StartedAt = T0, Result = OperationResult.Failed };
        Assert.False(status.IsActive);
    }

    [Fact]
    public void TheTargetIsThePackageOrTheOperation()
    {
        Assert.Equal("winget:git.git", new OperationStatus { Operation = PackageOperation.Upgrade, Package = Git, StartedAt = T0 }.TargetKey);
        Assert.Equal("winget:upgradeAll", new OperationStatus { Operation = PackageOperation.UpgradeAll, StartedAt = T0 }.TargetKey);
        Assert.Equal("winget:refreshSources", new OperationStatus { Operation = PackageOperation.RefreshSources, StartedAt = T0 }.TargetKey);
    }

    // MARK: Gate

    [Theory]
    [InlineData(PackageOperation.Install)]
    [InlineData(PackageOperation.Uninstall)]
    [InlineData(PackageOperation.Upgrade)]
    [InlineData(PackageOperation.UpgradeAll)]
    [InlineData(PackageOperation.RefreshSources)]
    public void OnlyOneOperationRunsAtATime(PackageOperation operation) =>
        Assert.Equal(GateDecision.Busy, OperationGate.Evaluate(true, operation, Git));

    [Theory]
    [InlineData(PackageOperation.Install)]
    [InlineData(PackageOperation.Uninstall)]
    [InlineData(PackageOperation.Upgrade)]
    public void APackageOperationNeedsItsPackage(PackageOperation operation)
    {
        Assert.Equal(GateDecision.MissingPackage, OperationGate.Evaluate(false, operation, null));
        Assert.Equal(GateDecision.Allowed, OperationGate.Evaluate(false, operation, Git));
        Assert.Equal(GateDecision.Allowed, OperationGate.Evaluate(false, operation, Store));
    }

    [Theory]
    [InlineData(PackageOperation.UpgradeAll)]
    [InlineData(PackageOperation.RefreshSources)]
    public void WholeCatalogOperationsNeedNoPackage(PackageOperation operation)
    {
        Assert.Equal(GateDecision.Allowed, OperationGate.Evaluate(false, operation, null));
        Assert.Equal(GateDecision.Allowed, OperationGate.Evaluate(false, operation, Git));
    }

    [Theory]
    [InlineData("--all")]
    [InlineData("a b")]
    [InlineData("../x")]
    [InlineData("")]
    public void AnUnsafeIdNeverStarts(string id) =>
        Assert.Equal(GateDecision.InvalidPackageId, OperationGate.Evaluate(false, PackageOperation.Uninstall, Git with { Id = id }));

    [Fact]
    public void BusyWinsOverEverythingElse() =>
        Assert.Equal(GateDecision.Busy, OperationGate.Evaluate(true, PackageOperation.Install, null));

    // MARK: Card dismissal

    [Theory]
    [InlineData(OperationResult.Succeeded, 8)]
    [InlineData(OperationResult.Cancelled, 6)]
    public void SuccessAndCancelDismissTheirCard(OperationResult result, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), CompletedOperationCleanup.CardDismissalDelay(result));

    [Theory]
    [InlineData(OperationResult.Running)]
    [InlineData(OperationResult.Failed)]
    [InlineData(OperationResult.NeedsElevation)]
    public void AFailureKeepsItsReasonVisible(OperationResult result) =>
        Assert.Null(CompletedOperationCleanup.CardDismissalDelay(result));

    // MARK: Commands

    private static void AssertArguments(PackageCommand? command, params string[] expected)
    {
        Assert.NotNull(command);
        Assert.Equal("winget", command.Executable);
        Assert.Equal(expected, command.Arguments);
    }

    [Fact]
    public void InstallNamesTheExactIdAndItsSource() =>
        AssertArguments(PackageCommands.Install(Git), "install", "--id", "Git.Git", "--exact", "--source", "winget",
            "--accept-package-agreements", "--silent", "--accept-source-agreements", "--disable-interactivity");

    [Fact]
    public void UninstallNeverForcesOrPurges()
    {
        var command = PackageCommands.Uninstall(Git);
        AssertArguments(command, "uninstall", "--id", "Git.Git", "--exact", "--source", "winget", "--silent",
            "--accept-source-agreements", "--disable-interactivity");
        Assert.DoesNotContain("--force", command!.Arguments);
        Assert.DoesNotContain("--purge", command.Arguments);
    }

    [Fact]
    public void UpgradeTakesTheEntrysOwnSource() =>
        AssertArguments(PackageCommands.Upgrade(Store), "upgrade", "--id", "9NBLGGH4NNS1", "--exact", "--source", "msstore",
            "--accept-package-agreements", "--silent", "--accept-source-agreements", "--disable-interactivity");

    [Fact]
    public void UpgradeAllUpgradesEverythingOutdated() =>
        AssertArguments(PackageCommands.UpgradeAll(), "upgrade", "--all", "--accept-package-agreements", "--silent",
            "--accept-source-agreements", "--disable-interactivity");

    [Fact]
    public void RefreshSourcesUpdatesTheCatalogs() =>
        AssertArguments(PackageCommands.RefreshSources(), "source", "update", "--accept-source-agreements", "--disable-interactivity");

    [Fact]
    public void ListingsAreReadOnly()
    {
        AssertArguments(PackageCommands.Installed(), "list", "--accept-source-agreements", "--disable-interactivity");
        AssertArguments(PackageCommands.Outdated(), "upgrade", "--accept-source-agreements", "--disable-interactivity");
    }

    [Fact]
    public void SearchPassesTheQueryAsOneArgument()
    {
        AssertArguments(PackageCommands.Search("visual studio"), "search", "--query", "visual studio",
            "--accept-source-agreements", "--disable-interactivity");
        AssertArguments(PackageCommands.Search("  jq ", PackageSource.Winget), "search", "--query", "jq", "--source", "winget",
            "--accept-source-agreements", "--disable-interactivity");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("--help")]
    [InlineData("-x")]
    public void AnEmptyOrOptionLikeQueryRunsNothing(string? query) => Assert.Null(PackageCommands.Search(query));

    [Fact]
    public void UnsafeIdsProduceNoCommand()
    {
        var bad = Git with { Id = "--all" };
        Assert.Null(PackageCommands.Install(bad));
        Assert.Null(PackageCommands.Uninstall(bad));
        Assert.Null(PackageCommands.Upgrade(bad));
        Assert.Null(PackageCommands.For(PackageOperation.Upgrade, bad));
    }

    [Fact]
    public void UpgradeManyBuildsOneCommandPerValidIdInOrder()
    {
        var commands = PackageCommands.UpgradeMany(["A.One", "; rm -rf /", "B.Two", "-x", "", "C.Three"]);
        Assert.Equal(["A.One", "B.Two", "C.Three"], commands.Select(command => command.Arguments[2]).ToList());
        Assert.All(commands, command => Assert.Equal("upgrade", command.Arguments[0]));
    }

    [Fact]
    public void UpgradeManyWithNothingValidStartsNothing()
    {
        Assert.Empty(PackageCommands.UpgradeMany([]));
        Assert.Empty(PackageCommands.UpgradeMany(["; rm -rf /", ""]));
    }

    [Fact]
    public void UpgradeManyHonoursTheSource() =>
        Assert.Contains("msstore", PackageCommands.UpgradeMany(["9ABC"], PackageSource.MsStore).Single().Arguments);

    [Fact]
    public void ForPicksTheCommandOfTheOperation()
    {
        Assert.Equal(PackageCommands.Install(Git), PackageCommands.For(PackageOperation.Install, Git));
        Assert.Equal(PackageCommands.Uninstall(Git), PackageCommands.For(PackageOperation.Uninstall, Git));
        Assert.Equal(PackageCommands.UpgradeAll(), PackageCommands.For(PackageOperation.UpgradeAll, null));
        Assert.Equal(PackageCommands.RefreshSources(), PackageCommands.For(PackageOperation.RefreshSources, null));
        Assert.Null(PackageCommands.For(PackageOperation.Install, null));
    }

    [Fact]
    public void CommandsCompareByTheirArguments()
    {
        Assert.Equal(PackageCommands.Install(Git), PackageCommands.Install(Git with { Name = "Other name" }));
        Assert.NotEqual(PackageCommands.Install(Git), PackageCommands.Uninstall(Git));
        Assert.Equal(PackageCommands.Install(Git)!.GetHashCode(), PackageCommands.Install(Git)!.GetHashCode());
    }

    [Fact]
    public void DisplayQuotesOnlyArgumentsWithSpaces() =>
        Assert.Equal("winget search --query \"visual studio\" --accept-source-agreements --disable-interactivity",
            PackageCommands.Display(PackageCommands.Search("visual studio")!));

    // MARK: Progress

    [Theory]
    [InlineData("######## 42.5%", 0.425)]
    [InlineData("  ████▒▒▒  45%", 0.45)]
    [InlineData("100%", 1.0)]
    [InlineData("0%", 0.0)]
    [InlineData("  12.5 MB / 50.0 MB", 0.25)]
    [InlineData("██████  512 KB / 1 MB", 0.5)]
    [InlineData("1.5 GB / 3 GB", 0.5)]
    [InlineData("250%", 1.0)]
    public void ProgressIsReadFromWingetsBar(string output, double expected) =>
        Assert.Equal(expected, OperationOutputParser.ProgressFraction(output)!.Value, 6);

    [Fact]
    public void TheLatestProgressInTheTextWins()
    {
        Assert.Equal(0.9, OperationOutputParser.ProgressFraction("10%\r40%\r90%")!.Value, 6);
        Assert.Equal(0.75, OperationOutputParser.ProgressFraction("10% done\n30.0 MB / 40.0 MB")!.Value, 6);
        Assert.Equal(0.5, OperationOutputParser.ProgressFraction("30.0 MB / 40.0 MB\n50%")!.Value, 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Found Git [Git.Git] Version 2.43.0")]
    [InlineData("0 MB / 0 MB")]
    public void NoProgressIsNull(string? output) => Assert.Null(OperationOutputParser.ProgressFraction(output));

    [Fact]
    public void ProgressIgnoresColourCodes() =>
        Assert.Equal(0.3, OperationOutputParser.ProgressFraction("\u001B[32m30%\u001B[0m")!.Value, 6);

    // MARK: Phases

    [Theory]
    [InlineData("Downloading https://example.com/file.exe", PackageOperation.Install, OperationPhase.Downloading)]
    [InlineData("Successfully verified installer hash", PackageOperation.Install, OperationPhase.Downloading)]
    [InlineData("Starting package install...", PackageOperation.Install, OperationPhase.Installing)]
    [InlineData("Starting package uninstall...", PackageOperation.Uninstall, OperationPhase.Installing)]
    [InlineData("Installing Git", PackageOperation.Install, OperationPhase.Installing)]
    [InlineData("Upgrading Git", PackageOperation.Upgrade, OperationPhase.Installing)]
    [InlineData("Found Git [Git.Git] Version 2.43.0", PackageOperation.Uninstall, OperationPhase.Installing)]
    [InlineData("Successfully installed", PackageOperation.Install, OperationPhase.Finishing)]
    [InlineData("Successfully uninstalled", PackageOperation.Uninstall, OperationPhase.Finishing)]
    [InlineData("No available upgrade found.", PackageOperation.Upgrade, OperationPhase.Finishing)]
    [InlineData("Updating all sources...", PackageOperation.RefreshSources, OperationPhase.Installing)]
    [InlineData("Updating source: winget...\nDone", PackageOperation.RefreshSources, OperationPhase.Finishing)]
    public void PhasesComeFromWingetsSentences(string output, PackageOperation operation, OperationPhase expected) =>
        Assert.Equal(expected, OperationOutputParser.PhaseIn(output, operation));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Found Git [Git.Git] Version 2.43.0")]
    [InlineData("This application is licensed to you by its owner.")]
    public void NothingTellingMeansNoPhase(string? output) =>
        Assert.Null(OperationOutputParser.PhaseIn(output, PackageOperation.Install));

    [Fact]
    public void LaterStagesWinWhenAChunkHoldsSeveral() =>
        Assert.Equal(OperationPhase.Finishing,
            OperationOutputParser.PhaseIn("Downloading x\nStarting package install...\nSuccessfully installed", PackageOperation.Install));

    // MARK: Activity and errors

    [Fact]
    public void ActivityIsTheLastMeaningfulLineWithoutColour() =>
        Assert.Equal("Moving App 'Sample.app'", OperationOutputParser.Activity("\u001B[32mMoving App 'Sample.app'\u001B[0m"));

    [Fact]
    public void ActivitySkipsBarsSpinnersAndCommandEchoes() =>
        Assert.Equal("Starting package install...",
            OperationOutputParser.Activity("Starting package install...\n  ████▒▒  45%\n   -\n   \\\n$ winget install x\n  12.5 MB / 50.0 MB\r\n"));

    [Fact]
    public void ActivityOfOnlyProgressIsNull()
    {
        Assert.Null(OperationOutputParser.Activity("  ████▒▒  45%\n   |\n"));
        Assert.Null(OperationOutputParser.Activity(""));
        Assert.Null(OperationOutputParser.Activity(null));
    }

    [Fact]
    public void ASentenceThatMentionsSizesIsStillActivity() =>
        Assert.Equal("Downloading 12.5 MB / 50.0 MB installer", OperationOutputParser.Activity("Downloading 12.5 MB / 50.0 MB installer"));

    [Fact]
    public void VisibleErrorHidesCommandLines() =>
        Assert.Equal("Error: Package failed", OperationOutputParser.VisibleError("$ winget install x\nError: Package failed"));

    [Fact]
    public void VisibleErrorKeepsTheLastThreeLines() =>
        Assert.Equal("two\nthree\nfour", OperationOutputParser.VisibleError("one\ntwo\nthree\nfour\n  ███ 100%\n"));

    [Fact]
    public void VisibleErrorOfNothingIsEmpty() => Assert.Equal("", OperationOutputParser.VisibleError("  \n$ x\n"));

    // MARK: Elevation

    [Theory]
    [InlineData("This installer requires administrator privileges.")]
    [InlineData("Please run as administrator and try again")]
    [InlineData("The operation requires elevation")]
    [InlineData("Installer failed: User Account Control denied")]
    [InlineData("ERROR: must be elevated")]
    public void AdministratorMessagesAreRecognised(string output) => Assert.True(OperationOutputParser.NeedsElevation(output));

    [Theory]
    [InlineData("No installed package found matching input criteria.")]
    [InlineData("Installer failed with exit code: 1603")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherErrorsAreNotElevation(string? output) => Assert.False(OperationOutputParser.NeedsElevation(output));

    // MARK: Applying a chunk

    private static OperationStatus Running(PackageOperation operation) =>
        new() { Operation = operation, Package = operation.NeedsPackage() ? Git : null, StartedAt = T0 };

    [Fact]
    public void AChunkMovesThePhaseProgressAndActivity()
    {
        var status = OperationOutputParser.Apply(Running(PackageOperation.Install), "Downloading x\n  30%\n");
        Assert.Equal(OperationPhase.Downloading, status.Phase);
        Assert.Equal(0.3, status.ProgressFraction!.Value, 6);
        Assert.Equal("Downloading x", status.LastActivity);
    }

    [Fact]
    public void ASinglePackageOperationNeverGoesBackAPhase()
    {
        var status = OperationOutputParser.Apply(Running(PackageOperation.Install), "Starting package install...");
        Assert.Equal(OperationPhase.Installing, status.Phase);
        status = OperationOutputParser.Apply(status, "Downloading again");
        Assert.Equal(OperationPhase.Installing, status.Phase);
        Assert.Equal("Downloading again", status.LastActivity);
    }

    [Fact]
    public void ABatchStartsOverForEachPackage()
    {
        var status = OperationOutputParser.Apply(Running(PackageOperation.UpgradeAll), "Starting package install...");
        status = OperationOutputParser.Apply(status, "Downloading the next one");
        Assert.Equal(OperationPhase.Downloading, status.Phase);
    }

    [Fact]
    public void AChunkWithNothingToSayChangesNothing()
    {
        var before = Running(PackageOperation.Install);
        Assert.Equal(before, OperationOutputParser.Apply(before, "  ████\n"));
    }

    [Fact]
    public void AFinishedStatusIgnoresLateOutput()
    {
        var done = Running(PackageOperation.Install) with { Result = OperationResult.Succeeded, Phase = OperationPhase.Done, ProgressFraction = 1 };
        Assert.Equal(done, OperationOutputParser.Apply(done, "Downloading x\n10%"));
    }

    [Fact]
    public void ProgressNeverLeavesTheUnitRange()
    {
        var status = OperationOutputParser.Apply(Running(PackageOperation.Install), "999%");
        Assert.Equal(1.0, status.ProgressFraction!.Value);
    }

    [Fact]
    public void ALongActivityLineIsRetainedWithinTheLimit()
    {
        var status = OperationOutputParser.Apply(Running(PackageOperation.Install), new string('x', OperationLog.ByteLimit + 100));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(status.LastActivity!) <= OperationLog.ByteLimit);
    }
}
