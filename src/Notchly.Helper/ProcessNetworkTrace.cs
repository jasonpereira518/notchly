// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: how many bytes each process sends and receives, from an Event Tracing for Windows session on the
// Microsoft-Windows-Kernel-Network provider (administrator only; upstream asks nettop for the same). The session runs only while someone
// is subscribed to the process-network channel. Each read returns the bytes per second since the previous read.
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using Notchly.Core.Helper;

namespace Notchly.Helper;

internal sealed class ProcessNetworkTrace : IDisposable
{
    private const string SessionName = "NotchlyHelperNetwork";
    private const string Provider = "Microsoft-Windows-Kernel-Network";

    // Event ids of TCP and UDP over IPv4 and IPv6: send then receive.
    private static readonly HashSet<int> Sends = [10, 26, 42, 58];
    private static readonly HashSet<int> Receives = [11, 27, 43, 59];

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, (long Down, long Up)> _totals = new();
    private readonly Dictionary<int, (long Down, long Up)> _previous = [];
    private readonly Dictionary<int, string> _names = [];
    private TraceEventSession? _session;
    private Thread? _thread;
    private int _users;
    private DateTime _lastRead;

    public bool Available { get; private set; } = true;

    public IDisposable Acquire()
    {
        lock (_gate)
        {
            if (_users++ == 0) Start();
        }
        return new Lease(this);
    }

    private sealed class Lease(ProcessNetworkTrace owner) : IDisposable
    {
        private int _released;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(); }
    }

    private void Release()
    {
        lock (_gate)
        {
            if (--_users > 0) return;
            _users = 0;
            Stop();
        }
    }

    private void Start()
    {
        try
        {
            // A session left behind by a crash keeps the provider busy; closing it by name first is the documented way to reuse the name.
            if (TraceEventSession.GetActiveSessionNames().Contains(SessionName)) new TraceEventSession(SessionName).Dispose();
            var session = new TraceEventSession(SessionName) { StopOnDispose = true };
            session.EnableProvider(Provider, TraceEventLevel.Informational, matchAnyKeywords: 0x10 | 0x20 | 0x40 | 0x80);
            session.Source.Dynamic.All += OnEvent;
            _session = session;
            _totals.Clear();
            _previous.Clear();
            _lastRead = DateTime.UtcNow;
            _thread = new Thread(() =>
            {
                try { session.Source.Process(); }
                catch (Exception e) { HelperLog.Write("The network trace stopped", e); }
            }) { IsBackground = true, Name = "Notchly network trace" };
            _thread.Start();
            Available = true;
            HelperLog.Write("Per-app network trace started");
        }
        catch (Exception e)
        {
            Available = false;
            _session?.Dispose();
            _session = null;
            HelperLog.Write("The network trace could not start", e);
        }
    }

    private void Stop()
    {
        if (_session is null) return;
        try { _session?.Dispose(); } catch (Exception e) { HelperLog.Write("Stopping the network trace failed", e); }
        _session = null;
        _thread?.Join(2000);
        _thread = null;
        HelperLog.Write("Per-app network trace stopped");
    }

    private void OnEvent(TraceEvent data)
    {
        var id = (int)data.ID;
        var send = Sends.Contains(id);
        if (!send && !Receives.Contains(id)) return;
        try
        {
            if (data.PayloadByName("PID") is not { } pidValue || data.PayloadByName("size") is not { } sizeValue) return;
            var pid = Convert.ToInt32(pidValue);
            var size = Convert.ToInt64(sizeValue);
            if (pid <= 0 || size <= 0) return;
            _totals.AddOrUpdate(pid, send ? (0, size) : (size, 0), (_, old) => send ? (old.Down, old.Up + size) : (old.Down + size, old.Up));
        }
        catch (Exception e) when (e is InvalidCastException or FormatException or OverflowException) { }
    }

    /// <summary>The traffic of every process that moved bytes since the last read; null when the trace is not running.</summary>
    public ProcessNetworkPush? Read(long sequence)
    {
        lock (_gate)
        {
            if (_session is null) return null;
            var now = DateTime.UtcNow;
            var seconds = Math.Max(0.2, (now - _lastRead).TotalSeconds);
            _lastRead = now;
            var list = new List<ProcessTraffic>();
            foreach (var (pid, total) in _totals)
            {
                _previous.TryGetValue(pid, out var before);
                _previous[pid] = total;
                var down = (long)Math.Max(0, (total.Down - before.Down) / seconds);
                var up = (long)Math.Max(0, (total.Up - before.Up) / seconds);
                if (down == 0 && up == 0) continue;
                list.Add(new ProcessTraffic(pid, NameOf(pid), down, up));
            }
            return new ProcessNetworkPush(sequence, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, list);
        }
    }

    private string NameOf(int pid)
    {
        if (_names.TryGetValue(pid, out var cached)) return cached;
        string name;
        try { using var process = Process.GetProcessById(pid); name = process.ProcessName + ".exe"; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { name = $"pid {pid}"; }
        if (_names.Count > 2048) _names.Clear();
        _names[pid] = name;
        return name;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _users = 0;
            Stop();
        }
    }
}
