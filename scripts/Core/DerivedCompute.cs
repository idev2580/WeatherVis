using System;
using System.Threading.Tasks;

namespace WeatherVisGodot.Core;

/// <summary>
/// Computes derived grids from a block of member grids (A-21). Layouts:
/// <list type="bullet">
/// <item><c>input</c>: <c>[grids, members, h, w]</c> (squared_error: members = 1, the forecast);</item>
/// <item><c>truth</c>: <c>[grids, h, w]</c>, NaN where no truth exists (squared_error / crps only);</item>
/// <item><c>output</c>: <c>[grids, h, w]</c>.</item>
/// </list>
/// NaN in any input of a cell makes that cell NaN. Implementations: the GPU
/// compute shader (Godot side) and <see cref="CpuDerivedCompute"/>, which is
/// the reference and the fallback when no RenderingDevice exists (headless).
/// Must be safe to call from a worker thread.
/// </summary>
public interface IDerivedCompute
{
    string Name { get; }

    void Reduce(DerivedKind kind, int grids, int members, int h, int w,
        float[] input, float[]? truth, Span<float> output);
}

/// <summary>CPU reference implementation (same math as <see cref="DerivedMetrics"/>).</summary>
public sealed class CpuDerivedCompute : IDerivedCompute
{
    public static readonly CpuDerivedCompute Instance = new();

    public string Name => "CPU";

    public void Reduce(DerivedKind kind, int grids, int members, int h, int w,
        float[] input, float[]? truth, Span<float> output)
    {
        Validate(kind, grids, members, h, w, input, truth, output.Length);
        int grid = h * w;
        var result = new float[(long)grids * grid];
        // Rows are independent; spread them over cores.
        Parallel.For(0, grids * h, () => new float[members * 2], (row, _, scratch) =>
        {
            int g = row / h, r = row % h;
            var cell = scratch.AsSpan(0, members);
            var sortBuf = scratch.AsSpan(members, members);
            for (int c = r * w; c < (r + 1) * w; c++)
            {
                long inBase = (long)g * members * grid + c;
                for (int k = 0; k < members; k++) cell[k] = input[inBase + (long)k * grid];
                float y = truth is null ? float.NaN : truth[(long)g * grid + c];
                result[(long)g * grid + c] = kind switch
                {
                    DerivedKind.SquaredError => DerivedMetrics.SquaredError(cell[0], y),
                    DerivedKind.Mean => DerivedMetrics.MeanOf(cell),
                    DerivedKind.Variance => DerivedMetrics.VarianceOf(cell),
                    DerivedKind.CRPS => DerivedMetrics.CRPSValue(cell, y, sortBuf),
                    _ => float.NaN,
                };
            }
            return scratch;
        }, _ => { });
        result.CopyTo(output);
    }

    /// <summary>Shared argument checks for every implementation.</summary>
    public static void Validate(DerivedKind kind, int grids, int members, int h, int w,
        float[] input, float[]? truth, int outputLength)
    {
        if (kind == DerivedKind.Raw) throw new ArgumentException("raw is not a derived kind.");
        if (grids < 0 || members < 1 || h < 1 || w < 1)
            throw new ArgumentOutOfRangeException(nameof(grids), "Empty block.");
        long grid = (long)h * w;
        if (input.LongLength < grids * members * grid)
            throw new ArgumentException("input is smaller than [grids, members, h, w].");
        bool needsTruth = kind is DerivedKind.SquaredError or DerivedKind.CRPS;
        if (needsTruth && (truth is null || truth.LongLength < grids * grid))
            throw new ArgumentException("truth is required for squared_error and crps.");
        if (kind == DerivedKind.SquaredError && members != 1)
            throw new ArgumentException("squared_error takes one forecast grid per cell.");
        if (outputLength < grids * grid)
            throw new ArgumentException("output is smaller than [grids, h, w].");
    }
}
