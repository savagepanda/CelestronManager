using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.Core.Astronomy;

/// <summary>Time scales and coordinate transforms.</summary>
public static class Transforms
{
    public const double J2000 = 2451545.0;

    public static double JulianDate(DateTime utc)
    {
        if (utc.Kind == DateTimeKind.Local) utc = utc.ToUniversalTime();
        // DateTime ticks start at 0001-01-01 00:00 which is JD 1721425.5.
        return 1721425.5 + utc.Ticks / (double)TimeSpan.TicksPerDay;
    }

    public static DateTime FromJulianDate(double jd) =>
        new DateTime((long)Math.Round((jd - 1721425.5) * TimeSpan.TicksPerDay), DateTimeKind.Utc);

    /// <summary>Greenwich mean sidereal time in degrees (IAU 1982).</summary>
    public static double GreenwichSiderealDeg(DateTime utc)
    {
        double jd = JulianDate(utc);
        double t = (jd - J2000) / 36525.0;
        double gmst = 280.46061837 + 360.98564736629 * (jd - J2000) + 0.000387933 * t * t - t * t * t / 38710000.0;
        return Normalize360(gmst);
    }

    /// <summary>Local mean sidereal time in degrees.</summary>
    public static double LocalSiderealDeg(DateTime utc, double longitudeDeg) =>
        Normalize360(GreenwichSiderealDeg(utc) + longitudeDeg);

    public static HorizontalCoordinates ToHorizontal(EquatorialCoordinates eq, ObserverLocation site, DateTime utc)
    {
        double ha = LocalSiderealDeg(utc, site.LongitudeDeg) - eq.RaDeg;
        double lat = site.LatitudeDeg;
        double sinAlt = SinD(eq.DecDeg) * SinD(lat) + CosD(eq.DecDeg) * CosD(lat) * CosD(ha);
        double alt = AsinD(sinAlt);
        // Azimuth from north through east.
        double y = -CosD(eq.DecDeg) * SinD(ha);
        double x = SinD(eq.DecDeg) * CosD(lat) - CosD(eq.DecDeg) * SinD(lat) * CosD(ha);
        double az = Normalize360(Atan2D(y, x));
        return new HorizontalCoordinates(alt, az);
    }

    public static EquatorialCoordinates ToEquatorial(HorizontalCoordinates hz, ObserverLocation site, DateTime utc)
    {
        double lat = site.LatitudeDeg;
        double sinDec = SinD(hz.AltDeg) * SinD(lat) + CosD(hz.AltDeg) * CosD(lat) * CosD(hz.AzDeg);
        double dec = AsinD(sinDec);
        double y = -CosD(hz.AltDeg) * SinD(hz.AzDeg);
        double x = SinD(hz.AltDeg) * CosD(lat) - CosD(hz.AltDeg) * SinD(lat) * CosD(hz.AzDeg);
        double ha = Atan2D(y, x);
        double ra = Normalize360(LocalSiderealDeg(utc, site.LongitudeDeg) - ha);
        return new EquatorialCoordinates(ra / 15.0, dec);
    }

    /// <summary>
    /// Precesses J2000 mean coordinates to the mean equinox of <paramref name="utc"/> (IAU 1976).
    /// The hand controller and the solar-system code both work in "JNow".
    /// </summary>
    public static EquatorialCoordinates PrecessFromJ2000(EquatorialCoordinates j2000, DateTime utc) =>
        Precess(j2000, (JulianDate(utc) - J2000) / 36525.0, forward: true);

    public static EquatorialCoordinates PrecessToJ2000(EquatorialCoordinates jnow, DateTime utc) =>
        Precess(jnow, (JulianDate(utc) - J2000) / 36525.0, forward: false);

    private static EquatorialCoordinates Precess(EquatorialCoordinates c, double t, bool forward)
    {
        double zeta = (2306.2181 * t + 0.30188 * t * t + 0.017998 * t * t * t) / 3600.0;
        double z = (2306.2181 * t + 1.09468 * t * t + 0.018203 * t * t * t) / 3600.0;
        double theta = (2004.3109 * t - 0.42665 * t * t - 0.041833 * t * t * t) / 3600.0;

        // Rotation matrix P = Rz(-z) * Ry(theta) * Rz(-zeta).
        double cz = CosD(zeta), sz = SinD(zeta), cZ = CosD(z), sZ = SinD(z), ct = CosD(theta), st = SinD(theta);
        double[,] p =
        {
            { cz * ct * cZ - sz * sZ, -sz * ct * cZ - cz * sZ, -st * cZ },
            { cz * ct * sZ + sz * cZ, -sz * ct * sZ + cz * cZ, -st * sZ },
            { cz * st, -sz * st, ct },
        };

        double ra = c.RaDeg, dec = c.DecDeg;
        double[] v = [CosD(dec) * CosD(ra), CosD(dec) * SinD(ra), SinD(dec)];
        double[] r = new double[3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                r[i] += (forward ? p[i, j] : p[j, i]) * v[j]; // inverse of a rotation is its transpose

        double newRa = Normalize360(Atan2D(r[1], r[0]));
        double newDec = AsinD(r[2]);
        return new EquatorialCoordinates(newRa / 15.0, newDec);
    }

    /// <summary>
    /// Approximate atmospheric refraction (Bennett), degrees to add to the true altitude. Below -1° (things
    /// on the ground seen from higher up) it stays at its value there, so the apparent altitude never jumps
    /// and <see cref="TrueAltitudeDeg"/> can undo it.
    /// </summary>
    public static double RefractionDeg(double trueAltDeg)
    {
        trueAltDeg = Math.Max(trueAltDeg, -1.0);
        double r = 1.02 / TanD(trueAltDeg + 10.3 / (trueAltDeg + 5.11)); // arcminutes
        return r / 60.0;
    }

    /// <summary>The true altitude of something seen at <paramref name="apparentAltDeg"/>: undoes <see cref="RefractionDeg"/>.</summary>
    public static double TrueAltitudeDeg(double apparentAltDeg)
    {
        double trueAlt = apparentAltDeg;
        for (int i = 0; i < 6; i++) trueAlt = apparentAltDeg - RefractionDeg(trueAlt);
        return trueAlt;
    }
}
