using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.Core.Astronomy;

public enum SolarSystemBody { Sun, Moon, Mercury, Venus, Mars, Jupiter, Saturn, Uranus, Neptune }

/// <summary>Apparent place of a solar-system body for an observer.</summary>
public sealed record BodyPosition(
    SolarSystemBody Body,
    EquatorialCoordinates EquatorialOfDate,
    double DistanceAu,
    double Magnitude,
    double IlluminatedFraction);

/// <summary>
/// Sun, Moon and planet positions using Paul Schlyter's method
/// ("How to compute planetary positions", stjarnhimlen.se), accurate to about 1-2 arcminutes,
/// including the main lunar and Jupiter/Saturn/Uranus perturbations and lunar topocentric parallax.
/// Results are referred to the equinox of date (JNow).
/// </summary>
public static class SolarSystem
{
    private const double EarthRadiiPerAu = 23454.8;

    private readonly record struct Elements(double N, double I, double W, double A, double E, double M);

    private static Elements GetElements(SolarSystemBody body, double d) => body switch
    {
        SolarSystemBody.Sun => new(0, 0, 282.9404 + 4.70935E-5 * d, 1.0, 0.016709 - 1.151E-9 * d, 356.0470 + 0.9856002585 * d),
        SolarSystemBody.Moon => new(125.1228 - 0.0529538083 * d, 5.1454, 318.0634 + 0.1643573223 * d, 60.2666, 0.054900, 115.3654 + 13.0649929509 * d),
        SolarSystemBody.Mercury => new(48.3313 + 3.24587E-5 * d, 7.0047 + 5.00E-8 * d, 29.1241 + 1.01444E-5 * d, 0.387098, 0.205635 + 5.59E-10 * d, 168.6562 + 4.0923344368 * d),
        SolarSystemBody.Venus => new(76.6799 + 2.46590E-5 * d, 3.3946 + 2.75E-8 * d, 54.8910 + 1.38374E-5 * d, 0.723330, 0.006773 - 1.302E-9 * d, 48.0052 + 1.6021302244 * d),
        SolarSystemBody.Mars => new(49.5574 + 2.11081E-5 * d, 1.8497 - 1.78E-8 * d, 286.5016 + 2.92961E-5 * d, 1.523688, 0.093405 + 2.516E-9 * d, 18.6021 + 0.5240207766 * d),
        SolarSystemBody.Jupiter => new(100.4542 + 2.76854E-5 * d, 1.3030 - 1.557E-7 * d, 273.8777 + 1.64505E-5 * d, 5.20256, 0.048498 + 4.469E-9 * d, 19.8950 + 0.0830853001 * d),
        SolarSystemBody.Saturn => new(113.6634 + 2.38980E-5 * d, 2.4886 - 1.081E-7 * d, 339.3939 + 2.97661E-5 * d, 9.55475, 0.055546 - 9.499E-9 * d, 316.9670 + 0.0334442282 * d),
        SolarSystemBody.Uranus => new(74.0005 + 1.3978E-5 * d, 0.7733 + 1.9E-8 * d, 96.6612 + 3.0565E-5 * d, 19.18171 - 1.55E-8 * d, 0.047318 + 7.45E-9 * d, 142.5905 + 0.011725806 * d),
        SolarSystemBody.Neptune => new(131.7806 + 3.0173E-5 * d, 1.7700 - 2.55E-7 * d, 272.8461 - 6.027E-6 * d, 30.05826 + 3.313E-8 * d, 0.008606 + 2.15E-9 * d, 260.2471 + 0.005995147 * d),
        _ => throw new ArgumentOutOfRangeException(nameof(body)),
    };

    /// <summary>Schlyter's day number: days since 2000 Jan 0.0 UT.</summary>
    public static double DayNumber(DateTime utc) => Transforms.JulianDate(utc) - 2451543.5;

    public static double ObliquityDeg(double d) => 23.4393 - 3.563E-7 * d;

    /// <summary>Position in the orbital frame, rotated to ecliptic rectangular coordinates.</summary>
    private static (double x, double y, double z, double r) EclipticRect(Elements el)
    {
        double m = Normalize360(el.M);
        double e = el.E;
        double ecc = m + e * RadToDeg * SinD(m) * (1.0 + e * CosD(m));
        for (int i = 0; i < 20; i++)
        {
            double delta = (ecc - e * RadToDeg * SinD(ecc) - m) / (1 - e * CosD(ecc));
            ecc -= delta;
            if (Math.Abs(delta) < 1e-9) break;
        }
        double xv = el.A * (CosD(ecc) - e);
        double yv = el.A * (Math.Sqrt(1.0 - e * e) * SinD(ecc));
        double v = Atan2D(yv, xv);
        double r = Math.Sqrt(xv * xv + yv * yv);
        double vw = v + el.W;
        double x = r * (CosD(el.N) * CosD(vw) - SinD(el.N) * SinD(vw) * CosD(el.I));
        double y = r * (SinD(el.N) * CosD(vw) + CosD(el.N) * SinD(vw) * CosD(el.I));
        double z = r * SinD(vw) * SinD(el.I);
        return (x, y, z, r);
    }

