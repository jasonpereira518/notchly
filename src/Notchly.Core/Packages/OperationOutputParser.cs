// SPDX-License-Identifier: GPL-3.0-or-later
// Port of HomebrewProgressParser and HomebrewCommandBuilder.needsTerminalFallback from upstream
// Sources/Vorssaint/Services/Homebrew/HomebrewSupport.swift, reading winget output instead of brew output.
// Windows changes: winget draws its progress as a bar of block characters followed by "NN%" or by "12.3 MB / 40.0 MB" (and a
// spinner of - \ | / while it waits), so the progress fraction reads either form (the latest one in the text wins) and those
// characters count as progress symbols; phases come from winget's own sentences ("Downloading", "Starting package install...",
// "Successfully installed"); a single-package operation never moves backwards through the phases (upstream could flip back, winget
// prints a long output per run); needsTerminalFallback became NeedsElevation, matching the phrases winget and installers use when
// they need administrator rights. Percentages are clamped to 0..1 as upstream does.
using System.Globalization;
using System.Text.RegularExpressions;

namespace Notchly.Core.Packages;

/// <summary>Turns winget's output into phases, progress, activity and failure reasons.</summary>
public static partial class OperationOutputParser
{
    [GeneratedRegex(@"([0-9]{1,3}(?:\.[0-9]+)?)\s*%")]
    private static partial Regex PercentPattern();

    [GeneratedRegex(@"([0-9]+(?:\.[0-9]+)?)\s*(B|KB|MB|GB|TB)\s*/\s*([0-9]+(?:\.[0-9]+)?)\s*(B|KB|MB|GB|TB)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SizePattern();

    [GeneratedRegex("\u001B\\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex AnsiPattern();

    private const string ProgressSymbols = "#=-> .:%0123456789█▉▊▋▌▍▎▏░▒▓■□|/\\";

    /// <summary>Output with colour and cursor sequences removed.</summary>
    public static string StripAnsi(string? value) => AnsiPattern().Replace(value ?? "", "");

    /// <summary>
    /// The latest progress in the text as 0 to 1, from a percentage ("######## 42.5%") or a size pair ("12.5 MB / 50.0 MB"), whichever
    /// comes last; null when there is none. A size pair with no total is ignored.
    /// </summary>
    public static double? ProgressFraction(string? output)
    {
        var text = StripAnsi(output);
        double? latest = null;
        var latestIndex = -1;
        foreach (Match match in PercentPattern().Matches(text))
        {
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) continue;
            if (match.Index >= latestIndex)
            {
                latest = Math.Min(Math.Max(value / 100, 0), 1);
                latestIndex = match.Index;
            }
        }
        foreach (Match match in SizePattern().Matches(text))
        {
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var done)) continue;
            if (!double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var total)) continue;
            var scaledDone = done * UnitScale(match.Groups[2].Value);
            var scaledTotal = total * UnitScale(match.Groups[4].Value);
            if (scaledTotal <= 0) continue;
            if (match.Index >= latestIndex)
            {
                latest = Math.Min(Math.Max(scaledDone / scaledTotal, 0), 1);
                latestIndex = match.Index;
            }
        }
        return latest;
    }

    private static double UnitScale(string unit) => unit.ToUpperInvariant() switch
    {
        "KB" => 1024d,
        "MB" => 1024d * 1024,
        "GB" => 1024d * 1024 * 1024,
        "TB" => 1024d * 1024 * 1024 * 1024,
        _ => 1d,
    };

