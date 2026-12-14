// SPDX-License-Identifier: GPL-3.0-or-later
// The helper's wire protocol: framing, versioning, validation of everything a peer sends, and the install command line and access rules.
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Notchly.Core.Helper;
using Xunit;

namespace Notchly.Core.Tests;

public class HelperProtocolTests
{
    private static async Task<HelperEnvelope?> RoundTrip(HelperEnvelope envelope)
    {
        var stream = new MemoryStream();
        await HelperFraming.WriteAsync(stream, envelope);
        stream.Position = 0;
        return await HelperFraming.ReadAsync(stream);
    }

    [Fact]
    public async Task AMessageSurvivesTheWire()
    {
        var sent = HelperProtocol.Pack(HelperMessageType.Hello, 7, new HelloRequest(1, "Notchly 0.1"));
        var got = await RoundTrip(sent);
        Assert.NotNull(got);
        Assert.Equal("hello", got!.Type);
        Assert.Equal(7, got.Id);
        var hello = HelperProtocol.Unpack<HelloRequest>(got);
        Assert.Equal(new HelloRequest(1, "Notchly 0.1"), hello);
    }

    [Fact]
    public async Task SeveralMessagesComeBackInOrderThenTheStreamEnds()
    {
        var stream = new MemoryStream();
        foreach (var id in new long[] { 1, 2, 3 }) await HelperFraming.WriteAsync(stream, HelperProtocol.Pack(HelperMessageType.Ping, id));
        stream.Position = 0;
        Assert.Equal(1, (await HelperFraming.ReadAsync(stream))!.Id);
        Assert.Equal(2, (await HelperFraming.ReadAsync(stream))!.Id);
        Assert.Equal(3, (await HelperFraming.ReadAsync(stream))!.Id);
        Assert.Null(await HelperFraming.ReadAsync(stream));
    }

