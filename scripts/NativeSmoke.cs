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
            using (var reader = new NativeZarrReader())
                state.Registry.Import(reader, ProjectSettings.GlobalizePath(
                    "res://data/samples/wb2_era5_64x32_sample.zarr"), new ImportOptions(TimeConvention.ValidTime));
            state.NotifyDatasetsChanged();
            var ds = state.Registry.Datasets.Single();
            var outcome = state.Load(() => new NativeZarrReader(), new LoadRequest(ds.ValidStart, ds.ValidEnd, 0));
            if (outcome.Warning != null || !state.Cache.Has(ds.Id, "2m_temperature"))
                throw new Exception("WB2 sample did not load.");
            if (state.Playback.FrameCount != 6)
                throw new Exception("Expected six WB2 playback frames.");
            if (state.CellSelections.Any(sel => sel.LevelIndex != ChannelSelection.NoLevel ||
                !ChannelOptions.Validate(state, sel).Ok))
                throw new Exception("Unleveled default selection is invalid.");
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
            var variable = (OptionButton)main.FindChild("VarOption", true, false);
            int temperature = Enumerable.Range(0, variable.ItemCount).First(i => variable.GetItemText(i) == "temperature");
            variable.Select(temperature);
            variable.EmitSignal(OptionButton.SignalName.ItemSelected, temperature);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var level = (OptionButton)main.FindChild("LevelOption", true, false);
            if (level.Disabled || level.ItemCount != 13 || state.CellSelections[0].LevelIndex < 0)
                throw new Exception("Leveled variable did not enable pressure levels.");
            variable = (OptionButton)main.FindChild("VarOption", true, false);
            int surface = Enumerable.Range(0, variable.ItemCount).First(i => variable.GetItemText(i) == "2m_temperature");
            variable.Select(surface);
            variable.EmitSignal(OptionButton.SignalName.ItemSelected, surface);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            level = (OptionButton)main.FindChild("LevelOption", true, false);
            if (!level.Disabled || level.ItemCount != 1 || state.CellSelections[0].LevelIndex != ChannelSelection.NoLevel)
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
            GD.Print("NATIVE SMOKE PASS: GDExtension, fixture values, WB2 import/load, split, five projections.");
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
}
