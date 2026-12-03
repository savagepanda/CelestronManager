using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Satellites;

namespace CelestronManager.Tests;

public class SatelliteTests
{
    // Element sets and positions from the reference SGP4 (Vallado's code, via python-sgp4 2.27, WGS-72).
    // Vanguard 1 is the classic test case in "Revisiting Spacetrack Report #3"; the others cover a
    // near-circular orbit, the ISS and a low perigee (the simplified drag model).
    public const string VanguardName = "VANGUARD 1";
    public const string Vanguard1 = "1 00005U 58002B   00179.78495062  .00000023  00000-0  28098-4 0  4753";
    public const string Vanguard2 = "2 00005  34.2682 348.7242 1859667 331.7664  19.3264 10.82419157413667";
    public const string Iss1 = "1 25544U 98067A   24001.50000000  .00016717  00000-0  30306-3 0  9999";
    public const string Iss2 = "2 25544  51.6416 247.4627 0006703 130.5360 325.0288 15.49815324432000";
    private const string Low1 = "1 99001U 24001A   24010.25000000  .00120000  00000-0  45000-3 0  9995";
    private const string Low2 = "2 99001  96.5000  10.0000 0012000  90.0000 270.0000 16.25000000000108";
    private const string Circ1 = "1 99002U 24001B   24010.25000000  .00000100  00000-0  10000-4 0  9997";
    private const string Circ2 = "2 99002  98.0000 200.0000 0000500   0.0000  45.0000 14.20000000000103";

    public static TheoryData<string, string, double, double[]> Reference => new()
    {
        { Vanguard1, Vanguard2, 0, [7022.46529266, -1400.08296755, 0.03995155, 1.893841015, 6.405893759, 4.534807250] },
        { Vanguard1, Vanguard2, 360, [-7154.03120202, -3783.17682504, -3536.19412294, 4.741887409, -4.151817765, -2.093935425] },
        { Vanguard1, Vanguard2, 1440, [-938.55923943, -6268.18748831, -4294.02924751, 7.536105209, -0.427127707, 0.989878080] },
        { Vanguard1, Vanguard2, -1440, [3758.79747126, 6348.44465201, 4644.59925172, -5.404561380, 3.546685070, 1.866218313] },
        { Iss1, Iss2, 0, [4123.01437469, -1003.15163637, 5293.89667274, 2.500877564, 7.225355406, -0.581001787] },
        { Iss1, Iss2, 60, [-4291.96703772, -4461.95143169, -2819.78702480, 2.154621841, -5.285498389, 5.096475334] },
        { Iss1, Iss2, 1440, [-4177.96625238, 1017.08036756, -5272.48625323, -2.856318789, -7.035398302, 0.902795999] },
        { Low1, Low2, 60, [-2994.73670744, 150.28500133, -5877.55611509, 6.779253799, 1.595777843, -3.418876315] },
        { Low1, Low2, 1440, [92.02875708, -739.37414061, 6519.24237326, -7.653062713, -1.482014884, -0.059138932] },
        { Circ1, Circ2, 720, [-1571.06602626, 465.80778058, 7007.13475648, 6.789731716, 2.732757351, 1.338467210] },
        { Circ1, Circ2, -1440, [-6079.99121299, -2539.93909623, -2923.50434583, -3.181972693, -0.102955664, 6.718897203] },
    };

    [Theory]
    [MemberData(nameof(Reference))]
    public void Sgp4_MatchesTheReferenceImplementation(string line1, string line2, double minutes, double[] expected)
    {
        var sgp4 = new Sgp4(Tle.Parse("x", line1, line2));
        Assert.True(sgp4.IsSupported);
        var (r, v) = sgp4.PropagateMinutes(minutes)!.Value;
        Assert.Equal(expected[0], r.X, 1e-4);
        Assert.Equal(expected[1], r.Y, 1e-4);
        Assert.Equal(expected[2], r.Z, 1e-4);
        Assert.Equal(expected[3], v.X, 1e-7);
        Assert.Equal(expected[4], v.Y, 1e-7);
        Assert.Equal(expected[5], v.Z, 1e-7);
    }

