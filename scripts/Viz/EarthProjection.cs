using System;

namespace WeatherVisGodot.Core;

/// <summary>
/// Earth projection modes. Each mode has its own shader file (A-4):
/// <c>shaders/earth_sphere.gdshader</c>, <c>earth_equiangular.gdshader</c>,
/// <c>earth_mercator.gdshader</c>, <c>earth_robinson.gdshader</c>,
/// <c>earth_mollweide.gdshader</c>. Formulas and constants must match.
/// </summary>
public enum EarthProjectionMode
{
    Sphere = 0,
    Equiangular = 1,
    Mercator = 2,
    Robinson = 3,
    Mollweide = 4,
}

/// <summary>
/// Forward/inverse map projections shared by the shader and the hover probe.
///
/// The shader implements the inverse direction (pixel → lat/lon) only;
/// this class implements the SAME inverse formulas in C# for hover reads
/// plus the forward direction for round-trip tests. Constants below must
/// match <c>shaders/earth.gdshader</c> exactly (see SPEC optimization policy).
///
/// Angle convention: lat [-90, 90], lon wrapped to [0, 360).
/// UV convention: u,v in [0, 1], v grows downward (screen space).
/// </summary>
public static class EarthProjection
{
    public const double MercatorLatLimitDeg = 85.0;

    public const double RobinsonX = 0.8487;
    public const double RobinsonY = 1.3523;

    // |lat| = row * 5 degrees. Standard Robinson table.
    public static readonly double[] RobinsonPlen =
    {
        1.0000, 0.9986, 0.9954, 0.9900, 0.9822,
        0.9730, 0.9624, 0.9500, 0.9356, 0.9189,
        0.8997, 0.8781, 0.8539, 0.8271, 0.7980,
        0.7664, 0.7323, 0.6958, 0.6571,
    };

    public static readonly double[] RobinsonPdfe =
    {
        0.0000, 0.0620, 0.1240, 0.1860, 0.2480,
        0.3100, 0.3720, 0.4340, 0.4958, 0.5571,
        0.6176, 0.6769, 0.7346, 0.7903, 0.8435,
        0.8936, 0.9394, 0.9761, 1.0000,
    };

    public static readonly double Sqrt2 = Math.Sqrt(2.0);

    /// <summary>Default sphere camera shared by the panel and <see cref="SphereInverse"/>.</summary>
    public const double SphereCamDist = 2.5;

    /// <summary>Vertical field of view (degrees) of the default sphere camera.</summary>
    public const double SphereCamFovDeg = 50.0;

    /// <summary>Mercator half-height: y(+85deg). Same derivation in the shader.</summary>
    public static double MercatorYMax =>
        Math.Log(Math.Tan(Math.PI / 4.0 + ToRad(MercatorLatLimitDeg) / 2.0));

    /// <summary>tan(fov/2) of the default sphere camera (sphere shader uniform).</summary>
    public static double SphereTanHalfFov =>
        Math.Tan(ToRad(SphereCamFovDeg) / 2.0);

    private static double ToRad(double deg) => deg * Math.PI / 180.0;
    private static double ToDeg(double rad) => rad * 180.0 / Math.PI;

    private static double WrapLon(double lonDeg)
    {
        double w = lonDeg % 360.0;
        if (w < 0) w += 360.0;
        // Collapse 360 to 0 for a canonical range of [0, 360).
        if (w >= 360.0) w -= 360.0;
        return w;
    }