    private static (double x, double y, double z) FromSpherical(double lonDeg, double latDeg, double r) =>
        (r * CosD(lonDeg) * CosD(latDeg), r * SinD(lonDeg) * CosD(latDeg), r * SinD(latDeg));

    /// <summary>Geocentric ecliptic rectangular coordinates of the Sun (AU).</summary>
    private static (double x, double y, double z, double lon) Sun(double d)
    {
        var (x, y, _, r) = EclipticRect(GetElements(SolarSystemBody.Sun, d));
        double lon = Atan2D(y, x);
        return (r * CosD(lon), r * SinD(lon), 0, Normalize360(lon));
    }

    public static BodyPosition Compute(SolarSystemBody body, DateTime utc, ObserverLocation? site = null)
    {
        double d = DayNumber(utc);
        double ecl = ObliquityDeg(d);
        var sun = Sun(d);
        double sunDist = Math.Sqrt(sun.x * sun.x + sun.y * sun.y);

        double gx, gy, gz; // geocentric ecliptic rectangular coordinates, AU
        double helioR; // heliocentric distance (AU) for magnitude purposes
        switch (body)
        {
            case SolarSystemBody.Sun:
                (gx, gy, gz) = (sun.x, sun.y, sun.z);
                helioR = 0;
                break;
            case SolarSystemBody.Moon:
                (gx, gy, gz) = MoonGeocentric(d, sun.lon);
                // Heliocentric distance of the Moon (sun.x/y/z is the geocentric Sun vector).
                helioR = Math.Sqrt((gx - sun.x) * (gx - sun.x) + (gy - sun.y) * (gy - sun.y) + (gz - sun.z) * (gz - sun.z));
                break;
            default:
                var (hx, hy, hz, hr) = PlanetHeliocentric(body, d);
                (gx, gy, gz) = (hx + sun.x, hy + sun.y, hz + sun.z);
                helioR = hr;
                break;
        }

        // Ecliptic -> equatorial of date.
        double xe = gx;
        double ye = gy * CosD(ecl) - gz * SinD(ecl);
        double ze = gy * SinD(ecl) + gz * CosD(ecl);
        double dist = Math.Sqrt(xe * xe + ye * ye + ze * ze);
        double ra = Normalize360(Atan2D(ye, xe));
        double dec = Atan2D(ze, Math.Sqrt(xe * xe + ye * ye));

        if (body == SolarSystemBody.Moon && site is not null)
            (ra, dec) = MoonTopocentric(ra, dec, dist * EarthRadiiPerAu, site, utc);

        double phaseAngle = body == SolarSystemBody.Sun
            ? 0
            : AcosD((helioR * helioR + dist * dist - sunDist * sunDist) / (2 * helioR * dist));
        double illuminated = (1 + CosD(phaseAngle)) / 2;
        double mag = Magnitude(body, helioR, dist, phaseAngle);
        return new BodyPosition(body, new EquatorialCoordinates(ra / 15.0, dec), dist, mag, illuminated);
    }

    private static (double x, double y, double z, double r) PlanetHeliocentric(SolarSystemBody body, double d)
    {
        var (x, y, z, r) = EclipticRect(GetElements(body, d));
        if (body is not (SolarSystemBody.Jupiter or SolarSystemBody.Saturn or SolarSystemBody.Uranus))
            return (x, y, z, r);

        double lon = Atan2D(y, x);
        double lat = Atan2D(z, Math.Sqrt(x * x + y * y));
        double mj = GetElements(SolarSystemBody.Jupiter, d).M;
        double ms = GetElements(SolarSystemBody.Saturn, d).M;
        double mu = GetElements(SolarSystemBody.Uranus, d).M;
        switch (body)
        {
            case SolarSystemBody.Jupiter:
                lon += -0.332 * SinD(2 * mj - 5 * ms - 67.6) - 0.056 * SinD(2 * mj - 2 * ms + 21)
                       + 0.042 * SinD(3 * mj - 5 * ms + 21) - 0.036 * SinD(mj - 2 * ms)
                       + 0.022 * CosD(mj - ms) + 0.023 * SinD(2 * mj - 3 * ms + 52)
                       - 0.016 * SinD(mj - 5 * ms - 69);
                break;
            case SolarSystemBody.Saturn:
                lon += 0.812 * SinD(2 * mj - 5 * ms - 67.6) - 0.229 * CosD(2 * mj - 4 * ms - 2)
                       + 0.119 * SinD(mj - 2 * ms - 3) + 0.046 * SinD(2 * mj - 6 * ms - 69)
                       + 0.014 * SinD(mj - 3 * ms + 32);
                lat += -0.020 * CosD(2 * mj - 4 * ms - 2) + 0.018 * SinD(2 * mj - 6 * ms - 49);
                break;
            case SolarSystemBody.Uranus:
                lon += 0.040 * SinD(ms - 2 * mu + 6) + 0.035 * SinD(ms - 3 * mu + 33) - 0.015 * SinD(mj - mu + 20);
                break;
        }
        var (px, py, pz) = FromSpherical(lon, lat, r);
        return (px, py, pz, r);
    }

