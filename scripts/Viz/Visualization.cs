using System;
using System.Collections.Generic;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot.Viz;

/// <summary>
/// One visualization cell (SPEC: Label + EarthModel + Colorbar). Owns no
/// state: the channel comes from <see cref="AppState.CellSelections"/>, the
/// projection is shared via <see cref="AppState.Projection"/> (A-7), and the
/// frame follows <see cref="PlaybackState"/>.
///
/// GPU upload (SPEC optimization policy 3): the channel's whole frame
/// sequence is uploaded ONCE as a <c>Texture2DArray</c> (R32F layers);
/// animation only changes the <c>layer_index</c> uniform. Re-uploads happen
/// only on load / channel / lead-time changes, never per frame.
/// </summary>
public partial class Visualization : PanelContainer
{
    private static readonly Dictionary<EarthProjectionMode, Shader> Shaders = new()
    {
        [EarthProjectionMode.Sphere] = GD.Load<Shader>("res://shaders/earth_sphere.gdshader"),
        [EarthProjectionMode.Equiangular] = GD.Load<Shader>("res://shaders/earth_equiangular.gdshader"),
        [EarthProjectionMode.Mercator] = GD.Load<Shader>("res://shaders/earth_mercator.gdshader"),
        [EarthProjectionMode.Robinson] = GD.Load<Shader>("res://shaders/earth_robinson.gdshader"),
        [EarthProjectionMode.Mollweide] = GD.Load<Shader>("res://shaders/earth_mollweide.gdshader"),
    };

    private static readonly StyleBoxFlat SelectedStyle = new()
    {
        BgColor = new Color(0.09f, 0.11f, 0.14f),
        BorderColor = new Color(0.35f, 0.65f, 1.0f),
        BorderWidthLeft = 3,
        BorderWidthRight = 3,
        BorderWidthTop = 3,
        BorderWidthBottom = 3,
    };

    private AppState? _state;
    private int _cell;

    private Label _channelLabel = null!;
    private AspectRatioContainer _aspect = null!;
    private ColorRect _earth = null!;
    private Label _hoverLabel = null!;
    private Colorbar _colorbar = null!;

    private readonly ShaderMaterial _mat = new();
    private Texture2DArray? _tex;
    private List<float[]> _frames = new();
    private HoverProbe.GridGeometry? _geom;
    private long _lead;
    private bool _hasData;

    public override void _Ready()
    {
        _channelLabel = GetNode<Label>("VBox/ChannelLabel");
        _aspect = GetNode<AspectRatioContainer>("VBox/Aspect");
        _earth = GetNode<ColorRect>("VBox/Aspect/EarthRect");
        _hoverLabel = GetNode<Label>("VBox/HoverLabel");
        _colorbar = GetNode<Colorbar>("VBox/ColorbarRow");
        _earth.Material = _mat;
        _earth.GuiInput += OnEarthGuiInput;
        _earth.Resized += RefreshSphereAspect;
        _aspect.Resized += FitSphereViewport;
        RebuildAll();
    }

    public override void _ExitTree()
    {
        if (_state is not null)
        {
            _state.Playback.Changed -= OnPlaybackChanged;
            _state.CellSelectionsChanged -= OnChannelChanged;
            _state.LoadChanged -= OnChannelChanged;
            _state.ProjectionChanged -= OnProjectionChanged;
            _state.SelectedCellChanged -= OnSelectedCellChanged;
            _state.SphereCameraChanged -= OnSphereCameraChanged;
        }
    }

    /// <summary>Binds one cell index of the shared state.</summary>
    public void Bind(AppState state, int cell)
    {
        if (_state is not null)
        {
            _state.Playback.Changed -= OnPlaybackChanged;
            _state.CellSelectionsChanged -= OnChannelChanged;
            _state.LoadChanged -= OnChannelChanged;
            _state.ProjectionChanged -= OnProjectionChanged;
            _state.SelectedCellChanged -= OnSelectedCellChanged;
            _state.SphereCameraChanged -= OnSphereCameraChanged;
        }
        _state = state;
        _cell = cell;
        _state.Playback.Changed += OnPlaybackChanged;
        _state.CellSelectionsChanged += OnChannelChanged;
        _state.LoadChanged += OnChannelChanged;
        _state.ProjectionChanged += OnProjectionChanged;
        _state.SelectedCellChanged += OnSelectedCellChanged;
        _state.SphereCameraChanged += OnSphereCameraChanged;
        RebuildAll();
    }

