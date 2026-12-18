using System.Collections.Generic;
using System;
using System.Linq;
using Godot;
using WeatherVisGodot.Core;

namespace WeatherVisGodot;

// Run explicitly: Godot --path . res://scenes/NativeSmoke.tscn
public partial class NativeSmoke : Node
{
    public override async void _Ready()
    {
        try
        {
            if (!ClassDB.ClassExists("ZarrBridge"))
                throw new Exception("GDExtension class ZarrBridge was not registered.");
            var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate<Main>();
            AddChild(main);
            // The headless dummy window has no useful viewport dimensions.
            if (DisplayServer.GetName() == "headless")
            {
                main.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
                main.Size = new Vector2(1600, 900);
            }
            var state = main.State;
            foreach (string fixture in new[] { "mini_gt.zarr", "mini_forecast.zarr", "mini_ensemble.zarr" })
            using (var reader = new NativeZarrReader())
            {
                string sample = ProjectSettings.GlobalizePath("res://data/samples/" + fixture);
                using var mock = new ZarrBridgeMock();
                var expected = mock.Open(sample);
                var actual = reader.Open(sample);
                foreach (var array in expected.Arrays)
                {
                    var match = actual.Arrays.Single(a => a.Name == array.Name);
                    if (!match.Shape.SequenceEqual(array.Shape) || !match.DimNames.SequenceEqual(array.DimNames))
                        throw new Exception($"Schema mismatch: {array.Name}");
                    int count = checked((int)array.Shape.Aggregate(1L, (a, b) => a * b));
                    var want = new double[count];
                    var got = new double[count];
                    if (array.Name is "temperature" or "2m_temperature")
                    {
                        var floats = new float[count];
                        mock.ReadF32(array.Name, new long[array.Shape.Length], array.Shape, floats);
                        for (int i = 0; i < count; i++) want[i] = floats[i];
                    }
                    else mock.ReadF64(array.Name, new long[array.Shape.Length], array.Shape, want);
                    reader.ReadF64(array.Name, new long[array.Shape.Length], array.Shape, got);
                    // Exercise a nonzero time origin through the float32 ABI too.
                    if (array.Name == "2m_temperature")
                    {
                        var origin = new long[array.Shape.Length];
                        origin[0] = 1;
                        var shape = (long[])array.Shape.Clone();
                        shape[0] = 1;
                        int slabCount = checked((int)shape.Aggregate(1L, (a, b) => a * b));
                        var slab = new float[slabCount];
                        var reference = new float[slabCount];
                        reader.ReadF32(array.Name, origin, shape, slab);
                        mock.ReadF32(array.Name, origin, shape, reference);
                        if (slab.Where((v, i) => Math.Abs(v - reference[i]) > 0.0001).Any())
                            throw new Exception("Nonzero-origin slab mismatch.");
                    }
                    if (got.Where((v, i) => double.IsNaN(v) != double.IsNaN(want[i]) || (!double.IsNaN(v) && Math.Abs(v - want[i]) > 0.0001)).Any())
                        throw new Exception($"Values mismatch: {array.Name}");
                }
            }
            CheckNetcdfParity();
            await CheckConventionDetection(main);
            using (var reader = new NativeZarrReader())
                state.Registry.Import(reader, ProjectSettings.GlobalizePath(
                    "res://data/samples/wb2_era5_64x32_sample.zarr"), new ImportOptions(TimeConvention.ValidTime));
            state.NotifyDatasetsChanged();
            var ds = state.Registry.Datasets.Single();
            var outcome = state.Load(() => new NativeZarrReader(), new LoadRequest(ds.ValidStart, ds.ValidEnd));
            if (outcome.Warning != null || state.LastOutcome != outcome)
                throw new Exception("WB2 sample did not load.");
            if (state.Channels.Count != 0)
                throw new Exception("Load read channel data before any channel was selected (A-13).");
            if (state.Playback.FrameCount != 6)
                throw new Exception("Expected six WB2 playback frames.");
            if (state.CellSelections.Any(sel => sel is not null))
                throw new Exception("Load picked a channel by itself (A-17).");
            var rows = (SpinBox)main.FindChild("RowsSpin", true, false);
            var cols = (SpinBox)main.FindChild("ColsSpin", true, false);
            rows.GetLineEdit().Text = "3";
            rows.GetLineEdit().EmitSignal(LineEdit.SignalName.TextChanged, "3");
            cols.GetLineEdit().Text = "2";
            cols.GetLineEdit().EmitSignal(LineEdit.SignalName.TextChanged, "2");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var panel = (GridContainer)main.FindChild("VisualizationPanel", true, false);
            if (state.SplitRows != 3 || state.SplitCols != 2 || panel.GetChildCount() != 6)
                throw new Exception("Rows/Columns text entry did not create a 3x2 grid.");
            var cells = panel.GetChildren().Cast<Control>().ToArray();
            if (cells[2].Position.Y <= cells[0].Position.Y || cells[1].Position.X <= cells[0].Position.X)
                throw new Exception("Split cells did not occupy distinct rows and columns.");
            if (cells.Any(cell => cell.Position.X + cell.Size.X > panel.Size.X + 1))
                throw new Exception("Cell labels forced grid outside viewport.");
            // Pick through the first cell's dropdowns like a user (A-17/A-22).
            async Task Pick(string optionName, string text)
            {
                var option = (OptionButton)main.FindChild(optionName, true, false);
                int index = Enumerable.Range(0, option.ItemCount).First(i => option.GetItemText(i) == text);
                option.Select(index);
                option.EmitSignal(OptionButton.SignalName.ItemSelected, index);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            await Pick("DatasetOption", "GT");
            await Pick("VarOption", "temperature");
            var level = (OptionButton)main.FindChild("LevelOption", true, false);
            // 13 levels plus the "— select —" placeholder; no level picked yet.
            if (level.Disabled || level.ItemCount != 14 || level.Selected != 0 || state.CellSelections[0] is not null)
                throw new Exception("Leveled variable must wait for an explicit level pick.");
            await Pick("LevelOption", "850");
            if (state.CellSelections[0] is not { LevelIndex: >= 0, Derived: DerivedKind.Raw })
                throw new Exception("GT temperature@850 raw was not applied after the level pick.");
            await Pick("VarOption", "2m_temperature");
            level = (OptionButton)main.FindChild("LevelOption", true, false);
            if (!level.Disabled || level.ItemCount != 2 ||
                state.CellSelections[0] is not { LevelIndex: ChannelSelection.NoLevel })
                throw new Exception("Surface variable did not select disabled NoLevel.");
            state.SetSplit(2, 2);
            state.Playback.GoLast();
            state.Playback.GoFirst();
            state.Playback.SetRepeat(true);
            state.Playback.SetPlaying(true);
            state.Playback.Update(state.Playback.StepIntervalSec);
            state.Playback.SetPlaying(false);
            if (state.Playback.CurrentIndex != 1)
                throw new Exception("Native sample playback did not advance.");
            foreach (EarthProjectionMode projection in Enum.GetValues<EarthProjectionMode>())
            {
                state.SetProjection(projection);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            // A-31: planar zoom/pan is shared by every cell's shader.
            state.SetProjection(EarthProjectionMode.Robinson);
            state.ZoomMapAt(0.25, 0.25, 4);
            state.PanMap(-0.05, 0.02);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            foreach (var child in panel.GetChildren())
            {
                var rect = (ColorRect)((Node)child).FindChild("EarthRect", true, false);
                var mat = (ShaderMaterial)rect.Material;
                if (Math.Abs((double)mat.GetShaderParameter("map_zoom") - state.MapView.Zoom) > 1e-6 ||
                    (((Vector2)mat.GetShaderParameter("map_center")) -
                     new Vector2((float)state.MapView.CenterU, (float)state.MapView.CenterV)).Length() > 1e-5)
                    throw new Exception("A cell did not follow the shared planar zoom/pan.");
            }
            state.ResetMapView();
            state.SetProjection(EarthProjectionMode.Sphere);
            foreach (var split in new[] { (Rows: 1, Cols: 3), (Rows: 3, Cols: 1) })
            {
                state.SetSplit(split.Rows, split.Cols);
                // Nested containers settle their queued sorts across frames.
                for (int frame = 0; frame < 8; frame++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                foreach (var child in panel.GetChildren())
                {
                    var viewport = (AspectRatioContainer)child.FindChild("Aspect", true, false);
                    var rect = viewport.GetNode<ColorRect>("EarthRect");
                    if ((rect.Size - viewport.Size).Length() > 1 || rect.Position.Length() > 1)
                        throw new Exception($"Sphere viewport did not fill cell: quad={rect.Size}, area={viewport.Size}, pos={rect.Position}, ratio={viewport.Ratio}.");
                    double aspect = (double)((ShaderMaterial)rect.Material).GetShaderParameter("aspect");
                    if (Math.Abs(aspect - rect.Size.X / rect.Size.Y) > 0.001)
                        throw new Exception("Sphere shader aspect did not match viewport.");
                }
            }
            state.SetSplit(2, 2);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print("SPHERE VIEWPORT PASS: full cell area and actual aspect in tall and wide cells.");
            var earth = (ColorRect)panel.GetChild(0).FindChild("EarthRect", true, false);
            earth.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseMotion
                { ButtonMask = MouseButtonMask.Left, Relative = new Vector2(100, 40) });
            earth.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton
                { ButtonIndex = MouseButton.WheelUp, Pressed = true });
            foreach (var child in panel.GetChildren())
            {
                var rect = (ColorRect)child.FindChild("EarthRect", true, false);
                var material = (ShaderMaterial)rect.Material;
                if (Math.Abs((double)material.GetShaderParameter("camera_yaw") - state.SphereYaw) > 0.001 ||
                    Math.Abs((double)material.GetShaderParameter("cam_dist") - state.SphereDistance) > 0.001)
                    throw new Exception("Sphere camera did not synchronize to all cell shaders.");
            }
            earth.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton
                { ButtonIndex = MouseButton.Left, Pressed = true, DoubleClick = true });
            if (state.SphereYaw != 0 || state.SphereDistance != EarthProjection.SphereCamDist)
                throw new Exception("Sphere double-click reset failed.");
            GD.Print("UI SMOKE PASS: 3x2 text entry/layout, variable levels, synchronized sphere drag/zoom/reset.");
            await CheckLoadingPopup(main);
            await CheckSharedChannels(main);
            CheckGpuDerived(main);
            await CheckSectionFolding(main);
            await CheckSplitPicker(main);
            await CheckPlayer(main);
            await CheckPlaybackModes(main);
            await CheckLoadPanel(main);
            GD.Print("NATIVE SMOKE PASS: GDExtension, fixture values, WB2 import/load, split, five projections.");
            string? shot = OS.GetCmdlineUserArgs()
                .FirstOrDefault(a => a.StartsWith("--screenshot="))?["--screenshot=".Length..];
            if (shot is not null)
            {
                await SaveScreenshot(main, state, shot);
                GetTree().Quit();
                return;
            }
            if (OS.GetCmdlineUserArgs().Contains("--native-preview"))
            {
                state.SetProjection(EarthProjectionMode.Equiangular);
                state.Playback.GoFirst();
                return;
            }
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError($"NATIVE SMOKE FAIL: {e}");
            GetTree().Quit(1);
        }
    }

