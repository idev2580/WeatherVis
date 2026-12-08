using System;

namespace WeatherVisGodot.Core;

/// <summary>
/// Progress of a background job (A-15). <see cref="Fraction"/> is 0..1, or
/// NaN when the total is unknown (the popup then shows a spinner).
/// </summary>
public readonly record struct JobProgress(double Fraction, string Stage)
{
    public bool IsIndeterminate => double.IsNaN(Fraction);

    public static JobProgress Indeterminate(string stage) => new(double.NaN, stage);

    /// <summary>Progress of step <paramref name="done"/> of <paramref name="total"/>.</summary>
    public static JobProgress Step(int done, int total, string stage) =>
        new(total <= 0 ? double.NaN : Math.Clamp((double)done / total, 0, 1), stage);
}
