// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the app's connection to the elevated helper (Notchly.Helper), over its named pipe. It connects only while something asks for
// a reading or fan control needs it, says hello, subscribes to the channels the monitor needs, keeps the latest readings, pings so the
// helper keeps reading, sends fan requests, and reconnects with a growing pause when the helper is not there. Upstream's counterpart is
// FanControlService's XPC client.
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using Microsoft.Win32;
using Notchly.Core.Fans;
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
    private bool _fanDemand;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<FanControlResponse?>> _requests = new();

    /// <summary>Whether the connected helper can control this PC's fans.</summary>
    public bool HasFanControl { get; private set; }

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

    /// <summary>Asks for these channels at this interval; <see cref="HelperChannel.None"/> asks for no readings.</summary>
    public void SetSubscription(HelperChannel channels, int intervalSeconds)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var interval = Math.Clamp(intervalSeconds, HelperProtocol.MinimumIntervalSeconds, HelperProtocol.MaximumIntervalSeconds);
            if (channels == _channels && interval == _interval && (_loop is not null || !Wanted(channels))) return;
            _channels = channels;
            _interval = interval;
            if (channels == HelperChannel.None)
            {
                _readings = null;
                _network = null;
            }
            Update();
        }
    }

    /// <summary>Keeps a connection open for fan control, with or without readings.</summary>
    public void SetFanDemand(bool wanted)
    {
        lock (_gate)
        {
            if (_disposed || _fanDemand == wanted) return;
            _fanDemand = wanted;
            Update();
        }
    }

    private bool Wanted(HelperChannel channels) => channels != HelperChannel.None || _fanDemand;

    /// <summary>Starts, stops or tells the connection what is wanted now. Called under the lock.</summary>
    private void Update()
    {
        if (!Wanted(_channels))
        {
            _loop?.Cancel();
            _loop = null;
            if (_state is HelperState.Connected or HelperState.Connecting) Set(IsInstalled() ? HelperState.Unreachable : HelperState.NotInstalled);
            return;
        }
        if (_loop is null)
        {
            _loop = new CancellationTokenSource();
            var token = _loop.Token;
            _ = Task.Run(() => RunAsync(token), CancellationToken.None);
        }
        else _ = Task.Run(() => SendSubscribeAsync(CancellationToken.None));
    }

    /// <summary>One fan request and its answer; null when the helper cannot be reached or does not answer in time.</summary>
    public async Task<FanControlResponse?> FanAsync(string type, FanControlConfiguration? configuration = null, TimeSpan? timeout = null)
    {
        using var limit = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
        try
        {
            while (_state != HelperState.Connected || _pipe is not { IsConnected: true })
            {
                if (_state is HelperState.NotInstalled or HelperState.VersionMismatch or HelperState.Refused) return null;
                await Task.Delay(100, limit.Token).ConfigureAwait(false);
            }
            var pipe = _pipe!;
            var id = Interlocked.Increment(ref _id);
            var answer = new TaskCompletionSource<FanControlResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _requests[id] = answer;
            try
            {
                var envelope = configuration is null ? HelperProtocol.Pack(type, id) : HelperProtocol.Pack(type, id, new FanApplyRequest(configuration));
                if (!await SendAsync(pipe, envelope, limit.Token).ConfigureAwait(false)) return null;
                return await answer.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            }
            finally { _requests.TryRemove(id, out _); }
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>Everything written to the pipe goes through here, one message at a time.</summary>
    private async Task<bool> SendAsync(NamedPipeClientStream pipe, HelperEnvelope envelope, CancellationToken cancel)
    {
        try
        {
            await _write.WaitAsync(cancel).ConfigureAwait(false);
            try { await HelperFraming.WriteAsync(pipe, envelope, cancel).ConfigureAwait(false); }
            finally { _write.Release(); }
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { return false; }
    }

    private void FailRequests()
    {
        foreach (var request in _requests.Values) request.TrySetResult(null);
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
            HasFanControl = hello.HasFanControl;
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
            FailRequests();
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
            case HelperMessageType.FanReply when _requests.TryGetValue(message.Id, out var request):
                request.TrySetResult(HelperProtocol.Unpack<FanControlResponse>(message));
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
        if (_pipe is not { IsConnected: true } pipe) return;
        await SendAsync(pipe, HelperProtocol.Pack(HelperMessageType.Subscribe, Interlocked.Increment(ref _id), new SubscribeRequest(_channels, _interval)), cancel).ConfigureAwait(false);
    }

    private async Task PingLoopAsync(NamedPipeClientStream pipe, CancellationToken cancel)
    {
        while (await Wait(HelperClientPolicy.PingEvery, cancel))
            if (!await SendAsync(pipe, HelperProtocol.Pack(HelperMessageType.Ping, Interlocked.Increment(ref _id)), cancel).ConfigureAwait(false)) return;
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
