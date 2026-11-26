// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's RecorderZoomLane and the timeline half of RecorderEditorView: the ruler with the sound's waveform and the trim
// handles, then one lane each for cuts, zooms, captions, pictures and blurs. Click or drag the ruler to move the playhead; drag a trim
// handle to trim; drag an item to move it and its edges to resize it (Core's RecorderEditOps keeps every drag legal); Delete removes
// the selected item. The timeline works in the recording's own time.
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Notchly.Core.Recorder;
using Cursors = System.Windows.Input.Cursors;

namespace Notchly.App.Recorder;

internal sealed class RecorderTimelineControl : FrameworkElement
{
    private const double Gutter = 78, RulerHeight = 20, WaveHeight = 46, LaneHeight = 26, Edge = 7;
    private static readonly RecorderLane[] Lanes = [RecorderLane.Cut, RecorderLane.Zoom, RecorderLane.Text, RecorderLane.Image, RecorderLane.Blur];
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private enum Drag { None, Playhead, TrimStart, TrimEnd, Move, ResizeStart, ResizeEnd }

    private RecorderEditorSession? _session;
    private WaveformPeaksView? _wave;
    private Drag _drag;
    private double _grab;
    private double _playhead;

    public RecorderTimelineControl()
    {
        Height = RulerHeight + WaveHeight + LaneHeight * Lanes.Length + 14;
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
    }

    public void Attach(RecorderEditorSession session, WaveformPeaksView? wave)
    {
        if (_session is not null) _session.Changed -= Invalidate;
        _session = session;
        _wave = wave;
        session.Changed += Invalidate;
        InvalidateVisual();
    }

    private void Invalidate() => Dispatcher.BeginInvoke(InvalidateVisual);

    /// <summary>The playhead, in seconds of the recording.</summary>
    public double Playhead
    {
        get => _playhead;
        set { _playhead = value; InvalidateVisual(); }
    }

    public RecorderItemRef? Selected { get; private set; }

    public event Action<double>? Seeked;
    public event Action? SelectionChanged;
    public event Action? Scrubbing;

