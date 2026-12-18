using Godot;

namespace WeatherVisGodot.UI;

/// <summary>
/// Help dialog (SPEC TopBar MenuBar): static usage guide. No state needed.
/// </summary>
public partial class HelpDialog : AcceptDialog
{
    private const string HelpText =
        "[b]Workflow[/b]\n" +
        "[b]1. Import[/b] — Left panel > Data Import. Pick a zarr store (folder) or a netCDF file (.nc). The time " +
        "convention (Valid-time: time is valid; Init-time: valid = time + lead) is detected " +
        "from the store; when it cannot be, Init-time is assumed and marked \"estimated\" — " +
        "unfold \"Change time convention\" to override. Choose the ensemble member dim when asked.\n" +
        "[b]2. Load[/b] — Left panel > Data Load. Set Start (a UTC date, slider or text) and Duration " +
        "(hours). Ground truth only: that time range is played. With a forecast, Load starts in Forecast " +
        "fixed mode: the forecast started at Start (or just before it), from its first lead up to Duration " +
        "hours (max 720 h), with ground truth for the same times. Data is read when a cell picks a channel. " +
        "The ? button explains it.\n" +
        "[b]3. Split[/b] — Screen Split: type rows × cols (1..4) or click ▦ and pick on the grid. " +
        "Click a cell to select it (blue border).\n" +
        "[b]4. Data Selector[/b] — For each cell pick dataset / variable / level / derived " +
        "(and member for ensemble raw or squared_error). Nothing is shown until every field " +
        "is chosen. The data is read in the background (Cancel keeps the previous channel); " +
        "cells showing the same channel share one copy. squared_error / crps against a ground truth on " +
        "another grid regrid the truth to the forecast grid (area-weighted); the cell title says so. " +
        "\"Same color scale per variable & level (raw / mean)\" makes every raw or mean cell of the same " +
        "variable and level (any dataset, ensemble members included) use one min/max: the range over those cells. " +
        "The second box does the same for squared_error / variance / crps, each kind on its own " +
        "(crps with crps, variance with variance, squared_error with squared_error).\n" +
        "[b]5. Playback[/b] — Top bar: first / previous / play-pause / next / last / repeat, " +
        "frame number (type one + Enter) and speed. Two bars share one time axis: Valid = the " +
        "time shown (ground truth and forecast field), Init = the forecast's init time (last " +
        "observation); the gap between them is the lead (+Nh). Hover a bar to see a time.\n" +
        "Mode toggle (switching reloads the data): [i]Forecast fixed[/i] plays one forecast from its " +
        "first lead and the Init bar stays; dragging Init picks another forecast and reloads it. " +
        "[i]Lead fixed[/i] shows every time in Start ~ Start + Duration from the forecast started N hours " +
        "earlier (N = the lead when you switched); both bars move together. Lead 0 h is the starting " +
        "state, not a forecast, so it is never shown.\n" +
        "Keys: Space play/pause, ←/→ one frame, Home/End first/last, R repeat.\n\n" +
        "Click a section title in the left panel to fold it.\n\n" +
        "[b]Map[/b]\n" +
        "- Projection is shared by all cells (Screen Split): " +
        "Sphere | Equiangular | Mercator | Robinson | Mollweide.\n" +
        "- Sphere: drag with left mouse to rotate all cells, scroll to zoom, double-click to reset.\n" +
        "- Touchpad: two-finger scroll or pinch zooms (both views); click-drag pans/rotates.\n" +
        "- Flat maps: scroll to zoom about the mouse (1x-32x), drag to pan when zoomed, double-click to reset. " +
        "All cells follow; panning stops at the map edges; switching projection shows the whole map.\n" +
        "- Hover a cell to read lat/lon and the grid value (same math as the shader).\n" +
        "- Gray cells mean missing data (NaN). The colorbar shows the value range.\n\n" +
        "[b]Memory and cache[/b]\n" +
        "- Data no cell shows stays in memory for reuse up to the limit in Settings " +
        "(default 25% of RAM), oldest first out.\n" +
        "- Derived values (squared error, mean, variance, CRPS) are computed on the GPU when " +
        "selected and saved under the Settings cache directory (default [i]data/cache[/i]), " +
        "so the same combination is never computed twice.\n" +
        "- Settings also shows the fixed nearest-neighbor sampler (SPEC optimization policy).\n";

    public override void _Ready()
    {
        GetNode<RichTextLabel>("Main/HelpText").Text = HelpText;
    }
}
