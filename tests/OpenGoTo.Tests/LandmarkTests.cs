using System.Net;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Landmarks;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;
using OpenGoTo.Core.Simulation;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Tests;

public class LandmarkTests
{
    private static readonly ObserverLocation Site = new(40, -75, 100);

    /// <summary>
    /// A landmark at a distance and bearing from the site, placed with the ellipsoid's radii of curvature
    /// there (a sphere would turn a south-west bearing by 0.1° at this latitude).
    /// </summary>
    private static Landmark At(double km, double bearingDeg, double groundM = 100, double heightM = 0, double? observerGroundM = 100)
    {
        const double a = 6378.137, e2 = 0.00669437999014;
        double s2 = Math.Pow(SinD(Site.LatitudeDeg), 2);
        double meridian = a * (1 - e2) / Math.Pow(1 - e2 * s2, 1.5), primeVertical = a / Math.Sqrt(1 - e2 * s2);
        double lat = Site.LatitudeDeg + km * CosD(bearingDeg) / meridian * RadToDeg;
        double lon = Site.LongitudeDeg + km * SinD(bearingDeg) / (primeVertical * CosD(Site.LatitudeDeg)) * RadToDeg;
        return new Landmark($"lm{bearingDeg:0}", $"Landmark {bearingDeg:0}", lat, lon, groundM, heightM, observerGroundM);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(233)]
    public void Direction_is_the_bearing_on_the_map(double bearing)
    {
        var look = LandmarkDirection.Apparent(At(5, bearing), Site);
        // At() places it to first order only: a place 5 km due east along the parallel is really 0.02°
        // north of east (the parallel curves away from the straight line of sight).
        Assert.True(Math.Abs(Normalize180(look.AzDeg - bearing)) < 0.03, $"azimuth {look.AzDeg:0.000}");
        Assert.InRange(look.RangeKm, 4.98, 5.02);
    }

    [Fact]
    public void Altitude_allows_for_the_height_the_curve_of_the_Earth_and_the_bending_of_light()
    {
        // The top of a 100 m mast 5 km away, on the same ground as the telescope (eyepiece 1.5 m up).
        var look = LandmarkDirection.Apparent(At(5, 30, heightM: 100), Site);
        double flat = Math.Atan2(100 - LandmarkDirection.EyeHeightM, 5000) * RadToDeg;
        double curve = 5.0 / (2 * 6371) * RadToDeg;                          // the Earth curves away: lower
        double bend = LandmarkDirection.RefractionCoefficient * curve;        // light bends along it: a little higher
        Assert.Equal(flat - curve + bend, look.AltDeg, 0.002); // within 7": the Earth isn't quite a sphere

        // Something on flat ground far away is a little below the horizon, not lifted half a degree like a star.
        var far = LandmarkDirection.Apparent(At(20, 30), Site);
        Assert.InRange(far.AltDeg, -0.2, -0.05);
    }

    [Fact]
    public void Without_a_looked_up_height_the_site_elevation_is_used()
    {
        var hill = At(10, 0, groundM: 400, observerGroundM: null);
        var fromLow = LandmarkDirection.Apparent(hill, Site with { ElevationM = 100 });
        var fromHigh = LandmarkDirection.Apparent(hill, Site with { ElevationM = 400 });
        Assert.True(fromLow.AltDeg > 1.5);
        Assert.True(fromHigh.AltDeg < 0);
    }

    [Theory]
    [InlineData(0.05, true)]
    [InlineData(0.5, false)]
    [InlineData(20, false)]
    [InlineData(400, true)]
    public void Too_close_or_too_far_is_refused(double km, bool refused) =>
        Assert.Equal(refused, LandmarkDirection.DistanceProblem(km) is not null);

    [Fact]
    public void Elevation_answer_is_read()
    {
        Assert.Equal([38.0, 1234.5], ElevationClient.Parse("""{"elevation":[38.0,1234.5]}""", 2));
        Assert.Throws<FormatException>(() => ElevationClient.Parse("""{"elevation":[38.0]}""", 2));
        Assert.Throws<FormatException>(() => ElevationClient.Parse("""{"error":true,"reason":"bad"}""", 1));
        Assert.Throws<FormatException>(() => ElevationClient.Parse("not json", 1));
        Assert.Equal("https://api.open-meteo.com/v1/elevation?latitude=40.12346,-1.00000&longitude=-75.00000,2.50000",
            ElevationClient.BuildUri([(40.123456, -75), (-1, 2.5)]).ToString());
    }

