// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: one client's conversation with the helper, over any stream (a named pipe in the service, a pair of pipes in the tests).
// The first message must be a valid hello within a few seconds; after that the client subscribes to channels and the session pushes
// readings at the chosen interval. A client that goes quiet is dropped, so a crashed app never keeps the sensors open.
using System.Text.Json;

namespace Notchly.Core.Helper;

/// <summary>What the helper reads from: the real hardware in the service, a script in the tests.</summary>
public interface IReadingsSource
{
    /// <summary>The channels this PC can actually provide.</summary>
    HelperChannel Available { get; }

    /// <summary>Starts reading the channels for one subscriber; disposing it stops them (the hardware is closed with the last one).</summary>
    IDisposable Subscribe(HelperChannel channels);

    ReadingsPush? ReadReadings(long sequence);

    ProcessNetworkPush? ReadProcessNetwork(long sequence);
}

public sealed class HelperSession
{
    private readonly IReadingsSource _source;
    private readonly string _helperVersion;
    private readonly TimeSpan _second;
    private readonly TimeSpan _helloTimeout;
    private readonly TimeSpan _idle;
    private readonly Fans.FanController? _fans;
    private readonly string _session = Guid.NewGuid().ToString("N");

    /// <param name="second">What "one second" lasts; tests shrink it.</param>
    /// <param name="fans">The one fan controller all clients share; null where fans cannot be controlled.</param>
    public HelperSession(IReadingsSource source, string helperVersion, TimeSpan? second = null, TimeSpan? helloTimeout = null, TimeSpan? idle = null, Fans.FanController? fans = null)
    {
        _fans = fans;
        _source = source;
        _helperVersion = helperVersion;
        _second = second ?? TimeSpan.FromSeconds(1);
        _helloTimeout = helloTimeout ?? TimeSpan.FromSeconds(5);
        _idle = idle ?? TimeSpan.FromSeconds(HelperProtocol.IdleSeconds);
    }

    /// <summary>How the conversation ended, for the log.</summary>
    public string EndedBecause { get; private set; } = "";