    public void Select(RecorderItemRef? item)
    {
        Selected = item;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    private double Duration => _session?.Duration ?? 0;
    private double Scale => Duration > 0 ? Math.Max(1, ActualWidth - Gutter - 10) / Duration : 1;
    private double X(double time) => Gutter + time * Scale;
    private double T(double x) => Math.Clamp((x - Gutter) / Scale, 0, Duration);

    private static double LaneTop(int lane) => RulerHeight + WaveHeight + lane * LaneHeight;

    // MARK: Drawing

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_session is null || Duration <= 0) return;
        var document = _session.Document;
        var trim = document.Trim(Duration);
        DrawRuler(dc);
        var waveTop = RulerHeight;
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x28, 255, 255, 255)), null, new Rect(Gutter, waveTop + 2, X(Duration) - Gutter, WaveHeight - 4));
        DrawWave(dc, waveTop);
        // Outside the trim is dimmed, and a cut is struck out on the waveform.
        var dim = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0));
        dc.DrawRectangle(dim, null, new Rect(Gutter, waveTop + 2, Math.Max(0, X(trim.Start) - Gutter), WaveHeight - 4));
        dc.DrawRectangle(dim, null, new Rect(X(trim.End), waveTop + 2, Math.Max(0, X(Duration) - X(trim.End)), WaveHeight - 4));
        foreach (var cut in document.Cuts)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xB0, 0x70, 0x20, 0x20)), null, new Rect(X(cut.Start), waveTop + 2, Math.Max(1, X(cut.End) - X(cut.Start)), WaveHeight - 4));
        var handle = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x3F));
        dc.DrawRoundedRectangle(handle, null, new Rect(X(trim.Start) - 3, waveTop, 6, WaveHeight), 2, 2);
        dc.DrawRoundedRectangle(handle, null, new Rect(X(trim.End) - 3, waveTop, 6, WaveHeight), 2, 2);

        for (var i = 0; i < Lanes.Length; i++)
        {
            var top = LaneTop(i);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(i % 2 == 0 ? 0x14 : 0x0A), 255, 255, 255)), null, new Rect(0, top, ActualWidth, LaneHeight));
            DrawText(dc, LaneName(Lanes[i]), new Point(8, top + 6), Color.FromArgb(0xB0, 255, 255, 255), 11);
            foreach (var item in RecorderEditOps.Items(document, Lanes[i])) DrawItem(dc, item, top);
        }
        var playX = X(Math.Clamp(_playhead, 0, Duration));
        dc.DrawLine(new Pen(Brushes.White, 1.5), new Point(playX, 0), new Point(playX, ActualHeight));
        dc.DrawGeometry(Brushes.White, null, Geometry.Parse($"M{playX - 5},0 L{playX + 5},0 L{playX},8 Z"));
    }

    private static string LaneName(RecorderLane lane) => lane switch
    {
        RecorderLane.Cut => "Cuts", RecorderLane.Zoom => "Zoom", RecorderLane.Text => "Captions", RecorderLane.Image => "Pictures", _ => "Blur",
    };

    private static Color LaneColor(RecorderLane lane) => lane switch
    {
        RecorderLane.Cut => Color.FromRgb(0xC8, 0x4B, 0x4B), RecorderLane.Zoom => Color.FromRgb(0x2E, 0x8C, 0xFF),
        RecorderLane.Text => Color.FromRgb(0x3C, 0xAA, 0x5A), RecorderLane.Image => Color.FromRgb(0x9B, 0x6B, 0xE0), _ => Color.FromRgb(0xE0, 0x93, 0x2E),
    };

    private void DrawItem(DrawingContext dc, RecorderLaneItem item, double top)
    {
        var rect = new Rect(X(item.Start), top + 3, Math.Max(6, X(item.End) - X(item.Start)), LaneHeight - 6);
        var selected = Selected is { } s && s.Lane == item.Ref.Lane && (s.Lane == RecorderLane.Cut ? s.Index == item.Ref.Index : s.Id == item.Ref.Id);
        var color = LaneColor(item.Ref.Lane);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(selected ? (byte)0xE0 : (byte)0xA8, color.R, color.G, color.B)),
            selected ? new Pen(Brushes.White, 1.5) : null, rect, 5, 5);
        dc.PushClip(new RectangleGeometry(rect));
        DrawText(dc, item.Label, new Point(rect.X + 7, rect.Y + 3), Colors.White, 11);
        dc.Pop();
    }

    private void DrawRuler(DrawingContext dc)
    {
        var step = Duration switch { > 1800 => 300.0, > 600 => 60.0, > 120 => 30.0, > 40 => 10.0, > 15 => 5.0, _ => 1.0 };
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)), 1);
        for (var t = 0.0; t <= Duration + 0.001; t += step)
        {
            var x = X(t);
            dc.DrawLine(pen, new Point(x, RulerHeight - 6), new Point(x, RulerHeight));
            DrawText(dc, RecorderSupport.ElapsedLabel((int)t), new Point(x + 3, 2), Color.FromArgb(0x90, 255, 255, 255), 10);
        }
    }

    private void DrawWave(DrawingContext dc, double top)
    {
        if (_wave is null) return;
        var middle = top + WaveHeight / 2;
        var brush = new SolidColorBrush(Color.FromArgb(0xC0, 0x7F, 0xC8, 0xFF));
        var bins = _wave.Bins;
        var width = X(Duration) - Gutter;
        for (var i = 0; i < bins.Length; i++)
        {
            var x = Gutter + width * i / bins.Length;
            var half = Math.Max(0.5, bins[i] * (WaveHeight / 2 - 4));
            dc.DrawRectangle(brush, null, new Rect(x, middle - half, Math.Max(1, width / bins.Length - 0.3), half * 2));
        }
    }

    private static void DrawText(DrawingContext dc, string text, Point at, Color color, double size)
    {
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, new SolidColorBrush(color), 1)
        {
            MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, MaxTextWidth = 400,
        };
        dc.DrawText(formatted, at);
    }

    // MARK: Pointer

    private (RecorderLaneItem Item, Drag Mode)? HitItem(Point point)
    {
        if (_session is null) return null;
        for (var i = 0; i < Lanes.Length; i++)
        {
            var top = LaneTop(i);
            if (point.Y < top || point.Y >= top + LaneHeight) continue;
            foreach (var item in RecorderEditOps.Items(_session.Document, Lanes[i]).Reverse())
            {
                var left = X(item.Start);
                var right = Math.Max(left + 6, X(item.End));
                if (point.X < left - 2 || point.X > right + 2) continue;
                var mode = point.X - left <= Edge ? Drag.ResizeStart : right - point.X <= Edge ? Drag.ResizeEnd : Drag.Move;
                return (item, mode);
            }
        }
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_session is null || Duration <= 0) return;
        var point = e.GetPosition(this);
        var trim = _session.Document.Trim(Duration);
        if (point.Y < LaneTop(0))
        {
            if (point.Y >= RulerHeight && Math.Abs(point.X - X(trim.Start)) <= 6) _drag = Drag.TrimStart;
            else if (point.Y >= RulerHeight && Math.Abs(point.X - X(trim.End)) <= 6) _drag = Drag.TrimEnd;
            else
            {
                _drag = Drag.Playhead;
                Seek(point.X);
                Select(null);
            }
            if (_drag is Drag.TrimStart or Drag.TrimEnd) _session.BeginGesture();
            CaptureMouse();
            return;
        }
        if (HitItem(point) is { } hit)
        {
            Select(hit.Item.Ref);
            _drag = hit.Mode;
            _grab = T(point.X) - hit.Item.Start;
            _session.BeginGesture();
            CaptureMouse();
            Seek(point.X, notify: false);
        }
        else Select(null);
    }

    private void Seek(double x, bool notify = true)
    {
        var time = T(x);
        _playhead = time;
        InvalidateVisual();
        if (notify) Seeked?.Invoke(time);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_session is null || Duration <= 0) return;
        var point = e.GetPosition(this);
        if (_drag == Drag.None)
        {
            var hit = HitItem(point);
            Cursor = hit is { Mode: Drag.ResizeStart or Drag.ResizeEnd } ? Cursors.SizeWE : hit is not null ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }
        var time = T(point.X);
        var document = _session.Document;
        switch (_drag)
        {
            case Drag.Playhead: Seek(point.X); Scrubbing?.Invoke(); break;
            case Drag.TrimStart: _session.Commit(document with { TrimStart = Math.Min(time, document.Trim(Duration).End - 0.2) }); break;
            case Drag.TrimEnd: _session.Commit(document with { TrimEnd = Math.Max(time, document.Trim(Duration).Start + 0.2) }); break;
            case Drag.Move or Drag.ResizeStart or Drag.ResizeEnd when Selected is { } item:
            {
                var next = _drag switch
                {
                    Drag.Move => RecorderEditOps.Move(document, item, time - _grab, Duration),
                    Drag.ResizeStart => RecorderEditOps.Resize(document, item, RecorderTimeline.Edge.Start, time, Duration),
                    _ => RecorderEditOps.Resize(document, item, RecorderTimeline.Edge.End, time, Duration),
                };
                // A cut can merge with a neighbour and shift its place in the list: follow the middle of the one being dragged.
                double? marker = item.Lane == RecorderLane.Cut && item.Index < next.Cuts.Count ? (next.Cuts[item.Index].Start + next.Cuts[item.Index].End) / 2 : null;
                _session.Commit(next);
                if (marker is { } middle)
                {
                    var index = _session.Document.Cuts.ToList().FindIndex(c => middle >= c.Start && middle <= c.End);
                    if (index >= 0) Selected = new RecorderItemRef(RecorderLane.Cut, Guid.Empty, index);
                }
                break;
            }
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag == Drag.None) return;
        if (_drag != Drag.Playhead) _session?.EndGesture();
        _drag = Drag.None;
        ReleaseMouseCapture();
        SelectionChanged?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Delete or Key.Back && Selected is { } item && _session is not null)
        {
            _session.Commit(RecorderEditOps.Remove(_session.Document, item));
            Select(null);
            e.Handled = true;
        }
    }
}

/// <summary>The sound's outline for the timeline: one 0...1 level per bin.</summary>
internal sealed class WaveformPeaksView(float[] bins)
{
    public float[] Bins { get; } = bins;
}