    private static (double x, double y, double z) MoonGeocentric(double d, double sunLon)
    {
        var el = GetElements(SolarSystemBody.Moon, d);
        var (x, y, z, r) = EclipticRect(el);
        double lon = Atan2D(y, x);
        double lat = Atan2D(z, Math.Sqrt(x * x + y * y));

        var sunEl = GetElements(SolarSystemBody.Sun, d);
        double ms = sunEl.M, mm = el.M;
        double ls = sunEl.M + sunEl.W;
        double lm = el.M + el.W + el.N;
        double dd = lm - ls; // mean elongation
        double f = lm - el.N; // argument of latitude

        lon += -1.274 * SinD(mm - 2 * dd) + 0.658 * SinD(2 * dd) - 0.186 * SinD(ms)
               - 0.059 * SinD(2 * mm - 2 * dd) - 0.057 * SinD(mm - 2 * dd + ms)
               + 0.053 * SinD(mm + 2 * dd) + 0.046 * SinD(2 * dd - ms) + 0.041 * SinD(mm - ms)
               - 0.035 * SinD(dd) - 0.031 * SinD(mm + ms) - 0.015 * SinD(2 * f - 2 * dd)
               + 0.011 * SinD(mm - 4 * dd);
        lat += -0.173 * SinD(f - 2 * dd) - 0.055 * SinD(mm - f - 2 * dd) - 0.046 * SinD(mm + f - 2 * dd)
               + 0.033 * SinD(f + 2 * dd) + 0.017 * SinD(2 * mm + f);
        r += -0.58 * CosD(mm - 2 * dd) - 0.46 * CosD(2 * dd);

        return FromSpherical(lon, lat, r / EarthRadiiPerAu);
    }

    private static (double ra, double dec) MoonTopocentric(double raDeg, double decDeg, double distEarthRadii, ObserverLocation site, DateTime utc)
    {
        double mpar = AsinD(1.0 / distEarthRadii);
        double lat = site.LatitudeDeg;
        double gclat = lat - 0.1924 * SinD(2 * lat);
        double rho = 0.99833 + 0.00167 * CosD(2 * lat);
        double lst = Transforms.LocalSiderealDeg(utc, site.LongitudeDeg);
        double ha = lst - raDeg;
        double topRa = raDeg - mpar * rho * CosD(gclat) * SinD(ha) / CosD(decDeg);
        double topDec;
        if (Math.Abs(gclat) < 1e-9)
        {
            topDec = decDeg - mpar * rho * SinD(-decDeg) * CosD(ha);
        }
        else
        {
            double g = Atan2D(TanD(gclat), CosD(ha));
            topDec = decDeg - mpar * rho * SinD(gclat) * SinD(g - decDeg) / SinD(g);
        }
        return (Normalize360(topRa), topDec);
    }

    private static double Magnitude(SolarSystemBody body, double r, double R, double fv)
    {
        double l = 5 * Math.Log10(Math.Max(r * R, 1e-12));
        return body switch
        {
            SolarSystemBody.Sun => -26.7,
            SolarSystemBody.Moon => 0.23 + l + 0.026 * fv + 4.0E-9 * Math.Pow(fv, 4),
            SolarSystemBody.Mercury => -0.36 + l + 0.027 * fv + 2.2E-13 * Math.Pow(fv, 6),
            SolarSystemBody.Venus => -4.34 + l + 0.013 * fv + 4.2E-7 * Math.Pow(fv, 3),
            SolarSystemBody.Mars => -1.51 + l + 0.016 * fv,
            SolarSystemBody.Jupiter => -9.25 + l + 0.014 * fv,
            SolarSystemBody.Saturn => -9.0 + l + 0.044 * fv,
            SolarSystemBody.Uranus => -7.15 + l + 0.001 * fv,
            SolarSystemBody.Neptune => -6.90 + l + 0.001 * fv,
            _ => 99,
        };
    }
}
