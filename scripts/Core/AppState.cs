using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WeatherVisGodot.Core;

/// <summary>
/// A load planned off-thread, plus the data of the channels cells already
/// show (read for the new range), waiting to be committed on the main thread.
/// </summary>
public sealed record PreparedLoad(LoadOutcome Outcome, IReadOnlyList<Slice> Slices);

/// <summary>
/// Single owner of shared state (SPEC Plan 4): dataset list, load result,
/// playback timeline, and the display time unit. Panels only subscribe to
/// <see cref="LoadChanged"/> / <see cref="DatasetsChanged"/> and render.
/// Pure C# (no Godot dependency) so the regression harness drives it directly.
/// </summary>
public sealed class AppState
{
    public DatasetRegistry Registry { get; } = new();
    public PlaybackState Playback { get; } = new();
    public CacheStore CacheStore { get; } = new();

    /// <summary>
    /// Shared channel data (A-13/A-14): read when a cell selects a channel,
    /// one copy per (dataset, variable, level, kind, member) however many
    /// cells show it. Cleared and refilled by each Load.
    /// </summary>
    public ChannelStore Channels { get; } = new();

    /// <summary>Bumped when a Load replaces all channel data (texture caches key on it).</summary>
    public int DataGeneration { get; private set; }

    /// <summary>Raised on the main thread after channel data was added (cells re-resolve).</summary>
    public event EventHandler? ChannelDataChanged;

    public LoadOutcome? LastOutcome { get; private set; }

    /// <summary>Datasets + confirmed range, or null before the first Load.</summary>
    public LoadContext? Context => LastOutcome is null ? null : ContextFor(LastOutcome);

    /// <summary>
    /// How derived values are computed (A-21). The engine sets the compute
    /// shader backend when a RenderingDevice exists; CPU otherwise.
    /// </summary>
    public IDerivedCompute Compute { get; set; } = CpuDerivedCompute.Instance;

    /// <summary>Derived values persist to <see cref="CacheStore"/> once <see cref="ApplyCacheSettings"/> ran.</summary>
    public bool DiskCacheEnabled { get; private set; }

    private LoadContext ContextFor(LoadOutcome outcome) =>
        new(Registry, outcome, Compute, DiskCacheEnabled ? new DerivedDiskCache(CacheStore.Dir) : null);

    /// <summary>
    /// One channel rule per split cell, in cell order (row-major).
    /// Count always equals <see cref="CellCount"/>. A cell is null until the
    /// user picks a complete channel in the Data Selector (A-17): nothing is
    /// ever selected automatically. All cells share one projection and one
    /// frame number.
    /// </summary>
    public IReadOnlyList<ChannelSelection?> CellSelections => _cells;

    private readonly List<ChannelSelection?> _cells = new() { null };

    /// <summary>Split grid rows (Plan 6 ScreenSplitController drives this).</summary>
    public int SplitRows { get; private set; } = 1;

    /// <summary>Split grid columns (Plan 6 ScreenSplitController drives this).</summary>
    public int SplitCols { get; private set; } = 1;

    /// <summary>Number of visualization cells = rows × cols.</summary>
    public int CellCount => SplitRows * SplitCols;

    /// <summary>Selected cell index (0-based, drives the border highlight).</summary>
    public int SelectedCell { get; private set; }

    /// <summary>Shared earth projection for all cells (A-7).</summary>
    public EarthProjectionMode Projection { get; private set; } =
        EarthProjectionMode.Equiangular;

    public double SphereYaw { get; private set; }
    public double SpherePitch { get; private set; }
    public double SphereDistance { get; private set; } = EarthProjection.SphereCamDist;
    public event EventHandler? SphereCameraChanged;

    public void SetSphereCamera(double yaw, double pitch, double distance)
    {
        if (!double.IsFinite(yaw) || !double.IsFinite(pitch) || !double.IsFinite(distance))
            throw new ArgumentOutOfRangeException(nameof(yaw));
        SphereYaw = ((yaw % 360) + 360) % 360;
        SpherePitch = Math.Clamp(pitch, -85, 85);
        SphereDistance = Math.Clamp(distance, 1.25, 6);
        SphereCameraChanged?.Invoke(this, EventArgs.Empty);
    }

