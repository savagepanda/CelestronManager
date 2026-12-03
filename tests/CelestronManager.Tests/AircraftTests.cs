using CelestronManager.Core.Aircraft;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Tracking;

namespace CelestronManager.Tests;

public class AircraftTests
{
    private static readonly ObserverLocation Site = new(51.5, -0.5, 30);
    private static readonly DateTime Now = new(2026, 12, 2, 20, 0, 0, DateTimeKind.Utc);
    private static readonly FollowLimits Limits = new(3.0, 10, 85);

    // adsbdb.com's answer for an aircraft and callsign (trimmed).
    private const string AdsbDbAnswer = """
        {"response":{"aircraft":{"type":"146 RJ85","icao_type":"RJ85","manufacturer":"AVRO","mode_s":"4CA4E3","registration":"EI-RJO","registered_owner":"Aer Lingus"},
         "flightroute":{"callsign":"RYR1AB","callsign_iata":"FR1AB","airline":{"name":"Ryanair","icao":"RYR","iata":"FR"},
          "origin":{"iata_code":"DUB","icao_code":"EIDW","latitude":53.4213,"longitude":-6.27007,"municipality":"Dublin","name":"Dublin Airport","country_name":"Ireland"},
          "destination":{"iata_code":"MAN","icao_code":"EGCC","latitude":53.34938,"longitude":-2.27952,"municipality":"Manchester","name":"Manchester Airport","country_name":"United Kingdom"}}}}
        """;

    [Fact]
    public void Lookup_ReadsModelOwnerAndRoute()
    {
        var d = AircraftLookup.Parse(AdsbDbAnswer)!;
        Assert.Equal("Avro 146 RJ85", d.Model);
        Assert.Equal("Aer Lingus", d.Owner);
        Assert.Equal("Ryanair", d.Airline);
        Assert.Equal("FR1AB", d.FlightNumber);
        Assert.Equal("Dublin (DUB)", d.From!.Short);
        Assert.Equal("Manchester (MAN)", d.To!.Short);
        Assert.Null(AircraftLookup.Parse("""{"response":"unknown aircraft"}"""));
        Assert.Equal("Airbus A321-271NX", AircraftLookup.Parse("""{"response":{"aircraft":{"type":"A321-271NX","manufacturer":"Airbus Sas"}}}""")!.Model);
        Assert.Equal("Boeing 737-8AS", AircraftLookup.Parse("""{"response":{"aircraft":{"type":"737-8AS","manufacturer":"THE BOEING COMPANY"}}}""")!.Model);

        // Over the Irish Sea, on the way: the route stands.
        var about = AircraftAbout.From(d, 53.4, -4.5)!;
        Assert.Equal("Ryanair flight FR1AB", about.Flight);
        Assert.Equal("Aer Lingus", about.Operator);
        Assert.Equal("Dublin (DUB) → Manchester (MAN)", about.Route);
        Assert.False(about.RouteDoubtful);
        // Over London, far off it: the callsign's listed route is probably another day's flight.
        Assert.True(AircraftAbout.From(d, 51.5, -0.5)!.RouteDoubtful);
        Assert.Null(AircraftAbout.From(AircraftDetails.None, 51.5, -0.5));
    }

    // The shape adsb.lol answers with (trimmed): one airliner, one aircraft on the ground, one without a position.
    private const string AdsbLolJson = """
        {"ac":[
        {"hex":"407D00","type":"adsb_icao","flight":"WUK72   ","r":"G-WUKR","t":"A21N","alt_baro":700,"alt_geom":1300,"gs":118.7,
         "track":73.86,"baro_rate":-640,"geom_rate":-640,"lat":51.864441,"lon":-0.427428,"seen_pos":0.5,"seen":0.0},
        {"hex":"4081a3","r":"G-TTSC","t":"A20N","alt_baro":"ground","gs":0.0,"lat":51.470490,"lon":-0.485978,"seen_pos":3.7},
        {"hex":"abcdef","flight":"NOPOS","alt_baro":30000,"gs":450,"track":90,"seen":1}
        ],"msg":"No error","now":1796254289502,"total":3}
        """;

