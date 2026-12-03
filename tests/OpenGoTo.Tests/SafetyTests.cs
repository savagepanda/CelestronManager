using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Session;
using OpenGoTo.Core.Simulation;
using OpenGoTo.Core.Tracking;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Tests;

/// <summary>The protections that keep the telescope out of the ground, the mount and the Sun.</summary>
public class SafetyTests
{
    private static readonly ObserverLocation Site = new(40, -75);

    private static EquatorialCoordinates SkyAt(double alt, double az) =>
        Transforms.ToEquatorial(new HorizontalCoordinates(alt, az), Site, DateTime.UtcNow);

    private static HorizontalCoordinates Apparent(HorizontalCoordinates hz) =>
        hz with { AltDeg = hz.AltDeg + Transforms.RefractionDeg(hz.AltDeg) };

    private static void PointAt(AuxSimulator sim, HiddenMount hidden, double alt, double az)
    {
        var (maz, malt) = hidden.SkyToMotor(Apparent(new HorizontalCoordinates(alt, az)));
        sim.SetMotorDegrees(MountAxis.Azimuth, maz);
        sim.SetMotorDegrees(MountAxis.Altitude, malt);
    }

    private static async Task<(AuxSimulator Sim, AuxMount Mount, List<string> Log)> ConnectAsync(AuxSimulator sim)
    {
        sim.Start();
        var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        var log = new List<string>();
        mount.Log += (_, m) => { lock (log) log.Add(m); };
        await mount.ConnectAsync(CancellationToken.None);
        return (sim, mount, log);
    }

    private static async Task AlignAsync(AuxSimulator sim, AuxMount mount, HiddenMount hidden, double alt, double az)
    {
        PointAt(sim, hidden, alt, az);
        await mount.SyncAsync(SkyAt(alt, az), CancellationToken.None);
    }

    private static double SkyAlt(AuxSimulator sim, AuxMount mount)
    {
        var apparent = mount.Alignment.MotorToSky(sim.GetMotorDegrees(MountAxis.Azimuth), sim.GetMotorDegrees(MountAxis.Altitude));
        return apparent.AltDeg - Transforms.RefractionDeg(apparent.AltDeg);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(100);
    }

    // --- tracking ---------------------------------------------------------------------------------

