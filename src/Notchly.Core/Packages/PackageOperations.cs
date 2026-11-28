// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the operation half of upstream Sources/Vorssaint/Services/Homebrew/HomebrewSupport.swift: HomebrewOperation.Action,
// HomebrewOperationPhase, HomebrewOperationResult, HomebrewOperationStatus, HomebrewCompletedOperationCleanup and the argument
// building of HomebrewCommandBuilder, plus the "one operation at a time" guard that HomebrewManager.perform applies.
// Windows changes: the actions are PackageOperation (Install, Uninstall, Upgrade, UpgradeAll, RefreshSources: updateHomebrew became
// "winget source update"); the phases are Queued, Downloading, Installing, Finishing, Done, Failed and Cancelled (upstream preparing,
// downloading, installing/uninstalling/upgrading, finalizing, refreshing; "Installing" is the working phase of every operation, the
// view words it per operation); needsTerminal became NeedsElevation (the installer wants administrator rights, which a terminal
// cannot give either); the commands are winget argument lists, never a shell string, so there is no quoting and no tap trust step.
// The card timings (8 s after success, 6 s after cancel, none after a failure) and the 256 KiB log limit are upstream's.
using System.Text;
using Notchly.Core.Capture;

namespace Notchly.Core.Packages;

/// <summary>What the package manager is asked to do. One runs at a time.</summary>
public enum PackageOperation { Install, Uninstall, Upgrade, UpgradeAll, RefreshSources }

/// <summary>Facts about each <see cref="PackageOperation"/>.</summary>
public static class PackageOperations
{
    /// <summary>The stored name: "install", "uninstall", "upgrade", "upgradeAll" or "refreshSources".</summary>
    public static string Raw(this PackageOperation operation) => EnumRaw.Of(operation);

    /// <summary>An uninstall removes the selected package, so the selection goes with it on success (upstream clearsSelectionOnSuccess).</summary>
    public static bool ClearsSelectionOnSuccess(this PackageOperation operation) => operation == PackageOperation.Uninstall;

    /// <summary>Install, Uninstall and Upgrade act on one package; UpgradeAll and RefreshSources act on none.</summary>
    public static bool NeedsPackage(this PackageOperation operation) =>
        operation is PackageOperation.Install or PackageOperation.Uninstall or PackageOperation.Upgrade;
}

/// <summary>How far a running operation has got.</summary>
public enum OperationPhase { Queued, Downloading, Installing, Finishing, Done, Failed, Cancelled }

/// <summary>How an operation ended, or Running while it has not.</summary>
public enum OperationResult { Running, Succeeded, Failed, Cancelled, NeedsElevation }

/// <summary>The card shown for an operation, live or finished.</summary>
public sealed record OperationStatus
{
    /// <summary>What was asked.</summary>
    public required PackageOperation Operation { get; init; }

    /// <summary>The package it acts on; null for UpgradeAll and RefreshSources.</summary>
    public PackageEntry? Package { get; init; }

    /// <summary>The current phase.</summary>
    public OperationPhase Phase { get; init; } = OperationPhase.Queued;

    /// <summary>Running until the process ends.</summary>
    public OperationResult Result { get; init; } = OperationResult.Running;

    /// <summary>0 to 1 when the output reported it, else null (an indeterminate bar). Always 1 after a success.</summary>
    public double? ProgressFraction { get; init; }

    /// <summary>When the operation was accepted.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When it ended; null while running.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>The last meaningful output line, or after a failure the reason.</summary>
    public string? LastActivity { get; init; }

    /// <summary>Started from the uninstaller, whose completion screen can reopen the log.</summary>
    public bool FromUninstaller { get; init; }

    /// <summary>Whether the operation is still running.</summary>
    public bool IsActive => Result == OperationResult.Running;

    /// <summary>What the card is about: the package, or the operation itself when there is none (upstream targetID).</summary>
    public string TargetKey => Package?.Key ?? $"winget:{Operation.Raw()}";
}

/// <summary>Why an operation was or was not accepted.</summary>
public enum GateDecision { Allowed, Busy, MissingPackage, InvalidPackageId }

/// <summary>The checks HomebrewManager.perform makes before it starts anything.</summary>
public static class OperationGate
{
    /// <summary>
    /// One operation runs at a time (Busy otherwise), an operation on one package needs that package (MissingPackage) and its id must
    /// be safe to hand to the command line (InvalidPackageId).
    /// </summary>
    public static GateDecision Evaluate(bool operationActive, PackageOperation operation, PackageEntry? package)
    {
        if (operationActive) return GateDecision.Busy;
        if (!operation.NeedsPackage()) return GateDecision.Allowed;
        if (package is null) return GateDecision.MissingPackage;
        return PackageIds.IsValid(package.Id) ? GateDecision.Allowed : GateDecision.InvalidPackageId;
    }
}

