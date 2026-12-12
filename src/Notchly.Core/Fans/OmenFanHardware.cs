// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the HP OMEN's fans through the BIOS's WMI interface (root\wmi hpqBIntM). Upstream drives a Mac's SMC
// (FanControlHardware.swift); this takes its place. The command numbers and layouts are facts of that interface as used by the Linux kernel's
// hp-wmi driver (which lists this laptop's board, 8BAB) and by OmenMon; no code was copied from either. The BIOS call itself is behind
// IOmenBios, so everything here is tested without a BIOS.
namespace Notchly.Core.Fans;

/// <summary>One BIOS call: the command type, the input bytes, and the output size the method declares (0, 4 or 128).</summary>
public sealed record OmenCall(uint CommandType, byte[] Input, int OutputSize);

/// <summary>The BIOS's answer: 0 is success; the data is empty for calls without output.</summary>
public sealed record OmenReply(int ReturnCode, byte[] Data)
{
    public bool Succeeded => ReturnCode == 0;
}

public interface IOmenBios
{
    /// <summary>Null when the call could not be made at all (no interface, access denied).</summary>
    OmenReply? Call(OmenCall call);
}

public static class OmenProtocol
{
    /// <summary>"SECU", the signature every call carries.</summary>
    public static byte[] Signature => [0x53, 0x45, 0x43, 0x55];

    public const uint Command = 0x20008;
    public const uint FanCountType = 0x10, ReadLevelsType = 0x2D, SetLevelsType = 0x2E, ReadMaximumType = 0x26, SetMaximumType = 0x27, FanTableType = 0x2F;

    /// <summary>The boards whose fans this has been written for. Anything else is left to the system.</summary>
    public static readonly IReadOnlySet<string> SupportedBoards = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "8BAB" };

    /// <summary>A level is a speed in hundreds of RPM; these bound what a laptop fan can plausibly be asked for (500 to 8,000 RPM).</summary>
    public const int RpmPerLevel = 100, LowestSaneLevel = 5, HighestSaneLevel = 80;

    public static OmenCall ReadFanCount => new(FanCountType, [0, 0, 0, 0], 4);
    public static OmenCall ReadLevels => new(ReadLevelsType, [0, 0, 0, 0], 128);
    public static OmenCall ReadFanTable => new(FanTableType, [0, 0, 0, 0], 128);
    public static OmenCall ReadMaximum => new(ReadMaximumType, [0, 0, 0, 0], 4);
    public static OmenCall SetLevels(byte processor, byte graphics) => new(SetLevelsType, [processor, graphics, 0, 0], 0);
    /// <summary>Both levels zero hands the fans back to the system.</summary>
    public static OmenCall SetAutomatic => SetLevels(0, 0);
    public static OmenCall SetMaximum(bool on) => new(SetMaximumType, [(byte)(on ? 1 : 0), 0, 0, 0], 0);

    /// <summary>The lowest and highest level each fan appears with in the BIOS's own table; null when the table does not look like one.
    /// The table is a two-byte header (fan count first), then rows of processor level, graphics level and a third value; an all-zero row ends it.</summary>
    public static OmenFanTable? ParseFanTable(byte[] data)
    {
        if (data.Length < 8 || data[0] is < 1 or > 2) return null;
        var rows = new List<(int Processor, int Graphics)>();
        for (var offset = 2; offset + 2 < data.Length; offset += 3)
        {
            if (data[offset] == 0 && data[offset + 1] == 0 && data[offset + 2] == 0) break;
            rows.Add((data[offset], data[offset + 1]));
        }
        var processor = Bounds(rows.Select(r => r.Processor));
        var graphics = Bounds(rows.Select(r => r.Graphics));
        return processor is null || graphics is null ? null : new OmenFanTable(data[0], processor.Value, graphics.Value);
    }

    private static (int Minimum, int Maximum)? Bounds(IEnumerable<int> column)
    {
        var levels = column.Where(l => l > 0).ToList();
        if (levels.Count < 2 || levels.Any(l => l is < LowestSaneLevel or > HighestSaneLevel)) return null;
        var (minimum, maximum) = (levels.Min(), levels.Max());
        return maximum > minimum ? (minimum, maximum) : null;
    }
}

public sealed record OmenFanTable(int FanCount, (int Minimum, int Maximum) Processor, (int Minimum, int Maximum) Graphics);

/// <summary>What the controller asks of the fans: a cooling level (0 to 100 %), or the BIOS's maximum.</summary>
public sealed record FanTarget(int Level, bool Maximum);

public interface IFanHardware
{
    /// <summary>Whether these fans can be controlled here (checked by reading only).</summary>
    bool CanControl { get; }

    /// <summary>The fans now; null when they cannot be read.</summary>
    IReadOnlyList<FanControlFanReading>? Read();

    /// <summary>Takes or changes control. False when the BIOS refused any step; the caller restores.</summary>
    bool Apply(FanTarget target);

    /// <summary>Called every tick while control is held: refreshes it before the firmware would let it lapse.</summary>
    bool Maintain();

    /// <summary>Whether the fans are still doing what was asked.</summary>
    bool IsIntact();

    bool RestoreAutomatic();
}

public sealed class OmenFanHardware : IFanHardware
{
    /// <summary>Linux reports that the firmware drops a manual setting after 120 s, so it is written again well before that. Nothing relies on
    /// the drop: on the 8BAB tried here a level written once was still in force after three minutes.</summary>
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(60);

    /// <summary>Fans take a while to reach a new speed (about 12 s from a standstill to the top); they are not judged before this.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(20);