    /// <summary>
    /// A-16: the native reader passes CF attrs through, the detector reads
    /// them, and the import dialog shows the result. The real NeuralGCM
    /// store carries no clue (estimated Init-time); the fixtures say
    /// "valid time". Skips the large WB2 samples when they are absent.
    /// </summary>
    /// <summary>
    /// A-28/A-29: each converted .nc sample must expose the same arrays, dims
    /// and values through the bridge as its zarr source. An array whose dim is
    /// unlimited in netCDF (the dim length differs across arrays in the zarr)
    /// may be longer there; the extra rows must read as NaN.
    /// </summary>
    private static void CheckNetcdfParity()
    {
        foreach (string stem in new[] { "mini_gt", "mini_forecast", "mini_ensemble", "wb2_era5_64x32_sample" })
        {
            string zarrPath = ProjectSettings.GlobalizePath($"res://data/samples/{stem}.zarr");
            string ncPath = ProjectSettings.GlobalizePath($"res://data/samples/{stem}.nc");
            if (!System.IO.File.Exists(ncPath))
                throw new Exception($"netCDF sample missing: {ncPath} (run data/scripts/zarr_to_netcdf.py)");
            using var zr = new NativeZarrReader();
            using var nr = new NativeZarrReader();
            var zs = zr.Open(zarrPath);
            var ns = nr.Open(ncPath);
            if (zs.TimeUnits != ns.TimeUnits)
                throw new Exception($"{stem}: time units differ ('{zs.TimeUnits}' vs '{ns.TimeUnits}').");
            foreach (var za in zs.Arrays)
            {
                var na = ns.Arrays.SingleOrDefault(a => a.Name == za.Name)
                    ?? throw new Exception($"{stem}.nc lacks array {za.Name}.");
                if (!na.DimNames.SequenceEqual(za.DimNames) || na.Dtype != za.Dtype)
                    throw new Exception($"{stem}.nc: {za.Name} dims/dtype differ.");
                if (na.Shape.Zip(za.Shape).Any(p => p.First < p.Second))
                    throw new Exception($"{stem}.nc: {za.Name} is shorter than in zarr.");
                foreach (var (k, v) in za.Attrs ?? new Dictionary<string, string>())
                    if (na.Attr(k) != v)
                        throw new Exception($"{stem}.nc: {za.Name} attr {k} differs.");
                int count = checked((int)za.Shape.Aggregate(1L, (a, b) => a * b));
                var want = new double[count];
                var got = new double[count];
                zr.ReadF64(za.Name, new long[za.Shape.Length], za.Shape, want);
                nr.ReadF64(za.Name, new long[za.Shape.Length], za.Shape, got);
                for (int i = 0; i < count; i++)
                    if (!(want[i].Equals(got[i])))
                        throw new Exception($"{stem}.nc: {za.Name}[{i}] = {got[i]}, zarr {want[i]}.");
                if (!na.Shape.SequenceEqual(za.Shape))
                {
                    var origin = new long[na.Shape.Length];
                    var extra = (long[])na.Shape.Clone();
                    for (int d = 0; d < na.Shape.Length; d++)
                        if (na.Shape[d] != za.Shape[d]) { origin[d] = za.Shape[d]; extra[d] = na.Shape[d] - za.Shape[d]; }
                    var tail = new float[checked((int)extra.Aggregate(1L, (a, b) => a * b))];
                    nr.ReadF32(za.Name, origin, extra, tail);
                    if (tail.Any(v => !float.IsNaN(v)))
                        throw new Exception($"{stem}.nc: {za.Name} rows beyond zarr extent are not NaN.");
                }
            }
            // Import builds the same dataset from either format.
            var registry = new DatasetRegistry();
            var options = new ImportOptions(TimeConvention.ValidTime,
                stem == "mini_ensemble" ? "number" : null);
            WeatherDataset fromZarr, fromNc;
            using (var r = new NativeZarrReader()) fromZarr = registry.Build(r, zarrPath, options);
            using (var r = new NativeZarrReader()) fromNc = registry.Build(r, ncPath, options);
            if (fromZarr.Kind != fromNc.Kind || fromZarr.EnsembleDim != fromNc.EnsembleDim ||
                !fromZarr.InitTimes.SequenceEqual(fromNc.InitTimes) ||
                !fromZarr.Latitudes.SequenceEqual(fromNc.Latitudes) ||
                !fromZarr.Longitudes.SequenceEqual(fromNc.Longitudes) ||
                !fromZarr.Levels.SequenceEqual(fromNc.Levels) ||
                !fromZarr.LeadHours.SequenceEqual(fromNc.LeadHours) ||
                !fromZarr.MemberIds.SequenceEqual(fromNc.MemberIds) ||
                !fromZarr.Variables.Select(v => v.Name).SequenceEqual(fromNc.Variables.Select(v => v.Name)))
                throw new Exception($"{stem}: netCDF import differs from zarr import.");
        }
    }

