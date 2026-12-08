using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.Viz;

/// <summary>
/// Left-panel split + projection control (SPEC: ScreenSplitController).
/// The split grid is rows × cols, entered on one line (A-3) or picked on a
/// Word-style 4×4 grid (item 5, A-18), both kept in sync; the earth
/// projection is one shared choice for all cells (A-7). Both live here so
/// VisualizationConfigurationPanel keeps a single configuration block.
/// Owns no state: every gesture forwards to <see cref="AppState"/>.
/// </summary>
public partial class ScreenSplitController : VBoxContainer
{
    private static readonly EarthProjectionMode[] Modes =
    {
        EarthProjectionMode.Sphere,
        EarthProjectionMode.Equiangular,
        EarthProjectionMode.Mercator,
        EarthProjectionMode.Robinson,
        EarthProjectionMode.Mollweide,
    };

    private AppState? _state;
    private bool _refreshing;

    private SpinBox _rowsSpin = null!;
    private SpinBox _colsSpin = null!;
    private OptionButton _projectionOption = null!;
    private Button _gridButton = null!;
    private UI.SplitGridPicker _picker = null!;

    /// <summary>The grid picker (smoke tests drive it).</summary>
    public UI.SplitGridPicker Picker => _picker;

    public override void _Ready()
    {
        _rowsSpin = GetNode<SpinBox>("SplitRow/RowsSpin");
        _colsSpin = GetNode<SpinBox>("SplitRow/ColsSpin");
        _gridButton = GetNode<Button>("SplitRow/GridButton");
        _picker = GetNode<UI.SplitGridPicker>("GridPicker");
        _gridButton.Pressed += () =>
        {
            if (_state is not null) _picker.Open(_gridButton, _state.SplitRows, _state.SplitCols);
        };
        _picker.Picked += (rows, cols) => _state?.SetSplit(rows, cols);
        _projectionOption = GetNode<OptionButton>("ProjectionRow/ProjectionOption");

        for (int i = 0; i < Modes.Length; i++)
        {
            _projectionOption.AddItem(ModeLabel(Modes[i]));
            _projectionOption.SetItemMetadata(i, (int)Modes[i]);
        }

        _rowsSpin.ValueChanged += _ => PushSplit();
        _colsSpin.ValueChanged += _ => PushSplit();
        _projectionOption.ItemSelected += OnProjectionPicked;

        Refresh();
    }

    /// <summary>Shares one <see cref="AppState"/>.</summary>
    public void Bind(AppState state)
    {
        if (_state is not null)
        {
            _state.SplitChanged -= OnSplitChanged;
            _state.ProjectionChanged -= OnProjectionChanged;
        }
        _state = state;
        _state.SplitChanged += OnSplitChanged;
        _state.ProjectionChanged += OnProjectionChanged;
        Refresh();
    }

    private void OnSplitChanged(object? sender, EventArgs e) => Refresh();

    private void OnProjectionChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        if (_rowsSpin is null || _state is null) return;
        _refreshing = true;
        try
        {
            _rowsSpin.SetValueNoSignal(_state.SplitRows);
            _colsSpin.SetValueNoSignal(_state.SplitCols);
            for (int i = 0; i < _projectionOption.ItemCount; i++)
            {
                if ((int)_projectionOption.GetItemMetadata(i) == (int)_state.Projection)
                {
                    _projectionOption.Selected = i;
                    break;
                }
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void PushSplit()
    {
        if (_refreshing) return;
        _state?.SetSplit((int)_rowsSpin.Value, (int)_colsSpin.Value);
    }

    private void OnProjectionPicked(long itemIndex)
    {
        if (_refreshing) return;
        if (_state is null || itemIndex < 0 || itemIndex >= _projectionOption.ItemCount)
            return;
        _state.SetProjection((EarthProjectionMode)(int)_projectionOption.GetItemMetadata((int)itemIndex));
    }

    private static string ModeLabel(EarthProjectionMode mode) => mode switch
    {
        EarthProjectionMode.Sphere => "Sphere",
        EarthProjectionMode.Equiangular => "Equiangular",
        EarthProjectionMode.Mercator => "Mercator",
        EarthProjectionMode.Robinson => "Robinson",
        EarthProjectionMode.Mollweide => "Mollweide",
        _ => mode.ToString(),
    };
}
