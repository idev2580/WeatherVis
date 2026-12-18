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

    /// <summary>GPU textures shared by all cells (one upload per channel, A-13).</summary>
    public ChannelTextureCache Textures { get; } = new();

    public override void _Ready() => Rebuild();

    public override void _ExitTree()
    {
        if (_state is null) return;
        _state.SplitChanged -= OnSplitChanged;
        _state.UnifyColorScaleChanged -= OnUnifyChanged;
    }

    /// <summary>Shares one <see cref="AppState"/>.</summary>
    public void Bind(AppState state)
    {
        if (_state is not null)
        {
            _state.SplitChanged -= OnSplitChanged;
            _state.UnifyColorScaleChanged -= OnUnifyChanged;
        }
        _state = state;
        _state.SplitChanged += OnSplitChanged;
        _state.UnifyColorScaleChanged += OnUnifyChanged;
        Rebuild();
    }

    private void OnSplitChanged(object? sender, EventArgs e) => Rebuild();
    private void OnUnifyChanged(object? sender, EventArgs e) => ApplyColorScales();

    /// <summary>
    /// A-33/A-34: gives every cell its displayed range — its own, or the
    /// shared range of its group (variable + level, and kind for derived
    /// values) when that group's switch is on. Runs whenever a
    /// cell's own range changes, so the shared scale follows cell picks.
    /// </summary>
    public void ApplyColorScales()
    {
        if (_state is null) return;
        var cells = new System.Collections.Generic.List<Visualization>();
        foreach (var child in GetChildren())
            if (child is Visualization v && !v.IsQueuedForDeletion()) cells.Add(v);
        var ranges = new CellRange?[cells.Count];
        for (int i = 0; i < cells.Count; i++) ranges[i] = cells[i].OwnRange;
        var resolved = ColorScale.Resolve(ranges, _state.UnifyColorScale, _state.UnifyDerivedColorScale);
        for (int i = 0; i < cells.Count; i++)
            if (resolved[i] is { } r) cells[i].ApplyColorRange(r.Min, r.Max);
    }

    private void Rebuild()
    {
        foreach (var child in GetChildren())
        {
            RemoveChild(child); // _ExitTree releases the cell's shared texture
            child.QueueFree();
        }
        if (_state is null) return;
        Columns = _state.SplitCols;
        for (int cell = 0; cell < _state.CellCount; cell++)
        {
            var viz = CellScene.Instantiate<Visualization>();
            AddChild(viz);
            viz.OwnRangeChanged += ApplyColorScales;
            viz.Bind(_state, cell, Textures);
        }
        ApplyColorScales();
    }
}
