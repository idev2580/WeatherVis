using System;
using System.Collections.Generic;

namespace WeatherVisGodot.Core;

/// <summary>Value range one cell would use on its own (its loaded frames' min/max).</summary>
public readonly record struct CellRange(string VarName, DerivedKind Derived, double Min, double Max);

/// <summary>
/// Color-scale sharing across cells (A-33). With the option on, every cell
/// showing raw (GT, deterministic or an ensemble member) or the ensemble mean
/// of the same variable uses one min/max: the union of those cells' own
/// ranges, across datasets and levels. Other derived values (squared_error,
/// variance, CRPS) and cells of other variables keep their own range.
/// </summary>
public static class ColorScale
{
    /// <summary>Raw and mean are in the variable's physical units and can share a scale.</summary>
    public static bool Shares(DerivedKind kind) => kind is DerivedKind.Raw or DerivedKind.Mean;

    /// <summary>
    /// The range each cell should display. A null input (no data yet) stays
    /// null and does not widen any group.
    /// </summary>
    public static (double Min, double Max)?[] Resolve(IReadOnlyList<CellRange?> cells, bool unify)
    {
        var result = new (double Min, double Max)?[cells.Count];
        var groups = new Dictionary<string, (double Min, double Max)>(StringComparer.Ordinal);
        if (unify)
            foreach (var c in cells)
            {
                if (c is not CellRange r || !Shares(r.Derived)) continue;
                groups[r.VarName] = groups.TryGetValue(r.VarName, out var g)
                    ? (Math.Min(g.Min, r.Min), Math.Max(g.Max, r.Max))
                    : (r.Min, r.Max);
            }
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i] is not CellRange r) continue;
            result[i] = unify && Shares(r.Derived) ? groups[r.VarName] : (r.Min, r.Max);
        }
        return result;
    }
}
