// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the one place that calls the HP BIOS through WMI (root\wmi: hpqBIntM.hpqBIOSInt0/4/128 with an hpqBDataIn). Administrators
// only. What is sent and how an answer is read are decided in Core (OmenProtocol, OmenFanHardware).
using System.Management;
using System.Runtime.InteropServices;
using Notchly.Core.Fans;

namespace Notchly.Helper;

internal sealed class OmenBios : IOmenBios
{
    private readonly object _gate = new();
    private ManagementScope? _scope;
    private string? _instancePath;
    private bool _reported;

    /// <summary>The mainboard's product code, such as "8BAB".</summary>
    public static string? BoardProduct()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Product FROM Win32_BaseBoard");
            foreach (var board in searcher.Get())
                using (board)
                    return board["Product"] as string;
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException) { HelperLog.Write("The mainboard could not be read", e); }
        return null;
    }

    private (ManagementScope Scope, string Path)? Connect()
    {
        if (_scope is not null && _instancePath is not null) return (_scope, _instancePath);
        var scope = new ManagementScope(@"\\.\root\wmi");
        scope.Connect();
        using var type = new ManagementClass(scope, new ManagementPath("hpqBIntM"), null);
        using var instances = type.GetInstances();
        foreach (ManagementObject instance in instances)
            using (instance)
            {
                _scope = scope;
                _instancePath = instance.Path.Path;
                return (scope, _instancePath);
            }
        return null;
    }

    public OmenReply? Call(OmenCall call)
    {
        lock (_gate)
        {
            try
            {
                if (Connect() is not { } target) return null;
                using var inputClass = new ManagementClass(target.Scope, new ManagementPath("hpqBDataIn"), null);
                using var input = inputClass.CreateInstance();
                input["Sign"] = OmenProtocol.Signature;
                input["Command"] = OmenProtocol.Command;
                input["CommandType"] = call.CommandType;
                input["hpqBData"] = call.Input;
                input["Size"] = (uint)call.Input.Length;
                using var bios = new ManagementObject(target.Scope, new ManagementPath(target.Path), null);
                var method = "hpqBIOSInt" + call.OutputSize;
                using var parameters = bios.GetMethodParameters(method);
                parameters["InData"] = input;
                using var result = bios.InvokeMethod(method, parameters, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(5) });
                if (result?["OutData"] is not ManagementBaseObject output) return null;
                using (output)
                {
                    var data = call.OutputSize > 0 ? output["Data"] as byte[] ?? [] : [];
                    return new OmenReply(Convert.ToInt32(output["rwReturnCode"]), data);
                }
            }
            catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException)
            {
                // A missing interface would otherwise be logged on every reading.
                if (!_reported) { _reported = true; HelperLog.Write($"The BIOS call 0x{call.CommandType:X2} failed", e); }
                _scope = null;
                _instancePath = null;
                return null;
            }
        }
    }
}
