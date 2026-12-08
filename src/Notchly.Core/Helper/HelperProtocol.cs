// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: what the app and the elevated helper say to each other over the named pipe. Upstream does this with an XPC protocol of JSON
// blobs (FanControlXPC.swift); here a message is a small JSON envelope, and everything a peer sends is validated before it is believed:
// the helper runs as an administrator service, so it never trusts the app, and the app never trusts a stale or damaged helper.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Notchly.Core.Helper;

/// <summary>The readings a client can ask the helper for; the helper reads a channel only while someone is subscribed to it.</summary>
[Flags]
public enum HelperChannel
{
    None = 0,
    Temperatures = 1,
    Fans = 2,
    Power = 4,
    ProcessNetwork = 8,
    /// <summary>Read the graphics processor too. Asked for only while graphics readings are shown: polling a laptop's separate GPU keeps it awake.</summary>
    Graphics = 16,
    All = Temperatures | Fans | Power | ProcessNetwork | Graphics,
}

/// <summary>The message types of version 2 (version 1 had no fan messages).</summary>
public static class HelperMessageType
{
    public const string Hello = "hello", HelloReply = "helloReply", Subscribe = "subscribe", Readings = "readings",
        ProcessNetwork = "processNetwork", Ping = "ping", Pong = "pong", Error = "error",
        FanStatus = "fanStatus", FanApply = "fanApply", FanHeartbeat = "fanHeartbeat", FanRestore = "fanRestore", FanReply = "fanReply";
}

/// <summary>Why the helper refused or failed a request.</summary>
public static class HelperErrorCode
{
    public const string VersionMismatch = "versionMismatch", BadMessage = "badMessage", NotAllowed = "notAllowed", Unsupported = "unsupported", Failed = "failed";
}

/// <summary>One message on the pipe: a type, a sequence number the sender picks, and the typed payload as JSON.</summary>
public sealed record HelperEnvelope(string Type, long Id, JsonElement? Payload = null);

public sealed record HelloRequest(int ProtocolVersion, string Client);

public sealed record HelloReply(int ProtocolVersion, string HelperVersion, HelperChannel Available, bool HasFanControl);

public sealed record SubscribeRequest(HelperChannel Channels, int IntervalSeconds);

public sealed record ErrorReply(string Code, string Message);

/// <summary>The setting the app asks for; the helper validates it again and evaluates curves itself.</summary>
public sealed record FanApplyRequest(Fans.FanControlConfiguration Configuration);

/// <summary>One temperature sensor; <see cref="Kind"/> is one of <c>TemperatureSupport</c>'s kinds.</summary>
public sealed record SensorReading(string Name, string Kind, double Value);

public sealed record FanReading(int Index, string Name, int Rpm);

/// <summary>Milliwatts, where the hardware reports them; null where it does not.</summary>
public sealed record PowerDraw(int? PackageMilliwatts, int? CoresMilliwatts, int? GraphicsMilliwatts, int? SystemMilliwatts, int? AdapterMilliwatts);

public sealed record ReadingsPush(long Sequence, double Timestamp, IReadOnlyList<SensorReading> Temperatures, IReadOnlyList<FanReading> Fans, PowerDraw? Power);

public sealed record ProcessTraffic(int ProcessId, string Name, long DownBytesPerSecond, long UpBytesPerSecond);

public sealed record ProcessNetworkPush(long Sequence, double Timestamp, IReadOnlyList<ProcessTraffic> Processes);

public static class HelperProtocol
{
    /// <summary>Bumped whenever a message changes shape; the app and the helper speak only when the numbers are equal.</summary>
    public const int Version = 2;

    public const string PipeName = "NotchlyHelper";
    public const string ServiceName = "NotchlyHelper";
    public const string ServiceDisplayName = "Notchly helper";

    /// <summary>The longest message either side accepts; far above any real reading, far below anything that could hurt.</summary>
    public const int MaximumFrameBytes = 256 * 1024;

    public const int MaximumSensors = 96, MaximumFans = 8, MaximumProcesses = 256, MaximumNameLength = 64, MaximumRpm = 20_000;
    public const int MinimumIntervalSeconds = 1, MaximumIntervalSeconds = 30;

    /// <summary>The longest the helper keeps reading for a client that has gone quiet (no ping, no subscribe).</summary>
    public const int IdleSeconds = 20;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static HelperEnvelope Pack<T>(string type, long id, T payload) =>
        new(type, id, JsonSerializer.SerializeToElement(payload, Json));

