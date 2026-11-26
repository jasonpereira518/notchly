// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the session half of upstream Sources/Vorssaint/Services/Recorder/RecorderSupport.swift: RecorderStartGate,
// RecorderCaptureLifecycle, RecorderPauseTimeline and RecorderPauseClock. Times are plain seconds on one monotonic clock (the
// Windows capture uses QueryPerformanceCounter seconds where upstream used the host clock). No IO, no Windows APIs.
namespace Notchly.Core.Recorder;

/// <summary>
/// Lets cancellation win while an asynchronous capture start is suspended. Stop waits for the start to leave its await points
/// before closing the writer, so no late frame can be appended after the recording file was finalized. Thread safe.
/// </summary>
public sealed class RecorderStartGate
{
    private enum Finalizer { StartFailure, Stop }

    private readonly object _lock = new();
    private bool _starting;
    private bool _cancelled;
    private Finalizer? _finalizer;
    private List<TaskCompletionSource>? _waiters;

    /// <summary>Admits one capture start; false when the gate was cancelled or a start is already in flight.</summary>
    public bool Begin()
    {
        lock (_lock)
        {
            if (_cancelled || _starting) return false;
            _starting = true;
            return true;
        }
    }

    /// <summary>False once a stop or a failed start cancelled the gate.</summary>
    public bool IsAuthorized
    {
        get { lock (_lock) return !_cancelled; }
    }

    /// <summary>Start failure and Stop race for exactly one right to terminalize the writer; the second to arrive must leave it alone.</summary>
    public bool ClaimStartFailure()
    {
        lock (_lock)
        {
            if (_finalizer is not null) return false;
            _cancelled = true;
            _finalizer = Finalizer.StartFailure;
            return true;
        }
    }

    /// <summary>Cancels the gate and claims the writer for Stop; false when a failed start already owns it.</summary>
    public bool CancelAndClaimStop()
    {
        lock (_lock)
        {
            _cancelled = true;
            if (_finalizer is not null) return false;
            _finalizer = Finalizer.Stop;
            return true;
        }
    }

    /// <summary>The start has unwound: releases everything waiting in <see cref="WaitUntilFinishedAsync"/>.</summary>
    public void Finish()
    {
        List<TaskCompletionSource>? release;
        lock (_lock)
        {
            if (!_starting) return;
            _starting = false;
            release = _waiters;
            _waiters = null;
        }
        if (release is null) return;
        foreach (var waiter in release) waiter.TrySetResult();
    }

    /// <summary>Completes at once when no start is in flight, otherwise when <see cref="Finish"/> runs.</summary>
    public Task WaitUntilFinishedAsync()
    {
        lock (_lock)
        {
            if (!_starting) return Task.CompletedTask;
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            (_waiters ??= []).Add(waiter);
            return waiter.Task;
        }
    }

    /// <summary>Blocking form for non-async callers; false when the timeout passed with the start still in flight.</summary>
    public bool WaitUntilFinished(TimeSpan timeout) => WaitUntilFinishedAsync().Wait(timeout);
}

/// <summary>
/// One capture engine is used for exactly one recording. Once stopping begins, queued frame callbacks stay rejected
/// permanently instead of becoming live again after the engine returns from stopping.
/// </summary>
public sealed class RecorderCaptureLifecycle
{
    private enum State { Idle, Starting, Running, Stopped }

    private State _state = State.Idle;

    public bool AcceptsSamples => _state is State.Starting or State.Running;
    public bool IsRunning => _state == State.Running;

    public bool BeginStart()
    {
        if (_state != State.Idle) return false;
        _state = State.Starting;
        return true;
    }

    public bool DidStart()
    {
        if (_state != State.Starting) return false;
        _state = State.Running;
        return true;
    }

    public void Stop() => _state = State.Stopped;
}

/// <summary>
/// Removes pauses from the recording's clock without stopping and rebuilding the capture. Samples inside a pause are discarded;
/// everything after it moves back by exactly the time that was left out. Not thread safe by itself (see <see cref="RecorderPauseClock"/>).
/// </summary>
public sealed class RecorderPauseTimeline
{
    private readonly List<(double Start, double End)> _intervals = [];
    private double? _pauseStart;

