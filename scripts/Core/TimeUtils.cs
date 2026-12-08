using System;
using System.Globalization;
using System.Linq;

namespace WeatherVisGodot.Core;

/// <summary>
/// Formats valid-time values using the store's units string
/// (e.g. "hours since 1959-01-01", calendar proleptic_gregorian).
/// Decision A-1: display as converted date-time when the units parse;
/// otherwise fall back to the raw number (U-3: no-units case still open).
/// </summary>
public static class TimeUtils
{
    /// <summary>
    /// The one time axis every dataset is converted to at import, so values
    /// from stores with different epochs compare directly (WB2's own epoch:
    /// ERA5 uses it; a NeuralGCM subset may say "hours since 2019-12-15").
    /// </summary>
    public const string CanonicalUnits = "hours since 1959-01-01";

    private static readonly DateTime CanonicalOrigin = new(1959, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Converts time values in <paramref name="units"/> ("&lt;unit&gt; since
    /// &lt;date&gt;") to hours since 1959-01-01. False when the units do not
    /// parse (values are then left as they are).
    /// </summary>
    public static bool TryToCanonicalHours(double[] values, string? units, out double[] hours)
    {
        hours = values;
        if (!TryParseUnits(units ?? "", out var origin, out double secondsPerUnit)) return false;
        double offsetHours = (origin - CanonicalOrigin).TotalHours;
        double scale = secondsPerUnit / 3600.0;
        hours = values.Select(v => RoundMicroHour(v * scale + offsetHours)).ToArray();
        return true;
    }

    /// <summary>
    /// Hours per unit of a lead-time (timedelta) coordinate. Missing units
    /// mean hours (WB2 convention).
    /// </summary>
    public static double LeadHoursPerUnit(string? units) =>
        (units ?? "").Trim().ToLowerInvariant() switch
        {
            "" or "h" or "hour" or "hours" => 1,
            "ns" or "nanosecond" or "nanoseconds" => 1.0 / 3.6e12,
            "us" or "microsecond" or "microseconds" => 1.0 / 3.6e9,
            "ms" or "millisecond" or "milliseconds" => 1.0 / 3.6e6,
            "s" or "second" or "seconds" => 1.0 / 3600,
            "min" or "minute" or "minutes" => 1.0 / 60,
            "d" or "day" or "days" => 24,
            _ => 1,
        };

    /// <summary>Removes floating noise so equal instants compare equal.</summary>
    private static double RoundMicroHour(double h) => Math.Round(h * 1e6) / 1e6;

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

    private static readonly string[] DateFormats =
        { "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH", "yyyy-MM-dd" };

    /// <summary>
    /// <see cref="Format"/>의 역(A-25): "2020-01-01 06:00"(UTC) 같은 날짜를 units 축의 값으로.
    /// units를 해석할 수 없으면 숫자로만 받는다.
    /// </summary>
    public static bool TryParse(string text, string units, out double value)
    {
        value = 0;
        text = text.Trim();
        if (TryParseUnits(units, out var origin, out double secondsPerUnit) &&
            DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
        {
            value = (dt - origin).TotalSeconds / secondsPerUnit;
            return true;
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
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