    [Fact]
    public void Info_SaysWhatItIsWhenLaunchedAndHowHigh()
    {
        var iss = SatelliteInfo.For(Tle.Parse("ISS (ZARYA)", Iss1, Iss2));
        Assert.Equal("Space station: the International Space Station", iss.What);
        Assert.Equal("Launched in 1998 (1998-067A), NORAD 25544", iss.Launch);
        // 15.498 rev/day, e = 0.00067: 417 km above the WGS-72 equatorial radius on average.
        Assert.Equal("Orbits about 420 km up, tilted 52° to the equator, once every 93 min", iss.Orbit);

        var vanguard = SatelliteInfo.For(Tle.Parse(VanguardName, Vanguard1, Vanguard2));
        Assert.Equal("Satellite", vanguard.What);
        Assert.Equal("Launched in 1958 (1958-002B), NORAD 5", vanguard.Launch);
        Assert.StartsWith("Orbits 650-3,8", vanguard.Orbit);

        Assert.StartsWith("Rocket body: a spent Zenit-2", SatelliteInfo.Describe("SL-16 R/B"));
        Assert.StartsWith("Rocket body: a spent Long March", SatelliteInfo.Describe("CZ-4B R/B"));
        Assert.StartsWith("Rocket body: a spent Ariane", SatelliteInfo.Describe("IDEFIX & ARIANE 42P R/B"));
        Assert.StartsWith("Rocket body: a spent rocket stage", SatelliteInfo.Describe("FOO R/B(2)"));
        Assert.StartsWith("Debris", SatelliteInfo.Describe("COSMOS 2251 DEB"));
        Assert.Equal("US government satellite", SatelliteInfo.Describe("USA 81"));
    }

    [Fact]
    public void Tle_ReadsTheFields()
    {
        var t = Tle.Parse("ISS (ZARYA)", Iss1, Iss2);
        Assert.Equal("ISS (ZARYA)", t.Name);
        Assert.Equal(25544, t.CatalogNumber);
        Assert.Equal(new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc), t.EpochUtc);
        Assert.Equal(0.30306e-3, t.BStar, 12);
        Assert.Equal(51.6416, t.InclinationDeg, 6);
        Assert.Equal(0.0006703, t.Eccentricity, 9);
        Assert.Equal(15.49815324, t.MeanMotionRevPerDay, 8);
        Assert.Equal(92.9, t.PeriodMinutes, 1);

