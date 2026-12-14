// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream UI/MenuPanel/FanControlSection.swift: the panel's fan section: the fans, the mode picker, the manual speed or curve, Max
// fans (Windows-only), resume, and what happened when control ended. The controls are built once and updated in place, so a refresh every two
// seconds never interrupts a drag or an open list.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Notchly.App.Platform.Helper;
using Notchly.Core.Fans;
using Notchly.Core.Helper;
using Notchly.Core.Settings;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Notchly.App.Fans;

internal sealed class PanelFanControl
{
    private static readonly Brush Problem = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A));

    private readonly StackPanel _host;
    private readonly SettingsStore _settings;
    private readonly HelperClient _helper;
    private readonly Action _openSettings;
    private FanControlService? _service;

    private TextBlock? _status, _fans, _message, _levelText;
    private StackPanel? _controls, _manual, _curve;
    private readonly Dictionary<FanControlMode, System.Windows.Controls.Primitives.ToggleButton> _modes = [];
    private Slider? _level;
    private FanCurveEditor? _editor;
    private Button? _apply, _max, _return, _setUp;
    private CheckBox? _resume;
    private bool _updating;

    public PanelFanControl(StackPanel host, SettingsStore settings, HelperClient helper, Action openSettings)
    {
        _host = host;
        _settings = settings;
        _helper = helper;
        _openSettings = openSettings;
    }

    public void Show(FanControlService? service)
    {
        Hide();
        if (service is null || !_settings.GetBool(DefaultsKey.PanelShowFanControl)) return;
        _service = service;
        Build();
        service.Changed += Update;
        service.SetPanelVisible(true);
        Update();
    }

    public void Hide()
    {
        if (_service is not null)
        {
            _service.Changed -= Update;
            _service.SetPanelVisible(false);
            _service = null;
        }
        _host.Children.Clear();
        _modes.Clear();
    }

    private FanControlMode Mode => FanControlConfiguration.ParseStoredMode(_settings.GetString(DefaultsKey.FanControlMode));

    private int Level
    {
        get
        {
            var stored = Math.Clamp(_settings.GetInt(DefaultsKey.FanControlCoolingLevel, FanControlPolicy.DefaultCoolingLevel), 0, 100);
            return (stored + FanControlPolicy.CoolingLevelStep - 1) / FanControlPolicy.CoolingLevelStep * FanControlPolicy.CoolingLevelStep;
        }
    }

    private static TextBlock Line(double size = 12, double opacity = 1) => new() { FontSize = size, Opacity = opacity, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };

    private static Button Wide(string text, bool primary = false) => new()
    {
        Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0),
        Appearance = primary ? ControlAppearance.Primary : ControlAppearance.Secondary,
    };

    private void Build()
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        title.Children.Add(new TextBlock { Text = "Fan control", FontSize = 12, Opacity = 0.7 });
        title.Children.Add(new TextBlock { Text = "Beta", FontSize = 10, Opacity = 0.55, Margin = new Thickness(6, 1, 0, 0) });
        _host.Children.Add(title);

        var stack = new StackPanel();
        _status = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold };
        stack.Children.Add(_status);
        _fans = Line(11.5, 0.85);
        stack.Children.Add(_fans);
        _message = Line(11);
        stack.Children.Add(_message);
        _setUp = Wide("Set up the helper");
        _setUp.Click += (_, _) => _openSettings();
        stack.Children.Add(_setUp);

        _controls = new StackPanel();
        var picker = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 4) };
        foreach (var (mode, label) in new[] { (FanControlMode.System, "System"), (FanControlMode.Manual, "Manual"), (FanControlMode.Curve, "Curve") })
        {
            var button = new System.Windows.Controls.Primitives.ToggleButton { Content = label, FontSize = 12, Padding = new Thickness(4) };
            button.Click += (_, _) => Choose(mode);
            _modes[mode] = button;
            picker.Children.Add(button);
        }
        _controls.Children.Add(picker);

        _manual = new StackPanel();
        _levelText = Line(11);
        _manual.Children.Add(_levelText);
        _level = new Slider { Minimum = 0, Maximum = 100, TickFrequency = FanControlPolicy.CoolingLevelStep, IsSnapToTickEnabled = true, Value = Level };
        System.Windows.Automation.AutomationProperties.SetName(_level, "Fan speed");
        _level.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            _settings.Set(DefaultsKey.FanControlCoolingLevel, (int)Math.Round(e.NewValue));
            Update();
        };
        _manual.Children.Add(_level);
        _controls.Children.Add(_manual);

        _curve = new StackPanel();
        _editor = new FanCurveEditor(_settings, () => Update());
        _curve.Children.Add(_editor);
        _controls.Children.Add(_curve);

        _apply = Wide("Apply", primary: true);
        _apply.Click += (_, _) =>
        {
            if (_service is null || _editor is null) return;
            _service.Session.Apply(Mode == FanControlMode.Curve ? FanControlConfiguration.Curve([.. _editor.Curves]) : FanControlConfiguration.Manual(Level));
        };
        _controls.Children.Add(_apply);
        _max = Wide("Max fans");
        _max.Click += (_, _) => _service?.Session.Apply(FanControlConfiguration.Maximum);
        _controls.Children.Add(_max);
        _return = Wide("Use system control");
        _return.Click += (_, _) => _service?.Session.ReturnToSystem();
        _controls.Children.Add(_return);

        _resume = new CheckBox { Content = "Resume after restart or sleep", FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
        _resume.Click += (_, _) =>
        {
            _settings.Set(DefaultsKey.FanControlResume, _resume.IsChecked == true);
            _service?.Session.ResumePreferenceDidChange();
        };
        _controls.Children.Add(_resume);

        var caution = Line(10.5, 0.6);
        caution.Text = "Control stays active until you return to System. It returns automatically if Notchly closes, the PC sleeps, sensor readings fail or the chips run too hot. " +
                       "While a manual speed or a curve that follows graphics is active, the graphics card is read and stays awake.";
        _controls.Children.Add(caution);
        stack.Children.Add(_controls);

        _host.Children.Add(new Card { Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), Content = stack });
    }

    /// <summary>Picking a mode shows its controls; only System acts at once (it gives the fans back), the others wait for Apply.</summary>
    private void Choose(FanControlMode mode)
    {
        _settings.Set(DefaultsKey.FanControlMode, FanControlConfiguration.StoredMode(mode));
        if (mode == FanControlMode.System && _service is { } service)
        {
            if (service.Session.Snapshot.IsCooling) service.Session.ReturnToSystem();
            else service.Session.ForgetResume();
        }
        Update();
    }

    private void Update()
    {
        if (_service is not { } service || _status is null) return;
        _updating = true;
        try
        {
            var session = service.Session;
            var snapshot = session.Snapshot;
            var installed = HelperClient.IsInstalled();
            var state = _helper.State;
            var unsupported = state == HelperState.Connected && !_helper.HasFanControl;

            _status.Text = Status(snapshot);
            _fans!.Text = snapshot.Fans.Count == 0 ? "" : string.Join("\n", snapshot.Fans.Select(f =>
                $"{(f.Index == 0 ? "Processor fan" : "Graphics fan")}  ·  {f.ActualRpm:N0} rpm" + (f.TargetRpm > 0 ? $"  (target {f.TargetRpm:N0})" : "")));
            _fans.Visibility = _fans.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            var (message, isError) = Message(session, installed, state, unsupported);
            _message!.Text = message ?? "";
            _message.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
            if (isError) _message.Foreground = Problem;
            else _message.ClearValue(TextBlock.ForegroundProperty);

            _setUp!.Visibility = !installed || HelperClientPolicy.OffersReinstall(state) ? Visibility.Visible : Visibility.Collapsed;
            _controls!.Visibility = installed && !unsupported && !HelperClientPolicy.OffersReinstall(state) && snapshot.Fans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var mode = Mode;
            foreach (var (value, button) in _modes) button.IsChecked = value == mode;
            _manual!.Visibility = mode == FanControlMode.Manual ? Visibility.Visible : Visibility.Collapsed;
            _curve!.Visibility = mode == FanControlMode.Curve ? Visibility.Visible : Visibility.Collapsed;
            if (_level!.IsMouseCaptureWithin == false) _level.Value = Level;
            _levelText!.Text = $"Fan speed  {Level}%";

            var readings = _helper.Readings is { } push ? FanControlPolicy.FromSensors(push.Temperatures) : snapshot.Temperatures ?? [];
            if (mode == FanControlMode.Curve && readings.Count > 0) _editor!.SetTemperatures(readings);
            var available = readings.Select(r => r.Source).ToHashSet();
            var curveCanRun = FanControlPolicy.ValidCurves(_editor!.Curves) && (available.Count == 0 || _editor.Curves.All(c => available.Contains(c.Sensor)));

            _apply!.Visibility = mode == FanControlMode.System ? Visibility.Collapsed : Visibility.Visible;
            _apply.Content = mode == FanControlMode.Curve ? "Apply fan curve" : "Apply manual control";
            _apply.IsEnabled = !session.IsWorking && (mode != FanControlMode.Curve || curveCanRun);
            _max!.IsEnabled = !session.IsWorking && snapshot.Configuration?.Mode != FanControlMode.Max;
            _return!.Visibility = snapshot.IsCooling ? Visibility.Visible : Visibility.Collapsed;
            _return.IsEnabled = !session.IsWorking;
            _resume!.Visibility = mode == FanControlMode.System ? Visibility.Collapsed : Visibility.Visible;
            _resume.IsChecked = _settings.GetBool(DefaultsKey.FanControlResume);
        }
        finally { _updating = false; }
    }

    private static string Status(FanControlSnapshot snapshot)
    {
        if (!snapshot.IsCooling) return "System";
        var level = snapshot.CoolingLevel ?? FanControlPolicy.DefaultCoolingLevel;
        return snapshot.Configuration?.Mode switch
        {
            FanControlMode.Max => "Max fans",
            FanControlMode.Curve => $"Curve  ·  {level}%",
            _ => $"Manual  ·  {level}%",
        };
    }

    private static (string? Text, bool IsError) Message(FanSessionCoordinator session, bool installed, HelperState state, bool unsupported)
    {
        if (!installed) return ("Fan control needs the elevated helper, installed once from Settings.", false);
        if (state == HelperState.VersionMismatch) return ("The helper is from another version of Notchly. Update it in Settings.", true);
        if (state == HelperState.Refused) return ("The helper was installed for another copy of Notchly. Reinstall it in Settings.", true);
        if (unsupported) return ("Fan control is not available on this PC.", false);
        switch (session.Error)
        {
            case FanControlErrorCode.AlreadyControlled: return ("Another program is controlling the fans. Return it to system control first.", true);
            case FanControlErrorCode.UnsupportedHardware: return ("Fan control is not available on this PC.", true);
            case FanControlErrorCode.HelperUnavailable: return ("The helper did not answer. Try again.", true);
            case FanControlErrorCode.ControlFailed:
                return (session.Snapshot.StopReason == FanControlStopReason.ThermalPressure
                    ? "The chips are too hot to take over the fans; the system keeps them."
                    : "The fans returned to system control because the requested control could not be verified.", true);
        }
        if (session.ResumeFailed && !session.Snapshot.IsCooling) return ("The kept setting could not be brought back; the system has the fans.", true);
        return session.Snapshot.StopReason switch
        {
            null => (state == HelperState.Connected ? null : "Connecting to the helper…", false),
            FanControlStopReason.TemperatureUnavailable => ("A temperature sensor stopped responding. Fan control returned to System.", false),
            FanControlStopReason.ThermalPressure => ("The chips ran too hot. Fan control returned to System.", false),
            _ => ("Returned to system control because fan control was interrupted.", false),
        };
    }
}