    [Fact]
    public void Store_keeps_landmarks_per_location()
    {
        string path = Path.Combine(Path.GetTempPath(), $"opengoto-landmarks-{Guid.NewGuid():N}.json");
        try
        {
            var store = LandmarkStore.Load(path);
            store.Add(Site, At(5, 10));
            store.Add(Site, At(6, 200));
            var elsewhere = new ObserverLocation(41, -75);
            store.Add(elsewhere, At(3, 90) with { Id = "far" });

            var reloaded = LandmarkStore.Load(path);
            Assert.Equal(["lm10", "lm200"], reloaded.Find(Site).Select(l => l.Id));
            Assert.Equal(["lm10", "lm200"], reloaded.Find(Site with { LatitudeDeg = 40.001 }).Select(l => l.Id)); // across the garden
            Assert.Equal(["far"], reloaded.Find(elsewhere).Select(l => l.Id));

            Assert.True(reloaded.Remove("lm10"));
            Assert.False(reloaded.Remove("lm10"));
            Assert.Equal(["lm200"], LandmarkStore.Load(path).Find(Site).Select(l => l.Id));

            for (int i = 0; i < LandmarkStore.MaxPerSite + 5; i++) reloaded.Add(Site, At(5, i) with { Id = $"n{i}" });
            Assert.Equal(LandmarkStore.MaxPerSite, reloaded.Find(Site).Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Aux_aligned_on_landmarks_alone_points_at_the_stars()
    {
        await using var sim = new AuxSimulator { GotoFastDegPerSec = 120, GotoSlowDegPerSec = 20 };
        sim.Start();
        var hidden = new HiddenMount(75, 1.2, -0.8, 1.5, 1);
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);

        // Three landmarks low on the horizon, spread around it.
        foreach (var lm in new[] { At(4, 20, heightM: 60), At(8, 140, groundM: 260), At(3, 260, heightM: 25) })
        {
            var look = LandmarkDirection.Apparent(lm, Site);
            var (az, alt) = hidden.SkyToMotor(look.Horizontal);
            sim.SetMotorDegrees(MountAxis.Azimuth, az);
            sim.SetMotorDegrees(MountAxis.Altitude, alt);
            await mount.SyncOnLandmarkAsync(look.Horizontal, lm.Name, CancellationToken.None);
            Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Azimuth)); // stays on the landmark, not tracking the sky
            Assert.Equal(lm.Name, mount.Alignment.Points[^1].Label);
        }
        Assert.Equal(3, mount.Alignment.Points.Count);
        Assert.True(mount.Alignment.RmsArcmin < 0.1, $"RMS {mount.Alignment.RmsArcmin:0.00}'");
        Assert.StartsWith("3-landmark model", mount.Alignment.Describe());

        // GoTo a star high up, far from all the landmarks.
        var target = Transforms.ToEquatorial(new HorizontalCoordinates(55, 200), Site, DateTime.UtcNow);
        await mount.GotoAsync(target, CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (mount.IsGotoInProgress && DateTime.UtcNow < deadline) await Task.Delay(100);
        var hz = Transforms.ToHorizontal(target, Site, DateTime.UtcNow);
        var (wantAz, wantAlt) = hidden.SkyToMotor(hz with { AltDeg = hz.AltDeg + Transforms.RefractionDeg(hz.AltDeg) });
        double err = AngularSeparation(sim.GetMotorDegrees(MountAxis.Azimuth), sim.GetMotorDegrees(MountAxis.Altitude), wantAz, wantAlt);
        Assert.True(err < 0.05, $"GoTo missed by {err * 60:0.0}'");
    }

    [Fact]
    public async Task Aux_wrong_landmark_is_refused()
    {
        await using var sim = new AuxSimulator();
        sim.Start();
        var hidden = new HiddenMount(10, 0.3, 0.2, 0, 1);
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        var a = new HorizontalCoordinates(1, 30);
        var (az, alt) = hidden.SkyToMotor(a);
        sim.SetMotorDegrees(MountAxis.Azimuth, az);
        sim.SetMotorDegrees(MountAxis.Altitude, alt);
        await mount.SyncOnLandmarkAsync(a, "A", CancellationToken.None);

        // The telescope is on something 40° from the landmark aligned on.
        (az, alt) = hidden.SkyToMotor(new HorizontalCoordinates(20, 170));
        sim.SetMotorDegrees(MountAxis.Azimuth, az);
        sim.SetMotorDegrees(MountAxis.Altitude, alt);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            mount.SyncOnLandmarkAsync(new HorizontalCoordinates(2, 130), "B", CancellationToken.None));
        Assert.Single(mount.Alignment.Points);
    }

    [Fact]
    public async Task Aux_arrows_reach_down_to_a_low_landmark_once_aligned()
    {
        await using var sim = new AuxSimulator();
        sim.Start();
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site) { MinGotoAltitudeDeg = 5 };
        await mount.ConnectAsync(CancellationToken.None);
        var hidden = new HiddenMount(0, 0, 0, 0, 1);
        var spot = new HorizontalCoordinates(5.2, 100);
        var (az, alt) = hidden.SkyToMotor(spot);
        sim.SetMotorDegrees(MountAxis.Azimuth, az);
        sim.SetMotorDegrees(MountAxis.Altitude, alt);
        await mount.SyncOnLandmarkAsync(spot, "Mast", CancellationToken.None);

