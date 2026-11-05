using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using WeatherVisGodot.Core;

// TEMPORARY Plan 1 spike driver (deleted after verification).
// Compares NativeZarrReader (GDExtension + TensorStore) against
// ZarrBridgeMock (analytic formulas from tools/make_fixtures.py).
public partial class NativeSpikeDriver : Node
{
    private static int _failures;

    private static void Check(bool cond, string name)
    {
        GD.Print((cond ? "PASS " : "FAIL ") + name);
        if (!cond) _failures++;
    }

    public override void _Ready()
    {
        CallDeferred(nameof(Run));
    }

    private void Run()
    {
        try
        {
            string lib = NativeZarrReader.ResolveLibraryPath();
            GD.Print("Native lib: " + lib);
            Check(System.IO.File.Exists(lib), "native lib exists");

            string samples = ProjectSettings.GlobalizePath("res://data/samples");
            CompareFixture(samples + "/mini_gt.zarr", "mini_gt");
            CompareFixture(samples + "/mini_forecast.zarr", "mini_forecast");
            CompareFixture(samples + "/mini_ensemble.zarr", "mini_ensemble");
            CheckWb2Sample(samples + "/wb2_era5_64x32_sample.zarr");
        }
        catch (Exception e)
        {
            GD.Print("SPIKE EXCEPTION: " + e);
            _failures++;
        }
        GD.Print(_failures == 0 ? "NATIVE SPIKE ALL PASS" : $"NATIVE SPIKE {_failures} FAILURES");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    private static void CompareFixture(string path, string tag)
    {
        ZarrStoreSchema mockSchema, nativeSchema;
        using (var mock = new ZarrBridgeMock())
            mockSchema = mock.Open(path);
        using (var native = new NativeZarrReader())
            nativeSchema = native.Open(path);

        var mockNames = mockSchema.Arrays.Select(a => a.Name).OrderBy(n => n).ToArray();
        var nativeNames = nativeSchema.Arrays.Select(a => a.Name).OrderBy(n => n).ToArray();
        Check(mockNames.SequenceEqual(nativeNames), $"{tag} array set matches");
        foreach (var ma in mockSchema.Arrays)
        {
            var na = nativeSchema.Arrays.FirstOrDefault(a => a.Name == ma.Name);
            if (na is null) continue;
            Check(ma.Shape.SequenceEqual(na.Shape), $"{tag}/{ma.Name} shape [{string.Join(",", na.Shape)}]");
            Check(ma.DimNames.SequenceEqual(na.DimNames),
                $"{tag}/{ma.Name} dims [{string.Join(",", na.DimNames)}]");
            GD.Print($"  {tag}/{ma.Name} dtype mock={ma.Dtype} native={na.Dtype}");
        }

        // Full-slab value comparison per array (dtypes are canonical
        // TensorStore-style names on both sides).
        using var m = new ZarrBridgeMock();
        using var n = new NativeZarrReader();
        m.Open(path);
        n.Open(path);
        foreach (var ma in mockSchema.Arrays)
        {
            long[] origin = new long[ma.Shape.Length];
            long count = 1;
            foreach (long s in ma.Shape) count *= s;
            if (ma.Dtype == "float32")
            {
                var dm = new float[count];
                var dn = new float[count];
                m.ReadF32(ma.Name, origin, ma.Shape, dm);
                n.ReadF32(ma.Name, origin, ma.Shape, dn);
                Check(dm.SequenceEqual(dn), $"{tag}/{ma.Name} f32 values identical ({count})");
            }
            else
            {
                // float64 coords directly, int coords via the Cast path.
                var dm = new double[count];
                var dn = new double[count];
                m.ReadF64(ma.Name, origin, ma.Shape, dm);
                n.ReadF64(ma.Name, origin, ma.Shape, dn);
                Check(dm.SequenceEqual(dn), $"{tag}/{ma.Name} f64 values identical ({count})");
            }
        }
    }

    private static void CheckWb2Sample(string path)
    {
        using var n = new NativeZarrReader();
        var schema = n.Open(path);
        var names = schema.Arrays.Select(a => a.Name).ToHashSet();
        Check(!names.Contains("prediction_timedelta"), "wb2 sample has no prediction_timedelta (GT-like)");
        Check(names.Contains("2m_temperature") && names.Contains("temperature"), "wb2 sample has t2m + t");
        Check(schema.TimeUnits == "hours since 1959-01-01", $"wb2 time units ({schema.TimeUnits})");
        var t2m = schema.Arrays.First(a => a.Name == "2m_temperature");
        Check(t2m.DimNames.SequenceEqual(new[] { "time", "longitude", "latitude" }),
            "wb2 t2m dims are (time, longitude, latitude) [F-2]");
        var time = schema.Arrays.First(a => a.Name == "time");
        var coords = new double[time.Shape[0]];
        n.ReadF64("time", new long[] { 0 }, time.Shape, coords);
        Check(coords.SequenceEqual(new double[] { 0, 6, 12, 18, 24, 30 }), "wb2 time values 0..30");
        long[] origin = new long[t2m.Shape.Length];
        var slab = new float[t2m.Shape[0] * t2m.Shape[1] * t2m.Shape[2]];
        n.ReadF32("2m_temperature", origin, t2m.Shape, slab);
        int finite = slab.Count(float.IsFinite);
        float min = slab.Where(float.IsFinite).Min();
        float max = slab.Where(float.IsFinite).Max();
        Check(finite == slab.Length, $"wb2 t2m all finite ({finite}/{slab.Length})");
        Check(min > 200 && max < 330, $"wb2 t2m plausible range [{min:g4}, {max:g4}]");
    }
}
