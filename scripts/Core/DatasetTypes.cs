namespace WeatherVisGodot.Core;

/// <summary>
/// How the store's `time` coordinate relates to validity (SPEC Plan 2).
/// </summary>
public enum TimeConvention
{
    /// <summary>`time` is the init time; valid = time + prediction_timedelta.</summary>
    InitTime,

    /// <summary>`time` is already the valid time.</summary>
    ValidTime,
}

/// <summary>Dataset kind (SPEC: Forecast vs GroundTruth split).</summary>
public enum DatasetKind
{
    GroundTruth,
    DeterministicForecast,
    EnsembleForecast,
}

/// <summary>One data variable (rank >= 2 array).</summary>
public sealed record VariableInfo(string Name, string Dtype, long[] Shape, string[] DimNames);
