using Godot;

namespace WeatherVisGodot.UI;

/// <summary>
/// Rotating arc shown while a job's progress is unknown (A-15). Drawn in
/// code because it animates every frame; its size and place come from the
/// scene. Only spins while visible.
/// </summary>
public partial class Spinner : Control
{
    [Export] public Color ArcColor { get; set; } = new(0.35f, 0.65f, 1.0f);
    [Export] public float Width { get; set; } = 4f;
    [Export] public float TurnsPerSecond { get; set; } = 1.2f;

    private float _angle;

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree()) return;
        _angle = Mathf.Wrap(_angle + (float)delta * TurnsPerSecond * Mathf.Tau, 0, Mathf.Tau);
        QueueRedraw();
    }

    public override void _Draw()
    {
        float r = Mathf.Min(Size.X, Size.Y) * 0.5f - Width;
        if (r <= 0) return;
        var c = Size * 0.5f;
        DrawArc(c, r, 0, Mathf.Tau, 48, new Color(ArcColor, 0.18f), Width, true);
        DrawArc(c, r, _angle, _angle + Mathf.Tau * 0.3f, 24, ArcColor, Width, true);
    }
}