    public static HelperEnvelope Pack(string type, long id) => new(type, id);

    /// <summary>The typed payload of an envelope; null when it is missing or does not fit.</summary>
    public static T? Unpack<T>(HelperEnvelope envelope) where T : class
    {
        if (envelope.Payload is not { ValueKind: JsonValueKind.Object } payload) return null;
        try { return payload.Deserialize<T>(Json); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException) { return null; }
    }

    /// <summary>Whether two sides can talk: the protocol versions must be the same.</summary>
    public static bool Compatible(int appVersion, int helperVersion) => appVersion == helperVersion;

    public static string Describe(int appVersion, int helperVersion) =>
        Compatible(appVersion, helperVersion) ? "The helper is up to date."
        : helperVersion < appVersion ? "The helper is older than this version of Notchly; update it."
        : "The helper is newer than this version of Notchly; update Notchly.";

    // MARK: Validation: every number a peer sends is checked before it reaches a card or a fan.

    /// <summary>A subscription within bounds: unknown bits dropped, the interval kept to 1…30 seconds.</summary>
    public static SubscribeRequest Sanitize(SubscribeRequest request) =>
        new(request.Channels & HelperChannel.All, Math.Clamp(request.IntervalSeconds, MinimumIntervalSeconds, MaximumIntervalSeconds));

    public static string CleanName(string? name)
    {
        var text = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length <= MaximumNameLength ? text : text[..MaximumNameLength];
    }

    /// <summary>A readings message made safe to show: sensors with a name and a finite value, fans in range, power within what a PC can draw.</summary>
    public static ReadingsPush Sanitize(ReadingsPush push)
    {
        var sensors = (push.Temperatures ?? []).Where(s => s is not null && double.IsFinite(s.Value))
            .Select(s => new SensorReading(CleanName(s.Name), CleanName(s.Kind), s.Value)).Where(s => s.Name.Length > 0)
            .Take(MaximumSensors).ToList();
        var fans = (push.Fans ?? []).Where(f => f is not null && f.Index is >= 0 and < MaximumFans && f.Rpm is >= 0 and <= MaximumRpm)
            .Select(f => new FanReading(f.Index, CleanName(f.Name), f.Rpm)).GroupBy(f => f.Index).Select(g => g.First()).Take(MaximumFans).ToList();
        PowerDraw? power = push.Power is null ? null : new PowerDraw(
            Milliwatts(push.Power.PackageMilliwatts), Milliwatts(push.Power.CoresMilliwatts), Milliwatts(push.Power.GraphicsMilliwatts),
            Milliwatts(push.Power.SystemMilliwatts), Milliwatts(push.Power.AdapterMilliwatts));
        return new ReadingsPush(push.Sequence, double.IsFinite(push.Timestamp) ? push.Timestamp : 0, sensors, fans, power);
    }

    /// <summary>Milliwatts between 0 and 1,000 W; anything else is no reading.</summary>
    public static int? Milliwatts(int? value) => value is >= 0 and <= 1_000_000 ? value : null;

    public static ProcessNetworkPush Sanitize(ProcessNetworkPush push)
    {
        var list = (push.Processes ?? []).Where(p => p is not null && p.ProcessId > 0 && p.DownBytesPerSecond >= 0 && p.UpBytesPerSecond >= 0)
            .Select(p => new ProcessTraffic(p.ProcessId, CleanName(p.Name), p.DownBytesPerSecond, p.UpBytesPerSecond))
            .OrderByDescending(p => p.DownBytesPerSecond + p.UpBytesPerSecond).Take(MaximumProcesses).ToList();
        return new ProcessNetworkPush(push.Sequence, double.IsFinite(push.Timestamp) ? push.Timestamp : 0, list);
    }

    /// <summary>The helper's first answer to a client's hello: ok, or the error the client should show.</summary>
    public static ErrorReply? CheckHello(HelloRequest? hello, int helperVersion = Version) =>
        hello is null ? new ErrorReply(HelperErrorCode.BadMessage, "The hello message was missing or damaged.")
        : !Compatible(hello.ProtocolVersion, helperVersion) ? new ErrorReply(HelperErrorCode.VersionMismatch, Describe(hello.ProtocolVersion, helperVersion))
        : null;
}
