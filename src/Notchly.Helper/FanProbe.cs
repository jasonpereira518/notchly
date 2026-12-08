// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: "--probe-fans", a read-only look at what the BIOS says about the fans (run as an administrator). It makes only the four
// reading calls and prints the raw answers, so the layouts can be checked against this PC before anything is ever written.
using Notchly.Core.Fans;

namespace Notchly.Helper;

internal static class FanProbe
{
    public static int Run()
    {
        var board = OmenBios.BoardProduct();
        Console.WriteLine($"board: {board} (supported: {board is not null && OmenProtocol.SupportedBoards.Contains(board.Trim())})");
        if (!Environment.IsPrivilegedProcess) { Console.WriteLine("Administrator rights are needed."); return HelperInstaller.NeedsAdministrator; }
        var bios = new OmenBios();
        foreach (var (name, call) in new[]
                 {
                     ("fan count", OmenProtocol.ReadFanCount), ("fan table", OmenProtocol.ReadFanTable),
                     ("levels", OmenProtocol.ReadLevels), ("maximum", OmenProtocol.ReadMaximum),
                 })
        {
            var reply = bios.Call(call);
            if (reply is null) { Console.WriteLine($"{name} (0x{call.CommandType:X2}): the call could not be made"); continue; }
            var data = reply.Data;
            var shown = data.Length > 48 ? data.Take(48) : data;
            Console.WriteLine($"{name} (0x{call.CommandType:X2}): code {reply.ReturnCode}, {data.Length} bytes: {Convert.ToHexString(shown.ToArray())}");
            if (call.CommandType == OmenProtocol.FanTableType && OmenProtocol.ParseFanTable(data) is { } table)
                Console.WriteLine($"  table: {table.FanCount} fans, processor levels {table.Processor.Minimum}-{table.Processor.Maximum}, graphics {table.Graphics.Minimum}-{table.Graphics.Maximum}");
        }
        var hardware = HelperInstaller.FanHardware();
        Console.WriteLine($"can control: {hardware.CanControl}");
        foreach (var fan in hardware.Read() ?? [])
            Console.WriteLine($"  fan {fan.Index}: {fan.ActualRpm:0} rpm (range {fan.MinimumRpm:0}-{fan.MaximumRpm:0})");
        return 0;
    }
}
