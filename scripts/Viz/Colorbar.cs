using Godot;

namespace WeatherVisGodot.Viz;

/// <summary>
/// Value-range bar of one visualization cell (SPEC: Label + EarthModel +
/// Colorbar). The bar itself is a static viridis ramp
/// (<c>shaders/colorbar.gdshader</c>); this script only owns the numeric
/// min/max labels, which <see cref="Visualization"/> refreshes per channel.
/// </summary>
public partial class Colorbar : HBoxContainer
{
    private static readonly Shader BarShader =
        GD.Load<Shader>("res://shaders/colorbar.gdshader");

    private Label _minLabel = null!;
    private Label _maxLabel = null!;
    private ColorRect _bar = null!;

    public override void _Ready()
    {
        _minLabel = GetNode<Label>("MinLabel");
        _bar = GetNode<ColorRect>("Bar");
        _maxLabel = GetNode<Label>("MaxLabel");
        _bar.Material = new ShaderMaterial { Shader = BarShader };
    }

    /// <summary>Shows the channel range, or em-dashes when there is no data.</summary>
    public void SetRange(double min, double max, bool hasData)
    {
        if (_minLabel is null) return; // _Ready has not run yet.
        _minLabel.Text = hasData ? min.ToString("g4") : "—";
        _maxLabel.Text = hasData ? max.ToString("g4") : "—";
        _bar.Visible = hasData;
    }
}