    /// <summary>How far below the asked level a fan may run and still count as following it (500 RPM).</summary>
    public const int LevelTolerance = 5;

    private readonly IOmenBios _bios;
    private readonly Func<TimeSpan> _clock;
    private readonly bool _boardSupported;
    private OmenFanTable? _table;
    private FanTarget? _target;
    private TimeSpan _changedAt, _refreshedAt;

    /// <param name="board">The mainboard's product code (Win32_BaseBoard.Product).</param>
    /// <param name="clock">A monotonic clock.</param>
    public OmenFanHardware(IOmenBios bios, string? board, Func<TimeSpan> clock)
    {
        _bios = bios;
        _clock = clock;
        _boardSupported = board is not null && OmenProtocol.SupportedBoards.Contains(board.Trim());
    }

    private OmenFanTable? Table()
    {
        if (_table is not null) return _table;
        var count = _bios.Call(OmenProtocol.ReadFanCount);
        if (count is not { Succeeded: true, Data.Length: > 0 }) return null;
        var table = _bios.Call(OmenProtocol.ReadFanTable) is { Succeeded: true } reply ? OmenProtocol.ParseFanTable(reply.Data) : null;
        // The two answers must agree: this controls exactly a processor fan and a graphics fan.
        return _table = table is not null && count.Data[0] == 2 && table.FanCount == 2 ? table : null;
    }

    public bool CanControl => _boardSupported && Table() is not null;

    private (int Processor, int Graphics)? Levels()
    {
        if (_bios.Call(OmenProtocol.ReadLevels) is not { Succeeded: true, Data.Length: >= 2 } reply) return null;
        return reply.Data[0] <= OmenProtocol.HighestSaneLevel && reply.Data[1] <= OmenProtocol.HighestSaneLevel ? (reply.Data[0], reply.Data[1]) : null;
    }

    /// <summary>The levels a cooling percentage means here: 0 % is the table's lowest speed (never off), 100 % its highest.</summary>
    public (int Processor, int Graphics)? TargetLevels(int percent)
    {
        if (Table() is not { } table || !FanControlPolicy.ValidCoolingLevel(percent)) return null;
        static int Map((int Minimum, int Maximum) b, int percent) => (int)Math.Round(b.Minimum + (b.Maximum - b.Minimum) * percent / 100.0, MidpointRounding.AwayFromZero);
        return (Map(table.Processor, percent), Map(table.Graphics, percent));
    }

    public IReadOnlyList<FanControlFanReading>? Read()
    {
        if (Levels() is not { } now) return null;
        var table = Table();
        var target = _target is { Maximum: false } t ? TargetLevels(t.Level) : null;
        FanControlFanReading Fan(int index, int level, (int Minimum, int Maximum)? bounds, int? asked) => new(
            index, level * OmenProtocol.RpmPerLevel, (bounds?.Minimum ?? 0) * OmenProtocol.RpmPerLevel, (bounds?.Maximum ?? 0) * OmenProtocol.RpmPerLevel,
            _target is null ? 0 : (_target.Maximum ? bounds?.Maximum ?? 0 : asked ?? 0) * OmenProtocol.RpmPerLevel, _target is not null);
        return [Fan(0, now.Processor, table?.Processor, target?.Processor), Fan(1, now.Graphics, table?.Graphics, target?.Graphics)];
    }

    private bool Send(OmenCall call) => _bios.Call(call) is { Succeeded: true };

    private bool Write(FanTarget target)
    {
        // The fan-count call tells the firmware a user setting is active; maximum is switched first so it never overrides a level.
        if (!Send(OmenProtocol.ReadFanCount)) return false;
        if (target.Maximum) return Send(OmenProtocol.SetMaximum(true));
        if (TargetLevels(target.Level) is not { } levels) return false;
        return Send(OmenProtocol.SetMaximum(false)) && Send(OmenProtocol.SetLevels((byte)levels.Processor, (byte)levels.Graphics));
    }

    public bool Apply(FanTarget target)
    {
        if (!CanControl || (!target.Maximum && !FanControlPolicy.ValidCoolingLevel(target.Level))) return false;
        // Remembered before writing: a write that half succeeds still needs restoring.
        _target = target;
        _changedAt = _refreshedAt = _clock();
        return Write(target);
    }

    public bool Maintain()
    {
        if (_target is not { } target || _clock() - _refreshedAt < RefreshEvery) return true;
        if (!Write(target)) return false;
        _refreshedAt = _clock();
        return true;
    }

    public bool IsIntact()
    {
        if (_target is not { } target) return false;
        if (_clock() - _changedAt < SettleTime) return true;
        if (target.Maximum) return _bios.Call(OmenProtocol.ReadMaximum) is { Succeeded: true, Data.Length: > 0 } max && (max.Data[0] & 1) == 1;
        if (Levels() is not { } now || TargetLevels(target.Level) is not { } asked) return false;
        // Running faster than asked is never a problem (the firmware may add cooling of its own).
        return now.Processor >= asked.Processor - LevelTolerance && now.Graphics >= asked.Graphics - LevelTolerance;
    }

    public bool RestoreAutomatic()
    {
        // On any other board nothing was ever written, so there is nothing to give back and nothing may be written now.
        if (!_boardSupported) return true;
        // Safe to call at any time, also after a crash with nothing remembered. Both writes are attempted even if one fails.
        _bios.Call(OmenProtocol.ReadFanCount);
        var maximumOff = Send(OmenProtocol.SetMaximum(false));
        var automatic = Send(OmenProtocol.SetAutomatic);
        if (maximumOff && automatic) _target = null;
        return maximumOff && automatic;
    }
}
