// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the helper's named pipe. Only SYSTEM and the one account that installed the helper may connect (a deny rule for network
// logons comes first), and the program on the other end must be the Notchly.exe the helper was installed for. Everything after that is the
// protocol of Core/Helper, whose messages are all validated.
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Notchly.Core.Helper;

namespace Notchly.Helper;

internal sealed class PipeServer
{
    private readonly IReadingsSource _source;
    private readonly string _userSid;
    private readonly Func<string?> _installedApp;
    private readonly string _pipeName;
    private readonly string _version;
    private int _connections;
    private readonly Notchly.Core.Fans.FanController? _fans;

    public PipeServer(IReadingsSource source, string userSid, Func<string?> installedApp, string version, string? pipeName = null, Notchly.Core.Fans.FanController? fans = null)
    {
        _fans = fans;
        _source = source;
        _userSid = userSid;
        _installedApp = installedApp;
        _pipeName = pipeName ?? HelperProtocol.PipeName;
        _version = version;
    }

    public int Connections => Volatile.Read(ref _connections);

    private NamedPipeServerStream Create()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        // Whoever runs the server must be able to open the next instance of the pipe (the service is SYSTEM, a console run is an administrator).
        if (WindowsIdentity.GetCurrent().User is { } self && !self.IsWellKnown(WellKnownSidType.LocalSystemSid))
            security.AddAccessRule(new PipeAccessRule(self, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(_userSid), PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 64 * 1024, 64 * 1024, security);
    }

    public async Task RunAsync(CancellationToken cancel)
    {
        HelperLog.Write($"Listening on {_pipeName}");
        while (!cancel.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = Create(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                HelperLog.Write("The pipe could not be created", e);
                await Task.Delay(TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false);
                continue;
            }
            try { await pipe.WaitForConnectionAsync(cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { pipe.Dispose(); break; }
            catch (IOException) { pipe.Dispose(); continue; }
            _ = Task.Run(() => ServeAsync(pipe, cancel), CancellationToken.None);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancel)
    {
        Interlocked.Increment(ref _connections);
        try
        {
            using (pipe)
            {
                var image = ClientImage(pipe);
                if (!HelperAccess.IsTrustedClient(image, _installedApp()))
                {
                    HelperLog.Write($"Refused a client that is not the installed app: {image ?? "unknown"}");
                    return;
                }
                var session = new HelperSession(_source, _version, fans: _fans);
                await session.RunAsync(pipe, cancel).ConfigureAwait(false);
                HelperLog.Write($"Client left: {session.EndedBecause}");
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception e) { HelperLog.Write("A client session failed", e); }
        finally { Interlocked.Decrement(ref _connections); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>The full path of the program on the client end of the pipe, or null when it cannot be read.</summary>
    private static string? ClientImage(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid)) return null;
        var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            var name = new StringBuilder(1024);
            var size = (uint)name.Capacity;
            return QueryFullProcessImageNameW(process, 0, name, ref size) ? name.ToString() : null;
        }
        finally { CloseHandle(process); }
    }
}
