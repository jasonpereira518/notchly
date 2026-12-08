// SPDX-License-Identifier: GPL-3.0-or-later
// Fan messages over a real pipe with a real controller and a fake fan: apply, heartbeat, restore, a second client, and what a dropped client leaves behind.
using System.IO.Pipes;
using Notchly.Core.Fans;
using Notchly.Core.Helper;
using Xunit;

namespace Notchly.Core.Tests;

public class HelperFanSessionTests
{
    private sealed class Hardware : IFanHardware
    {
        public bool CanControl { get; set; } = true;
        public bool Manual;
        public int Restores;
        public IReadOnlyList<FanControlFanReading>? Read() => [new FanControlFanReading(0, 3000, 2000, 5500, Manual ? 3800 : 0, Manual)];
        public bool Apply(FanTarget target) { Manual = true; return true; }
        public bool Maintain() => true;
        public bool IsIntact() => true;
        public bool RestoreAutomatic() { Manual = false; Restores++; return true; }
    }

    private sealed class Temperatures : IFanTemperatures
    {
        public FanTemperatures Read(bool graphics) => new([new FanControlTemperatureReading(FanControlTemperatureSource.HottestSoC, 60)], 60, 50);
        public void Release() { }
    }

    private sealed class Marker : IFanMarker
    {
        public bool Exists { get; private set; }
        public bool Create() => Exists = true;
        public bool Remove() { Exists = false; return true; }
    }

    private sealed class Source : IReadingsSource
    {
        public HelperChannel Available => HelperChannel.All;
        public IDisposable Subscribe(HelperChannel channels) => new Nothing();
        public ReadingsPush? ReadReadings(long sequence) => null;
        public ProcessNetworkPush? ReadProcessNetwork(long sequence) => null;
        private sealed class Nothing : IDisposable { public void Dispose() { } }
    }

    private sealed class Client : IAsyncDisposable
    {
        private readonly NamedPipeServerStream _server;
        private readonly NamedPipeClientStream _client;
        private readonly CancellationTokenSource _stop = new();
        public readonly Task Serving;

        public Client(FanController? fans)
        {
            var name = "NotchlyTest-" + Guid.NewGuid().ToString("N");
            _server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024);
            _client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var wait = _server.WaitForConnectionAsync();
            _client.Connect(5000);
            wait.Wait();
            Serving = new HelperSession(new Source(), "1.0", fans: fans).RunAsync(_server, _stop.Token);
        }

        public async Task<HelperEnvelope> Ask(HelperEnvelope message)
        {
            await HelperFraming.WriteAsync(_client, message);
            using var limit = new CancellationTokenSource(3000);
            return (await HelperFraming.ReadAsync(_client, limit.Token))!;
        }

        public Task<HelperEnvelope> Hello() => Ask(HelperProtocol.Pack(HelperMessageType.Hello, 1, new HelloRequest(HelperProtocol.Version, "tests")));

        public async Task<FanControlResponse> Fan(string type, FanControlConfiguration? configuration = null)
        {
            var reply = await Ask(configuration is null ? HelperProtocol.Pack(type, 2) : HelperProtocol.Pack(type, 2, new FanApplyRequest(configuration)));
            Assert.Equal(HelperMessageType.FanReply, reply.Type);
            Assert.Equal(2, reply.Id);
            return HelperProtocol.Unpack<FanControlResponse>(reply)!;
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            try { await Serving.WaitAsync(TimeSpan.FromSeconds(3)); } catch (TimeoutException) { _stop.Cancel(); }
            _server.Dispose();
        }
    }

    private readonly Hardware _hardware = new();
    private readonly Marker _marker = new();

    private FanController Controller() => new(_hardware, new Temperatures(), _marker, () => TimeSpan.Zero);

    [Fact]
    public async Task TheHelloSaysWhetherFansCanBeControlled()
    {
        await using var with = new Client(Controller());
        Assert.True(HelperProtocol.Unpack<HelloReply>(await with.Hello())!.HasFanControl);
        await using var without = new Client(null);
        Assert.False(HelperProtocol.Unpack<HelloReply>(await without.Hello())!.HasFanControl);
        Assert.Equal(FanControlErrorCode.UnsupportedHardware, (await without.Fan(HelperMessageType.FanStatus)).Error);
    }

    [Fact]
    public async Task ASettingCrossesThePipeWholeAndIsApplied()
    {
        await using var client = new Client(Controller());
        await client.Hello();
        var curve = FanControlConfiguration.Curve(FanControlConfiguration.DefaultCurve);
        var applied = await client.Fan(HelperMessageType.FanApply, curve);
        Assert.True(applied.Succeeded);
        Assert.True(applied.Snapshot.IsCooling);
        Assert.Equal(curve, applied.Snapshot.Configuration);
        Assert.Equal(50, applied.Snapshot.CoolingLevel);
        Assert.Equal(3800, applied.Snapshot.Fans[0].TargetRpm);
        Assert.True((await client.Fan(HelperMessageType.FanHeartbeat)).Snapshot.IsCooling);
        var restored = await client.Fan(HelperMessageType.FanRestore);
        Assert.True(restored.Succeeded);
        Assert.False(restored.Snapshot.IsCooling);
    }

    [Fact]
    public async Task ADroppedClientNeverKeepsTheFans()
    {
        var controller = Controller();
        var client = new Client(controller);
        await client.Hello();
        await client.Fan(HelperMessageType.FanApply, FanControlConfiguration.Manual(50));
        await client.DisposeAsync();
        Assert.False(controller.IsCooling);
        Assert.False(_hardware.Manual);
        Assert.False(_marker.Exists);
        Assert.Equal(FanControlStopReason.AppDisconnected, controller.StopReason);
    }

    [Fact]
    public async Task ASecondClientCannotTakeTheFansButCanGiveThemBack()
    {
        var controller = Controller();
        await using var first = new Client(controller);
        await using var second = new Client(controller);
        await first.Hello();
        await second.Hello();
        await first.Fan(HelperMessageType.FanApply, FanControlConfiguration.Manual(50));
        Assert.Equal(FanControlErrorCode.AlreadyControlled, (await second.Fan(HelperMessageType.FanApply, FanControlConfiguration.Manual(80))).Error);
        Assert.True((await second.Fan(HelperMessageType.FanRestore)).Succeeded);
        Assert.False(controller.IsCooling);
    }

    [Fact]
    public async Task ADamagedSettingIsABadMessageNotAWrite()
    {
        await using var client = new Client(Controller());
        await client.Hello();
        var reply = await client.Ask(HelperProtocol.Pack(HelperMessageType.FanApply, 5, new { configuration = new { mode = "manual", manualLevel = 50 } }));
        Assert.Equal(HelperErrorCode.BadMessage, HelperProtocol.Unpack<ErrorReply>(reply)!.Code);
        Assert.False(_hardware.Manual);
        var unknown = await client.Ask(HelperProtocol.Pack(HelperMessageType.FanApply, 6, new { configuration = new { mode = "turbo", manualLevel = 50, curves = Array.Empty<object>() } }));
        Assert.Equal(HelperMessageType.Error, unknown.Type);
    }
}
