using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// In-memory store. EXTERNAL axis order never matters: every axis is resolved
/// by dimension name when reading. INTERNAL storage is always canonical:
/// [Time, PredictionTimedelta, Level, Ensemble, Latitude, Longitude]
/// (only the axes present in the variable), with Latitude/Longitude last and
/// adjacent so one frame is a 2-D lat-lon grid for compute shaders and
/// Texture2DArray upload. Out-of-range reads return NaN (SPEC: missing=gray).
/// </summary>
public sealed class DataCache
{
    private static readonly StandardDim[] CanonicalOrder = new[]
    {
        StandardDim.Time,
        StandardDim.PredictionTimedelta,
        StandardDim.Level,
        StandardDim.Ensemble,
        StandardDim.Latitude,
        StandardDim.Longitude,
    };

    private sealed record LoadedArray(
        float[] Data, StandardDim[] Axes, long[] Shape, long[] Strides);

    private readonly Dictionary<(string DatasetId, string Var), LoadedArray> _arrays = new();

    /// <summary>
    /// Loads <paramref name="varName"/> over the index ranges in
    /// <paramref name="plan"/>, transposing from source order into the
    /// canonical internal order. Non-time/lead axes load fully.
    /// </summary>
    public void LoadDataset(WeatherDataset dataset, DatasetLoadPlan plan,
        string varName, IZarrReader reader)
    {
        var variable = FindVariable(dataset, varName);
        int rank = variable.DimNames.Length;
        var srcRoles = RolesOf(dataset, variable.DimNames);

        // First axis wins if a role ever repeats; roles are unique in practice.
        var srcAxisOfRole = new Dictionary<StandardDim, int>();
        for (int j = 0; j < rank; j++)
            if (!srcAxisOfRole.ContainsKey(srcRoles[j]))
                srcAxisOfRole[srcRoles[j]] = j;

        var origin = new long[rank];
        var srcShape = new long[rank];
        for (int i = 0; i < rank; i++)
        {
            (long o, long s) = srcRoles[i] switch
            {
                StandardDim.Time => ((long)plan.TimeStartIndex,
                    (long)(plan.TimeEndIndexExclusive - plan.TimeStartIndex)),
                StandardDim.PredictionTimedelta => ((long)plan.LeadStartIndex,
                    (long)(plan.LeadEndIndexExclusive - plan.LeadStartIndex)),
                _ => (0, variable.Shape[i]),
            };
            origin[i] = o;
            srcShape[i] = s;
        }

        long count = 1;
        foreach (long s in srcShape) count *= s;

        var axes = CanonicalOrder.Where(r => srcAxisOfRole.ContainsKey(r)).ToArray();
        var shape = axes.Select(r => srcShape[srcAxisOfRole[r]]).ToArray();
        if (count == 0)
        {
            _arrays[(dataset.Id, varName)] =
                new LoadedArray(Array.Empty<float>(), axes, shape, StridesOf(shape));
            return;
        }

        // A WB2 sample/partial variable may cover fewer times than the shared
        // coordinate. Read its available intersection and retain NaN elsewhere.
        var readShape = srcShape.Select((size, axis) =>
            Math.Max(0, Math.Min(size, variable.Shape[axis] - origin[axis]))).ToArray();
        long readCount = 1;
        foreach (long size in readShape) readCount *= size;
        var src = new float[readCount];
        if (readCount > 0) reader.ReadF32(varName, origin, readShape, src);

        var srcStrides = StridesOf(readShape);
        var data = new float[count];
        var idx = new long[axes.Length];
        for (long n = 0; n < count; n++)
        {
            long rest = n;
            for (int k = axes.Length - 1; k >= 0; k--)
            {
                idx[k] = rest % shape[k];
                rest /= shape[k];
            }
            long sflat = 0;
            bool available = true;
            for (int k = 0; k < axes.Length; k++)
            {
                int sourceAxis = srcAxisOfRole[axes[k]];
                available &= idx[k] < readShape[sourceAxis];
                sflat += idx[k] * srcStrides[sourceAxis];
            }
            data[n] = available ? src[sflat] : float.NaN;
        }
        _arrays[(dataset.Id, varName)] =
            new LoadedArray(data, axes, shape, StridesOf(shape));
    }

    public bool Has(string datasetId, string varName) => _arrays.ContainsKey((datasetId, varName));

    public void Clear() => _arrays.Clear();

    /// <summary>Value lookup by dimension role against canonical storage.</summary>
    public float GetValue(string datasetId, string varName, IDictionary<StandardDim, int> indices)
    {
        if (!_arrays.TryGetValue((datasetId, varName), out var arr))
            throw new InvalidOperationException($"'{varName}' is not loaded.");
        long flat = 0;
        for (int axis = 0; axis < arr.Axes.Length; axis++)
        {
            if (!indices.TryGetValue(arr.Axes[axis], out int idx)) idx = 0;
            if (idx < 0 || idx >= arr.Shape[axis]) return float.NaN;
            flat += idx * arr.Strides[axis];
        }
        return arr.Data[flat];
    }

    /// <summary>Canonical axis position for a role (Latitude+1 == Longitude always).</summary>
    public int AxisOf(string datasetId, string varName, StandardDim role)
    {
        var axes = AxesOf(datasetId, varName);
        for (int i = 0; i < axes.Length; i++)
            if (axes[i] == role) return i;
        throw new ArgumentException($"No '{role}' axis in '{varName}'.");
    }

    /// <summary>Canonical axes present in the loaded variable, in storage order.</summary>
    public StandardDim[] AxesOf(string datasetId, string varName) =>
        _arrays.TryGetValue((datasetId, varName), out var arr)
            ? arr.Axes
            : throw new InvalidOperationException($"'{varName}' is not loaded.");

    /// <summary>Canonical shape (same order as <see cref="AxesOf"/>).</summary>
    public long[] ShapeOf(string datasetId, string varName) =>
        _arrays.TryGetValue((datasetId, varName), out var arr)
            ? arr.Shape
            : throw new InvalidOperationException($"'{varName}' is not loaded.");

    private static VariableInfo FindVariable(WeatherDataset dataset, string varName)
    {
        foreach (var v in dataset.Variables)
            if (v.Name == varName) return v;
        throw new ArgumentException($"Dataset '{dataset.Name}' has no variable '{varName}'.");
    }

    private static StandardDim RoleOf(WeatherDataset dataset, string dimName)
    {
        if (!string.IsNullOrEmpty(dataset.EnsembleDim) &&
            string.Equals(dimName, dataset.EnsembleDim, StringComparison.OrdinalIgnoreCase))
            return StandardDim.Ensemble;
        return DimNames.Normalize(dimName);
    }

    private static StandardDim[] RolesOf(WeatherDataset dataset, string[] dimNames)
    {
        var roles = new StandardDim[dimNames.Length];
        for (int i = 0; i < dimNames.Length; i++) roles[i] = RoleOf(dataset, dimNames[i]);
        return roles;
    }

    private static long[] StridesOf(long[] shape)
    {
        var strides = new long[shape.Length];
        long stride = 1;
        for (int i = shape.Length - 1; i >= 0; i--)
        {
            strides[i] = stride;
            stride *= shape[i];
        }
        return strides;
    }
}
