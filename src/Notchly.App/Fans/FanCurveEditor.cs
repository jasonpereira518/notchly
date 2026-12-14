// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream UI/MenuPanel/FanControlCurveEditor.swift: one rule per temperature sensor, each a small graph whose points can be dragged,
// with exact values below it. Edits are saved as they are made and take effect only when "Apply fan curve" is pressed.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Notchly.Core.Fans;
using Notchly.Core.Monitor;
using Notchly.Core.Settings;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.Fans;

internal sealed class FanCurveEditor : StackPanel
{
    private const double GraphHeight = 96, Dot = 10;
    private static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0x64, 0xD2, 0xFF));
    private static readonly Brush Grid = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));

    private readonly SettingsStore _settings;
    private readonly Action _changed;
    private List<FanControlCurve> _curves = [];
    private IReadOnlyDictionary<FanControlTemperatureSource, double> _temperatures = new Dictionary<FanControlTemperatureSource, double>();
    private readonly List<(FanControlTemperatureSource Source, TextBlock Label)> _readouts = [];
    private (int Curve, int Point)? _dragging;

    public FanCurveEditor(SettingsStore settings, Action changed)
    {
        _settings = settings;
        _changed = changed;
        Load();
    }

    public IReadOnlyList<FanControlCurve> Curves => _curves;

    /// <summary>Reads the stored curves again (the default when the stored value is damaged).</summary>
    public void Load()
    {
        _curves = [.. FanControlConfiguration.DecodeCurves(_settings.GetString(DefaultsKey.FanControlCurves)) ?? [FanControlConfiguration.DefaultCurve]];
        Build();
    }

    /// <summary>New sensor readings: only the numbers change, so nothing being edited is disturbed.</summary>
    public void SetTemperatures(IReadOnlyList<FanControlTemperatureReading> readings)
    {
        var next = readings.GroupBy(r => r.Source).ToDictionary(g => g.Key, g => g.Last().Celsius);
        var sensorsChanged = !next.Keys.ToHashSet().SetEquals(_temperatures.Keys);
        _temperatures = next;
        if (sensorsChanged && _dragging is null) Build();
        else foreach (var (source, label) in _readouts) label.Text = Format(source);
    }

    private string Format(FanControlTemperatureSource source) => _temperatures.TryGetValue(source, out var celsius)
        ? TemperatureSupport.Format(celsius, TemperatureSupport.ParseUnit(_settings.GetString(DefaultsKey.TemperatureUnit)))
        : "";

    public static string SensorName(FanControlTemperatureSource source) => source switch
    {
        FanControlTemperatureSource.AverageSoC => "Average of both chips",
        FanControlTemperatureSource.HottestSoC => "Hottest of both chips",
        FanControlTemperatureSource.AverageCPU => "Average processor core",
        FanControlTemperatureSource.HottestCPU => "Hottest processor core",
        _ => "Graphics",
    };

    private void Save(List<FanControlCurve> curves)
    {
        if (!FanControlPolicy.ValidCurves(curves)) return;
        _curves = curves;
        _settings.Set(DefaultsKey.FanControlCurves, FanControlConfiguration.EncodeCurves(curves));
        _changed();
    }

    private void ReplacePoints(int curve, IReadOnlyList<FanControlCurvePoint> points)
    {
        var next = _curves.ToList();
        next[curve] = next[curve] with { Points = points };
        Save(next);
    }

    private void Build()
    {
        Children.Clear();
        _readouts.Clear();
        for (var index = 0; index < _curves.Count; index++) Children.Add(Rule(index));
        if (FanControlPolicy.NextSource(_curves, [.. _temperatures.Keys]) is { } source)
        {
            var add = Small("Add sensor");
            add.Click += (_, _) => { Save([.. _curves, new FanControlCurve(source, FanControlConfiguration.DefaultCurve.Points)]); Build(); };
            Children.Add(add);
        }
    }

    private static Button Small(string text) => new() { Content = text, FontSize = 11, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 4, 6, 0), HorizontalAlignment = HorizontalAlignment.Left };

    private FrameworkElement Rule(int index)
    {
        var curve = _curves[index];
        var block = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };

        var head = new DockPanel();
        if (_curves.Count > 1)
        {
            var remove = Small("Remove sensor");
            remove.Click += (_, _) => { Save([.. _curves.Where((_, i) => i != index)]); Build(); };
            DockPanel.SetDock(remove, Dock.Right);
            head.Children.Add(remove);
        }
        var readout = new TextBlock { Text = Format(curve.Sensor), FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        DockPanel.SetDock(readout, Dock.Right);
        head.Children.Add(readout);
        _readouts.Add((curve.Sensor, readout));
        var sensor = new ComboBox { FontSize = 11, SelectedValuePath = "Tag" };
        foreach (var option in FanControlPolicy.SourceOptions(_curves, index, [.. _temperatures.Keys]))
            sensor.Items.Add(new ComboBoxItem { Content = SensorName(option), Tag = option });
        sensor.SelectedValue = curve.Sensor;
        sensor.SelectionChanged += (_, _) =>
        {
            if (sensor.SelectedValue is not FanControlTemperatureSource chosen || chosen == _curves[index].Sensor) return;
            var next = _curves.ToList();
            next[index] = next[index] with { Sensor = chosen };
            Save(next);
            Build();
        };
        head.Children.Add(sensor);
        block.Children.Add(head);

        var graph = new Canvas { Height = GraphHeight, Margin = new Thickness(Dot / 2, 8, Dot / 2, 4), Background = Brushes.Transparent, ClipToBounds = false };
        var values = new TextBlock[curve.Points.Count];
        graph.SizeChanged += (_, _) => Draw(graph, index);
        graph.MouseLeftButtonDown += (_, e) =>
        {
            var at = e.GetPosition(graph);
            var points = _curves[index].Points;
            var nearest = Enumerable.Range(0, points.Count).MinBy(i => (Position(points[i], graph) - at).LengthSquared);
            _dragging = (index, nearest);
            graph.CaptureMouse();
        };
        graph.MouseMove += (_, e) =>
        {
            if (_dragging is not { } drag || drag.Curve != index || e.LeftButton != MouseButtonState.Pressed || graph.ActualWidth <= 0) return;
            var at = e.GetPosition(graph);
            var temperature = FanControlPolicy.MinimumCurveTemperature + at.X / graph.ActualWidth * (FanControlPolicy.MaximumCurveTemperature - FanControlPolicy.MinimumCurveTemperature);
            var level = (1 - at.Y / GraphHeight) * FanControlPolicy.MaximumCoolingLevel;
            ReplacePoints(index, FanControlPolicy.MovingPoint(_curves[index].Points, drag.Point, temperature, level));
            Draw(graph, index);
            values[drag.Point].Text = Describe(_curves[index].Points[drag.Point]);
        };
        graph.MouseLeftButtonUp += (_, _) => { _dragging = null; graph.ReleaseMouseCapture(); };
        graph.LostMouseCapture += (_, _) => _dragging = null;
        System.Windows.Automation.AutomationProperties.SetName(graph, "Temperature and fan speed curve");
        block.Children.Add(graph);

        for (var point = 0; point < curve.Points.Count; point++) block.Children.Add(PointRow(index, point, values));

        var addPoint = Small("Add point");
        addPoint.IsEnabled = FanControlPolicy.AddingCurvePoint(curve.Points) is not null;
        addPoint.Click += (_, _) =>
        {
            if (FanControlPolicy.AddingCurvePoint(_curves[index].Points) is { } points) ReplacePoints(index, points);
            Build();
        };
        block.Children.Add(addPoint);
        return block;
    }

    private static string Describe(FanControlCurvePoint point) => $"{point.Temperature}°C  →  {point.CoolingLevel}%";

    private FrameworkElement PointRow(int curve, int point, TextBlock[] values)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
        var value = new TextBlock { Text = Describe(_curves[curve].Points[point]), FontSize = 11, Width = 104, VerticalAlignment = VerticalAlignment.Center };
        values[point] = value;
        row.Children.Add(value);

        void Nudge(string label, string name, int temperature, int level)
        {
            var button = new Button { Content = label, FontSize = 10, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 3, 0), MinWidth = 30 };
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.ToolTip = name;
            button.Click += (_, _) =>
            {
                var now = _curves[curve].Points[point];
                ReplacePoints(curve, FanControlPolicy.MovingPoint(_curves[curve].Points, point, now.Temperature + temperature, now.CoolingLevel + level));
                Build();
            };
            row.Children.Add(button);
        }

        Nudge("−°", "Lower temperature", -1, 0);
        Nudge("+°", "Raise temperature", 1, 0);
        Nudge("−%", "Slower fans", 0, -FanControlPolicy.CoolingLevelStep);
        Nudge("+%", "Faster fans", 0, FanControlPolicy.CoolingLevelStep);
        if (_curves[curve].Points.Count > FanControlPolicy.MinimumCurvePointCount)
        {
            var remove = new Button { Content = "×", FontSize = 11, Padding = new Thickness(6, 0, 6, 1), ToolTip = "Remove point" };
            System.Windows.Automation.AutomationProperties.SetName(remove, "Remove point");
            remove.Click += (_, _) => { ReplacePoints(curve, [.. _curves[curve].Points.Where((_, i) => i != point)]); Build(); };
            row.Children.Add(remove);
        }
        return row;
    }

    private static Point Position(FanControlCurvePoint point, Canvas graph)
    {
        var x = (point.Temperature - FanControlPolicy.MinimumCurveTemperature) / (double)(FanControlPolicy.MaximumCurveTemperature - FanControlPolicy.MinimumCurveTemperature) * graph.ActualWidth;
        return new Point(x, (1 - point.CoolingLevel / 100.0) * GraphHeight);
    }

    private void Draw(Canvas graph, int index)
    {
        graph.Children.Clear();
        if (graph.ActualWidth <= 0 || index >= _curves.Count) return;
        foreach (var level in new[] { 0.0, 0.5, 1.0 })
            graph.Children.Add(new System.Windows.Shapes.Line { X1 = 0, X2 = graph.ActualWidth, Y1 = level * GraphHeight, Y2 = level * GraphHeight, Stroke = Grid, StrokeThickness = 1 });
        var points = _curves[index].Points;
        var line = new Polyline { Stroke = Line, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        // The curve holds its first level below the first point and its last above the last.
        line.Points.Add(new Point(0, Position(points[0], graph).Y));
        foreach (var point in points) line.Points.Add(Position(point, graph));
        line.Points.Add(new Point(graph.ActualWidth, Position(points[^1], graph).Y));
        graph.Children.Add(line);
        foreach (var point in points)
        {
            var at = Position(point, graph);
            var dot = new Ellipse { Width = Dot, Height = Dot, Fill = Line };
            Canvas.SetLeft(dot, at.X - Dot / 2);
            Canvas.SetTop(dot, at.Y - Dot / 2);
            graph.Children.Add(dot);
        }
    }
}
