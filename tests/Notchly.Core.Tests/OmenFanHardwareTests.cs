// SPDX-License-Identifier: GPL-3.0-or-later
// The OMEN BIOS fan interface against a fake BIOS: packet layouts, the fan table, what a cooling level means, writing order, the keep-alive,
// verification and restore. Where upstream's FanControlHardwareTests check the Mac's SMC writes, these check the same promises here.
using Notchly.Core.Fans;
using Xunit;

namespace Notchly.Core.Tests;

public class OmenFanHardwareTests
{
    private sealed class FakeBios : IOmenBios
    {
        public readonly List<OmenCall> Calls = [];
        public byte FanCount = 2;
        public byte[] Table = MakeTable(2, (20, 20, 0), (25, 27, 0), (40, 44, 0), (55, 57, 0));
        public byte Processor = 22, Graphics = 23;
        public bool Maximum;
        public Func<OmenCall, bool>? Refuse;
        public bool Missing;
        /// <summary>The fans follow what is written.</summary>
        public bool Follows = true;

        public static byte[] MakeTable(byte fans, params (int, int, int)[] rows)
        {
            var data = new byte[128];
            data[0] = fans;
            data[1] = (byte)rows.Length;
            for (var i = 0; i < rows.Length; i++) { data[2 + 3 * i] = (byte)rows[i].Item1; data[3 + 3 * i] = (byte)rows[i].Item2; data[4 + 3 * i] = (byte)rows[i].Item3; }
            return data;
        }

        public OmenReply? Call(OmenCall call)
        {
            if (Missing) return null;
            Calls.Add(call);
            if (Refuse?.Invoke(call) == true) return new OmenReply(6, []);
            switch (call.CommandType)
            {
                case 0x10: return new OmenReply(0, [FanCount, 0, 0, 0]);
                case 0x2F: return new OmenReply(0, Table);
                case 0x2D: var levels = new byte[128]; levels[0] = Processor; levels[1] = Graphics; return new OmenReply(0, levels);
                case 0x26: return new OmenReply(0, [(byte)(Maximum ? 1 : 0), 0, 0, 0]);
                case 0x27: Maximum = call.Input[0] == 1; if (Maximum && Follows) { Processor = 55; Graphics = 57; } return new OmenReply(0, []);
                case 0x2E: if (Follows && call.Input[0] > 0) { Processor = call.Input[0]; Graphics = call.Input[1]; } return new OmenReply(0, []);
                default: return new OmenReply(3, []);
            }
        }

        public IEnumerable<OmenCall> Writes => Calls.Where(c => c.CommandType is 0x2E or 0x27);
    }

    private TimeSpan _now = TimeSpan.FromSeconds(100);

    private (OmenFanHardware Hardware, FakeBios Bios) Make(string board = "8BAB", Action<FakeBios>? set = null)
    {
        var bios = new FakeBios();
        set?.Invoke(bios);
        return (new OmenFanHardware(bios, board, () => _now), bios);
    }

