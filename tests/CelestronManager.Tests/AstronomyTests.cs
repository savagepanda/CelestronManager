using CelestronManager.Core.Astronomy;

namespace CelestronManager.Tests;

public class AstronomyTests
{
    private static DateTime Utc(int y, int mo, int d, int h = 0, int mi = 0, double s = 0) =>
        new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc).AddSeconds(s);

    private static double Hms(double h, double m, double s) => h + m / 60 + s / 3600;
    private static double Dms(double d, double m, double s) => Math.Sign(d) * (Math.Abs(d) + m / 60 + s / 3600);

    [Theory]
    [InlineData(-5)]
    [InlineData(-1.2)]
    [InlineData(-1)]
    [InlineData(-0.5)]
    [InlineData(0)]
    [InlineData(0.3)]
    [InlineData(10)]
    [InlineData(60)]
    public void Refraction_IsUndoneByTrueAltitude(double apparentAlt)
    {
        double trueAlt = Transforms.TrueAltitudeDeg(apparentAlt);
        Assert.Equal(apparentAlt, trueAlt + Transforms.RefractionDeg(trueAlt), 4);
        Assert.True(trueAlt <= apparentAlt);
    }

    [Fact]
    public void JulianDate_J2000()
    {
        Assert.Equal(2451545.0, Transforms.JulianDate(Utc(2000, 1, 1, 12)), 9);
    }

    [Fact]
    public void SiderealTime_MeeusExample12a()
    {
        // 1987 April 10, 0h UT: GMST = 13h10m46.3668s
        double gmst = Transforms.GreenwichSiderealDeg(Utc(1987, 4, 10));
        Assert.Equal(Hms(13, 10, 46.3668) * 15, gmst, 4);
    }

    [Fact]
    public void Precession_MeeusExample21b()
    {
        // theta Persei; the starting position already has proper motion applied, as in Meeus.
        var j2000 = new EquatorialCoordinates(41.054063 / 15, 49.227750);
        var date = Transforms.FromJulianDate(2462088.69);
        var p = Transforms.PrecessFromJ2000(j2000, date);
        Assert.True(Math.Abs(p.RaDeg - 41.547214) * Math.Cos(49.35 * Math.PI / 180) < 0.1 / 3600);
        Assert.True(Math.Abs(p.DecDeg - 49.348483) < 0.1 / 3600);

        var back = Transforms.PrecessToJ2000(p, date);
        Assert.True(back.SeparationTo(j2000) < 1e-6);
    }

    [Fact]
    public void Horizontal_MeeusExample13b()
    {
        // Venus from the US Naval Observatory, 1987 April 10, 19:21 UT.
        var site = new ObserverLocation(Dms(38, 55, 17), -Dms(77, 3, 56));
        var venus = new EquatorialCoordinates(Hms(23, 9, 16.641), -Dms(6, 43, 11.61));
        var hz = Transforms.ToHorizontal(venus, site, Utc(1987, 4, 10, 19, 21));
        Assert.Equal(15.1249, hz.AltDeg, 2);
        Assert.Equal(68.0337 + 180, hz.AzDeg, 2); // Meeus measures azimuth from the south

        var back = Transforms.ToEquatorial(hz, site, Utc(1987, 4, 10, 19, 21));
        Assert.True(back.SeparationTo(venus) < 1e-8);
    }

    [Theory]
    [InlineData(SolarSystemBody.Sun, 1992, 10, 13, 198.38083, -7.78507, 0.03)]   // Meeus 25.a (apparent)
    [InlineData(SolarSystemBody.Moon, 1992, 4, 12, 134.688470, 13.768368, 0.08)] // Meeus 47.a (geocentric)
    [InlineData(SolarSystemBody.Venus, 1992, 12, 20, 316.17273, -18.88801, 0.05)] // Meeus 33.a
    public void SolarSystem_MatchesMeeus(SolarSystemBody body, int y, int m, int d, double raDeg, double decDeg, double tolDeg)
    {
        var pos = SolarSystem.Compute(body, Utc(y, m, d)).EquatorialOfDate;
        double sep = pos.SeparationTo(new EquatorialCoordinates(raDeg / 15, decDeg));
        Assert.True(sep < tolDeg, $"{body} off by {sep * 60:0.0}'");
    }

    [Fact]
    public void FullMoon_IsBrightAndFullyLit()
    {
        // Full moon 2024-04-23 23:49 UT.
        var moon = SolarSystem.Compute(SolarSystemBody.Moon, Utc(2024, 4, 23, 23, 49));
        Assert.InRange(moon.IlluminatedFraction, 0.98, 1.0);
        Assert.InRange(moon.Magnitude, -13.2, -12.2);
    }

    [Fact]
    public void Jupiter_MagnitudeIsPlausible()
    {
        var j = SolarSystem.Compute(SolarSystemBody.Jupiter, Utc(2026, 1, 10));
        Assert.InRange(j.Magnitude, -3.0, -1.6);
    }

    [Theory]
    [InlineData("12 34 56.7", 12.582417)]
    [InlineData("12h34m56.7s", 12.582417)]
    [InlineData("-05° 30' 00\"", -5.5)]
    [InlineData("41.25", 41.25)]
    public void ParseSexagesimal(string text, double expected)
    {
        Assert.True(AstroMath.TryParseSexagesimal(text, out double v));
        Assert.Equal(expected, v, 5);
    }

    [Fact]
    public void FormatHours_RoundsWithoutOverflow()
    {
        Assert.Equal("00h 00m 00.0s", AstroMath.FormatHours(23.99999999));
        Assert.Equal("05h 35m 17.3s", AstroMath.FormatHours(Hms(5, 35, 17.3)));
    }
}