    [Fact]
    public async Task ALengthOutOfBoundsIsRefusedBeforeAnythingIsAllocated()
    {
        foreach (var length in new[] { 0, -1, HelperProtocol.MaximumFrameBytes + 1, int.MaxValue })
        {
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, length);
            await Assert.ThrowsAsync<InvalidDataException>(() => HelperFraming.ReadAsync(new MemoryStream(header)));
        }
    }

    [Fact]
    public async Task ACutShortMessageIsRefused()
    {
        var frame = HelperFraming.Encode(HelperProtocol.Pack(HelperMessageType.Ping, 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => HelperFraming.ReadAsync(new MemoryStream(frame[..^3])));
        await Assert.ThrowsAsync<InvalidDataException>(() => HelperFraming.ReadAsync(new MemoryStream(frame[..2])));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{}")]
    [InlineData("{\"type\":\"\",\"id\":1}")]
    [InlineData("{\"type\":\"aVeryLongTypeNameThatIsNotAllowedAnywhere\",\"id\":1}")]
    public void DamagedEnvelopesAreRefused(string json) => Assert.Throws<InvalidDataException>(() => HelperFraming.Decode(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void AnOversizedMessageIsNeverSent()
    {
        var big = HelperProtocol.Pack(HelperMessageType.Error, 1, new ErrorReply("failed", new string('x', HelperProtocol.MaximumFrameBytes)));
        Assert.Throws<InvalidOperationException>(() => HelperFraming.Encode(big));
    }

    [Fact]
    public void APayloadThatDoesNotFitIsNull()
    {
        var wrong = HelperProtocol.Pack(HelperMessageType.Hello, 1, new { protocolVersion = "one" });
        Assert.Null(HelperProtocol.Unpack<HelloRequest>(wrong));
        Assert.Null(HelperProtocol.Unpack<HelloRequest>(HelperProtocol.Pack(HelperMessageType.Hello, 1)));
        Assert.Null(HelperProtocol.Unpack<HelloRequest>(new HelperEnvelope("hello", 1, JsonDocument.Parse("[1]").RootElement)));
    }

    [Fact]
    public void ChannelsTravelAsNames()
    {
        var packed = HelperProtocol.Pack(HelperMessageType.Subscribe, 1, new SubscribeRequest(HelperChannel.Temperatures | HelperChannel.Power, 2));
        Assert.Contains("temperatures", packed.Payload!.Value.GetRawText());
        var back = HelperProtocol.Unpack<SubscribeRequest>(packed)!;
        Assert.Equal(HelperChannel.Temperatures | HelperChannel.Power, back.Channels);
        Assert.Equal(2, back.IntervalSeconds);
    }

    [Fact]
    public void ANumberAsAChannelIsNotAccepted()
    {
        var raw = new HelperEnvelope("subscribe", 1, JsonDocument.Parse("{\"channels\":15,\"intervalSeconds\":1}").RootElement);
        Assert.Null(HelperProtocol.Unpack<SubscribeRequest>(raw));
    }

    [Fact]
    public void OnlyEqualVersionsTalk()
    {
        Assert.True(HelperProtocol.Compatible(1, 1));
        Assert.False(HelperProtocol.Compatible(2, 1));
        Assert.Contains("older", HelperProtocol.Describe(2, 1));
        Assert.Contains("newer", HelperProtocol.Describe(1, 2));
        Assert.Contains("up to date", HelperProtocol.Describe(1, 1));
    }

    [Fact]
    public void AHelloIsChecked()
    {
        Assert.Null(HelperProtocol.CheckHello(new HelloRequest(HelperProtocol.Version, "Notchly")));
        Assert.Equal(HelperErrorCode.VersionMismatch, HelperProtocol.CheckHello(new HelloRequest(HelperProtocol.Version + 1, "Notchly"))!.Code);
        Assert.Equal(HelperErrorCode.BadMessage, HelperProtocol.CheckHello(null)!.Code);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(30, 30)]
    [InlineData(31, 30)]
    [InlineData(-4, 1)]
    public void TheIntervalIsKeptInRange(int asked, int expected) =>
        Assert.Equal(expected, HelperProtocol.Sanitize(new SubscribeRequest(HelperChannel.All, asked)).IntervalSeconds);

    [Fact]
    public void UnknownChannelBitsAreDropped() =>
        Assert.Equal(HelperChannel.Fans, HelperProtocol.Sanitize(new SubscribeRequest((HelperChannel)(2 | 64 | 1024), 2)).Channels);

    [Fact]
    public void ReadingsAreMadeSafe()
    {
        var dirty = new ReadingsPush(5, double.NaN,
            [new SensorReading("  CPU Package\u0007 ", "cpuPackage", 61.5), new SensorReading("Broken", "board", double.PositiveInfinity), new SensorReading("", "board", 40),
             new SensorReading(new string('n', 200), "board", 33)],
            [new FanReading(0, "CPU fan", 3200), new FanReading(0, "duplicate", 100), new FanReading(1, "Bad", 99_999), new FanReading(9, "Out of range", 1000), new FanReading(2, "GPU fan", 0)],
            new PowerDraw(45_000, -5, 2_000_000, 80_000, null));
        var clean = HelperProtocol.Sanitize(dirty);
        Assert.Equal(0, clean.Timestamp);
        Assert.Equal(["CPU Package", new string('n', 64)], clean.Temperatures.Select(t => t.Name));
        Assert.Equal([(0, 3200), (2, 0)], clean.Fans.Select(f => (f.Index, f.Rpm)));
        Assert.Equal(45_000, clean.Power!.PackageMilliwatts);
        Assert.Null(clean.Power.CoresMilliwatts);
        Assert.Null(clean.Power.GraphicsMilliwatts);
        Assert.Equal(80_000, clean.Power.SystemMilliwatts);
        Assert.Null(clean.Power.AdapterMilliwatts);
    }

    [Fact]
    public void TooManySensorsAndFansAreCapped()
    {
        var sensors = Enumerable.Range(0, 500).Select(i => new SensorReading($"S{i}", "board", 40)).ToList();
        var fans = Enumerable.Range(0, 500).Select(i => new FanReading(i % 20, $"F{i}", 1000)).ToList();
        var clean = HelperProtocol.Sanitize(new ReadingsPush(1, 1, sensors, fans, null));
        Assert.Equal(HelperProtocol.MaximumSensors, clean.Temperatures.Count);
        Assert.Equal(HelperProtocol.MaximumFans, clean.Fans.Count);
    }

    [Fact]
    public void ProcessTrafficIsCheckedSortedAndCapped()
    {
        var list = new List<ProcessTraffic> { new(0, "System", 10, 10), new(4, "bad", -1, 0), new(10, "small", 1, 1), new(11, "big", 5_000, 100), new(12, "mid", 50, 50) };
        list.AddRange(Enumerable.Range(100, 400).Select(i => new ProcessTraffic(i, $"p{i}", 2, 2)));
        var clean = HelperProtocol.Sanitize(new ProcessNetworkPush(3, 10, list));
        Assert.Equal(HelperProtocol.MaximumProcesses, clean.Processes.Count);
        Assert.Equal("big", clean.Processes[0].Name);
        Assert.Equal("mid", clean.Processes[1].Name);
        Assert.DoesNotContain(clean.Processes, p => p.ProcessId <= 0);
        Assert.DoesNotContain(clean.Processes, p => p.Name == "bad");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1_000_000, 1_000_000)]
    [InlineData(1_000_001, null)]
    [InlineData(-1, null)]
    public void WattsStayWithinWhatAPcCanDraw(int value, int? expected) => Assert.Equal(expected, HelperProtocol.Milliwatts(value));

    [Fact]
    public void ANameLosesControlCharactersAndLength()
    {
        Assert.Equal("ab", HelperProtocol.CleanName("a\r\nb"));
        Assert.Equal("", HelperProtocol.CleanName(null));
        Assert.Equal(64, HelperProtocol.CleanName(new string('z', 100)).Length);
    }

    // MARK: Command line and access

    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string App = @"C:\Users\me\Notchly\Notchly.exe";

    [Fact]
    public void NoArgumentsMeansTheServiceManagerStartedUs() => Assert.Equal(HelperAction.RunService, HelperCommand.Parse([]).Action);

    [Theory]
    [InlineData("--console", HelperAction.RunConsole)]
    [InlineData("--CONSOLE", HelperAction.RunConsole)]
    [InlineData("--status", HelperAction.Status)]
    [InlineData("--uninstall", HelperAction.Uninstall)]
    [InlineData("--probe-fans", HelperAction.ProbeFans)]
    public void SimpleCommandsParse(string arg, HelperAction expected) => Assert.Equal(expected, HelperCommand.Parse([arg]).Action);

    [Fact]
    public void InstallNeedsAUserAndAnApplication()
    {
        var ok = HelperCommand.Parse(["--install", "--user", Sid, "--app", App]);
        Assert.Equal(HelperAction.Install, ok.Action);
        Assert.Equal(Sid, ok.UserSid);
        Assert.Equal(App, ok.AppPath);
        Assert.Equal(HelperAction.Install, HelperCommand.Parse(["--install", "--app", App, "--user", Sid]).Action);
        Assert.Equal(HelperAction.Invalid, HelperCommand.Parse(["--install"]).Action);
        Assert.Equal(HelperAction.Invalid, HelperCommand.Parse(["--install", "--user", Sid]).Action);
        Assert.Equal(HelperAction.Invalid, HelperCommand.Parse(["--install", "--app", App]).Action);
        Assert.Equal(HelperAction.Invalid, HelperCommand.Parse(["--install", "--user", Sid, "--app"]).Action);
        Assert.Equal(HelperAction.Invalid, HelperCommand.Parse(["--install", "--user", Sid, "--app", App, "--extra", "x"]).Action);
    }

    [Theory]
    [InlineData("--frobnicate")]
    [InlineData("--console")]
    public void OtherArgumentsAreInvalidWhenTheyHaveCompany(string arg)
    {
        var parsed = HelperCommand.Parse([arg, "extra"]);
        Assert.Equal(HelperAction.Invalid, parsed.Action);
        Assert.False(string.IsNullOrEmpty(parsed.Error));
    }

    [Fact]
    public void TheInstallArgumentsParseBack()
    {
        var text = HelperCommand.InstallArguments(Sid, App);
        Assert.Equal($"--install --user {Sid} --app \"{App}\"", text);
        var parsed = HelperCommand.Parse(["--install", "--user", Sid, "--app", App]);
        Assert.Equal(App, parsed.AppPath);
    }

    [Theory]
    [InlineData(Sid, true)]
    [InlineData("S-1-5-21-1-2-3", true)]
    [InlineData("S-1-5-21-1-2-3-4", true)]
    [InlineData("S-1-1-0", false)]
    [InlineData("S-1-5-32-545", false)]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-5-21-1-2", false)]
    [InlineData("S-1-5-21-a-b-c", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyAnAccountSidIsAUser(string? text, bool expected) => Assert.Equal(expected, HelperAccess.IsUserSid(text));

    [Theory]
    [InlineData(@"C:\Program Files\Notchly\Notchly.exe", true)]
    [InlineData(@"d:\x\y\Notchly.EXE", true)]
    [InlineData(@"\\server\share\Notchly.exe", false)]
    [InlineData(@"C:\x\..\y\Notchly.exe", false)]
    [InlineData(@"Notchly.exe", false)]
    [InlineData(@"C:\x\Notchly.dll", false)]
    [InlineData(@"\\?\C:\x\Notchly.exe", false)]
    [InlineData(@"C:\x\No|tchly.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyAFullLocalExePathCounts(string? path, bool expected) => Assert.Equal(expected, HelperAccess.IsApplicationPath(path));

    [Fact]
    public void OnlyTheInstalledApplicationMayTalk()
    {
        Assert.True(HelperAccess.IsTrustedClient(@"C:\Users\me\Notchly\Notchly.exe", @"c:\users\me\notchly\NOTCHLY.EXE"));
        Assert.False(HelperAccess.IsTrustedClient(@"C:\Users\me\Evil\Notchly.exe", @"C:\Users\me\Notchly\Notchly.exe"));
        Assert.False(HelperAccess.IsTrustedClient(null, @"C:\Users\me\Notchly\Notchly.exe"));
        Assert.False(HelperAccess.IsTrustedClient(@"C:\x\a.exe", null));
    }

    [Fact]
    public void TheHelperLivesUnderProgramFiles() =>
        Assert.Equal(@"C:\Program Files\Notchly\Helper", HelperAccess.InstallFolder(@"C:\Program Files"));

    [Fact]
    public void TheNamesAreFixed()
    {
        Assert.Equal("NotchlyHelper", HelperProtocol.PipeName);
        Assert.Equal("NotchlyHelper", HelperProtocol.ServiceName);
        Assert.Equal(@"SOFTWARE\Notchly\Helper", HelperAccess.RegistryKey);
        Assert.Equal("restart/5000/restart/15000/restart/60000", HelperAccess.FailureActions);
    }
}
