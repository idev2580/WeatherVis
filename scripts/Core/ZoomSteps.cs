using System;

namespace WeatherVisGodot.Core;

/// <summary>
/// Converts zoom inputs to "zoom-in steps" (+1 = one mouse-wheel notch up),
/// so the mouse wheel, touchpad two-finger scroll and pinch all zoom the same
/// way in the planar and sphere views (A-31, A-32).
/// One step zooms by <see cref="StepFactor"/>.
/// </summary>
public static class ZoomSteps
{
    /// <summary>Magnification of one step (planar zoom ×, sphere distance ÷).</summary>
    public const double StepFactor = 1.0 / 0.9;

    /// <summary>
    /// Mouse wheel notch. <paramref name="factor"/> is Godot's
    /// InputEventMouseButton.Factor (fraction of a notch for precise/smooth
    /// scrolling; 0 means "not provided" = one notch).
    /// </summary>
    public static double FromWheel(bool up, double factor)
    {
        double n = factor > 0 && double.IsFinite(factor) ? factor : 1.0;
        return up ? n : -n;
    }

    /// <summary>
    /// Touchpad two-finger scroll (InputEventPanGesture.Delta.Y). Godot's
    /// scroll views treat +Y like a wheel-down, so +Y zooms out.
    /// </summary>
    public static double FromPan(double deltaY) => double.IsFinite(deltaY) ? -deltaY : 0.0;

    /// <summary>Pinch (InputEventMagnifyGesture.Factor, &gt;1 = spread = zoom in).</summary>
    public static double FromMagnify(double factor) =>
        factor > 0 && double.IsFinite(factor) ? Math.Log(factor) / Math.Log(StepFactor) : 0.0;

    /// <summary>Planar zoom multiplier for <paramref name="steps"/>.</summary>
    public static double MapFactor(double steps) => Math.Pow(StepFactor, steps);

    /// <summary>Sphere camera-distance multiplier for <paramref name="steps"/>.</summary>
    public static double SphereDistanceFactor(double steps) => Math.Pow(StepFactor, -steps);
}