/// <summary>When a finished operation's card dismisses itself (upstream HomebrewCompletedOperationCleanup).</summary>
public static class CompletedOperationCleanup
{
    /// <summary>
    /// Success dismisses after 8 seconds, cancel after 6, and a failure or an elevation request never does: its reason (and the
    /// elevation hint) stay until the next operation or an explicit Clear. Running has no delay either. The log outlives every card.
    /// </summary>
    public static TimeSpan? CardDismissalDelay(OperationResult result) => result switch
    {
        OperationResult.Succeeded => TimeSpan.FromSeconds(8),
        OperationResult.Cancelled => TimeSpan.FromSeconds(6),
        _ => null,
    };
}

/// <summary>An executable and its arguments, never a shell line.</summary>
public sealed record PackageCommand(string Executable, IReadOnlyList<string> Arguments)
{
    /// <summary>Two commands are equal when the executable and every argument match, in order.</summary>
    public bool Equals(PackageCommand? other) =>
        other is not null && Executable == other.Executable && Arguments.SequenceEqual(other.Arguments);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Executable);
        foreach (var argument in Arguments) hash.Add(argument);
        return hash.ToHashCode();
    }
}

/// <summary>The winget commands the manager runs. Ids that fail <see cref="PackageIds.IsValid"/> produce no command.</summary>
public static class PackageCommands
{
    /// <summary>The program every command runs.</summary>
    public const string Executable = "winget";

    private static readonly string[] SourceAgreements = ["--accept-source-agreements", "--disable-interactivity"];

    private static PackageCommand Build(IEnumerable<string> arguments) => new(Executable, [.. arguments]);

    private static PackageCommand? ForPackage(string verb, PackageEntry package, bool packageAgreements, bool silent)
    {
        if (!PackageIds.IsValid(package.Id)) return null;
        List<string> arguments = [verb, "--id", package.Id, "--exact", "--source", package.Source.Raw()];
        if (packageAgreements) arguments.Add("--accept-package-agreements");
        if (silent) arguments.Add("--silent");
        arguments.AddRange(SourceAgreements);
        return Build(arguments);
    }

    /// <summary>"winget list": every installed program winget can see, managed or not.</summary>
    public static PackageCommand Installed() => Build(["list", .. SourceAgreements]);

    /// <summary>"winget upgrade": what has an update pending (read only, no upgrade runs).</summary>
    public static PackageCommand Outdated() => Build(["upgrade", .. SourceAgreements]);

    /// <summary>A search; null for a blank query or one that would read as an option.</summary>
    public static PackageCommand? Search(string? query, PackageSource? source = null)
    {
        var text = (query ?? "").Trim();
        if (text.Length == 0 || text.StartsWith('-')) return null;
        List<string> arguments = ["search", "--query", text];
        if (source is { } only) arguments.AddRange(["--source", only.Raw()]);
        arguments.AddRange(SourceAgreements);
        return Build(arguments);
    }

    /// <summary>Installs exactly this id from its own source.</summary>
    public static PackageCommand? Install(PackageEntry package) => ForPackage("install", package, packageAgreements: true, silent: true);

    /// <summary>Removes exactly this id; no force, no purge.</summary>
    public static PackageCommand? Uninstall(PackageEntry package) => ForPackage("uninstall", package, packageAgreements: false, silent: true);

    /// <summary>Upgrades exactly this id.</summary>
    public static PackageCommand? Upgrade(PackageEntry package) => ForPackage("upgrade", package, packageAgreements: true, silent: true);

    /// <summary>"winget upgrade --all".</summary>
    public static PackageCommand UpgradeAll() =>
        Build(["upgrade", "--all", "--accept-package-agreements", "--silent", .. SourceAgreements]);

    /// <summary>
    /// One upgrade per valid id, in the order given (winget takes one --id per run), for the update list's "update selected". Invalid
    /// ids are left out; with none valid the list is empty and nothing should start.
    /// </summary>
    public static IReadOnlyList<PackageCommand> UpgradeMany(IEnumerable<string> ids, PackageSource source = PackageSource.Winget)
    {
        List<PackageCommand> commands = [];
        foreach (var id in ids)
        {
            if (!PackageIds.IsValid(id)) continue;
            if (ForPackage("upgrade", new PackageEntry(id, id, Source: source), packageAgreements: true, silent: true) is { } command)
            {
                commands.Add(command);
            }
        }
        return commands;
    }

    /// <summary>"winget source update": refresh the package catalogs.</summary>
    public static PackageCommand RefreshSources() => Build(["source", "update", .. SourceAgreements]);

    /// <summary>The command for an operation, or null when its package is missing or its id unsafe.</summary>
    public static PackageCommand? For(PackageOperation operation, PackageEntry? package) => operation switch
    {
        PackageOperation.Install => package is null ? null : Install(package),
        PackageOperation.Uninstall => package is null ? null : Uninstall(package),
        PackageOperation.Upgrade => package is null ? null : Upgrade(package),
        PackageOperation.UpgradeAll => UpgradeAll(),
        _ => RefreshSources(),
    };

    /// <summary>The command as one display line, quoting arguments that hold a space (for the log's header, never for running).</summary>
    public static string Display(PackageCommand command)
    {
        var builder = new StringBuilder(command.Executable);
        foreach (var argument in command.Arguments)
        {
            builder.Append(' ');
            builder.Append(argument.Contains(' ') ? $"\"{argument}\"" : argument);
        }
        return builder.ToString();
    }
}