    /// <summary>
    /// Inverse projection: normalized view coordinates → lat/lon.
    /// For planar modes the quad spans x in [-pi, pi]; for Sphere the
    /// coordinates are NDC in [-1, 1] and <paramref name="aspect"/> (w/h)
    /// is required. Returns false outside the map (background, not NaN-gray).
    /// </summary>
    public static bool TryInverse(EarthProjectionMode mode, double u, double v,
        double aspect, out double latDeg, out double lonDeg)
    {
        latDeg = double.NaN;
        lonDeg = double.NaN;
        if (u < 0 || u > 1 || v < 0 || v > 1) return false;
        if (mode == EarthProjectionMode.Sphere)
            return SphereInverse(u * 2.0 - 1.0, v * 2.0 - 1.0, aspect,
                out latDeg, out lonDeg);

        double x = (u * 2.0 - 1.0) * Math.PI;
        double lon = ToDeg(x); // common to all planar modes
        double lat;
        switch (mode)
        {
            case EarthProjectionMode.Equiangular:
                lat = -(v * 2.0 - 1.0) * 90.0;
                break;
            case EarthProjectionMode.Mercator:
            {
                double y = (0.5 - v) * 2.0 * MercatorYMax;
                lat = ToDeg(Math.Atan(Math.Sinh(y)));
                if (Math.Abs(lat) > MercatorLatLimitDeg + 1e-9) return false;
                break;
            }
            case EarthProjectionMode.Robinson:
            {
                double y = (0.5 - v) * 2.0 * RobinsonY;
                if (Math.Abs(y) > RobinsonY + 1e-12) return false;
                double t = Math.Min(1.0, Math.Abs(y) / RobinsonY);
                int seg = RobinsonSegment(t);
                double f = (t - RobinsonPdfe[seg])
                    / Math.Max(1e-9, RobinsonPdfe[seg + 1] - RobinsonPdfe[seg]);
                lat = Math.Sign(y >= 0 ? 1.0 : -1.0) * (seg + f) * 5.0;
                double plen = RobinsonPlen[seg]
                    + f * (RobinsonPlen[seg + 1] - RobinsonPlen[seg]);
                lon = ToDeg(x / (RobinsonX * plen));
                if (lon < -180.0 || lon > 180.0) return false;
                break;
            }
            case EarthProjectionMode.Mollweide:
            {
                double y = (0.5 - v) * 2.0 * Sqrt2;
                if (Math.Abs(y) > Sqrt2 + 1e-12) return false;
                double theta = Math.Asin(Math.Clamp(y / Sqrt2, -1.0, 1.0));
                lat = ToDeg(Math.Asin(Math.Clamp(
                    (2.0 * theta + Math.Sin(2.0 * theta)) / Math.PI, -1.0, 1.0)));
                double cos = Math.Cos(theta);
                if (Math.Abs(cos) < 1e-12) return Math.Abs(x) < 1e-12 && Finish(0.0, out latDeg, out lonDeg, lat, 0.0);
                lon = ToDeg(x * Math.PI / (2.0 * Sqrt2 * cos));
                if (lon < -180.0 - 1e-9 || lon > 180.0 + 1e-9) return false;
                break;
            }
            default:
                return false;
        }
        return Finish(0.0, out latDeg, out lonDeg, lat, lon);
    }

    private static bool Finish(double _ignored, out double latDeg, out double lonDeg,
        double lat, double lon)
    {
        if (lat < -90.0 || lat > 90.0) { latDeg = double.NaN; lonDeg = double.NaN; return false; }
        latDeg = lat;
        lonDeg = WrapLon(lon);
        return true;
    }

    /// <summary>
    /// Forward projection: lat/lon → normalized view coordinates.
    /// Sphere has no 2-D forward map (always false). Used by round-trip tests.
    /// </summary>
    public static bool TryForward(EarthProjectionMode mode, double latDeg, double lonDeg,
        out double u, out double v)
    {
        u = double.NaN;
        v = double.NaN;
        if (latDeg < -90.0 || latDeg > 90.0) return false;
        double lon = WrapLon(lonDeg);
        if (lon > 180.0) lon -= 360.0; // centered form for planar maps
        double x, yHalf, y;
        switch (mode)
        {
            case EarthProjectionMode.Equiangular:
                x = ToRad(lon);
                yHalf = Math.PI / 2.0;
                y = ToRad(latDeg);
                break;
            case EarthProjectionMode.Mercator:
                if (Math.Abs(latDeg) > MercatorLatLimitDeg) return false;
                x = ToRad(lon);
                yHalf = MercatorYMax;
                y = Math.Log(Math.Tan(Math.PI / 4.0 + ToRad(latDeg) / 2.0));
                break;
            case EarthProjectionMode.Robinson:
            {
                double row = Math.Min(18.0, Math.Abs(latDeg) / 5.0);
                int i = Math.Min(17, (int)row);
                double f = row - i;
                yHalf = RobinsonY;
                y = Math.Sign(latDeg) * RobinsonY
                    * (RobinsonPdfe[i] + f * (RobinsonPdfe[i + 1] - RobinsonPdfe[i]));
                x = RobinsonX * ToRad(lon)
                    * (RobinsonPlen[i] + f * (RobinsonPlen[i + 1] - RobinsonPlen[i]));
                break;
            }
            case EarthProjectionMode.Mollweide:
            {
                // Bisection (Newton's method diverges near the poles where
                // the derivative vanishes; bisection always converges).
                double target = Math.PI * Math.Sin(ToRad(latDeg));
                double lo = -Math.PI / 2.0, hi = Math.PI / 2.0, theta = 0;
                for (int k = 0; k < 50; k++)
                {
                    theta = (lo + hi) / 2.0;
                    if (2.0 * theta + Math.Sin(2.0 * theta) < target) lo = theta;
                    else hi = theta;
                }
                yHalf = Sqrt2;
                y = Sqrt2 * Math.Sin(theta);
                x = 2.0 * Sqrt2 / Math.PI * ToRad(lon) * Math.Cos(theta);
                break;
            }
            default:
                return false;
        }
        u = x / (2.0 * Math.PI) + 0.5;
        v = 0.5 - y / (2.0 * yHalf);
        return u >= 0.0 && u <= 1.0 && v >= 0.0 && v <= 1.0;
    }