    [Fact]
    public async Task Tracking_stops_at_the_altitude_limit()
    {
        var (sim, mount, log) = await ConnectAsync(new AuxSimulator());
        await using var _ = sim;
        await using var __ = mount;
        await AlignAsync(sim, mount, new HiddenMount(0, 0, 0, 0, 1), 40, 250);
        await Task.Delay(1500);
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).IsTracking);

        // The object is now "below" the lowest GoTo altitude: tracking must not follow it down.
        mount.MinGotoAltitudeDeg = 45;
        await WaitUntilAsync(() => { lock (log) return log.Any(l => l.StartsWith("Tracking stopped")); }, 5);
        lock (log) Assert.Contains(log, l => l.StartsWith("Tracking stopped: the telescope would go below the GoTo limit of 45°"));
        Assert.False((await mount.GetStatusAsync(CancellationToken.None)).IsTracking);
        Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Azimuth));
        Assert.Equal(0, sim.GetGuideRateArcsecPerSec(MountAxis.Altitude));
    }

    // --- arrow buttons ----------------------------------------------------------------------------

    [Fact]
    public async Task Arrow_buttons_stop_at_the_lowest_GoTo_altitude()
    {
        var (sim, mount, log) = await ConnectAsync(new AuxSimulator());
        await using var _ = sim;
        await using var __ = mount;
        mount.MinGotoAltitudeDeg = 5;
        await AlignAsync(sim, mount, new HiddenMount(30, 0, 0, 3, 1), 14, 200);

        // Down at full speed (4°/s): it stops on its own just above 5°.
        await mount.MoveAxisAsync(MountAxis.Altitude, -9, CancellationToken.None);
        await WaitUntilAsync(() => !sim.IsMoving(MountAxis.Altitude), 6);
        Assert.False(sim.IsMoving(MountAxis.Altitude));
        double alt = SkyAlt(sim, mount);
        Assert.InRange(alt, 4.8, 8);
        lock (log) Assert.Contains(log, l => l.StartsWith("Stopped: the telescope is at the lowest GoTo altitude"));

        // Pressing down again doesn't move it; up does.
        await mount.MoveAxisAsync(MountAxis.Altitude, -0, CancellationToken.None);
        await mount.MoveAxisAsync(MountAxis.Altitude, -9, CancellationToken.None);
        await Task.Delay(400);
        Assert.False(sim.IsMoving(MountAxis.Altitude));
        await mount.MoveAxisAsync(MountAxis.Altitude, 0, CancellationToken.None);
        await mount.MoveAxisAsync(MountAxis.Altitude, 5, CancellationToken.None);
        await Task.Delay(300);
        Assert.True(sim.IsMoving(MountAxis.Altitude));
        await mount.MoveAxisAsync(MountAxis.Altitude, 0, CancellationToken.None);
    }

    [Fact]
    public async Task Arrow_buttons_can_go_past_the_limits_when_the_protection_is_off()
    {
        var (sim, mount, _) = await ConnectAsync(new AuxSimulator());
        await using var s = sim;
        await using var m = mount;
        mount.MinGotoAltitudeDeg = 5;
        mount.StopAtAltitudeLimits = false;
        await AlignAsync(sim, mount, new HiddenMount(0, 0, 0, 0, 1), 8, 200);
        await mount.MoveAxisAsync(MountAxis.Altitude, -9, CancellationToken.None);
        await Task.Delay(1500);
        await mount.MoveAxisAsync(MountAxis.Altitude, 0, CancellationToken.None);
        Assert.True(SkyAlt(sim, mount) < 4);
    }

    // --- alignment --------------------------------------------------------------------------------

    [Fact]
    public async Task Aligning_on_the_wrong_star_is_refused()
    {
        var (sim, mount, _) = await ConnectAsync(new AuxSimulator());
        await using var s = sim;
        await using var m = mount;
        var hidden = new HiddenMount(40, 0.5, -0.3, 1, 1);
        await AlignAsync(sim, mount, hidden, 30, 50);

        // The telescope is on a star at 60° in the south, but the user picks one 70° away in the west.
        PointAt(sim, hidden, 60, 170);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => mount.SyncAsync(SkyAt(25, 260), CancellationToken.None));
        Assert.StartsWith("Not aligned:", error.Message);
        Assert.Single(mount.Alignment.Points);

        // The right star is accepted.
        await mount.SyncAsync(SkyAt(60, 170), CancellationToken.None);
        Assert.Equal(2, mount.Alignment.Points.Count);
        Assert.True(mount.Alignment.TiltDeg < 2);
    }

    [Fact]
    public async Task Alignment_check_can_be_turned_off()
    {
        var (sim, mount, _) = await ConnectAsync(new AuxSimulator());
        await using var s = sim;
        await using var m = mount;
        mount.CheckAlignment = false;
        var hidden = new HiddenMount(40, 0, 0, 0, 1);
        await AlignAsync(sim, mount, hidden, 30, 50);
        PointAt(sim, hidden, 60, 170);
        await mount.SyncAsync(SkyAt(25, 260), CancellationToken.None);
        Assert.Equal(2, mount.Alignment.Points.Count);
        Assert.NotNull(mount.Alignment.Implausibility());
    }

    // --- GoTo never goes the long way round -------------------------------------------------------

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0xFFFFFF, 1, 2)]
    [InlineData(0x7FFFFF, 0x800001, 2)]
    [InlineData(0x100000, 0xF00000, 1)]
    public void MightGoTheLongWay_spots_both_wrap_points(int from, int to, int crossing)
    {
        // crossing: 0 = none, 1 = across 0 (the short way is the long way for plain counts), 2 = across a wrap point on the short way
        bool expected = crossing != 0;
        Assert.Equal(expected, AuxMount.MightGoTheLongWay(from, to));
        Assert.Equal(expected, AuxMount.MightGoTheLongWay(to, from));
    }

    [Theory]
    [InlineData(AuxGotoPath.Unsigned, 30, 350, 10)]   // motor altitude crosses 0, and so does the azimuth
    [InlineData(AuxGotoPath.Signed, -150, 170, 190)]  // motor altitude and azimuth cross half a turn
    [InlineData(AuxGotoPath.Shortest, 30, 350, 10)]
    public async Task Goto_never_turns_a_motor_the_long_way_round(AuxGotoPath path, double altIndex, double fromAz, double toAz)
    {
        var (sim, mount, _) = await ConnectAsync(new AuxSimulator { GotoPath = path, GotoFastDegPerSec = 60, GotoSlowDegPerSec = 20 });
        await using var s = sim;
        await using var m = mount;
        var hidden = new HiddenMount(0, 0, 0, altIndex, 1);
        await AlignAsync(sim, mount, hidden, 20, fromAz);

        var target = SkyAt(50, toAz);
        await mount.GotoAsync(target, CancellationToken.None);
        await WaitUntilAsync(() => !mount.IsGotoInProgress, 40);
        Assert.False(mount.IsGotoInProgress);

        Assert.True(sim.LongestGotoDeg < 90, $"a GoTo turned a motor {sim.LongestGotoDeg:0}°");
        var (wantAz, wantAlt) = hidden.SkyToMotor(Apparent(Transforms.ToHorizontal(target, Site, DateTime.UtcNow)));
        double err = AngularSeparation(sim.GetMotorDegrees(MountAxis.Azimuth), sim.GetMotorDegrees(MountAxis.Altitude), wantAz, wantAlt);
        Assert.True(err < 0.05, $"ended {err:0.00}° off the target");
    }

    // --- following --------------------------------------------------------------------------------

    /// <summary>A drive that does nothing, for following without a mount.</summary>
    private sealed class IdleDrive : IFollowDrive
    {
        public (double Az, double Alt) Axes = (180, 40);
        public double MaxRateDegPerSec => 4;
        public Task BeginAsync(CancellationToken ct) => Task.CompletedTask;
        public int EndCalls;
        public Exception? EndFails;
        public Task EndAsync(CancellationToken ct)
        {
            EndCalls++;
            return EndFails is null ? Task.CompletedTask : Task.FromException(EndFails);
        }
        public (double Az, double Alt) ToAxes(HorizontalCoordinates sky) => (sky.AzDeg, sky.AltDeg);
        public Task<(double Az, double Alt)> ReadAxesAsync(CancellationToken ct) => Task.FromResult(Axes);
        public (double Az, double Alt) LastRates;
        public Task SetRatesAsync(double az, double alt, CancellationToken ct) { LastRates = (az, alt); return Task.CompletedTask; }
        public Task StartSlewAsync(double az, double alt, CancellationToken ct) { Axes = (az, alt); return Task.CompletedTask; }
        public Task<bool> IsSlewDoneAsync(CancellationToken ct) => Task.FromResult(true);
    }

    [Fact]
    public async Task Following_stops_before_reaching_the_Sun()
    {
        // Crossing at 1°/s, highest (40°, due south) now; the Sun is 20° ahead of it, on its path.
        var now = DateTime.UtcNow;
        var target = new CrossingTarget(now, 40, 1.0, "Plane");
        var sunPos = target.LookAt(now.AddSeconds(20))!.Value.Horizontal;
        var sun = new SunGuard(_ => sunPos, 15);
        var drive = new IdleDrive { Axes = (180, 40) };
        await using var f = new TargetFollower(drive, target, new FollowLimits(3, 10, 85, Sun: sun));
        f.Start();
        await f.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains("from the Sun", f.Status.Text);
        Assert.Equal(1, drive.EndCalls);
    }

    [Fact]
    public async Task Following_does_not_start_towards_the_Sun()
    {
        var now = DateTime.UtcNow;
        var target = new CrossingTarget(now, 40, 0.001, "Slow thing");
        var sunPos = target.LookAt(now)!.Value.Horizontal;
        var drive = new IdleDrive { Axes = (180, 40) };
        await using var f = new TargetFollower(drive, target, new FollowLimits(3, 10, 85, Sun: new SunGuard(_ => sunPos, 15)));
        f.Start();
        await f.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains("doesn't come within reach", f.Status.Text);
    }

    [Fact]
    public async Task The_aim_offset_cannot_push_following_below_the_lowest_altitude()
    {
        // Just above the 10° limit; holding "down" moves the aim, but no lower than 10°.
        var now = DateTime.UtcNow;
        var target = new CrossingTarget(now, 11, 0.001, "Low thing");
        var drive = new IdleDrive { Axes = (180, 11) };
        await using var f = new TargetFollower(drive, target, new FollowLimits(3, 10, 85));
        f.Start();
        await Task.Delay(500);
        f.Nudge(0, -1, 4);
        await Task.Delay(1500);
        Assert.True(f.Offset.AltDeg < -3);
        // The drive is asked to go to 10° (from 11°), not below: a rate of -1°/s over the 1 s lead, not -5.
        Assert.InRange(drive.LastRates.Alt, -1.3, -0.7);
        await f.StopAsync();
    }

    /// <summary>At 40° up, sweeping towards due south at a steady speed, then straight back the way it came.</summary>
    private sealed class ReversingTarget(DateTime turnUtc, double degPerSec) : IMovingTarget
    {
        public string Id => "test:reverse";
        public string Name => "Reverser";
        public bool IsLive => true;
        public LookAngles? LookAt(DateTime utc) => new LookAngles(40, 180 - degPerSec * Math.Abs((utc - turnUtc).TotalSeconds), 500);
    }

    /// <summary>A drive whose axes really turn at the speeds set, and which records them.</summary>
    private sealed class MovingDrive(double az, double alt) : IFollowDrive
    {
        private readonly object _lock = new();
        private double _az = az, _alt = alt, _azRate, _altRate;
        private DateTime _t = DateTime.UtcNow;
        public List<(DateTime Utc, double Az, double Alt)> Rates { get; } = [];

        private void Advance()
        {
            var now = DateTime.UtcNow;
            double dt = (now - _t).TotalSeconds;
            _az += _azRate * dt;
            _alt += _altRate * dt;
            _t = now;
        }

        public double MaxRateDegPerSec => 4.4;
        public Task BeginAsync(CancellationToken ct) => SetRatesAsync(0, 0, ct);
        public Task EndAsync(CancellationToken ct) => SetRatesAsync(0, 0, ct);
        public (double Az, double Alt) ToAxes(HorizontalCoordinates sky) => (sky.AzDeg, sky.AltDeg);
        public Task<(double Az, double Alt)> ReadAxesAsync(CancellationToken ct) { lock (_lock) { Advance(); return Task.FromResult((_az, _alt)); } }
        public Task SetRatesAsync(double az, double alt, CancellationToken ct)
        {
            lock (_lock) { Advance(); (_azRate, _altRate) = (az, alt); Rates.Add((DateTime.UtcNow, az, alt)); }
            return Task.CompletedTask;
        }
        public Task StartSlewAsync(double az, double alt, CancellationToken ct) { lock (_lock) { Advance(); (_az, _alt) = (az, alt); } return Task.CompletedTask; }
        public Task<bool> IsSlewDoneAsync(CancellationToken ct) => Task.FromResult(true);
    }

    [Fact]
    public async Task Following_ramps_the_speed_instead_of_reversing_at_once()
    {
        // 2°/s one way, then 2°/s back: without a ramp the azimuth would go from +2 to -2°/s in one step.
        var drive = new MovingDrive(174, 40); // where the target is now, so following starts at once
        await using var f = new TargetFollower(drive, new ReversingTarget(DateTime.UtcNow.AddSeconds(3), 2), new FollowLimits(3, 10, 85));
        f.Start();
        await Task.Delay(6500);
        await f.StopAsync();

        var rates = drive.Rates.Skip(1).SkipLast(1).ToList(); // not the stops at the start and end (following has ended)
        Assert.True(rates.Count > 20);
        for (int i = 1; i < rates.Count; i++)
        {
            double dt = Math.Min((rates[i].Utc - rates[i - 1].Utc).TotalSeconds, 0.5);
            double allowed = TargetFollower.MaxAccelDegPerSec2 * dt + 0.1; // a little for the two clocks being read apart
            Assert.True(Math.Abs(rates[i].Az - rates[i - 1].Az) <= allowed, $"azimuth speed jumped from {rates[i - 1].Az:0.00} to {rates[i].Az:0.00}°/s in {dt:0.00} s");
            Assert.True(Math.Abs(rates[i].Alt - rates[i - 1].Alt) <= allowed);
        }

        // It did follow the sweep both ways, and the reversal took about a second and more.
        var fast = rates.First(r => r.Az > 1.5);
        var back = rates.First(r => r.Utc > fast.Utc && r.Az < -1.5);
        var lastForward = rates.Last(r => r.Utc < back.Utc && r.Az > 1.5);
        Assert.True((back.Utc - lastForward.Utc).TotalSeconds > 0.9);
    }

    [Fact]
    public async Task A_failed_stop_after_following_is_retried_and_reported()
    {
        var now = DateTime.UtcNow;
        var target = new CrossingTarget(now, 40, 0.01, "Slow thing");
        var drive = new IdleDrive { Axes = (180, 40), EndFails = new TimeoutException("no answer") };
        await using var f = new TargetFollower(drive, target, new FollowLimits(3, 10, 85));
        f.Start();
        await Task.Delay(500);
        await f.StopAsync();
        Assert.Equal(3, drive.EndCalls);
        Assert.Contains("may still be moving", f.Status.Text);
    }

    // --- the session ------------------------------------------------------------------------------

    private static AppSettings TestSettings() => new()
    {
        ReadOnly = true,
        WeatherEnabled = false,
        LocationConfirmed = true,
        LatitudeDeg = 45,
        LongitudeDeg = -75,
        Connection = ConnectionKind.SimulatorAux,
    };

    [Fact]
    public async Task A_half_typed_GoTo_limit_is_not_put_in_force()
    {
        using var context = new SessionContext();
        var session = await context.InvokeAsync(() => new TelescopeSession(TestSettings(), new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() =>
            {
                session.MinGotoAltitude = 80; // with the highest at 85: too narrow, not used
                Assert.Equal(5, session.GotoMinDeg);
                Assert.NotNull(session.GotoAltitudeProblem(3));
                session.MinGotoAltitude = -50; // out of range
                Assert.Equal(5, session.GotoMinDeg);
                session.MinGotoAltitude = 10;
                Assert.Equal(10, session.GotoMinDeg);
                Assert.NotNull(session.GotoAltitudeProblem(8));
                return true;
            });
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    /// <summary>
    /// Connects to the simulated hand controller (tracking, aligned) and raises the lowest GoTo altitude
    /// above the telescope, as if what it tracks had set below it.
    /// </summary>
    private static async Task<TelescopeSession> TrackingPastALimitAsync(SessionContext context, bool stopAtLimits)
    {
        var settings = TestSettings();
        settings.Connection = ConnectionKind.SimulatorHandController;
        settings.StopAtAltitudeLimits = stopAtLimits;
        // The simulator points at Dec +20°, which from 80° north is always 10° to 30° up: inside the 5°-85° limits.
        settings.LatitudeDeg = 80;
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new FixedAnswerPrompt(true)));
        await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
        Assert.True(await context.InvokeAsync(() => session.IsConnected && session.IsTracking),
            string.Join(" | ", await context.InvokeAsync(() => session.Log.Select(l => l.Message).ToList())));
        Assert.InRange(await context.InvokeAsync(() => session.TelescopePosition!.Value.AltDeg), 9, 31);

        // Within the limits nothing happens.
        await Task.Delay(1500);
        Assert.False(await LoggedAsync(context, session, "Tracking turned off"));
        Assert.True(await context.InvokeAsync(() => session.IsTracking));

        await context.InvokeAsync(() => { session.MinGotoAltitude = 40; return true; });
        return session;
    }

    private static Task<bool> LoggedAsync(SessionContext context, TelescopeSession session, string start) =>
        context.InvokeAsync(() => session.Log.Any(l => l.Message.StartsWith(start)));

    [Fact]
    public async Task Hand_controller_tracking_is_turned_off_past_the_altitude_limits()
    {
        using var context = new SessionContext();
        var session = await TrackingPastALimitAsync(context, stopAtLimits: true);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(6);
            const string line = "Tracking turned off: the telescope went below the lowest GoTo altitude of 40°";
            while (!await LoggedAsync(context, session, line) && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.True(await LoggedAsync(context, session, line));

            // The hand controller has really stopped tracking (the next status says so).
            await Task.Delay(1500);
            Assert.False(await context.InvokeAsync(() => session.IsTracking));
            Assert.Equal("Stopped", await context.InvokeAsync(() => session.MountState));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    [Fact]
    public async Task Hand_controller_tracking_goes_on_past_the_limits_when_the_protection_is_off()
    {
        using var context = new SessionContext();
        var session = await TrackingPastALimitAsync(context, stopAtLimits: false);
        try
        {
            await Task.Delay(2500);
            Assert.False(await LoggedAsync(context, session, "Tracking turned off"));
            Assert.True(await context.InvokeAsync(() => session.IsTracking));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Sun_protection_only_goes_off_with_a_solar_filter_confirmed(bool filterFitted, bool stillOn)
    {
        using var context = new SessionContext();
        var prompt = new FixedAnswerPrompt(filterFitted);
        var session = await context.InvokeAsync(() => new TelescopeSession(TestSettings(), prompt));
        try
        {
            Assert.True(await context.InvokeAsync(() => session.SunProtection));
            await context.InvokeAsync(() => session.SunProtection = false);
            await Task.Delay(200);
            Assert.Equal(stillOn, await context.InvokeAsync(() => session.SunProtection));
            Assert.Contains(prompt.Asked, q => q.Contains("solar filter"));
            Assert.Equal(stillOn, (await context.InvokeAsync(() => session.FollowLimits)).Sun is not null);

            // It is back on at the next connection.
            await context.InvokeAsync(() => session.ConnectCommand.ExecuteAsync(null));
            Assert.True(await context.InvokeAsync(() => session.SunProtection));
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }
}
