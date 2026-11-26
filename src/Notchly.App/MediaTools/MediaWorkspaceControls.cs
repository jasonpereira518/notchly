// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the small control builders the media workspace's option cards are made of (a labelled row, a choice, a slider with its
// value, a toggle, a text field), so the window's code reads as the options it offers.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Notchly.App.MediaTools;

internal sealed partial class MediaWorkspaceWindow
{
    private static TextBlock Text(string text, double size = 13, FontWeight? weight = null, double opacity = 1)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Opacity = opacity, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return block;
    }

    private static Border Card(UIElement content, Thickness? margin = null) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0x1C, 255, 255, 255)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14, 12, 14, 12),
        Margin = margin ?? new Thickness(0, 0, 0, 10),
        Child = content,
    };

    /// <summary>A row with its label on the left and the control on the right, and an optional line of help beneath.</summary>
    private static FrameworkElement Row(string label, UIElement control, string? hint = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var name = Text(label);
        name.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(name);
        Grid.SetColumn((FrameworkElement)control, 1);
        grid.Children.Add(control);
        if (hint is null) return grid;
        var stack = new StackPanel();
        stack.Children.Add(grid);
        var help = Text(hint, 11, opacity: 0.6);
        help.Margin = new Thickness(160, 0, 0, 2);
        stack.Children.Add(help);
        return stack;
    }

    private static ComboBox Choice<T>(IReadOnlyList<(T Value, string Label)> items, T current, Action<T> changed) where T : notnull
    {
        var box = new ComboBox { MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (value, label) in items) box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        for (var i = 0; i < items.Count; i++) if (EqualityComparer<T>.Default.Equals(items[i].Value, current)) box.SelectedIndex = i;
        if (box.SelectedIndex < 0 && items.Count > 0) box.SelectedIndex = 0;
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: T value }) changed(value); };
        return box;
    }

    /// <summary>A slider with its value written beside it (<paramref name="format"/> turns the value into text).</summary>
    private static StackPanel SliderRow(double minimum, double maximum, double value, Func<double, string> format, Action<double> changed, double step = 0)
    {
        var slider = new Slider { Minimum = minimum, Maximum = maximum, Value = Math.Min(maximum, Math.Max(minimum, value)), Width = 220, VerticalAlignment = VerticalAlignment.Center };
        if (step > 0) { slider.TickFrequency = step; slider.IsSnapToTickEnabled = true; }
        var label = Text(format(slider.Value), 12, opacity: 0.8);
        label.Margin = new Thickness(10, 0, 0, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        slider.ValueChanged += (_, e) => { label.Text = format(e.NewValue); changed(e.NewValue); };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(slider);
        panel.Children.Add(label);
        panel.Tag = slider;
        return panel;
    }

    private static CheckBox Toggle(string label, bool value, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = value };
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    private static TextBox Field(string value, Action<string> changed, double width = 220, string? placeholder = null)
    {
        var box = new TextBox { Text = value, Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        if (placeholder is not null && box is Wpf.Ui.Controls.TextBox) { }
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }

    private static Button Action_(string label, Action click, bool primary = false)
    {
        var button = new Wpf.Ui.Controls.Button { Content = label, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Appearance = primary ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary };
        button.Click += (_, _) => click();
        return button;
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:0.##} GB",
        >= 1_000_000 => $"{bytes / 1e6:0.#} MB",
        >= 1_000 => $"{bytes / 1e3:0} KB",
        _ => $"{bytes} bytes",
    };

    private static string Clock(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}.{span.Milliseconds / 100}" : $"{span.Minutes}:{span.Seconds:00}.{span.Milliseconds / 100}";
    }
}