    private async Task CheckConventionDetection(Main main)
    {
        string Res(string name) => ProjectSettings.GlobalizePath("res://data/samples/" + name);
        using (var reader = new NativeZarrReader())
        {
            var fx = reader.Open(Res("mini_forecast.zarr"));
            if (fx.Arrays.Single(a => a.Name == "time").Attr("long_name") != "valid time")
                throw new Exception("Native schema did not pass the time long_name attribute.");
            if (ConventionDetector.Detect(fx) is not { Convention: TimeConvention.ValidTime, Confident: true })
                throw new Exception("Fixture forecast was not detected as valid-time.");
        }
        string ngcm = Res("wb2_neuralgcm_ens_240x121_2020010100_372h.zarr");
        if (DirAccess.DirExistsAbsolute(ngcm))
        {
            using var reader = new NativeZarrReader();
            var schema = reader.Open(ngcm);
            if (schema.Arrays.Single(a => a.Name == "time").Attr("units") != "hours since 2019-12-15")
                throw new Exception("Native schema did not pass the NeuralGCM time units.");
            if (ConventionDetector.Detect(schema) is not { Convention: TimeConvention.InitTime, Confident: false })
                throw new Exception("NeuralGCM store should be estimated as init-time.");
        }

        var dialog = GD.Load<PackedScene>("res://scenes/ImportDialog.tscn").Instantiate<UI.ImportDialog>();
        main.AddChild(dialog);
        dialog.Setup(() => new NativeZarrReader());
        var path = dialog.GetNode<LineEdit>("Main/PathRow/PathEdit");
        var label = dialog.GetNode<Label>("Main/ConventionRow/DetectedLabel");
        var fold = dialog.GetNode<FoldableContainer>("Main/ConventionFold");
        path.Text = Res("mini_forecast.zarr");
        path.EmitSignal(LineEdit.SignalName.TextSubmitted, path.Text);
        if (!dialog.GetNode<Control>("Main/ConventionRow").Visible)
            throw new Exception("Convention row hidden for a forecast.");
        if (!label.Text.StartsWith("Valid-time (detected:") || !fold.Visible || !fold.Folded)
            throw new Exception($"Import dialog convention display wrong: '{label.Text}'.");
        path.Text = Res("mini_gt.zarr");
        path.EmitSignal(LineEdit.SignalName.TextSubmitted, path.Text);
        if (dialog.GetNode<Control>("Main/ConventionRow").Visible || fold.Visible)
            throw new Exception("GT import must not show a time convention.");
        dialog.QueueFree();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        GD.Print("CONVENTION SMOKE PASS: native attrs, fixture valid-time, NeuralGCM estimated init-time, dialog display.");
    }

    /// <summary>
    /// A-15: the Load button reads on a worker behind the modal popup.
    /// A slow reader keeps the job running long enough to see the popup and
    /// cancel it; the previous load must survive the cancel. Then a normal
    /// load through the button must commit.
    /// </summary>
    private async Task CheckLoadingPopup(Main main)
    {
        var state = main.State;
        var loadPanel = (UI.DatasetLoadPanel)main.FindChild("DatasetLoad", true, false);
        var button = loadPanel.GetNode<Button>("LoadButton");
        var status = loadPanel.GetNode<Label>("StatusLabel");
        var popup = main.Jobs.GetNode<UI.LoadingPopup>("LoadingPopup");
        await WaitIdle(main);
        // Cell 1 shows a channel, so Load re-reads it (slowly) for the new range.
        if (state.CellSelections[0] is null)
            throw new Exception("Popup test needs a selected channel.");
        var outcomeBefore = state.LastOutcome;
        int generationBefore = state.DataGeneration;
        int framesBefore = state.Playback.FrameCount;
        var factory = loadPanel.ReaderFactory;
        loadPanel.ReaderFactory = () => new SlowReader(new NativeZarrReader(), 1500);

        button.EmitSignal(BaseButton.SignalName.Pressed);
        await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
        if (!main.Jobs.IsBusy || !popup.Visible)
            throw new Exception("Loading popup did not appear for a slow load.");
        if (state.LastOutcome != outcomeBefore || state.DataGeneration != generationBefore)
            throw new Exception("Live state changed while the load was still running.");
        popup.GetNode<Button>("Margin/Box/ButtonRow/CancelButton").EmitSignal(BaseButton.SignalName.Pressed);
        await WaitIdle(main);
        if (popup.Visible || state.LastOutcome != outcomeBefore || state.DataGeneration != generationBefore ||
            state.Playback.FrameCount != framesBefore ||
            !status.Text.StartsWith("Load cancelled"))
            throw new Exception($"Cancel did not keep the previous load (status '{status.Text}').");

        loadPanel.ReaderFactory = factory;
        button.EmitSignal(BaseButton.SignalName.Pressed);
        await WaitIdle(main);
        if (state.DataGeneration != generationBefore + 1 || !status.Text.StartsWith("Loaded") ||
            state.SelectionsMissingData().Count != 0)
            throw new Exception($"Background load did not commit (status '{status.Text}').");
        GD.Print("LOADING POPUP PASS: worker load, popup shown, cancel keeps state, commit on main thread.");
    }

