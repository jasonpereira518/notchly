// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's RecorderIndicator (the floating pill) and CaptureRegionGuide (the dimmed screen round the recorded area). Both
// are click-through or no-activate windows that never take the focus and are left out of every capture, so neither shows in the video.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Notchly.App.Platform;
using Notchly.App.Platform.Windowing;
using Cursors = System.Windows.Input.Cursors;

namespace Notchly.App.Recorder;

/// <summary>The 150 x 32 pill: a pulsing red dot, the elapsed time, pause and stop. Sits under the top edge of the recorded display.</summary>
internal sealed class RecorderPill : Window
{
    public const double PillWidth = 150, PillHeight = 32;
    private readonly TextBlock _time = new()
    {
        Text = "0:00", Foreground = Brushes.White, FontSize = 13, FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0), MinWidth = 44,
    };
    private readonly Ellipse _dot = new() { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)), VerticalAlignment = VerticalAlignment.Center };
    private readonly Path _pauseGlyph = new() { Fill = Brushes.White, Stretch = Stretch.None };
    private bool _paused;

    public RecorderPill(Action togglePause, Action stop)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = PillWidth + 16;
        Height = PillHeight + 16;
        Left = -32000;
        Top = -32000;
        Title = "Recording";
        _dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

        _pauseGlyph.Data = PauseGeometry;
        var pause = Button(_pauseGlyph, togglePause);
        var stopGlyph = new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = Brushes.White };
        var stopButton = Button(stopGlyph, stop);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(_dot);
        row.Children.Add(_time);
        row.Children.Add(pause);
        row.Children.Add(stopButton);
        Content = new Border
        {
            Margin = new Thickness(8), Padding = new Thickness(12, 0, 6, 0), Width = PillWidth, Height = PillHeight, CornerRadius = new CornerRadius(PillHeight / 2),
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1C, 0x1C, 0x1E)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.45 }, Child = row,
        };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Native.AddExStyle(handle, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            Native.SetWindowDisplayAffinity(handle, Native.WDA_EXCLUDEFROMCAPTURE);
        };
    }

    private static readonly Geometry PauseGeometry = Geometry.Parse("M0,0 L3,0 L3,10 L0,10 Z M7,0 L10,0 L10,10 L7,10 Z");
    private static readonly Geometry PlayGeometry = Geometry.Parse("M0,0 L10,5 L0,10 Z");

    private static Border Button(UIElement glyph, Action action)
    {
        var button = new Border
        {
            Width = 28, Height = 24, Margin = new Thickness(2, 0, 0, 0), CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand,
            Background = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)),
            Child = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { glyph } },
        };
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x48, 255, 255, 255));
        button.MouseLeave += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255));
        button.MouseLeftButtonUp += (_, _) => action();
        return button;
    }

    /// <summary>Shows the elapsed time as m:ss, or h:mm:ss past an hour.</summary>
    public void SetElapsed(string label) => _time.Text = label;

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _pauseGlyph.Data = paused ? PlayGeometry : PauseGeometry;
        _dot.Opacity = paused ? 0.4 : 1;
        if (paused) _dot.BeginAnimation(OpacityProperty, null);
        else _dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        if (paused) _dot.Opacity = 0.4;
    }

    public bool IsPaused => _paused;

    /// <summary>Centres the pill under the top edge of <paramref name="display"/>'s work area (physical pixels).</summary>
    public void PlaceOn(DisplayInfo display)
    {
        Show();
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = (int)(ActualWidth * dpi.DpiScaleX);
        var work = display.WorkArea;
        var x = work.Left + (work.Width - width) / 2;
        var y = work.Top + (int)(2 * dpi.DpiScaleY);
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, Native.HWND_TOPMOST, x, y, 0, 0, 0x0001 | 0x0010);
    }
}

/// <summary>Dims everything outside the recorded area and rings it in blue; click-through, never in the picture.</summary>
internal sealed class RecordingGuideWindow : Window
{
    public RecordingGuideWindow(Native.RECT area, DisplayInfo display)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Left = -32000;
        Top = -32000;
        Width = 100;
        Height = 100;
        Title = "Recording area";
        var scale = display.Scale <= 0 ? 1 : display.Scale;
        var full = new Rect(0, 0, display.Bounds.Width / scale, display.Bounds.Height / scale);
        var hole = new Rect((area.Left - display.Bounds.Left) / scale, (area.Top - display.Bounds.Top) / scale, area.Width / scale, area.Height / scale);
        var dim = new System.Windows.Shapes.Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(0x4D, 0, 0, 0)), IsHitTestVisible = false,
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(hole)),
        };
        var ring = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x2E, 0x8C, 0xFF)), StrokeThickness = 2, IsHitTestVisible = false,
            Width = hole.Width + 4, Height = hole.Height + 4,
        };
        var canvas = new Canvas { IsHitTestVisible = false };
        canvas.Children.Add(dim);
        canvas.Children.Add(ring);
        Canvas.SetLeft(ring, hole.X - 2);
        Canvas.SetTop(ring, hole.Y - 2);
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Native.AddExStyle(handle, Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED);
            Native.SetWindowDisplayAffinity(handle, Native.WDA_EXCLUDEFROMCAPTURE);
            Native.SetWindowPos(handle, Native.HWND_TOPMOST, display.Bounds.Left, display.Bounds.Top, display.Bounds.Width, display.Bounds.Height, 0x0010);
        };
    }
}
