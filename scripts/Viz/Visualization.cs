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
/// sequence is uploaded ONCE as a <c>Texture2DArray</c> (R32F layers) and
/// shared through <see cref="ChannelTextureCache"/> with every other cell
/// showing the same channel (A-13); animation only changes the
/// <c>layer_index</c> uniform. Re-uploads happen only on load / channel /
/// playback-view (mode / fixed lead / fixed init) changes, never per frame. While the channel's data is still
/// being read the cell shows "Loading…".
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
    private ChannelTextureCache? _textures;
    private int _cell;

    private Label _channelLabel = null!;
    private AspectRatioContainer _aspect = null!;
    private ColorRect _earth = null!;
    private Label _hoverLabel = null!;
    private Colorbar _colorbar = null!;

    private readonly ShaderMaterial _mat = new();
    private ChannelTextureCache.Entry? _entry;
    private string _viewKey = "";
    private bool _hasData;

    private ChannelView? View => _entry?.View;

    /// <summary>Raised after this cell's own value range changes (A-33: the panel may override it).</summary>
    public event Action? OwnRangeChanged;

    /// <summary>The range this cell would use alone; null while it has no data.</summary>
    public CellRange? OwnRange =>
        _hasData && _entry is { } e && _state is not null && _cell >= 0 &&
        _cell < _state.CellSelections.Count && _state.CellSelections[_cell] is ChannelSelection sel
            ? new CellRange(sel.VarName, ChannelOptions.LevelLabel(_state, sel), sel.Derived, e.View.Min, e.View.Max)
            : null;

    /// <summary>The range the shader and colorbar currently use (smoke tests read it).</summary>
    public (double Min, double Max)? DisplayRange { get; private set; }

    /// <summary>Sets the displayed value range (colorbar + shader). No-op without data.</summary>
    public void ApplyColorRange(double min, double max)
    {
        if (!_hasData) return;
        DisplayRange = (min, max);
        _colorbar.SetRange(min, max, true);
        _mat.SetShaderParameter("v_min", min);
        _mat.SetShaderParameter("v_max", max);
    }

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
        Unsubscribe();
        ReleaseEntry();
    }

    /// <summary>Binds one cell index of the shared state and texture cache.</summary>
    public void Bind(AppState state, int cell, ChannelTextureCache textures)
    {
        Unsubscribe();
        ReleaseEntry();
        _state = state;
        _textures = textures;
        _cell = cell;
        _state.Playback.Changed += OnPlaybackChanged;
        _state.CellSelectionsChanged += OnChannelChanged;
        _state.LoadChanged += OnChannelChanged;
        _state.ChannelDataChanged += OnChannelChanged;
        _state.ProjectionChanged += OnProjectionChanged;
        _state.SelectedCellChanged += OnSelectedCellChanged;
        _state.SphereCameraChanged += OnSphereCameraChanged;
        _state.MapViewChanged += OnMapViewChanged;
        RebuildAll();
    }

    private void Unsubscribe()
    {
        if (_state is null) return;
        _state.Playback.Changed -= OnPlaybackChanged;
        _state.CellSelectionsChanged -= OnChannelChanged;
        _state.LoadChanged -= OnChannelChanged;
        _state.ChannelDataChanged -= OnChannelChanged;
        _state.ProjectionChanged -= OnProjectionChanged;
        _state.SelectedCellChanged -= OnSelectedCellChanged;
        _state.SphereCameraChanged -= OnSphereCameraChanged;
        _state.MapViewChanged -= OnMapViewChanged;
    }

    private void ReleaseEntry()
    {
        if (_entry is not null) _textures?.Release(_entry);
        _entry = null;
    }

    /// <summary>The shared texture entry this cell shows (smoke tests check sharing).</summary>
    public ChannelTextureCache.Entry? SharedEntry => _entry;

    private void OnPlaybackChanged(object? sender, EventArgs e)
    {
        if (_state is null) return;
        // 모드·고정 리드·고정 초기화가 바뀌면 시퀀스를 다시 잡고, 프레임 이동은 레이어만 바꾼다.
        if (_state.Playback.ViewKey != _viewKey)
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
        if (_cell < 0 || _cell >= _state.CellSelections.Count ||
            _state.CellSelections[_cell] is null)
        {
            // No channel picked yet (A-17): empty cell, nothing read or uploaded.
            _channelLabel.Text = $"Cell {_cell + 1}: —";
            _hasData = false;
            ReleaseEntry();
            _hoverLabel.Text = _state.Playback.FrameCount == 0
                ? "Load data first."
                : "Select data in the Data Selector.";
            _colorbar.SetRange(0, 0, false);
            _mat.SetShaderParameter("has_data", false);
            ApplyProjection(_state.Projection);
            ApplyHighlight();
            return;
        }
        var shown = _state.CellSelections[_cell]!;
        string? note = _state.Context is { } ctx ? ChannelLoader.TruthRegridNote(ctx, shown) : null;
        _channelLabel.Text = $"Cell {_cell + 1}: {ChannelOptions.Describe(_state, shown)}" +
            (note is null ? "" : $"\n{note}"); // A-24: GT 격자 맞춤 안내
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
            ? "Drag to rotate · Scroll to zoom · Double-click to reset" : "Scroll to zoom · Drag to pan · Double-click to reset";
        ApplyMapView();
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

    private void OnMapViewChanged(object? sender, EventArgs e)
    {
        if (_state is null || _state.Projection == EarthProjectionMode.Sphere) return;
        ApplyMapView();
        if (!_hasData) return;
        _hoverLabel.Text = "Scroll to zoom · Drag to pan · Double-click to reset";
    }

    /// <summary>Pushes the shared planar zoom/pan (A-31) to this cell's shader.</summary>
    private void ApplyMapView()
    {
        if (_state is null || _state.Projection == EarthProjectionMode.Sphere) return;
        var view = _state.MapView;
        _mat.SetShaderParameter("map_zoom", view.Zoom);
        _mat.SetShaderParameter("map_center", new Vector2((float)view.CenterU, (float)view.CenterV));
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
    /// Points the shader at the shared texture of this cell's channel at the
    /// selected lead (uploaded once per channel, see
    /// <see cref="ChannelTextureCache"/>). Shows "Loading…" until the
    /// channel's data is in the store, and gray (NaN) frames where the
    /// channel has no data.
    /// </summary>
    private void RebuildTextures()
    {
        var state = _state;
        if (state is null || _channelLabel is null || _textures is null) return;
        if (_cell < 0 || _cell >= state.CellSelections.Count ||
            state.CellSelections[_cell] is not ChannelSelection sel)
        {
            RebuildAll(); // takes the empty-cell path; no recursion
            return;
        }
        _viewKey = state.Playback.ViewKey;
        var previous = _entry;
        _entry = _textures.Acquire(state, sel);
        if (previous is not null) _textures.Release(previous);
        _hasData = _entry is { Texture: not null };

        if (_entry is null)
        {
            _hoverLabel.Text = "Loading…";
            _colorbar.SetRange(0, 0, false);
        }
        else if (!_hasData)
        {
            _hoverLabel.Text = "No data in the loaded range.";
            _colorbar.SetRange(0, 0, false);
        }
        else
        {
            var v = _entry.View;
            SetGridUniforms(v);
            ApplyColorRange(v.Min, v.Max);
            _mat.SetShaderParameter("data_tex", _entry.Texture!);
        }
        if (!_hasData) DisplayRange = null;
        _mat.SetShaderParameter("has_data", _hasData);
        _mat.SetShaderParameter("layer_index", state.Playback.CurrentIndex);
        OwnRangeChanged?.Invoke();
    }

    private void SetGridUniforms(ChannelView v)
    {
        var g = v.Geometry;
        _mat.SetShaderParameter("grid_h", v.H);
        _mat.SetShaderParameter("grid_w", v.W);
        _mat.SetShaderParameter("lat_first", g.LatFirst);
        _mat.SetShaderParameter("lat_inv_step", g.LatInvStep);
        _mat.SetShaderParameter("lon_first", g.LonFirst);
        _mat.SetShaderParameter("lon_inv_step", g.LonInvStep);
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
            if (mb.DoubleClick)
            {
                if (_state.Projection == EarthProjectionMode.Sphere) _state.ResetSphereCamera();
                else _state.ResetMapView();
            }
            AcceptEvent();
            return;
        }
        // Mouse wheel, touchpad two-finger scroll and pinch all zoom (A-31, A-32).
        double steps = e switch
        {
            InputEventMouseButton w when w.Pressed && w.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown =>
                ZoomSteps.FromWheel(w.ButtonIndex == MouseButton.WheelUp, w.Factor),
            InputEventPanGesture pan => ZoomSteps.FromPan(pan.Delta.Y),
            InputEventMagnifyGesture pinch => ZoomSteps.FromMagnify(pinch.Factor),
            _ => double.NaN,
        };
        if (!double.IsNaN(steps))
        {
            if (_state.Projection == EarthProjectionMode.Sphere)
                _state.ZoomSphere(ZoomSteps.SphereDistanceFactor(steps));
            else if (_earth.Size.X > 0 && _earth.Size.Y > 0)
            {
                Vector2 at = _earth.GetLocalMousePosition();
                _state.ZoomMapAt(at.X / _earth.Size.X, at.Y / _earth.Size.Y, ZoomSteps.MapFactor(steps));
            }
            AcceptEvent();
            return;
        }
        if (_state.Projection == EarthProjectionMode.Sphere)
        {
            if (e is InputEventMouseMotion drag && (drag.ButtonMask & MouseButtonMask.Left) != 0)
            {
                _state.OrbitSphere(-drag.Relative.X * 0.35, drag.Relative.Y * 0.35);
                AcceptEvent();
            }
        }
        else if (_earth.Size.X > 0 && _earth.Size.Y > 0)
        {
            // Planar drag pan, shared by all cells (A-31).
            if (e is InputEventMouseMotion drag && (drag.ButtonMask & MouseButtonMask.Left) != 0)
            {
                _state.PanMap(drag.Relative.X / _earth.Size.X, drag.Relative.Y / _earth.Size.Y);
                AcceptEvent();
            }
        }
        if (e is not InputEventMouseMotion) return;
        // Without data the label keeps its status ("Select data…",
        // "Loading…", "No data in the loaded range.") from RebuildTextures.
        if (!_hasData || View is not ChannelView view)
            return;
        Vector2 local = _earth.GetLocalMousePosition();
        double u = local.X / _earth.Size.X;
        double v = local.Y / _earth.Size.Y;
        if (_state.Projection != EarthProjectionMode.Sphere)
            (u, v) = _state.MapView.ToMap(u, v); // same transform as the planar shaders
        double aspect = _earth.Size.Y > 0 ? _earth.Size.X / _earth.Size.Y : 1.0;
        int layer = Math.Clamp(_state.Playback.CurrentIndex, 0, view.Frames.Count - 1);
        if (HoverProbe.TryProbe(_state.Projection, u, v, aspect, view.Geometry, view.Frame(layer),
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
