using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>Derived value kinds offered by the Data Selector (SPEC, A-22).</summary>
public enum DerivedKind
{
    Raw,
    SquaredError,
    Mean,
    Variance,
    CRPS,
}

/// <summary>
/// Pure per-cell math for derived values. Grids are H*W float arrays
/// (lat-major, matching the cache extract order). NaN propagates per cell.
/// Variance is the population variance (divide by N), i.e. ensemble spread.
/// CRPS is the empirical form with no Gaussian assumption:
/// mean|x_m - y| - 0.5 * mean|x_m - x_n|.
/// Used directly as the CPU path; the GPU path (Plan 17) mirrors it.
/// </summary>
public static class DerivedMetrics
{
    public static float MeanOf(ReadOnlySpan<float> members)
    {
        double s = 0;
        foreach (float x in members)
        {
            if (float.IsNaN(x)) return float.NaN;
            s += x;
        }
        return (float)(s / members.Length);
    }

    public static float VarianceOf(ReadOnlySpan<float> members)
    {
        float mean = MeanOf(members);
        if (float.IsNaN(mean)) return float.NaN;
        double s = 0;
        foreach (float x in members)
        {
            double d = x - mean;
            s += d * d;
        }
        return (float)(s / members.Length);
    }

    public static float SquaredError(float forecast, float truth) =>
        float.IsNaN(forecast) || float.IsNaN(truth)
            ? float.NaN
            : (forecast - truth) * (forecast - truth);

    public static float CRPSValue(float[] members, float obs) =>
        CRPSValue(members, obs, new float[members.Length]);

    /// <summary>
    /// Same value in O(M log M): with members sorted ascending,
    /// Σ_i Σ_j |x_i - x_j| = 2 Σ_i (2i - M + 1) x_(i) (0-based i), so the
    /// spread term 0.5·mean|x_i - x_j| is Σ_i (2i - M + 1) x_(i) / M².
    /// <paramref name="scratch"/> (length ≥ M) avoids a per-cell allocation.
    /// </summary>
    public static float CRPSValue(ReadOnlySpan<float> members, float obs, Span<float> scratch)
    {
        if (float.IsNaN(obs)) return float.NaN;
        int m = members.Length;
        if (m == 0) return float.NaN;
        double t1 = 0;
        foreach (float x in members)
        {
            if (float.IsNaN(x)) return float.NaN;
            t1 += Math.Abs(x - obs);
        }
        t1 /= m;
        var sorted = scratch[..m];
        members.CopyTo(sorted);
        sorted.Sort();
        double t2 = 0;
        for (int i = 0; i < m; i++) t2 += (2.0 * i - m + 1) * sorted[i];
        t2 /= (double)m * m;
        return (float)(t1 - t2);
    }

    public static float[] MeanGrid(IReadOnlyList<float[]> members)
    {
        int n = members[0].Length;
        var out_ = new float[n];
        var cell = new float[members.Count];
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < cell.Length; k++) cell[k] = members[k][i];
            out_[i] = MeanOf(cell);
        }
        return out_;
    }

    public static float[] VarianceGrid(IReadOnlyList<float[]> members)
    {
        int n = members[0].Length;
        var out_ = new float[n];
        var cell = new float[members.Count];
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < cell.Length; k++) cell[k] = members[k][i];
            out_[i] = VarianceOf(cell);
        }
        return out_;
    }

    public static float[] SquaredErrorGrid(float[] forecast, float[] truth)
    {
        if (forecast.Length != truth.Length)
            throw new InvalidOperationException("Grid size mismatch.");
        var out_ = new float[forecast.Length];
        for (int i = 0; i < out_.Length; i++) out_[i] = SquaredError(forecast[i], truth[i]);
        return out_;
    }

    public static float[] CRPSGrid(IReadOnlyList<float[]> members, float[] obs)
    {
        int n = obs.Length;
        var out_ = new float[n];
        var cell = new float[members.Count];
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < cell.Length; k++) cell[k] = members[k][i];
            out_[i] = CRPSValue(cell, obs[i]);
        }
        return out_;
    }
}
