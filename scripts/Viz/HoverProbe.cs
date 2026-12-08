using System;

namespace WeatherVisGodot.Core;

/// <summary>
/// Hover readout math (SPEC optimization policy 1): view UV → lat/lon via
/// <see cref="EarthProjection.TryInverse"/> → nearest grid value with
/// <see cref="EarthProjection.TryGridIndex"/>. Pure C# (no Godot dependency)
/// so the regression harness checks it against direct slice reads; <c>Visualization</c> only formats the result.
/// </summary>
public static class HoverProbe
{
    /// <summary>
    /// Uniform grid geometry shared by the shader uniforms and this probe.
    /// LatFirst/LonFirst are the index-0 coordinates; inv-steps may be
    /// negative for descending axes (e.g. mock latitudes 90..-90).
    /// </summary>
    public sealed record GridGeometry(
        double LatFirst, double LatInvStep,
        double LonFirst, double LonInvStep,
        int H, int W);

    /// <summary>Derives geometry from coordinate arrays (2+ points each).</summary>
    public static GridGeometry FromCoords(double[] lats, double[] lons)
    {
        if (lats.Length < 2 || lons.Length < 2)
            throw new ArgumentException("Need at least 2 latitude and 2 longitude points.");
        double latStep = lats[1] - lats[0];
        double lonStep = lons[1] - lons[0];
        if (latStep == 0 || lonStep == 0)
            throw new ArgumentException("Coordinate steps must be nonzero.");
        return new GridGeometry(
            lats[0], 1.0 / latStep, lons[0], 1.0 / lonStep,
            lats.Length, lons.Length);
    }

    /// <summary>
    /// Probes the grid under view UV (u,v in [0,1], v grows downward).
    /// Returns false outside the map (background). Missing cells (polar cap,
    /// NaN) return true with a NaN value so the caller can show "no data".
    /// </summary>
    public static bool TryProbe(EarthProjectionMode mode, double u, double v,
        double aspect, GridGeometry g, ReadOnlySpan<float> grid,
        out double latDeg, out double lonDeg, out float value,
        double sphereYaw = 0, double spherePitch = 0, double sphereDistance = EarthProjection.SphereCamDist)
    {
        value = float.NaN;
        latDeg = lonDeg = double.NaN;
        bool hit = mode == EarthProjectionMode.Sphere
            ? u >= 0 && u <= 1 && v >= 0 && v <= 1 &&
              EarthProjection.SphereInverse(u * 2 - 1, v * 2 - 1, aspect,
                  out latDeg, out lonDeg, sphereYaw, spherePitch, sphereDistance)
            : EarthProjection.TryInverse(mode, u, v, aspect, out latDeg, out lonDeg);
        if (!hit) return false;
        if (!EarthProjection.TryGridIndex(latDeg, lonDeg,
                g.LatFirst, g.LatInvStep, g.H, g.LonFirst, g.LonInvStep, g.W,
                out int la, out int lo))
            return true; // valid position, no cell (polar cap → gray)
        int cell = la * g.W + lo;
        value = cell < grid.Length ? grid[cell] : float.NaN;
        return true;
    }
}