    /// <summary>
    /// The phase the text says the operation is in, or null when it says nothing. Finishing sentences win over installing ones, which
    /// win over downloading ones, because later stages print after earlier ones. For a source refresh any "updating" is the working
    /// phase and a "Done" line is finishing.
    /// </summary>
    public static OperationPhase? PhaseIn(string? output, PackageOperation operation)
    {
        var lower = StripAnsi(output).ToLowerInvariant();
        if (operation == PackageOperation.RefreshSources)
        {
            if (lower.Split('\n', '\r').Any(line => line.Trim() is "done" or "done."))
            {
                return OperationPhase.Finishing;
            }
            return lower.Contains("updating", StringComparison.Ordinal) ? OperationPhase.Installing : null;
        }
        if (ContainsAny(lower, "successfully installed", "successfully uninstalled", "successfully upgraded",
                "no available upgrade found", "no newer package versions", "cleaning up", "cleanup"))
        {
            return OperationPhase.Finishing;
        }
        if (ContainsAny(lower, "starting package install", "starting package uninstall", "installing", "uninstalling",
                "upgrading", "running installer", "installer is running"))
        {
            return OperationPhase.Installing;
        }
        if (ContainsAny(lower, "downloading", "downloaded", "verifying installer hash", "successfully verified"))
        {
            return OperationPhase.Downloading;
        }
        // Uninstalls never download, so the first line naming the package is already the working phase.
        if (operation == PackageOperation.Uninstall && lower.Contains("found ", StringComparison.Ordinal))
        {
            return OperationPhase.Installing;
        }
        return null;
    }

    private static bool ContainsAny(string text, params string[] needles) =>
        needles.Any(needle => text.Contains(needle, StringComparison.Ordinal));

    /// <summary>The last meaningful line: not blank, not a "$ command" echo, not a progress bar or spinner.</summary>
    public static string? Activity(string? output) =>
        Lines(output).LastOrDefault(IsMeaningful);

    /// <summary>The last three meaningful lines, joined with newlines: what a failed run says went wrong.</summary>
    public static string VisibleError(string? output) =>
        string.Join("\n", Lines(output).Where(IsMeaningful).TakeLast(3));

    /// <summary>
    /// Whether the output asks for administrator rights ("run as administrator", "requires administrator", "elevation"...). The
    /// operation then ends as NeedsElevation so the card can say so instead of showing a bare failure.
    /// </summary>
    public static bool NeedsElevation(string? output)
    {
        var lower = StripAnsi(output).ToLowerInvariant();
        return ContainsAny(lower, "administrator privileges", "run as administrator", "requires administrator",
            "as an administrator", "elevated", "elevation", "user account control");
    }

    /// <summary>
    /// Moves a running status along with a chunk of output: a later phase when the chunk names one (never an earlier one for a
    /// single-package operation), the latest progress, and the last activity line. A finished status is returned unchanged.
    /// </summary>
    public static OperationStatus Apply(OperationStatus status, string chunk)
    {
        if (!status.IsActive) return status;
        var updated = status;
        if (PhaseIn(chunk, status.Operation) is { } phase && AllowsPhase(status, phase)) updated = updated with { Phase = phase };
        if (ProgressFraction(chunk) is { } progress) updated = updated with { ProgressFraction = progress };
        if (Activity(chunk) is { } activity) updated = updated with { LastActivity = OperationLog.RetainedText(activity) };
        return updated;
    }

    private static bool AllowsPhase(OperationStatus status, OperationPhase phase)
    {
        // A batch downloads and installs once per package, and a refresh walks several sources.
        if (status.Operation is PackageOperation.UpgradeAll or PackageOperation.RefreshSources) return true;
        return phase >= status.Phase;
    }

    private static List<string> Lines(string? output) =>
        StripAnsi(output)
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .ToList();

    private static bool IsMeaningful(string line) =>
        line.Length > 0 && !line.StartsWith("$ ", StringComparison.Ordinal) && !IsMostlyProgress(line);

    private static bool IsMostlyProgress(string value)
    {
        if (SizePattern().IsMatch(value) && PercentOrBarOnly(value)) return true;
        var visible = value.Where(character => !char.IsWhiteSpace(character)).ToList();
        if (visible.Count == 0) return true;
        var progress = visible.Count(character => ProgressSymbols.Contains(character));
        return (double)progress / visible.Count > 0.85;
    }

    // A "12.3 MB / 40.0 MB" line, optionally behind a bar, is progress; a sentence that merely mentions sizes is not.
    private static bool PercentOrBarOnly(string value)
    {
        var rest = SizePattern().Replace(value, "");
        return rest.All(character => char.IsWhiteSpace(character) || ProgressSymbols.Contains(character));
    }
}
