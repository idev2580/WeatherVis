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

/// <summary>Schema of one zarr array (one variable or coordinate).</summary>
public sealed record ZarrArraySchema(string Name, string Dtype, long[] Shape, string[] DimNames);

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
            ["time"] = StandardDim.Time,
            ["valid_time"] = StandardDim.Time,
            ["init_time"] = StandardDim.Time,
            ["latitude"] = StandardDim.Latitude,
            ["lat"] = StandardDim.Latitude,
            ["longitude"] = StandardDim.Longitude,
            ["lon"] = StandardDim.Longitude,
            ["prediction_timedelta"] = StandardDim.PredictionTimedelta,
            ["leadtime"] = StandardDim.PredictionTimedelta,
            ["lead_time"] = StandardDim.PredictionTimedelta,
            ["forecast_reference_time"] = StandardDim.PredictionTimedelta,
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
}
