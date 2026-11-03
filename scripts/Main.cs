using Godot;

namespace WeatherVisGodot;

/// <summary>
/// Application bootstrap. Full layout (TopBar / LeftPanel / RightPanel) is
/// assembled in later plans; this stub only proves the scene boots.
/// </summary>
public partial class Main : Control
{
    public override void _Ready()
    {
        GD.Print("WeatherVisGodot bootstrap ready.");
    }
}