    private static int RobinsonSegment(double t)
    {
        for (int i = 17; i >= 0; i--)
            if (t >= RobinsonPdfe[i]) return i;
        return 0;
    }

    /// <summary>
    /// Sphere inverse: NDC (x right, y down, both in [-1, 1]) through the
    /// shared orbit camera → lat/lon. Rotation order matches the sphere shader
    /// so hover and pixels agree after rotation and zoom.
    /// </summary>
    public static bool SphereInverse(double nx, double ny, double aspect,
        out double latDeg, out double lonDeg,
        double yaw = 0, double pitch = 0, double distance = SphereCamDist)
    {
        latDeg = double.NaN;
        lonDeg = double.NaN;
        if (aspect <= 0) return false;
        double tanHalf = Math.Tan(ToRad(SphereCamFovDeg) / 2.0);
        double dx = nx * tanHalf * aspect;
        double dy = -ny * tanHalf;
        double inv = 1.0 / Math.Sqrt(dx * dx + dy * dy + 1.0);
        dx *= inv; dy *= inv;
        double dz = -inv;
        // Ray origin (0,0,d), unit dir (dx,dy,dz), sphere radius 1.
        double halfB = distance * dz;
        double disc = halfB * halfB - (distance * distance - 1.0);
        if (disc < 0) return false;
        double t = -halfB - Math.Sqrt(disc);
        if (t < 0) return false;
        double px = dx * t, py = dy * t, pz = distance + dz * t;
        // Match earth_sphere.gdshader: tilt around X, then orbit around Y.
        double cy = Math.Cos(ToRad(yaw)), sy = Math.Sin(ToRad(yaw));
        double cp = Math.Cos(ToRad(pitch)), sp = Math.Sin(ToRad(pitch));
        double y = cp * py + sp * pz;
        double z = cp * pz - sp * py;
        double x = cy * px + sy * z;
        pz = cy * z - sy * px;
        px = x;
        py = y;
        double r = Math.Sqrt(px * px + py * py + pz * pz);
        if (r <= 0) return false;
        latDeg = ToDeg(Math.Asin(Math.Clamp(py / r, -1.0, 1.0)));
        lonDeg = WrapLon(ToDeg(Math.Atan2(px, pz)));
        return true;
    }

    /// <summary>
    /// Container aspect ratio (width / height) that renders the map
    /// undistorted. Sphere has no fixed viewport ratio; its nominal 1.0 here
    /// is unused by the UI, which takes the available cell size.
    /// </summary>
    public static double AspectRatio(EarthProjectionMode mode) => mode switch
    {
        EarthProjectionMode.Sphere => 1.0,
        EarthProjectionMode.Equiangular => 2.0,
        EarthProjectionMode.Mercator => Math.PI / MercatorYMax,
        EarthProjectionMode.Robinson => RobinsonX * Math.PI / RobinsonY,
        EarthProjectionMode.Mollweide => 2.0,
        _ => 2.0,
    };

    /// <summary>
    /// Nearest grid indices for a lat/lon under uniform spacing
    /// (same rounding the shader uses: halves away from zero, matching
    /// GLSL round()). Returns false when the latitude row is out of range
    /// (polar cap → gray); longitude always wraps.
    /// </summary>
    public static bool TryGridIndex(double latDeg, double lonDeg,
        double latMin, double latInvStep, int latCount,
        double lonMin, double lonInvStep, int lonCount,
        out int latIdx, out int lonIdx)
    {
        latIdx = -1;
        lonIdx = -1;
        double wrapped = lonDeg % 360.0;
        if (wrapped < 0) wrapped += 360.0;
        double dLon = wrapped - lonMin;
        dLon %= 360.0;
        if (dLon < 0) dLon += 360.0;
        int lo = (int)Math.Round(dLon * lonInvStep, MidpointRounding.AwayFromZero);
        lonIdx = ((lo % lonCount) + lonCount) % lonCount;
        int la = (int)Math.Round((latDeg - latMin) * latInvStep, MidpointRounding.AwayFromZero);
        if (la < 0 || la >= latCount) return false;
        latIdx = la;
        return true;
    }
}