        // Below the lowest GoTo altitude the down arrow is refused...
        await mount.MoveAxisAsync(MountAxis.Altitude, -7, CancellationToken.None);
        await Task.Delay(1500);
        await mount.MoveAxisAsync(MountAxis.Altitude, 0, CancellationToken.None);
        Assert.True(mount.Alignment.MotorToSky(0, sim.GetMotorDegrees(MountAxis.Altitude)).AltDeg > 4.5);

        // ...unless a landmark saved here is lower down.
        mount.LowestLandmarkAltDeg = 1;
        await mount.MoveAxisAsync(MountAxis.Altitude, -7, CancellationToken.None);
        await Task.Delay(1500);
        await mount.MoveAxisAsync(MountAxis.Altitude, 0, CancellationToken.None);
        Assert.True(mount.Alignment.MotorToSky(0, sim.GetMotorDegrees(MountAxis.Altitude)).AltDeg < 4.5);
    }

    [Fact]
    public async Task Phone_adds_a_landmark_and_aligns_on_it()
    {
        using var context = new SessionContext();
        var settings = new AppSettings
        {
            ReadOnly = true,
            FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
            WeatherEnabled = false,
            LocationConfirmed = true,
            LatitudeDeg = Site.LatitudeDeg,
            LongitudeDeg = Site.LongitudeDeg,
            Connection = ConnectionKind.SimulatorAux,
        };
        var handler = new ElevationHandler("""{"elevation":[312.0,104.0]}""");
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new FixedAnswerPrompt(true))
        {
            Elevations = new ElevationClient(new HttpClient(handler)),
        });
        using var bridge = new SessionPhoneBridge(session, context);
        try
        {
            var mast = At(6, 75);
            var before = await bridge.AlignOnLandmarkAsync("none");
            Assert.False(before.Ok);

            var tooClose = await bridge.AddLandmarkAsync(new PhoneLandmarkRequest("Shed", Site.LatitudeDeg + 0.0005, Site.LongitudeDeg, 0, null));
            Assert.False(tooClose.Ok);
            Assert.Equal(0, handler.Calls);

            var added = await bridge.AddLandmarkAsync(new PhoneLandmarkRequest("Mast", mast.LatitudeDeg, mast.LongitudeDeg, 40, null));
            Assert.True(added.Ok, added.Message);
            Assert.Equal(1, handler.Calls);
            var list = await bridge.GetLandmarksAsync();
            var row = Assert.Single(list.Landmarks);
            Assert.Equal("Mast", row.Name);
            Assert.InRange(row.Az, 74.9, 75.1);
            Assert.True(row.Alt > 2, $"alt {row.Alt}"); // 312 + 40 m seen from 104 m, 6 km away
            Assert.False(list.CanAlign); // not connected yet
            Assert.False((await bridge.AlignOnLandmarkAsync(row.Id)).Ok);

            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            Assert.True((await bridge.GetLandmarksAsync()).CanAlign);
            var aligned = await bridge.AlignOnLandmarkAsync(row.Id);
            Assert.True(aligned.Ok, aligned.Message);
            Assert.StartsWith("Aligned on 1 landmark", aligned.Message);
            Assert.Contains("Mast", Assert.Single(await context.InvokeAsync(() => session.SyncPoints.ToList())));

            // Typed heights need no lookup; offline without one is refused with a way out.
            handler.Fail = true;
            var offline = await bridge.AddLandmarkAsync(new PhoneLandmarkRequest("Spire", mast.LatitudeDeg + 0.01, mast.LongitudeDeg, 0, null));
            Assert.False(offline.Ok);
            Assert.Contains("Type the height", offline.Message);
            var typed = await bridge.AddLandmarkAsync(new PhoneLandmarkRequest("Spire", mast.LatitudeDeg + 0.01, mast.LongitudeDeg, 0, 250));
            Assert.True(typed.Ok, typed.Message);
            Assert.Equal(2, (await bridge.GetLandmarksAsync()).Landmarks.Count);

            Assert.True((await bridge.RemoveLandmarkAsync(row.Id)).Ok);
            Assert.Single((await bridge.GetLandmarksAsync()).Landmarks);
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    private sealed class ElevationHandler(string body) : HttpMessageHandler
    {
        public int Calls;
        public bool Fail;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Fail) throw new HttpRequestException("offline");
            Assert.StartsWith("https://api.open-meteo.com/v1/elevation?", request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
