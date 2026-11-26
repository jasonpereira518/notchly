// SPDX-License-Identifier: GPL-3.0-or-later
// Types the recorder's Core slices share (upstream: RecorderMotion.Sample / Click and the pointer-smoothing enum). They live in one
// small file so the pointer track (session slice), the motion maths (motion slice) and the edit document agree on one shape.
namespace Notchly.Core.Recorder;

/// <summary>The pointer images Windows recordings draw. <see cref="PointerSample.ShapeIndex"/> is the enum's integer value.</summary>
public enum PointerShape { Arrow = 0, IBeam = 1, Hand = 2, Cross = 3 }

/// <summary>
/// One reading of the pointer. <see cref="Time"/> is seconds from the start of the recording (pauses already removed), X and Y are
/// 0...1 inside the recorded area with a top-left origin, so a later crop or export size cannot invalidate the track.
/// </summary>
public readonly record struct PointerSample(double Time, double X, double Y, int ShapeIndex = 0, bool IsVisible = true);

/// <summary>A button press or release at <see cref="Time"/> seconds.</summary>
public readonly record struct PointerClick(double Time, bool IsDown);

/// <summary>How hard the pointer path is smoothed; the raw value is what the edit document stores.</summary>
public enum PointerSmoothing { Off, Light, Smooth, Cinematic }

public static class PointerSmoothings
{
    public static string Raw(this PointerSmoothing value) => value switch
    {
        PointerSmoothing.Off => "off",
        PointerSmoothing.Light => "light",
        PointerSmoothing.Cinematic => "cinematic",
        _ => "smooth",
    };

    /// <summary>Unknown text falls back to the default, smooth.</summary>
    public static PointerSmoothing Parse(string? raw) => raw switch
    {
        "off" => PointerSmoothing.Off,
        "light" => PointerSmoothing.Light,
        "cinematic" => PointerSmoothing.Cinematic,
        _ => PointerSmoothing.Smooth,
    };
}