    private void OnPlaybackChanged(object? sender, EventArgs e)
    {
        if (_state is null) return;
        // Lead change re-resolves the sequence; frame steps only flip layers.
        if (_state.Playback.SelectedLeadHours != _lead)
            RebuildTextures();
        else
            _mat.SetShaderParameter("layer_index", _state.Playback.CurrentIndex);
    }

    private void OnChannelChanged(object? sender, EventArgs e) => RebuildAll();

    private void OnProjectionChanged(object? sender, EventArgs e)
    {
        if (_state is null) return;
        ApplyProjection(_state.Projection);
    }

    private void OnSelectedCellChanged(object? sender, EventArgs e) => ApplyHighlight();

    private void RebuildAll()
    {
        if (_channelLabel is null || _state is null) return; // _Ready not run / unbound.
        if (_cell < 0 || _cell >= _state.CellSelections.Count)
        {
            // Pre-load state (no datasets yet): valid empty cell, no channel.
            _channelLabel.Text = $"Cell {_cell + 1}: —";
            _hasData = false;
            _frames = new List<float[]>();
            _geom = null;
            _tex = null;
            _hoverLabel.Text = "No data.";
            _colorbar.SetRange(0, 0, false);
            _mat.SetShaderParameter("has_data", false);
            ApplyProjection(_state.Projection);
            ApplyHighlight();
            return;
        }
        _channelLabel.Text = $"Cell {_cell + 1}: {ChannelOptions.Describe(_state, _state.CellSelections[_cell])}";
        ApplyProjection(_state.Projection);
        RebuildTextures();
        ApplyHighlight();
    }

    private void ApplyHighlight()
    {
        if (_state is null) return;
        if (_state.SelectedCell == _cell)
            AddThemeStyleboxOverride("panel", SelectedStyle);
        else if (HasThemeStyleboxOverride("panel"))
            RemoveThemeStyleboxOverride("panel");
    }

    private void ApplyProjection(EarthProjectionMode mode)
    {
        _mat.Shader = Shaders[mode];
        _hoverLabel.Text = mode == EarthProjectionMode.Sphere
            ? "Drag to rotate · Scroll to zoom · Double-click to reset" : "";
        if (mode == EarthProjectionMode.Sphere)
            FitSphereViewport();
        else
            _aspect.Ratio = (float)EarthProjection.AspectRatio(mode);
        if (mode == EarthProjectionMode.Mercator)
            _mat.SetShaderParameter("merc_y_max", EarthProjection.MercatorYMax);
        else if (mode == EarthProjectionMode.Robinson)
        {
            _mat.SetShaderParameter("rob_plen", ToShaderArray(EarthProjection.RobinsonPlen));
            _mat.SetShaderParameter("rob_pdfe", ToShaderArray(EarthProjection.RobinsonPdfe));
        }
        else if (mode == EarthProjectionMode.Sphere)
        {
            ApplySphereCamera();
            _mat.SetShaderParameter("tan_half_fov", EarthProjection.SphereTanHalfFov);
            RefreshSphereAspect();
        }
    }

    private void OnSphereCameraChanged(object? sender, EventArgs e)
    {
        if (_state?.Projection != EarthProjectionMode.Sphere) return;
        ApplySphereCamera();
        _hoverLabel.Text = "Drag to rotate · Scroll to zoom · Double-click to reset";
    }

    private void ApplySphereCamera()
    {
        if (_state is null || _state.Projection != EarthProjectionMode.Sphere) return;
        _mat.SetShaderParameter("cam_dist", _state.SphereDistance);
        _mat.SetShaderParameter("camera_yaw", _state.SphereYaw);
        _mat.SetShaderParameter("camera_pitch", _state.SpherePitch);
    }