        var v = Tle.Parse(null, Vanguard1, Vanguard2);
        Assert.Equal("5", v.Name);
        Assert.Equal(new DateTime(2000, 6, 27, 18, 50, 19, 733, DateTimeKind.Utc), v.EpochUtc, TimeSpan.FromMilliseconds(1));
        Assert.Equal(0.28098e-4, v.BStar, 12);
    }

    [Fact]
    public void Tle_RejectsABadChecksum()
    {
        Assert.Throws<FormatException>(() => Tle.Parse("x", Iss1[..68] + "0", Iss2));
    }

    [Fact]
    public void Tle_ParsesAThreeLineFileAndSkipsJunk()
    {
        string text = $"ISS (ZARYA)\r\n{Iss1}\r\n{Iss2}\r\n\r\nnot an element set\n{VanguardName}\n{Vanguard1}\n{Vanguard2}\n";
        var all = Tle.ParseMany(text);
        Assert.Equal(["ISS (ZARYA)", VanguardName], all.Select(t => t.Name));
    }

    [Fact]
    public void Sgp4_DeepSpaceOrbitsAreNotSupported()
    {
        // A Molniya orbit: 12-hour period.
        const string l1 = "1 99003U 24001C   24010.25000000  .00000100  00000-0  10000-3 0  9998";
        const string l2 = "2 99003  63.4000 100.0000 7000000 270.0000  10.0000  2.00600000000108";
        var sgp4 = new Sgp4(Tle.Parse("m", Fix(l1), Fix(l2)));
        Assert.False(sgp4.IsSupported);
        Assert.Null(sgp4.PropagateMinutes(0));
    }

    /// <summary>Puts the right checksum on the end of a line.</summary>
    public static string Fix(string line)
    {
        line = line[..68];
        int sum = line.Sum(c => char.IsDigit(c) ? c - '0' : c == '-' ? 1 : 0);
        return line + (sum % 10);
    }

    // ISS passes above 10° at 40°N 75°W in the day after the element set's epoch, from Skyfield 1.x
    // (an independent implementation of the frames and look angles): start, peak, end, peak altitude
    // and azimuth, and the distance at the peak.
    public static TheoryData<int, string, string, string, double, double, double> IssPasses => new()
    {
        { 0, "2024-01-01T16:23:12.8Z", "2024-01-01T16:25:48.6Z", "2024-01-01T16:28:25.0Z", 21.034, 132.344, 991.43 },
        { 1, "2024-01-01T17:59:10.3Z", "2024-01-01T18:02:22.7Z", "2024-01-01T18:05:35.6Z", 42.356, 328.301, 601.56 },
        { 2, "2024-01-01T19:38:00.5Z", "2024-01-01T19:39:48.8Z", "2024-01-01T19:41:37.2Z", 13.686, 347.440, 1285.93 },
        { 3, "2024-01-01T21:16:14.2Z", "2024-01-01T21:17:42.2Z", "2024-01-01T21:19:10.1Z", 12.262, 8.262, 1357.81 },
        { 4, "2024-01-01T22:52:16.4Z", "2024-01-01T22:55:16.8Z", "2024-01-01T22:58:16.5Z", 30.230, 27.878, 764.86 },
        { 5, "2024-01-02T00:29:00.5Z", "2024-01-02T00:32:01.8Z", "2024-01-02T00:35:02.3Z", 32.348, 224.781, 724.52 },
    };

    private static readonly Lazy<List<SatellitePass>> FoundIssPasses = new(() =>
    {
        var iss = new Core.Tracking.SatelliteTarget(new Sgp4(Tle.Parse("ISS", Iss1, Iss2)), new ObserverLocation(40, -75));
        var from = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        return SatellitePasses.Find(iss, from, from.AddDays(1), new Core.Tracking.FollowLimits(3, 10, 85));
    });

    [Theory]
    [MemberData(nameof(IssPasses))]
    public void Passes_MatchSkyfield(int index, string start, string peak, string end, double peakAlt, double peakAz, double rangeKm)
    {
        var passes = FoundIssPasses.Value;
        Assert.Equal(6, passes.Count);
        var p = passes[index];
        static DateTime T(string s) => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        Assert.Equal(T(start), p.StartUtc, TimeSpan.FromSeconds(1));
        Assert.Equal(T(end), p.EndUtc, TimeSpan.FromSeconds(1));
        Assert.Equal(T(peak), p.PeakUtc, TimeSpan.FromSeconds(3)); // the peak is sampled every 2 s
        Assert.Equal(peakAlt, p.PeakAltDeg, 0.02);
        Assert.Equal(peakAz, p.PeakAzDeg, 0.6);

        Assert.Equal(rangeKm, p.Satellite.LookAt(T(peak))!.Value.RangeKm, 1);
    }

    // Skyfield's look angles at exact times (altitude, azimuth, distance).
    public static TheoryData<int, int, int, double, double, double> IssLooks => new()
    {
        { 16, 25, 48, 21.03375, 132.63601, 991.440 },
        { 18, 2, 22, 42.35285, 327.60100, 601.588 },
        { 18, 4, 0, 23.71490, 26.80014, 915.393 },
        { 22, 55, 16, 30.22820, 27.33680, 764.894 },
    };

    [Theory]
    [MemberData(nameof(IssLooks))]
    public void LookAngles_MatchSkyfield(int h, int m, int s, double alt, double az, double rangeKm)
    {
        var iss = new Core.Tracking.SatelliteTarget(new Sgp4(Tle.Parse("ISS", Iss1, Iss2)), new ObserverLocation(40, -75));
        var look = iss.LookAt(new DateTime(2024, 1, 1, h, m, s, DateTimeKind.Utc))!.Value;
        Assert.Equal(alt, look.AltDeg, 0.005);
        Assert.Equal(az, look.AzDeg, 0.005);
        Assert.Equal(rangeKm, look.RangeKm, 0.05);
    }

    [Fact]
    public void Passes_AreAssessedForFollowing()
    {
        // The 42° pass needs well under 3°/s; none of these low passes is too fast for an alt-az mount.
        foreach (var p in FoundIssPasses.Value)
        {
            Assert.True(p.Follow.FullyFollowable, Core.Tracking.FollowPlanner.Describe(p.Follow));
            Assert.InRange(p.Follow.PeakRateDegPerSec, 0.1, 1.5);
        }
    }

    [Fact]
    public void Geodesy_LookAnglesOfAPointStraightUp()
    {
        var site = new ObserverLocation(51.5, -0.1, 50);
        var above = Geodesy.GeodeticToEcef(51.5, -0.1, 10.05);
        var look = Geodesy.Look(site, above);
        Assert.Equal(90, look.AltDeg, 3);
        Assert.Equal(10, look.RangeKm, 3);

        // 10 km north at the same height is nearly on the horizon, due north.
        var north = Geodesy.GeodeticToEcef(51.5 + 10 / 111.25, -0.1, 0.05);
        var n = Geodesy.Look(site, north);
        Assert.InRange(n.AzDeg is > 180 ? n.AzDeg - 360 : n.AzDeg, -0.1, 0.1);
        Assert.InRange(n.AltDeg, -0.1, 0);
    }

    [Fact]
    public void Geodesy_EnuRoundTrips()
    {
        var enu = new Vec3(1.5, -2.25, 3.125);
        var back = Geodesy.ToEnu(Geodesy.FromEnu(enu, 37, -122), new ObserverLocation(37, -122));
        Assert.Equal(enu.X, back.X, 9);
        Assert.Equal(enu.Y, back.Y, 9);
        Assert.Equal(enu.Z, back.Z, 9);
    }
}
