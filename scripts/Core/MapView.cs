using System;

namespace WeatherVisGodot.Core;

/// <summary>
/// Zoom/pan of the planar earth views, shared by all cells (A-31).
///
/// Screen UV (u,v in [0,1] over the map quad, v down) maps to map UV
/// (the [0,1] square the projection shaders invert) by
/// <c>map = Center + (screen - 0.5) / Zoom</c>. The same formula is in every
/// planar <c>earth_*.gdshader</c> (uniforms <c>map_zoom</c>, <c>map_center</c>);
/// keep them in sync.
///
/// Zoom is clamped to [1, <see cref="MaxZoom"/>]; Center is clamped so the
/// visible window never leaves the map square (pan stops at the map edges).
/// </summary>
public readonly record struct MapView(double Zoom, double CenterU, double CenterV)
{
    public const double MaxZoom = 32.0;

    public static MapView Identity => new(1.0, 0.5, 0.5);

    /// <summary>Screen UV → map UV.</summary>
    public (double U, double V) ToMap(double su, double sv) =>
        (CenterU + (su - 0.5) / Zoom, CenterV + (sv - 0.5) / Zoom);

    /// <summary>
    /// Multiplies the zoom by <paramref name="factor"/> keeping the map point
    /// under screen UV (<paramref name="su"/>, <paramref name="sv"/>) fixed
    /// (as far as the edge clamp allows).
    /// </summary>
    public MapView ZoomAt(double su, double sv, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0) return this;
        var (mu, mv) = ToMap(su, sv);
        double z = Math.Clamp(Zoom * factor, 1.0, MaxZoom);
        return Clamped(z, mu - (su - 0.5) / z, mv - (sv - 0.5) / z);
    }

    /// <summary>
    /// Pans by a screen-UV delta (a drag of +du moves the map content right,
    /// i.e. the window left).
    /// </summary>
    public MapView Pan(double dsu, double dsv) =>
        Clamped(Zoom, CenterU - dsu / Zoom, CenterV - dsv / Zoom);

    public static MapView Clamped(double zoom, double cu, double cv)
    {
        double z = double.IsFinite(zoom) ? Math.Clamp(zoom, 1.0, MaxZoom) : 1.0;
        double half = 0.5 / z;
        double u = double.IsFinite(cu) ? Math.Clamp(cu, half, 1.0 - half) : 0.5;
        double v = double.IsFinite(cv) ? Math.Clamp(cv, half, 1.0 - half) : 0.5;
        return new MapView(z, u, v);
    }
}