    private void FitSphereViewport()
    {
        if (_state?.Projection != EarthProjectionMode.Sphere || _aspect.Size.Y <= 0) return;
        // Keep the quad as large as the available cell viewport. The sphere
        // shader and hover probe use the actual quad aspect to avoid distortion.
        _aspect.Ratio = _aspect.Size.X / _aspect.Size.Y;
    }

    private void RefreshSphereAspect()
    {
        if (_state is not null && _state.Projection == EarthProjectionMode.Sphere && _earth.Size.Y > 0)
            _mat.SetShaderParameter("aspect", _earth.Size.X / _earth.Size.Y);
    }

    /// <summary>
    /// Resolves every playback frame at the selected lead and uploads the
    /// sequence as one Texture2DArray. Unresolvable frames become NaN layers
    /// (gray); frames whose shape differs from frame 0 are NaN-filled.
    /// </summary>
    private void RebuildTextures()
    {
        var state = _state;
        if (state is null || _channelLabel is null) return;
        if (_cell < 0 || _cell >= state.CellSelections.Count)
        {
            RebuildAll(); // takes the empty-cell path; no recursion
            return;
        }
        _lead = state.Playback.SelectedLeadHours;
        _frames = new List<float[]>();
        _geom = null;
        _hasData = false;
        _tex = null;

        var frames = state.Playback.Frames;
        var sel = state.CellSelections[_cell];
        if (frames.Count > 0)
        {
            // Resolve first, anchor the grid shape on the first success, then
            // fill: layers always align 1:1 with playback frames.
            var resolved = new List<(float[]? Grid, int H, int W)>();
            foreach (double valid in frames)
            {
                if (state.Derived.TryResolveGrid(state, sel, valid, _lead,
                        out float[] grid, out int gh, out int gw))
                    resolved.Add((grid, gh, gw));
                else
                    resolved.Add((null, 0, 0));
            }
            int anchor = resolved.FindIndex(r => r.Grid is not null);
            if (anchor >= 0 &&
                ResolveGeometry(state, sel, frames[anchor]) is HoverProbe.GridGeometry g)
            {
                int h = resolved[anchor].H;
                int w = resolved[anchor].W;
                _geom = g;
                var grids = new List<float[]>(resolved.Count);
                foreach (var (grid, gh, gw) in resolved)
                    grids.Add(grid is not null && gh == h && gw == w
                        ? grid : NewNaN(h * w));
                _frames = grids;
                _hasData = true;
                _tex = Upload(grids, h, w);
                (double vmin, double vmax) = RangeOf(grids);
                _colorbar.SetRange(vmin, vmax, true);
                SetGridUniforms(h, w, vmin, vmax);
            }
        }

        if (!_hasData)
        {
            _hoverLabel.Text = "No data.";
            _colorbar.SetRange(0, 0, false);
        }
        _mat.SetShaderParameter("has_data", _hasData);
        if (_tex is not null)
            _mat.SetShaderParameter("data_tex", _tex);
        _mat.SetShaderParameter("layer_index", state.Playback.CurrentIndex);
    }

    private void SetGridUniforms(int h, int w, double vmin, double vmax)
    {
        var g = _geom;
        if (g is null) return;
        _mat.SetShaderParameter("grid_h", h);
        _mat.SetShaderParameter("grid_w", w);
        _mat.SetShaderParameter("v_min", vmin);
        _mat.SetShaderParameter("v_max", vmax);
        _mat.SetShaderParameter("lat_first", g.LatFirst);
        _mat.SetShaderParameter("lat_inv_step", g.LatInvStep);
        _mat.SetShaderParameter("lon_first", g.LonFirst);
        _mat.SetShaderParameter("lon_inv_step", g.LonInvStep);
    }