    [Fact]
    public void Parse_AdsbLol()
    {
        var received = DateTime.UnixEpoch.AddMilliseconds(1796254289502);
        var list = AdsbClient.Parse(AdsbLolJson, received.AddSeconds(1));
        var a = Assert.Single(list);
        Assert.Equal("407d00", a.Hex);
        Assert.Equal("WUK72", a.Callsign);
        Assert.Equal("WUK72", a.Name);
        Assert.Equal("A21N", a.Type);
        Assert.True(a.HeightIsGps);
        Assert.Equal(1300 * 0.3048, a.HeightM, 6);
        Assert.Equal(118.7 * 0.514444, a.GroundSpeedMps, 6);
        Assert.Equal(-640 * 0.3048 / 60, a.VerticalRateMps, 6);
        Assert.Equal(received.AddSeconds(-0.5), a.PositionUtc, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public void Parse_ReceiverAircraftJson()
    {
        // dump1090-fa / readsb: "now" in seconds, "aircraft", pressure altitude only.
        const string json = """{"now":1796254289.5,"messages":1,"aircraft":[{"hex":"3c6444","flight":"DLH4AB","alt_baro":36000,"gs":440,"track":270,"lat":51.6,"lon":-0.2,"seen_pos":2,"seen":1}]}""";
        var a = Assert.Single(AdsbClient.Parse(json, DateTime.UnixEpoch.AddSeconds(1796254290)));
        Assert.False(a.HeightIsGps);
        Assert.Equal(36000 * 0.3048, a.HeightM, 6);
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(1796254287.5), a.PositionUtc, TimeSpan.FromMilliseconds(1));
    }

    [Theory]
    [InlineData("http://raspberrypi:8080", "http://raspberrypi:8080/data/aircraft.json")]
    [InlineData("192.168.1.20:8080/", "http://192.168.1.20:8080/data/aircraft.json")]
    [InlineData("http://pi/tar1090", "http://pi/tar1090/data/aircraft.json")]
    [InlineData("http://pi/skyaware/data/aircraft.json", "http://pi/skyaware/data/aircraft.json")]
    public void LocalReceiverAddress(string given, string expected) => Assert.Equal(expected, AdsbClient.LocalAircraftJsonUrl(given));

    /// <summary>An aircraft at a ground distance and bearing from the observer, flying a track at a speed and height.</summary>
    private static AircraftTarget Plane(double distanceKm, double bearingDeg, double heightM, double speedMps, double trackDeg)
    {
        double lat = Site.LatitudeDeg + distanceKm * AstroMath.CosD(bearingDeg) / 111.2;
        double lon = Site.LongitudeDeg + distanceKm * AstroMath.SinD(bearingDeg) / (111.2 * AstroMath.CosD(Site.LatitudeDeg));
        return new AircraftTarget(new AircraftReport("abc123", "TEST1", null, null, lat, lon, heightM + Site.ElevationM, true, speedMps, trackDeg, 0, Now), Site);
    }

    [Fact]
    public void DeadReckoning_FliesOnInAStraightLine()
    {
        // 10 km north, 10 km up, flying east at 250 m/s: 45° up due north; 40 s later 10 km further east.
        var p = Plane(10, 0, 10000, 250, 90);
        var look = p.LookAt(Now)!.Value;
        Assert.Equal(0, AstroMath.Normalize180(look.AzDeg), 0.2);
        Assert.Equal(45, look.AltDeg, 0.3); // less a little for the Earth's curve
        var later = p.LookAt(Now.AddSeconds(40))!.Value;
        Assert.Equal(45, later.AzDeg, 0.5);
        Assert.Equal(Math.Sqrt(300), later.RangeKm, 0.1);
    }

    [Fact]
    public void AnAirlinerAtCruisingHeight_CanBeFollowed()
    {
        // 30 km away at 11 km, crossing at 240 m/s: about a third of a degree per second.
        var p = Plane(30, 200, 11000, 240, 110);
        var a = FollowPlanner.Assess(p, Now, Now.AddSeconds(120), TimeSpan.FromSeconds(1), Limits);
        Assert.True(a.FollowableNow);
        Assert.True(a.FullyFollowable, FollowPlanner.Describe(a));
        Assert.InRange(a.PeakRateDegPerSec, 0.2, 0.8);
    }

    [Fact]
    public void ALowPlaneClimbingOutNearby_IsTooFast()
    {
        // 1.5 km away at 600 m, 80 m/s, passing almost overhead: several degrees per second.
        var p = Plane(1.5, 180, 600, 80, 0);
        var a = FollowPlanner.Assess(p, Now, Now.AddSeconds(60), TimeSpan.FromSeconds(0.5), Limits);
        Assert.False(a.FullyFollowable);
        Assert.True(a.TooFast > TimeSpan.Zero);
        Assert.True(a.PeakRateDegPerSec > 5, $"{a.PeakRateDegPerSec:0.0}°/s");
    }

    [Fact]
    public void AFarLowPlane_IsTooLow()
    {
        var p = Plane(60, 90, 1500, 120, 0);
        var point = FollowPlanner.PointAt(p, Now, Limits)!;
        Assert.Equal(FollowIssue.TooLow, point.Issue);
    }

    [Fact]
    public void Update_TakesNewerReportsOnly()
    {
        var p = Plane(10, 0, 10000, 250, 90);
        var newer = p.Report with { LatDeg = p.Report.LatDeg + 0.01, PositionUtc = Now.AddSeconds(5) };
        p.Update(newer);
        Assert.Equal(newer, p.Report);
        p.Update(newer with { LatDeg = 0, PositionUtc = Now });
        Assert.Equal(newer, p.Report);
        Assert.False(p.IsStale(Now.AddSeconds(20)));
        Assert.True(p.IsStale(Now.AddSeconds(40)));
    }
}
