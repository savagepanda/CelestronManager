using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.Core.Astronomy;

/// <summary>A 3-vector of doubles, used for unit direction vectors on the sky.</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Dot(Vec3 o) => X * o.X + Y * o.Y + Z * o.Z;
    public Vec3 Cross(Vec3 o) => new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
    public double Length => Math.Sqrt(Dot(this));
    public Vec3 Normalized() { double l = Length; return l > 0 ? this * (1 / l) : this; }
}

/// <summary>A 3x3 matrix given by its rows.</summary>
public readonly record struct Mat3(Vec3 R0, Vec3 R1, Vec3 R2)
{
    public Vec3 Transform(Vec3 v) => new(R0.Dot(v), R1.Dot(v), R2.Dot(v));

    public static Mat3 operator *(Mat3 a, Mat3 b)
    {
        // Columns of b.
        var c0 = new Vec3(b.R0.X, b.R1.X, b.R2.X);
        var c1 = new Vec3(b.R0.Y, b.R1.Y, b.R2.Y);
        var c2 = new Vec3(b.R0.Z, b.R1.Z, b.R2.Z);
        return new Mat3(
            new Vec3(a.R0.Dot(c0), a.R0.Dot(c1), a.R0.Dot(c2)),
            new Vec3(a.R1.Dot(c0), a.R1.Dot(c1), a.R1.Dot(c2)),
            new Vec3(a.R2.Dot(c0), a.R2.Dot(c1), a.R2.Dot(c2)));
    }
}

/// <summary>
/// Unit vectors for sky positions. Equatorial vectors use (x towards RA 0h, z towards the north pole).
/// Horizontal vectors use (X = east, Y = north, Z = up).
/// </summary>
public static class SkyVectors
{
    public static Vec3 FromEquatorial(EquatorialCoordinates eq) =>
        new(CosD(eq.DecDeg) * CosD(eq.RaDeg), CosD(eq.DecDeg) * SinD(eq.RaDeg), SinD(eq.DecDeg));

    public static Vec3 FromHorizontal(HorizontalCoordinates hz) =>
        new(CosD(hz.AltDeg) * SinD(hz.AzDeg), CosD(hz.AltDeg) * CosD(hz.AzDeg), SinD(hz.AltDeg));

    public static HorizontalCoordinates ToHorizontal(Vec3 v)
    {
        v = v.Normalized();
        return new HorizontalCoordinates(AsinD(v.Z), Normalize360(Atan2D(v.X, v.Y)));
    }

    /// <summary>Rotation taking equatorial-of-date vectors to horizontal (east, north, up) vectors.</summary>
    public static Mat3 EquatorialToHorizontal(ObserverLocation site, DateTime utc)
    {
        double lst = Transforms.LocalSiderealDeg(utc, site.LongitudeDeg);
        double sl = SinD(lst), cl = CosD(lst);
        double sp = SinD(site.LatitudeDeg), cp = CosD(site.LatitudeDeg);
        return new Mat3(
            new Vec3(-sl, cl, 0),
            new Vec3(-sp * cl, -sp * sl, cp),
            new Vec3(cp * cl, cp * sl, sp));
    }

    /// <summary>Ecliptic point at longitude <paramref name="lonDeg"/> as an equatorial vector (obliquity of J2000).</summary>
    public static Vec3 EclipticPoint(double lonDeg)
    {
        const double eps = 23.4393;
        return new Vec3(CosD(lonDeg), SinD(lonDeg) * CosD(eps), SinD(lonDeg) * SinD(eps));
    }
}
