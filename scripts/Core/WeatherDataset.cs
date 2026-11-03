using System;
using System.Collections.Generic;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// One imported dataset: classification + coordinate caches + valid coverage.
/// All time values are raw coordinate units (usually hours); see
/// <see cref="TimeUnit"/> (may be empty when the store carries no units).
/// </summary>
public sealed class WeatherDataset
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required DatasetKind Kind { get; init; }
    public required TimeConvention Convention { get; init; }

    /// <summary>Valid-time axis values (sorted). For GT == time coord as-is.</summary>
    public required double[] ValidTimes { get; init; }

    /// <summary>
    /// Raw `time` coordinate values (init times under the init-time convention).
    /// Equals <see cref="ValidTimes"/> except for init-time forecasts, where
    /// ValidTimes holds the expanded init+lead set.
    /// </summary>
    public required double[] InitTimes { get; init; }
    public required double[] Latitudes { get; init; }
    public required double[] Longitudes { get; init; }
    public required double[] Levels { get; init; }
    public required long[] LeadHours { get; init; }
    public required long[] MemberIds { get; init; }
    public string? EnsembleDim { get; init; }
    public required string TimeUnit { get; init; }
    public required IReadOnlyList<VariableInfo> Variables { get; init; }

    public double ValidStart => ValidTimes.Length == 0 ? double.NaN : ValidTimes[0];
    public double ValidEnd => ValidTimes.Length == 0 ? double.NaN : ValidTimes[^1];

    public bool IsForecast => Kind != DatasetKind.GroundTruth;

    public bool HasVariable(string name) =>
        Variables.Any(v => v.Name == name);
}
