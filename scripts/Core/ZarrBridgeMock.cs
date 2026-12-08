using System;
using System.Collections.Generic;

namespace WeatherVisGodot.Core;

/// <summary>
/// No-native fallback <see cref="IZarrReader"/> that synthesizes the exact
/// analytic fields of <c>tools/make_fixtures.py</c> (same constants, same
/// formulas) so UI and metric work can proceed without building TensorStore.
///
///   base(t, lat, lon) = 280 + 20*cos(lat)*sin(lon_rad + t*0.05) + 2*sin(t*0.2)
///   GT temperature(p) = base - 0.0065*(1013-p)*10
///   forecast(lead h)  = GT(valid) + 0.1*lead
///   ensemble member m = forecast + (m-1)*0.4
/// </summary>
public sealed class ZarrBridgeMock : IZarrReader
{
    public static readonly long[] Time = { 0, 6, 12, 18, 24, 30 };
    public static readonly double[] Latitude = { 90, 67.5, 45, 22.5, 0, -22.5, -45, -67.5, -90 };
    public static readonly double[] Longitude =
        { 0, 22.5, 45, 67.5, 90, 112.5, 135, 157.5, 180, 202.5, 225, 247.5, 270, 292.5, 315, 337.5 };
    public static readonly int[] Levels = { 850, 1000 };
    public static readonly long[] Leads = { 0, 6, 12 };
    public static readonly long[] Members = { 0, 1, 2 };

    private bool _disposed;
    private bool _ensemble;

    public ZarrStoreSchema Open(string groupPath)
    {
        ThrowIfDisposed();
        _ensemble = groupPath.Contains("ensemble", StringComparison.OrdinalIgnoreCase);
        bool isGt = groupPath.Contains("gt", StringComparison.OrdinalIgnoreCase);
        // Forecast fixtures store the valid time in `time` (forecast =
        // GT(time) + 0.1*lead) and say so, like data/samples/mini_*.zarr.
        var timeAttrs = isGt
            ? null
            : new Dictionary<string, string> { ["long_name"] = "valid time" };
        var arrays = new List<ZarrArraySchema>
        {
            new("time", "int64", new long[] { Time.Length }, new[] { "time" }, timeAttrs),
            new("latitude", "float64", new long[] { Latitude.Length }, new[] { "latitude" }),
            new("longitude", "float64", new long[] { Longitude.Length }, new[] { "longitude" }),
            new("level", "int32", new long[] { Levels.Length }, new[] { "level" }),
        };
        if (isGt)
        {
            arrays.Add(new ZarrArraySchema("2m_temperature", "float32",
                new long[] { Time.Length, Latitude.Length, Longitude.Length },
                new[] { "time", "latitude", "longitude" }));
            arrays.Add(new ZarrArraySchema("temperature", "float32",
                new long[] { Time.Length, Levels.Length, Latitude.Length, Longitude.Length },
                new[] { "time", "level", "latitude", "longitude" }));
        }
        else
        {
            arrays.Add(new ZarrArraySchema("prediction_timedelta", "int64",
                new long[] { Leads.Length }, new[] { "prediction_timedelta" }));
            if (_ensemble)
            {
                arrays.Add(new ZarrArraySchema("number", "int64",
                    new long[] { Members.Length }, new[] { "number" }));
                arrays.Add(new ZarrArraySchema("temperature", "float32",
                    new long[] { Time.Length, Members.Length, Leads.Length, Levels.Length, Latitude.Length, Longitude.Length },
                    new[] { "time", "number", "prediction_timedelta", "level", "latitude", "longitude" }));
            }
            else
            {
                arrays.Add(new ZarrArraySchema("temperature", "float32",
                    new long[] { Time.Length, Leads.Length, Levels.Length, Latitude.Length, Longitude.Length },
                    new[] { "time", "prediction_timedelta", "level", "latitude", "longitude" }));
            }
        }
        return new ZarrStoreSchema(groupPath, arrays, "hours since 1959-01-01");
    }

    public void ReadF32(string varName, long[] origin, long[] shape, float[] dst)
    {
        ThrowIfDisposed();
        if (varName is "time" or "prediction_timedelta" or "number")
        {
            double[] tmp = new double[dst.Length];
            ReadF64(varName, origin, shape, tmp);
            for (int i = 0; i < dst.Length; i++) dst[i] = (float)tmp[i];
            return;
        }
        if (varName is "latitude" or "longitude" or "level")
            throw new ArgumentException($"Use ReadF64 for coordinate '{varName}'.");
        if (varName != "temperature" && varName != "2m_temperature")
            throw new ArgumentException($"Mock has no variable '{varName}'.");

        long[] idx = new long[shape.Length];
        for (long linear = 0; linear < dst.Length; linear++)
        {
            long rest = linear;
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                idx[d] = origin[d] + rest % shape[d];
                rest /= shape[d];
            }
            dst[linear] = Sample(varName, idx);
        }
    }

    public void ReadF64(string varName, long[] origin, long[] shape, double[] dst)
    {
        ThrowIfDisposed();
        double[] src = varName switch
        {
            "time" => Array.ConvertAll(Time, x => (double)x),
            "latitude" => Latitude,
            "longitude" => Longitude,
            "level" => Array.ConvertAll(Levels, x => (double)x),
            "prediction_timedelta" => Array.ConvertAll(Leads, x => (double)x),
            "number" => Array.ConvertAll(Members, x => (double)x),
            _ => throw new ArgumentException($"Mock has no 1-D coordinate '{varName}'."),
        };
        if (origin.Length != 1 || shape.Length != 1)
            throw new ArgumentException("Mock 1-D reads need rank-1 slabs.");
        for (long i = 0; i < shape[0]; i++) dst[i] = src[origin[0] + i];
    }

    public void Dispose() => _disposed = true;

    private float Sample(string var, long[] idx)
    {
        // idx layouts: GT (t, [level,] lat, lon), forecast (t, lead, level, lat, lon)
        //              or (t, member, lead, level, lat, lon).
        bool gtShape = idx.Length is 3 or 4;
        int t = (int)idx[0];
        int lat, lon, levelIdx = 0;
        long lead = 0;
        int member = 1; // neutral offset
        if (gtShape)
        {
            if (idx.Length == 3) { lat = (int)idx[1]; lon = (int)idx[2]; }
            else { levelIdx = (int)idx[1]; lat = (int)idx[2]; lon = (int)idx[3]; }
        }
        else if (idx.Length == 5)
        {
            lead = Leads[idx[1]]; levelIdx = (int)idx[2]; lat = (int)idx[3]; lon = (int)idx[4];
        }
        else if (idx.Length == 6)
        {
            member = (int)idx[1]; lead = Leads[idx[2]];
            levelIdx = (int)idx[3]; lat = (int)idx[4]; lon = (int)idx[5];
        }
        else throw new ArgumentException("Unsupported mock slab rank.");

        double base_ = 280.0
            + 20.0 * Math.Cos(Latitude[lat] * Math.PI / 180.0)
                   * Math.Sin(Longitude[lon] * Math.PI / 180.0 + Time[t] * 0.05)
            + 2.0 * Math.Sin(Time[t] * 0.2);
        double lapse = var == "2m_temperature" ? 0.0 : 0.0065 * (1013 - Levels[levelIdx]) * 10.0;
        double fcst = gtShape ? 0.0 : 0.1 * lead;
        double spread = gtShape ? 0.0 : (member - 1) * 0.4;
        return (float)(base_ - lapse + fcst + spread);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