    private async Task WaitIdle(Main main)
    {
        for (int i = 0; i < 1200 && (main.Jobs.IsBusy || main.Channels.IsBusy); i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (main.Jobs.IsBusy || main.Channels.IsBusy) throw new Exception("Background job did not finish.");
    }

    /// <summary>
    /// A-13 on the real app path: two cells showing the same channel read it
    /// once, hold one store entry and share one texture; a cancelled channel
    /// load puts the cell back to its previous channel.
    /// </summary>
    private async Task CheckSharedChannels(Main main)
    {
        var state = main.State;
        var list = (UI.DatasetListPanel)main.FindChild("DatasetList", true, false);
        var factory = list.ReaderFactory;
        var reads = new System.Collections.Concurrent.ConcurrentBag<string>();
        list.ReaderFactory = () => new CountingReader(new NativeZarrReader(), reads);
        await WaitIdle(main);
        state.SetSplit(1, 2);
        var gt = state.Registry.GroundTruths.First();
        int level850 = ChannelOptions.BuildLevelItems(state, ChannelSelection.GroundTruthId, "temperature")
            .First(l => l.Label == "850").Index;
        var t850 = new ChannelSelection(ChannelSelection.GroundTruthId, level850, "temperature", DerivedKind.Raw, -1);
        int blocksBefore = state.Channels.Count;
        state.TrySetCellSelection(0, t850);
        state.TrySetCellSelection(1, t850);
        await WaitIdle(main);
        for (int i = 0; i < 3; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var panel = (Viz.VisualizationPanel)main.FindChild("VisualizationPanel", true, false);
        var cells = panel.GetChildren().Cast<Viz.Visualization>().ToArray();
        if (reads.Count(r => r == "temperature") != 1 || state.Channels.Count != blocksBefore + 1)
            throw new Exception($"Same channel in two cells was read {reads.Count(r => r == "temperature")} times.");
        if (cells[0].SharedEntry is null || cells[0].SharedEntry != cells[1].SharedEntry ||
            cells[0].SharedEntry!.Texture is null)
            throw new Exception("Two cells with the same channel do not share one texture.");

        // Cancel a slow channel load: cell 2 must return to temperature@850.
        // Drop unpinned (LRU) blocks first so the new channel really loads.
        long budget = state.Channels.BudgetBytes;
        state.Channels.BudgetBytes = 1;
        state.Channels.BudgetBytes = budget;
        list.ReaderFactory = () => new SlowReader(new NativeZarrReader(), 800);
        var popup = main.Jobs.GetNode<UI.LoadingPopup>("LoadingPopup");
        state.TrySetCellSelection(1,
            new ChannelSelection(ChannelSelection.GroundTruthId, ChannelSelection.NoLevel, "2m_temperature", DerivedKind.Raw, -1));
        await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
        if (!popup.Visible) throw new Exception("Channel load did not show the popup.");
        popup.GetNode<Button>("Margin/Box/ButtonRow/CancelButton").EmitSignal(BaseButton.SignalName.Pressed);
        await WaitIdle(main);
        if (state.CellSelections[1] != t850)
            throw new Exception("Cancelled channel load did not restore the previous channel.");
        list.ReaderFactory = factory;
        GD.Print("SHARED CHANNEL PASS: one read, one store entry, one texture for two cells; cancel restores.");
    }

    /// <summary>
    /// A-21: the compute shader matches the CPU reference (1e-5 relative)
    /// for every kind, with NaNs, a grid size that is not a multiple of 4,
    /// and forced splits by grids and by latitude rows.
    /// </summary>
    private static void CheckGpuDerived(Main main)
    {
        if (main.State.Compute is not Viz.GpuDerivedCompute gpu)
        {
            GD.Print($"GPU DERIVED SKIP: no RenderingDevice ({main.State.Compute.Name}).");
            return;
        }
        var rnd = new Random(11);
        const int G = 3, M = 7, H = 37, W = 70, grid = H * W;
        var input = new float[G * M * grid];
        var truth = new float[G * grid];
        for (int i = 0; i < input.Length; i++) input[i] = (float)(rnd.NextDouble() * 40 + 250);
        for (int i = 0; i < truth.Length; i++) truth[i] = (float)(rnd.NextDouble() * 40 + 250);
        input[17] = float.NaN;
        truth[grid + 33] = float.NaN;
        long defaultChunk = gpu.ChunkBytes;
        double worst = 0;
        foreach (int mode in new[] { 0, 1, 2 }) // default, 2 grids per dispatch, 5 rows per dispatch
        {
            foreach (var kind in new[] { DerivedKind.SquaredError, DerivedKind.Mean, DerivedKind.Variance, DerivedKind.CRPS })
            {
                int m = kind == DerivedKind.SquaredError ? 1 : M;
                long chunk = mode switch { 0 => defaultChunk, 1 => (long)m * grid * 4 * 2, _ => (long)m * W * 4 * 5 };
                gpu.ChunkBytes = chunk;
                var cpuOut = new float[G * grid];
                var gpuOut = new float[G * grid];
                CpuDerivedCompute.Instance.Reduce(kind, G, m, H, W, input, truth, cpuOut);
                int before = gpu.Dispatches;
                gpu.Reduce(kind, G, m, H, W, input, truth, gpuOut);
                if (chunk != defaultChunk && gpu.Dispatches - before < 2)
                    throw new Exception($"Chunk {chunk} did not split the {kind} dispatch.");
                for (int i = 0; i < cpuOut.Length; i++)
                {
                    float a = cpuOut[i], b = gpuOut[i];
                    if (float.IsNaN(a) != float.IsNaN(b))
                        throw new Exception($"GPU {kind} NaN mismatch at {i} (cpu {a}, gpu {b}).");
                    if (float.IsNaN(a)) continue;
                    double rel = Math.Abs(a - b) / Math.Max(1e-3, Math.Abs(a));
                    worst = Math.Max(worst, rel);
                    if (rel > 1e-5)
                        throw new Exception($"GPU {kind} differs at {i}: cpu {a}, gpu {b} (rel {rel:g3}, chunk {chunk}).");
                }
            }
        }
        gpu.ChunkBytes = defaultChunk;
        // 사용자 버그: 채널 읽기는 백그라운드 스레드에서 돈다. 거기서 불러도 같은 값이어야 한다.
        foreach (var kind in new[] { DerivedKind.Mean, DerivedKind.Variance, DerivedKind.CRPS })
        {
            var cpuOut = new float[G * grid];
            var workerOut = new float[G * grid];
            CpuDerivedCompute.Instance.Reduce(kind, G, M, H, W, input, truth, cpuOut);
            System.Threading.Tasks.Task.Run(() => gpu.Reduce(kind, G, M, H, W, input, truth, workerOut)).Wait();
            for (int i = 0; i < cpuOut.Length; i++)
                if (float.IsNaN(cpuOut[i]) != float.IsNaN(workerOut[i]) ||
                    (!float.IsNaN(cpuOut[i]) && Math.Abs(cpuOut[i] - workerOut[i]) / Math.Max(1e-3, Math.Abs(cpuOut[i])) > 1e-5))
                    throw new Exception($"GPU {kind} from a worker thread differs at {i}: cpu {cpuOut[i]}, gpu {workerOut[i]}.");
        }
        GD.Print($"GPU DERIVED PASS: {gpu.Name} matches CPU for 4 kinds incl. NaN, 37x70 grid, grid and row splits, worker thread (worst rel {worst:g2}).");
    }

    /// <summary>
    /// Item 5: the grid picker previews on hover ("2 × 3"), sets the split on
    /// click, and stays in sync with the Rows/Cols spin boxes both ways.
    /// </summary>
    private async Task CheckSplitPicker(Main main)
    {
        var state = main.State;
        var split = (Viz.ScreenSplitController)main.FindChild("ScreenSplit", true, false);
        var rows = split.GetNode<SpinBox>("SplitRow/RowsSpin");
        var cols = split.GetNode<SpinBox>("SplitRow/ColsSpin");
        var picker = split.Picker;
        var grid = picker.GetNode<Control>("Box/Grid");
        int r0 = state.SplitRows, c0 = state.SplitCols;
        if (rows.GetParent() != cols.GetParent())
            throw new Exception("Rows and Cols are not on one line.");

        split.GetNode<Button>("SplitRow/GridButton").EmitSignal(BaseButton.SignalName.Pressed);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!picker.Visible || picker.CurrentRows != r0 || picker.CurrentCols != c0)
            throw new Exception("Grid picker did not open on the current split.");
        grid.EmitSignal(Control.SignalName.GuiInput,
            new InputEventMouseMotion { Position = UI.SplitGridPicker.CellCenter(2, 3) });
        if (picker.HoverRows != 2 || picker.HoverCols != 3 || picker.LabelText != "2 × 3")
            throw new Exception($"Hover preview wrong ('{picker.LabelText}').");
        if (state.SplitRows != r0 || state.SplitCols != c0)
            throw new Exception("Hover changed the split before a click.");
        grid.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = true, Position = UI.SplitGridPicker.CellCenter(2, 3),
        });
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (picker.Visible || state.SplitRows != 2 || state.SplitCols != 3 || rows.Value != 2 || cols.Value != 3)
            throw new Exception("Click did not set 2 × 3 and sync the spin boxes.");

