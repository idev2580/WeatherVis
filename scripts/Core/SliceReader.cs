using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>Index range [Start, Start + Count) on one axis.</summary>
public readonly record struct AxisRange(int Start, int Count)
{
    public static AxisRange Single(int index) => new(index, 1);
}

/// <summary>
/// Reads one block of a variable into the fixed internal layout
/// <c>[T, L, M, H, W]</c> (time, lead, member, latitude, longitude; an axis
/// the variable lacks has size 1). Source axis order never matters: every
/// axis is matched by dimension name (U-2). Level is fixed to one index (the
/// level axis is dropped). Cells outside the variable's stored extent read
/// back as NaN (SPEC: missing = gray). Pure C#; safe on worker threads.
/// </summary>
public static class SliceReader
{
    /// <summary>Shape of a block in the internal layout.</summary>
    public readonly record struct Shape(int T, int L, int M, int H, int W)
    {
        public int Grid => H * W;
        public long Count => (long)T * L * M * H * W;
    }

    /// <param name="time">Time-axis index range (dataset coordinate indices).</param>
    /// <param name="lead">Lead-axis range (ignored when the variable has none).</param>
    /// <param name="level">Dataset level index; ignored when the variable has no level axis.</param>
    /// <param name="members">Member range (ignored when the variable has none).</param>
    public static float[] Read(WeatherDataset ds, string varName, IZarrReader reader,
        AxisRange time, AxisRange lead, int level, AxisRange members, out Shape shape)
    {
        var variable = ds.Variables.FirstOrDefault(v => v.Name == varName)
            ?? throw new ArgumentException($"Dataset '{ds.Name}' has no variable '{varName}'.");
        int rank = variable.DimNames.Length;
        var roles = new StandardDim[rank];
        for (int i = 0; i < rank; i++) roles[i] = RoleOf(ds, variable.DimNames[i]);

        int AxisSize(StandardDim role) =>
            Array.IndexOf(roles, role) is int k and >= 0 ? (int)variable.Shape[k] : 1;
        bool Has(StandardDim role) => Array.IndexOf(roles, role) >= 0;

        int h = AxisSize(StandardDim.Latitude), w = AxisSize(StandardDim.Longitude);
        shape = new Shape(
            Has(StandardDim.Time) ? time.Count : 1,
            Has(StandardDim.PredictionTimedelta) ? lead.Count : 1,
            Has(StandardDim.Ensemble) ? members.Count : 1,
            h, w);
        var dst = new float[shape.Count];
        Array.Fill(dst, float.NaN);
        if (shape.Count == 0) return dst;

        // Source slab: requested ranges clipped to the stored extent.
        var origin = new long[rank];
        var readShape = new long[rank];
        var dstStride = new long[rank];
        long sT = (long)shape.L * shape.M * shape.Grid, sL = (long)shape.M * shape.Grid,
             sM = shape.Grid, sH = shape.W;
        for (int i = 0; i < rank; i++)
        {
            long size = variable.Shape[i];
            (long o, long n, long stride) = roles[i] switch
            {
                StandardDim.Time => (time.Start, time.Count, sT),
                StandardDim.PredictionTimedelta => (lead.Start, lead.Count, sL),
                StandardDim.Ensemble => (members.Start, members.Count, sM),
                StandardDim.Level => (level, 1, 0),
                StandardDim.Latitude => (0, size, sH),
                StandardDim.Longitude => (0, size, 1),
                _ => (0, 1, 0), // unknown extra axis: first index
            };
            origin[i] = o;
            readShape[i] = Math.Max(0, Math.Min(n, size - o));
            dstStride[i] = stride;
        }
        long readCount = 1;
        foreach (long n in readShape) readCount *= n;
        if (readCount == 0) return dst;

        var src = new float[readCount];
        reader.ReadF32(varName, origin, readShape, src);

        // Walk the source in C order; the destination offset follows each
        // source axis' stride, so any axis permutation lands correctly.
        var idx = new long[rank];
        long innerN = readShape[rank - 1], innerStride = dstStride[rank - 1];
        long dstBase = 0;
        for (long s = 0; s < readCount; s += innerN)
        {
            long d = dstBase;
            for (long k = 0; k < innerN; k++, d += innerStride)
                dst[d] = src[s + k];
            // Advance the odometer over the outer axes.
            for (int a = rank - 2; a >= 0; a--)
            {
                idx[a]++;
                dstBase += dstStride[a];
                if (idx[a] < readShape[a]) break;
                dstBase -= dstStride[a] * idx[a];
                idx[a] = 0;
            }
        }
        return dst;
    }

    private static StandardDim RoleOf(WeatherDataset dataset, string dimName)
    {
        if (!string.IsNullOrEmpty(dataset.EnsembleDim) &&
            string.Equals(dimName, dataset.EnsembleDim, StringComparison.OrdinalIgnoreCase))
            return StandardDim.Ensemble;
        return DimNames.Normalize(dimName);
    }
}
