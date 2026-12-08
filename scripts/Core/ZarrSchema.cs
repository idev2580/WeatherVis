using System.Collections.Generic;

namespace WeatherVisGodot.Core;

/// <summary>
/// Canonical dimension roles. Source dimension names are normalized through
/// <see cref="DimNames.Normalize"/> (e.g. "lat" -&gt; Latitude).
/// Ensemble member dims keep their source name; only the role is Ensemble.
/// </summary>
public enum StandardDim
{
    Unknown,
    Time,
    Latitude,
    Longitude,
    PredictionTimedelta,
    Level,
    Ensemble,
}

/// <summary>
/// Schema of one zarr array (one variable or coordinate).
/// <paramref name="Attrs"/> holds the array's string attributes from
/// `.zattrs` (CF metadata: units, standard_name, long_name, ...); null when
/// the reader provides none.
/// </summary>
public sealed record ZarrArraySchema(string Name, string Dtype, long[] Shape, string[] DimNames,
    IReadOnlyDictionary<string, string>? Attrs = null)
{
    /// <summary>String attribute value, or null when absent.</summary>
    public string? Attr(string key) =>
        Attrs is not null && Attrs.TryGetValue(key, out var v) ? v : null;
}

/// <summary>Schema of one zarr group (one importable dataset store).</summary>
/// <param name="TimeUnits">Raw units of the `time` coordinate
/// (e.g. "hours since 1959-01-01"); empty when the store carries none.</param>
public sealed record ZarrStoreSchema(
    string Path, IReadOnlyList<ZarrArraySchema> Arrays, string TimeUnits = "");

/// <summary>Dimension-name normalization (case-insensitive).</summary>
public static class DimNames
{
    private static readonly Dictionary<string, StandardDim> Aliases =
        new(System.StringComparer.OrdinalIgnoreCase)
        {
            // Time axis, whichever convention it carries (see ConventionDetector).
            ["time"] = StandardDim.Time,
            ["valid_time"] = StandardDim.Time,
            ["init_time"] = StandardDim.Time,
            // CF: forecast_reference_time is the forecast's initialization time.
            ["forecast_reference_time"] = StandardDim.Time,
            ["latitude"] = StandardDim.Latitude,
            ["lat"] = StandardDim.Latitude,
            ["longitude"] = StandardDim.Longitude,
            ["lon"] = StandardDim.Longitude,
            ["prediction_timedelta"] = StandardDim.PredictionTimedelta,
            ["leadtime"] = StandardDim.PredictionTimedelta,
            ["lead_time"] = StandardDim.PredictionTimedelta,
            // CF: forecast_period is the lead time (valid - reference).
            ["forecast_period"] = StandardDim.PredictionTimedelta,
            ["level"] = StandardDim.Level,
            ["pressure_level"] = StandardDim.Level,
        };

    public static StandardDim Normalize(string? name) =>
        name is not null && Aliases.TryGetValue(name.Trim(), out var dim)
            ? dim
            : StandardDim.Unknown;

    /// <summary>
    /// Dims that can never be an ensemble member dim (SPEC Plan 2 rule).
    /// </summary>
    public static bool IsReserved(string? name) => Normalize(name) != StandardDim.Unknown;

    /// <summary>
    /// The 1-D coordinate array of a role: the array whose single dimension
    /// is its own name and normalizes to <paramref name="role"/>. Prefers the
    /// canonical WB2 name (e.g. "time") when several match.
    /// </summary>
    public static ZarrArraySchema? FindCoord(ZarrStoreSchema schema, StandardDim role)
    {
        ZarrArraySchema? found = null;
        foreach (var a in schema.Arrays)
        {
            if (a.Shape.Length != 1 || a.DimNames.Length != 1) continue;
            if (!string.Equals(a.Name, a.DimNames[0], System.StringComparison.OrdinalIgnoreCase)) continue;
            if (Normalize(a.Name) != role) continue;
            if (found is null || string.Equals(a.Name, CanonicalName(role),
                    System.StringComparison.OrdinalIgnoreCase))
                found = a;
        }
        return found;
    }

    private static string CanonicalName(StandardDim role) => role switch
    {
        StandardDim.Time => "time",
        StandardDim.Latitude => "latitude",
        StandardDim.Longitude => "longitude",
        StandardDim.PredictionTimedelta => "prediction_timedelta",
        StandardDim.Level => "level",
        _ => "",
    };
}