    /// <summary>Grid coordinates behind a resolved selection at one valid time.</summary>
    private static HoverProbe.GridGeometry? ResolveGeometry(
        AppState state, ChannelSelection sel, double valid)
    {
        WeatherDataset? ds;
        if (sel.IsGroundTruth)
        {
            ds = null;
            foreach (var gt in state.Registry.GroundTruths)
            {
                if (Array.BinarySearch(gt.ValidTimes, valid) >= 0 && gt.HasVariable(sel.VarName))
                {
                    ds = gt;
                    break;
                }
            }
        }
        else
        {
            ds = null;
            foreach (var d in state.Registry.Datasets)
            {
                if (d.Id == sel.DatasetId)
                {
                    ds = d;
                    break;
                }
            }
        }
        if (ds is null || ds.Latitudes.Length < 2 || ds.Longitudes.Length < 2)
            return null;
        return HoverProbe.FromCoords(ds.Latitudes, ds.Longitudes);
    }

    private static float[] NewNaN(int n)
    {
        var g = new float[n];
        Array.Fill(g, float.NaN);
        return g;
    }

    private static (double Min, double Max) RangeOf(List<float[]> grids)
    {
        double min = double.PositiveInfinity;
        double max = double.NegativeInfinity;
        foreach (var g in grids)
        {
            foreach (float v in g)
            {
                if (float.IsNaN(v)) continue;
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }
        if (double.IsPositiveInfinity(min))
            return (0, 0);
        return (min, max);
    }

    private static Texture2DArray Upload(List<float[]> grids, int h, int w)
    {
        var images = new Godot.Collections.Array<Image>();
        foreach (var grid in grids)
        {
            var bytes = new byte[grid.Length * 4];
            Buffer.BlockCopy(grid, 0, bytes, 0, bytes.Length);
            images.Add(Image.CreateFromData(w, h, false, Image.Format.Rf, bytes));
        }
        var tex = new Texture2DArray();
        if (tex.CreateFromImages(images) != Error.Ok)
            throw new InvalidOperationException("Texture2DArray upload failed.");
        return tex;
    }

    private static Godot.Collections.Array ToShaderArray(double[] values)
    {
        var a = new Godot.Collections.Array();
        foreach (double v in values) a.Add(v);
        return a;
    }

    private void OnEarthGuiInput(InputEvent e)
    {
        if (_state is null) return;
        if (e is InputEventMouseButton mb &&
            mb.ButtonIndex == MouseButton.Left && mb.Pressed)
        {
            _state.SelectCell(_cell);
            if (_state.Projection == EarthProjectionMode.Sphere && mb.DoubleClick)
                _state.ResetSphereCamera();
            AcceptEvent();
            return;
        }
        if (_state.Projection == EarthProjectionMode.Sphere)
        {
            if (e is InputEventMouseButton wheel && wheel.Pressed &&
                wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                _state.ZoomSphere(wheel.ButtonIndex == MouseButton.WheelUp ? 0.9 : 1.0 / 0.9);
                AcceptEvent();
                return;
            }
            if (e is InputEventMouseMotion drag && (drag.ButtonMask & MouseButtonMask.Left) != 0)
            {
                _state.OrbitSphere(-drag.Relative.X * 0.35, drag.Relative.Y * 0.35);
                AcceptEvent();
            }
        }
        if (e is not InputEventMouseMotion) return;
        if (!_hasData || _geom is null || _frames.Count == 0)
        {
            _hoverLabel.Text = "No data.";
            return;
        }
        Vector2 local = _earth.GetLocalMousePosition();
        double u = local.X / _earth.Size.X;
        double v = local.Y / _earth.Size.Y;
        double aspect = _earth.Size.Y > 0 ? _earth.Size.X / _earth.Size.Y : 1.0;
        int layer = Math.Clamp(_state.Playback.CurrentIndex, 0, _frames.Count - 1);
        if (HoverProbe.TryProbe(_state.Projection, u, v, aspect, _geom, _frames[layer],
                out double lat, out double lon, out float value,
                _state.SphereYaw, _state.SpherePitch, _state.SphereDistance))
        {
            string val = float.IsNaN(value) ? "—" : value.ToString("g5");
            _hoverLabel.Text = $"{lat:F2}°, {lon:F2}° · {val}";
        }
        else
        {
            _hoverLabel.Text = "Outside map.";
        }
    }
}
