using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// Single owner of shared state (SPEC Plan 4): dataset list, load result,
/// playback timeline, and the display time unit. Panels only subscribe to
/// <see cref="LoadChanged"/> / <see cref="DatasetsChanged"/> and render.
/// Pure C# (no Godot dependency) so the regression harness drives it directly;
/// per-frame slice lookup for VisualizationPanel lands in Plan 6.
/// </summary>
public sealed class AppState
{
    public DatasetRegistry Registry { get; } = new();
    public DataCache Cache { get; } = new();
    public PlaybackState Playback { get; } = new();
    public DerivedStore Derived { get; } = new();
    public CacheStore CacheStore { get; } = new();

    public AppState()
    {
        // The settings dialog edits CacheStore.Dir; derived grids follow it.
        // Derived.CacheDir stays null (in-memory only) until ApplyCacheSettings
        // or a dir change, so headless harnesses never touch the disk.
        CacheStore.DirChanged += (_, _) => Derived.CacheDir = CacheStore.Dir;
    }

    public LoadOutcome? LastOutcome { get; private set; }

    /// <summary>
    /// One channel rule per split cell, in cell order (row-major).
    /// Count always equals <see cref="CellCount"/>; each cell shows exactly
    /// one channel. All cells share one projection and one frame number.
    /// </summary>
    public IReadOnlyList<ChannelSelection> CellSelections => _cells;

    private readonly List<ChannelSelection> _cells = new();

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

    public void NotifyDatasetsChanged() =>
        DatasetsChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Points derived-grid persistence at the cache directory (SPEC: cache
    /// files are written at load finalize). Called once by the engine
    /// bootstrap; headless harnesses skip it to stay in-memory.
    /// </summary>
    public void ApplyCacheSettings()
    {
        CacheStore.Ensure();
        Derived.CacheDir = CacheStore.Dir;
    }

    /// <summary>Validates and stores one cell's channel rule. Returns false when rejected.</summary>
    public bool TrySetCellSelection(int cell, ChannelSelection sel)
    {
        if (cell < 0 || cell >= _cells.Count) return false;
        if (!ChannelOptions.Validate(this, sel).Ok) return false;
        if (_cells[cell] == sel) return true;
        _cells[cell] = sel;
        CellSelectionsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Sets the split grid; the rule list is resized to rows × cols
    /// (kept entries survive, new entries get the default rule).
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

    /// <summary>Resizes the rule list to the split size, preserving valid kept entries.</summary>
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
            var dflt = ChannelOptions.DefaultSelection(this);
            if (dflt is null) break; // no datasets loaded yet; Load fills in
            _cells.Add(dflt);
            changed = true;
        }
        for (int i = 0; i < _cells.Count; i++)
            if (!ChannelOptions.Validate(this, _cells[i]).Ok)
            {
                var dflt = ChannelOptions.DefaultSelection(this);
                if (dflt is not null && _cells[i] != dflt)
                {
                    _cells[i] = dflt;
                    changed = true;
                }
            }
        if (changed)
            CellSelectionsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Switches the shared projection (all cells follow).</summary>
    public void SetProjection(EarthProjectionMode mode)
    {
        if (Projection == mode) return;
        Projection = mode;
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
    /// Plans, bulk-loads every channel of every dataset in range (SPEC: all at
    /// load time, never during interaction), then rebuilds the playback timeline
    /// from the union of plan frames. Throws on read errors (cache is cleared
    /// first); the caller surfaces the message.
    /// </summary>
    public LoadOutcome Load(Func<IZarrReader> readerFactory, LoadRequest request)
    {
        var outcome = LoadPlanner.Plan(Registry.Datasets, request);
        Cache.Clear();
        using var reader = readerFactory();
        foreach (var plan in outcome.Plans)
        {
            reader.Open(plan.Dataset.Path);
            foreach (var variable in plan.Dataset.Variables)
                Cache.LoadDataset(plan.Dataset, plan, variable.Name, reader);
        }
        // Cells first: LoadChanged/Playback.Changed subscribers (visualization
        // cells, selector rows) must see a valid per-cell rule when the load
        // and playback events fire below.
        SyncCellsToSplit();
        if (SelectedCell >= CellCount)
        {
            SelectedCell = CellCount - 1;
            SelectedCellChanged?.Invoke(this, EventArgs.Empty);
        }
        ApplyLoad(outcome);
        Derived.Precompute(this);
        return outcome;
    }

    /// <summary>Rebuilds playback + display state from an existing outcome (no IO).</summary>
    public void ApplyLoad(LoadOutcome outcome)
    {
        LastOutcome = outcome;

        var union = new SortedSet<double>();
        foreach (var plan in outcome.Plans)
            foreach (double f in plan.Frames)
                union.Add(f);
        // Preserve the current lead choice when it survives the reload.
        long preferred = Playback.SelectedLeadHours;
        Playback.SetFrames(union);

        var leads = new SortedSet<long>();
        foreach (var plan in outcome.Plans)
        {
            if (!plan.Dataset.IsForecast) continue;
            for (int i = plan.LeadStartIndex;
                 i < plan.LeadEndIndexExclusive && i < plan.Dataset.LeadHours.Length;
                 i++)
                leads.Add(plan.Dataset.LeadHours[i]);
        }
        Playback.SetLeadOptions(leads, preferred);

        TimeUnit = Registry.Datasets
            .Select(d => d.TimeUnit)
            .FirstOrDefault(u => !string.IsNullOrEmpty(u)) ?? string.Empty;

        LoadChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Formatted valid time of the current frame ("—" when empty).</summary>
    public string FormatCurrentTime() =>
        Playback.FrameCount == 0
            ? "—"
            : TimeUtils.Format(Playback.CurrentTime, TimeUnit);
}