        rows.Value = 4;
        if (state.SplitRows != 4 || state.SplitCols != 3) throw new Exception("Spin box did not set the split.");
        split.GetNode<Button>("SplitRow/GridButton").EmitSignal(BaseButton.SignalName.Pressed);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (picker.CurrentRows != 4 || picker.CurrentCols != 3) throw new Exception("Picker missed the spin-box split.");
        grid.EmitSignal(Control.SignalName.GuiInput, new InputEventKey { Keycode = Key.Left, Pressed = true });
        grid.EmitSignal(Control.SignalName.GuiInput, new InputEventKey { Keycode = Key.Enter, Pressed = true });
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (picker.Visible || state.SplitRows != 4 || state.SplitCols != 2)
            throw new Exception("Keyboard pick did not set 4 × 2.");
        state.SetSplit(r0, c0);
        GD.Print("SPLIT PICKER PASS: hover preview, click pick, keyboard pick, spin boxes in sync.");
    }

    /// <summary>
    /// Item 7 (A-20): icon buttons, shortcuts (ignored in text fields),
    /// 1-based frame entry, speed, per-frame ticks, snapping, hover tooltip.
    /// </summary>
    private async Task CheckPlayer(Main main)
    {
        var state = main.State;
        var pb = state.Playback;
        var top = (UI.TopBar)main.FindChild("TopBar", true, false);
        if (pb.FrameCount < 3) throw new Exception("Player test needs at least 3 frames.");
        const string btn = "Player/Box/PlayerRow/ControlButtons/";
        foreach (string name in new[] { "FirstButton", "PrevButton", "PlayButton", "NextButton", "LastButton", "RepeatButton" })
            if (top.GetNode<Button>(btn + name).Icon is null || top.GetNode<Button>(btn + name).Text != "")
                throw new Exception($"{name} is not an icon button.");

        async Task Key(Key k)
        {
            GetViewport().PushInput(new InputEventKey { Keycode = k, Pressed = true });
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        GetViewport().GuiReleaseFocus();
        pb.SetPlaying(false);
        pb.GoFirst();
        await Key(Godot.Key.Right);
        if (pb.CurrentIndex != 1) throw new Exception($"→ did not step (frame {pb.CurrentIndex}).");
        await Key(Godot.Key.Left);
        await Key(Godot.Key.End);
        if (pb.CurrentIndex != pb.FrameCount - 1) throw new Exception("End did not go to the last frame.");
        await Key(Godot.Key.Home);
        if (pb.CurrentIndex != 0) throw new Exception("Home did not go to the first frame.");
        var playIcon = top.GetNode<Button>(btn + "PlayButton").Icon;
        await Key(Godot.Key.Space);
        bool playing = pb.IsPlaying;
        var pauseIcon = top.GetNode<Button>(btn + "PlayButton").Icon;
        await Key(Godot.Key.Space);
        if (!playing || pb.IsPlaying || pauseIcon == playIcon) throw new Exception("Space did not toggle play/pause icon.");
        bool repeat = pb.Repeat;
        await Key(Godot.Key.R);
        if (pb.Repeat == repeat || top.GetNode<Button>(btn + "RepeatButton").ButtonPressed != pb.Repeat)
            throw new Exception("R did not toggle repeat.");
        pb.SetRepeat(repeat);

        var edit = top.GetNode<LineEdit>("Player/Box/PlayerRow/ControlInfo/FrameEdit");
        edit.GrabFocus();
        await Key(Godot.Key.Right);
        if (pb.CurrentIndex != 0) throw new Exception("Shortcut fired while typing in the frame field.");
        edit.Text = "3";
        edit.EmitSignal(LineEdit.SignalName.TextSubmitted, "3");
        var countLabel = top.GetNode<Label>("Player/Box/PlayerRow/ControlInfo/FrameCountLabel");
        if (pb.CurrentIndex != 2 || edit.Text != "3" || countLabel.Text != $"/ {pb.FrameCount}")
            throw new Exception($"Frame entry is not 1-based ({pb.CurrentIndex}, '{edit.Text}', '{countLabel.Text}').");

        top.ApplySpeed(4); // 8 fps
        pb.SetRepeat(true);
        pb.GoFirst();
        pb.SetPlaying(true);
        pb.Update(0.25 + 1e-6);
        int stepped = pb.CurrentIndex;
        pb.SetPlaying(false);
        pb.SetRepeat(repeat);
        top.ApplySpeed(2);
        if (stepped != 2 || Math.Abs(pb.StepIntervalSec - 0.5) > 1e-9)
            throw new Exception($"8 fps advanced {stepped} frames in 0.25 s (expected 2).");

        var bar = top.ValidBar;
        if (bar.Ticks.Count != pb.FrameCount) throw new Exception($"Valid bar ticks {bar.Ticks.Count} != frames {pb.FrameCount}.");
        float near2 = bar.XOf(pb.Frames[2]) + 2;
        bar._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(near2, 5) });
        bar._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = new Vector2(near2, 5) });
        if (pb.CurrentIndex != 2) throw new Exception("Valid bar does not snap a click to the nearest frame.");
        int probe = pb.FrameCount - 2;
        string tip = bar.GetTooltip(new Vector2(bar.XOf(pb.Frames[probe]), bar.Size.Y / 2));
        string expected = TimeUtils.Format(pb.Frames[probe], state.TimeUnit);
        if (!tip.Contains(expected))
            throw new Exception($"Valid bar tooltip '{tip}' does not name {expected}.");
        pb.GoFirst();
        GetViewport().GuiReleaseFocus();
        GD.Print($"PLAYER PASS: icons, Space/←/→/Home/End/R, typing guard, 1-based entry, 8 fps, {bar.Ticks.Count} ticks, snap, tooltip '{tip}'.");
    }

    /// <summary>
    /// A-33/A-34: with the DataSelector raw/mean switch on, ERA5 and NeuralGCM
    /// temperature cells at the same level share one min/max while a third cell
    /// at another level keeps its own; the derived switch leaves raw alone; off
    /// restores own ranges.
    /// </summary>
    private async Task CheckUnifiedColorScale(Main main, WeatherDataset era5, WeatherDataset ngcm)
    {
        var state = main.State;
        var saved = state.CellSelections.ToList();
        double common = era5.Levels.Intersect(ngcm.Levels).Max();
        int eraLv = Array.IndexOf(era5.Levels, common), ngcmLv = Array.IndexOf(ngcm.Levels, common);
        int otherLv = Array.FindIndex(era5.Levels, l => l != common);
        int savedRows = state.SplitRows, savedCols = state.SplitCols;
        if (state.CellCount < 3) state.SetSplit(1, 3);
        state.TrySetCellSelection(0, new ChannelSelection(era5.Id, eraLv, "temperature", DerivedKind.Raw, ChannelSelection.NoMember));
        state.TrySetCellSelection(1, new ChannelSelection(ngcm.Id, ngcmLv, "temperature", DerivedKind.Raw, ChannelSelection.NoMember));
        state.TrySetCellSelection(2, new ChannelSelection(era5.Id, otherLv, "temperature", DerivedKind.Raw, ChannelSelection.NoMember));
        state.EnsureChannels(() => new NativeZarrReader());
        for (int f = 0; f < 4; f++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var panel = (GridContainer)main.FindChild("VisualizationPanel", true, false);
        var cells = panel.GetChildren().OfType<Viz.Visualization>().ToArray();
        var own0 = cells[0].OwnRange ?? throw new Exception("Cell 1 has no data for the color-scale check.");
        var own1 = cells[1].OwnRange ?? throw new Exception("Cell 2 has no data for the color-scale check.");
        var own2 = cells[2].OwnRange ?? throw new Exception("Cell 3 has no data for the color-scale check.");
        var derivedCheck = (CheckBox)main.FindChild("UnifyDerivedColorCheck", true, false);
        derivedCheck.ButtonPressed = true;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!state.UnifyDerivedColorScale || cells[0].DisplayRange != (own0.Min, own0.Max))
            throw new Exception("The derived switch must not change raw cells.");
        derivedCheck.ButtonPressed = false;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (cells[0].DisplayRange != (own0.Min, own0.Max) || cells[1].DisplayRange != (own1.Min, own1.Max))
            throw new Exception("With the switch off, cells must use their own ranges.");
        var check = (CheckBox)main.FindChild("UnifyColorCheck", true, false);
        check.ButtonPressed = true; // emits Toggled like a click
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var shared = (Math.Min(own0.Min, own1.Min), Math.Max(own0.Max, own1.Max));
        if (!state.UnifyColorScale || cells[0].DisplayRange != shared || cells[1].DisplayRange != shared)
            throw new Exception($"Unified scale not shared: {cells[0].DisplayRange} / {cells[1].DisplayRange}, expected {shared}.");
        if (cells[2].DisplayRange != (own2.Min, own2.Max))
            throw new Exception("A cell at another level must keep its own range (A-34).");
        check.ButtonPressed = false;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (cells[0].DisplayRange != (own0.Min, own0.Max) || cells[1].DisplayRange != (own1.Min, own1.Max))
            throw new Exception("Turning the switch off did not restore own ranges.");
        state.SetSplit(savedRows, savedCols);
        for (int c = 0; c < saved.Count; c++) state.TrySetCellSelection(c, saved[c]);
        for (int f = 0; f < 2; f++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    /// <summary>A-23: 예보 재생 두 모드, 토글 버튼, 리드 라벨, 관측 바(같은 시간축).</summary>
    private async Task CheckPlaybackModes(Main main)
    {
        var state = main.State;
        var pb = state.Playback;
        // 사용자가 겪은 실제 조합: ERA5(GT, 유효시각) + NeuralGCM(초기화 시각, 다른 epoch).
        var savedDatasets = state.Registry.Datasets.ToList();
        var savedRequest = state.LastOutcome?.Request;
        var savedCells = state.CellSelections.ToList();
        var leftPanel = (Control)main.FindChild("LeftPanel", true, false);
        float leftWidth = leftPanel.Size.X;
        foreach (var d in savedDatasets) state.Registry.Remove(d.Id);
        WeatherDataset era5, ngcm;
        using (var r = new NativeZarrReader())
            era5 = state.Registry.Import(r, ProjectSettings.GlobalizePath(
                "res://data/samples/wb2_era5_240x121_2020010100_372h.zarr"), new ImportOptions(TimeConvention.ValidTime));
        using (var r = new NativeZarrReader())
            ngcm = state.Registry.Import(r, ProjectSettings.GlobalizePath(
                "res://data/samples/wb2_neuralgcm_deterministic_240x121_2020010100_360h.zarr"), new ImportOptions(TimeConvention.InitTime));
        state.NotifyDatasetsChanged();
        double init0 = ngcm.InitTimes[0];
        // 사용자 버그 상황: Start 06시(예보 시작 00시와 어긋남), Duration 48h.
        state.Load(() => new NativeZarrReader(), new LoadRequest(init0 + 6, init0 + 54));
        for (int c = 0; c < savedCells.Count; c++)
            state.TrySetCellSelection(c, c < 2
                ? new ChannelSelection(c == 0 ? era5.Id : ngcm.Id, 0, "temperature", DerivedKind.Raw, ChannelSelection.NoMember)
                : null);
        var top = (UI.TopBar)main.FindChild("TopBar", true, false);
        const string btn = "Player/Box/PlayerRow/ControlButtons/";
        var mode = top.GetNode<Button>(btn + "ModeButton");
        var lead = top.GetNode<Label>(btn + "LeadValueLabel");
        if (top.GetNodeOrNull(btn + "LeadOption") is not null) throw new Exception("Lead dropdown still exists.");
        if (!top.InitBar.IsVisibleInTree() || !mode.Visible) throw new Exception("Init bar/mode toggle hidden with a forecast loaded.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        // 버그 재현: 긴 데이터셋 이름으로 Load해도 좌측 패널 폭이 그대로여야 한다.
        if (Math.Abs(leftPanel.Size.X - leftWidth) > 0.5)
        {
            var wide = new List<string>();
            void Walk(Node n)
            {
                if (n is Control c && c.GetCombinedMinimumSize().X > leftWidth - 60 && c.GetChildCount() == 0)
                    wide.Add($"{c.GetPath().ToString().Replace(leftPanel.GetPath().ToString(), "")} ({c.GetType().Name}, min {c.GetCombinedMinimumSize().X})");
                foreach (var ch in n.GetChildren()) Walk(ch);
            }
            Walk(leftPanel);
            throw new Exception($"Left panel widened after Load: {leftWidth} → {leftPanel.Size.X}. Widest: {string.Join("; ", wide)}");
        }

        await CheckUnifiedColorScale(main, era5, ngcm);

        // 예보 고정(A-27): 00시 예보 하나, 리드 0h 없이 첫 리드(+12h) ~ Duration(+48h).
        if (!pb.HasForecast || pb.Mode != PlaybackMode.InitFixed || pb.ObsTime != init0 ||
            pb.CurrentLeadHours != 12 || pb.LeadAt(pb.FrameCount - 1) != 48 || pb.FrameLeads.Any(l => l <= 0))
            throw new Exception($"Forecast fixed: init {pb.ObsTime}, leads {string.Join(",", pb.FrameLeads)} (expected 00h forecast +12..+48h).");
        if (mode.Text != "Forecast fixed" || lead.Text != "+12h") throw new Exception($"Forecast-fixed shows '{mode.Text}' '{lead.Text}'.");
        pb.StepNext();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (pb.ObsTime != init0 || lead.Text != "+24h") throw new Exception("Forecast-fixed step moved the init bar or the lead label is stale.");
        if (Math.Abs(top.InitBar.XOf(pb.ObsTime) - top.ValidBar.XOf(pb.ObsTime)) > 0.5)
            throw new Exception("Valid and Init bars do not share one time axis.");

        // 화면의 채널은 모든 프레임에 데이터가 있어야 한다(프레임 = 예보 결과 시각, GT는 같은 구간).
        void CheckFrames(string label)
        {
            state.EnsureChannels(() => new NativeZarrReader());
            foreach (var sel in state.CellSelections.OfType<ChannelSelection>())
            {
                var view = ChannelView.Build(state.Context!, state.Channels, sel, pb.Frames, pb.FrameLeads)
                    ?? throw new Exception($"{label}: {sel.DatasetId} has no view.");
                int gray = view.Frames.Count(f => f is null);
                if (gray > 0) throw new Exception($"{label}: {sel.DatasetId} {gray}/{pb.FrameCount} frames gray.");
            }
        }
        CheckFrames("forecast fixed");
        string summary = $"Start 06h → 00h forecast +{pb.LeadAt(0)}..+{pb.LeadAt(pb.FrameCount - 1)}h ({pb.FrameCount} frames)";

        async Task WaitFor(Func<bool> done, string what)
        {
            for (int i = 0; i < 1200 && !done(); i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!done()) throw new Exception($"Timed out waiting for {what}.");
        }
        // 토글 → 리드 고정으로 다시 올림(Main이 백그라운드 작업으로). 지금 리드(+24h)를 고정한다.
        int gen = state.DataGeneration;
        mode.ButtonPressed = true;
        await WaitFor(() => pb.Mode == PlaybackMode.LeadFixed, "lead-fixed reload");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (state.DataGeneration == gen || pb.CurrentLeadHours != 24 || mode.Text != "Lead fixed" || lead.Text != "+24h" ||
            pb.FrameLeads.Any(l => l != 24))
            throw new Exception($"Lead fixed: lead {pb.CurrentLeadHours}h, '{mode.Text}' '{lead.Text}' (expected a reload at +24h).");
        CheckFrames("lead fixed");
        summary += $"; lead fixed +24h ({pb.FrameCount} frames, reloaded)";
        string tip = top.InitBar.GetTooltip(new Vector2(top.InitBar.XOf(pb.Timeline.InitTimes[0]), 5));
        if (!tip.StartsWith("Init ")) throw new Exception($"Init bar tooltip '{tip}'.");

        mode.ButtonPressed = false;
        await WaitFor(() => pb.Mode == PlaybackMode.InitFixed, "forecast-fixed reload");
        if (pb.ObsTime != init0 || pb.FrameLeads.Any(l => l <= 0)) throw new Exception("Back to forecast fixed: wrong forecast.");
        CheckFrames("forecast fixed again");

        // 원래 데이터로 되돌린다(이후 스크린샷 단계가 쓰는 상태).
        state.Registry.Remove(era5.Id);
        state.Registry.Remove(ngcm.Id);
        foreach (var d in savedDatasets) state.Registry.Add(d);
        state.NotifyDatasetsChanged();
        if (savedRequest is not null) state.Load(() => new NativeZarrReader(), savedRequest);
        for (int c = 0; c < savedCells.Count; c++) state.TrySetCellSelection(c, savedCells[c]);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        GD.Print($"PLAYBACK MODES PASS: ERA5+NeuralGCM {summary}, toggle reloads, lead label, shared axis, no gray frames.");
    }

    /// <summary>A-25: Load 패널의 날짜 표시·입력과 범위 도움말 토글.</summary>
    private async Task CheckLoadPanel(Main main)
    {
        var panel = (UI.DatasetLoadPanel)main.FindChild("DatasetLoad", true, false);
        var help = panel.GetNode<Button>("HeaderRow/HelpButton");
        var text = panel.GetNode<Label>("HelpText");
        var coverage = panel.GetNode<Label>("HeaderRow/CoverageLabel");
        var start = panel.GetNode<LineEdit>("StartRow/StartEdit");
        var slider = panel.GetNode<HSlider>("StartRow/StartSlider");
        var range = panel.GetNode<Label>("RangeLabel");
        panel.RefreshCoverage();
        if (panel.GetNodeOrNull("LeadRow") is not null) throw new Exception("Lead cap input still exists (A-27).");
        if (text.Visible) throw new Exception("Load help is open by default.");
        help.ButtonPressed = true;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!text.IsVisibleInTree() || !text.Text.Contains("Forecast fixed") || !text.Text.Contains("Lead fixed"))
            throw new Exception("Load help toggle did not show the range explanation.");
        help.ButtonPressed = false;
        if (!System.Text.RegularExpressions.Regex.IsMatch(coverage.Text, @"\d{4}-\d{2}-\d{2} \d{2}:\d{2} → \d{4}"))
            throw new Exception($"Coverage is not shown as dates: '{coverage.Text}'.");
        string units = main.State.Registry.Datasets[0].TimeUnit;
        double target = Math.Min(slider.MaxValue, slider.MinValue + 6);
        string typed = TimeUtils.Format(target, units);
        start.Text = typed;
        start.EmitSignal(LineEdit.SignalName.TextSubmitted, typed);
        if (Math.Abs(slider.Value - target) > 1e-6 || start.Text != typed || !range.Text.StartsWith($"Plays {typed} → "))
            throw new Exception($"Start date entry '{typed}' gave slider {slider.Value} (expected {target}), range '{range.Text}'.");
        start.EmitSignal(LineEdit.SignalName.TextSubmitted, "not a date");
        if (Math.Abs(slider.Value - target) > 1e-6 || start.Text != typed)
            throw new Exception("Invalid Start text did not revert.");
        panel.RefreshCoverage();
        GD.Print($"LOAD PANEL PASS: help toggle, dates ('{coverage.Text}'), Start typed '{typed}', '{range.Text}'.");
    }

    private static FoldableContainer[] Sections(Main main) =>
        new[] { "ImportSection", "LoadSection", "SplitSection", "SelectorSection" }
            .Select(n => (FoldableContainer)main.FindChild(n, true, false)).ToArray();

    /// <summary>
    /// Item 6: every left-panel section folds to its title row only, the
    /// scroll content shrinks accordingly, and unfolding restores it.
    /// </summary>
    private async Task CheckSectionFolding(Main main)
    {
        var sections = Sections(main);
        var content = (Control)main.FindChild("LeftContent", true, false);
        string[] titles = { "01  Data Import", "02  Data Load", "03  Screen Split", "04  Data Selector" };
        for (int i = 0; i < sections.Length; i++)
            if (sections[i].Title != titles[i] || sections[i].Folded)
                throw new Exception($"Section {i} title '{sections[i].Title}' or initial fold is wrong.");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        float openHeight = content.GetCombinedMinimumSize().Y;
        foreach (var section in sections)
        {
            float before = section.Size.Y;
            section.Folded = true;
            for (int i = 0; i < 2; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var padding = section.GetNode<Control>("Padding");
            if (padding.IsVisibleInTree() || section.Size.Y >= before || section.Size.Y > 56)
                throw new Exception($"'{section.Title}' did not fold to its title ({before} -> {section.Size.Y}).");
        }
        float foldedHeight = content.GetCombinedMinimumSize().Y;
        if (foldedHeight >= openHeight || foldedHeight > 4 * 56 + 3 * 14 + 20)
            throw new Exception($"Scroll content did not shrink ({openHeight} -> {foldedHeight}).");
        foreach (var section in sections) section.Folded = false;
        for (int i = 0; i < 2; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (Math.Abs(content.GetCombinedMinimumSize().Y - openHeight) > 1 ||
            sections.Any(s => !s.GetNode<Control>("Padding").IsVisibleInTree()))
            throw new Exception("Unfolding did not restore the sections.");
        GD.Print($"FOLDING PASS: 4 sections fold to titles ({openHeight:F0}px -> {foldedHeight:F0}px) and restore.");
    }

    /// <summary>Reader that records the variable of every data read.</summary>
    private sealed class CountingReader(IZarrReader inner, System.Collections.Concurrent.ConcurrentBag<string> reads) : IZarrReader
    {
        public ZarrStoreSchema Open(string groupPath) => inner.Open(groupPath);
        public void ReadF32(string varName, long[] origin, long[] shape, float[] dst)
        {
            reads.Add(varName);
            inner.ReadF32(varName, origin, shape, dst);
        }
        public void ReadF64(string varName, long[] origin, long[] shape, double[] dst) =>
            inner.ReadF64(varName, origin, shape, dst);
        public void Dispose() => inner.Dispose();
    }

    /// <summary>Reader that sleeps before each data read (popup/cancel test).</summary>
    private sealed class SlowReader(IZarrReader inner, int delayMs) : IZarrReader
    {
        public ZarrStoreSchema Open(string groupPath) => inner.Open(groupPath);
        public void ReadF32(string varName, long[] origin, long[] shape, float[] dst)
        {
            System.Threading.Thread.Sleep(delayMs);
            inner.ReadF32(varName, origin, shape, dst);
        }
        public void ReadF64(string varName, long[] origin, long[] shape, double[] dst) =>
            inner.ReadF64(varName, origin, shape, dst);
        public void Dispose() => inner.Dispose();
    }

    /// <summary>
    /// Visual check (GPU run only): adds the ensemble + GT fixtures, picks an
    /// ensemble member channel in cell 1 and GT in cell 2, and saves the
    /// window to <paramref name="path"/>.
    /// </summary>
    private async Task SaveScreenshot(Main main, AppState state, string path)
    {
        foreach (string fixture in new[] { "mini_ensemble.zarr" })
            using (var reader = new NativeZarrReader())
                state.Registry.Import(reader, ProjectSettings.GlobalizePath("res://data/samples/" + fixture),
                    new ImportOptions(TimeConvention.ValidTime, "number"));
        state.NotifyDatasetsChanged();
        state.Load(() => new NativeZarrReader(), new LoadRequest(0, 30));
        state.SetProjection(EarthProjectionMode.Equiangular);
        state.SetSplit(1, 2);
        var ens = state.Registry.Datasets.First(d => d.Kind == DatasetKind.EnsembleForecast);
        for (int i = 0; i < 3; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        async Task Pick(int row, string optionName, string text)
        {
            var list = (VBoxContainer)main.FindChild("CellList", true, false);
            var option = (OptionButton)list.GetChild(row).FindChild(optionName, true, false);
            int index = Enumerable.Range(0, option.ItemCount).First(i => option.GetItemText(i) == text);
            option.Select(index);
            option.EmitSignal(OptionButton.SignalName.ItemSelected, index);
            for (int i = 0; i < 2; i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await Pick(0, "DatasetOption", ens.Name);
        await Pick(0, "VarOption", "temperature");
        await Pick(0, "LevelOption", "850");
        await Pick(0, "DerivedOption", "raw");
        await Pick(0, "MemberOption", $"member {ens.MemberIds[1]}");
        await Pick(1, "DatasetOption", ens.Name);
        await Pick(1, "VarOption", "temperature");
        await WaitIdle(main);
        for (int i = 0; i < 10; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        // Show the Data Selector, which sits at the bottom of the left panel.
        var scroll = (ScrollContainer)main.FindChild("LeftScroll", true, false);
        scroll.ScrollVertical = (int)scroll.GetVScrollBar().MaxValue;
        for (int i = 0; i < 3; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        GetViewport().GetTexture().GetImage().SavePng(path);
        GD.Print($"SCREENSHOT SAVED: {path}");

        // Import and Load folded to their title rows (item 6).
        var sections = Sections(main);
        sections[0].Folded = sections[1].Folded = true;
        scroll.ScrollVertical = 0;
        for (int i = 0; i < 4; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        string foldedShot = path.Replace(".png", "-folded.png");
        GetViewport().GetTexture().GetImage().SavePng(foldedShot);
        GD.Print($"SCREENSHOT SAVED: {foldedShot}");
        sections[0].Folded = sections[1].Folded = false;

        // Split grid picker open with a 2 × 3 hover preview (item 5).
        var splitCtl = (Viz.ScreenSplitController)main.FindChild("ScreenSplit", true, false);
        scroll.ScrollVertical = 0;
        for (int i = 0; i < 2; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        splitCtl.GetNode<Button>("SplitRow/GridButton").EmitSignal(BaseButton.SignalName.Pressed);
        splitCtl.Picker.GetNode<Control>("Box/Grid").EmitSignal(Control.SignalName.GuiInput,
            new InputEventMouseMotion { Position = UI.SplitGridPicker.CellCenter(2, 3) });
        for (int i = 0; i < 3; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        string pickerShot = path.Replace(".png", "-picker.png");
        GetViewport().GetTexture().GetImage().SavePng(pickerShot);
        GD.Print($"SCREENSHOT SAVED: {pickerShot}");
        splitCtl.Picker.Hide();

        // Loading popup mid-load (slow reader), then cancel.
        var loadPanel = (UI.DatasetLoadPanel)main.FindChild("DatasetLoad", true, false);
        var factory = loadPanel.ReaderFactory;
        loadPanel.ReaderFactory = () => new SlowReader(new NativeZarrReader(), 2500);
        loadPanel.GetNode<Button>("LoadButton").EmitSignal(BaseButton.SignalName.Pressed);
        await ToSignal(GetTree().CreateTimer(1.0), SceneTreeTimer.SignalName.Timeout);
        string loadingShot = path.Replace(".png", "-loading.png");
        GetViewport().GetTexture().GetImage().SavePng(loadingShot);
        GD.Print($"SCREENSHOT SAVED: {loadingShot}");
        main.Jobs.GetNode<Button>("LoadingPopup/Margin/Box/ButtonRow/CancelButton")
            .EmitSignal(BaseButton.SignalName.Pressed);
        await WaitIdle(main);
        loadPanel.ReaderFactory = factory;

        // Second image: the import dialog on the real NeuralGCM store with
        // the convention override unfolded.
        string ngcm = ProjectSettings.GlobalizePath(
            "res://data/samples/wb2_neuralgcm_ens_240x121_2020010100_372h.zarr");
        if (!DirAccess.DirExistsAbsolute(ngcm)) return;
        var dialog = GD.Load<PackedScene>("res://scenes/ImportDialog.tscn").Instantiate<UI.ImportDialog>();
        main.AddChild(dialog);
        dialog.Setup(() => new NativeZarrReader());
        dialog.PopupCentered();
        var edit = dialog.GetNode<LineEdit>("Main/PathRow/PathEdit");
        edit.Text = ngcm;
        edit.EmitSignal(LineEdit.SignalName.TextSubmitted, ngcm);
        dialog.GetNode<FoldableContainer>("Main/ConventionFold").Folded = false;
        for (int i = 0; i < 6; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        string importShot = path.Replace(".png", "-import.png");
        GetViewport().GetTexture().GetImage().SavePng(importShot);
        GD.Print($"SCREENSHOT SAVED: {importShot}");
    }
}
