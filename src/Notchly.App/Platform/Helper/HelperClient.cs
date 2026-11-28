// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the app's connection to the elevated helper (Notchly.Helper), over its named pipe. It connects only while something asks for
// a reading, says hello, subscribes to the channels the monitor needs, keeps the latest readings, pings so the helper keeps reading, and
// reconnects with a growing pause when the helper is not there. Upstream's counterpart is FanControlService's XPC client.
using System.IO;
using System.IO.Pipes;
using Microsoft.Win32;
using Notchly.Core.Helper;
using Serilog;

namespace Notchly.App.Platform.Helper;

public sealed class HelperClient : IDisposable
{
    private readonly object _gate = new();
    private readonly string _pipeName;
    private CancellationTokenSource? _loop;
    private HelperChannel _channels;
    private int _interval = 2;
    private bool _disposed;
    private volatile HelperState _state = HelperState.Unreachable;
    private volatile ReadingsPush? _readings;
    private volatile ProcessNetworkPush? _network;
    private double _readingsAt, _networkAt;
    private NamedPipeClientStream? _pipe;
    private long _id;

    public HelperClient(string? pipeName = null) => _pipeName = pipeName ?? Environment.GetEnvironmentVariable("NOTCHLY_HELPER_PIPE") ?? HelperProtocol.PipeName;

    public HelperState State => _state;

    /// <summary>The channels the connected helper can provide.</summary>
    public HelperChannel Available { get; private set; }

    public string? HelperVersion { get; private set; }

    /// <summary>Raised (on a background thread) when the state changes or a reading arrives.</summary>
    public event Action? Changed;

    public ReadingsPush? Readings => IsFresh(_readingsAt) ? _readings : null;

    public ProcessNetworkPush? ProcessNetwork => IsFresh(_networkAt) ? _network : null;

    private bool IsFresh(double at) => at > 0 && HelperClientPolicy.IsFresh(Monitor.Clock.UnbiasedSeconds() - at, _interval);

