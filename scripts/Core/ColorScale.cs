using System;
using System.Collections.Generic;

namespace WeatherVisGodot.Core;

/// <summary>
/// Value range one cell would use on its own (its loaded frames' min/max).
/// <paramref name="Level"/> is the level value as text ("850", or "NoLevel"),
/// comparable across datasets.
/// </summary>
public readonly record struct CellRange(string VarName, string Level, DerivedKind Derived, double Min, double Max);

/// <summary>
/// Color-scale sharing across cells (A-33, A-34). Two independent switches:
/// <list type="bullet">
/// <item><c>unifyRaw</c>: raw (GT, deterministic, ensemble member) and mean
/// cells of the same variable and level share one min/max.</item>
/// <item><c>unifyDerived</c>: squared_error, variance and CRPS cells share
/// one min/max per variable, level and kind (CRPS only with CRPS, ...).</item>
/// </list>
/// Datasets are not compared. The shared range is the union of the grouped
/// cells' own ranges; ungrouped cells keep their own.
/// </summary>
public static class ColorScale
{
    /// <summary>Raw and mean are in the variable's physical units and can share a scale.</summary>
    public static bool IsRawLike(DerivedKind kind) => kind is DerivedKind.Raw or DerivedKind.Mean;

    /// <summary>Grouping key, or null when the cell's switch is off.</summary>
    private static string? KeyOf(CellRange r, bool unifyRaw, bool unifyDerived)
    {
        if (IsRawLike(r.Derived))
            return unifyRaw ? $"raw\u0001{r.VarName}\u0001{r.Level}" : null;
        return unifyDerived ? $"{r.Derived}\u0001{r.VarName}\u0001{r.Level}" : null;
    }

    /// <summary>
    /// The range each cell should display. A null input (no data yet) stays
    /// null and does not widen any group.
    /// </summary>
    public static (double Min, double Max)?[] Resolve(
        IReadOnlyList<CellRange?> cells, bool unifyRaw, bool unifyDerived)
    {
        var result = new (double Min, double Max)?[cells.Count];
        var groups = new Dictionary<string, (double Min, double Max)>(StringComparer.Ordinal);
        foreach (var c in cells)
        {
            if (c is not CellRange r || KeyOf(r, unifyRaw, unifyDerived) is not { } key) continue;
            groups[key] = groups.TryGetValue(key, out var g)
                ? (Math.Min(g.Min, r.Min), Math.Max(g.Max, r.Max))
                : (r.Min, r.Max);
        }
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i] is not CellRange r) continue;
            result[i] = KeyOf(r, unifyRaw, unifyDerived) is { } key ? groups[key] : (r.Min, r.Max);
        }
        return result;
    }
}
