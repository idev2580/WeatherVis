using System;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>Outcome of <see cref="ConventionDetector.Detect"/>.</summary>
/// <param name="Confident">False when no clue was found and the WB2 default
/// (Init-time) was assumed (A-16: shown as "estimated" in the dialog).</param>
/// <param name="Reason">Short human-readable clue that decided it.</param>
public sealed record ConventionGuess(TimeConvention Convention, bool Confident, string Reason);

/// <summary>
/// Infers whether a forecast store's time axis is the init time or the
/// valid time (A-16). Only forecasts need this: a GT store's time is always
/// the valid time. Rules, first match wins:
///   1. Name of the time axis: init_time / forecast_reference_time → Init;
///      valid_time → Valid.
///   2. CF standard_name of the time coordinate:
///      forecast_reference_time → Init.
///   3. A separate valid_time coordinate spanning the time and lead axes
///      (valid = time + lead per cell) → Init.
///   4. long_name of the time coordinate mentioning init/reference/issue →
///      Init; mentioning valid/verif → Valid.
///   5. Nothing found → Init (WB2 forecast standard), not confident.
/// Pure C#: the regression harness tests every rule.
/// </summary>
public static class ConventionDetector
{
    public static ConventionGuess Detect(ZarrStoreSchema schema)
    {
        var time = DimNames.FindCoord(schema, StandardDim.Time);
        if (time is not null)
        {
            string name = time.Name.ToLowerInvariant();
            if (name is "init_time" or "forecast_reference_time")
                return new(TimeConvention.InitTime, true, $"time axis is named '{time.Name}'");
            if (name == "valid_time")
                return new(TimeConvention.ValidTime, true, "time axis is named 'valid_time'");

            string? standard = time.Attr("standard_name")?.Trim().ToLowerInvariant();
            if (standard == "forecast_reference_time")
                return new(TimeConvention.InitTime, true,
                    $"'{time.Name}' has standard_name=forecast_reference_time");
        }

        // A valid-time coordinate over (time, lead) only exists when `time`
        // is the init time.
        var validCoord = schema.Arrays.FirstOrDefault(a =>
            string.Equals(a.Name, "valid_time", StringComparison.OrdinalIgnoreCase) &&
            a.DimNames.Length >= 2 &&
            a.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.Time) &&
            a.DimNames.Any(d => DimNames.Normalize(d) == StandardDim.PredictionTimedelta));
        if (validCoord is not null)
            return new(TimeConvention.InitTime, true,
                "a valid_time coordinate spans the time and lead axes");

        if (time is not null)
        {
            string? longName = time.Attr("long_name")?.ToLowerInvariant();
            if (longName is not null)
            {
                if (longName.Contains("init") || longName.Contains("reference") ||
                    longName.Contains("issue"))
                    return new(TimeConvention.InitTime, true,
                        $"'{time.Name}' long_name is \"{time.Attr("long_name")}\"");
                if (longName.Contains("valid") || longName.Contains("verif"))
                    return new(TimeConvention.ValidTime, true,
                        $"'{time.Name}' long_name is \"{time.Attr("long_name")}\"");
            }
        }

        return new(TimeConvention.InitTime, false,
            "no clue in the store; assumed WeatherBench2 forecast default");
    }
}
