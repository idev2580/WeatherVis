using Godot;

namespace WeatherVisGodot.UI;

/// <summary>
/// Help dialog (SPEC TopBar MenuBar): static usage guide. No state needed.
/// </summary>
public partial class HelpDialog : AcceptDialog
{
    private const string HelpText =
        "[b]Workflow[/b]\n" +
        "[b]1. Import[/b] — Left panel > Import. Pick a zarr store path, choose the " +
        "time convention (Valid-time: time is valid; Init-time: valid = time + leadtime), " +
        "and the ensemble member dim when asked.\n" +
        "[b]2. Load[/b] — Left panel > Load. Set the base time + period (slider or text), " +
        "plus the lead-time cap when a forecast exists (max 720 h). Load needs data from " +
        "[i]any[/i] dataset in range; a fully empty range warns.\n" +
        "[b]3. Split[/b] — Configuration > Screen split. Rows x cols (1..4); click a cell " +
        "to select it (blue border).\n" +
        "[b]4. DataSelector[/b] — For the selected cell, pick dataset / level / variable / " +
        "derived value. GT is one combined entry (raw only). Deterministic offers raw + " +
        "squared_error; ensemble offers per-member raw / squared_error plus mean, variance, CRPS.\n" +
        "[b]5. Playback[/b] — Top bar: First / Prev / Play-Pause / Next / Last / Repeat, " +
        "TimeSlider (+ frame-number text field), and the lead-time selector (forecast only, " +
        "loaded range only).\n\n" +
        "[b]Map[/b]\n" +
        "- Projection is shared by all cells (Configuration panel): " +
        "Sphere | Equiangular | Mercator | Robinson | Mollweide.\n" +
        "- Sphere: drag with left mouse to rotate all cells, scroll to zoom, double-click to reset.\n" +
        "- Hover a cell to read lat/lon and the grid value (same math as the shader).\n" +
        "- Gray cells mean missing data (NaN). The colorbar shows the value range.\n\n" +
        "[b]Cache[/b]\n" +
        "- Derived values (mean, variance, squared error, CRPS) are precomputed at load " +
        "finalize and saved under the Settings cache directory (default [i]data/cache[/i]).\n" +
        "- Settings also shows the fixed nearest-neighbor sampler (SPEC optimization policy).\n";

    public override void _Ready()
    {
        GetNode<RichTextLabel>("Main/HelpText").Text = HelpText;
    }
}
