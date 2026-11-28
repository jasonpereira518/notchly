// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: runs a program (an uninstaller, reg.exe) with a time limit and a cancel, and reports how it ended. Upstream has
// BoundedProcessRunner for the same job. A command line from the registry ("C:\Program Files\X\unins000.exe" /SILENT) is split with the
// shell's own rules; a program that asks for administrator rights is started again with the UAC prompt.
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Notchly.App.Platform.Maintenance;

internal sealed record ProcessOutcome(int ExitCode, string Output, bool TimedOut, bool Cancelled, bool Declined)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !Cancelled && !Declined;
}

internal static class BoundedProcess
{
    [DllImport("shell32.dll", SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private const int ElevationRequired = 740;

    /// <summary>Splits a registry command line into the program and the rest of the arguments (kept exactly as written).</summary>
    public static (string Program, string Arguments)? Split(string commandLine)
    {
        var text = commandLine.Trim();
        if (text.Length == 0) return null;
        string program;
        string rest;
        if (text[0] == '"')
        {
            var close = text.IndexOf('"', 1);
            if (close < 0) return null;
            program = text[1..close];
            rest = text[(close + 1)..].TrimStart();
        }
        else
        {
            // An unquoted path may contain spaces ("C:\Program Files\x\y.exe /S"): the program is the longest prefix that exists.
            var end = text.Length;
            while (true)
            {
                var candidate = text[..end].TrimEnd();
                if (File.Exists(candidate) || File.Exists(candidate + ".exe")) { program = File.Exists(candidate) ? candidate : candidate + ".exe"; rest = text[end..].TrimStart(); break; }
                var space = text.LastIndexOf(' ', Math.Max(0, end - 1));
                if (space <= 0)
                {
                    var first = text.IndexOf(' ');
                    program = first < 0 ? text : text[..first];
                    rest = first < 0 ? "" : text[(first + 1)..];
                    break;
                }
                end = space;
            }
        }
        return program.Length == 0 ? null : (program, rest);
    }

    /// <summary>The arguments of a command line as the shell would parse them (for display and checks).</summary>
    public static IReadOnlyList<string> Arguments(string commandLine)
    {
        var pointer = CommandLineToArgvW(commandLine, out var count);
        if (pointer == IntPtr.Zero) return [];
        try
        {
            var result = new List<string>(count);
            for (var i = 0; i < count; i++) result.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size)) ?? "");
            return result;
        }
        finally { LocalFree(pointer); }
    }

    /// <summary>Runs a program, collecting what it prints (capped), until it ends, the time runs out or the token is cancelled (the tree is killed then).</summary>
    public static async Task<ProcessOutcome> RunAsync(string program, string arguments, TimeSpan timeout, CancellationToken cancel, bool elevate = false, int maximumOutput = 16_000)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        var start = new ProcessStartInfo(program, arguments)
        {
            UseShellExecute = elevate,
            Verb = elevate ? "runas" : "",
            CreateNoWindow = true,
            RedirectStandardOutput = !elevate,
            RedirectStandardError = !elevate,
            StandardOutputEncoding = elevate ? null : Encoding.UTF8,
            StandardErrorEncoding = elevate ? null : Encoding.UTF8,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        Process? process;
        try { process = Process.Start(start); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return new ProcessOutcome(-1, "", false, false, true); }
        catch (Win32Exception e) when (e.NativeErrorCode == ElevationRequired && !elevate) { return await RunAsync(program, arguments, timeout, cancel, elevate: true, maximumOutput); }
        if (process is null) return new ProcessOutcome(-1, "", false, false, false);
        using (process)
        {
            var output = new StringBuilder();
            async Task Drain(StreamReader reader)
            {
                var buffer = new char[2048];
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None)) > 0)
                    if (output.Length < maximumOutput) output.Append(buffer, 0, Math.Min(read, maximumOutput - output.Length));
            }
            var drains = elevate ? [] : new[] { Drain(process.StandardOutput), Drain(process.StandardError) };
            try
            {
                await process.WaitForExitAsync(limit.Token);
                await Task.WhenAll(drains);
                return new ProcessOutcome(process.ExitCode, output.ToString(), false, false, false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                return new ProcessOutcome(-1, output.ToString(), TimedOut: !cancel.IsCancellationRequested, Cancelled: cancel.IsCancellationRequested, false);
            }
        }
    }
}