    public async Task RunAsync(Stream stream, CancellationToken cancel)
    {
        using var gate = new SemaphoreSlim(1, 1);
        using var link = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        async Task Send(HelperEnvelope envelope)
        {
            await gate.WaitAsync(link.Token).ConfigureAwait(false);
            try
            {
                // A client that stops reading must not hold the session (and the hardware) forever: a write that waits as long as the idle limit ends it.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(link.Token);
                limit.CancelAfter(_idle);
                try { await HelperFraming.WriteAsync(stream, envelope, limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!link.IsCancellationRequested)
                {
                    EndedBecause = "write timed out";
                    link.Cancel();
                    throw;
                }
            }
            finally { gate.Release(); }
        }

        try
        {
            if (!await HandshakeAsync(stream, Send, link.Token).ConfigureAwait(false)) return;
            await ServeAsync(stream, Send, link).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { EndedBecause = EndedBecause.Length > 0 ? EndedBecause : "cancelled"; }
        catch (InvalidDataException e) { EndedBecause = $"damaged message: {e.Message}"; }
        catch (IOException e) { EndedBecause = $"connection lost: {e.Message}"; }
        catch (ObjectDisposedException) { EndedBecause = "connection closed"; }
        finally
        {
            // A client that goes away, however it goes, never keeps the fans.
            _fans?.Disconnected(_session);
        }
    }

    private async Task<bool> HandshakeAsync(Stream stream, Func<HelperEnvelope, Task> send, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(_helloTimeout);
        HelperEnvelope? first;
        try { first = await HelperFraming.ReadAsync(stream, limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { EndedBecause = "no hello"; return false; }
        if (first is null) { EndedBecause = "closed before hello"; return false; }
        if (first.Type != HelperMessageType.Hello)
        {
            await send(HelperProtocol.Pack(HelperMessageType.Error, first.Id, new ErrorReply(HelperErrorCode.BadMessage, "The first message must be hello."))).ConfigureAwait(false);
            EndedBecause = "first message was not hello";
            return false;
        }
        var hello = HelperProtocol.Unpack<HelloRequest>(first);
        if (HelperProtocol.CheckHello(hello) is { } error)
        {
            await send(HelperProtocol.Pack(HelperMessageType.Error, first.Id, error)).ConfigureAwait(false);
            EndedBecause = error.Code;
            return false;
        }
        await send(HelperProtocol.Pack(HelperMessageType.HelloReply, first.Id, new HelloReply(HelperProtocol.Version, _helperVersion, _source.Available, _fans?.CanControl ?? false))).ConfigureAwait(false);
        return true;
    }

    private async Task ServeAsync(Stream stream, Func<HelperEnvelope, Task> send, CancellationTokenSource link)
    {
        var subscription = (Channels: HelperChannel.None, Seconds: 2);
        IDisposable? held = null;
        CancellationTokenSource? pushing = null;
        Task pusher = Task.CompletedTask;
        var bad = 0;
        long sequence = 0;
        void Restart()
        {
            pushing?.Cancel();
            held?.Dispose();
            held = null;
            if (subscription.Channels == HelperChannel.None) return;
            held = _source.Subscribe(subscription.Channels);
            var cancel = pushing = CancellationTokenSource.CreateLinkedTokenSource(link.Token);
            var channels = subscription.Channels;
            var every = TimeSpan.FromTicks(_second.Ticks * subscription.Seconds);
            pusher = Task.Run(async () =>
            {
                try
                {
                    while (!cancel.IsCancellationRequested)
                    {
                        sequence++;
                        if (channels.HasFlag(HelperChannel.Temperatures) || channels.HasFlag(HelperChannel.Fans) || channels.HasFlag(HelperChannel.Power))
                            if (_source.ReadReadings(sequence) is { } readings)
                                await send(HelperProtocol.Pack(HelperMessageType.Readings, sequence, HelperProtocol.Sanitize(Filter(readings, channels)))).ConfigureAwait(false);
                        if (channels.HasFlag(HelperChannel.ProcessNetwork) && _source.ReadProcessNetwork(sequence) is { } traffic)
                            await send(HelperProtocol.Pack(HelperMessageType.ProcessNetwork, sequence, HelperProtocol.Sanitize(traffic))).ConfigureAwait(false);
                        await Task.Delay(every, cancel.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { link.Cancel(); }
            }, CancellationToken.None);
        }

        try
        {
            while (true)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(link.Token);
                quiet.CancelAfter(_idle);
                HelperEnvelope? message;
                try { message = await HelperFraming.ReadAsync(stream, quiet.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!link.IsCancellationRequested) { EndedBecause = "idle"; return; }
                if (message is null) { EndedBecause = "client closed"; return; }
                switch (message.Type)
                {
                    case HelperMessageType.Ping:
                        await send(HelperProtocol.Pack(HelperMessageType.Pong, message.Id)).ConfigureAwait(false);
                        break;
                    case HelperMessageType.Subscribe when HelperProtocol.Unpack<SubscribeRequest>(message) is { } request:
                        var clean = HelperProtocol.Sanitize(request);
                        subscription = (clean.Channels & _source.Available, clean.IntervalSeconds);
                        Restart();
                        break;
                    case HelperMessageType.FanStatus or HelperMessageType.FanHeartbeat or HelperMessageType.FanRestore or HelperMessageType.FanApply
                        when FanReply(message) is { } reply:
                        await send(HelperProtocol.Pack(HelperMessageType.FanReply, message.Id, reply)).ConfigureAwait(false);
                        break;
                    default:
                        await send(HelperProtocol.Pack(HelperMessageType.Error, message.Id, new ErrorReply(
                            message.Type is HelperMessageType.Subscribe or HelperMessageType.FanApply ? HelperErrorCode.BadMessage : HelperErrorCode.Unsupported, $"Cannot handle {message.Type}."))).ConfigureAwait(false);
                        if (++bad >= 3) { EndedBecause = "too many bad messages"; return; }
                        break;
                }
            }
        }
        finally
        {
            pushing?.Cancel();
            try { await pusher.ConfigureAwait(false); } catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
            held?.Dispose();
            pushing?.Dispose();
        }
    }

    /// <summary>The controller's answer to a fan message; null for a damaged one.</summary>
    private Fans.FanControlResponse? FanReply(HelperEnvelope message)
    {
        if (_fans is null) return Fans.FanControlResponse.Failure(Fans.FanControlErrorCode.UnsupportedHardware);
        return message.Type switch
        {
            HelperMessageType.FanStatus => _fans.Status(),
            HelperMessageType.FanHeartbeat => _fans.Heartbeat(_session),
            HelperMessageType.FanRestore => _fans.RestoreAutomatic(),
            _ => HelperProtocol.Unpack<FanApplyRequest>(message) is { Configuration.Curves: not null } request ? _fans.Apply(_session, request.Configuration) : null,
        };
    }

    /// <summary>Only what was asked for: a client that subscribed to temperatures does not receive fans or watts.</summary>
    private static ReadingsPush Filter(ReadingsPush push, HelperChannel channels) => push with
    {
        Temperatures = channels.HasFlag(HelperChannel.Temperatures) ? push.Temperatures : [],
        Fans = channels.HasFlag(HelperChannel.Fans) ? push.Fans : [],
        Power = channels.HasFlag(HelperChannel.Power) ? push.Power : null,
    };
}