    public bool IsPaused => _pauseStart is not null;

    public bool Pause(double time)
    {
        if (!double.IsFinite(time) || _pauseStart is not null) return false;
        _pauseStart = time;
        return true;
    }

    public bool Resume(double time)
    {
        if (!double.IsFinite(time) || _pauseStart is not { } start) return false;
        _intervals.Add((start, Math.Max(start, time)));
        _pauseStart = null;
        return true;
    }

    /// <summary>Time on the finished recording. While a pause is open this stays fixed at the instant the pause began.</summary>
    public double Elapsed(double origin, double time)
    {
        if (!double.IsFinite(origin) || !double.IsFinite(time) || !(time > origin)) return 0;
        return Math.Max(0, time - origin - ExcludedDuration(origin, time));
    }

    /// <summary>
    /// Maps a captured sample onto the compact recording timeline. An audio buffer that crosses a pause boundary is dropped whole,
    /// avoiding overlap with the first buffer after recording resumes. Null when the sample does not belong on the timeline.
    /// </summary>
    public double? SampleTime(double start, double duration, double origin)
    {
        if (!double.IsFinite(start) || !double.IsFinite(duration) || !double.IsFinite(origin) || start < origin) return null;
        var end = start + Math.Max(0, duration);
        if (OverlapsPause(start, end)) return null;
        return Elapsed(origin, start);
    }

    /// <summary>Maps pointer and typing events. Events that happened while paused never become edits, clicks or typing zooms later.</summary>
    public double? EventTime(double time, double origin)
    {
        if (!double.IsFinite(time) || !double.IsFinite(origin) || OverlapsPause(time, time)) return null;
        return Elapsed(origin, time);
    }

    private double ExcludedDuration(double lower, double upper)
    {
        var closed = 0.0;
        foreach (var (start, end) in _intervals)
            closed += Math.Max(0, Math.Min(upper, end) - Math.Max(lower, start));
        if (_pauseStart is not { } open) return closed;
        return closed + Math.Max(0, upper - Math.Max(lower, open));
    }

    private bool OverlapsPause(double start, double end)
    {
        var isInstant = end <= start;
        foreach (var (pauseStart, pauseEnd) in _intervals)
        {
            if (isInstant ? start >= pauseStart && start < pauseEnd : start < pauseEnd && end > pauseStart) return true;
        }
        if (_pauseStart is not { } open) return false;
        return isInstant ? start >= open : end > open;
    }
}

/// <summary>
/// One origin and pause state for the writer, event samplers and elapsed display. It exists only for the lifetime of one
/// recording; starting a later source must never rebase events against that source's startup time. Thread safe.
/// </summary>
public sealed class RecorderPauseClock
{
    private readonly object _lock = new();
    private readonly RecorderPauseTimeline _timeline = new();
    private double? _origin;

    public bool IsPaused
    {
        get { lock (_lock) return _timeline.IsPaused; }
    }

    /// <summary>Fixes the recording's origin once; a later call (another source starting) cannot move it.</summary>
    public bool Begin(double time)
    {
        lock (_lock)
        {
            if (_origin is not null || !double.IsFinite(time)) return false;
            _origin = time;
            return true;
        }
    }

    public bool Pause(double time)
    {
        lock (_lock) return _origin is not null && _timeline.Pause(time);
    }

    public bool Resume(double time)
    {
        lock (_lock) return _timeline.Resume(time);
    }

    public double Elapsed(double time)
    {
        lock (_lock) return _origin is { } origin ? _timeline.Elapsed(origin, time) : 0;
    }

    public double? SampleTime(double start, double duration)
    {
        lock (_lock) return _origin is { } origin ? _timeline.SampleTime(start, duration, origin) : null;
    }

    public double? EventTime(double time)
    {
        lock (_lock) return _origin is { } origin && time >= origin ? _timeline.EventTime(time, origin) : null;
    }
}