    /// <summary>Whether the service is installed, read from where Windows lists services (any user may read it).</summary>
    public static bool IsInstalled()
    {
        // A named test pipe (NOTCHLY_HELPER_PIPE, for the console helper) counts as an installed helper.
        if (Environment.GetEnvironmentVariable("NOTCHLY_HELPER_PIPE") is { Length: > 0 }) return true;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{HelperProtocol.ServiceName}");
            return key is not null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>What Settings shows without opening a connection: not installed, or whatever the last attempt found.</summary>
    public HelperState Probe()
    {
        if (!IsInstalled() && _state != HelperState.Connected) Set(HelperState.NotInstalled);
        else if (_state == HelperState.NotInstalled) Set(HelperState.Unreachable);
        return _state;
    }

    /// <summary>Asks for these channels at this interval; <see cref="HelperChannel.None"/> disconnects.</summary>
    public void SetSubscription(HelperChannel channels, int intervalSeconds)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var interval = Math.Clamp(intervalSeconds, HelperProtocol.MinimumIntervalSeconds, HelperProtocol.MaximumIntervalSeconds);
            if (channels == _channels && interval == _interval && (_loop is not null || channels == HelperChannel.None)) return;
            var wasNone = _channels == HelperChannel.None;
            _channels = channels;
            _interval = interval;
            if (channels == HelperChannel.None)
            {
                _loop?.Cancel();
                _loop = null;
                _readings = null;
                _network = null;
                if (_state is HelperState.Connected or HelperState.Connecting) Set(IsInstalled() ? HelperState.Unreachable : HelperState.NotInstalled);
                return;
            }
            if (_loop is null) { _loop = new CancellationTokenSource(); var token = _loop.Token; _ = Task.Run(() => RunAsync(token), CancellationToken.None); }
            else _ = Task.Run(() => SendSubscribeAsync(CancellationToken.None));
            _ = wasNone;
        }
    }

    private void Set(HelperState state)
    {
        if (_state == state) return;
        _state = state;
        Changed?.Invoke();
    }

    private async Task RunAsync(CancellationToken cancel)
    {
        var failures = 0;
        while (!cancel.IsCancellationRequested)
        {
            if (!IsInstalled())
            {
                Set(HelperState.NotInstalled);
                if (!await Wait(TimeSpan.FromSeconds(10), cancel)) return;
                continue;
            }
            Set(HelperState.Connecting);
            var outcome = await ConnectOnceAsync(cancel).ConfigureAwait(false);
            if (cancel.IsCancellationRequested) return;
            failures = outcome == Outcome.WasConnected ? 0 : failures + 1;
            if (_state == HelperState.Connecting || _state == HelperState.Connected) Set(HelperState.Unreachable);
            if (!await Wait(HelperClientPolicy.RetryDelay(failures), cancel)) return;
        }
    }

    private enum Outcome { Failed, WasConnected }

    private static async Task<bool> Wait(TimeSpan span, CancellationToken cancel)
    {
        try { await Task.Delay(span, cancel).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private async Task<Outcome> ConnectOnceAsync(CancellationToken cancel)
    {
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(2));
                try { await pipe.ConnectAsync(limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return Outcome.Failed; }
            }
            _pipe = pipe;
            await HelperFraming.WriteAsync(pipe, HelperProtocol.Pack(HelperMessageType.Hello, Interlocked.Increment(ref _id), new HelloRequest(HelperProtocol.Version, "Notchly " + typeof(HelperClient).Assembly.GetName().Version?.ToString(3))), cancel).ConfigureAwait(false);
            HelperEnvelope? reply;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(4));
                try { reply = await HelperFraming.ReadAsync(pipe, limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return Outcome.Failed; }
            }
            if (reply is null) { Set(HelperState.Refused); Log.Information("The helper closed the connection without answering: it was installed for another copy of the app"); return Outcome.Failed; }
            if (reply.Type == HelperMessageType.Error)
            {
                var error = HelperProtocol.Unpack<ErrorReply>(reply);
                Set(error?.Code == HelperErrorCode.VersionMismatch ? HelperState.VersionMismatch : HelperState.Unreachable);
                return Outcome.Failed;
            }
            if (reply.Type != HelperMessageType.HelloReply || HelperProtocol.Unpack<HelloReply>(reply) is not { } hello) return Outcome.Failed;
            if (!HelperProtocol.Compatible(HelperProtocol.Version, hello.ProtocolVersion)) { Set(HelperState.VersionMismatch); return Outcome.Failed; }
            Available = hello.Available;
            HelperVersion = hello.HelperVersion;
            Set(HelperState.Connected);
            await SendSubscribeAsync(cancel).ConfigureAwait(false);
            using var pings = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            _ = PingLoopAsync(pipe, pings.Token);
            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    var message = await HelperFraming.ReadAsync(pipe, cancel).ConfigureAwait(false);
                    if (message is null) break;
                    Receive(message);
                }
            }
            finally { pings.Cancel(); }
            return Outcome.WasConnected;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!cancel.IsCancellationRequested) Log.Debug(e, "The helper connection ended");
            return _state == HelperState.Connected ? Outcome.WasConnected : Outcome.Failed;
        }
        finally
        {
            if (ReferenceEquals(_pipe, pipe)) _pipe = null;
            pipe.Dispose();
        }
    }

    private void Receive(HelperEnvelope message)
    {
        var now = Monitor.Clock.UnbiasedSeconds();
        switch (message.Type)
        {
            case HelperMessageType.Readings when HelperProtocol.Unpack<ReadingsPush>(message) is { } push:
                _readings = HelperProtocol.Sanitize(push);
                _readingsAt = now;
                Changed?.Invoke();
                break;
            case HelperMessageType.ProcessNetwork when HelperProtocol.Unpack<ProcessNetworkPush>(message) is { } traffic:
                _network = HelperProtocol.Sanitize(traffic);
                _networkAt = now;
                Changed?.Invoke();
                break;
        }
    }

    private async Task SendSubscribeAsync(CancellationToken cancel)
    {
        var pipe = _pipe;
        if (pipe is not { IsConnected: true }) return;
        try { await HelperFraming.WriteAsync(pipe, HelperProtocol.Pack(HelperMessageType.Subscribe, Interlocked.Increment(ref _id), new SubscribeRequest(_channels, _interval)), cancel).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    private async Task PingLoopAsync(NamedPipeClientStream pipe, CancellationToken cancel)
    {
        try
        {
            while (await Wait(HelperClientPolicy.PingEvery, cancel))
                await HelperFraming.WriteAsync(pipe, HelperProtocol.Pack(HelperMessageType.Ping, Interlocked.Increment(ref _id)), cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _loop?.Cancel();
            _loop = null;
        }
    }
}