    public void OrbitSphere(double yawDelta, double pitchDelta) =>
        SetSphereCamera(SphereYaw + yawDelta, SpherePitch + pitchDelta, SphereDistance);

    public void ZoomSphere(double factor) =>
        SetSphereCamera(SphereYaw, SpherePitch, SphereDistance * factor);

    public void ResetSphereCamera() => SetSphereCamera(0, 0, EarthProjection.SphereCamDist);

    /// <summary>Zoom/pan of the planar views, shared by all cells (A-31).</summary>
    public MapView MapView { get; private set; } = MapView.Identity;
    public event EventHandler? MapViewChanged;

    public void SetMapView(MapView view)
    {
        var clamped = MapView.Clamped(view.Zoom, view.CenterU, view.CenterV);
        if (clamped == MapView) return;
        MapView = clamped;
        MapViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Wheel zoom about the screen UV under the mouse.</summary>
    public void ZoomMapAt(double su, double sv, double factor) => SetMapView(MapView.ZoomAt(su, sv, factor));

    /// <summary>Drag pan by a screen-UV delta; no-op at 1x (whole map visible).</summary>
    public void PanMap(double dsu, double dsv) => SetMapView(MapView.Pan(dsu, dsv));

    public void ResetMapView() => SetMapView(MapView.Identity);

    /// <summary>
    /// A-33/A-34: raw/mean cells of the same variable and level share one color scale
    /// (see <see cref="ColorScale"/>). Off by default.
    /// </summary>
    public bool UnifyColorScale { get; private set; }
    public event EventHandler? UnifyColorScaleChanged;

    public void SetUnifyColorScale(bool on)
    {
        if (UnifyColorScale == on) return;
        UnifyColorScale = on;
        UnifyColorScaleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A-34: squared_error / variance / CRPS cells of the same variable, level
    /// and kind share one color scale. Off by default; independent of
    /// <see cref="UnifyColorScale"/> (raises the same event).
    /// </summary>
    public bool UnifyDerivedColorScale { get; private set; }

    public void SetUnifyDerivedColorScale(bool on)
    {
        if (UnifyDerivedColorScale == on) return;
        UnifyDerivedColorScale = on;
        UnifyColorScaleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Display units for valid times (e.g. "hours since 1959-01-01").</summary>
    public string TimeUnit { get; private set; } = string.Empty;

    /// <summary>Raised after a load completes (frames + leads rebuilt).</summary>
    public event EventHandler? LoadChanged;

    /// <summary>Raised when the dataset list changes (import/remove).</summary>
    public event EventHandler? DatasetsChanged;

    /// <summary>Raised when a cell's channel rule changes.</summary>
    public event EventHandler? CellSelectionsChanged;

    /// <summary>Raised when the split grid changes.</summary>
    public event EventHandler? SplitChanged;

    /// <summary>Raised when <see cref="SelectedCell"/> changes.</summary>
    public event EventHandler? SelectedCellChanged;

    /// <summary>Raised when <see cref="Projection"/> changes.</summary>
    public event EventHandler? ProjectionChanged;

    public void NotifyDatasetsChanged()
    {
        // A removed dataset invalidates the cells that showed it.
        SyncCellsToSplit();
        DatasetsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Creates the cache directory and turns on the derived disk cache.
    /// Called once by the engine bootstrap; headless harnesses skip it to
    /// stay in-memory.
    /// </summary>
    public void ApplyCacheSettings()
    {
        CacheStore.Ensure();
        DiskCacheEnabled = true;
    }

    /// <summary>
    /// Validates and stores one cell's channel rule; null clears the cell.
    /// Returns false when rejected.
    /// </summary>
    public bool TrySetCellSelection(int cell, ChannelSelection? sel)
    {
        if (cell < 0 || cell >= _cells.Count) return false;
        if (sel is not null && !ChannelOptions.Validate(this, sel).Ok) return false;
        if (_cells[cell] == sel) return true;
        _cells[cell] = sel;
        UpdatePins();
        CellSelectionsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The slices a selection displays (empty before a Load).</summary>
    public IReadOnlyList<SliceKey> DisplayKeys(ChannelSelection sel) =>
        Context is { } ctx ? ChannelLoader.DisplayKeys(ctx, sel) : Array.Empty<SliceKey>();

    /// <summary>Cells' selections whose display data is not in the store yet.</summary>
    public IReadOnlyList<ChannelSelection> SelectionsMissingData() =>
        _cells.OfType<ChannelSelection>().Distinct()
            .Where(s => DisplayKeys(s).Any(k => !Channels.Contains(k)))
            .ToList();

    /// <summary>
    /// Reads/computes the data the selections need for the current Load range
    /// (A-13). Worker-safe: reads the registry, the confirmed range and the
    /// store; mutates nothing. Commit the result with <see cref="CommitChannels"/>.
    /// </summary>
    public List<Slice> PrepareChannels(IReadOnlyList<ChannelSelection> selections,
        Func<IZarrReader> readerFactory, CancellationToken ct = default,
        IProgress<JobProgress>? progress = null)
    {
        var ctx = Context ?? throw new InvalidOperationException("Load data first.");
        return ChannelLoader.Prepare(ctx, selections, Channels, readerFactory, ct, progress);
    }

    /// <summary>Adds prepared slices (main thread) and lets cells re-resolve.</summary>
    public void CommitChannels(IReadOnlyList<Slice> slices)
    {
        Channels.AddRange(slices);
        UpdatePins();
        ChannelDataChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Synchronous prepare + commit of every missing channel (headless harnesses).</summary>
    public void EnsureChannels(Func<IZarrReader> readerFactory)
    {
        var missing = SelectionsMissingData();
        if (missing.Count > 0) CommitChannels(PrepareChannels(missing, readerFactory));
    }

    /// <summary>Pins the slices the cells display so the LRU never drops them.</summary>
    private void UpdatePins()
    {
        Channels.SetPinned(_cells.OfType<ChannelSelection>().SelectMany(DisplayKeys));
    }

    /// <summary>
    /// Sets the split grid; the rule list is resized to rows × cols
    /// (kept entries survive, new cells start empty).
    /// </summary>
    public void SetSplit(int rows, int cols)
    {
        if (rows < 1 || cols < 1)
            throw new ArgumentOutOfRangeException(nameof(rows), "Split must be at least 1x1.");
        if (SplitRows == rows && SplitCols == cols) return;
        SplitRows = rows;
        SplitCols = cols;
        SyncCellsToSplit();
        if (SelectedCell >= CellCount)
        {
            SelectedCell = CellCount - 1;
            SelectedCellChanged?.Invoke(this, EventArgs.Empty);
        }
        SplitChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Resizes the rule list to the split size (new cells are empty) and
    /// clears rules that are no longer valid. Never picks a channel (A-17).
    /// </summary>
    private void SyncCellsToSplit()
    {
        bool changed = false;
        while (_cells.Count > CellCount)
        {
            _cells.RemoveAt(_cells.Count - 1);
            changed = true;
        }
        while (_cells.Count < CellCount)
        {
            _cells.Add(null);
            changed = true;
        }
        for (int i = 0; i < _cells.Count; i++)
            if (_cells[i] is { } sel && !ChannelOptions.Validate(this, sel).Ok)
            {
                _cells[i] = null;
                changed = true;
            }
        if (changed)
        {
            UpdatePins();
            CellSelectionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Switches the shared projection (all cells follow).</summary>
    public void SetProjection(EarthProjectionMode mode)
    {
        if (Projection == mode) return;
        Projection = mode;
        // Map UV means a different place in each projection: start the new one whole.
        MapView = MapView.Identity;
        ProjectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selects a cell (drives the Plan 6 border highlight).</summary>
    public void SelectCell(int cell)
    {
        if (cell < 0 || cell >= CellCount)
            throw new ArgumentOutOfRangeException(nameof(cell));
        if (SelectedCell == cell) return;
        SelectedCell = cell;
        SelectedCellChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Synchronous load: <see cref="PrepareLoad"/> then <see cref="CommitLoad"/>.
    /// Used by headless harnesses; the app runs PrepareLoad on a worker (A-15).
    /// </summary>
    public LoadOutcome Load(Func<IZarrReader> readerFactory, LoadRequest request)
    {
        var prepared = PrepareLoad(readerFactory, request);
        CommitLoad(prepared);
        return prepared.Outcome;
    }

    /// <summary>
    /// Plans a Load (A-13: the Load button only fixes the time range; data is
    /// read when a channel is selected) and reads, for the new range, the
    /// channels the cells already show, so they stay visible. Worker-safe:
    /// nothing live is touched, so a cancelled or failed load leaves the app
    /// as it was.
    /// </summary>
    public PreparedLoad PrepareLoad(Func<IZarrReader> readerFactory, LoadRequest request,
        CancellationToken ct = default, IProgress<JobProgress>? progress = null)
    {
        var outcome = LoadPlanner.Plan(Registry.Datasets, request);
        var selected = _cells.OfType<ChannelSelection>().Distinct()
            .Where(s => ChannelOptions.Validate(this, s).Ok).ToList();
        var slices = selected.Count == 0
            ? new List<Slice>()
            : ChannelLoader.Prepare(ContextFor(outcome), selected,
                new ChannelStore(), readerFactory, ct, progress);
        ct.ThrowIfCancellationRequested();
        return new PreparedLoad(outcome, slices);
    }

    /// <summary>Makes a prepared load live (main thread) and raises the load events.</summary>
    public void CommitLoad(PreparedLoad prepared)
    {
        // Cells first: LoadChanged/Playback.Changed subscribers (visualization
        // cells, selector rows) must see valid-or-empty rules when the load
        // and playback events fire below. Load never picks a channel (A-17).
        SyncCellsToSplit();
        if (SelectedCell >= CellCount)
        {
            SelectedCell = CellCount - 1;
            SelectedCellChanged?.Invoke(this, EventArgs.Empty);
        }
        // The old range's data is useless for the new range.
        Channels.Clear();
        DataGeneration++;
        LastOutcome = prepared.Outcome;
        Channels.AddRange(prepared.Slices);
        UpdatePins();
        ApplyLoad(prepared.Outcome);
    }

    /// <summary>Rebuilds playback + display state from an existing outcome (no IO).</summary>
    public void ApplyLoad(LoadOutcome outcome)
    {
        LastOutcome = outcome;
        // 표시 단위를 먼저: Playback.Changed 구독자가 시각을 바로 그린다.
        TimeUnit = Registry.Datasets
            .Select(d => d.TimeUnit)
            .FirstOrDefault(u => !string.IsNullOrEmpty(u)) ?? string.Empty;
        Playback.SetTimeline(PlaybackTimeline.From(outcome));
        LoadChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 재생 변경(모드 전환, 예보 고정의 예보 변경)을 Load 요청으로 바꾼다(A-27). Start·End는 마지막
    /// Load 그대로이고 모드·예보·리드·현재 바 위치만 바뀐다. Load한 적이 없으면 null.
    /// </summary>
    public LoadRequest? RequestFor(PlaybackChange change) =>
        LastOutcome?.Request is { } last
            ? last with { Mode = change.Mode, Init = change.Init, LeadHours = change.LeadHours, Focus = change.Focus }
            : null;

    /// <summary>동기 다시 올리기(하니스용). 앱은 Main이 백그라운드 작업으로 같은 일을 한다.</summary>
    public LoadOutcome? ReloadPlayback(Func<IZarrReader> readerFactory, PlaybackChange change) =>
        RequestFor(change) is { } request ? Load(readerFactory, request) : null;

    /// <summary>Formatted valid time of the current frame ("—" when empty).</summary>
    public string FormatCurrentTime() =>
        Playback.FrameCount == 0
            ? "—"
            : TimeUtils.Format(Playback.CurrentTime, TimeUnit);
}
