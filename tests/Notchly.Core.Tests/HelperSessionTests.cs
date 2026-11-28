// SPDX-License-Identifier: GPL-3.0-or-later
// The helper's per-client conversation, over real pipes with a scripted source and a shrunken second.
using System.IO.Pipes;
using Notchly.Core.Helper;
using Xunit;

namespace Notchly.Core.Tests;

public class HelperSessionTests
{
    private sealed class ScriptedSource : IReadingsSource
    {
        public HelperChannel Available { get; set; } = HelperChannel.All;
        public bool HasFanControl => false;
        public int Subscribed, Disposed;
        public HelperChannel LastChannels;
        public IDisposable Subscribe(HelperChannel channels)
        {
            Interlocked.Increment(ref Subscribed);
            LastChannels = channels;
            return new Release(this);
        }
        public ReadingsPush? ReadReadings(long sequence) => new(sequence, 1, [new SensorReading("CPU Package", "cpuPackage", 61)], [new FanReading(0, "CPU", 3000)], new PowerDraw(40_000, null, null, null, null));
        public ProcessNetworkPush? ReadProcessNetwork(long sequence) => new(sequence, 1, [new ProcessTraffic(10, "app.exe", 100, 50)]);
        private sealed class Release(ScriptedSource owner) : IDisposable
        {
            private int _done;
            public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Increment(ref owner.Disposed); }
        }
    }

    private sealed class Connection : IAsyncDisposable
    {
        public readonly NamedPipeClientStream Client;
        public readonly Task Serving;
        public readonly HelperSession Session;
        private readonly NamedPipeServerStream _server;
        private readonly CancellationTokenSource _stop = new();

        public Connection(IReadingsSource source, TimeSpan? second = null, TimeSpan? hello = null, TimeSpan? idle = null, int buffer = 64 * 1024)
        {
            var name = "NotchlyTest-" + Guid.NewGuid().ToString("N");
            _server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, buffer, buffer);
            Client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var wait = _server.WaitForConnectionAsync();
            Client.Connect(5000);
            wait.Wait();
            Session = new HelperSession(source, "1.0", second ?? TimeSpan.FromMilliseconds(20), hello ?? TimeSpan.FromSeconds(2), idle ?? TimeSpan.FromSeconds(5));
            Serving = Session.RunAsync(_server, _stop.Token);
        }

        public Task Send(HelperEnvelope e) => HelperFraming.WriteAsync(Client, e);

        public async Task<HelperEnvelope?> Receive(int milliseconds = 3000)
        {
            using var limit = new CancellationTokenSource(milliseconds);
            return await HelperFraming.ReadAsync(Client, limit.Token);
        }

        public async Task<HelperEnvelope> Handshake(int version = HelperProtocol.Version)
        {
            await Send(HelperProtocol.Pack(HelperMessageType.Hello, 1, new HelloRequest(version, "tests")));
            return (await Receive())!;
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            Client.Dispose();
            try { await Serving.WaitAsync(TimeSpan.FromSeconds(3)); } catch (TimeoutException) { }
            _server.Dispose();
        }
    }

    [Fact]
    public async Task AValidHelloIsAnswered()
    {
        await using var c = new Connection(new ScriptedSource { Available = HelperChannel.Temperatures | HelperChannel.Power });
        var reply = await c.Handshake();
        Assert.Equal(HelperMessageType.HelloReply, reply.Type);
        var hello = HelperProtocol.Unpack<HelloReply>(reply)!;
        Assert.Equal(HelperProtocol.Version, hello.ProtocolVersion);
        Assert.Equal("1.0", hello.HelperVersion);
        Assert.Equal(HelperChannel.Temperatures | HelperChannel.Power, hello.Available);
    }

    [Fact]
    public async Task AWrongVersionIsToldSoAndDropped()
    {
        await using var c = new Connection(new ScriptedSource());
        var reply = await c.Handshake(HelperProtocol.Version + 1);
        Assert.Equal(HelperMessageType.Error, reply.Type);
        Assert.Equal(HelperErrorCode.VersionMismatch, HelperProtocol.Unpack<ErrorReply>(reply)!.Code);
        await c.Serving.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(HelperErrorCode.VersionMismatch, c.Session.EndedBecause);
    }

    [Fact]
    public async Task AFirstMessageThatIsNotHelloIsRefused()
    {
        await using var c = new Connection(new ScriptedSource());
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 1, new SubscribeRequest(HelperChannel.All, 1)));
        var reply = (await c.Receive())!;
        Assert.Equal(HelperErrorCode.BadMessage, HelperProtocol.Unpack<ErrorReply>(reply)!.Code);
        await c.Serving.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task SilenceBeforeHelloEndsTheSession()
    {
        await using var c = new Connection(new ScriptedSource(), hello: TimeSpan.FromMilliseconds(150));
        await c.Serving.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("no hello", c.Session.EndedBecause);
    }

    [Fact]
    public async Task ASubscriptionPushesReadingsRepeatedly()
    {
        var source = new ScriptedSource();
        await using var c = new Connection(source);
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.Temperatures | HelperChannel.Fans, 1)));
        var first = (await c.Receive())!;
        var second = (await c.Receive())!;
        Assert.Equal(HelperMessageType.Readings, first.Type);
        var a = HelperProtocol.Unpack<ReadingsPush>(first)!;
        var b = HelperProtocol.Unpack<ReadingsPush>(second)!;
        Assert.True(b.Sequence > a.Sequence);
        Assert.Single(a.Temperatures);
        Assert.Single(a.Fans);
        Assert.Null(a.Power);
        Assert.Equal(1, source.Subscribed);
    }

    [Fact]
    public async Task OnlyAskedChannelsAreSent()
    {
        await using var c = new Connection(new ScriptedSource());
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.Power, 1)));
        var push = HelperProtocol.Unpack<ReadingsPush>((await c.Receive())!)!;
        Assert.Empty(push.Temperatures);
        Assert.Empty(push.Fans);
        Assert.Equal(40_000, push.Power!.PackageMilliwatts);
    }

    [Fact]
    public async Task ProcessNetworkArrivesOnItsOwnMessage()
    {
        await using var c = new Connection(new ScriptedSource());
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.ProcessNetwork, 1)));
        var message = (await c.Receive())!;
        Assert.Equal(HelperMessageType.ProcessNetwork, message.Type);
        Assert.Equal("app.exe", HelperProtocol.Unpack<ProcessNetworkPush>(message)!.Processes[0].Name);
    }

    [Fact]
    public async Task ChannelsThePcCannotProvideAreDropped()
    {
        var source = new ScriptedSource { Available = HelperChannel.Temperatures };
        await using var c = new Connection(source);
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.All, 1)));
        await c.Receive();
        Assert.Equal(HelperChannel.Temperatures, source.LastChannels);
    }

    [Fact]
    public async Task ASubscriptionToNothingStopsTheReadings()
    {
        var source = new ScriptedSource();
        await using var c = new Connection(source);
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.Temperatures, 1)));
        await c.Receive();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 3, new SubscribeRequest(HelperChannel.None, 1)));
        await SpinUntil(() => source.Disposed == 1);
        Assert.Equal(1, source.Disposed);
    }

    [Fact]
    public async Task ChangingTheSubscriptionReleasesTheOldOneFirst()
    {
        var source = new ScriptedSource();
        await using var c = new Connection(source);
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.Temperatures, 1)));
        await c.Receive();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 3, new SubscribeRequest(HelperChannel.Fans, 1)));
        await SpinUntil(() => source.Subscribed == 2);
        Assert.Equal(2, source.Subscribed);
        Assert.Equal(1, source.Disposed);
    }

    [Fact]
    public async Task PingGetsPong()
    {
        await using var c = new Connection(new ScriptedSource());
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Ping, 9));
        var pong = (await c.Receive())!;
        Assert.Equal(HelperMessageType.Pong, pong.Type);
        Assert.Equal(9, pong.Id);
    }

    [Fact]
    public async Task ADisconnectReleasesTheHardware()
    {
        var source = new ScriptedSource();
        var c = new Connection(source);
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.All, 1)));
        await c.Receive();
        await c.DisposeAsync();
        await SpinUntil(() => source.Disposed == 1);
        Assert.Equal(1, source.Disposed);
    }

    [Fact]
    public async Task AQuietClientIsDroppedAndTheHardwareReleased()
    {
        var source = new ScriptedSource();
        await using var c = new Connection(source, idle: TimeSpan.FromMilliseconds(200));
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.All, 1)));
        await c.Serving.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("idle", c.Session.EndedBecause);
        Assert.Equal(1, source.Disposed);
    }

    [Fact]
    public async Task AClientThatStopsReadingIsDroppedAndTheHardwareReleased()
    {
        var source = new ScriptedSource();
        await using var c = new Connection(source, idle: TimeSpan.FromMilliseconds(300), buffer: 0);
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 2, new SubscribeRequest(HelperChannel.All, 1)));
        await c.Serving.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, source.Disposed);
        Assert.Contains(c.Session.EndedBecause, new[] { "write timed out", "idle" });
    }

    [Fact]
    public async Task ThreeUnknownMessagesEndTheSession()
    {
        await using var c = new Connection(new ScriptedSource());
        await c.Handshake();
        for (var i = 0; i < 3; i++) await c.Send(HelperProtocol.Pack("setFans", 10 + i));
        await c.Serving.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("too many bad messages", c.Session.EndedBecause);
    }

    [Fact]
    public async Task ASubscribeWithoutAPayloadIsABadMessage()
    {
        await using var c = new Connection(new ScriptedSource());
        await c.Handshake();
        await c.Send(HelperProtocol.Pack(HelperMessageType.Subscribe, 5));
        var error = (await c.Receive())!;
        Assert.Equal(HelperErrorCode.BadMessage, HelperProtocol.Unpack<ErrorReply>(error)!.Code);
    }

    [Fact]
    public async Task AnOutOfBoundsLengthEndsTheSession()
    {
        await using var c = new Connection(new ScriptedSource());
        await c.Handshake();
        await c.Client.WriteAsync(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F });
        await c.Client.FlushAsync();
        await c.Serving.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.StartsWith("damaged message", c.Session.EndedBecause);
    }

    private static async Task SpinUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(15);
    }
}
