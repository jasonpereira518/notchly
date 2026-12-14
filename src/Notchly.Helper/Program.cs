// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the elevated helper's entry point. Started with no arguments it is the Windows service; the app runs it with --install or
// --uninstall (one UAC prompt) and --status; --console runs the same server in a window for harnesses and diagnostics.
using System.Reflection;
using System.Security.Principal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Notchly.Core.Helper;

namespace Notchly.Helper;

internal static class Program
{
    private static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";

    public static async Task<int> Main(string[] args)
    {
        var command = HelperCommand.Parse(args);
        switch (command.Action)
        {
            case HelperAction.Invalid:
                Console.Error.WriteLine(command.Error);
                return 64;
            case HelperAction.Install: return HelperInstaller.Install(command.UserSid!, command.AppPath!);
            case HelperAction.Uninstall: return HelperInstaller.Uninstall();
            case HelperAction.Status: return HelperInstaller.Status();
            case HelperAction.ProbeFans: return FanProbe.Run();
            case HelperAction.RunConsole: return await RunConsoleAsync();
            default: return RunService(args);
        }
    }

    private static int RunService(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Logging.ClearProviders();
        builder.Services.AddWindowsService(options => options.ServiceName = HelperProtocol.ServiceName);
        builder.Services.AddHostedService<HelperService>();
        builder.Build().Run();
        return 0;
    }

    /// <summary>
    /// The console server. NOTCHLY_HELPER_FAKE=1 serves invented numbers (no hardware, no trace); NOTCHLY_HELPER_PIPE names the pipe, so it never
    /// collides with the installed service; NOTCHLY_HELPER_APP is the program trusted to connect. The service never reads these.
    /// </summary>
    private static async Task<int> RunConsoleAsync()
    {
        HelperLog.Echo = true;
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        var fake = Environment.GetEnvironmentVariable("NOTCHLY_HELPER_FAKE") == "1";
        var pipe = Environment.GetEnvironmentVariable("NOTCHLY_HELPER_PIPE");
        var app = Environment.GetEnvironmentVariable("NOTCHLY_HELPER_APP");
        if (sid is null || !HelperAccess.IsUserSid(sid)) { Console.Error.WriteLine("This account cannot be used."); return 1; }
        var (registeredSid, registeredApp) = HelperInstaller.ReadRegistry();
        if (app is null && registeredApp is null) { Console.Error.WriteLine("Set NOTCHLY_HELPER_APP to the full path of the Notchly.exe that may connect."); return 1; }
        var hardware = fake ? null : new HardwareReadingsSource();
        IReadingsSource source = hardware is null ? new FakeReadingsSource() : hardware;
        // The console run never touches real fans: only the installed service does.
        using var fans = fake ? new FanHost(new FakeFanHardware(), new FakeFanTemperatures(), new MemoryFanMarker()) : null;
        var server = new PipeServer(source, registeredSid ?? sid, () => app ?? registeredApp, Version, pipe, fans?.Controller);
        Console.WriteLine($"Notchly helper {Version} (console). Press Ctrl+C to stop.");
        await server.RunAsync(stop.Token);
        hardware?.Dispose();
        return 0;
    }
}

internal sealed class HelperService : BackgroundService
{
    private readonly ILogger<HelperService> _log;

    public HelperService(ILogger<HelperService> log) => _log = log;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        HelperLog.EnsureSecure();
        var (sid, app) = HelperInstaller.ReadRegistry();
        if (!HelperAccess.IsUserSid(sid))
        {
            HelperLog.Write("No account is registered for the helper; stopping.");
            return;
        }
        using var source = new HardwareReadingsSource();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
        using var fans = new FanHost(HelperInstaller.FanHardware(), new LibreFanTemperatures(source.Sensors), new FanMarker());
        source.Fans = fans.Controller;
        var server = new PipeServer(source, sid!, () => HelperInstaller.ReadRegistry().AppPath, version, fans: fans.Controller);
        HelperLog.Write($"Service started (version {version}, protocol {HelperProtocol.Version})");
        try { await server.RunAsync(stoppingToken); }
        catch (OperationCanceledException) { }
        HelperLog.Write("Service stopped");
    }
}