    [Fact]
    public void CallsCarryTheSignatureCommandAndSizes()
    {
        Assert.Equal("SECU"u8.ToArray(), OmenProtocol.Signature);
        Assert.Equal(0x20008u, OmenProtocol.Command);
        Assert.Equal((0x10u, 4, 4), (OmenProtocol.ReadFanCount.CommandType, OmenProtocol.ReadFanCount.Input.Length, OmenProtocol.ReadFanCount.OutputSize));
        Assert.Equal((0x2Du, 128), (OmenProtocol.ReadLevels.CommandType, OmenProtocol.ReadLevels.OutputSize));
        Assert.Equal((0x2Fu, 128), (OmenProtocol.ReadFanTable.CommandType, OmenProtocol.ReadFanTable.OutputSize));
        Assert.Equal(new byte[] { 30, 33, 0, 0 }, OmenProtocol.SetLevels(30, 33).Input);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, OmenProtocol.SetAutomatic.Input);
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, OmenProtocol.SetMaximum(true).Input);
        Assert.Equal(0, OmenProtocol.SetMaximum(false).OutputSize);
    }

    [Fact]
    public void TheTableGivesEachFanItsBoundsAndStopsAtAZeroRow()
    {
        var data = FakeBios.MakeTable(2, (20, 21, 30), (55, 57, 40));
        data[2 + 3 * 3] = 99; // garbage after the zero row is ignored
        var table = OmenProtocol.ParseFanTable(data)!;
        Assert.Equal(2, table.FanCount);
        Assert.Equal((20, 55), table.Processor);
        Assert.Equal((21, 57), table.Graphics);
    }

    [Fact]
    public void ImplausibleTablesAreRejected()
    {
        Assert.Null(OmenProtocol.ParseFanTable(new byte[128]));
        Assert.Null(OmenProtocol.ParseFanTable(new byte[4]));
        Assert.Null(OmenProtocol.ParseFanTable(FakeBios.MakeTable(5, (20, 20, 0), (50, 50, 0))));
        Assert.Null(OmenProtocol.ParseFanTable(FakeBios.MakeTable(2, (20, 20, 0))));
        Assert.Null(OmenProtocol.ParseFanTable(FakeBios.MakeTable(2, (20, 20, 0), (200, 50, 0))));
        Assert.Null(OmenProtocol.ParseFanTable(FakeBios.MakeTable(2, (2, 20, 0), (50, 50, 0))));
        Assert.Null(OmenProtocol.ParseFanTable(FakeBios.MakeTable(2, (30, 30, 0), (30, 30, 0))));
    }

    [Fact]
    public void OnlyTheListedBoardWithAMatchingTableCanBeControlled()
    {
        Assert.True(Make().Hardware.CanControl);
        Assert.False(Make("8A15").Hardware.CanControl);
        Assert.False(Make(set: b => b.FanCount = 1).Hardware.CanControl);
        Assert.False(Make(set: b => b.Table = new byte[128]).Hardware.CanControl);
        Assert.False(Make(set: b => b.Missing = true).Hardware.CanControl);
        Assert.False(new OmenFanHardware(new FakeBios(), null, () => TimeSpan.Zero).CanControl);
    }

    [Fact]
    public void AnUnlistedBoardIsNeverWrittenTo()
    {
        var (hardware, bios) = Make("8A15");
        Assert.False(hardware.Apply(new FanTarget(50, false)));
        Assert.True(hardware.RestoreAutomatic());
        Assert.Empty(bios.Writes);
    }

    [Theory]
    [InlineData(0, 20, 20)]
    [InlineData(50, 38, 39)]
    [InlineData(100, 55, 57)]
    public void LevelsStayInsideTheTable(int percent, int processor, int graphics) => Assert.Equal((processor, graphics), Make().Hardware.TargetLevels(percent));

    [Fact]
    public void ReadingsAreHundredsOfRpm()
    {
        var fans = Make().Hardware.Read()!;
        Assert.Equal(2, fans.Count);
        Assert.Equal((2200, 2000, 5500, 0, false), (fans[0].ActualRpm, fans[0].MinimumRpm, fans[0].MaximumRpm, fans[0].TargetRpm, fans[0].IsManuallyControlled));
        Assert.Equal(2300, fans[1].ActualRpm);
        Assert.Null(Make(set: b => b.Processor = 200).Hardware.Read());
    }

    [Fact]
    public void ApplyingTriggersThenSwitchesMaximumOffThenSetsBothFans()
    {
        var (hardware, bios) = Make();
        _ = hardware.CanControl;
        bios.Calls.Clear();
        Assert.True(hardware.Apply(new FanTarget(50, false)));
        Assert.Equal([0x10u, 0x27u, 0x2Eu], bios.Calls.Select(c => c.CommandType));
        Assert.Equal(0, bios.Calls[1].Input[0]);
        Assert.Equal(new byte[] { 38, 39, 0, 0 }, bios.Calls[2].Input);
        var fans = hardware.Read()!;
        Assert.Equal(3800, fans[0].TargetRpm);
        Assert.True(fans[0].IsManuallyControlled);
    }

    [Fact]
    public void MaximumUsesTheBiosSwitchAndNoLevels()
    {
        var (hardware, bios) = Make();
        Assert.True(hardware.Apply(new FanTarget(100, true)));
        Assert.True(bios.Maximum);
        Assert.DoesNotContain(bios.Calls, c => c.CommandType == 0x2E);
        Assert.Equal(5700, hardware.Read()![1].TargetRpm);
    }

    [Fact]
    public void AnInvalidLevelWritesNothing()
    {
        var (hardware, bios) = Make();
        Assert.False(hardware.Apply(new FanTarget(101, false)));
        Assert.False(hardware.Apply(new FanTarget(37, false)));
        Assert.Empty(bios.Writes);
    }

    [Theory]
    [InlineData(0x27u)]
    [InlineData(0x2Eu)]
    public void ARefusedWriteFailsAndCanStillBeRestored(uint refused)
    {
        var (hardware, bios) = Make();
        bios.Refuse = c => c.CommandType == refused && c.Input.Any(b => b > 1);
        if (refused == 0x27u) bios.Refuse = c => c.CommandType == refused;
        Assert.False(hardware.Apply(new FanTarget(50, false)));
        bios.Refuse = null;
        Assert.True(hardware.RestoreAutomatic());
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, bios.Calls.Last(c => c.CommandType == 0x2E).Input);
    }

    [Fact]
    public void TheSettingIsWrittenAgainBeforeTheFirmwareDropsIt()
    {
        var (hardware, bios) = Make();
        hardware.Apply(new FanTarget(50, false));
        var writes = bios.Writes.Count();
        _now += TimeSpan.FromSeconds(59);
        Assert.True(hardware.Maintain());
        Assert.Equal(writes, bios.Writes.Count());
        _now += TimeSpan.FromSeconds(1);
        Assert.True(hardware.Maintain());
        Assert.Equal(writes + 2, bios.Writes.Count());
        Assert.True(OmenFanHardware.RefreshEvery < TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void AFailedRefreshIsReported()
    {
        var (hardware, bios) = Make();
        hardware.Apply(new FanTarget(50, false));
        _now += TimeSpan.FromSeconds(61);
        bios.Refuse = c => c.CommandType == 0x2E;
        Assert.False(hardware.Maintain());
        bios.Refuse = null;
        Assert.True(hardware.Maintain());
    }

    [Fact]
    public void FansAreJudgedOnlyAfterTheyHadTimeAndFasterIsFine()
    {
        var (hardware, bios) = Make(set: b => b.Follows = false);
        hardware.Apply(new FanTarget(100, false));
        Assert.True(hardware.IsIntact());
        _now += OmenFanHardware.SettleTime;
        Assert.False(hardware.IsIntact());
        bios.Processor = 50; bios.Graphics = 52;
        Assert.True(hardware.IsIntact());
        bios.Processor = 49;
        Assert.False(hardware.IsIntact());
        bios.Processor = 60; bios.Graphics = 60;
        Assert.True(hardware.IsIntact());
    }

    [Fact]
    public void MaximumIsVerifiedByItsSwitch()
    {
        var (hardware, bios) = Make();
        hardware.Apply(new FanTarget(100, true));
        _now += OmenFanHardware.SettleTime;
        Assert.True(hardware.IsIntact());
        bios.Maximum = false;
        Assert.False(hardware.IsIntact());
    }

    [Fact]
    public void RestoreClearsBothSettingsAndForgetsTheTarget()
    {
        var (hardware, bios) = Make();
        hardware.Apply(new FanTarget(100, true));
        Assert.True(hardware.RestoreAutomatic());
        Assert.False(bios.Maximum);
        Assert.False(hardware.IsIntact());
        Assert.False(hardware.Read()![0].IsManuallyControlled);
    }

    [Fact]
    public void AFailedRestoreStillTriesBothAndCanBeRetried()
    {
        var (hardware, bios) = Make();
        hardware.Apply(new FanTarget(50, false));
        bios.Calls.Clear();
        bios.Refuse = c => c.CommandType == 0x27;
        Assert.False(hardware.RestoreAutomatic());
        Assert.Contains(bios.Calls, c => c.CommandType == 0x2E);
        bios.Refuse = null;
        Assert.True(hardware.RestoreAutomatic());
    }
}
