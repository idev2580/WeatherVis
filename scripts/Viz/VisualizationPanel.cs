using System;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.Viz;

/// <summary>
/// Container for the visualization cells (SPEC: VisualizationPanel).
/// Rebuilds its cells from the split grid (rows × cols) whenever
/// <see cref="AppState.SplitChanged"/> fires. Owns no state: each cell binds
/// the shared <see cref="AppState"/> itself and follows playback/channel
/// events on its own.
/// </summary>
public partial class VisualizationPanel : GridContainer
{
    private static readonly PackedScene CellScene =
        GD.Load<PackedScene>("res://scenes/Visualization.tscn");

    private AppState? _state;

    public override void _Ready() => Rebuild();

    public override void _ExitTree()
    {
        if (_state is not null)
            _state.SplitChanged -= OnSplitChanged;
    }

    /// <summary>Shares one <see cref="AppState"/>.</summary>
    public void Bind(AppState state)
    {
        if (_state is not null)
            _state.SplitChanged -= OnSplitChanged;
        _state = state;
        _state.SplitChanged += OnSplitChanged;
        Rebuild();
    }

    private void OnSplitChanged(object? sender, EventArgs e) => Rebuild();

    private void Rebuild()
    {
        foreach (var child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }
        if (_state is null) return;
        Columns = _state.SplitCols;
        for (int cell = 0; cell < _state.CellCount; cell++)
        {
            var viz = CellScene.Instantiate<Visualization>();
            AddChild(viz);
            viz.Bind(_state, cell);
        }
    }
}
