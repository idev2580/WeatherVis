using System;
using System.Globalization;

namespace WeatherVisGodot.Core;

/// <summary>
/// Formats valid-time values using the store's units string
/// (e.g. "hours since 1959-01-01", calendar proleptic_gregorian).
/// Decision A-1: display as converted date-time when the units parse;
/// otherwise fall back to the raw number (U-3: no-units case still open).
/// </summary>
public static class TimeUtils
{
    public static string Format(double value, string units)
    {
        if (TryParseUnits(units, out var origin, out double secondsPerUnit))
        {
            try
            {
                var dt = origin.AddSeconds(value * secondsPerUnit);
                return dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            catch (ArgumentOutOfRangeException)
            {
                // Fall through to raw display.
            }
        }
        return value.ToString("g", CultureInfo.InvariantCulture);
    }

    public static bool TryParseUnits(string units, out DateTime origin, out double secondsPerUnit)
    {
        origin = default;
        secondsPerUnit = 0;
        if (string.IsNullOrWhiteSpace(units)) return false;
        // Expected shape: "<unit> since <date>".
        var parts = units.Split(new[] { "since" }, StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return false;
        double factor = parts[0].Trim().ToLowerInvariant() switch
        {
            "second" or "seconds" or "s" => 1,
            "minute" or "minutes" => 60,
            "hour" or "hours" or "h" => 3600,
            "day" or "days" or "d" => 86400,
            _ => 0,
        };
        if (factor == 0) return false;
        if (!DateTime.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out origin))
            return false;
        secondsPerUnit = factor;
        return true;
    }
}
