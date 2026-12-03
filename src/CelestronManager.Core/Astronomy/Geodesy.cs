using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.Core.Astronomy;

/// <summary>Where something near the Earth is, seen from the observer.</summary>
public readonly record struct LookAngles(double AltDeg, double AzDeg, double RangeKm)
{
    public HorizontalCoordinates Horizontal => new(AltDeg, AzDeg);
}

/// <summary>
/// Positions of things near the Earth (satellites, aircraft) as seen by an observer: WGS84
/// geodetic and Earth-fixed coordinates, the TEME frame SGP4 works in, and look angles.
/// </summary>
public static class Geodesy
{
    public const double EquatorialRadiusKm = 6378.137;
    private const double Flattening = 1 / 298.257223563;
    private const double E2 = Flattening * (2 - Flattening);

    /// <summary>Earth-fixed (ECEF) position of a point at a geodetic latitude, longitude (east positive) and height above the ellipsoid.</summary>
    public static Vec3 GeodeticToEcef(double latDeg, double lonDeg, double heightKm)
    {
        double sinLat = SinD(latDeg), cosLat = CosD(latDeg);
        double n = EquatorialRadiusKm / Math.Sqrt(1 - E2 * sinLat * sinLat);
        return new Vec3((n + heightKm) * cosLat * CosD(lonDeg), (n + heightKm) * cosLat * SinD(lonDeg), (n * (1 - E2) + heightKm) * sinLat);
    }

    /// <summary>The observer's position, Earth-fixed. Their elevation is taken as height above the ellipsoid (within the geoid's ±100 m).</summary>
    public static Vec3 ObserverEcef(ObserverLocation site) => GeodeticToEcef(site.LatitudeDeg, site.LongitudeDeg, site.ElevationM / 1000);

    /// <summary>
    /// Turns a TEME (true equator, mean equinox) position, as SGP4 gives it, into Earth-fixed
    /// coordinates: a rotation by Greenwich mean sidereal time. Polar motion (~10 m) is ignored.
    /// </summary>
    public static Vec3 TemeToEcef(Vec3 teme, DateTime utc)
    {
        double g = Transforms.GreenwichSiderealDeg(utc);
        double c = CosD(g), s = SinD(g);
        return new Vec3(c * teme.X + s * teme.Y, -s * teme.X + c * teme.Y, teme.Z);
    }

    /// <summary>East, north and up components of an Earth-fixed vector at the observer.</summary>
    public static Vec3 ToEnu(Vec3 ecefDelta, ObserverLocation site)
    {
        double sl = SinD(site.LatitudeDeg), cl = CosD(site.LatitudeDeg), so = SinD(site.LongitudeDeg), co = CosD(site.LongitudeDeg);
        double e = -so * ecefDelta.X + co * ecefDelta.Y;
        double n = -sl * co * ecefDelta.X - sl * so * ecefDelta.Y + cl * ecefDelta.Z;
        double u = cl * co * ecefDelta.X + cl * so * ecefDelta.Y + sl * ecefDelta.Z;
        return new Vec3(e, n, u);
    }

    /// <summary>Earth-fixed vector of east, north and up components at a place.</summary>
    public static Vec3 FromEnu(Vec3 enu, double latDeg, double lonDeg)
    {
        double sl = SinD(latDeg), cl = CosD(latDeg), so = SinD(lonDeg), co = CosD(lonDeg);
        return new Vec3(
            -so * enu.X - sl * co * enu.Y + cl * co * enu.Z,
            co * enu.X - sl * so * enu.Y + cl * so * enu.Z,
            cl * enu.Y + sl * enu.Z);
    }

    /// <summary>Altitude (geometric, without refraction), azimuth and distance of an Earth-fixed point.</summary>
    public static LookAngles Look(ObserverLocation site, Vec3 targetEcef) => LookFromEnu(ToEnu(targetEcef - ObserverEcef(site), site));

    public static LookAngles LookFromEnu(Vec3 enu)
    {
        double range = enu.Length;
        double horizontal = Math.Sqrt(enu.X * enu.X + enu.Y * enu.Y);
        return new LookAngles(Atan2D(enu.Z, horizontal), Normalize360(Atan2D(enu.X, enu.Y)), range);
    }

    /// <summary>Distance (km) along the ground between two places, on a sphere.</summary>
    public static double GroundDistanceKm(double lat1, double lon1, double lat2, double lon2) =>
        AngularSeparation(lon1, lat1, lon2, lat2) * Math.PI / 180 * 6371.0;
}
